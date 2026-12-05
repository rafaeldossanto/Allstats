using System.Net;
using System.Text;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Sources.Finance.Tests.Support;

/// <summary>The fictitious credentials of the tests. They are not secrets and match nothing real.</summary>
internal static class TestCredentials
{
    public const string ClientId = "test-client-id";
    public const string ClientSecret = "test-client-secret";
}

/// <summary>An in-memory secret store: only what a test sets exists.</summary>
internal sealed class FakeSecretStore : ISecretStore
{
    private readonly Dictionary<SecretKey, string> _values = [];

    public static FakeSecretStore WithCredentials() => new FakeSecretStore()
        .With(SecretKey.PluggyClientId, TestCredentials.ClientId)
        .With(SecretKey.PluggyClientSecret, TestCredentials.ClientSecret);

    public FakeSecretStore With(SecretKey key, string value)
    {
        _values[key] = value;
        return this;
    }

    public SecretValue? Get(SecretKey key) => _values.TryGetValue(key, out string? value) ? new SecretValue(value) : null;

    public void Set(SecretKey key, string value) => _values[key] = value;

    public void Delete(SecretKey key) => _values.Remove(key);

    public bool IsConfigured(SecretKey key) => _values.ContainsKey(key);

    public SecretSource? GetSource(SecretKey key) => _values.ContainsKey(key) ? SecretSource.Vault : null;
}

/// <summary>One request the fake handler saw.</summary>
internal sealed record RecordedRequest(HttpMethod Method, string Path, string Query, string? ApiKey, string Body);

/// <summary>
/// A fake Pluggy: answers by method and path from routes the test registers, and records every request. Nothing leaves the
/// process.
/// </summary>
internal sealed class FakePluggyHandler : HttpMessageHandler
{
    private readonly List<(HttpMethod Method, string Path, Func<RecordedRequest, HttpResponseMessage> Respond)> _routes = [];
    private readonly object _gate = new();
    private readonly List<RecordedRequest> _requests = [];

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToList();
            }
        }
    }

    public IReadOnlyList<RecordedRequest> RequestsTo(string path) => Requests.Where(r => r.Path == path).ToList();

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    /// <summary>Answers requests to <paramref name="path"/>. Later registrations win, so a test can override a default.</summary>
    public FakePluggyHandler On(HttpMethod method, string path, Func<RecordedRequest, HttpResponseMessage> respond)
    {
        lock (_gate)
        {
            _routes.Insert(0, (method, path, respond));
        }

        return this;
    }

    public FakePluggyHandler OnGet(string path, string json) => On(HttpMethod.Get, path, _ => Json(json));

    public FakePluggyHandler OnGet(string path, Func<RecordedRequest, HttpResponseMessage> respond) => On(HttpMethod.Get, path, respond);

    public FakePluggyHandler OnAuth(string apiKey) => On(HttpMethod.Post, "/auth", _ => Json($$"""{"apiKey":"{{apiKey}}"}"""));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri ?? throw new InvalidOperationException("No URI.");
        string? apiKey = request.Headers.TryGetValues("X-API-KEY", out IEnumerable<string>? values) ? values.Single() : null;
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, uri.AbsolutePath, uri.Query, apiKey, body);

        Func<RecordedRequest, HttpResponseMessage>? respond;
        lock (_gate)
        {
            _requests.Add(recorded);
            respond = _routes.FirstOrDefault(r => r.Method == request.Method && r.Path == uri.AbsolutePath).Respond;
        }

        return respond is null ? Status(HttpStatusCode.NotFound) : respond(recorded);
    }
}

/// <summary>A handler that throws, to simulate the network failing.</summary>
internal sealed class ThrowingHandler(Func<CancellationToken, Exception> exception) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw exception(cancellationToken);
}

internal sealed class FakeAccountRepository : IFinanceAccountRepository
{
    public Dictionary<string, FinanceAccountDocument> Stored { get; } = new(StringComparer.Ordinal);

    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceAccountDocument> accounts, CancellationToken cancellationToken = default)
    {
        foreach (FinanceAccountDocument account in accounts)
        {
            Stored[account.ProviderId] = account;
        }

        return Task.FromResult(accounts.Count);
    }

    public Task<IReadOnlyList<FinanceAccountDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FinanceAccountDocument>>(Stored.Values.ToList());
}

internal sealed class FakeTransactionRepository : IFinanceTransactionRepository
{
    public Dictionary<string, FinanceTransactionData> Stored { get; } = new(StringComparer.Ordinal);

    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceTransactionData> transactions, CancellationToken cancellationToken = default)
    {
        // The real repository rejects a negative amount; the fake does too, so a mapper bug fails loudly.
        if (transactions.Any(t => t.Amount < 0))
        {
            throw new ArgumentException("Transaction amounts must be positive.", nameof(transactions));
        }

        foreach (FinanceTransactionData transaction in transactions)
        {
            Stored[transaction.ProviderId] = transaction;
        }

        return Task.FromResult(transactions.Count);
    }

    public Task<IReadOnlyList<FinanceTransactionDocument>> GetOutflowsAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<FinanceTransactionData>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<FinanceTransactionDocument>> GetDocumentsAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Every call to <see cref="DeleteMissingAsync"/>, in order.</summary>
    public List<(string AccountId, string FromDay, string ToDay, string[] Keep)> Deletes { get; } = [];

    public Task<long> DeleteMissingAsync(string accountId, string fromDay, string toDay, IReadOnlyCollection<string> keepProviderIds, CancellationToken cancellationToken = default)
    {
        Deletes.Add((accountId, fromDay, toDay, keepProviderIds.ToArray()));
        string[] doomed = Stored.Values
            .Where(t => t.AccountId == accountId
                && string.CompareOrdinal(t.Date, fromDay) >= 0
                && string.CompareOrdinal(t.Date, toDay) <= 0
                && !keepProviderIds.Contains(t.ProviderId))
            .Select(t => t.ProviderId)
            .ToArray();
        foreach (string id in doomed)
        {
            Stored.Remove(id);
        }

        return Task.FromResult((long)doomed.Length);
    }

    public FinanceTransactionData Decrypt(FinanceTransactionDocument document) => throw new NotSupportedException();
}

internal sealed class FakeBillRepository : IFinanceBillRepository
{
    public Dictionary<string, FinanceBillDocument> Stored { get; } = new(StringComparer.Ordinal);

    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceBillDocument> bills, CancellationToken cancellationToken = default)
    {
        foreach (FinanceBillDocument bill in bills)
        {
            Stored[bill.ProviderId] = bill;
        }

        return Task.FromResult(bills.Count);
    }

    public Task<IReadOnlyList<FinanceBillDocument>> GetUnpaidDueBetweenAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<FinanceBillDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FakeInvestmentRepository : IFinanceInvestmentRepository
{
    public Dictionary<string, FinanceInvestmentDocument> Stored { get; } = new(StringComparer.Ordinal);

    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceInvestmentDocument> investments, CancellationToken cancellationToken = default)
    {
        foreach (FinanceInvestmentDocument investment in investments)
        {
            Stored[investment.ProviderId] = investment;
        }

        return Task.FromResult(investments.Count);
    }

    public Task<IReadOnlyList<FinanceInvestmentDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FinanceInvestmentDocument>>(Stored.Values.ToList());
}

internal sealed class FakeDailyRepository : IFinanceDailyRepository
{
    public Dictionary<string, FinanceDailyDocument> Stored { get; } = new(StringComparer.Ordinal);

    public Task<int> UpsertAsync(IReadOnlyCollection<FinanceDailyDocument> days, CancellationToken cancellationToken = default)
    {
        foreach (FinanceDailyDocument day in days)
        {
            Stored[day.Day] = day;
        }

        return Task.FromResult(days.Count);
    }

    public Task<IReadOnlyList<FinanceDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FinanceDailyDocument?> GetLatestAsync(string day, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class FakeSyncRunStore : ISyncRunStore
{
    public DateTimeOffset? LastSuccess { get; set; }

    public Task RecordAsync(SyncRun run, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<DateTimeOffset?> GetLastSuccessAsync(string source, CancellationToken cancellationToken = default) =>
        Task.FromResult(LastSuccess);

    public Task<IReadOnlyList<SyncRun>> GetRecentAsync(string source, int count, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SyncRun>>([]);
}

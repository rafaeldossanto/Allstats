using System.Net;
using System.Text;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Auth;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Health.Tests.Support;

/// <summary>The fictitious values of the tests. None is a secret or matches anything real.</summary>
internal static class TestValues
{
    public const string ClientId = "fake-client-id.example.com";
    public const string ClientSecret = "fake-client-secret";
    public const string RefreshToken = "fake-refresh-token";
    public const string NewRefreshToken = "fake-refresh-token-2";
    public const string AccessToken = "fake-access-token";
    public const string Code = "fake-code-0001";

    /// <summary>Text that must never appear in an error message or a status.</summary>
    public static readonly string[] Forbidden = [ClientId, ClientSecret, RefreshToken, NewRefreshToken, AccessToken, Code, "googleapis.com", "health.google"];
}

/// <summary>An in-memory secret store: only what a test sets exists.</summary>
internal sealed class FakeSecretStore : ISecretStore
{
    private readonly Dictionary<SecretKey, string> _values = [];

    public static FakeSecretStore Configured(bool refreshToken = true)
    {
        var store = new FakeSecretStore().With(SecretKey.GoogleClientId, TestValues.ClientId).With(SecretKey.GoogleClientSecret, TestValues.ClientSecret);
        return refreshToken ? store.With(SecretKey.GoogleRefreshToken, TestValues.RefreshToken) : store;
    }

    public FakeSecretStore With(SecretKey key, string value)
    {
        _values[key] = value;
        return this;
    }

    public string? Peek(SecretKey key) => _values.GetValueOrDefault(key);

    public SecretValue? Get(SecretKey key) => _values.TryGetValue(key, out string? value) ? new SecretValue(value) : null;

    public void Set(SecretKey key, string value) => _values[key] = value;

    public void Delete(SecretKey key) => _values.Remove(key);

    public bool IsConfigured(SecretKey key) => _values.ContainsKey(key);

    public SecretSource? GetSource(SecretKey key) => _values.ContainsKey(key) ? SecretSource.Vault : null;
}

/// <summary>One request the fake Google saw.</summary>
internal sealed record RecordedRequest(string Method, Uri Uri, string? Authorization, string Body)
{
    public string Host => Uri.Host;

    public string Path => Uri.AbsolutePath;

    public bool IsToken => Host == "oauth2.googleapis.com" && Path == "/token";

    public bool IsRevoke => Host == "oauth2.googleapis.com" && Path == "/revoke";

    public bool IsApi => Host == "health.googleapis.com";

    /// <summary>The form fields of a token or revoke request.</summary>
    public IReadOnlyDictionary<string, string> Form =>
        Body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length > 1 ? p[1].Replace('+', ' ') : ""), StringComparer.Ordinal);
}

/// <summary>A fake Google: one function answers every request, and every request is recorded. Nothing leaves the process.</summary>
internal sealed class FakeGoogleHandler : HttpMessageHandler
{
    private readonly object _gate = new();
    private readonly List<RecordedRequest> _requests = [];

    public Func<RecordedRequest, HttpResponseMessage> Respond { get; set; } = request => request.IsToken ? Token() : Json("{}");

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

    public IReadOnlyList<RecordedRequest> Api => Requests.Where(r => r.IsApi).ToList();

    public IReadOnlyList<RecordedRequest> Tokens => Requests.Where(r => r.IsToken).ToList();

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Token(string? refreshToken = null, int expiresIn = 3600, string? scopes = null)
    {
        scopes ??= string.Join(' ', GoogleOAuth.Scopes);
        string refresh = refreshToken is null ? "" : $",\"refresh_token\":\"{refreshToken}\"";
        return Json($"{{\"access_token\":\"{TestValues.AccessToken}\",\"expires_in\":{expiresIn},\"token_type\":\"Bearer\",\"scope\":\"{scopes}\"{refresh}}}");
    }

    public static HttpResponseMessage InvalidGrant() => Json("""{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""", HttpStatusCode.BadRequest);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), body);
        lock (_gate)
        {
            _requests.Add(recorded);
        }

        return Respond(recorded);
    }
}

/// <summary>A handler that throws, to simulate the network failing.</summary>
internal sealed class ThrowingHandler(Func<CancellationToken, Exception> exception) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw exception(cancellationToken);
}

/// <summary>No delay between requests.</summary>
internal sealed class NoPacer : IRequestPacer
{
    public Task WaitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class FakeHealthDailyRepository : IHealthDailyRepository
{
    public Dictionary<string, HealthDailyDocument> Stored { get; } = [];

    public int Upserts { get; private set; }

    public Task<int> UpsertAsync(IReadOnlyCollection<HealthDailyDocument> days, CancellationToken cancellationToken = default)
    {
        Upserts++;
        foreach (HealthDailyDocument day in days)
        {
            Stored[day.Day] = day;
        }

        return Task.FromResult(days.Count);
    }

    public Task<IReadOnlyList<HealthDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HealthDailyDocument>>(Stored.Values
            .Where(d => string.CompareOrdinal(d.Day, fromDay) >= 0 && string.CompareOrdinal(d.Day, toDay) <= 0)
            .OrderBy(d => d.Day, StringComparer.Ordinal).ToList());
}

internal sealed class FakeHealthRollupRepository : IHealthRollupRepository
{
    public Dictionary<(string DataType, string Day), HealthRollupDocument> Stored { get; } = [];

    public Task<int> UpsertAsync(IReadOnlyCollection<HealthRollupDocument> rollups, CancellationToken cancellationToken = default)
    {
        foreach (HealthRollupDocument rollup in rollups)
        {
            Stored[(rollup.DataType, rollup.Day)] = rollup;
        }

        return Task.FromResult(rollups.Count);
    }

    public Task<IReadOnlyList<HealthRollupDocument>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HealthRollupDocument>>(Stored.Values
            .Where(d => d.DataType == dataType && string.CompareOrdinal(d.Day, fromDay) >= 0 && string.CompareOrdinal(d.Day, toDay) <= 0)
            .OrderBy(d => d.Day, StringComparer.Ordinal).ToList());
}

internal sealed class FakeHealthIntradayRepository : IHealthIntradayRepository
{
    public Dictionary<(string DataType, string Day), HealthIntradayDocument> Stored { get; } = [];

    public Task<int> UpsertAsync(IReadOnlyCollection<HealthIntradayDocument> days, CancellationToken cancellationToken = default)
    {
        foreach (HealthIntradayDocument day in days)
        {
            Stored[(day.DataType, day.Day)] = day;
        }

        return Task.FromResult(days.Count);
    }

    public Task<IReadOnlyList<HealthIntradayDocument>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HealthIntradayDocument>>(Stored.Values
            .Where(d => d.DataType == dataType && string.CompareOrdinal(d.Day, fromDay) >= 0 && string.CompareOrdinal(d.Day, toDay) <= 0)
            .OrderBy(d => d.Day, StringComparer.Ordinal).ToList());
}

internal sealed class FakeHealthPointRepository : IHealthPointRepository
{
    public Dictionary<(string DataType, string Day), HealthPointsData> Stored { get; } = [];

    public Task<int> UpsertAsync(IReadOnlyCollection<HealthPointsData> days, CancellationToken cancellationToken = default)
    {
        foreach (HealthPointsData day in days)
        {
            Stored[(day.DataType, day.Day)] = day;
        }

        return Task.FromResult(days.Count);
    }

    public Task<IReadOnlyList<HealthPointsData>> GetRangeAsync(string dataType, string fromDay, string toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HealthPointsData>>(Stored.Values
            .Where(d => d.DataType == dataType && string.CompareOrdinal(d.Day, fromDay) >= 0 && string.CompareOrdinal(d.Day, toDay) <= 0)
            .OrderBy(d => d.Day, StringComparer.Ordinal).ToList());
}

internal sealed class FakeSyncRunStore : ISyncRunStore
{
    public DateTimeOffset? LastSuccess { get; set; }

    public Task RecordAsync(SyncRun run, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<DateTimeOffset?> GetLastSuccessAsync(string source, CancellationToken cancellationToken = default) => Task.FromResult(LastSuccess);

    public Task<IReadOnlyList<SyncRun>> GetRecentAsync(string source, int count, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SyncRun>>([]);
}

internal sealed class FakeSettingsStore(AllstatsSettings? current = null) : ISettingsStore
{
    public AllstatsSettings Current { get; private set; } = current ?? new AllstatsSettings();

    public event EventHandler<AllstatsSettings>? Changed
    {
        add { }
        remove { }
    }

    public Task SaveAsync(AllstatsSettings settings, CancellationToken cancellationToken = default)
    {
        Current = settings;
        return Task.CompletedTask;
    }

    public void Reload()
    {
    }
}

/// <summary>Everything a collector test needs, wired by hand (no DI, no network, no vault, no database).</summary>
internal sealed class Rig : IDisposable
{
    public Rig(FakeSecretStore? secrets = null, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        Secrets = secrets ?? FakeSecretStore.Configured();
        Time = new FakeTimeProvider(now ?? new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero));
        Time.SetLocalTimeZone(zone ?? TimeZoneInfo.Utc);
        Handler = new FakeGoogleHandler();
        Handler.Respond = DefaultAnswer;
        Oauth = new GoogleOAuthClient(new HttpClient(Handler), Time);
        Tokens = new GoogleAccessTokenProvider(Secrets, Oauth, Time);
        Client = new GoogleHealthClient(new HttpClient(Handler) { BaseAddress = GoogleHealthClient.BaseAddress }, Tokens, new NoPacer(), Time);
        Daily = new FakeHealthDailyRepository();
        Runs = new FakeSyncRunStore();
        Rollups = new FakeHealthRollupRepository();
        Intraday = new FakeHealthIntradayRepository();
        Points = new FakeHealthPointRepository();
        Collector = new HealthCollector(Client, Tokens, Daily, Rollups, Intraday, Points, Runs);
    }

    public FakeSecretStore Secrets { get; }

    public FakeTimeProvider Time { get; }

    public FakeGoogleHandler Handler { get; }

    public GoogleOAuthClient Oauth { get; }

    public GoogleAccessTokenProvider Tokens { get; }

    public GoogleHealthClient Client { get; }

    public FakeHealthDailyRepository Daily { get; }

    public FakeSyncRunStore Runs { get; }

    public FakeHealthRollupRepository Rollups { get; }

    public FakeHealthIntradayRepository Intraday { get; }

    public FakeHealthPointRepository Points { get; }

    public HealthCollector Collector { get; }

    public CollectionContext Context(AllstatsSettings? settings = null) =>
        new(settings ?? new AllstatsSettings(), Time, Time.GetUtcNow(), CollectionTrigger.Scheduled);

    public Task<int> RunAsync() => Collector.CollectAsync(Context(), TestContext.Current.CancellationToken);

    public void Dispose() => Tokens.Dispose();

    /// <summary>Token endpoint: a fresh access token. API: an empty roll-up or list, so each test overrides what it cares about.</summary>
    private static HttpResponseMessage DefaultAnswer(RecordedRequest request) =>
        request.IsToken ? FakeGoogleHandler.Token() : FakeGoogleHandler.Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

    public static string Rollup(string valueProperty, string valueJson, params (int Y, int M, int D)[] days) =>
        "{\"rollupDataPoints\":[" + string.Join(',', days.Select(d =>
            $"{{\"civilStartTime\":{{\"date\":{{\"year\":{d.Y},\"month\":{d.M},\"day\":{d.D}}},\"time\":{{}}}},"
            + $"\"civilEndTime\":{{\"date\":{{\"year\":{d.Y},\"month\":{d.M},\"day\":{d.D}}},\"time\":{{\"hours\":23,\"minutes\":59,\"seconds\":59}}}},"
            + $"\"{valueProperty}\":{valueJson}}}")) + "]}";
}

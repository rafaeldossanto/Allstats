using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Allstats.Core.Collection;
using Allstats.Core.Config;

namespace Allstats.Sources.Finance.Pluggy;

/// <summary>
/// HTTP access to Pluggy (<c>https://api.pluggy.ai</c>). Handles the <c>apiKey</c>, pagination and error translation, and knows
/// nothing about Allstats's documents (<see cref="PluggyMapper"/> does the conversion). Translated from the Wallet's
/// <c>PluggyClient</c>.
/// <para>
/// The <c>apiKey</c> lives 2 hours; it is kept only in memory and renewed a few minutes before it expires. Every failure is a
/// <see cref="CollectorException"/> with a fixed message: no URL, id, amount or response content ever goes in a message, and
/// this class does not log.
/// </para>
/// </summary>
internal sealed class PluggyClient
{
    /// <summary>Pluggy's API address.</summary>
    public static readonly Uri BaseAddress = new("https://api.pluggy.ai");

    /// <summary>The per-request timeout the DI registration sets on the <see cref="HttpClient"/> (the Wallet's 10 s).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private const string ApiKeyHeader = "X-API-KEY";
    private const int PageSize = 500;
    private const int MaxPages = 1000;
    private static readonly TimeSpan ApiKeyLifetime = TimeSpan.FromHours(2);
    private static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private CachedApiKey? _cached;

    /// <summary>Creates the client over an <see cref="HttpClient"/> whose <c>BaseAddress</c> is <see cref="BaseAddress"/>.</summary>
    public PluggyClient(HttpClient http, ISecretStore secrets, TimeProvider time)
    {
        _http = http;
        _secrets = secrets;
        _time = time;
    }

    /// <summary>Throws <see cref="CollectorErrorKind.NotConfigured"/> when the Client ID or Client Secret is missing.</summary>
    public void EnsureConfigured()
    {
        if (!_secrets.IsConfigured(SecretKey.PluggyClientId) || !_secrets.IsConfigured(SecretKey.PluggyClientSecret))
        {
            throw new CollectorException(CollectorErrorKind.NotConfigured, "As credenciais da Pluggy não estão configuradas.");
        }
    }

    /// <summary><c>GET /items/{id}</c>.</summary>
    public async Task<PluggyItem> GetItemAsync(string itemId, CancellationToken cancellationToken) =>
        await GetAsync<PluggyItem>($"/items/{Uri.EscapeDataString(itemId)}", refusedAsNull: false, cancellationToken).ConfigureAwait(false)
        ?? throw Unexpected();

    /// <summary><c>GET /accounts?itemId=</c>, every page.</summary>
    public async Task<IReadOnlyList<PluggyAccount>> GetAccountsAsync(string itemId, CancellationToken cancellationToken) =>
        await GetAllPagesAsync<PluggyAccount>("/accounts", ("itemId", itemId), refusedAsNull: false, cancellationToken).ConfigureAwait(false)
        ?? throw Unexpected();

    /// <summary>
    /// <c>GET /bills?accountId=</c>, every page. <c>null</c> when Pluggy refuses the product (HTTP 403 with a valid key), which
    /// is not a reason to fail the whole collection (the Wallet's rule of 2026-12-01).
    /// </summary>
    public Task<IReadOnlyList<PluggyBill>?> GetBillsAsync(string accountId, CancellationToken cancellationToken) =>
        GetAllPagesAsync<PluggyBill>("/bills", ("accountId", accountId), refusedAsNull: true, cancellationToken);

    /// <summary><c>GET /investments?itemId=</c>, every page. <c>null</c> when Pluggy refuses the product, as for bills.</summary>
    public Task<IReadOnlyList<PluggyInvestment>?> GetInvestmentsAsync(string itemId, CancellationToken cancellationToken) =>
        GetAllPagesAsync<PluggyInvestment>("/investments", ("itemId", itemId), refusedAsNull: true, cancellationToken);

    /// <summary>
    /// <c>GET /v2/transactions</c> with <c>accountId</c>, <c>dateFrom</c> and <c>dateTo</c> and cursor pagination (<c>after</c>).
    /// The page-based endpoint is deprecated: offsets shift when transactions are inserted during the sweep.
    /// </summary>
    public async Task<IReadOnlyList<PluggyTransaction>> GetTransactionsAsync(
        string accountId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var transactions = new List<PluggyTransaction>();
        string? after = null;
        for (int page = 0; page < MaxPages; page++)
        {
            var query = new List<(string Name, string Value)>
            {
                ("accountId", accountId),
                ("dateFrom", DayKey.ToText(from)),
                ("dateTo", DayKey.ToText(to)),
            };
            if (after is not null)
            {
                query.Add(("after", after));
            }

            PluggyCursorPage<PluggyTransaction> response =
                await GetAsync<PluggyCursorPage<PluggyTransaction>>(BuildPath("/v2/transactions", query), refusedAsNull: false, cancellationToken).ConfigureAwait(false)
                ?? throw Unexpected();
            if (response.Results is not null)
            {
                transactions.AddRange(response.Results);
            }

            string? next = AfterCursorOf(response.Next);
            if (next is null)
            {
                return transactions;
            }

            if (next == after)
            {
                throw Unexpected();
            }

            after = next;
        }

        throw Unexpected();
    }

    private async Task<IReadOnlyList<T>?> GetAllPagesAsync<T>(
        string path, (string Name, string Value) filter, bool refusedAsNull, CancellationToken cancellationToken)
    {
        var results = new List<T>();
        int page = 1;
        int totalPages;
        do
        {
            string url = BuildPath(path, [filter, ("page", page.ToString(CultureInfo.InvariantCulture)), ("pageSize", PageSize.ToString(CultureInfo.InvariantCulture))]);
            PluggyPage<T>? response = await GetAsync<PluggyPage<T>>(url, refusedAsNull, cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                return null;
            }

            if (response.Results is not null)
            {
                results.AddRange(response.Results);
            }

            totalPages = response.TotalPages ?? 1;
            page++;
        }
        while (page <= totalPages && page <= MaxPages);

        return results;
    }

    // Values are escaped strictly: a base64 cursor has '+' and '/', and a literal '+' would arrive at Pluggy as a space.
    private static string BuildPath(string path, IEnumerable<(string Name, string Value)> query) =>
        path + "?" + string.Join('&', query.Select(q => $"{q.Name}={Uri.EscapeDataString(q.Value)}"));

    private static string? AfterCursorOf(string? next)
    {
        if (string.IsNullOrEmpty(next))
        {
            return null;
        }

        int mark = next.IndexOf('?', StringComparison.Ordinal);
        if (mark < 0)
        {
            return null;
        }

        string? after = HttpUtility.ParseQueryString(next[(mark + 1)..])["after"];
        return string.IsNullOrEmpty(after) ? null : after;
    }

    /// <summary>One retry with a fresh apiKey when Pluggy answers 401: the key may have been revoked early.</summary>
    private async Task<T?> GetAsync<T>(string relativeUrl, bool refusedAsNull, CancellationToken cancellationToken)
        where T : class
    {
        for (int attempt = 0; ; attempt++)
        {
            string apiKey = await ApiKeyAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            request.Headers.Add(ApiKeyHeader, apiKey);

            (HttpStatusCode status, T? body, TimeSpan? retryAfter) = await SendAsync<T>(request, cancellationToken).ConfigureAwait(false);
            if (status == HttpStatusCode.Unauthorized && attempt == 0)
            {
                Forget(apiKey);
                continue;
            }

            if (status == HttpStatusCode.Forbidden && refusedAsNull)
            {
                return null;
            }

            ThrowForStatus(status, retryAfter);
            return body ?? throw Unexpected();
        }
    }

    private async Task<(HttpStatusCode Status, T? Body, TimeSpan? RetryAfter)> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            TimeSpan? retryAfter = RetryAfterOf(response);
            if (!response.IsSuccessStatusCode)
            {
                return (response.StatusCode, null, retryAfter);
            }

            T? body = await response.Content.ReadFromJsonAsync<T>(PluggyJson.Options, cancellationToken).ConfigureAwait(false);
            return (response.StatusCode, body, retryAfter);
        }
        catch (JsonException)
        {
            // The message of a JsonException can quote the content, so it is not propagated.
            throw Unexpected();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Network failure, or HttpClient's own timeout (a cancellation the caller did not ask for).
            throw new CollectorException(CollectorErrorKind.Network, "Não foi possível falar com a Pluggy.");
        }
    }

    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        System.Net.Http.Headers.RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - _time.GetUtcNow() : null);
        return wait is { } value && value < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private static void ThrowForStatus(HttpStatusCode status, TimeSpan? retryAfter)
    {
        int code = (int)status;
        if (code is >= 200 and < 300)
        {
            return;
        }

        throw status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new CollectorException(CollectorErrorKind.Unauthorized, "A Pluggy recusou o acesso. Confira o Client ID e o Client Secret."),
            HttpStatusCode.TooManyRequests =>
                new CollectorException(CollectorErrorKind.RateLimited, "A Pluggy pediu para esperar antes de uma nova leitura.", retryAfter),
            _ when code >= 500 => new CollectorException(CollectorErrorKind.ProviderError, "A Pluggy está com problemas no momento."),
            _ => new CollectorException(CollectorErrorKind.ProviderError, "A Pluggy recusou a consulta."),
        };
    }

    private static CollectorException Unexpected() =>
        new(CollectorErrorKind.ProviderError, "A Pluggy devolveu uma resposta inesperada.");

    private async Task<string> ApiKeyAsync(CancellationToken cancellationToken)
    {
        CachedApiKey? cached = Volatile.Read(ref _cached);
        if (cached is not null && cached.IsValidAt(_time.GetUtcNow()))
        {
            return cached.Value;
        }

        await _authLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cached = Volatile.Read(ref _cached);
            if (cached is not null && cached.IsValidAt(_time.GetUtcNow()))
            {
                return cached.Value;
            }

            string apiKey = await AuthenticateAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _cached, new CachedApiKey(apiKey, _time.GetUtcNow() + ApiKeyLifetime - RenewalMargin));
            return apiKey;
        }
        finally
        {
            _authLock.Release();
        }
    }

    private async Task<string> AuthenticateAsync(CancellationToken cancellationToken)
    {
        SecretValue? clientId = _secrets.Get(SecretKey.PluggyClientId);
        SecretValue? clientSecret = _secrets.Get(SecretKey.PluggyClientSecret);
        if (clientId is null || clientSecret is null)
        {
            throw new CollectorException(CollectorErrorKind.NotConfigured, "As credenciais da Pluggy não estão configuradas.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth")
        {
            Content = JsonContent.Create(new PluggyAuthRequest(clientId.Reveal(), clientSecret.Reveal(), NonExpiring: false), options: PluggyJson.Options),
        };
        (HttpStatusCode status, PluggyAuthResponse? body, TimeSpan? retryAfter) =
            await SendAsync<PluggyAuthResponse>(request, cancellationToken).ConfigureAwait(false);
        ThrowForStatus(status, retryAfter);
        return string.IsNullOrEmpty(body?.ApiKey) ? throw Unexpected() : body.ApiKey;
    }

    private void Forget(string rejectedApiKey)
    {
        CachedApiKey? cached = Volatile.Read(ref _cached);
        if (cached is not null && cached.Value == rejectedApiKey)
        {
            Interlocked.CompareExchange(ref _cached, null, cached);
        }
    }

    // A class without a ToString of its own on purpose: it holds a secret.
    private sealed class CachedApiKey(string value, DateTimeOffset validUntil)
    {
        public string Value { get; } = value;

        public bool IsValidAt(DateTimeOffset now) => validUntil > now;
    }
}

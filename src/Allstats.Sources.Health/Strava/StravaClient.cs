using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Auth;

namespace Allstats.Sources.Health.Strava;

/// <summary>
/// The read budget Strava reports in its response headers (<c>X-ReadRateLimit-Usage</c> and <c>-Limit</c>, or the overall
/// <c>X-RateLimit-*</c>): "15-minute,daily". Unknown until the first answer.
/// </summary>
internal sealed record StravaRateBudget(int ShortUsage, int ShortLimit, int DailyUsage, int DailyLimit)
{
    /// <summary>Requests kept in reserve in the 15-minute window.</summary>
    public const int ShortReserve = 10;

    /// <summary>Requests kept in reserve in the day.</summary>
    public const int DailyReserve = 50;

    /// <summary>Whether a run should stop the optional reads (the history backfill) now.</summary>
    public bool NearLimit => ShortUsage >= ShortLimit - ShortReserve || DailyUsage >= DailyLimit - DailyReserve;
}

/// <summary>
/// The Strava API v3 (<c>https://www.strava.com/api/v3/</c>) over <see cref="HttpClient"/>, read-only: the athlete, its totals
/// and zones, the activity list, an activity's detail and its streams. It returns raw JSON; mapping is
/// <see cref="StravaMapper"/>'s job. Failures that stop the run are a <see cref="CollectorException"/> with fixed Portuguese text;
/// no message carries a value, a URL, a token or response content.
/// </summary>
internal sealed class StravaClient
{
    /// <summary>The API's address.</summary>
    public static readonly Uri BaseAddress = new("https://www.strava.com/api/v3/");

    /// <summary>The per-request timeout the DI registration sets.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The largest page of the activity list.</summary>
    public const int MaxPageSize = 200;

    /// <summary>The stream types asked for.</summary>
    public const string StreamKeys = "time,distance,latlng,altitude,velocity_smooth,heartrate,cadence,watts,temp,moving,grade_smooth";

    private readonly HttpClient _http;
    private readonly StravaAccessTokenProvider _tokens;
    private readonly IRequestPacer _pacer;
    private readonly TimeProvider _time;

    public StravaClient(HttpClient http, StravaAccessTokenProvider tokens, IRequestPacer pacer, TimeProvider time)
    {
        _http = http;
        _tokens = tokens;
        _pacer = pacer;
        _time = time;
    }

    /// <summary>The budget of the last answer, or <c>null</c> before one came or when it had no rate headers.</summary>
    public StravaRateBudget? Budget { get; private set; }

    /// <summary><c>GET athlete</c>: the profile, with shoes and bikes.</summary>
    public async Task<JsonElement> GetAthleteAsync(CancellationToken cancellationToken) =>
        await SendAsync("athlete", optional: false, cancellationToken).ConfigureAwait(false) ?? default;

    /// <summary><c>GET athletes/{id}/stats</c>: recent, year and all-time totals. <c>null</c> when refused.</summary>
    public Task<JsonElement?> GetStatsAsync(long athleteId, CancellationToken cancellationToken) =>
        SendAsync($"athletes/{athleteId.ToString(CultureInfo.InvariantCulture)}/stats", optional: true, cancellationToken);

    /// <summary><c>GET athlete/zones</c>: heart-rate and power zones (needs <c>profile:read_all</c>). <c>null</c> when refused.</summary>
    public Task<JsonElement?> GetZonesAsync(CancellationToken cancellationToken) =>
        SendAsync("athlete/zones", optional: true, cancellationToken);

    /// <summary><c>GET athlete/activities</c>: one page, newest first, optionally only after an instant.</summary>
    public async Task<IReadOnlyList<JsonElement>> ListActivitiesAsync(DateTimeOffset? after, int page, int perPage, CancellationToken cancellationToken)
    {
        string path = $"athlete/activities?page={page.ToString(CultureInfo.InvariantCulture)}&per_page={perPage.ToString(CultureInfo.InvariantCulture)}";
        if (after is { } since)
        {
            path += "&after=" + since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }

        JsonElement? answer = await SendAsync(path, optional: false, cancellationToken).ConfigureAwait(false);
        return answer is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().ToList() : [];
    }

    /// <summary><c>GET activities/{id}</c>: the detail (splits, laps, best efforts, segment efforts). <c>null</c> when gone or refused.</summary>
    public Task<JsonElement?> GetActivityAsync(long activityId, CancellationToken cancellationToken) =>
        SendAsync($"activities/{activityId.ToString(CultureInfo.InvariantCulture)}?include_all_efforts=true", optional: true, cancellationToken);

    /// <summary><c>GET activities/{id}/streams</c> keyed by type. <c>null</c> when there are none or it was refused.</summary>
    public Task<JsonElement?> GetStreamsAsync(long activityId, CancellationToken cancellationToken) =>
        SendAsync($"activities/{activityId.ToString(CultureInfo.InvariantCulture)}/streams?keys={StreamKeys}&key_by_type=true", optional: true, cancellationToken);

    /// <summary>How long a 429 asked to wait: <c>Retry-After</c>, or the end of the current 15-minute window.</summary>
    public static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider time)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - time.GetUtcNow() : null);
        if (wait is null)
        {
            // Strava's short window restarts every quarter hour (0, 15, 30, 45).
            DateTimeOffset now = time.GetUtcNow();
            int minutes = 15 - (now.Minute % 15);
            wait = TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(now.Second);
        }

        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private async Task<JsonElement?> SendAsync(string path, bool optional, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            string accessToken;
            try
            {
                accessToken = await _tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OAuthException ex)
            {
                throw AuthFailure(ex);
            }

            await _pacer.WaitAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            try
            {
                using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                ReadBudget(response);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    _tokens.DropAccessToken(); // an access token can be cut short: renew once and try again
                    continue;
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (optional && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                {
                    return null;
                }

                ThrowForStatus(response);
                using JsonDocument document = JsonDocument.Parse(body);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new CollectorException(CollectorErrorKind.ProviderError, "O Strava devolveu uma resposta inesperada.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new CollectorException(CollectorErrorKind.Network, "Não foi possível falar com o Strava.");
            }
        }
    }

    private void ThrowForStatus(HttpResponseMessage response)
    {
        int code = (int)response.StatusCode;
        if (code is >= 200 and < 300)
        {
            return;
        }

        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new CollectorException(CollectorErrorKind.Unauthorized, StravaOAuth.SignInAgainMessage),
            HttpStatusCode.Forbidden => new CollectorException(
                CollectorErrorKind.Unauthorized, "O Strava recusou o acesso. Entre de novo e deixe marcada a leitura de todas as atividades."),
            HttpStatusCode.TooManyRequests => new CollectorException(
                CollectorErrorKind.RateLimited, "O Strava pediu para esperar antes de uma nova leitura.", RetryAfter(response, _time)),
            _ when code >= 500 => new CollectorException(CollectorErrorKind.ProviderError, "O Strava está com problemas no momento."),
            _ => new CollectorException(CollectorErrorKind.ProviderError, "O Strava recusou a consulta."),
        };
    }

    private void ReadBudget(HttpResponseMessage response)
    {
        (int, int)? usage = Pair(response, "X-ReadRateLimit-Usage") ?? Pair(response, "X-RateLimit-Usage");
        (int, int)? limit = Pair(response, "X-ReadRateLimit-Limit") ?? Pair(response, "X-RateLimit-Limit");
        if (usage is { } u && limit is { } l && l.Item1 > 0 && l.Item2 > 0)
        {
            Budget = new StravaRateBudget(u.Item1, l.Item1, u.Item2, l.Item2);
        }
    }

    private static (int, int)? Pair(HttpResponseMessage response, string header)
    {
        if (!response.Headers.TryGetValues(header, out IEnumerable<string>? values))
        {
            return null;
        }

        string[] parts = string.Join(',', values).Split(',', StringSplitOptions.TrimEntries);
        return parts.Length >= 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int first)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int second)
            ? (first, second)
            : null;
    }

    private static CollectorException AuthFailure(OAuthException ex) => ex.Failure switch
    {
        OAuthFailure.NotConfigured => new CollectorException(CollectorErrorKind.NotConfigured, ex.Message),
        OAuthFailure.NeedsSignIn => new CollectorException(CollectorErrorKind.Unauthorized, ex.Message),
        OAuthFailure.Network => new CollectorException(CollectorErrorKind.Network, ex.Message),
        OAuthFailure.RateLimited => new CollectorException(CollectorErrorKind.RateLimited, ex.Message, ex.RetryAfter),
        _ => new CollectorException(CollectorErrorKind.ProviderError, ex.Message),
    };
}

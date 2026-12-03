using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Cockpit.Core.Collection;
using Cockpit.Sources.Health.Auth;

namespace Cockpit.Sources.Health.Api;

/// <summary>
/// Spaces the requests of one run out, because the API limits requests per user. Time comes from <see cref="TimeProvider"/>,
/// so tests use a no-op pacer or a fake clock instead of real delays.
/// </summary>
internal interface IRequestPacer
{
    /// <summary>Returns when the next request may start.</summary>
    Task WaitAsync(CancellationToken cancellationToken);
}

/// <summary>Keeps at least <see cref="Spacing"/> between the starts of two requests.</summary>
internal sealed class RequestPacer : IRequestPacer
{
    /// <summary>The minimum gap between two requests (4 requests per second at most, under the 5 per second the plan assumes).</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private DateTimeOffset _next = DateTimeOffset.MinValue;

    public RequestPacer(TimeProvider time) => _time = time;

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            DateTimeOffset start = now > _next ? now : _next;
            _next = start + Spacing;
            wait = start - now;
        }

        return wait > TimeSpan.Zero ? Task.Delay(wait, _time, cancellationToken) : Task.CompletedTask;
    }
}

/// <summary>The points of a list read, and whether every page was read (<c>false</c> when <see cref="GoogleHealthClient.MaxPages"/> cut it short).</summary>
internal sealed record PointList(IReadOnlyList<JsonElement> Points, bool Complete);

/// <summary>The API refused one data type (not found, bad request) but the others may work.</summary>
internal sealed class MetricUnavailableException : Exception
{
    public MetricUnavailableException()
        : base("O Google recusou a consulta de uma das métricas.")
    {
    }
}

/// <summary>
/// The Google Health API (<c>https://health.googleapis.com/v4</c>) over <see cref="HttpClient"/>: the daily roll-up and the
/// windowed roll-up of the types that have them, and the <c>dataPoints</c> list (or <c>:reconcile</c>) for the points. It returns the raw JSON points; mapping them to
/// metrics is <see cref="HealthMapper"/>'s job. Failures that stop the run are a <see cref="CollectorException"/> with a
/// fixed Portuguese message. No message and no log carries a value, a URL, a token or response content.
/// </summary>
internal sealed class GoogleHealthClient
{
    /// <summary>The API's address.</summary>
    public static readonly Uri BaseAddress = new("https://health.googleapis.com/");

    /// <summary>The per-request timeout the DI registration sets.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The most pages one read follows.</summary>
    public const int MaxPages = 20;

    /// <summary>The API's largest page (lists and roll-ups; sessions are capped lower by the API).</summary>
    public const int MaxPageSize = 10_000;

    private readonly HttpClient _http;
    private readonly GoogleAccessTokenProvider _tokens;
    private readonly IRequestPacer _pacer;
    private readonly TimeProvider _time;

    public GoogleHealthClient(HttpClient http, GoogleAccessTokenProvider tokens, IRequestPacer pacer, TimeProvider time)
    {
        _http = http;
        _tokens = tokens;
        _pacer = pacer;
        _time = time;
    }

    /// <summary>
    /// <c>POST users/me/dataTypes/{type}/dataPoints:dailyRollUp</c> with one-day windows from <paramref name="from"/> to
    /// <paramref name="toInclusive"/> (at most 90 days). Returns the <c>rollupDataPoints</c>.
    /// </summary>
    public async Task<IReadOnlyList<JsonElement>> DailyRollUpAsync(string dataType, DateOnly from, DateOnly toInclusive, CancellationToken cancellationToken)
    {
        var points = new List<JsonElement>();
        string? pageToken = null;
        for (int page = 0; page < MaxPages; page++)
        {
            string body = RollUpBody(from, toInclusive.AddDays(1), pageToken);
            JsonElement answer = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, $"v4/users/me/dataTypes/{dataType}/dataPoints:dailyRollUp")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                },
                cancellationToken).ConfigureAwait(false);

            AddItems(answer, "rollupDataPoints", points);
            pageToken = NextPage(answer);
            if (pageToken is null)
            {
                break;
            }
        }

        return points;
    }

    /// <summary>
    /// <c>POST users/me/dataTypes/{type}/dataPoints:rollUp</c> over the physical range [<paramref name="start"/>,
    /// <paramref name="end"/>) in windows of <paramref name="window"/> (the API's limit is 14 or 90 days per request, by type).
    /// Returns the <c>rollupDataPoints</c>; a window without data has no value field.
    /// </summary>
    public async Task<IReadOnlyList<JsonElement>> RollUpAsync(string dataType, DateTimeOffset start, DateTimeOffset end, TimeSpan window, CancellationToken cancellationToken)
    {
        var points = new List<JsonElement>();
        string? pageToken = null;
        for (int page = 0; page < MaxPages; page++)
        {
            string body = WindowBody(start, end, window, pageToken);
            JsonElement answer = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, $"v4/users/me/dataTypes/{dataType}/dataPoints:rollUp")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                },
                cancellationToken).ConfigureAwait(false);

            AddItems(answer, "rollupDataPoints", points);
            pageToken = NextPage(answer);
            if (pageToken is null)
            {
                break;
            }
        }

        return points;
    }

    /// <summary>
    /// <c>GET users/me/dataTypes/{type}/dataPoints</c> (or <c>:reconcile</c>) with a <paramref name="filter"/>, following
    /// <c>nextPageToken</c> up to <see cref="MaxPages"/> pages. Returns the <c>dataPoints</c> and whether every page was read.
    /// </summary>
    public async Task<PointList> ListAsync(string dataType, string filter, int pageSize, bool reconcile, CancellationToken cancellationToken)
    {
        var points = new List<JsonElement>();
        string? pageToken = null;
        string path = $"v4/users/me/dataTypes/{dataType}/dataPoints" + (reconcile ? ":reconcile" : "");
        for (int page = 0; page < MaxPages; page++)
        {
            string query = "?filter=" + Uri.EscapeDataString(filter) + "&pageSize=" + pageSize.ToString(CultureInfo.InvariantCulture)
                + (pageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
            JsonElement answer = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path + query), cancellationToken).ConfigureAwait(false);

            AddItems(answer, "dataPoints", points);
            pageToken = NextPage(answer);
            if (pageToken is null)
            {
                return new PointList(points, Complete: true);
            }
        }

        return new PointList(points, Complete: false);
    }

    private static string WindowBody(DateTimeOffset start, DateTimeOffset end, TimeSpan window, string? pageToken)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("range");
            writer.WriteString("startTime", start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteString("endTime", end.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
            writer.WriteString("windowSize", ((long)window.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s");
            writer.WriteNumber("pageSize", MaxPageSize);
            if (pageToken is not null)
            {
                writer.WriteString("pageToken", pageToken);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string RollUpBody(DateOnly from, DateOnly toExclusive, string? pageToken)
    {
        // Verified in Google's examples: civil date and time of day, "end" exclusive, one-day windows.
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("range");
            WriteCivil(writer, "start", from);
            WriteCivil(writer, "end", toExclusive);
            writer.WriteEndObject();
            writer.WriteNumber("windowSizeDays", 1);
            if (pageToken is not null)
            {
                writer.WriteString("pageToken", pageToken);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCivil(Utf8JsonWriter writer, string name, DateOnly date)
    {
        writer.WriteStartObject(name);
        writer.WriteStartObject("date");
        writer.WriteNumber("year", date.Year);
        writer.WriteNumber("month", date.Month);
        writer.WriteNumber("day", date.Day);
        writer.WriteEndObject();
        writer.WriteStartObject("time");
        writer.WriteNumber("hours", 0);
        writer.WriteNumber("minutes", 0);
        writer.WriteNumber("seconds", 0);
        writer.WriteNumber("nanos", 0);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void AddItems(JsonElement answer, string property, List<JsonElement> into)
    {
        if (answer.ValueKind == JsonValueKind.Object
            && answer.TryGetProperty(property, out JsonElement items) && items.ValueKind == JsonValueKind.Array)
        {
            into.AddRange(items.EnumerateArray().Select(i => i.Clone()));
        }
    }

    private static string? NextPage(JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Object
        && answer.TryGetProperty("nextPageToken", out JsonElement token) && token.ValueKind == JsonValueKind.String
        && !string.IsNullOrEmpty(token.GetString())
            ? token.GetString()
            : null;

    private async Task<JsonElement> SendAsync(Func<HttpRequestMessage> create, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            string accessToken;
            try
            {
                accessToken = await _tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (GoogleAuthException ex)
            {
                throw AuthFailure(ex);
            }

            await _pacer.WaitAsync(cancellationToken).ConfigureAwait(false);
            using HttpRequestMessage request = create();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            try
            {
                using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    _tokens.DropAccessToken(); // an access token can be cut short: renew once and try again
                    continue;
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                ThrowForStatus(response, body);
                using JsonDocument document = JsonDocument.Parse(body);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                // A JsonException message can quote the content, so it is not propagated.
                throw new CollectorException(CollectorErrorKind.ProviderError, "O Google Health devolveu uma resposta inesperada.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new CollectorException(CollectorErrorKind.Network, "Não foi possível falar com o Google Health.");
            }
        }
    }

    private void ThrowForStatus(HttpResponseMessage response, string body)
    {
        int code = (int)response.StatusCode;
        if (code is >= 200 and < 300)
        {
            return;
        }

        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                throw new CollectorException(CollectorErrorKind.Unauthorized, "O Google recusou o acesso. Entre de novo com a conta do Google.");
            case HttpStatusCode.Forbidden:
                throw new CollectorException(
                    CollectorErrorKind.Unauthorized,
                    "O Google recusou o acesso. Confira se a API do Google Health está ativada e entre de novo concedendo todas as permissões.");
            case HttpStatusCode.TooManyRequests:
                throw new CollectorException(
                    CollectorErrorKind.RateLimited, "O Google Health pediu para esperar antes de uma nova leitura.", RetryAfterOf(response));
        }

        if (code >= 500)
        {
            throw new CollectorException(CollectorErrorKind.ProviderError, "O Google Health está com problemas no momento.");
        }

        if (ReasonOf(body) == "ACCOUNT_NOT_LINKED")
        {
            throw new CollectorException(
                CollectorErrorKind.ProviderError,
                "A conta do Google ainda não está vinculada ao app Google Health. Abra o app e entre com a mesma conta.");
        }

        throw new MetricUnavailableException();
    }

    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - _time.GetUtcNow() : null);
        return wait is { } value && value < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    /// <summary>The <c>reason</c> of the first <c>error.details</c> entry (for example <c>ACCOUNT_NOT_LINKED</c>), or <c>null</c>.</summary>
    private static string? ReasonOf(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("details", out JsonElement details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement detail in details.EnumerateArray())
                {
                    if (detail.ValueKind == JsonValueKind.Object
                        && detail.TryGetProperty("reason", out JsonElement reason) && reason.ValueKind == JsonValueKind.String)
                    {
                        return reason.GetString();
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: no reason.
        }

        return null;
    }

    private static CollectorException AuthFailure(GoogleAuthException ex) => ex.Failure switch
    {
        GoogleAuthFailure.NotConfigured => new CollectorException(CollectorErrorKind.NotConfigured, ex.Message),
        GoogleAuthFailure.NeedsSignIn => new CollectorException(CollectorErrorKind.Unauthorized, ex.Message),
        GoogleAuthFailure.Network => new CollectorException(CollectorErrorKind.Network, ex.Message),
        GoogleAuthFailure.RateLimited => new CollectorException(CollectorErrorKind.RateLimited, ex.Message, ex.RetryAfter),
        _ => new CollectorException(CollectorErrorKind.ProviderError, ex.Message),
    };
}

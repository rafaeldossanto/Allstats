using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Cockpit.Sources.Health.Auth;

/// <summary>The answer of the token endpoint. The tokens are secrets: this record never prints them.</summary>
internal sealed record TokenResponse(string AccessToken, TimeSpan ExpiresIn, string? RefreshToken, IReadOnlyList<string> Scopes)
{
    /// <inheritdoc />
    public override string ToString() => "TokenResponse { *** }";
}

/// <summary>
/// The Google token endpoint over plain <see cref="HttpClient"/>: code exchange (with the PKCE verifier), refresh and
/// revocation. Every secret travels in the form body, never in a URL. Failures become a <see cref="GoogleAuthException"/>
/// with a fixed Portuguese message; nothing from the response is quoted, and this class does not log.
/// </summary>
internal sealed class GoogleOAuthClient
{
    /// <summary>The per-request timeout the DI registration sets.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public GoogleOAuthClient(HttpClient http, TimeProvider time)
    {
        _http = http;
        _time = time;
    }

    /// <summary>Trades the authorization code (plus the PKCE verifier) for tokens.</summary>
    public async Task<TokenResponse> ExchangeCodeAsync(
        string clientId, string? clientSecret, string code, string codeVerifier, Uri redirectUri, CancellationToken cancellationToken)
    {
        Dictionary<string, string> form = Form(clientId, clientSecret);
        form["grant_type"] = "authorization_code";
        form["code"] = code;
        form["code_verifier"] = codeVerifier;
        form["redirect_uri"] = redirectUri.AbsoluteUri;
        return await PostAsync(form, refresh: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Trades the refresh token for a new access token. <c>invalid_grant</c> means "sign in again".</summary>
    public async Task<TokenResponse> RefreshAsync(string clientId, string? clientSecret, string refreshToken, CancellationToken cancellationToken)
    {
        Dictionary<string, string> form = Form(clientId, clientSecret);
        form["grant_type"] = "refresh_token";
        form["refresh_token"] = refreshToken;
        return await PostAsync(form, refresh: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks Google to revoke a token. Best effort: a failure is not an error for the caller.</summary>
    public async Task<bool> TryRevokeAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GoogleOAuth.RevokeEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
            };
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    private static Dictionary<string, string> Form(string clientId, string? clientSecret)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal) { ["client_id"] = clientId };
        if (!string.IsNullOrEmpty(clientSecret))
        {
            // Optional in Google's guide; "Web Server" clients (and, in practice, Desktop clients) have one.
            form["client_secret"] = clientSecret;
        }

        return form;
    }

    private async Task<TokenResponse> PostAsync(Dictionary<string, string> form, bool refresh, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, GoogleOAuth.TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(response, body, refresh);
            }

            return Parse(body);
        }
        catch (JsonException)
        {
            throw Unexpected();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new GoogleAuthException(GoogleAuthFailure.Network, "Não foi possível falar com o Google.");
        }
    }

    private static TokenResponse Parse(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("access_token", out JsonElement access) || access.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(access.GetString()))
        {
            throw Unexpected();
        }

        double seconds = 3600;
        if (root.TryGetProperty("expires_in", out JsonElement expires))
        {
            seconds = expires.ValueKind switch
            {
                JsonValueKind.Number when expires.TryGetDouble(out double n) => n,
                JsonValueKind.String when double.TryParse(expires.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) => s,
                _ => seconds,
            };
        }

        string? refreshToken = root.TryGetProperty("refresh_token", out JsonElement refresh) && refresh.ValueKind == JsonValueKind.String ? refresh.GetString() : null;
        string[] scopes = root.TryGetProperty("scope", out JsonElement scope) && scope.ValueKind == JsonValueKind.String
            ? scope.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            : [];
        return new TokenResponse(access.GetString()!, TimeSpan.FromSeconds(Math.Max(0, seconds)), string.IsNullOrEmpty(refreshToken) ? null : refreshToken, scopes);
    }

    private GoogleAuthException Failure(HttpResponseMessage response, string body, bool refresh)
    {
        string? error = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out JsonElement element) && element.ValueKind == JsonValueKind.String)
            {
                error = element.GetString();
            }
        }
        catch (JsonException)
        {
            // Not JSON: the status decides.
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            System.Net.Http.Headers.RetryConditionHeaderValue? header = response.Headers.RetryAfter;
            TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - _time.GetUtcNow() : null);
            return new GoogleAuthException(
                GoogleAuthFailure.RateLimited,
                "O Google pediu para esperar antes de uma nova consulta.",
                wait is { } value && value < TimeSpan.Zero ? TimeSpan.Zero : wait);
        }

        if (error == "invalid_grant")
        {
            return refresh
                ? new GoogleAuthException(GoogleAuthFailure.NeedsSignIn, SignInAgainMessage)
                : new GoogleAuthException(GoogleAuthFailure.Provider, "O Google recusou o código do login. Tente entrar de novo.");
        }

        if (error is "invalid_client" or "unauthorized_client" or "invalid_request" or "redirect_uri_mismatch")
        {
            return new GoogleAuthException(
                GoogleAuthFailure.Provider,
                "O Google recusou o cliente OAuth. Confira o Client ID, o Client Secret e o tipo do cliente (veja Docs/Saúde - coletor.md).");
        }

        return (int)response.StatusCode >= 500
            ? new GoogleAuthException(GoogleAuthFailure.Provider, "O Google está com problemas no momento.")
            : new GoogleAuthException(GoogleAuthFailure.Provider, "O Google recusou o pedido de acesso.");
    }

    /// <summary>What the screen says when the saved login is gone.</summary>
    public const string SignInAgainMessage = "O login com o Google expirou ou foi revogado. Entre de novo.";

    private static GoogleAuthException Unexpected() =>
        new(GoogleAuthFailure.Provider, "O Google devolveu uma resposta inesperada.");
}

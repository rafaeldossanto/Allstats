using System.Globalization;
using System.Net;
using System.Text.Json;
using Allstats.Core.Config;
using Allstats.Sources.Health.Auth;

namespace Allstats.Sources.Health.Strava;

/// <summary>The fixed facts of the Strava OAuth 2.0 flow (developers.strava.com, "Authentication").</summary>
internal static class StravaOAuth
{
    /// <summary>Where the user authorizes the app.</summary>
    public static readonly Uri AuthorizationEndpoint = new("https://www.strava.com/oauth/authorize");

    /// <summary>Where codes and refresh tokens are exchanged for access tokens.</summary>
    public static readonly Uri TokenEndpoint = new("https://www.strava.com/oauth/token");

    /// <summary>Where the app's access is revoked.</summary>
    public static readonly Uri DeauthorizeEndpoint = new("https://www.strava.com/oauth/deauthorize");

    /// <summary>
    /// The scopes asked for, all read-only: the public profile, the full profile (zones and gear) and every activity, private
    /// ones included. Nothing can be written.
    /// </summary>
    public const string Scopes = "read,profile:read_all,activity:read_all";

    /// <summary>The scope without which there is nothing to read.</summary>
    public const string RequiredScope = "activity:read_all";

    /// <summary>What the screen says when the saved login is gone.</summary>
    public const string SignInAgainMessage = "O login do Strava expirou ou foi revogado. Entre de novo.";
}

/// <summary>The answer of Strava's token endpoint. The tokens are secrets: this record never prints them.</summary>
internal sealed record StravaToken(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken)
{
    /// <inheritdoc />
    public override string ToString() => "StravaToken { *** }";
}

/// <summary>
/// Strava's token endpoint over plain <see cref="HttpClient"/>: code exchange, refresh and deauthorization. Secrets travel in
/// the form body, never in a URL. Failures become an <see cref="OAuthException"/> with fixed Portuguese text; nothing from the
/// response is quoted, and this class does not log.
/// </summary>
internal sealed class StravaOAuthClient
{
    /// <summary>The per-request timeout the DI registration sets.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly TimeProvider _time;

    public StravaOAuthClient(HttpClient http, TimeProvider time)
    {
        _http = http;
        _time = time;
    }

    /// <summary>Trades the authorization code for tokens.</summary>
    public Task<StravaToken> ExchangeCodeAsync(string clientId, string clientSecret, string code, CancellationToken cancellationToken) =>
        PostAsync(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["code"] = code,
                ["grant_type"] = "authorization_code",
            },
            refresh: false,
            cancellationToken);

    /// <summary>Trades the refresh token for a new access token (and, often, a new refresh token).</summary>
    public Task<StravaToken> RefreshAsync(string clientId, string clientSecret, string refreshToken, CancellationToken cancellationToken) =>
        PostAsync(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token",
            },
            refresh: true,
            cancellationToken);

    /// <summary>Revokes the app's access. Best effort: a failure is not an error for the caller.</summary>
    public async Task<bool> TryDeauthorizeAsync(string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, StravaOAuth.DeauthorizeEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["access_token"] = accessToken }),
            };
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    private async Task<StravaToken> PostAsync(Dictionary<string, string> form, bool refresh, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, StravaOAuth.TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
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
            throw new OAuthException(OAuthFailure.Network, "Não foi possível falar com o Strava.");
        }
    }

    private StravaToken Parse(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("access_token", out JsonElement access) || access.ValueKind != JsonValueKind.String
            || string.IsNullOrEmpty(access.GetString()))
        {
            throw Unexpected();
        }

        DateTimeOffset expiresAt = _time.GetUtcNow().AddHours(6);
        if (root.TryGetProperty("expires_at", out JsonElement at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out long epoch))
        {
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(epoch);
        }
        else if (root.TryGetProperty("expires_in", out JsonElement within) && within.ValueKind == JsonValueKind.Number && within.TryGetDouble(out double seconds))
        {
            expiresAt = _time.GetUtcNow().AddSeconds(seconds);
        }

        string? refreshToken = root.TryGetProperty("refresh_token", out JsonElement refresh) && refresh.ValueKind == JsonValueKind.String ? refresh.GetString() : null;
        return new StravaToken(access.GetString()!, expiresAt, string.IsNullOrEmpty(refreshToken) ? null : refreshToken);
    }

    private OAuthException Failure(HttpResponseMessage response, string body, bool refresh)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new OAuthException(OAuthFailure.RateLimited, "O Strava pediu para esperar antes de uma nova consulta.", StravaClient.RetryAfter(response, _time));
        }

        string text = body.Length > 4096 ? body[..4096] : body;
        bool aboutClient = text.Contains("client_id", StringComparison.OrdinalIgnoreCase) || text.Contains("client_secret", StringComparison.OrdinalIgnoreCase)
            || text.Contains("\"Application\"", StringComparison.Ordinal);
        if (aboutClient)
        {
            return new OAuthException(
                OAuthFailure.Provider,
                "O Strava recusou o aplicativo. Confira o Client ID e o Client Secret do Strava (veja Docs/Strava - coletor.md).");
        }

        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
        {
            return refresh
                ? new OAuthException(OAuthFailure.NeedsSignIn, StravaOAuth.SignInAgainMessage)
                : new OAuthException(OAuthFailure.Provider, "O Strava recusou o código do login. Tente entrar de novo.");
        }

        return (int)response.StatusCode >= 500
            ? new OAuthException(OAuthFailure.Provider, "O Strava está com problemas no momento.")
            : new OAuthException(OAuthFailure.Provider, "O Strava recusou o pedido de acesso.");
    }

    private static OAuthException Unexpected() => new(OAuthFailure.Provider, "O Strava devolveu uma resposta inesperada.");
}

/// <summary>
/// Holds the Strava access token <b>in memory only</b> and renews it from the refresh token in the vault. Strava may hand back a
/// new refresh token on every renewal; the newest one replaces the old one in the vault. When Strava refuses the refresh token
/// it is deleted, and every later call says "sign in again".
/// </summary>
internal sealed class StravaAccessTokenProvider : IDisposable
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    private readonly ISecretStore _secrets;
    private readonly StravaOAuthClient _oauth;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _expiresAt;

    public StravaAccessTokenProvider(ISecretStore secrets, StravaOAuthClient oauth, TimeProvider time)
    {
        _secrets = secrets;
        _oauth = oauth;
        _time = time;
    }

    /// <summary>Whether a refresh token is stored.</summary>
    public bool HasRefreshToken => _secrets.IsConfigured(SecretKey.StravaRefreshToken);

    /// <summary>The app's client id and secret. Throws <see cref="OAuthFailure.NotConfigured"/> when either is missing.</summary>
    public (string ClientId, string ClientSecret) ReadClient()
    {
        SecretValue? clientId = _secrets.Get(SecretKey.StravaClientId);
        SecretValue? clientSecret = _secrets.Get(SecretKey.StravaClientSecret);
        if (clientId is null || clientSecret is null)
        {
            throw new OAuthException(OAuthFailure.NotConfigured, "O Client ID e o Client Secret do Strava não estão configurados.");
        }

        return (clientId.Reveal(), clientSecret.Reveal());
    }

    /// <summary>A valid access token, renewing it when needed.</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_accessToken is not null && _time.GetUtcNow() + Margin < _expiresAt)
            {
                return _accessToken;
            }

            (string clientId, string clientSecret) = ReadClient();
            SecretValue refreshToken = _secrets.Get(SecretKey.StravaRefreshToken)
                ?? throw new OAuthException(OAuthFailure.NeedsSignIn, StravaOAuth.SignInAgainMessage);
            try
            {
                StravaToken token = await _oauth.RefreshAsync(clientId, clientSecret, refreshToken.Reveal(), cancellationToken).ConfigureAwait(false);
                Remember(token);
                return token.AccessToken;
            }
            catch (OAuthException ex) when (ex.Failure == OAuthFailure.NeedsSignIn)
            {
                Forget();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Keeps the access token in memory and the refresh token (when one came) in the vault.</summary>
    public void Remember(StravaToken token)
    {
        if (token.RefreshToken is not null && !string.Equals(_secrets.Get(SecretKey.StravaRefreshToken)?.Reveal(), token.RefreshToken, StringComparison.Ordinal))
        {
            _secrets.Set(SecretKey.StravaRefreshToken, token.RefreshToken);
        }

        _accessToken = token.AccessToken;
        _expiresAt = token.ExpiresAt;
    }

    /// <summary>Drops the access token (after a 401) so the next call renews it.</summary>
    public void DropAccessToken() => _accessToken = null;

    /// <summary>The access token in memory, for deauthorization at sign-out; <c>null</c> when none.</summary>
    public string? CurrentAccessToken => _accessToken;

    /// <summary>Deletes the refresh token and the access token.</summary>
    public void Forget()
    {
        _accessToken = null;
        _secrets.Delete(SecretKey.StravaRefreshToken);
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}

/// <summary>The Strava login, as the Settings screen sees it.</summary>
public interface IStravaAccount
{
    /// <summary>Whether a refresh token is stored in the vault.</summary>
    bool IsSignedIn { get; }

    /// <summary>
    /// Opens the system browser on Strava's authorization page and waits for the user (up to five minutes). On success the
    /// refresh token is in the vault. Never throws for an expected failure: the result says what happened.
    /// </summary>
    Task<HealthSignInResult> SignInAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets the login: revokes the app's access on Strava and deletes the refresh token. Returns whether Strava
    /// confirmed the revocation (<c>false</c> when it could not be reached or no access token could be had); the token is
    /// deleted either way. Throws only when the vault cannot delete it.
    /// </summary>
    Task<bool> SignOutAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// OAuth 2.0 authorization-code login with Strava through the system browser and a loopback redirect
/// (<c>http://127.0.0.1:port/</c>; Strava accepts <c>127.0.0.1</c> and <c>localhost</c> as callback domains for any app).
/// The listener lives only while a login runs, takes one return, checks <c>state</c> and closes. The refresh token goes to
/// the vault and the access token stays in memory. No message carries the code, a token, the URL or the client id.
/// </summary>
internal sealed class StravaAccount : IStravaAccount
{
    private readonly StravaAccessTokenProvider _tokens;
    private readonly StravaOAuthClient _oauth;
    private readonly IBrowserLauncher _browser;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _running = new(1, 1);

    public StravaAccount(StravaAccessTokenProvider tokens, StravaOAuthClient oauth, IBrowserLauncher browser, TimeProvider time)
    {
        _tokens = tokens;
        _oauth = oauth;
        _browser = browser;
        _time = time;
    }

    /// <inheritdoc />
    public bool IsSignedIn => _tokens.HasRefreshToken;

    /// <inheritdoc />
    public async Task<HealthSignInResult> SignInAsync(CancellationToken cancellationToken = default)
    {
        if (!await _running.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new HealthSignInResult(false, "Já existe um login em andamento. Termine-o no navegador.");
        }

        try
        {
            await SignInCoreAsync(cancellationToken).ConfigureAwait(false);
            return new HealthSignInResult(true, "Login com o Strava concluído.");
        }
        catch (OAuthException ex)
        {
            return new HealthSignInResult(false, ex.Message);
        }
        finally
        {
            _running.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> SignOutAsync(CancellationToken cancellationToken = default)
    {
        string? access = _tokens.CurrentAccessToken;
        if (access is null && _tokens.HasRefreshToken)
        {
            try
            {
                access = await _tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OAuthException)
            {
                access = null;
            }
        }

        _tokens.Forget();
        return access is not null && await _oauth.TryDeauthorizeAsync(access, cancellationToken).ConfigureAwait(false);
    }

    private async Task SignInCoreAsync(CancellationToken cancellationToken)
    {
        (string clientId, string clientSecret) = _tokens.ReadClient();
        string state = Pkce.RandomToken(24);

        using LoopbackAuthListener listener = LoopbackAuthListener.Start(0, "Strava");
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = listener.RedirectUri.AbsoluteUri,
            ["response_type"] = "code",
            ["approval_prompt"] = "auto",
            ["scope"] = StravaOAuth.Scopes,
            ["state"] = state,
        };
        var authorization = new Uri(StravaOAuth.AuthorizationEndpoint + "?" + string.Join('&', query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))));

        try
        {
            _browser.Open(authorization);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            throw new OAuthException(OAuthFailure.Provider, "Não foi possível abrir o navegador para o login do Strava.");
        }

        using var timeout = new CancellationTokenSource(GoogleHealthAccount.LoginTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        AuthorizationResponse response = await listener.WaitAsync(state, linked.Token).ConfigureAwait(false);
        if (response.Code is null)
        {
            throw new OAuthException(OAuthFailure.Cancelled, "O login com o Strava foi cancelado.");
        }

        string[] granted = (response.Scope ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (!granted.Contains(StravaOAuth.RequiredScope, StringComparer.Ordinal))
        {
            throw new OAuthException(
                OAuthFailure.MissingPermissions,
                "Faltou a permissão de ler as atividades. Entre de novo e deixe marcada a opção de ver todas as atividades, inclusive as privadas.");
        }

        StravaToken token = await _oauth.ExchangeCodeAsync(clientId, clientSecret, response.Code, cancellationToken).ConfigureAwait(false);
        if (token.RefreshToken is null)
        {
            throw new OAuthException(OAuthFailure.Provider, "O Strava não devolveu a permissão de acesso contínuo. Tente entrar de novo.");
        }

        _tokens.Remember(token);
    }
}

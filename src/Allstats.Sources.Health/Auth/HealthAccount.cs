using System.Diagnostics;
using Allstats.Core.Config;

namespace Allstats.Sources.Health.Auth;

/// <summary>The result of a login attempt. <see cref="Message"/> is safe, fixed Portuguese text.</summary>
/// <param name="Succeeded">Whether the login ended with a stored refresh token.</param>
/// <param name="Message">What to tell the user.</param>
public sealed record HealthSignInResult(bool Succeeded, string Message);

/// <summary>The Google login of the Health source, as the Settings screen sees it.</summary>
public interface IHealthAccount
{
    /// <summary>Whether a refresh token is stored in the vault.</summary>
    bool IsSignedIn { get; }

    /// <summary>
    /// Opens the system browser on Google's consent page and waits for the user (up to five minutes). On success the refresh
    /// token is in the vault. Never throws for an expected failure: the result says what happened.
    /// </summary>
    Task<HealthSignInResult> SignInAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets the login: deletes the refresh token from the vault and asks Google to revoke it. Returns whether Google
    /// confirmed the revocation (<c>false</c> when it could not be reached or there was no token); the token is deleted
    /// either way. Throws only when the vault cannot delete it.
    /// </summary>
    Task<bool> SignOutAsync(CancellationToken cancellationToken = default);
}

/// <summary>Opens a URL in the system browser. A seam so tests never open one.</summary>
public interface IBrowserLauncher
{
    /// <summary>Opens <paramref name="url"/> (always <c>https</c>) in the user's default browser.</summary>
    void Open(Uri url);
}

/// <summary>Opens the default browser through the shell.</summary>
internal sealed class ShellBrowserLauncher : IBrowserLauncher
{
    public void Open(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Only https URLs are opened.", nameof(url));
        }

        using Process? started = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }
}

/// <summary>
/// OAuth 2.0 authorization-code login with PKCE through the system browser and a loopback redirect. The listener lives only
/// while a login runs, takes one return, checks <c>state</c> and closes. The refresh token goes to the vault and the access
/// token stays in memory. No message ever contains the code, a token, the URL or the client id.
/// </summary>
internal sealed class GoogleHealthAccount : IHealthAccount
{
    /// <summary>How long the user has to finish the login in the browser.</summary>
    public static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    private readonly ISettingsStore _settings;
    private readonly GoogleAccessTokenProvider _tokens;
    private readonly GoogleOAuthClient _oauth;
    private readonly IBrowserLauncher _browser;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _running = new(1, 1);

    public GoogleHealthAccount(
        ISettingsStore settings, GoogleAccessTokenProvider tokens, GoogleOAuthClient oauth, IBrowserLauncher browser, TimeProvider time)
    {
        _settings = settings;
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
            return new HealthSignInResult(true, "Login com o Google concluído.");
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
        string? refreshToken = _tokens.ReadRefreshToken();
        _tokens.Forget();
        return refreshToken is not null && await _oauth.TryRevokeAsync(refreshToken, cancellationToken).ConfigureAwait(false);
    }

    private async Task SignInCoreAsync(CancellationToken cancellationToken)
    {
        (string clientId, string? clientSecret) = _tokens.ReadClient();

        int port = _settings.Current.Health.LoopbackPort ?? 0;
        if (port is < 0 or > 65535)
        {
            throw new OAuthException(OAuthFailure.Provider, "A porta do login do Google precisa ficar entre 1 e 65535.");
        }

        string verifier = Pkce.NewVerifier();
        string state = Pkce.RandomToken(24);

        using LoopbackAuthListener listener = LoopbackAuthListener.Start(port);
        Uri authorization = BuildAuthorizationUri(clientId, listener.RedirectUri, Pkce.Challenge(verifier), state);

        try
        {
            _browser.Open(authorization);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            throw new OAuthException(OAuthFailure.Provider, "Não foi possível abrir o navegador para o login do Google.");
        }

        using var timeout = new CancellationTokenSource(LoginTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        AuthorizationResponse response = await listener.WaitAsync(state, linked.Token).ConfigureAwait(false);

        if (response.Code is null)
        {
            throw new OAuthException(OAuthFailure.Cancelled, "O login com o Google foi cancelado.");
        }

        TokenResponse token = await _oauth.ExchangeCodeAsync(clientId, clientSecret, response.Code, verifier, listener.RedirectUri, cancellationToken)
            .ConfigureAwait(false);

        string[] missing = GoogleOAuth.Scopes.Where(s => !token.Scopes.Contains(s, StringComparer.Ordinal)).ToArray();
        if (missing.Length > 0)
        {
            throw new OAuthException(
                OAuthFailure.MissingPermissions,
                "Faltaram permissões no login. Entre de novo e deixe marcadas todas as de leitura de saúde, sono e atividade.");
        }

        if (token.RefreshToken is null)
        {
            throw new OAuthException(OAuthFailure.Provider, "O Google não devolveu a permissão de acesso contínuo. Tente entrar de novo.");
        }

        _tokens.Remember(token);
    }

    private static Uri BuildAuthorizationUri(string clientId, Uri redirectUri, string challenge, string state)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri.AbsoluteUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', GoogleOAuth.Scopes),
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
        };
        string text = string.Join('&', query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        return new Uri(GoogleOAuth.AuthorizationEndpoint + "?" + text);
    }
}

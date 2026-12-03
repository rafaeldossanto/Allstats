using Cockpit.Core.Config;

namespace Cockpit.Sources.Health.Auth;

/// <summary>
/// Holds the short-lived access token <b>in memory only</b> and renews it from the refresh token in the vault. When Google
/// answers <c>invalid_grant</c> the refresh token is deleted from the vault and every later call says "sign in again", so the
/// source waits for a new login instead of retrying a dead token.
/// </summary>
internal sealed class GoogleAccessTokenProvider : IDisposable
{
    /// <summary>An access token this close to its end is renewed first.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);

    private readonly ISecretStore _secrets;
    private readonly GoogleOAuthClient _oauth;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _expiresAt;

    public GoogleAccessTokenProvider(ISecretStore secrets, GoogleOAuthClient oauth, TimeProvider time)
    {
        _secrets = secrets;
        _oauth = oauth;
        _time = time;
    }

    /// <summary>Whether a refresh token is stored (a login was made and not revoked here).</summary>
    public bool HasRefreshToken => _secrets.IsConfigured(SecretKey.GoogleRefreshToken);

    /// <summary>Throws <see cref="GoogleAuthFailure.NotConfigured"/> when there is no client id.</summary>
    public (string ClientId, string? ClientSecret) ReadClient()
    {
        SecretValue clientId = _secrets.Get(SecretKey.GoogleClientId)
            ?? throw new GoogleAuthException(GoogleAuthFailure.NotConfigured, "O Client ID do Google não está configurado.");
        return (clientId.Reveal(), _secrets.Get(SecretKey.GoogleClientSecret)?.Reveal());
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

            (string clientId, string? clientSecret) = ReadClient();
            SecretValue refreshToken = _secrets.Get(SecretKey.GoogleRefreshToken)
                ?? throw new GoogleAuthException(GoogleAuthFailure.NeedsSignIn, GoogleOAuthClient.SignInAgainMessage);

            try
            {
                TokenResponse token = await _oauth.RefreshAsync(clientId, clientSecret, refreshToken.Reveal(), cancellationToken).ConfigureAwait(false);
                _accessToken = token.AccessToken;
                _expiresAt = _time.GetUtcNow() + token.ExpiresIn;
                return _accessToken;
            }
            catch (GoogleAuthException ex) when (ex.Failure == GoogleAuthFailure.NeedsSignIn)
            {
                // Revoked or expired for good: forget it, so the state is "sign in again" and nothing retries it.
                Forget();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stores the tokens of a successful login: the refresh token in the vault, the access token in memory.</summary>
    public void Remember(TokenResponse token)
    {
        _secrets.Set(SecretKey.GoogleRefreshToken, token.RefreshToken!);
        _accessToken = token.AccessToken;
        _expiresAt = _time.GetUtcNow() + token.ExpiresIn;
    }

    /// <summary>Drops the access token (for example after the API said 401) so the next call renews it.</summary>
    public void DropAccessToken()
    {
        _accessToken = null;
    }

    /// <summary>Deletes the refresh token from the vault and the access token from memory.</summary>
    public void Forget()
    {
        _accessToken = null;
        _secrets.Delete(SecretKey.GoogleRefreshToken);
    }

    /// <summary>The refresh token, for revocation at sign-out; <c>null</c> when none.</summary>
    public string? ReadRefreshToken() => _secrets.Get(SecretKey.GoogleRefreshToken)?.Reveal();

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();
}

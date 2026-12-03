using System.Security.Cryptography;
using System.Text;

namespace Cockpit.Sources.Health.Auth;

/// <summary>The fixed facts of the Google OAuth 2.0 flow Cockpit uses.</summary>
internal static class GoogleOAuth
{
    /// <summary>Where the user logs in (seen in Google's OAuth guides).</summary>
    public static readonly Uri AuthorizationEndpoint = new("https://accounts.google.com/o/oauth2/v2/auth");

    /// <summary>Where codes and refresh tokens are exchanged for access tokens.</summary>
    public static readonly Uri TokenEndpoint = new("https://oauth2.googleapis.com/token");

    /// <summary>Where a token is revoked.</summary>
    public static readonly Uri RevokeEndpoint = new("https://oauth2.googleapis.com/revoke");

    /// <summary>The read-only scopes of the Google Health API that Cockpit asks for. Nothing can be written.</summary>
    public static readonly IReadOnlyList<string> Scopes =
    [
        "https://www.googleapis.com/auth/googlehealth.activity_and_fitness.readonly",
        "https://www.googleapis.com/auth/googlehealth.health_metrics_and_measurements.readonly",
        "https://www.googleapis.com/auth/googlehealth.sleep.readonly",
    ];
}

/// <summary>PKCE (RFC 7636) with the <c>S256</c> method, and the random tokens of the login.</summary>
internal static class Pkce
{
    /// <summary>A fresh code verifier: 32 random bytes as 43 base64url characters (the allowed range is 43 to 128).</summary>
    public static string NewVerifier() => RandomToken(32);

    /// <summary><c>BASE64URL(SHA256(ASCII(verifier)))</c>.</summary>
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>Random bytes as base64url text (no padding). Used for the verifier and for <c>state</c>.</summary>
    public static string RandomToken(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Why a login or token step failed. The category decides what the collector and the screen say.</summary>
internal enum GoogleAuthFailure
{
    /// <summary>The client id is not configured.</summary>
    NotConfigured,

    /// <summary>There is no refresh token, or Google refused it (<c>invalid_grant</c>): the user must sign in again.</summary>
    NeedsSignIn,

    /// <summary>Google could not be reached.</summary>
    Network,

    /// <summary>Google asked to slow down.</summary>
    RateLimited,

    /// <summary>Google answered with an error or something unreadable.</summary>
    Provider,

    /// <summary>The user did not finish the login in time, closed it, or cancelled the operation.</summary>
    Cancelled,

    /// <summary>The user did not grant every permission Cockpit needs.</summary>
    MissingPermissions,
}

/// <summary>A failed login step. The message is safe: fixed Portuguese text, never a token, code, URL or response content.</summary>
internal sealed class GoogleAuthException : Exception
{
    public GoogleAuthException(GoogleAuthFailure failure, string safeMessage, TimeSpan? retryAfter = null)
        : base(safeMessage)
    {
        Failure = failure;
        RetryAfter = retryAfter;
    }

    public GoogleAuthFailure Failure { get; }

    public TimeSpan? RetryAfter { get; }
}

namespace Allstats.Sources.Health.Auth;

/// <summary>Why a login or token step failed. The category decides what the collector and the screen say.</summary>
internal enum OAuthFailure
{
    /// <summary>The client id is not configured.</summary>
    NotConfigured,

    /// <summary>There is no refresh token, or the provider refused it (<c>invalid_grant</c>): the user must sign in again.</summary>
    NeedsSignIn,

    /// <summary>The provider could not be reached.</summary>
    Network,

    /// <summary>The provider asked to slow down.</summary>
    RateLimited,

    /// <summary>The provider answered with an error or something unreadable.</summary>
    Provider,

    /// <summary>The user did not finish the login in time, closed it, or cancelled the operation.</summary>
    Cancelled,

    /// <summary>The user did not grant every permission Allstats needs.</summary>
    MissingPermissions,
}

/// <summary>A failed login step. The message is safe: fixed Portuguese text, never a token, code, URL or response content.</summary>
internal sealed class OAuthException : Exception
{
    public OAuthException(OAuthFailure failure, string safeMessage, TimeSpan? retryAfter = null)
        : base(safeMessage)
    {
        Failure = failure;
        RetryAfter = retryAfter;
    }

    public OAuthFailure Failure { get; }

    public TimeSpan? RetryAfter { get; }
}

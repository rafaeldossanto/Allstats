namespace Allstats.Core.Collection;

/// <summary>The category of a collector failure; it drives the scheduler's reaction and what the screen says.</summary>
public enum CollectorErrorKind
{
    /// <summary>A secret or setting the source needs is missing. Not retried with backoff: the settings change wakes it.</summary>
    NotConfigured,

    /// <summary>The provider rejected the credentials or the login expired.</summary>
    Unauthorized,

    /// <summary>The provider asked to slow down (HTTP 429 or similar); see <see cref="CollectorException.RetryAfter"/>.</summary>
    RateLimited,

    /// <summary>The network or the provider was unreachable.</summary>
    Network,

    /// <summary>The provider answered with an error or an unexpected payload.</summary>
    ProviderError,

    /// <summary>Anything else, including exceptions that are not a <see cref="CollectorException"/>.</summary>
    Unexpected,
}

/// <summary>
/// A known collector failure. <see cref="Exception.Message"/> is a <b>safe message</b>: it is stored in
/// <c>sync_runs</c> and shown on screen, so it must contain no personal data, token, URL or response content.
/// There is deliberately no inner-exception parameter.
/// </summary>
public sealed class CollectorException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="kind">The failure category.</param>
    /// <param name="safeMessage">A short message without data or URLs.</param>
    /// <param name="retryAfter">How long the provider asked to wait, if it did.</param>
    public CollectorException(CollectorErrorKind kind, string safeMessage, TimeSpan? retryAfter = null)
        : base(safeMessage)
    {
        Kind = kind;
        RetryAfter = retryAfter;
    }

    /// <summary>The failure category.</summary>
    public CollectorErrorKind Kind { get; }

    /// <summary>How long the provider asked to wait before the next try.</summary>
    public TimeSpan? RetryAfter { get; }
}

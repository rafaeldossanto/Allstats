namespace Allstats.Core.Collection;

/// <summary>The state of one source in the scheduler.</summary>
public enum SourceState
{
    /// <summary>Switched off in settings (or demonstration mode is on).</summary>
    Disabled,

    /// <summary>The last run said the source still needs configuration.</summary>
    NotConfigured,

    /// <summary>Enabled and waiting for its first run.</summary>
    Idle,

    /// <summary>A collection is running now.</summary>
    Running,

    /// <summary>The last run succeeded.</summary>
    Ok,

    /// <summary>The last run failed; the scheduler is backing off.</summary>
    Error,
}

/// <summary>A snapshot of one source, published by <see cref="CollectorScheduler.StatusChanged"/>.</summary>
/// <param name="SourceId">One of <see cref="SourceIds"/>.</param>
/// <param name="State">Current state.</param>
/// <param name="LastSuccessAt">UTC end of the last successful run (also known from before the app started).</param>
/// <param name="NextRunAt">UTC time of the next scheduled run, or <c>null</c> when none is planned.</param>
/// <param name="LastErrorKind">The kind of the last failure while <paramref name="State"/> is <see cref="SourceState.Error"/> or <see cref="SourceState.NotConfigured"/>.</param>
/// <param name="LastMessage">The safe message of the last failure.</param>
/// <param name="ConsecutiveFailures">How many runs in a row failed (0 after a success).</param>
public sealed record SourceStatus(
    string SourceId,
    SourceState State,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? NextRunAt,
    CollectorErrorKind? LastErrorKind,
    string? LastMessage,
    int ConsecutiveFailures);

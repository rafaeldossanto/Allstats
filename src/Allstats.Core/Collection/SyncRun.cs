namespace Allstats.Core.Collection;

/// <summary>How a collection ended.</summary>
public enum SyncRunStatus
{
    /// <summary>It finished and wrote its items.</summary>
    Ok,

    /// <summary>It failed; see the error kind and safe message.</summary>
    Error,

    /// <summary>The source is not configured yet.</summary>
    NotConfigured,
}

/// <summary>One execution of a collector, as stored in <c>sync_runs</c>.</summary>
/// <param name="Source">One of <see cref="SourceIds"/>.</param>
/// <param name="StartedAt">UTC start.</param>
/// <param name="FinishedAt">UTC end.</param>
/// <param name="Status">How it ended.</param>
/// <param name="ErrorKind">The error category when <paramref name="Status"/> is not <see cref="SyncRunStatus.Ok"/>.</param>
/// <param name="Message">The safe message (no data).</param>
/// <param name="ItemsWritten">How many items the collector reported writing.</param>
/// <param name="Holder">
/// Which process ran it: <c>app:&lt;random id&gt;</c> or <c>worker:&lt;random id&gt;</c>, never a machine or user name.
/// <c>null</c> for runs recorded before it existed.
/// </param>
public sealed record SyncRun(
    string Source,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    SyncRunStatus Status,
    CollectorErrorKind? ErrorKind,
    string? Message,
    int ItemsWritten,
    string? Holder = null);

/// <summary>Persistence of <see cref="SyncRun"/> (implemented by <c>Allstats.Data</c> over <c>sync_runs</c>).</summary>
public interface ISyncRunStore
{
    /// <summary>Stores one run.</summary>
    Task RecordAsync(SyncRun run, CancellationToken cancellationToken = default);

    /// <summary>The end of the latest <see cref="SyncRunStatus.Ok"/> run of the source, or <c>null</c> if none.</summary>
    Task<DateTimeOffset?> GetLastSuccessAsync(string source, CancellationToken cancellationToken = default);

    /// <summary>The most recent runs of the source, newest first.</summary>
    Task<IReadOnlyList<SyncRun>> GetRecentAsync(string source, int count, CancellationToken cancellationToken = default);
}

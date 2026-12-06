namespace Allstats.Core.Collection;

/// <summary>
/// The status of a source collected by another process (the server worker), rebuilt from what it recorded in
/// <c>sync_runs</c>. Used by the app in remote collection mode, where its own scheduler does not run the source.
/// </summary>
public static class RemoteSourceStatus
{
    /// <summary>How many recent runs are read to count consecutive failures.</summary>
    public const int RecentRuns = 10;

    /// <summary>
    /// Builds the status. With no run yet the source is <see cref="SourceState.Idle"/>. <c>NextRunAt</c> is unknown here and
    /// stays <c>null</c>.
    /// </summary>
    /// <param name="source">The source id.</param>
    /// <param name="recent">The newest runs first (as <see cref="ISyncRunStore.GetRecentAsync"/> returns them).</param>
    /// <param name="lastSuccessAt">The end of the last successful run, which may be older than <paramref name="recent"/>.</param>
    public static SourceStatus From(string source, IReadOnlyList<SyncRun> recent, DateTimeOffset? lastSuccessAt)
    {
        ArgumentNullException.ThrowIfNull(recent);
        if (recent.Count == 0)
        {
            return new SourceStatus(source, SourceState.Idle, lastSuccessAt, null, null, null, 0);
        }

        SyncRun last = recent[0];
        int failures = recent.TakeWhile(r => r.Status == SyncRunStatus.Error).Count();
        return last.Status switch
        {
            SyncRunStatus.Ok => new SourceStatus(source, SourceState.Ok, lastSuccessAt ?? last.FinishedAt, null, null, null, 0),
            SyncRunStatus.NotConfigured => new SourceStatus(source, SourceState.NotConfigured, lastSuccessAt, null, last.ErrorKind, last.Message, 0),
            _ => new SourceStatus(source, SourceState.Error, lastSuccessAt, null, last.ErrorKind, last.Message, failures),
        };
    }
}

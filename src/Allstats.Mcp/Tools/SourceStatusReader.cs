using Allstats.Core.Collection;
using Allstats.Core.Config;

namespace Allstats.Mcp.Tools;

/// <summary>
/// The state of every source, rebuilt from <c>sync_runs</c> the way the app does in remote collection mode
/// (<see cref="RemoteSourceStatus"/>): the server runs no collector, it only reads what the app and the worker recorded.
/// </summary>
public sealed class SourceStatusReader
{
    private readonly ISyncRunStore _runs;
    private readonly ISettingsStore _settings;

    /// <summary>Creates the reader.</summary>
    public SourceStatusReader(ISyncRunStore runs, ISettingsStore settings)
    {
        _runs = runs;
        _settings = settings;
    }

    /// <summary>Every source of <see cref="SourceIds.All"/>, in display order, with its effective interval.</summary>
    public async Task<IReadOnlyList<SourceReading>> ReadAsync(CancellationToken cancellationToken)
    {
        AllstatsSettings settings = _settings.Current;
        var readings = new List<SourceReading>(SourceIds.All.Count);
        foreach (string source in SourceIds.All)
        {
            IReadOnlyList<SyncRun> recent = await _runs.GetRecentAsync(source, RemoteSourceStatus.RecentRuns, cancellationToken).ConfigureAwait(false);
            DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(source, cancellationToken).ConfigureAwait(false);
            SourceStatus status = RemoteSourceStatus.From(source, recent, lastSuccess);
            if (!settings.GetSource(source).Enabled)
            {
                status = status with { State = SourceState.Disabled };
            }

            readings.Add(new SourceReading(
                status,
                recent.Count > 0 ? recent[0] : null,
                settings.EffectiveInterval(source, SourceDefaults.Interval(source))));
        }

        return readings;
    }
}

/// <summary>One source as read from <c>sync_runs</c>.</summary>
/// <param name="Status">Its state, last success and failures in a row.</param>
/// <param name="LastRun">The newest run, or <c>null</c> when it never ran.</param>
/// <param name="Interval">How often it is meant to run (settings, else the default).</param>
public sealed record SourceReading(SourceStatus Status, SyncRun? LastRun, TimeSpan Interval);

using System.ComponentModel;
using Allstats.Core.Collection;
using Allstats.Data.Archive;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>What the archive holds and how fresh it is.</summary>
[McpServerToolType]
public sealed class StatusTools
{
    private static readonly string[] Sources =
        [SourceIds.Finance, SourceIds.Ai, SourceIds.SitesAnalytics, SourceIds.SitesUptime, SourceIds.Health, SourceIds.Strava];

    private readonly ISyncRunStore _runs;
    private readonly ArchiveReader _archive;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public StatusTools(ISyncRunStore runs, ArchiveReader archive, TimeProvider time)
    {
        _runs = runs;
        _archive = archive;
        _time = time;
    }

    /// <summary>The state of every source and the newest stored day per area.</summary>
    [McpServerTool(Name = "allstats_status", Title = "Status do Allstats", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Situação de cada fonte do Allstats (última coleta bem-sucedida, último erro) e o dia mais recente guardado em cada área. Use primeiro para saber o que existe.")]
    public async Task<string> Status(CancellationToken cancellationToken)
    {
        var sources = new List<SourceStatusResult>();
        foreach (string source in Sources)
        {
            IReadOnlyList<SyncRun> recent = await _runs.GetRecentAsync(source, 1, cancellationToken).ConfigureAwait(false);
            DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(source, cancellationToken).ConfigureAwait(false);
            SyncRun? last = recent.Count > 0 ? recent[0] : null;
            sources.Add(new SourceStatusResult(
                source,
                lastSuccess,
                last?.FinishedAt,
                last?.Status.ToString(),
                last is { Status: not SyncRunStatus.Ok } ? last.ErrorKind?.ToString() : null));
        }

        NewestDays newest = await _archive.NewestDaysAsync(cancellationToken).ConfigureAwait(false);
        return McpJson.Write(new StatusResult(DayKey.Today(_time), sources, newest));
    }

    private sealed record StatusResult(string Today, IReadOnlyList<SourceStatusResult> Sources, NewestDays NewestDays);

    private sealed record SourceStatusResult(string Source, DateTimeOffset? LastSuccessAt, DateTimeOffset? LastRunAt, string? LastRunStatus, string? LastErrorKind);
}

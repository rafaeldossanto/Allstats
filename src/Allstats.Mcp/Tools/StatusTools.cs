using System.ComponentModel;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Archive;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>What the archive holds and how fresh it is.</summary>
[McpServerToolType]
public sealed class StatusTools
{
    private readonly SourceStatusReader _sources;
    private readonly ArchiveReader _archive;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public StatusTools(SourceStatusReader sources, ArchiveReader archive, ISettingsStore settings, TimeProvider time)
    {
        _sources = sources;
        _archive = archive;
        _settings = settings;
        _time = time;
    }

    /// <summary>The state of every source and the newest stored day per area.</summary>
    [McpServerTool(Name = "allstats_status", Title = "Status do Allstats", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Situação de cada fonte do Allstats (estado, última coleta bem-sucedida, último erro, falhas seguidas, de quanto em quanto tempo coleta e se está atrasada), " +
        "o dia mais recente guardado em cada área e o fuso do \"hoje\". Use para saber o que existe e se os números estão em dia.")]
    public async Task<string> Status(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        double staleAfter = _settings.Current.Alerts.StaleIntervalMultiplier;
        IReadOnlyList<SourceReading> readings = await _sources.ReadAsync(cancellationToken).ConfigureAwait(false);
        List<SourceStatusResult> sources = readings.Select(r => new SourceStatusResult(
            r.Status.SourceId,
            r.Status.State,
            r.Status.LastSuccessAt,
            r.LastRun?.FinishedAt,
            r.LastRun?.Status.ToString(),
            r.LastRun is { Status: not SyncRunStatus.Ok } ? r.LastRun.ErrorKind?.ToString() : null,
            r.Status.ConsecutiveFailures,
            (int)Math.Round(r.Interval.TotalMinutes),
            r.Status.State is not SourceState.Disabled and not SourceState.NotConfigured
                && r.Status.LastSuccessAt is { } last && now - last > r.Interval * staleAfter)).ToList();

        NewestDays newest = await _archive.NewestDaysAsync(cancellationToken).ConfigureAwait(false);
        return McpJson.Write(new StatusResult(DayKey.Today(_time), now, _time.LocalTimeZone.Id, sources, newest));
    }

    private sealed record StatusResult(string Today, DateTimeOffset Now, string TimeZone, IReadOnlyList<SourceStatusResult> Sources, NewestDays NewestDays);

    private sealed record SourceStatusResult(
        string Source,
        SourceState State,
        DateTimeOffset? LastSuccessAt,
        DateTimeOffset? LastRunAt,
        string? LastRunStatus,
        string? LastErrorKind,
        int ConsecutiveFailures,
        int IntervalMinutes,
        bool Late);
}

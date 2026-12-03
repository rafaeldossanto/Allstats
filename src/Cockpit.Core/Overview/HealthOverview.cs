using Cockpit.Core.Collection;

namespace Cockpit.Core.Overview;

/// <summary>Reads the Health area ready for the screen. Reads only MongoDB.</summary>
public interface IHealthOverviewQuery
{
    /// <summary>Builds the overview for today (local day).</summary>
    Task<HealthOverview> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The metrics tracked in <c>health_daily</c>.</summary>
public enum HealthMetric
{
    /// <summary>Steps per day.</summary>
    Steps,

    /// <summary>Active zone minutes.</summary>
    ActiveZoneMinutes,

    /// <summary>Resting heart rate, bpm.</summary>
    RestingHeartRate,

    /// <summary>Heart rate variability, ms.</summary>
    HeartRateVariability,

    /// <summary>Blood oxygen saturation, percent.</summary>
    Spo2,

    /// <summary>Sleep duration, minutes.</summary>
    SleepMinutes,

    /// <summary>Weight, kg.</summary>
    Weight,

    /// <summary>Distance, km.</summary>
    Distance,
}

/// <summary>The Health card and tab.</summary>
/// <param name="LastSuccessAt">End of the last successful <see cref="SourceIds.Health"/> run.</param>
/// <param name="Metrics">One entry per <see cref="HealthMetric"/>, always all of them.</param>
/// <param name="LastNightSleep">The latest sleep record of the last 7 days, <c>null</c> when none.</param>
public sealed record HealthOverview(DateTimeOffset? LastSuccessAt, IReadOnlyList<HealthMetricOverview> Metrics, SleepSummary? LastNightSleep);

/// <summary>One metric.</summary>
/// <param name="Metric">Which metric.</param>
/// <param name="Value">Today's value, or the latest available one when today has none.</param>
/// <param name="ValueDay">The day <paramref name="Value"/> belongs to.</param>
/// <param name="Average7Days">Average over the 7 days before today (today excluded, so today can be compared with it); <c>null</c> without data.</param>
/// <param name="Average30Days">Average over the 30 days before today; <c>null</c> without data.</param>
/// <param name="Series30Days">The last 30 days including today, ascending; a day without data has a <c>null</c> value.</param>
public sealed record HealthMetricOverview(
    HealthMetric Metric,
    double? Value,
    string? ValueDay,
    double? Average7Days,
    double? Average30Days,
    IReadOnlyList<DailyPoint<double?>> Series30Days);

/// <summary>A night of sleep.</summary>
/// <param name="Day">The day of the record, <c>yyyy-MM-dd</c>.</param>
/// <param name="Minutes">Sleep duration in minutes.</param>
public sealed record SleepSummary(string Day, int Minutes);

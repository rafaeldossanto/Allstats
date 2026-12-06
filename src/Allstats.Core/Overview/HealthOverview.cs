using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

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
public sealed record HealthOverview(DateTimeOffset? LastSuccessAt, IReadOnlyList<HealthMetricOverview> Metrics, SleepSummary? LastNightSleep)
{
    /// <summary>The minutes asleep of the last <see cref="SleepRules.WeekNights"/> days, today included, ascending; <c>null</c> where nothing was recorded.</summary>
    public IReadOnlyList<DailyPoint<int?>> SleepWeek { get; init; } = [];

    /// <summary>The nights of <see cref="SleepWeek"/> that have a record, with their details, ascending.</summary>
    public IReadOnlyList<SleepSummary> SleepNights { get; init; } = [];

    /// <summary>The workouts from Strava, or <c>null</c> when none were ever collected.</summary>
    public TrainingOverview? Training { get; init; }
}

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

/// <summary>A night of sleep. The details come from the main sleep of the day and are <c>null</c> when the watch did not report them.</summary>
/// <param name="Day">The day of the record (the day you woke up), <c>yyyy-MM-dd</c>.</param>
/// <param name="Minutes">Minutes asleep (every sleep of the day).</param>
public sealed record SleepSummary(string Day, int Minutes)
{
    /// <summary>When the main sleep started (UTC).</summary>
    public DateTimeOffset? Start { get; init; }

    /// <summary>When the main sleep ended (UTC).</summary>
    public DateTimeOffset? End { get; init; }

    /// <summary>Minutes from bedtime to wake time (asleep and awake).</summary>
    public int? InBedMinutes { get; init; }

    /// <summary>Minutes in deep sleep.</summary>
    public int? DeepMinutes { get; init; }

    /// <summary>Minutes in light sleep.</summary>
    public int? LightMinutes { get; init; }

    /// <summary>Minutes in REM sleep.</summary>
    public int? RemMinutes { get; init; }

    /// <summary>Minutes awake during the night.</summary>
    public int? AwakeMinutes { get; init; }

    /// <summary>Minutes it took to fall asleep.</summary>
    public int? MinutesToFallAsleep { get; init; }

    /// <summary>Whether the stages are known.</summary>
    public bool HasStages => DeepMinutes.HasValue || LightMinutes.HasValue || RemMinutes.HasValue;

    /// <summary>Minutes asleep over minutes in bed, in percent; <c>null</c> without the time in bed.</summary>
    public double? Efficiency => InBedMinutes is > 0 and var bed ? Math.Min(100, Minutes * 100.0 / bed) : null;
}

/// <summary>The sleep debt of the week: how much sleep was missing against the nightly goal.</summary>
/// <param name="DebtMinutes">The minutes missing: the sum, over the nights with data, of what each night fell short of the goal.</param>
/// <param name="NightsWithData">How many of the nights had a record.</param>
/// <param name="NightsBelowGoal">How many of those nights fell short.</param>
/// <param name="AverageMinutes">The average of the nights with data, or <c>null</c> without any.</param>
public sealed record SleepDebt(int DebtMinutes, int NightsWithData, int NightsBelowGoal, double? AverageMinutes);

/// <summary>Pure sleep rules.</summary>
public static class SleepRules
{
    /// <summary>The nights the sleep debt covers: the last 7 days, today included.</summary>
    public const int WeekNights = 7;

    /// <summary>The nightly goal when the settings have none: 8 hours.</summary>
    public const int DefaultGoalMinutes = 480;

    /// <summary>
    /// The sleep debt: for each night with data, what it fell short of <paramref name="goalMinutes"/>, summed. A night above the
    /// goal does not pay back another night (sleep missed is not recovered by sleeping more on another day), and a night without a
    /// record counts as unknown, not as zero.
    /// </summary>
    public static SleepDebt Debt(IEnumerable<int?> nights, int goalMinutes)
    {
        ArgumentNullException.ThrowIfNull(nights);
        int[] known = nights.Where(n => n.HasValue).Select(n => n!.Value).ToArray();
        int debt = known.Sum(n => Math.Max(0, goalMinutes - n));
        return new SleepDebt(debt, known.Length, known.Count(n => n < goalMinutes), known.Length == 0 ? null : known.Average());
    }
}

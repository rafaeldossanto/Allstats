namespace Allstats.Sources.Health.Api;

/// <summary>How the API places a data type's points in time, which decides its filter field and its day.</summary>
internal enum HealthRecordKind
{
    /// <summary>A duration (<c>interval</c>): filtered and dated by its civil start.</summary>
    Interval,

    /// <summary>An instant (<c>sampleTime</c>): filtered and dated by its civil time.</summary>
    Sample,

    /// <summary>A daily summary (<c>date</c>).</summary>
    Daily,

    /// <summary>A sleep session: the API filters it only by its end, so it is dated by the day you woke up.</summary>
    Sleep,
}

/// <summary>A data type read through a roll-up (<c>dailyRollUp</c>, and <c>rollUp</c> in 5-minute windows when <see cref="Intraday"/>).</summary>
/// <param name="DataType">The API's id, path form.</param>
/// <param name="MaxDays">The longest range one roll-up request may cover (14 or 90 days).</param>
/// <param name="Intraday">Whether the 5-minute windows are kept too (the minute- and second-level streams).</param>
/// <param name="ScreenLabel">For a metric of the Saúde screen read from this daily roll-up, its name in error messages.</param>
internal sealed record HealthRollupType(string DataType, int MaxDays, bool Intraday, string? ScreenLabel = null);

/// <summary>A data type whose points are read one by one (<c>dataPoints:reconcile</c>) and kept as they come.</summary>
/// <param name="DataType">The API's id, path form.</param>
/// <param name="Kind">How the points are placed in time.</param>
/// <param name="PageSize">The page size to ask for (sessions are capped at 25 by the API, the rest at 10,000).</param>
/// <param name="ScreenLabel">For a metric of the Saúde screen read from these points, its name in error messages.</param>
internal sealed record HealthPointType(string DataType, HealthRecordKind Kind, int PageSize = 10_000, string? ScreenLabel = null)
{
    /// <summary>The filter field: snake case, and the civil field of the record kind (the end for sleep).</summary>
    public string FilterField
    {
        get
        {
            string snake = DataType.Replace('-', '_');
            return Kind switch
            {
                HealthRecordKind.Interval => $"{snake}.interval.civil_start_time",
                HealthRecordKind.Sample => $"{snake}.sample_time.civil_time",
                HealthRecordKind.Daily => $"{snake}.date",
                _ => $"{snake}.interval.civil_end_time",
            };
        }
    }
}

/// <summary>
/// Every data type the Allstats reads under its three read-only scopes (activity and fitness, health metrics and measurements,
/// sleep), from Google's data types table. Left out on purpose: the types that need other scopes (nutrition, hydration, food,
/// ECG, irregular rhythm notifications) and the write-only ones (menstrual period, ovulation test, moods, symptoms).
/// </summary>
internal static class HealthCatalog
{
    /// <summary>Per-second heart rate is kept as 5-minute windows (minimum, average and maximum) and as daily roll-ups.</summary>
    public const int IntradayWindowSeconds = 300;

    /// <summary>The roll-up types. The minute- and second-level streams keep 5-minute windows; every one keeps daily roll-ups.</summary>
    public static IReadOnlyList<HealthRollupType> Rollups { get; } =
    [
        new(HealthMapper.DataTypes.Steps, 90, Intraday: true, "passos"),
        new(HealthMapper.DataTypes.Distance, 90, Intraday: true, "distância"),
        new(HealthMapper.DataTypes.ActiveZoneMinutes, 90, Intraday: true, "minutos em zona ativa"),
        new(HealthMapper.DataTypes.Weight, 90, Intraday: false, "peso"),
        new("heart-rate", 14, Intraday: true),
        new("floors", 90, Intraday: true),
        new("altitude", 90, Intraday: true),
        new("active-energy-burned", 90, Intraday: true),
        new("total-calories", 14, Intraday: true),
        new("active-minutes", 14, Intraday: true),
        new("time-in-heart-rate-zone", 90, Intraday: true),
        new("calories-in-heart-rate-zone", 14, Intraday: true),
        new("body-fat", 90, Intraday: false),
        new("blood-glucose", 90, Intraday: false),
        new("core-body-temperature", 90, Intraday: false),
        new("run-vo2-max", 90, Intraday: false),
        new("sedentary-period", 90, Intraday: false),
        new("swim-lengths-data", 90, Intraday: false),
    ];

    /// <summary>The point types: sessions, summaries and measurements, kept whole.</summary>
    public static IReadOnlyList<HealthPointType> Points { get; } =
    [
        new(HealthMapper.DataTypes.RestingHeartRate, HealthRecordKind.Daily, ScreenLabel: "FC de repouso"),
        new(HealthMapper.DataTypes.HeartRateVariability, HealthRecordKind.Daily, ScreenLabel: "VFC"),
        new(HealthMapper.DataTypes.OxygenSaturation, HealthRecordKind.Daily, ScreenLabel: "SpO2"),
        new(HealthMapper.DataTypes.Sleep, HealthRecordKind.Sleep, PageSize: 25, ScreenLabel: "sono"),
        new("exercise", HealthRecordKind.Interval, PageSize: 25),
        new("daily-respiratory-rate", HealthRecordKind.Daily),
        new("daily-heart-rate-zones", HealthRecordKind.Daily),
        new("daily-sleep-temperature-derivations", HealthRecordKind.Daily),
        new("daily-vo2-max", HealthRecordKind.Daily),
        new("heart-rate-variability", HealthRecordKind.Sample),
        new("oxygen-saturation", HealthRecordKind.Sample),
        new("respiratory-rate-sleep-summary", HealthRecordKind.Sample),
        new("weight", HealthRecordKind.Sample),
        new("body-fat", HealthRecordKind.Sample),
        new("height", HealthRecordKind.Sample),
        new("blood-glucose", HealthRecordKind.Sample),
        new("core-body-temperature", HealthRecordKind.Sample),
        new("vo2-max", HealthRecordKind.Sample),
        new("run-vo2-max", HealthRecordKind.Sample),
        new("activity-level", HealthRecordKind.Interval),
        new("sedentary-period", HealthRecordKind.Interval),
        new("swim-lengths-data", HealthRecordKind.Interval),
    ];
}

using MongoDB.Bson;

namespace Allstats.Data.Documents;

/// <summary>
/// The daily roll-up of one Google Health data type on one day (<c>health_rollups_daily</c>), as the API's
/// <c>dailyRollUp</c> returns it. Unique key: (<see cref="DataType"/>, <see cref="Day"/>). Values are personal data: never log them.
/// </summary>
public sealed record HealthRollupDocument
{
    /// <summary>The API's data type id, path form (for example <c>heart-rate</c>).</summary>
    public string DataType { get; init; } = "";

    /// <summary>The local civil day, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>The roll-up value object as the API sends it (for example <c>{ beatsPerMinuteAvg, beatsPerMinuteMin, beatsPerMinuteMax }</c>), with numeric text turned into numbers.</summary>
    public BsonDocument Values { get; init; } = new();
}

/// <summary>One 5-minute window of a roll-up.</summary>
public sealed record HealthIntradayWindow
{
    /// <summary>UTC start of the window.</summary>
    public DateTimeOffset Start { get; init; }

    /// <summary>UTC end of the window (exclusive; the last window of a read can be shorter).</summary>
    public DateTimeOffset End { get; init; }

    /// <summary>The roll-up value object, as in <see cref="HealthRollupDocument.Values"/>.</summary>
    public BsonDocument Values { get; init; } = new();
}

/// <summary>
/// The 5-minute roll-ups of one data type on one local day (<c>health_intraday</c>): heart rate (min, average and max),
/// steps, distance, calories and the other minute-level streams. One document per (<see cref="DataType"/>, <see cref="Day"/>)
/// instead of one per window, so a year is thousands of documents, not millions. A run re-reads whole days and replaces them.
/// Values are personal data: never log them.
/// </summary>
public sealed record HealthIntradayDocument
{
    /// <summary>The API's data type id, path form.</summary>
    public string DataType { get; init; } = "";

    /// <summary>The local day of the windows (the PC's time zone), <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>The windows that had data, in time order. Windows without any data are not stored.</summary>
    public List<HealthIntradayWindow> Windows { get; init; } = [];
}

/// <summary>
/// The raw data points of one data type on one local day (<c>health_points</c>): sleep sessions with their stages, workouts,
/// daily summaries, measurements. The points are kept as the API's JSON, in one encrypted array per (<see cref="DataType"/>,
/// <see cref="Day"/>) (<see cref="PointsCipher"/>, context <c>health_points.points</c>). A run re-reads whole days and replaces them.
/// </summary>
public sealed record HealthPointsDocument
{
    /// <summary>The API's data type id, path form.</summary>
    public string DataType { get; init; } = "";

    /// <summary>The local civil day the API's filter uses for the type (the day a sleep ended, the day the rest started).</summary>
    public string Day { get; init; } = "";

    /// <summary>How many points the day has.</summary>
    public int Count { get; init; }

    /// <summary>The JSON array of the points, encrypted.</summary>
    public string PointsCipher { get; init; } = "";
}

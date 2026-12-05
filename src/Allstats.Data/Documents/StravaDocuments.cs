namespace Allstats.Data.Documents;

/// <summary>
/// One Strava activity (<c>strava_activities</c>), unique by <see cref="ActivityId"/>. The numbers are kept plain so the screen
/// can sum them; the name and the raw JSON (which carries the map polyline, that is, places) are encrypted. Never log any field.
/// </summary>
public sealed record StravaActivityDocument
{
    /// <summary>Strava's activity id.</summary>
    public long ActivityId { get; init; }

    /// <summary>The local day it started (<c>start_date_local</c>), <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>When it started, UTC.</summary>
    public DateTimeOffset Start { get; init; }

    /// <summary>Strava's sport type (<c>Run</c>, <c>Ride</c>…).</summary>
    public string SportType { get; init; } = "";

    /// <summary>The activity name, encrypted (context <c>strava_activities.name</c>).</summary>
    public string? NameCipher { get; init; }

    /// <summary>Distance, meters.</summary>
    public double? DistanceMeters { get; init; }

    /// <summary>Time in motion, seconds.</summary>
    public int? MovingSeconds { get; init; }

    /// <summary>Total time, seconds.</summary>
    public int? ElapsedSeconds { get; init; }

    /// <summary>Elevation gain, meters.</summary>
    public double? ElevationGainMeters { get; init; }

    /// <summary>Average speed, m/s.</summary>
    public double? AverageSpeed { get; init; }

    /// <summary>Maximum speed, m/s.</summary>
    public double? MaxSpeed { get; init; }

    /// <summary>Average heart rate, bpm.</summary>
    public double? AverageHeartRate { get; init; }

    /// <summary>Maximum heart rate, bpm.</summary>
    public double? MaxHeartRate { get; init; }

    /// <summary>Average cadence.</summary>
    public double? AverageCadence { get; init; }

    /// <summary>Average power, watts.</summary>
    public double? AverageWatts { get; init; }

    /// <summary>Work, kilojoules (rides).</summary>
    public double? Kilojoules { get; init; }

    /// <summary>Relative effort (<c>suffer_score</c>).</summary>
    public double? RelativeEffort { get; init; }

    /// <summary>Indoor (trainer or treadmill).</summary>
    public bool Trainer { get; init; }

    /// <summary>Marked as a commute.</summary>
    public bool Commute { get; init; }

    /// <summary>Entered by hand (no device data, no streams).</summary>
    public bool Manual { get; init; }

    /// <summary>The gear used, Strava's id.</summary>
    public string? GearId { get; init; }

    /// <summary>Personal records set in it.</summary>
    public int? PrCount { get; init; }

    /// <summary>Achievements in it.</summary>
    public int? AchievementCount { get; init; }

    /// <summary>Kudos received.</summary>
    public int? KudosCount { get; init; }

    /// <summary>The activity as the list endpoint sent it, encrypted (context <c>strava_activities.summary</c>).</summary>
    public string SummaryCipher { get; init; } = "";

    /// <summary>Whether the detail was read (<see cref="DetailCipher"/>, <see cref="Calories"/>, <see cref="BestEfforts"/>).</summary>
    public bool HasDetail { get; init; }

    /// <summary>Calories, from the detail.</summary>
    public double? Calories { get; init; }

    /// <summary>The detail (splits, laps, best efforts, segment efforts, device…), encrypted (context <c>strava_activities.detail</c>).</summary>
    public string? DetailCipher { get; init; }

    /// <summary>The best efforts of a run (fastest 1k, 5k… inside it), from the detail.</summary>
    public List<StravaBestEffortDocument>? BestEfforts { get; init; }

    /// <summary>Whether the streams were read (stored in <c>strava_streams</c>, or none exist for it).</summary>
    public bool HasStreams { get; init; }
}

/// <summary>A best effort inside a run.</summary>
public sealed record StravaBestEffortDocument
{
    /// <summary>Strava's name of the distance (<c>5k</c>…).</summary>
    public string Name { get; init; } = "";

    /// <summary>The distance, meters.</summary>
    public double DistanceMeters { get; init; }

    /// <summary>The time, seconds.</summary>
    public int ElapsedSeconds { get; init; }
}

/// <summary>
/// The second-by-second streams of one activity (<c>strava_streams</c>): time, distance, position, altitude, speed, heart rate,
/// cadence, power, temperature… kept as Strava's JSON and encrypted whole (context <c>strava_streams.streams</c>).
/// </summary>
public sealed record StravaStreamsDocument
{
    /// <summary>Strava's activity id.</summary>
    public long ActivityId { get; init; }

    /// <summary>The stream types present.</summary>
    public List<string> Types { get; init; } = [];

    /// <summary>Samples per stream.</summary>
    public int Count { get; init; }

    /// <summary>The JSON object of the streams (by type), encrypted.</summary>
    public string StreamsCipher { get; init; } = "";
}

/// <summary>
/// The athlete (<c>strava_athlete</c>, one document): profile with gear, totals and heart-rate and power zones, as Strava's JSON,
/// encrypted (contexts <c>strava_athlete.athlete</c>, <c>.stats</c>, <c>.zones</c>).
/// </summary>
public sealed record StravaAthleteDocument
{
    /// <summary>The fixed key of the single document.</summary>
    public const string SingleKey = "athlete";

    /// <summary>Always <see cref="SingleKey"/>.</summary>
    public string Key { get; init; } = SingleKey;

    /// <summary>When it was read.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>The profile (with shoes and bikes), encrypted.</summary>
    public string AthleteCipher { get; init; } = "";

    /// <summary>The totals (recent, year, all time per sport), encrypted.</summary>
    public string? StatsCipher { get; init; }

    /// <summary>The heart-rate and power zones, encrypted.</summary>
    public string? ZonesCipher { get; init; }
}

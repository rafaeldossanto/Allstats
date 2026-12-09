using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

/// <summary>
/// The workouts block of the Saúde page. Strava comes first (sport, pace, elevation, relative effort, personal records, gear);
/// a Google Health exercise session joins only when no Strava activity covers the same time (<see cref="TrainingRules.Merge"/>),
/// so a workout recorded by both shows once, with Strava's numbers. Activity names are personal text: the screen masks them
/// while values are hidden, and nothing logs them.
/// </summary>
/// <param name="LastSuccessAt">End of the last successful <see cref="SourceIds.Strava"/> run.</param>
/// <param name="Recent">The latest activities, newest first, Strava's and Google's that Strava does not have.</param>
/// <param name="Weeks">The last <see cref="TrainingRules.WeeksShown"/> weeks (Monday to Sunday), oldest first, the current one last.</param>
/// <param name="YearTotals">This year's totals per sport group, largest time first.</param>
/// <param name="Records">The best time ever on each standard running distance that has one, shortest distance first.</param>
/// <param name="Gear">Shoes and bikes with their distance, active ones first.</param>
public sealed record TrainingOverview(
    DateTimeOffset? LastSuccessAt,
    IReadOnlyList<TrainingActivity> Recent,
    IReadOnlyList<TrainingWeek> Weeks,
    IReadOnlyList<TrainingTotal> YearTotals,
    IReadOnlyList<TrainingRecord> Records,
    IReadOnlyList<TrainingGear> Gear)
{
    /// <summary>Activities stored in all: every Strava activity plus the Google sessions of the last year that Strava does not have.</summary>
    public int ActivityCount { get; init; }

    /// <summary>The activity streak and this week day by day; <c>null</c> when it was not read.</summary>
    public TrainingStreak? Streak { get; init; }
}

/// <summary>Where a workout came from.</summary>
public enum TrainingSource
{
    /// <summary>Strava: the source that wins whenever it has the workout.</summary>
    Strava,

    /// <summary>A Google Health exercise session that no Strava activity covers.</summary>
    Google,
}

/// <summary>One activity.</summary>
/// <param name="Id">Strava's activity id; 0 for a Google session.</param>
/// <param name="Day">The local day it started, <c>yyyy-MM-dd</c>.</param>
/// <param name="Start">When it started (UTC).</param>
/// <param name="SportType">Strava's sport type (<c>Run</c>, <c>Ride</c>, <c>WeightTraining</c>…); a Google session is mapped to one (<see cref="GoogleWorkouts.SportType"/>).</param>
/// <param name="Name">The name given on Strava (or Google's display name). Personal text.</param>
public sealed record TrainingActivity(long Id, string Day, DateTimeOffset Start, string SportType, string? Name)
{
    /// <summary>Where it came from.</summary>
    public TrainingSource Source { get; init; } = TrainingSource.Strava;

    /// <summary>Total time from start to end, pauses included, seconds.</summary>
    public int? ElapsedSeconds { get; init; }

    /// <summary>Distance in meters.</summary>
    public double? DistanceMeters { get; init; }

    /// <summary>Time in motion, seconds.</summary>
    public int? MovingSeconds { get; init; }

    /// <summary>Elevation gain, meters.</summary>
    public double? ElevationGainMeters { get; init; }

    /// <summary>Average speed, m/s.</summary>
    public double? AverageSpeed { get; init; }

    /// <summary>Average heart rate, bpm.</summary>
    public double? AverageHeartRate { get; init; }

    /// <summary>Maximum heart rate, bpm.</summary>
    public double? MaxHeartRate { get; init; }

    /// <summary>Average power, watts.</summary>
    public double? AverageWatts { get; init; }

    /// <summary>Calories (from the activity detail).</summary>
    public double? Calories { get; init; }

    /// <summary>Strava's relative effort (<c>suffer_score</c>).</summary>
    public double? RelativeEffort { get; init; }

    /// <summary>Personal records set in it.</summary>
    public int? PrCount { get; init; }
}

/// <summary>One activity reduced to its day and sport, for the streak (no name, no route).</summary>
/// <param name="Day">The local day it started, <c>yyyy-MM-dd</c>.</param>
/// <param name="SportType">Strava's sport type.</param>
/// <param name="MovingSeconds">Time in motion, seconds.</param>
public sealed record TrainingDaySport(string Day, string SportType, int? MovingSeconds);

/// <summary>The activity streak, as Strava shows it: weeks in a row with an activity, and this week day by day.</summary>
/// <param name="Weeks">Weeks in a row, up to this one, with at least one activity. This week counts once it has one; until then the streak runs to last week.</param>
/// <param name="Days">Monday to Sunday of this week.</param>
public sealed record TrainingStreak(int Weeks, IReadOnlyList<TrainingStreakDay> Days);

/// <summary>One day of this week in the streak.</summary>
/// <param name="Day">The local day, <c>yyyy-MM-dd</c>.</param>
/// <param name="SportType">The sport of the day's longest activity, <c>null</c> without one.</param>
/// <param name="IsToday">Whether it is today.</param>
/// <param name="IsFuture">Whether it is still to come.</param>
public sealed record TrainingStreakDay(string Day, string? SportType, bool IsToday, bool IsFuture);

/// <summary>One week of training.</summary>
/// <param name="WeekStart">The Monday of the week, <c>yyyy-MM-dd</c>.</param>
/// <param name="Count">Activities.</param>
/// <param name="DistanceMeters">Distance, meters.</param>
/// <param name="MovingSeconds">Time in motion, seconds.</param>
/// <param name="ElevationGainMeters">Elevation gain, meters.</param>
/// <param name="RelativeEffort">Sum of relative effort.</param>
public sealed record TrainingWeek(string WeekStart, int Count, double DistanceMeters, int MovingSeconds, double ElevationGainMeters, double RelativeEffort);

/// <summary>This year's total of one sport group.</summary>
/// <param name="Group">The group (<see cref="TrainingRules.Group"/>).</param>
/// <param name="Count">Activities.</param>
/// <param name="DistanceMeters">Distance, meters.</param>
/// <param name="MovingSeconds">Time in motion, seconds.</param>
/// <param name="ElevationGainMeters">Elevation gain, meters.</param>
public sealed record TrainingTotal(string Group, int Count, double DistanceMeters, int MovingSeconds, double ElevationGainMeters);

/// <summary>A running best effort.</summary>
/// <param name="Name">Strava's name of the distance (<c>5k</c>, <c>Half-Marathon</c>…).</param>
/// <param name="DistanceMeters">The distance, meters.</param>
/// <param name="ElapsedSeconds">The best time, seconds.</param>
/// <param name="Day">The local day it was set.</param>
public sealed record TrainingRecord(string Name, double DistanceMeters, int ElapsedSeconds, string Day);

/// <summary>A pair of shoes or a bike.</summary>
/// <param name="Name">The name given on Strava.</param>
/// <param name="DistanceMeters">The distance logged with it, meters.</param>
/// <param name="IsShoe">Whether it is a pair of shoes (otherwise a bike).</param>
/// <param name="Retired">Whether it was retired on Strava.</param>
public sealed record TrainingGear(string Name, double DistanceMeters, bool IsShoe, bool Retired);

/// <summary>The pure rules of the workouts block.</summary>
public static class TrainingRules
{
    /// <summary>Weeks in the weekly chart, the current one included.</summary>
    public const int WeeksShown = 12;

    /// <summary>Activities in the recent list.</summary>
    public const int RecentShown = 8;

    /// <summary>
    /// How far apart a Google session and a Strava activity may be and still be the same workout: the clocks of two devices (or
    /// of a watch and the phone that uploaded it) rarely agree to the second.
    /// </summary>
    public static readonly TimeSpan SameWorkoutTolerance = TimeSpan.FromMinutes(2);

    /// <summary>When an activity ended: its start plus the elapsed time (or the moving time without it).</summary>
    public static DateTimeOffset End(TrainingActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return activity.Start.AddSeconds(Math.Max(0, activity.ElapsedSeconds ?? activity.MovingSeconds ?? 0));
    }

    /// <summary>Whether two activities are the same workout: their times overlap, give or take <see cref="SameWorkoutTolerance"/>.</summary>
    public static bool IsSameWorkout(TrainingActivity a, TrainingActivity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Start < End(b) + SameWorkoutTolerance && b.Start < End(a) + SameWorkoutTolerance;
    }

    /// <summary>
    /// Strava's activities plus the Google sessions that no Strava activity covers, newest first. Strava always wins: a run, a walk
    /// or any other workout recorded by both is kept once, from Strava, whatever sport each side called it; Google fills in only
    /// the workouts Strava does not have.
    /// </summary>
    public static IReadOnlyList<TrainingActivity> Merge(IEnumerable<TrainingActivity> strava, IEnumerable<TrainingActivity> google)
    {
        ArgumentNullException.ThrowIfNull(strava);
        ArgumentNullException.ThrowIfNull(google);
        List<TrainingActivity> fromStrava = strava.ToList();
        IEnumerable<TrainingActivity> missing = google
            .Where(g => !fromStrava.Exists(s => IsSameWorkout(s, g)))
            .Select(g => g with { Source = TrainingSource.Google });
        return fromStrava.Concat(missing).OrderByDescending(a => a.Start).ToList();
    }

    /// <summary>The Monday of the week <paramref name="day"/> is in.</summary>
    public static string WeekStart(string day)
    {
        DateOnly date = DayKey.Parse(day);
        int back = ((int)date.DayOfWeek + 6) % 7;
        return DayKey.ToText(date.AddDays(-back));
    }

    /// <summary>The weeks of the chart ending with the week of <paramref name="today"/>, oldest first, zero where there was nothing.</summary>
    public static IReadOnlyList<TrainingWeek> Weeks(IEnumerable<TrainingActivity> activities, string today, int weeks = WeeksShown)
    {
        ArgumentNullException.ThrowIfNull(activities);
        string last = WeekStart(today);
        string first = DayKey.AddDays(last, -7 * (weeks - 1));
        Dictionary<string, List<TrainingActivity>> byWeek = activities
            .Where(a => string.CompareOrdinal(a.Day, first) >= 0 && string.CompareOrdinal(a.Day, DayKey.AddDays(last, 6)) <= 0)
            .GroupBy(a => WeekStart(a.Day), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var result = new List<TrainingWeek>(weeks);
        for (int i = 0; i < weeks; i++)
        {
            string start = DayKey.AddDays(first, 7 * i);
            List<TrainingActivity> list = byWeek.TryGetValue(start, out List<TrainingActivity>? found) ? found : [];
            result.Add(new TrainingWeek(
                start,
                list.Count,
                list.Sum(a => a.DistanceMeters ?? 0),
                list.Sum(a => a.MovingSeconds ?? 0),
                list.Sum(a => a.ElevationGainMeters ?? 0),
                list.Sum(a => a.RelativeEffort ?? 0)));
        }

        return result;
    }

    /// <summary>
    /// The streak at <paramref name="today"/>: the weeks in a row with an activity, ending this week when it has one,
    /// otherwise last week (the week is not over yet), and this week's days with the sport of each day's longest activity.
    /// </summary>
    public static TrainingStreak Streak(IEnumerable<TrainingDaySport> activities, string today)
    {
        ArgumentNullException.ThrowIfNull(activities);
        List<TrainingDaySport> past = activities.Where(a => string.CompareOrdinal(a.Day, today) <= 0).ToList();
        var activeWeeks = new HashSet<string>(past.Select(a => WeekStart(a.Day)), StringComparer.Ordinal);

        string thisWeek = WeekStart(today);
        string week = activeWeeks.Contains(thisWeek) ? thisWeek : DayKey.AddDays(thisWeek, -7);
        int weeks = 0;
        while (activeWeeks.Contains(week))
        {
            weeks++;
            week = DayKey.AddDays(week, -7);
        }

        Dictionary<string, string> sportByDay = past
            .Where(a => string.CompareOrdinal(a.Day, thisWeek) >= 0)
            .GroupBy(a => a.Day, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.MovingSeconds ?? 0).First().SportType, StringComparer.Ordinal);

        var days = new List<TrainingStreakDay>(7);
        for (int i = 0; i < 7; i++)
        {
            string day = DayKey.AddDays(thisWeek, i);
            int order = string.CompareOrdinal(day, today);
            days.Add(new TrainingStreakDay(day, sportByDay.GetValueOrDefault(day), order == 0, order > 0));
        }

        return new TrainingStreak(weeks, days);
    }

    /// <summary>The sport group of a Strava sport type: <c>run</c>, <c>ride</c>, <c>swim</c>, <c>walk</c> or <c>other</c>.</summary>
    public static string Group(string sportType) => sportType switch
    {
        "Run" or "TrailRun" or "VirtualRun" => "run",
        "Ride" or "MountainBikeRide" or "GravelRide" or "EBikeRide" or "EMountainBikeRide" or "VirtualRide" or "Velomobile" or "Handcycle" => "ride",
        "Swim" => "swim",
        "Walk" or "Hike" => "walk",
        _ => "other",
    };

    /// <summary>Whether a sport type counts for the running records.</summary>
    public static bool IsRun(string sportType) => Group(sportType) == "run";

    /// <summary>The standard running distances shown as records, in order: Strava's best-effort name and the distance in meters.</summary>
    public static IReadOnlyList<(string Name, double Meters)> RecordDistances { get; } =
    [
        ("1k", 1000),
        ("1 mile", 1609.34),
        ("5k", 5000),
        ("10k", 10000),
        ("Half-Marathon", 21097.5),
        ("Marathon", 42195),
    ];

    /// <summary>The best (shortest) time per standard distance among the efforts, in <see cref="RecordDistances"/> order.</summary>
    public static IReadOnlyList<TrainingRecord> Records(IEnumerable<TrainingRecord> efforts)
    {
        ArgumentNullException.ThrowIfNull(efforts);
        Dictionary<string, TrainingRecord> best = efforts
            .Where(e => e.ElapsedSeconds > 0)
            .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.ElapsedSeconds).ThenBy(e => e.Day, StringComparer.Ordinal).First(), StringComparer.OrdinalIgnoreCase);
        return RecordDistances
            .Where(d => best.ContainsKey(d.Name))
            .Select(d => best[d.Name] with { Name = d.Name })
            .ToList();
    }
}

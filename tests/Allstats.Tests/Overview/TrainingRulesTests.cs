using Allstats.Core.Overview;

namespace Allstats.Tests.Overview;

public class TrainingRulesTests
{
    private static TrainingActivity Run(string day, double meters, int seconds = 1800) =>
        new(1, day, DateTimeOffset.Parse(day + "T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "Run", "Corrida")
        {
            DistanceMeters = meters,
            MovingSeconds = seconds,
            ElevationGainMeters = 10,
            RelativeEffort = 20,
        };

    [Theory]
    [InlineData("2026-11-30", "2026-11-30")] // Monday
    [InlineData("2026-12-02", "2026-11-30")]
    [InlineData("2026-12-06", "2026-11-30")] // Sunday closes the week
    [InlineData("2026-12-07", "2026-12-07")]
    public void A_week_starts_on_monday(string day, string monday) => Assert.Equal(monday, TrainingRules.WeekStart(day));

    [Fact]
    public void Weeks_are_oldest_first_with_empty_weeks_and_the_current_one_last()
    {
        IReadOnlyList<TrainingWeek> weeks = TrainingRules.Weeks(
            [Run("2026-12-01", 5000), Run("2026-12-02", 7000), Run("2026-11-17", 10000), Run("2026-08-01", 42195)],
            "2026-12-02",
            4);

        Assert.Equal(["2026-11-09", "2026-11-16", "2026-11-23", "2026-11-30"], weeks.Select(w => w.WeekStart));
        Assert.Equal([0, 1, 0, 2], weeks.Select(w => w.Count));
        Assert.Equal(12000, weeks[^1].DistanceMeters);
        Assert.Equal(3600, weeks[^1].MovingSeconds);
        Assert.Equal(40, weeks[^1].RelativeEffort);
    }

    [Theory]
    [InlineData("Run", "run")]
    [InlineData("TrailRun", "run")]
    [InlineData("GravelRide", "ride")]
    [InlineData("Swim", "swim")]
    [InlineData("Hike", "walk")]
    [InlineData("WeightTraining", "other")]
    [InlineData("SomethingNew", "other")]
    public void Sport_types_fall_in_groups(string sport, string group) => Assert.Equal(group, TrainingRules.Group(sport));

    [Fact]
    public void Records_keep_the_fastest_time_per_distance_in_distance_order()
    {
        IReadOnlyList<TrainingRecord> records = TrainingRules.Records(
        [
            new TrainingRecord("10k", 10000, 2900, "2026-05-01"),
            new TrainingRecord("5k", 5000, 1500, "2026-03-01"),
            new TrainingRecord("5K", 5000, 1420, "2026-06-01"),
            new TrainingRecord("1k", 1000, 0, "2026-06-01"),   // invalid
            new TrainingRecord("400m", 400, 80, "2026-06-01"), // not a shown distance
        ]);

        Assert.Equal(["5k", "10k"], records.Select(r => r.Name));
        Assert.Equal(1420, records[0].ElapsedSeconds);
        Assert.Equal("2026-06-01", records[0].Day);
    }

    private static TrainingDaySport Day(string day, string sport = "Run", int seconds = 1800) => new(day, sport, seconds);

    [Fact]
    public void The_streak_counts_weeks_in_a_row_up_to_this_week()
    {
        // Today is Wednesday 2026-12-02: this week and the two before have workouts, the one before that does not.
        TrainingStreak streak = TrainingRules.Streak(
            [Day("2026-12-01"), Day("2026-11-27"), Day("2026-11-16"), Day("2026-11-03")],
            "2026-12-02");

        Assert.Equal(3, streak.Weeks);
    }

    [Fact]
    public void A_week_without_a_workout_yet_does_not_break_the_streak()
    {
        TrainingStreak streak = TrainingRules.Streak([Day("2026-11-27"), Day("2026-11-20")], "2026-12-02");

        Assert.Equal(2, streak.Weeks);
    }

    [Fact]
    public void A_whole_week_without_a_workout_ends_the_streak()
    {
        Assert.Equal(0, TrainingRules.Streak([Day("2026-11-18")], "2026-12-02").Weeks);
        Assert.Equal(0, TrainingRules.Streak([], "2026-12-02").Weeks);
    }

    [Fact]
    public void The_week_shows_each_day_with_its_longest_sport_today_and_the_days_to_come()
    {
        TrainingStreak streak = TrainingRules.Streak(
            [Day("2026-11-30", "Walk", 600), Day("2026-11-30", "WeightTraining", 3000), Day("2026-12-02", "Ride"), Day("2026-12-04", "Run")],
            "2026-12-02");

        Assert.Equal(DayKeys("2026-11-30", 7), streak.Days.Select(d => d.Day));
        Assert.Equal(["WeightTraining", null, "Ride", null, null, null, null], streak.Days.Select(d => d.SportType));
        Assert.True(streak.Days[2].IsToday);
        Assert.Equal([false, false, false, true, true, true, true], streak.Days.Select(d => d.IsFuture));
    }

    private static TrainingActivity At(string start, int seconds, string sport = "Run", long id = 1) =>
        new(id, start[..10], DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture), sport, null) { MovingSeconds = seconds };

    [Fact]
    public void Strava_wins_over_a_google_session_at_the_same_time_whatever_the_sport()
    {
        TrainingActivity strava = At("2026-12-01T09:00:00Z", 3000) with { ElapsedSeconds = 3300 };
        TrainingActivity sameRun = At("2026-12-01T09:01:00Z", 2900, id: 0);
        TrainingActivity sameAsWalk = At("2026-12-01T09:40:00Z", 1200, "Walk", 0);     // starts before Strava's run ends
        TrainingActivity justAfter = At("2026-12-01T09:56:00Z", 600, "Walk", 0);       // 1 min after the end: within the tolerance
        TrainingActivity evening = At("2026-12-01T19:00:00Z", 1800, "Walk", 0);

        IReadOnlyList<TrainingActivity> merged = TrainingRules.Merge([strava], [sameRun, sameAsWalk, justAfter, evening]);

        Assert.Equal([TrainingSource.Google, TrainingSource.Strava], merged.Select(a => a.Source)); // newest first
        Assert.Equal(evening.Start, merged[0].Start);
        Assert.Same(strava, merged[1]);
    }

    [Fact]
    public void A_google_session_away_from_every_strava_activity_is_kept()
    {
        TrainingActivity strava = At("2026-12-01T09:00:00Z", 1800);
        TrainingActivity later = At("2026-12-01T09:33:00Z", 900, "Walk", 0);             // 3 min after the end
        TrainingActivity earlier = At("2026-12-01T08:00:00Z", 1200, "Yoga", 0);         // ends 40 min before

        IReadOnlyList<TrainingActivity> merged = TrainingRules.Merge([strava], [later, earlier]);

        Assert.Equal(3, merged.Count);
        Assert.Equal(["Walk", "Run", "Yoga"], merged.Select(a => a.SportType));
        Assert.All(merged.Where(a => a.SportType != "Run"), a => Assert.Equal(TrainingSource.Google, a.Source));
    }

    [Fact]
    public void Without_strava_every_google_session_is_kept_and_without_google_strava_is_unchanged()
    {
        TrainingActivity walk = At("2026-12-01T09:00:00Z", 1800, "Walk", 0);
        TrainingActivity run = At("2026-12-02T09:00:00Z", 1800);

        Assert.Equal([TrainingSource.Google], TrainingRules.Merge([], [walk]).Select(a => a.Source));
        Assert.Equal([run], TrainingRules.Merge([run], []));
    }

    [Fact]
    public void An_activity_without_times_ends_where_it_starts()
    {
        TrainingActivity manual = new(1, "2026-12-01", DateTimeOffset.Parse("2026-12-01T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "Run", null);

        Assert.Equal(manual.Start, TrainingRules.End(manual));
        Assert.True(TrainingRules.IsSameWorkout(manual, At("2026-12-01T09:01:00Z", 600, id: 0)));
        Assert.False(TrainingRules.IsSameWorkout(manual, At("2026-12-01T09:03:00Z", 600, id: 0)));
    }

    private static IEnumerable<string> DayKeys(string from, int count) =>
        Enumerable.Range(0, count).Select(i => Allstats.Core.Collection.DayKey.AddDays(from, i));
}

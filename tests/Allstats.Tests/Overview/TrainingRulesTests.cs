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
}

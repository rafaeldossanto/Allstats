using Allstats.Core.Overview;

namespace Allstats.Tests.Overview;

/// <summary>Google Health exercise points read as workouts. Every value is fictitious.</summary>
public class GoogleWorkoutsTests
{
    [Fact]
    public void A_session_is_read_with_its_times_distance_and_heart_rate()
    {
        const string point = """
            {"dataPointName":"users/me/dataTypes/exercise/dataPoints/ex-1",
             "exercise":{"interval":{"startTime":"2026-03-08T10:00:00Z","startUtcOffset":"-10800s","endTime":"2026-03-08T10:50:00Z","endUtcOffset":"-10800s"},
                         "exerciseType":"RUNNING","displayName":"Corrida Exemplo","activeDuration":"2700s",
                         "metricsSummary":{"distanceMillimeters":"8100000","caloriesKcal":520.5,"averageHeartRateBeatsPerMinute":"148","elevationGainMillimeters":35000}}}
            """;

        TrainingActivity run = Assert.IsType<TrainingActivity>(GoogleWorkouts.Parse("2026-03-08", point));

        Assert.Equal(TrainingSource.Google, run.Source);
        Assert.Equal(0, run.Id);
        Assert.Equal("2026-03-08", run.Day);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero), run.Start);
        Assert.Equal("Run", run.SportType);
        Assert.Equal("Corrida Exemplo", run.Name);
        Assert.Equal(3000, run.ElapsedSeconds);
        Assert.Equal(2700, run.MovingSeconds);
        Assert.Equal(8100, run.DistanceMeters);
        Assert.Equal(3, run.AverageSpeed);
        Assert.Equal(148, run.AverageHeartRate);
        Assert.Equal(35, run.ElevationGainMeters);
        Assert.Equal(520.5, run.Calories);
    }

    [Fact]
    public void A_session_without_a_summary_takes_its_time_from_the_interval()
    {
        TrainingActivity yoga = Assert.IsType<TrainingActivity>(GoogleWorkouts.Parse(
            "2026-03-09",
            """{"exercise":{"interval":{"startTime":"2026-03-09T20:00:00Z","endTime":"2026-03-09T20:30:00Z"},"exerciseType":"YOGA"}}"""));

        Assert.Equal("Yoga", yoga.SportType);
        Assert.Null(yoga.Name);
        Assert.Equal(1800, yoga.MovingSeconds);
        Assert.Null(yoga.DistanceMeters);
        Assert.Null(yoga.AverageSpeed);
    }

    [Fact]
    public void Points_without_a_start_or_that_are_not_json_are_skipped()
    {
        IReadOnlyList<TrainingActivity> read = GoogleWorkouts.Read("2026-03-09",
        [
            "not json",
            """{"exercise":{"exerciseType":"WALKING"}}""",
            """{"exercise":{"interval":{"startTime":"not a time"}}}""",
            """{"exercise":{"interval":{"startTime":"2026-03-09T08:00:00Z"},"exerciseType":"WALKING"}}""",
        ]);

        TrainingActivity walk = Assert.Single(read);
        Assert.Equal("Walk", walk.SportType);
        Assert.Null(walk.MovingSeconds);
        Assert.Equal(walk.Start, TrainingRules.End(walk));
    }

    [Theory]
    [InlineData("RUNNING", "Run")]
    [InlineData("TREADMILL_RUNNING", "VirtualRun")]
    [InlineData("TRAIL_RUNNING", "TrailRun")]
    [InlineData("WALKING", "Walk")]
    [InlineData("HIKING", "Hike")]
    [InlineData("BIKING", "Ride")]
    [InlineData("MOUNTAIN_BIKING", "MountainBikeRide")]
    [InlineData("STATIONARY_BIKING", "VirtualRide")]
    [InlineData("SWIMMING", "Swim")]
    [InlineData("WEIGHTLIFTING", "WeightTraining")]
    [InlineData("STRENGTH_TRAINING", "WeightTraining")]
    [InlineData("HIIT", "HighIntensityIntervalTraining")]
    [InlineData("ROWING_MACHINE", "Rowing")]
    [InlineData("ELLIPTICAL", "Elliptical")]
    [InlineData("TENNIS", "Tennis")]
    [InlineData("DANCING", "Workout")]
    [InlineData(null, "Workout")]
    public void Google_exercise_types_become_strava_sport_types(string? exerciseType, string sportType) =>
        Assert.Equal(sportType, GoogleWorkouts.SportType(exerciseType));
}

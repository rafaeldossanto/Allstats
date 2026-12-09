using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Overview;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data.Tests;

/// <summary>The Strava collections and the workouts block of the health overview, over a real MongoDB. Every value is fictitious.</summary>
public class StravaRepositoryTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StravaActivityData Activity(long id, string day, string sport = "Run", string name = "Corrida Exemplo", double distance = 10_000, int seconds = 3000) =>
        new(id, day, DateTimeOffset.Parse(day + "T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture), sport, name,
            $$$"""{"id":{{{id}}},"name":"{{{name}}}","map":{"summary_polyline":"fake_polyline_{{{id}}}"}}""")
        {
            DistanceMeters = distance,
            MovingSeconds = seconds,
            ElevationGainMeters = 40,
            AverageSpeed = distance / seconds,
            AverageHeartRate = 150,
            RelativeEffort = 50,
            PrCount = 0,
        };

    private static StravaActivityDetailData Detail(long id, int fiveK) =>
        new(id, $$"""{"id":{{id}},"device_name":"Relógio Exemplo"}""", 700,
            [new StravaBestEffortDocument { Name = "1k", DistanceMeters = 1000, ElapsedSeconds = fiveK / 5 }, new StravaBestEffortDocument { Name = "5k", DistanceMeters = 5000, ElapsedSeconds = fiveK }]);

    [Fact]
    public async Task Activities_are_stored_with_names_and_raw_json_encrypted_and_read_back()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        StravaActivityRepository activities = host.StravaActivities;

        Assert.Equal(2, await activities.UpsertSummariesAsync([Activity(1, "2026-03-18"), Activity(2, "2026-03-19", "WeightTraining", "Treino Exemplo", 0, 2700)], Ct));
        await activities.SaveDetailAsync(Detail(1, 1500), Ct);

        BsonDocument raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.StravaActivities)
            .Find(Builders<BsonDocument>.Filter.Eq("activityId", 1L)).SingleAsync(Ct);
        string text = raw.ToJson();
        Assert.DoesNotContain("Corrida Exemplo", text, StringComparison.Ordinal);
        Assert.DoesNotContain("fake_polyline", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Relógio Exemplo", text, StringComparison.Ordinal);
        Assert.StartsWith("v1:", raw["nameCipher"].AsString);
        Assert.StartsWith("v1:", raw["summaryCipher"].AsString);
        Assert.StartsWith("v1:", raw["detailCipher"].AsString);

        StravaStoredActivity stored = (await activities.GetAsync(1, Ct))!;
        Assert.Equal("Corrida Exemplo", stored.Activity.Name);
        Assert.Equal(10_000, stored.Activity.DistanceMeters);
        Assert.Equal(700, stored.Activity.Calories);
        Assert.Contains("fake_polyline_1", stored.SummaryJson, StringComparison.Ordinal);
        Assert.Contains("Relógio Exemplo", stored.DetailJson!, StringComparison.Ordinal);
        Assert.Equal(2, await activities.CountAsync(Ct));
        Assert.Equal(new DateTimeOffset(2026, 3, 19, 9, 0, 0, TimeSpan.Zero), await activities.GetLatestStartAsync(Ct));
    }

    [Fact]
    public async Task A_new_summary_keeps_what_was_already_read_and_pending_lists_what_is_missing()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        StravaActivityRepository activities = host.StravaActivities;
        await activities.UpsertSummariesAsync([Activity(1, "2026-03-17"), Activity(2, "2026-03-18"), Activity(3, "2026-03-19", "WeightTraining")], Ct);
        await activities.SaveDetailAsync(Detail(1, 1500), Ct);
        await activities.MarkStreamsReadAsync(1, Ct);
        await activities.SaveDetailAsync(Detail(2, 1450), Ct);

        // Renamed on Strava: the summary changes, the detail and the streams flag stay.
        await activities.UpsertSummariesAsync([Activity(1, "2026-03-17", name: "Corrida renomeada")], Ct);

        Assert.Equal("Corrida renomeada", (await activities.GetAsync(1, Ct))!.Activity.Name);
        Assert.NotNull((await activities.GetAsync(1, Ct))!.DetailJson);
        IReadOnlyList<(long Id, bool NeedsDetail, bool NeedsStreams, bool Manual)> pending = await activities.GetPendingAsync(10, Ct);
        Assert.Equal([3L, 2L], pending.Select(p => p.Id)); // newest first, the complete one left out
        Assert.Equal((3L, true, true, false), pending[0]);
        Assert.Equal((2L, false, true, false), pending[1]);
        Assert.Equal([2L, 3L], (await activities.GetIdsStartedFromAsync(new DateTimeOffset(2026, 3, 18, 0, 0, 0, TimeSpan.Zero), Ct)).Order());

        Assert.Equal(1, await activities.DeleteAsync([3, 99], Ct));
        Assert.Equal(2, await activities.CountAsync(Ct));
    }

    [Fact]
    public async Task Streams_and_the_athlete_are_stored_encrypted()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        const string streams = """{"latlng":{"data":[[-10.5,-20.5]]},"heartrate":{"data":[141]}}""";
        await host.StravaStreams.UpsertAsync(new StravaStreamsData(5, ["heartrate", "latlng"], 1, streams), Ct);
        await host.StravaAthlete.SaveAsync(new StravaAthleteData(TestHost.Now, """{"firstname":"Ana","shoes":[]}""", """{"ytd":1}""", null), Ct);

        BsonDocument rawStreams = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.StravaStreams).Find(FilterDefinition<BsonDocument>.Empty).SingleAsync(Ct);
        Assert.DoesNotContain("-10.5", rawStreams.ToJson(), StringComparison.Ordinal);
        Assert.StartsWith("v1:", rawStreams["streamsCipher"].AsString);
        BsonDocument rawAthlete = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.StravaAthlete).Find(FilterDefinition<BsonDocument>.Empty).SingleAsync(Ct);
        Assert.DoesNotContain("Ana", rawAthlete.ToJson(), StringComparison.Ordinal);

        StravaStreamsData read = (await host.StravaStreams.GetAsync(5, Ct))!;
        Assert.Equal(streams, read.StreamsJson);
        Assert.Equal(["heartrate", "latlng"], read.Types);
        StravaAthleteData athlete = (await host.StravaAthlete.GetAsync(Ct))!;
        Assert.Contains("Ana", athlete.AthleteJson, StringComparison.Ordinal);
        Assert.Null(athlete.ZonesJson);

        await host.StravaStreams.DeleteAsync([5], Ct);
        Assert.Null(await host.StravaStreams.GetAsync(5, Ct));
    }

    [Fact]
    public async Task Without_strava_data_the_health_overview_has_no_workouts_block()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        HealthOverview health = await host.HealthQuery.GetAsync(Ct);

        Assert.Null(health.Training);
    }

    [Fact]
    public async Task The_workouts_block_sums_weeks_and_the_year_and_keeps_the_best_records_and_the_gear()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync(); // today is Friday 2026-03-20
        StravaActivityRepository activities = host.StravaActivities;
        await activities.UpsertSummariesAsync(
        [
            Activity(1, "2025-12-30"),                         // last year: weeks yes (if shown), year no
            Activity(2, "2026-03-09", distance: 5000, seconds: 1500),
            Activity(3, "2026-03-16"),                         // this week (Monday)
            Activity(4, "2026-03-19", "Ride", "Pedal Exemplo", 30_000, 3600),
            Activity(5, "2026-03-20", "WeightTraining", "Treino Exemplo", 0, 2700),
        ], Ct);
        await activities.SaveDetailAsync(Detail(2, 1500), Ct);
        await activities.SaveDetailAsync(Detail(3, 1450), Ct);
        await activities.SaveDetailAsync(Detail(4, 900), Ct); // a ride's efforts never count as running records
        await host.StravaAthlete.SaveAsync(new StravaAthleteData(TestHost.Now,
            """{"shoes":[{"name":"Tênis Velho","distance":900000.0,"retired":true},{"name":"Tênis Novo","distance":120000.0,"retired":false}],"bikes":[{"name":"Bicicleta Exemplo","distance":2000000.0}]}""", null, null), Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Strava, TestHost.Now, TestHost.Now.AddSeconds(2), SyncRunStatus.Ok, null, null, 5), Ct);

        TrainingOverview training = (await host.HealthQuery.GetAsync(Ct)).Training!;

        Assert.Equal(TestHost.Now.AddSeconds(2), training.LastSuccessAt);
        Assert.Equal(5, training.ActivityCount);
        Assert.Equal([5L, 4L, 3L, 2L, 1L], training.Recent.Select(a => a.Id));
        Assert.Equal("Pedal Exemplo", training.Recent[1].Name);

        Assert.Equal(TrainingRules.WeeksShown, training.Weeks.Count);
        TrainingWeek current = training.Weeks[^1];
        Assert.Equal("2026-03-16", current.WeekStart);
        Assert.Equal(3, current.Count);
        Assert.Equal(40_000, current.DistanceMeters);
        Assert.Equal(1, training.Weeks[^2].Count);
        Assert.Equal(5000, training.Weeks[^2].DistanceMeters);

        TrainingTotal run = Assert.Single(training.YearTotals, t => t.Group == "run");
        Assert.Equal(2, run.Count); // 2025's run is left out
        Assert.Equal(15_000, run.DistanceMeters);
        Assert.Equal(["run", "ride", "other"], training.YearTotals.Select(t => t.Group)); // largest time first

        Assert.Equal(["1k", "5k"], training.Records.Select(r => r.Name));
        Assert.Equal(1450, training.Records[1].ElapsedSeconds);
        Assert.Equal("2026-03-16", training.Records[1].Day);

        TrainingStreak streak = Assert.IsType<TrainingStreak>(training.Streak);
        Assert.Equal(2, streak.Weeks); // this week and the week of 2026-03-09
        Assert.Equal(["Run", null, null, "Ride", "WeightTraining", null, null], streak.Days.Select(d => d.SportType));

        Assert.Equal(["Bicicleta Exemplo", "Tênis Novo", "Tênis Velho"], training.Gear.Select(g => g.Name)); // active first, then distance
        Assert.False(training.Gear[0].IsShoe);
        Assert.True(training.Gear[1].IsShoe);
        Assert.True(training.Gear[2].Retired);
    }

    [Fact]
    public async Task Google_sessions_fill_in_only_the_workouts_strava_does_not_have()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync(); // today is Friday 2026-03-20
        await host.StravaActivities.UpsertSummariesAsync(
        [
            Activity(1, "2026-03-18") with { ElapsedSeconds = 3100 },                        // 09:00 to 09:51:40
            Activity(2, "2026-03-19", "Walk", "Caminhada Exemplo", 3000, 2400),           // 09:00, no elapsed: ends with the moving time
        ], Ct);
        await host.HealthPoints.UpsertAsync(
        [
            new HealthPointsData(GoogleWorkouts.DataType, "2026-03-18", [Exercise("2026-03-18T09:01:00Z", "2026-03-18T09:50:00Z", "RUNNING", 9800)]), // Strava's run
            new HealthPointsData(GoogleWorkouts.DataType, "2026-03-19",
            [
                Exercise("2026-03-19T09:00:30Z", "2026-03-19T09:41:00Z", "WALKING", 3100),  // Strava's walk
                Exercise("2026-03-19T18:00:00Z", "2026-03-19T18:45:00Z", "WALKING", 4000),  // not on Strava
            ]),
            new HealthPointsData(GoogleWorkouts.DataType, "2026-03-20", [Exercise("2026-03-20T07:00:00Z", "2026-03-20T07:30:00Z", "YOGA", null)]),
        ], Ct);

        TrainingOverview training = (await host.HealthQuery.GetAsync(Ct)).Training!;

        Assert.Equal(4, training.ActivityCount);
        Assert.Equal(
            [("Yoga", TrainingSource.Google), ("Walk", TrainingSource.Google), ("Walk", TrainingSource.Strava), ("Run", TrainingSource.Strava)],
            training.Recent.Select(a => (a.SportType, a.Source)));
        Assert.Equal(10_000, training.Recent[3].DistanceMeters); // Strava's numbers, not Google's
        Assert.Equal(4000, training.Recent[1].DistanceMeters);
        Assert.Equal(4, training.Weeks[^1].Count);               // this week: two from Strava, two from Google
        Assert.Equal(17_000, training.Weeks[^1].DistanceMeters);
        Assert.Equal(["Run", "Walk", "Yoga"], training.Streak!.Days.Skip(2).Take(3).Select(d => d.SportType));
    }

    [Fact]
    public async Task Google_sessions_alone_make_a_workouts_block()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.HealthPoints.UpsertAsync(
            [new HealthPointsData(GoogleWorkouts.DataType, "2026-03-17", [Exercise("2026-03-17T10:00:00Z", "2026-03-17T10:40:00Z", "RUNNING", 7000)])], Ct);

        TrainingOverview training = (await host.HealthQuery.GetAsync(Ct)).Training!;

        TrainingActivity run = Assert.Single(training.Recent);
        Assert.Equal(TrainingSource.Google, run.Source);
        Assert.Equal(1, training.ActivityCount);
        Assert.Equal(1, training.Streak!.Weeks);
    }

    private static string Exercise(string start, string end, string type, double? meters)
    {
        string summary = meters is { } m ? ",\"metricsSummary\":{\"distanceMillimeters\":\"" + (m * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}" : "";
        return "{\"dataPointName\":\"users/me/dataTypes/exercise/dataPoints/x\",\"exercise\":{\"interval\":{\"startTime\":\"" + start + "\",\"endTime\":\"" + end
            + "\"},\"exerciseType\":\"" + type + "\"" + summary + "}}";
    }

    [Fact]
    public void Gear_from_an_unreadable_profile_is_empty()
    {
        Assert.Empty(HealthOverviewQuery.ReadGear("not json"));
        Assert.Empty(HealthOverviewQuery.ReadGear("""{"shoes":"x"}"""));
    }
}

using System.Text.Json;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data.Tests;

/// <summary>The Google Health archive collections, over a real MongoDB. Every value is fictitious.</summary>
public class HealthArchiveRepositoryTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BsonDocument Values(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return HealthBson.FromJson(document.RootElement);
    }

    [Fact]
    public async Task Points_are_stored_encrypted_and_a_day_is_replaced_as_a_whole()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var points = new HealthPointRepository(host.Database, host.DataKey);
        const string night = """{"dataPointName":"users/me/dataTypes/sleep/dataPoints/fake-1","sleep":{"stages":[{"type":"DEEP"}],"summary":{"minutesAsleep":"417"}}}""";

        Assert.Equal(2, await points.UpsertAsync(
        [
            new HealthPointsData("sleep", "2026-03-19", [night]),
            new HealthPointsData("exercise", "2026-03-19", ["""{"exercise":{"exerciseType":"RUNNING"}}""", """{"exercise":{"exerciseType":"YOGA"}}"""]),
        ], Ct));

        BsonDocument raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.HealthPoints)
            .Find(Builders<BsonDocument>.Filter.Eq("dataType", "sleep")).SingleAsync(Ct);
        // A field name, not the number: a short number can show up by chance inside the document's random ObjectId.
        Assert.DoesNotContain("minutesAsleep", raw.ToJson());
        Assert.DoesNotContain("DEEP", raw.ToJson());
        Assert.StartsWith("v1:", raw["pointsCipher"].AsString);
        Assert.Equal(1, raw["count"].AsInt32);

        HealthPointsData read = Assert.Single(await points.GetRangeAsync("sleep", "2026-03-01", "2026-03-31", Ct));
        Assert.Equal(night, Assert.Single(read.Points));

        // A new read of the day replaces its points; other types and days are untouched.
        await points.UpsertAsync([new HealthPointsData("exercise", "2026-03-19", ["""{"exercise":{"exerciseType":"WALKING"}}"""])], Ct);
        HealthPointsData exercise = Assert.Single(await points.GetRangeAsync("exercise", "2026-03-19", "2026-03-19", Ct));
        Assert.Contains("WALKING", Assert.Single(exercise.Points), StringComparison.Ordinal);
        Assert.Single(await points.GetRangeAsync("sleep", "2026-03-19", "2026-03-19", Ct));
    }

    [Fact]
    public async Task Daily_roll_ups_and_5_minute_windows_round_trip_with_numbers()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var rollups = new HealthRollupRepository(host.Database);
        var intraday = new HealthIntradayRepository(host.Database);
        DateTimeOffset at = new(2026, 3, 19, 10, 0, 0, TimeSpan.Zero);

        await rollups.UpsertAsync(
        [
            new HealthRollupDocument { DataType = "heart-rate", Day = "2026-03-19", Values = Values("""{"beatsPerMinuteAvg":"71","beatsPerMinuteMin":"52","beatsPerMinuteMax":"133"}""") },
            new HealthRollupDocument { DataType = "steps", Day = "2026-03-19", Values = Values("""{"countSum":"8000"}""") },
        ], Ct);
        await rollups.UpsertAsync([new HealthRollupDocument { DataType = "steps", Day = "2026-03-19", Values = Values("""{"countSum":"9100"}""") }], Ct);
        await intraday.UpsertAsync(
        [
            new HealthIntradayDocument
            {
                DataType = "heart-rate",
                Day = "2026-03-19",
                Windows =
                [
                    new HealthIntradayWindow { Start = at, End = at.AddMinutes(5), Values = Values("""{"beatsPerMinuteAvg":"64","beatsPerMinuteMin":"60","beatsPerMinuteMax":"70"}""") },
                    new HealthIntradayWindow { Start = at.AddMinutes(5), End = at.AddMinutes(10), Values = Values("""{"beatsPerMinuteAvg":66.5,"beatsPerMinuteMin":61,"beatsPerMinuteMax":75}""") },
                ],
            },
        ], Ct);

        HealthRollupDocument steps = Assert.Single(await rollups.GetRangeAsync("steps", "2026-03-01", "2026-03-31", Ct));
        Assert.Equal(9100, steps.Values["countSum"].ToInt64());
        HealthRollupDocument heart = Assert.Single(await rollups.GetRangeAsync("heart-rate", "2026-03-19", "2026-03-19", Ct));
        Assert.Equal(133, heart.Values["beatsPerMinuteMax"].ToInt64());

        HealthIntradayDocument day = Assert.Single(await intraday.GetRangeAsync("heart-rate", "2026-03-19", "2026-03-19", Ct));
        Assert.Equal(2, day.Windows.Count);
        Assert.Equal(at, day.Windows[0].Start);
        Assert.Equal(60, day.Windows[0].Values["beatsPerMinuteMin"].ToInt64());
        Assert.Equal(66.5, day.Windows[1].Values["beatsPerMinuteAvg"].ToDouble());

        BsonDocument raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.HealthIntraday)
            .Find(FilterDefinition<BsonDocument>.Empty).SingleAsync(Ct);
        Assert.Equal(BsonType.DateTime, raw["windows"][0]["start"].BsonType);
        Assert.Equal(BsonType.Int64, raw["windows"][0]["values"]["beatsPerMinuteAvg"].BsonType);
        Assert.Empty(await intraday.GetRangeAsync("steps", "2026-03-19", "2026-03-19", Ct));
    }
}

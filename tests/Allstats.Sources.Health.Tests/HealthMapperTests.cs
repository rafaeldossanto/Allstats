using System.Text.Json;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Health.Tests;

public sealed class HealthMapperTests
{
    private static List<JsonElement> Points(string json, string property)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(property).EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private static List<JsonElement> Rollups(string valueProperty, string valueJson, params (int Y, int M, int D)[] days) =>
        Points(Rig.Rollup(valueProperty, valueJson, days), "rollupDataPoints");

    [Fact]
    public void Steps_come_from_count_sum_which_the_api_sends_as_text()
    {
        Dictionary<string, double> steps = HealthMapper.Steps(Rollups("steps", """{"countSum":"8430"}""", (2026, 3, 9)));

        Assert.Equal(8430, steps["2026-03-09"]);
    }

    [Fact]
    public void Distance_is_converted_from_millimetres_to_kilometres()
    {
        Dictionary<string, double> km = HealthMapper.DistanceKm(Rollups("distance", """{"millimetersSum":"5230000"}""", (2026, 3, 9)));

        Assert.Equal(5.23, km["2026-03-09"]);
    }

    [Fact]
    public void Active_zone_minutes_add_the_three_zones_and_ignore_the_absent_ones()
    {
        Dictionary<string, double> all = HealthMapper.ActiveZoneMinutes(Rollups("activeZoneMinutes", """{"sumInCardioHeartZone":"10","sumInPeakHeartZone":"5","sumInFatBurnHeartZone":"20"}""", (2026, 3, 9)));
        Dictionary<string, double> one = HealthMapper.ActiveZoneMinutes(Rollups("activeZoneMinutes", """{"sumInFatBurnHeartZone":"7"}""", (2026, 3, 9)));
        Dictionary<string, double> none = HealthMapper.ActiveZoneMinutes(Rollups("activeZoneMinutes", "{}", (2026, 3, 9)));

        Assert.Equal(35, all["2026-03-09"]);
        Assert.Equal(7, one["2026-03-09"]);
        Assert.Empty(none);
    }

    [Fact]
    public void Weight_is_converted_from_grams_to_kilograms()
    {
        Dictionary<string, double> kg = HealthMapper.WeightKg(Rollups("weight", """{"weightGramsAvg":72345.6}""", (2026, 3, 9)));

        Assert.Equal(72.35, kg["2026-03-09"]);
    }

    [Fact]
    public void The_daily_types_are_read_from_their_date_and_value_fields()
    {
        List<JsonElement> resting = Points("""{"dataPoints":[{"name":"x","dailyRestingHeartRate":{"date":{"year":2026,"month":3,"day":9},"beatsPerMinute":"58"}}]}""", "dataPoints");
        List<JsonElement> hrv = Points("""{"dataPoints":[{"dailyHeartRateVariability":{"date":{"year":2026,"month":3,"day":9},"averageHeartRateVariabilityMilliseconds":41.5}}]}""", "dataPoints");
        List<JsonElement> spo2 = Points("""{"dataPoints":[{"dailyOxygenSaturation":{"date":{"year":2026,"month":3,"day":9},"averagePercentage":96.4,"lowerBoundPercentage":93,"upperBoundPercentage":99}}]}""", "dataPoints");

        Assert.Equal(58, HealthMapper.RestingHeartRate(resting)["2026-03-09"]);
        Assert.Equal(41.5, HealthMapper.HeartRateVariability(hrv)["2026-03-09"]);
        Assert.Equal(96.4, HealthMapper.Spo2(spo2)["2026-03-09"]);
    }

    [Fact]
    public void Days_and_points_without_the_expected_shape_are_skipped_not_quoted()
    {
        List<JsonElement> wrong = Points("""{"dataPoints":[{"dailyRestingHeartRate":{"beatsPerMinute":"58"}},{"dailyRestingHeartRate":{"date":{"year":2026,"month":13,"day":40},"beatsPerMinute":"58"}},{"other":{}},{"dailyRestingHeartRate":{"date":{"year":2026,"month":3,"day":9},"beatsPerMinute":"abc"}}]}""", "dataPoints");

        Assert.Empty(HealthMapper.RestingHeartRate(wrong));
        Assert.Empty(HealthMapper.Steps(Points("""{"rollupDataPoints":[{"steps":{"countSum":"1"}}]}""", "rollupDataPoints")));
    }

    [Fact]
    public void Sleep_minutes_are_attributed_to_the_local_day_of_waking_with_the_records_own_offset()
    {
        // Ended 02:30 UTC on the 10th, which is 22:30 on the 9th at offset -4h: it belongs to the 9th.
        List<JsonElement> points = Points(
            """
            {"dataPoints":[
              {"sleep":{"interval":{"startTime":"2026-03-09T18:00:00Z","startUtcOffset":"-14400s","endTime":"2026-03-10T02:30:00Z","endUtcOffset":"-14400s"},"summary":{"minutesAsleep":"455"}}},
              {"sleep":{"interval":{"startTime":"2026-03-10T09:00:00Z","startUtcOffset":"-14400s","endTime":"2026-03-10T10:00:00Z","endUtcOffset":"-14400s"},"summary":{"minutesAsleep":"45"}}},
              {"sleep":{"interval":{"startTime":"2026-03-10T08:30:00Z","startUtcOffset":"-14400s","endTime":"2026-03-10T14:00:00Z","endUtcOffset":"-14400s"},"summary":{"minutesAsleep":"300"}}}
            ]}
            """, "dataPoints");

        Dictionary<string, double> sleep = HealthMapper.SleepMinutes(points, new FakeTimeProvider());

        Assert.Equal(455, sleep["2026-03-09"]);
        Assert.Equal(345, sleep["2026-03-10"]); // two records that ended the same local day add up
    }

    [Fact]
    public void Sleep_without_an_offset_uses_the_local_zone_of_the_pc()
    {
        var time = new FakeTimeProvider();
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-3), "test", "test"));
        List<JsonElement> points = Points(
            """{"dataPoints":[{"sleep":{"interval":{"endTime":"2026-03-10T01:00:00Z"},"summary":{"minutesAsleep":"400"}}}]}""", "dataPoints");

        Dictionary<string, double> sleep = HealthMapper.SleepMinutes(points, time);

        Assert.Equal(400, sleep["2026-03-09"]);
    }
}

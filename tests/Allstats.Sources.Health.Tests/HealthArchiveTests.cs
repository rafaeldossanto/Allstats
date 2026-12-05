using System.Globalization;
using System.Net;
using System.Text.Json;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Tests.Support;
using Microsoft.Extensions.Time.Testing;
using MongoDB.Bson;

namespace Allstats.Sources.Health.Tests;

/// <summary>The full archive: every readable type, 5-minute windows, daily roll-ups and raw points. All values are fictitious.</summary>
public sealed class HealthArchiveTests
{
    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => FakeGoogleHandler.Json(json, status);

    private static string TypeOf(RecordedRequest request) => request.Path.Split('/')[5];

    private static bool Ends(RecordedRequest request, string suffix) => request.IsApi && request.Path.EndsWith(suffix, StringComparison.Ordinal);

    private static JsonElement Body(RecordedRequest request)
    {
        using JsonDocument document = JsonDocument.Parse(request.Body);
        return document.RootElement.Clone();
    }

    private static DateTimeOffset Instant(JsonElement range, string name) =>
        DateTimeOffset.Parse(range.GetProperty(name).GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    /// <summary>Answers a windowed roll-up with the given windows that fall inside the request's range.</summary>
    private static HttpResponseMessage Windows(RecordedRequest request, string property, params (DateTimeOffset Start, string? Value)[] windows)
    {
        JsonElement range = Body(request).GetProperty("range");
        DateTimeOffset from = Instant(range, "startTime");
        DateTimeOffset to = Instant(range, "endTime");
        IEnumerable<string> inside = windows
            .Where(w => w.Start >= from && w.Start < to)
            .Select(w => $"{{\"startTime\":\"{w.Start.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\",\"endTime\":\"{w.Start.AddMinutes(5).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\""
                + (w.Value is null ? "" : $",\"{property}\":{w.Value}") + "}");
        return Json("{\"rollupDataPoints\":[" + string.Join(',', inside) + "]}");
    }

    [Fact]
    public async Task Every_readable_type_is_read_and_nothing_outside_the_three_scopes_is_asked()
    {
        using var rig = new Rig();

        await rig.RunAsync();

        string[] expected =
        [
            "active-energy-burned", "active-minutes", "active-zone-minutes", "activity-level", "altitude", "blood-glucose", "body-fat",
            "calories-in-heart-rate-zone", "core-body-temperature", "daily-heart-rate-variability", "daily-heart-rate-zones",
            "daily-oxygen-saturation", "daily-respiratory-rate", "daily-resting-heart-rate", "daily-sleep-temperature-derivations",
            "daily-vo2-max", "distance", "exercise", "floors", "heart-rate", "heart-rate-variability", "height", "oxygen-saturation",
            "respiratory-rate-sleep-summary", "run-vo2-max", "sedentary-period", "sleep", "steps", "swim-lengths-data",
            "time-in-heart-rate-zone", "total-calories", "vo2-max", "weight",
        ];
        Assert.Equal(expected, rig.Handler.Api.Select(TypeOf).Distinct().Order(StringComparer.Ordinal));

        // Only reads: GETs of points and POSTs of roll-ups. No other scope's types, no write-only types.
        Assert.All(rig.Handler.Api, r => Assert.True(
            (r.Method == "GET" && r.Path.EndsWith("/dataPoints:reconcile", StringComparison.Ordinal))
            || (r.Method == "POST" && (r.Path.EndsWith(":dailyRollUp", StringComparison.Ordinal) || r.Path.EndsWith(":rollUp", StringComparison.Ordinal)))));
        string[] excluded =
        [
            "food", "food-measurement-unit", "hydration-log", "nutrition-log", "electrocardiogram", "irregular-rhythm-notification",
            "menstrual-period", "ovulation-test", "moods", "symptoms",
        ];
        Assert.DoesNotContain(rig.Handler.Api, r => excluded.Contains(TypeOf(r)));
    }

    [Fact]
    public async Task Heart_rate_is_kept_in_5_minute_windows_with_minimum_average_and_maximum()
    {
        using var rig = new Rig(); // 2026-03-10 15:00 UTC, first run: 90 days
        DateTimeOffset at = new(2026, 3, 9, 10, 0, 0, TimeSpan.Zero);
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Ends(request, "/heart-rate/dataPoints:rollUp") ? Windows(request, "heartRate",
                (at, """{"beatsPerMinuteAvg":"72","beatsPerMinuteMin":"60","beatsPerMinuteMax":"95"}"""),
                (at.AddMinutes(5), """{"beatsPerMinuteAvg":80.5,"beatsPerMinuteMin":70,"beatsPerMinuteMax":101}"""),
                (at.AddMinutes(10), null)) // a window without data
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

        await rig.RunAsync();

        HealthIntradayDocument day = Assert.Single(rig.Intraday.Stored.Values);
        Assert.Equal(("heart-rate", "2026-03-09"), (day.DataType, day.Day));
        Assert.Equal(2, day.Windows.Count);
        Assert.Equal(at, day.Windows[0].Start);
        Assert.Equal(at.AddMinutes(5), day.Windows[0].End);
        Assert.Equal(72, day.Windows[0].Values["beatsPerMinuteAvg"].ToInt64()); // int64 text becomes a number
        Assert.Equal(60, day.Windows[0].Values["beatsPerMinuteMin"].ToInt64());
        Assert.Equal(95, day.Windows[0].Values["beatsPerMinuteMax"].ToInt64());
        Assert.Equal(80.5, day.Windows[1].Values["beatsPerMinuteAvg"].ToDouble());
    }

    [Fact]
    public async Task The_windowed_roll_ups_ask_for_300_second_windows_in_chunks_within_the_range_limit()
    {
        using var rig = new Rig();

        await rig.RunAsync();

        List<JsonElement> heart = rig.Handler.Api.Where(r => Ends(r, "/heart-rate/dataPoints:rollUp")).Select(Body).ToList();
        Assert.Equal(7, heart.Count); // 90 days in chunks of at most 14
        Assert.All(heart, b => Assert.Equal("300s", b.GetProperty("windowSize").GetString()));
        Assert.All(heart, b => Assert.True(Instant(b.GetProperty("range"), "endTime") - Instant(b.GetProperty("range"), "startTime") <= TimeSpan.FromDays(14)));
        Assert.Equal(new DateTimeOffset(2025, 12, 11, 0, 0, 0, TimeSpan.Zero), Instant(heart[0].GetProperty("range"), "startTime"));
        Assert.Equal(rig.Time.GetUtcNow(), Instant(heart[^1].GetProperty("range"), "endTime"));
        for (int i = 1; i < heart.Count; i++)
        {
            Assert.Equal(Instant(heart[i - 1].GetProperty("range"), "endTime"), Instant(heart[i].GetProperty("range"), "startTime"));
        }

        // A 90-day type takes one request.
        Assert.Single(rig.Handler.Api, r => Ends(r, "/steps/dataPoints:rollUp"));

        // The daily roll-ups chunk too: 14 days for heart rate, 90 for steps.
        Assert.Equal(7, rig.Handler.Api.Count(r => Ends(r, "/heart-rate/dataPoints:dailyRollUp")));
        Assert.Single(rig.Handler.Api, r => Ends(r, "/steps/dataPoints:dailyRollUp"));
    }

    [Fact]
    public async Task Windows_belong_to_the_local_day_they_start_on_and_chunks_start_at_local_midnight()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("test-3", TimeSpan.FromHours(-3), "test", "test");
        using var rig = new Rig(zone: zone); // 12:00 local on 2026-03-10
        DateTimeOffset lateEvening = new(2026, 3, 10, 1, 0, 0, TimeSpan.Zero); // 22:00 on the 9th, local
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Ends(request, "/steps/dataPoints:rollUp") ? Windows(request, "steps", (lateEvening, """{"countSum":"120"}"""))
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

        await rig.RunAsync();

        Assert.True(rig.Intraday.Stored.ContainsKey(("steps", "2026-03-09")));
        JsonElement range = Body(Assert.Single(rig.Handler.Api, r => Ends(r, "/steps/dataPoints:rollUp"))).GetProperty("range");
        Assert.Equal(new DateTimeOffset(2025, 12, 11, 3, 0, 0, TimeSpan.Zero), Instant(range, "startTime")); // local midnight
    }

    [Fact]
    public async Task Every_daily_roll_up_is_kept_with_its_values()
    {
        using var rig = new Rig();
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Ends(request, "/body-fat/dataPoints:dailyRollUp") ? Json(Rig.Rollup("bodyFat", """{"percentageAvg":18.5}""", (2026, 3, 9)))
            : Ends(request, "/floors/dataPoints:dailyRollUp") ? Json(Rig.Rollup("floors", """{"countSum":"11"}""", (2026, 3, 8), (2026, 3, 9)))
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

        int written = await rig.RunAsync();

        Assert.Equal(3, written);
        Assert.Equal(18.5, rig.Rollups.Stored[("body-fat", "2026-03-09")].Values["percentageAvg"].ToDouble());
        Assert.Equal(11, rig.Rollups.Stored[("floors", "2026-03-08")].Values["countSum"].ToInt64());
        Assert.Empty(rig.Daily.Stored); // none of these is a metric of the screen
    }

    [Fact]
    public async Task Points_are_kept_whole_and_grouped_by_the_civil_day_of_their_filter()
    {
        using var rig = new Rig();
        static string Civil(int day, int hour) => $"{{\"date\":{{\"year\":2026,\"month\":3,\"day\":{day}}},\"time\":{{\"hours\":{hour}}}}}";
        string exercise = "{\"dataPoints\":["
            + $"{{\"dataPointName\":\"users/me/dataTypes/exercise/dataPoints/ex-1\",\"exercise\":{{\"interval\":{{\"civilStartTime\":{Civil(8, 7)}}},\"exerciseType\":\"RUNNING\"}}}},"
            + $"{{\"dataPointName\":\"users/me/dataTypes/exercise/dataPoints/ex-2\",\"exercise\":{{\"interval\":{{\"civilStartTime\":{Civil(9, 18)}}},\"exerciseType\":\"WALKING\"}}}},"
            + $"{{\"dataPointName\":\"users/me/dataTypes/exercise/dataPoints/ex-3\",\"exercise\":{{\"interval\":{{\"civilStartTime\":{Civil(9, 20)}}},\"exerciseType\":\"YOGA\"}}}}"
            + "]}";
        // A night that started on the 8th and ended on the 9th belongs to the 9th, like the filter.
        string sleep = "{\"dataPoints\":[{\"dataPointName\":\"users/me/dataTypes/sleep/dataPoints/s-1\",\"sleep\":{\"interval\":{"
            + $"\"civilStartTime\":{Civil(8, 23)},\"civilEndTime\":{Civil(9, 7)},\"endTime\":\"2026-03-09T07:00:00Z\",\"endUtcOffset\":\"0s\"}},"
            + "\"stages\":[{\"type\":\"DEEP\"},{\"type\":\"REM\"}],\"summary\":{\"minutesAsleep\":\"420\"}}}]}";
        // A sample without civil time: its physical time and offset give the local day (23:30 on the 8th at UTC-3).
        string spo2 = """{"dataPoints":[{"oxygenSaturation":{"sampleTime":{"physicalTime":"2026-03-09T02:30:00Z","utcOffset":"-10800s"},"percentage":97}}]}""";
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Ends(request, "/exercise/dataPoints:reconcile") ? Json(exercise)
            : Ends(request, "/sleep/dataPoints:reconcile") ? Json(sleep)
            : Ends(request, "/oxygen-saturation/dataPoints:reconcile") ? Json(spo2)
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

        await rig.RunAsync();

        Assert.Single(rig.Points.Stored[("exercise", "2026-03-08")].Points);
        HealthPointsData ninth = rig.Points.Stored[("exercise", "2026-03-09")];
        Assert.Equal(2, ninth.Points.Count);
        Assert.Contains("ex-3", ninth.Points[1], StringComparison.Ordinal); // kept as the API sent it
        Assert.Contains("YOGA", ninth.Points[1], StringComparison.Ordinal);
        Assert.Contains("\"stages\"", Assert.Single(rig.Points.Stored[("sleep", "2026-03-09")].Points), StringComparison.Ordinal);
        Assert.True(rig.Points.Stored.ContainsKey(("oxygen-saturation", "2026-03-08")));
        Assert.Equal(420, rig.Daily.Stored["2026-03-09"].SleepMinutes); // the screen still gets its sleep

        string Query(string type) => Uri.UnescapeDataString(Assert.Single(rig.Handler.Api, r => Ends(r, $"/{type}/dataPoints:reconcile")).Uri.Query);
        Assert.Contains("exercise.interval.civil_start_time >= \"2025-12-11\" AND exercise.interval.civil_start_time < \"2026-03-11\"", Query("exercise"), StringComparison.Ordinal);
        Assert.Contains("pageSize=25", Query("exercise"), StringComparison.Ordinal);
        Assert.Contains("oxygen_saturation.sample_time.civil_time >=", Query("oxygen-saturation"), StringComparison.Ordinal);
        Assert.Contains("pageSize=10000", Query("oxygen-saturation"), StringComparison.Ordinal);
        Assert.Contains("daily_vo2_max.date >=", Query("daily-vo2-max"), StringComparison.Ordinal);
        Assert.Contains("activity_level.interval.civil_start_time >=", Query("activity-level"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_type_outside_the_screen_is_skipped_without_failing_the_run()
    {
        using var rig = new Rig();
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Ends(request, "/daily-sleep-temperature-derivations/dataPoints:reconcile")
                ? Json("""{"error":{"code":404,"status":"NOT_FOUND"}}""", HttpStatusCode.NotFound)
            : Ends(request, "/floors/dataPoints:dailyRollUp") ? Json(Rig.Rollup("floors", """{"countSum":"4"}""", (2026, 3, 9)))
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

        int written = await rig.RunAsync();

        Assert.Equal(1, written);
        Assert.Contains(rig.Handler.Api, r => Ends(r, "/vo2-max/dataPoints:reconcile")); // the reads after it went on
    }

    [Fact]
    public async Task A_list_cut_short_by_the_page_limit_drops_its_last_day_which_may_be_incomplete()
    {
        using var rig = new Rig();
        int pages = 0;
        rig.Handler.Respond = request =>
        {
            if (request.IsToken)
            {
                return FakeGoogleHandler.Token();
            }

            if (Ends(request, "/activity-level/dataPoints:reconcile"))
            {
                int day = ++pages < GoogleHealthClient.MaxPages ? 1 : 5;
                return Json($"{{\"dataPoints\":[{{\"activityLevel\":{{\"interval\":{{\"civilStartTime\":{{\"date\":{{\"year\":2026,\"month\":3,\"day\":{day}}}}}}},\"level\":\"LIGHT\"}}}}],\"nextPageToken\":\"more\"}}");
            }

            return Json("""{"rollupDataPoints":[],"dataPoints":[]}""");
        };

        await rig.RunAsync();

        Assert.Equal(GoogleHealthClient.MaxPages, pages);
        Assert.Equal(GoogleHealthClient.MaxPages - 1, rig.Points.Stored[("activity-level", "2026-03-01")].Points.Count);
        Assert.False(rig.Points.Stored.ContainsKey(("activity-level", "2026-03-05")));
    }

    [Fact]
    public async Task A_429_in_the_archive_keeps_the_screen_metrics_already_read()
    {
        using var rig = new Rig();
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Ends(request, "/steps/dataPoints:dailyRollUp") ? Json(Rig.Rollup("steps", """{"countSum":"5000"}""", (2026, 3, 9)))
            : Ends(request, "/heart-rate/dataPoints:rollUp") ? Json("{}", HttpStatusCode.TooManyRequests)
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}""");

        Core.Collection.CollectorException failure = await Assert.ThrowsAsync<Core.Collection.CollectorException>(rig.RunAsync);

        Assert.Equal(Core.Collection.CollectorErrorKind.RateLimited, failure.Kind);
        Assert.Equal(5000, rig.Daily.Stored["2026-03-09"].Steps);
        Assert.True(rig.Rollups.Stored.ContainsKey(("steps", "2026-03-09")));
    }
}

public sealed class HealthArchiveMappingTests
{
    private static JsonElement Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void Numeric_text_becomes_numbers_and_the_rest_is_kept()
    {
        BsonDocument values = HealthBson.FromJson(Parse(
            """{"countSum":"8430","avg":"72.5","neg":"-3","zone":"CARDIO","id":"12ab","flag":true,"nested":{"millimetersSum":"6100000"},"list":[{"minutes":"5"}]}"""));

        Assert.Equal(BsonType.Int64, values["countSum"].BsonType);
        Assert.Equal(8430, values["countSum"].AsInt64);
        Assert.Equal(72.5, values["avg"].AsDouble);
        Assert.Equal(-3, values["neg"].AsInt64);
        Assert.Equal("CARDIO", values["zone"].AsString);
        Assert.Equal("12ab", values["id"].AsString);
        Assert.True(values["flag"].AsBoolean);
        Assert.Equal(6_100_000, values["nested"]["millimetersSum"].AsInt64);
        Assert.Equal(5, values["list"][0]["minutes"].AsInt64);
        Assert.Empty(HealthBson.FromJson(Parse("[1,2]")));
    }

    [Fact]
    public void The_value_of_a_point_skips_identity_and_time_properties()
    {
        JsonElement point = Parse("""{"dataPointName":"x","dataSource":{"device":{}},"civilStartTime":{},"weight":{"weightGrams":70100}}""");

        Assert.True(HealthMapper.TryValue(point, out JsonElement value));
        Assert.Equal(70100, value.GetProperty("weightGrams").GetInt32());
        Assert.False(HealthMapper.TryValue(Parse("""{"startTime":"2026-03-09T10:00:00Z","endTime":"2026-03-09T10:05:00Z"}"""), out _));
    }

    [Fact]
    public void A_point_without_a_usable_time_has_no_day()
    {
        var time = new FakeTimeProvider();
        Assert.False(HealthMapper.TryPointDay(Parse("""{"weight":{"weightGrams":1}}"""), HealthRecordKind.Sample, time, out _));
        Assert.False(HealthMapper.TryPointDay(Parse("""{"exercise":{"interval":{"startTime":"not a time"}}}"""), HealthRecordKind.Interval, time, out _));
        Assert.True(HealthMapper.TryPointDay(Parse("""{"dailyVo2Max":{"date":{"year":2026,"month":3,"day":9}}}"""), HealthRecordKind.Daily, time, out string day));
        Assert.Equal("2026-03-09", day);
    }

    [Fact]
    public void The_main_sleep_of_a_day_gives_its_window_stages_and_summary()
    {
        var time = new FakeTimeProvider();
        JsonElement[] points =
        [
            // A nap the same day: shorter and not the main sleep.
            Parse("""{"sleep":{"interval":{"startTime":"2026-03-09T15:00:00Z","endTime":"2026-03-09T15:40:00Z","endUtcOffset":"0s"},"summary":{"minutesAsleep":"38"}}}"""),
            Parse("""
                {"sleep":{"interval":{"startTime":"2026-03-08T23:30:00Z","endTime":"2026-03-09T07:00:00Z","endUtcOffset":"0s"},
                 "metadata":{"mainSleep":true},
                 "summary":{"minutesInSleepPeriod":"450","minutesAsleep":"420","minutesAwake":"30","minutesToFallAsleep":"12",
                   "stagesSummary":[{"type":"DEEP","minutes":"80","count":"4"},{"type":"LIGHT","minutes":"250"},{"type":"REM","minutes":"90"},{"type":"AWAKE","minutes":"30"}]}}}
                """),
            // Without a summary of stages, the stage intervals are added up.
            Parse("""
                {"sleep":{"interval":{"startTime":"2026-03-09T23:00:00Z","endTime":"2026-03-10T01:00:00Z","endUtcOffset":"0s"},
                 "stages":[{"type":"LIGHT","startTime":"2026-03-09T23:00:00Z","endTime":"2026-03-10T00:00:00Z"},
                           {"type":"DEEP","startTime":"2026-03-10T00:00:00Z","endTime":"2026-03-10T00:45:00Z"},
                           {"type":"LIGHT","startTime":"2026-03-10T00:45:00Z","endTime":"2026-03-10T01:00:00Z"}],
                 "summary":{"minutesAsleep":"120"}}}
                """),
        ];

        Dictionary<string, HealthMapper.SleepDetail> nights = HealthMapper.MainSleep(points, time);

        HealthMapper.SleepDetail ninth = nights["2026-03-09"];
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 23, 30, 0, TimeSpan.Zero), ninth.Start);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 7, 0, 0, TimeSpan.Zero), ninth.End);
        Assert.Equal((450, 80, 250, 90, 30, 12), (ninth.InBedMinutes, ninth.DeepMinutes, ninth.LightMinutes, ninth.RemMinutes, ninth.AwakeMinutes, ninth.MinutesToFallAsleep));

        HealthMapper.SleepDetail tenth = nights["2026-03-10"];
        Assert.Equal((75, 45, (int?)null), (tenth.LightMinutes, tenth.DeepMinutes, tenth.RemMinutes));
        Assert.Null(tenth.InBedMinutes);
    }

    [Fact]
    public void The_catalog_filters_use_snake_case_and_the_field_of_each_record_kind()
    {
        Assert.Equal("daily_resting_heart_rate.date", new HealthPointType("daily-resting-heart-rate", HealthRecordKind.Daily).FilterField);
        Assert.Equal("body_fat.sample_time.civil_time", new HealthPointType("body-fat", HealthRecordKind.Sample).FilterField);
        Assert.Equal("exercise.interval.civil_start_time", new HealthPointType("exercise", HealthRecordKind.Interval).FilterField);
        Assert.Equal("sleep.interval.civil_end_time", new HealthPointType("sleep", HealthRecordKind.Sleep).FilterField);
        Assert.Equal(HealthCatalog.Rollups.Count, HealthCatalog.Rollups.Select(r => r.DataType).Distinct().Count());
        Assert.Equal(HealthCatalog.Points.Count, HealthCatalog.Points.Select(r => r.DataType).Distinct().Count());
        Assert.All(HealthCatalog.Rollups, r => Assert.Contains(r.MaxDays, new[] { 14, 90 }));
    }
}

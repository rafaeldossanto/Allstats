using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Health.Tests;

public sealed class HealthCollectorTests
{
    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => FakeGoogleHandler.Json(json, status);

    private static bool Is(RecordedRequest request, string typeSegment) => request.IsApi && request.Path.Contains($"/{typeSegment}/", StringComparison.Ordinal);

    private static bool IsDaily(RecordedRequest request, string type) => request.IsApi && request.Path.EndsWith($"/{type}/dataPoints:dailyRollUp", StringComparison.Ordinal);

    /// <summary>Answers the roll-ups and the lists with one fictitious day (2026-03-09 unless said otherwise).</summary>
    private static Func<RecordedRequest, HttpResponseMessage> Healthy(string day = "2026-03-09") => request =>
    {
        if (request.IsToken)
        {
            return FakeGoogleHandler.Token();
        }

        (int y, int m, int d) = (int.Parse(day[..4]), int.Parse(day[5..7]), int.Parse(day[8..]));
        string date = $"{{\"year\":{y},\"month\":{m},\"day\":{d}}}";
        if (Is(request, "steps"))
        {
            return Json(Rig.Rollup("steps", """{"countSum":"8430"}""", (y, m, d)));
        }

        if (Is(request, "distance"))
        {
            return Json(Rig.Rollup("distance", """{"millimetersSum":"6100000"}""", (y, m, d)));
        }

        if (Is(request, "active-zone-minutes"))
        {
            return Json(Rig.Rollup("activeZoneMinutes", """{"sumInCardioHeartZone":"12","sumInPeakHeartZone":"3","sumInFatBurnHeartZone":"25"}""", (y, m, d)));
        }

        if (Is(request, "weight"))
        {
            return Json(Rig.Rollup("weight", """{"weightGramsAvg":70250}""", (y, m, d)));
        }

        if (Is(request, "daily-resting-heart-rate"))
        {
            return Json($"{{\"dataPoints\":[{{\"dailyRestingHeartRate\":{{\"date\":{date},\"beatsPerMinute\":\"57\"}}}}]}}");
        }

        if (Is(request, "daily-heart-rate-variability"))
        {
            return Json($"{{\"dataPoints\":[{{\"dailyHeartRateVariability\":{{\"date\":{date},\"averageHeartRateVariabilityMilliseconds\":44.2}}}}]}}");
        }

        if (Is(request, "daily-oxygen-saturation"))
        {
            return Json($"{{\"dataPoints\":[{{\"dailyOxygenSaturation\":{{\"date\":{date},\"averagePercentage\":96.5}}}}]}}");
        }

        if (Is(request, "sleep"))
        {
            return Json($"{{\"dataPoints\":[{{\"sleep\":{{\"interval\":{{\"startTime\":\"{day}T00:00:00Z\",\"endTime\":\"{day}T07:00:00Z\",\"endUtcOffset\":\"0s\"}},"
                + "\"summary\":{\"minutesAsleep\":\"430\",\"minutesInSleepPeriod\":\"420\",\"stagesSummary\":[{\"type\":\"DEEP\",\"minutes\":\"70\"},{\"type\":\"REM\",\"minutes\":\"95\"}]}}}]}");
        }

        return Json("{}");
    };

    private static JsonElement Body(RecordedRequest request)
    {
        using JsonDocument document = JsonDocument.Parse(request.Body);
        return document.RootElement.Clone();
    }

    private static string CivilDay(JsonElement civil)
    {
        JsonElement date = civil.GetProperty("date");
        return $"{date.GetProperty("year").GetInt32():D4}-{date.GetProperty("month").GetInt32():D2}-{date.GetProperty("day").GetInt32():D2}";
    }

    private static JsonElement StepsRange(Rig rig, bool last = false)
    {
        IEnumerable<RecordedRequest> steps = rig.Handler.Api.Where(r => IsDaily(r, "steps"));
        return Body(last ? steps.Last() : Assert.Single(steps)).GetProperty("range");
    }

    [Fact]
    public async Task Each_metric_is_mapped_into_the_day_document()
    {
        using var rig = new Rig();
        rig.Handler.Respond = Healthy();

        int written = await rig.RunAsync();

        Assert.Equal(9, written); // the day of the screen, 4 daily roll-ups and 4 days of points (the windowed roll-ups had no window)
        HealthDailyDocument day = Assert.Single(rig.Daily.Stored.Values);
        Assert.Equal("2026-03-09", day.Day);
        Assert.Equal(8430, day.Steps);
        Assert.Equal(6.1, day.DistanceKm);
        Assert.Equal(40, day.ActiveZoneMinutes);
        Assert.Equal(70.25, day.WeightKg);
        Assert.Equal(57, day.RestingHeartRate);
        Assert.Equal(44.2, day.HeartRateVariabilityMs);
        Assert.Equal(96.5, day.Spo2Percent);
        Assert.Equal(430, day.SleepMinutes);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 7, 0, 0, TimeSpan.Zero), day.SleepEnd);
        Assert.Equal(420, day.SleepInBedMinutes);
        Assert.Equal((70, 95), (day.SleepDeepMinutes, day.SleepRemMinutes));
    }

    [Fact]
    public async Task The_roll_up_requests_are_posts_with_civil_dates_one_day_windows_and_the_bearer_token()
    {
        using var rig = new Rig();
        rig.Handler.Respond = Healthy();
        await rig.RunAsync();

        RecordedRequest steps = Assert.Single(rig.Handler.Api, r => IsDaily(r, "steps"));
        Assert.Equal("POST", steps.Method);
        Assert.Equal("/v4/users/me/dataTypes/steps/dataPoints:dailyRollUp", steps.Path);
        Assert.Equal("Bearer " + TestValues.AccessToken, steps.Authorization);
        JsonElement body = Body(steps);
        Assert.Equal(1, body.GetProperty("windowSizeDays").GetInt32());
        Assert.Equal(0, body.GetProperty("range").GetProperty("start").GetProperty("time").GetProperty("hours").GetInt32());
        Assert.DoesNotContain(TestValues.AccessToken, steps.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_point_types_are_reconciled_with_a_civil_filter_and_sleep_by_its_end()
    {
        using var rig = new Rig();
        rig.Handler.Respond = Healthy();
        await rig.RunAsync();

        RecordedRequest resting = Assert.Single(rig.Handler.Api, r => Is(r, "daily-resting-heart-rate"));
        Assert.Equal("GET", resting.Method);
        Assert.Equal("/v4/users/me/dataTypes/daily-resting-heart-rate/dataPoints:reconcile", resting.Path);
        Assert.Contains("daily_resting_heart_rate.date >= \"2025-12-11\" AND daily_resting_heart_rate.date < \"2026-03-11\"", Uri.UnescapeDataString(resting.Uri.Query), StringComparison.Ordinal);
        RecordedRequest sleep = Assert.Single(rig.Handler.Api, r => Is(r, "sleep"));
        Assert.EndsWith("/dataPoints:reconcile", sleep.Path, StringComparison.Ordinal);
        Assert.Contains("sleep.interval.civil_end_time >=", Uri.UnescapeDataString(sleep.Uri.Query), StringComparison.Ordinal);
        Assert.Contains("pageSize=25", sleep.Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_run_backfills_90_days()
    {
        using var rig = new Rig(); // 2026-03-10 15:00 UTC, no earlier success
        rig.Handler.Respond = Healthy();
        await rig.RunAsync();

        JsonElement range = StepsRange(rig);
        Assert.Equal("2025-12-11", CivilDay(range.GetProperty("start"))); // today and the 89 days before: 90 days
        Assert.Equal("2026-03-11", CivilDay(range.GetProperty("end"))); // exclusive
        Assert.Equal(90, DayKey.Range("2025-12-11", "2026-03-10").Count);
    }

    [Fact]
    public async Task A_later_run_reads_from_the_last_success_but_never_fewer_than_seven_days()
    {
        using var rig = new Rig();
        rig.Handler.Respond = Healthy();
        rig.Runs.LastSuccess = rig.Time.GetUtcNow().AddHours(-2);
        await rig.RunAsync();

        Assert.Equal("2026-03-04", CivilDay(StepsRange(rig).GetProperty("start"))); // 7 days: 03-04 .. 03-10
    }

    [Fact]
    public async Task After_a_long_pause_the_run_reaches_back_to_the_last_success_up_to_90_days()
    {
        using var rig = new Rig();
        rig.Handler.Respond = Healthy();
        rig.Runs.LastSuccess = rig.Time.GetUtcNow().AddDays(-20);
        await rig.RunAsync();
        Assert.Equal("2026-02-17", CivilDay(StepsRange(rig).GetProperty("start"))); // 20 days back plus 2 of margin, counting today

        using var stale = new Rig();
        stale.Handler.Respond = Healthy();
        stale.Runs.LastSuccess = stale.Time.GetUtcNow().AddDays(-200);
        await stale.RunAsync();
        Assert.Equal("2025-12-11", CivilDay(StepsRange(stale).GetProperty("start")));
    }

    [Fact]
    public async Task The_day_follows_the_local_clock_not_utc_around_midnight()
    {
        // 01:30 UTC on the 10th is still the 9th at UTC-3: "today" is the 9th, and the window ends on the 10th (exclusive).
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("test-3", TimeSpan.FromHours(-3), "test", "test");
        using var rig = new Rig(now: new DateTimeOffset(2026, 3, 10, 1, 30, 0, TimeSpan.Zero), zone: zone);
        rig.Handler.Respond = Healthy();
        await rig.RunAsync();

        JsonElement range = StepsRange(rig);
        Assert.Equal("2025-12-10", CivilDay(range.GetProperty("start")));
        Assert.Equal("2026-03-10", CivilDay(range.GetProperty("end")));

        // Past local midnight the window moves one day on.
        rig.Time.Advance(TimeSpan.FromHours(2));
        rig.Handler.Respond = Healthy("2026-03-10");
        await rig.RunAsync();
        Assert.Equal("2026-03-11", CivilDay(StepsRange(rig, last: true).GetProperty("end")));
    }

    [Fact]
    public async Task Days_without_any_value_are_not_written_and_missing_metrics_keep_the_stored_value()
    {
        using var rig = new Rig();
        rig.Daily.Stored["2026-03-09"] = new HealthDailyDocument { Day = "2026-03-09", Steps = 1, WeightKg = 71.0, SleepMinutes = 300 };
        rig.Daily.Stored["2026-03-08"] = new HealthDailyDocument { Day = "2026-03-08", Steps = 4000 };
        rig.Handler.Respond = request =>
            request.IsToken ? FakeGoogleHandler.Token()
            : Is(request, "steps") ? Json(Rig.Rollup("steps", """{"countSum":"9000"}""", (2026, 3, 9)))
            : Json("""{"rollupDataPoints":[],"dataPoints":[]}"""); // everything else: no data at all

        int written = await rig.RunAsync();

        Assert.Equal(2, written); // the day of the screen and the daily roll-up of steps
        HealthDailyDocument updated = rig.Daily.Stored["2026-03-09"];
        Assert.Equal(9000, updated.Steps);
        Assert.Equal(71.0, updated.WeightKg); // not returned this time: kept
        Assert.Equal(300, updated.SleepMinutes);
        Assert.Equal(4000, rig.Daily.Stored["2026-03-08"].Steps); // untouched
        Assert.Equal(2, rig.Daily.Stored.Count); // no empty document for the days without data
    }

    [Fact]
    public async Task A_run_with_no_data_at_all_writes_nothing_and_succeeds()
    {
        using var rig = new Rig();

        int written = await rig.RunAsync();

        Assert.Equal(0, written);
        Assert.Equal(0, rig.Daily.Upserts);
    }

    [Fact]
    public async Task A_429_keeps_what_was_read_and_reports_the_retry_after()
    {
        using var rig = new Rig();
        Func<RecordedRequest, HttpResponseMessage> healthy = Healthy();
        rig.Handler.Respond = request =>
        {
            if (Is(request, "active-zone-minutes"))
            {
                HttpResponseMessage limited = Json("""{"error":{"code":429,"status":"RESOURCE_EXHAUSTED"}}""", HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
                return limited;
            }

            return healthy(request);
        };

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.RateLimited, failure.Kind);
        Assert.Equal(TimeSpan.FromSeconds(30), failure.RetryAfter);
        Assert.Equal(8430, rig.Daily.Stored["2026-03-09"].Steps); // steps and distance came before it
        Assert.Null(rig.Daily.Stored["2026-03-09"].SleepMinutes); // the rest waits for the next run
        Assert.DoesNotContain(rig.Handler.Api, r => Is(r, "sleep"));
        Assert.DoesNotContain(TestValues.Forbidden, f => failure.Message.Contains(f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_429_without_retry_after_leaves_the_backoff_to_the_scheduler()
    {
        using var rig = new Rig();
        rig.Handler.Respond = request => request.IsToken ? FakeGoogleHandler.Token() : Json("{}", HttpStatusCode.TooManyRequests);

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.RateLimited, failure.Kind);
        Assert.Null(failure.RetryAfter);
    }

    [Fact]
    public async Task A_revoked_refresh_token_deletes_it_and_leaves_the_source_waiting_for_a_new_login()
    {
        using var rig = new Rig();
        rig.Runs.LastSuccess = rig.Time.GetUtcNow().AddHours(-2); // it worked before
        rig.Handler.Respond = request => request.IsToken ? FakeGoogleHandler.InvalidGrant() : Json("{}");

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.Unauthorized, failure.Kind);
        Assert.Contains("Entre de novo", failure.Message, StringComparison.Ordinal);
        Assert.Null(rig.Secrets.Peek(SecretKey.GoogleRefreshToken));
        Assert.Empty(rig.Handler.Api);
        Assert.DoesNotContain(TestValues.Forbidden, f => failure.Message.Contains(f, StringComparison.Ordinal));

        // The next run does not ask Google again: it still says "sign in again".
        int tokenCalls = rig.Handler.Tokens.Count;
        CollectorException again = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);
        Assert.Equal(CollectorErrorKind.Unauthorized, again.Kind);
        Assert.Equal(tokenCalls, rig.Handler.Tokens.Count);
    }

    [Fact]
    public async Task Without_any_login_the_first_time_the_source_is_simply_not_configured()
    {
        using var rig = new Rig(FakeSecretStore.Configured(refreshToken: false));

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.NotConfigured, failure.Kind);
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task Without_a_client_id_the_source_is_not_configured()
    {
        using var rig = new Rig(new FakeSecretStore());

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.NotConfigured, failure.Kind);
        Assert.Contains("Client ID", failure.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task A_refused_metric_does_not_stop_the_others_and_is_named_in_the_final_message()
    {
        using var rig = new Rig();
        Func<RecordedRequest, HttpResponseMessage> healthy = Healthy();
        rig.Handler.Respond = request =>
            Is(request, "weight")
                ? Json("""{"error":{"code":404,"message":"private detail","status":"NOT_FOUND"}}""", HttpStatusCode.NotFound)
                : healthy(request);

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.ProviderError, failure.Kind);
        Assert.Contains("peso", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private detail", failure.Message, StringComparison.Ordinal);
        HealthDailyDocument day = rig.Daily.Stored["2026-03-09"];
        Assert.Equal(8430, day.Steps);
        Assert.Equal(430, day.SleepMinutes);
        Assert.Null(day.WeightKg);
    }

    [Fact]
    public async Task A_forbidden_answer_asks_to_check_the_api_and_the_permissions()
    {
        using var rig = new Rig();
        rig.Handler.Respond = request => request.IsToken ? FakeGoogleHandler.Token() : Json("""{"error":{"code":403,"status":"PERMISSION_DENIED"}}""", HttpStatusCode.Forbidden);

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.Unauthorized, failure.Kind);
        Assert.Contains("permissões", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unlinked_account_is_explained()
    {
        using var rig = new Rig();
        rig.Handler.Respond = request => request.IsToken
            ? FakeGoogleHandler.Token()
            : Json("""{"error":{"code":400,"status":"FAILED_PRECONDITION","details":[{"reason":"ACCOUNT_NOT_LINKED","domain":"health.googleapis.com"}]}}""", HttpStatusCode.BadRequest);

        CollectorException failure = await Assert.ThrowsAsync<CollectorException>(rig.RunAsync);

        Assert.Equal(CollectorErrorKind.ProviderError, failure.Kind);
        Assert.Contains("app Google Health", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_401_renews_the_access_token_once_and_retries()
    {
        using var rig = new Rig();
        Func<RecordedRequest, HttpResponseMessage> healthy = Healthy();
        bool rejected = false;
        rig.Handler.Respond = request =>
        {
            if (request.IsApi && !rejected)
            {
                rejected = true;
                return Json("{}", HttpStatusCode.Unauthorized);
            }

            return healthy(request);
        };

        await rig.RunAsync();

        Assert.Equal(2, rig.Handler.Tokens.Count); // the first token, and the renewed one
        Assert.Equal(8430, rig.Daily.Stored["2026-03-09"].Steps);
    }

    [Fact]
    public async Task A_network_failure_and_garbage_answers_give_fixed_safe_messages()
    {
        using var rig = new Rig();
        var network = new GoogleHealthClient(
            new HttpClient(new ThrowingHandler(_ => new HttpRequestException("health.example.com refused"))) { BaseAddress = GoogleHealthClient.BaseAddress },
            rig.Tokens, new NoPacer(), rig.Time);
        var offline = new HealthCollector(network, rig.Tokens, rig.Daily, rig.Rollups, rig.Intraday, rig.Points, rig.Runs);

        CollectorException down = await Assert.ThrowsAsync<CollectorException>(() => offline.CollectAsync(rig.Context(), TestContext.Current.CancellationToken));
        Assert.Equal(CollectorErrorKind.Network, down.Kind);
        Assert.DoesNotContain("example.com", down.Message, StringComparison.Ordinal);

        using var garbage = new Rig();
        garbage.Handler.Respond = request => request.IsToken ? FakeGoogleHandler.Token() : Json("<html>secret page</html>");
        CollectorException unreadable = await Assert.ThrowsAsync<CollectorException>(garbage.RunAsync);
        Assert.Equal(CollectorErrorKind.ProviderError, unreadable.Kind);
        Assert.DoesNotContain("secret page", unreadable.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pages_are_followed_with_the_next_page_token()
    {
        using var rig = new Rig();
        Func<RecordedRequest, HttpResponseMessage> healthy = Healthy();
        rig.Handler.Respond = request =>
        {
            if (Is(request, "sleep"))
            {
                return request.Uri.Query.Contains("pageToken=page-2", StringComparison.Ordinal)
                    ? Json("""{"dataPoints":[{"sleep":{"interval":{"endTime":"2026-03-09T06:00:00Z","endUtcOffset":"0s"},"summary":{"minutesAsleep":"60"}}}],"nextPageToken":""}""")
                    : Json("""{"dataPoints":[{"sleep":{"interval":{"endTime":"2026-03-09T07:00:00Z","endUtcOffset":"0s"},"summary":{"minutesAsleep":"400"}}}],"nextPageToken":"page-2"}""");
            }

            return healthy(request);
        };

        await rig.RunAsync();

        Assert.Equal(2, rig.Handler.Api.Count(r => Is(r, "sleep")));
        Assert.Equal(460, rig.Daily.Stored["2026-03-09"].SleepMinutes);
    }

    [Fact]
    public void The_collector_reports_the_source_id_and_the_two_hour_interval()
    {
        using var rig = new Rig();

        Assert.Equal(SourceIds.Health, rig.Collector.SourceId);
        Assert.Equal(TimeSpan.FromHours(2), rig.Collector.DefaultInterval);
    }
}

public sealed class RequestPacerTests
{
    [Fact]
    public async Task Requests_are_spaced_by_the_fake_clock_with_no_real_delay()
    {
        var time = new FakeTimeProvider();
        var pacer = new RequestPacer(time);

        await pacer.WaitAsync(TestContext.Current.CancellationToken); // the first starts at once
        Task second = pacer.WaitAsync(TestContext.Current.CancellationToken);
        Task third = pacer.WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(second.IsCompleted);
        time.Advance(RequestPacer.Spacing);
        await second;
        Assert.False(third.IsCompleted);
        time.Advance(RequestPacer.Spacing);
        await third;
    }
}

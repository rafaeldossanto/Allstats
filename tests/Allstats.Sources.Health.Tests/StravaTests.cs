using System.Net;
using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Strava;
using Allstats.Sources.Health.Tests.Support;

namespace Allstats.Sources.Health.Tests;

public sealed class StravaMapperTests
{
    [Fact]
    public void A_summary_keeps_the_local_day_the_numbers_and_the_raw_json()
    {
        using JsonDocument json = JsonDocument.Parse(StravaJson.Run(startUtc: "2026-03-18T02:30:00Z", startLocal: "2026-03-17T23:30:00Z"));

        StravaActivityData activity = StravaMapper.Summary(json.RootElement)!;

        Assert.Equal(101, activity.ActivityId);
        Assert.Equal("2026-03-17", activity.Day); // the local day, not the UTC one
        Assert.Equal(new DateTimeOffset(2026, 3, 18, 2, 30, 0, TimeSpan.Zero), activity.Start);
        Assert.Equal("Run", activity.SportType);
        Assert.Equal("Corrida da Ana", activity.Name);
        Assert.Equal(10012.5, activity.DistanceMeters);
        Assert.Equal(3000, activity.MovingSeconds);
        Assert.Equal(55.2, activity.ElevationGainMeters);
        Assert.Equal(152.3, activity.AverageHeartRate);
        Assert.Equal(64, activity.RelativeEffort);
        Assert.Equal("g1", activity.GearId);
        Assert.Equal(1, activity.PrCount);
        Assert.False(activity.Manual);
        Assert.Contains("fake_polyline_0001", activity.SummaryJson, StringComparison.Ordinal);
    }

    [Fact]
    public void A_summary_without_id_or_start_is_skipped()
    {
        using JsonDocument json = JsonDocument.Parse("""{"name":"x"}""");
        Assert.Null(StravaMapper.Summary(json.RootElement));
    }

    [Fact]
    public void The_detail_gives_calories_and_the_valid_best_efforts()
    {
        using JsonDocument json = JsonDocument.Parse(StravaJson.Detail(101));

        StravaActivityDetailData detail = StravaMapper.Detail(101, json.RootElement);

        Assert.Equal(720.5, detail.Calories);
        Assert.Equal(["1k", "5k"], detail.BestEfforts.Select(e => e.Name));
        Assert.Equal(1420, detail.BestEfforts[1].ElapsedSeconds);
        Assert.Contains("splits_metric", detail.DetailJson, StringComparison.Ordinal);
    }

    [Fact]
    public void The_streams_list_their_types_and_samples()
    {
        using JsonDocument json = JsonDocument.Parse(StravaJson.Streams);

        StravaStreamsData streams = StravaMapper.Streams(101, json.RootElement)!;

        Assert.Equal(["heartrate", "latlng", "time"], streams.Types);
        Assert.Equal(3, streams.Count);
    }
}

public sealed class StravaCollectorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_first_run_reads_the_athlete_the_whole_list_and_each_activity()
    {
        using var rig = new StravaRig();

        int written = await rig.Collector.CollectAsync(rig.Context(), Ct);

        Assert.True(written > 0);
        Assert.NotNull(rig.Athlete.Stored);
        Assert.Contains("Tênis Exemplo", rig.Athlete.Stored!.AthleteJson, StringComparison.Ordinal);
        Assert.NotNull(rig.Athlete.Stored.StatsJson);
        Assert.NotNull(rig.Athlete.Stored.ZonesJson);

        RecordedRequest list = rig.Api.First(r => r.Path == "/api/v3/athlete/activities");
        Assert.DoesNotContain("after=", list.Uri.Query, StringComparison.Ordinal); // the whole history
        Assert.Contains("per_page=200", list.Uri.Query, StringComparison.Ordinal);

        Assert.Equal([101L, 102L], rig.Activities.Stored.Keys.Order());
        FakeStravaActivityRepository.Entry run = rig.Activities.Stored[101];
        Assert.Equal(720.5, run.Detail!.Calories);
        Assert.True(run.HasStreams);
        Assert.True(rig.Streams.Stored.ContainsKey(101));

        // A manual activity has a detail but no streams to ask for.
        FakeStravaActivityRepository.Entry gym = rig.Activities.Stored[102];
        Assert.NotNull(gym.Detail);
        Assert.True(gym.HasStreams);
        Assert.DoesNotContain(rig.Api, r => r.Path == "/api/v3/activities/102/streams");
        Assert.False(rig.Streams.Stored.ContainsKey(102));

        Assert.All(rig.Api, r => Assert.Equal($"Bearer {TestValues.AccessToken}", r.Authorization));
        Assert.All(rig.Api, r => Assert.Equal("GET", r.Method)); // read-only
    }

    [Fact]
    public async Task A_renewal_that_brings_a_new_refresh_token_replaces_the_old_one()
    {
        using var rig = new StravaRig();

        await rig.Collector.CollectAsync(rig.Context(), Ct);

        RecordedRequest token = Assert.Single(rig.TokenCalls);
        Assert.Equal("refresh_token", token.Form["grant_type"]);
        Assert.Equal(TestValues.RefreshToken, token.Form["refresh_token"]);
        Assert.Equal(TestValues.ClientSecret, token.Form["client_secret"]);
        Assert.Equal(TestValues.NewRefreshToken, rig.Secrets.Peek(SecretKey.StravaRefreshToken));
    }

    [Fact]
    public async Task A_later_run_reads_the_recent_window_again_and_drops_what_was_deleted_on_strava()
    {
        using var rig = new StravaRig();
        await rig.Collector.CollectAsync(rig.Context(), Ct);
        int detailCalls = rig.Api.Count(r => r.Path == "/api/v3/activities/101");

        // On Strava, the workout of the 19th was deleted and a new run was added.
        rig.ActivityList = StravaJson.List(StravaJson.Run(), StravaJson.Run(103, "2026-03-20T09:00:00Z", "2026-03-20T06:00:00Z", "Corrida nova"));
        rig.Time.Advance(TimeSpan.FromHours(1));
        await rig.Collector.CollectAsync(rig.Context(), Ct);

        RecordedRequest list = rig.Api.Last(r => r.Path == "/api/v3/athlete/activities");
        long expectedAfter = new DateTimeOffset(2026, 3, 19, 21, 0, 0, TimeSpan.Zero).AddDays(-StravaCollector.RefreshOverlapDays).ToUnixTimeSeconds();
        Assert.Contains($"after={expectedAfter}", list.Uri.Query, StringComparison.Ordinal);
        Assert.Equal([101L, 103L], rig.Activities.Stored.Keys.Order());
        Assert.Equal(detailCalls, rig.Api.Count(r => r.Path == "/api/v3/activities/101")); // not read again
        Assert.NotNull(rig.Activities.Stored[103].Detail);
    }

    [Fact]
    public async Task The_history_backfill_stops_when_the_read_budget_runs_low()
    {
        using var rig = new StravaRig();
        rig.ActivityList = StravaJson.List(Enumerable.Range(0, 10).Select(i => StravaJson.Run(200 + i, $"2026-03-{10 + i:00}T09:00:00Z", $"2026-03-{10 + i:00}T06:00:00Z")).ToArray());
        rig.Handler.Respond = r =>
        {
            HttpResponseMessage answer = rig.Default(r);
            if (r.Path.StartsWith("/api/v3/", StringComparison.Ordinal))
            {
                answer.Headers.Add("X-ReadRateLimit-Limit", "100,1000");
                answer.Headers.Add("X-ReadRateLimit-Usage", r.Path.StartsWith("/api/v3/activities/", StringComparison.Ordinal) ? "95,300" : "20,300");
            }

            return answer;
        };

        await rig.Collector.CollectAsync(rig.Context(), Ct);

        Assert.Equal(10, rig.Activities.Stored.Count);
        Assert.Single(rig.Activities.Stored.Values, e => e.Detail is not null); // the newest one, then the budget said stop
        Assert.Equal(209, rig.Activities.Stored.Values.Single(e => e.Detail is not null).Summary.ActivityId);
    }

    [Fact]
    public async Task Without_the_app_credentials_the_source_is_not_configured()
    {
        using var rig = new StravaRig(new FakeSecretStore());

        CollectorException ex = await Assert.ThrowsAsync<CollectorException>(() => rig.Collector.CollectAsync(rig.Context(), Ct));

        Assert.Equal(CollectorErrorKind.NotConfigured, ex.Kind);
        Assert.Empty(rig.Handler.Requests);
    }

    [Fact]
    public async Task Without_a_login_it_asks_to_connect_first_and_to_sign_in_again_after_a_success()
    {
        using var rig = new StravaRig(StravaRig.Configured(refreshToken: false));

        CollectorException first = await Assert.ThrowsAsync<CollectorException>(() => rig.Collector.CollectAsync(rig.Context(), Ct));
        Assert.Equal(CollectorErrorKind.NotConfigured, first.Kind);

        rig.Runs.LastSuccess = rig.Time.GetUtcNow().AddDays(-1);
        CollectorException later = await Assert.ThrowsAsync<CollectorException>(() => rig.Collector.CollectAsync(rig.Context(), Ct));
        Assert.Equal(CollectorErrorKind.Unauthorized, later.Kind);
        Assert.Equal(StravaOAuth.SignInAgainMessage, later.Message);
    }

    [Fact]
    public async Task A_refused_refresh_token_is_forgotten_and_asks_to_sign_in_again()
    {
        using var rig = new StravaRig();
        rig.Handler.Respond = r => r.Path == "/oauth/token"
            ? FakeGoogleHandler.Json("""{"message":"Bad Request","errors":[{"resource":"RefreshToken","field":"refresh_token","code":"invalid"}]}""", HttpStatusCode.BadRequest)
            : rig.Default(r);

        CollectorException ex = await Assert.ThrowsAsync<CollectorException>(() => rig.Collector.CollectAsync(rig.Context(), Ct));

        Assert.Equal(CollectorErrorKind.Unauthorized, ex.Kind);
        Assert.Null(rig.Secrets.Peek(SecretKey.StravaRefreshToken));
        Assert.Empty(rig.Api);
    }

    [Fact]
    public async Task A_429_on_the_list_keeps_the_athlete_and_reports_how_long_to_wait()
    {
        using var rig = new StravaRig();
        rig.Handler.Respond = r =>
        {
            if (r.Path != "/api/v3/athlete/activities")
            {
                return rig.Default(r);
            }

            HttpResponseMessage answer = FakeGoogleHandler.Json("""{"message":"Rate Limit Exceeded"}""", HttpStatusCode.TooManyRequests);
            answer.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(7));
            return answer;
        };

        CollectorException ex = await Assert.ThrowsAsync<CollectorException>(() => rig.Collector.CollectAsync(rig.Context(), Ct));

        Assert.Equal(CollectorErrorKind.RateLimited, ex.Kind);
        Assert.Equal(TimeSpan.FromMinutes(7), ex.RetryAfter);
        Assert.NotNull(rig.Athlete.Stored);
    }

    [Fact]
    public async Task No_error_message_carries_a_secret_a_url_or_a_name()
    {
        string[] forbidden = [.. TestValues.Forbidden, "strava.com/api", "Corrida da Ana", "fake_polyline"];
        var messages = new List<string>();
        foreach (HttpStatusCode status in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized })
        {
            using var rig = new StravaRig();
            rig.Handler.Respond = r => r.Path == "/api/v3/athlete" ? FakeGoogleHandler.Json("""{"message":"Corrida da Ana fake_polyline"}""", status) : rig.Default(r);
            CollectorException ex = await Assert.ThrowsAsync<CollectorException>(() => rig.Collector.CollectAsync(rig.Context(), Ct));
            messages.Add(ex.Message);
        }

        Assert.All(messages, m => Assert.DoesNotContain(forbidden, f => m.Contains(f, StringComparison.Ordinal)));
    }
}

public sealed class StravaSignInTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (StravaAccount Account, StravaRig Rig, FakeBrowser Browser) Create(string scope = "read,activity:read_all,profile:read_all")
    {
        var rig = new StravaRig(StravaRig.Configured(refreshToken: false));
        var browser = new FakeBrowser { Redirect = q => $"/?state={Uri.EscapeDataString(q["state"]!)}&code={TestValues.Code}&scope={Uri.EscapeDataString(scope)}" };
        return (new StravaAccount(rig.Tokens, rig.Oauth, browser, rig.Time), rig, browser);
    }

    [Fact]
    public async Task A_login_asks_for_read_only_scopes_with_a_loopback_redirect_and_stores_only_the_refresh_token()
    {
        (StravaAccount account, StravaRig rig, FakeBrowser browser) = Create();

        HealthSignInResult result = await account.SignInAsync(Ct);
        await browser.Return!;

        Assert.True(result.Succeeded);
        Assert.Equal("www.strava.com", browser.Opened!.Host);
        Assert.Equal("/oauth/authorize", browser.Opened.AbsolutePath);
        Assert.Equal(TestValues.ClientId, browser.Query["client_id"]);
        Assert.Equal("read,profile:read_all,activity:read_all", browser.Query["scope"]);
        Assert.DoesNotContain("write", browser.Query["scope"], StringComparison.Ordinal);
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/$", browser.Query["redirect_uri"]);
        Assert.False(string.IsNullOrEmpty(browser.Query["state"]));
        Assert.Null(browser.Query["client_secret"]); // the secret never goes to the browser

        RecordedRequest exchange = Assert.Single(rig.TokenCalls);
        Assert.Equal("authorization_code", exchange.Form["grant_type"]);
        Assert.Equal(TestValues.Code, exchange.Form["code"]);
        Assert.Equal(TestValues.ClientSecret, exchange.Form["client_secret"]);
        Assert.DoesNotContain("code=", exchange.Uri.Query, StringComparison.Ordinal);

        Assert.Equal(TestValues.NewRefreshToken, rig.Secrets.Peek(SecretKey.StravaRefreshToken));
        Assert.True(account.IsSignedIn);
        Assert.DoesNotContain(TestValues.Forbidden, f => result.Message.Contains(f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_login_without_the_activity_permission_stores_nothing()
    {
        (StravaAccount account, StravaRig rig, FakeBrowser browser) = Create(scope: "read");

        HealthSignInResult result = await account.SignInAsync(Ct);
        await browser.Return!;

        Assert.False(result.Succeeded);
        Assert.Contains("permissão", result.Message, StringComparison.Ordinal);
        Assert.Empty(rig.TokenCalls);
        Assert.False(account.IsSignedIn);
    }

    [Fact]
    public async Task Signing_out_revokes_the_access_and_forgets_the_refresh_token()
    {
        (StravaAccount account, StravaRig rig, FakeBrowser browser) = Create();
        await account.SignInAsync(Ct);
        await browser.Return!;

        bool revoked = await account.SignOutAsync(Ct);

        Assert.True(revoked);
        Assert.False(account.IsSignedIn);
        RecordedRequest revoke = Assert.Single(rig.Handler.Requests, r => r.Path == "/oauth/deauthorize");
        Assert.Equal(TestValues.AccessToken, revoke.Form["access_token"]);
    }

    [Fact]
    public async Task Without_the_app_credentials_the_login_says_so_and_opens_nothing()
    {
        var rig = new StravaRig(new FakeSecretStore());
        var browser = new FakeBrowser();
        var account = new StravaAccount(rig.Tokens, rig.Oauth, browser, rig.Time);

        HealthSignInResult result = await account.SignInAsync(Ct);

        Assert.False(result.Succeeded);
        Assert.Null(browser.Opened);
        Assert.Contains("Strava", result.Message, StringComparison.Ordinal);
        rig.Dispose();
    }
}

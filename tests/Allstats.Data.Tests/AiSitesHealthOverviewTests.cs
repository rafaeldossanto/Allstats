using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Tests.Support;

namespace Allstats.Data.Tests;

public class AiOverviewTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nothing_collected_gives_an_empty_overview()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        AiOverview overview = await host.AiQuery.GetAsync(Ct);

        Assert.Empty(overview.Providers);
        Assert.Equal(0, overview.Total.TokensToday);
        Assert.Equal(7, overview.Total.Last7Days.Count);
        Assert.All(overview.Total.Last7Days, p => Assert.Equal(0, p.Value));
        Assert.Null(overview.Total.WeekTokens);
        Assert.Null(overview.Total.CycleTokens);
    }

    [Fact]
    public async Task Per_provider_and_total_figures_come_from_daily_usage_and_status()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.AiDaily.UpsertAsync(
        [
            new AiDailyDocument { Provider = "claude", Day = "2026-03-20", TotalTokens = 1000 },
            new AiDailyDocument { Provider = "claude", Day = "2026-03-19", TotalTokens = 500 },
            new AiDailyDocument { Provider = "claude", Day = "2026-03-14", TotalTokens = 700 },
            new AiDailyDocument { Provider = "claude", Day = "2026-03-13", TotalTokens = 9999 },
            new AiDailyDocument { Provider = "codex", Day = "2026-03-20", TotalTokens = 200 },
        ], Ct);
        DateTimeOffset reset5h = TestHost.Now.AddHours(2);
        await host.AiStatus.UpsertAsync(
        [
            new AiStatusDocument
            {
                Provider = "claude",
                FiveHourPercent = 61.5,
                FiveHourResetsAt = reset5h,
                WeeklyPercent = 20,
                WeeklyResetsAt = TestHost.Now.AddDays(3),
                FiveHourTokens = 300,
                WeekTokens = 5000,
                CycleTokens = 20_000,
                SubscriptionName = "Plano Exemplo",
                SubscriptionPrice = 100m,
                Currency = "USD",
                CycleStart = TestHost.Now.AddDays(-10),
                CycleEnd = TestHost.Now.AddDays(20),
                CostPerMillionTokens = 3.5m,
                UpdatedAt = TestHost.Now,
            },
            new AiStatusDocument { Provider = "gemini", WeekTokens = 100, UpdatedAt = TestHost.Now },
        ], Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Ai, TestHost.Now, TestHost.Now.AddSeconds(1), SyncRunStatus.Ok, null, null, 2), Ct);

        AiOverview overview = await host.AiQuery.GetAsync(Ct);

        Assert.Equal(TestHost.Now.AddSeconds(1), overview.LastSuccessAt);
        Assert.Equal(["claude", "codex", "gemini"], overview.Providers.Select(p => p.Provider));

        AiProviderOverview claude = overview.Providers[0];
        Assert.Equal(1000, claude.TokensToday);
        Assert.Equal(["2026-03-14", "2026-03-15", "2026-03-16", "2026-03-17", "2026-03-18", "2026-03-19", "2026-03-20"], claude.Last7Days.Select(p => p.Day));
        Assert.Equal([700L, 0, 0, 0, 0, 500, 1000], claude.Last7Days.Select(p => p.Value));
        Assert.Equal(61.5, claude.FiveHourPercent);
        Assert.Equal(reset5h, claude.FiveHourResetsAt);
        Assert.Equal(20, claude.WeeklyPercent);
        Assert.Equal(300, claude.FiveHourTokens);
        Assert.Equal(5000, claude.WeekTokens);
        Assert.Equal(20_000, claude.CycleTokens);
        Assert.Equal("Plano Exemplo", claude.SubscriptionName);
        Assert.Equal(100m, claude.SubscriptionPrice);
        Assert.Equal("USD", claude.Currency);
        Assert.Equal(3.5m, claude.CostPerMillionTokens);

        Assert.Equal(200, overview.Providers[1].TokensToday);
        Assert.Null(overview.Providers[1].FiveHourPercent);
        Assert.Equal(0, overview.Providers[2].TokensToday);
        Assert.Equal(100, overview.Providers[2].WeekTokens);

        Assert.Equal(1200, overview.Total.TokensToday);
        Assert.Equal([700L, 0, 0, 0, 0, 500, 1200], overview.Total.Last7Days.Select(p => p.Value));
        Assert.Equal(5100, overview.Total.WeekTokens);
        Assert.Equal(20_000, overview.Total.CycleTokens);

        // The 30-day series reach the day 7 days back that the short one leaves out.
        Assert.Equal(DayKey.Range("2026-02-19", "2026-03-20"), claude.Last30Days.Select(p => p.Day));
        Assert.Equal(9999 + 700 + 500 + 1000, claude.Last30Days.Sum(p => p.Value));
        Assert.Equal(9999 + 700 + 500 + 1200, overview.Total.Last30Days.Sum(p => p.Value));
        Assert.Equal(30, overview.Total.Last30Days.Count);
    }

    [Fact]
    public async Task Providers_come_in_order_of_last_use_even_beyond_the_seven_days()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.AiDaily.UpsertAsync(
        [
            new AiDailyDocument { Provider = "alpha", Day = "2026-03-15", TotalTokens = 50 },
            new AiDailyDocument { Provider = "beta", Day = "2026-03-20", TotalTokens = 10 },
            new AiDailyDocument { Provider = "gamma", Day = "2026-01-05", TotalTokens = 70 },
            new AiDailyDocument { Provider = "gamma", Day = "2026-03-20", TotalTokens = 0 },
            new AiDailyDocument { Provider = "delta", Day = "2026-02-01", TotalTokens = 80 },
        ], Ct);
        await host.AiStatus.UpsertAsync([new AiStatusDocument { Provider = "epsilon", UpdatedAt = TestHost.Now }], Ct);

        AiOverview overview = await host.AiQuery.GetAsync(Ct);

        Assert.Equal(["beta", "alpha", "gamma", "epsilon"], overview.Providers.Select(p => p.Provider));
    }
}

public class SitesOverviewTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AllstatsSettings Configured() => new()
    {
        DatabaseName = "t_" + Guid.NewGuid().ToString("N")[..16],
        Sites =
        [
            new SiteSettings { Id = "s1", Name = "Site Um", Url = "https://um.example.com" },
            new SiteSettings { Id = "s2", Name = "Site Dois", Url = "https://dois.example.com" },
        ],
    };

    [Fact]
    public async Task A_site_without_data_has_empty_figures()
    {
        await using TestHost host = await new TestHost(mongo, Configured()).InitializedAsync();

        SitesOverview overview = await host.SitesQuery.GetAsync(Ct);

        Assert.Equal(["s1", "s2"], overview.Sites.Select(s => s.SiteId));
        SiteOverview site = overview.Sites[0];
        Assert.Equal("Site Um", site.Name);
        Assert.Equal("https://um.example.com", site.Url);
        Assert.Null(site.LastCheck);
        Assert.Null(site.CertificateDaysLeft);
        Assert.Null(site.Availability7Days);
        Assert.Null(site.VisitsToday);
        Assert.Null(site.Visits7Days);
        Assert.Null(site.Visits30Days);
        Assert.Equal(30, site.Visits30DaySeries.Count);
        Assert.All(site.Visits30DaySeries, p => Assert.Null(p.Value));
        Assert.Equal("2026-02-19", site.Visits30DaySeries[0].Day);
        Assert.Equal("2026-03-20", site.Visits30DaySeries[^1].Day);
    }

    [Fact]
    public async Task Visits_are_summed_over_today_7_and_30_days()
    {
        await using TestHost host = await new TestHost(mongo, Configured()).InitializedAsync();
        await host.SitesDaily.UpsertAsync(
        [
            new SitesDailyDocument { Site = "s1", Day = "2026-03-20", Visits = 10 },
            new SitesDailyDocument { Site = "s1", Day = "2026-03-19", Visits = 5 },
            new SitesDailyDocument { Site = "s1", Day = "2026-03-14", Visits = 3 },
            new SitesDailyDocument { Site = "s1", Day = "2026-03-13", Visits = 7 },
            new SitesDailyDocument { Site = "s1", Day = "2026-02-19", Visits = 2 },
            new SitesDailyDocument { Site = "s1", Day = "2026-02-18", Visits = 100 },
            new SitesDailyDocument { Site = "s2", Day = "2026-03-20", Visits = null, Requests = 500 },
            new SitesDailyDocument { Site = "ghost", Day = "2026-03-20", Visits = 1 },
        ], Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.SitesAnalytics, TestHost.Now, TestHost.Now.AddSeconds(2), SyncRunStatus.Ok, null, null, 1), Ct);

        SitesOverview overview = await host.SitesQuery.GetAsync(Ct);

        Assert.Equal(TestHost.Now.AddSeconds(2), overview.AnalyticsLastSuccessAt);
        Assert.Null(overview.UptimeLastSuccessAt);
        SiteOverview one = overview.Sites[0];
        Assert.Equal(10, one.VisitsToday);
        Assert.Equal(18, one.Visits7Days);
        Assert.Equal(27, one.Visits30Days);
        Assert.Equal(10, one.Visits30DaySeries[^1].Value);
        Assert.Equal(2, one.Visits30DaySeries[0].Value);
        Assert.Null(one.Visits30DaySeries[1].Value);
        Assert.Null(overview.Sites[1].VisitsToday);
        Assert.DoesNotContain(overview.Sites, s => s.SiteId == "ghost");
    }

    [Fact]
    public async Task Availability_latency_and_certificate_come_from_the_checks()
    {
        await using TestHost host = await new TestHost(mongo, Configured()).InitializedAsync();
        DateTimeOffset now = TestHost.Now;
        await host.SiteChecks.UpsertAsync(
        [
            new SiteCheckDocument { Site = "s1", At = now.AddHours(-1), IsUp = true, HttpStatus = 200, LatencyMs = 120, CertificateDaysLeft = 40 },
            new SiteCheckDocument { Site = "s1", At = now.AddHours(-2), IsUp = true, HttpStatus = 200, LatencyMs = 130, CertificateDaysLeft = 41 },
            new SiteCheckDocument { Site = "s1", At = now.AddHours(-26), IsUp = false, HttpStatus = 503 },
            new SiteCheckDocument { Site = "s1", At = now.AddDays(-8), IsUp = false },
            new SiteCheckDocument { Site = "s2", At = now.AddDays(-10), IsUp = true, HttpStatus = 200, LatencyMs = 300, CertificateDaysLeft = 5 },
        ], Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.SitesUptime, now, now.AddSeconds(1), SyncRunStatus.Ok, null, null, 2), Ct);

        SitesOverview overview = await host.SitesQuery.GetAsync(Ct);

        Assert.Equal(now.AddSeconds(1), overview.UptimeLastSuccessAt);
        SiteOverview one = overview.Sites[0];
        Assert.Equal(new SiteCheckSummary(now.AddHours(-1), true, 200, 120), one.LastCheck);
        Assert.Equal(40, one.CertificateDaysLeft);
        Assert.Equal(200.0 / 3.0, one.Availability7Days!.Value, 6);

        // Only an old check exists: it still shows as the last one, but there is no 7-day availability.
        SiteOverview two = overview.Sites[1];
        Assert.Equal(now.AddDays(-10), two.LastCheck!.At);
        Assert.Null(two.Availability7Days);
        Assert.Equal(5, two.CertificateDaysLeft);
    }

    [Fact]
    public async Task A_down_site_shows_as_down_with_its_status()
    {
        await using TestHost host = await new TestHost(mongo, Configured()).InitializedAsync();
        await host.SiteChecks.UpsertAsync([new SiteCheckDocument { Site = "s1", At = TestHost.Now, IsUp = false, HttpStatus = 503 }], Ct);

        SiteOverview site = (await host.SitesQuery.GetAsync(Ct)).Sites[0];

        Assert.False(site.LastCheck!.IsUp);
        Assert.Equal(503, site.LastCheck.HttpStatus);
        Assert.Null(site.LastCheck.LatencyMs);
        Assert.Equal(0.0, site.Availability7Days);
    }

    [Fact]
    public async Task Demonstration_mode_lists_only_the_fictitious_sites()
    {
        AllstatsSettings settings = Configured() with { DemoMode = true };
        await using TestHost host = await new TestHost(mongo, settings).InitializedAsync();

        SitesOverview overview = await host.SitesQuery.GetAsync(Ct);

        Assert.Equal(["exemplo", "portfolio"], overview.Sites.Select(s => s.SiteId));
        Assert.DoesNotContain(overview.Sites, s => s.Url.Contains("um.example.com", StringComparison.Ordinal));
    }
}

public class HealthOverviewTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HealthMetricOverview Metric(HealthOverview overview, HealthMetric metric) => overview.Metrics.Single(m => m.Metric == metric);

    [Fact]
    public async Task Nothing_collected_still_lists_every_metric()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        HealthOverview overview = await host.HealthQuery.GetAsync(Ct);

        Assert.Equal(Enum.GetValues<HealthMetric>(), overview.Metrics.Select(m => m.Metric));
        Assert.All(overview.Metrics, m =>
        {
            Assert.Null(m.Value);
            Assert.Null(m.Average7Days);
            Assert.Null(m.Average30Days);
            Assert.Equal(30, m.Series30Days.Count);
        });
        Assert.Null(overview.LastNightSleep);
        Assert.Null(overview.LastSuccessAt);
    }

    [Fact]
    public async Task Values_averages_and_series_follow_the_documented_windows()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.HealthDaily.UpsertAsync(
        [
            new HealthDailyDocument { Day = "2026-03-20", Steps = 8000, SleepMinutes = 420 },
            new HealthDailyDocument { Day = "2026-03-19", Steps = 6000 },
            new HealthDailyDocument { Day = "2026-03-18", Steps = 10000, SleepMinutes = 400 },
            new HealthDailyDocument { Day = "2026-03-10", Steps = 4000 },
            new HealthDailyDocument { Day = "2026-02-15", Steps = 2000 },
            new HealthDailyDocument { Day = "2026-03-05", WeightKg = 70.5 },
        ], Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Health, TestHost.Now, TestHost.Now.AddSeconds(3), SyncRunStatus.Ok, null, null, 6), Ct);

        HealthOverview overview = await host.HealthQuery.GetAsync(Ct);

        Assert.Equal(TestHost.Now.AddSeconds(3), overview.LastSuccessAt);

        HealthMetricOverview steps = Metric(overview, HealthMetric.Steps);
        Assert.Equal(8000, steps.Value);
        Assert.Equal("2026-03-20", steps.ValueDay);
        Assert.Equal(8000, steps.Average7Days);
        Assert.Equal((6000 + 10000 + 4000) / 3.0, steps.Average30Days!.Value, 6);
        Assert.Equal(30, steps.Series30Days.Count);
        Assert.Equal(new DailyPoint<double?>("2026-03-20", 8000), steps.Series30Days[^1]);
        Assert.Equal(new DailyPoint<double?>("2026-03-19", 6000), steps.Series30Days[^2]);
        Assert.Equal(new DailyPoint<double?>("2026-03-17", null), steps.Series30Days[^4]);
        Assert.Equal("2026-02-19", steps.Series30Days[0].Day);

        HealthMetricOverview weight = Metric(overview, HealthMetric.Weight);
        Assert.Equal(70.5, weight.Value);
        Assert.Equal("2026-03-05", weight.ValueDay);
        Assert.Null(weight.Average7Days);
        Assert.Equal(70.5, weight.Average30Days);

        Assert.Equal(new SleepSummary("2026-03-20", 420), overview.LastNightSleep);
        Assert.Equal(420, Metric(overview, HealthMetric.SleepMinutes).Value);
    }

    [Fact]
    public async Task Last_night_is_the_latest_sleep_within_7_days()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.HealthDaily.UpsertAsync(
        [
            new HealthDailyDocument { Day = "2026-03-20", Steps = 100 },
            new HealthDailyDocument { Day = "2026-03-18", SleepMinutes = 400 },
            new HealthDailyDocument { Day = "2026-03-10", SleepMinutes = 500 },
        ], Ct);

        Assert.Equal(new SleepSummary("2026-03-18", 400), (await host.HealthQuery.GetAsync(Ct)).LastNightSleep);

        await host.HealthDaily.UpsertAsync([new HealthDailyDocument { Day = "2026-03-18", Steps = 1 }], Ct);
        Assert.Null((await host.HealthQuery.GetAsync(Ct)).LastNightSleep);
    }

    [Fact]
    public async Task Last_night_carries_its_details_and_the_week_lists_seven_nights()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        DateTimeOffset end = new(2026, 3, 20, 7, 0, 0, TimeSpan.Zero);
        await host.HealthDaily.UpsertAsync(
        [
            new HealthDailyDocument
            {
                Day = "2026-03-20", SleepMinutes = 420, SleepStart = end.AddMinutes(-450), SleepEnd = end, SleepInBedMinutes = 450,
                SleepDeepMinutes = 70, SleepLightMinutes = 260, SleepRemMinutes = 90, SleepAwakeMinutes = 30, SleepToFallAsleepMinutes = 9,
            },
            new HealthDailyDocument { Day = "2026-03-18", SleepMinutes = 360 },
            new HealthDailyDocument { Day = "2026-03-13", SleepMinutes = 500 }, // 8 days back: outside the week
        ], Ct);

        HealthOverview overview = await host.HealthQuery.GetAsync(Ct);

        SleepSummary night = overview.LastNightSleep!;
        Assert.Equal((end.AddMinutes(-450), end), (night.Start!.Value, night.End!.Value));
        Assert.Equal((450, 70, 260, 90, 30, 9), (night.InBedMinutes, night.DeepMinutes, night.LightMinutes, night.RemMinutes, night.AwakeMinutes, night.MinutesToFallAsleep));
        Assert.Equal(420 * 100.0 / 450, night.Efficiency!.Value, 6);

        Assert.Equal(DayKey.Range("2026-03-14", "2026-03-20"), overview.SleepWeek.Select(n => n.Day));
        Assert.Equal(new int?[] { null, null, null, null, 360, null, 420 }, overview.SleepWeek.Select(n => n.Value));
        Assert.Equal(["2026-03-18", "2026-03-20"], overview.SleepNights.Select(n => n.Day));
        Assert.Equal(night, overview.SleepNights[^1]);
    }
}

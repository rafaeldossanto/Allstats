using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Core.Security;
using Allstats.Data.Tests.Support;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data.Tests;

public class DemoSeederTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AllstatsSettings Demo() => new() { DemoMode = true, DatabaseName = "t_" + Guid.NewGuid().ToString("N")[..16] };

    private static async Task<Dictionary<string, long>> CountsAsync(TestHost host)
    {
        var counts = new Dictionary<string, long>();
        foreach (string name in new[]
        {
            CollectionNames.FinanceAccounts, CollectionNames.FinanceTransactions, CollectionNames.FinanceBills,
            CollectionNames.FinanceInvestments, CollectionNames.FinanceDaily, CollectionNames.AiDaily, CollectionNames.AiStatus,
            CollectionNames.SitesDaily, CollectionNames.SitesChecks, CollectionNames.HealthDaily, CollectionNames.SyncRuns,
            CollectionNames.StravaActivities, CollectionNames.StravaAthlete,
        })
        {
            counts[name] = await host.Database.Database.GetCollection<BsonDocument>(name)
                .CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: Ct);
        }

        return counts;
    }

    [Fact]
    public async Task It_refuses_to_run_outside_demonstration_mode()
    {
        await using TestHost host = new(mongo);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Seeder.SeedAsync(Ct));
        Assert.Equal(0, (await CountsAsync(host)).Values.Sum());
    }

    [Fact]
    public async Task It_fills_every_collection_in_the_demo_database()
    {
        await using TestHost host = new(mongo, Demo());

        await host.Seeder.SeedAsync(Ct);

        Assert.EndsWith("_demo", host.Database.Database.DatabaseNamespace.DatabaseName);
        Dictionary<string, long> counts = await CountsAsync(host);
        Assert.All(counts, c => Assert.True(c.Value > 0, $"{c.Key} is empty"));
        Assert.Equal(90, counts[CollectionNames.FinanceDaily]);
        Assert.Equal(90, counts[CollectionNames.HealthDaily]);
        Assert.Equal(270, counts[CollectionNames.AiDaily]);
        Assert.Equal(180, counts[CollectionNames.SitesDaily]);
    }

    [Fact]
    public async Task Running_it_again_changes_no_count()
    {
        await using TestHost host = new(mongo, Demo());
        await host.Seeder.SeedAsync(Ct);
        Dictionary<string, long> first = await CountsAsync(host);

        await host.Seeder.SeedAsync(Ct);

        Assert.Equal(first, await CountsAsync(host));
    }

    [Fact]
    public async Task Seeded_transactions_are_encrypted_like_real_ones_and_read_back()
    {
        await using TestHost host = new(mongo, Demo());
        await host.Seeder.SeedAsync(Ct);

        List<BsonDocument> raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.FinanceTransactions)
            .Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(Ct);
        Assert.All(raw, d =>
        {
            Assert.StartsWith("v1:", d["descriptionCipher"].AsString);
            Assert.DoesNotContain("EXEMPLO", d.ToJson(), StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(await host.Transactions.GetRangeAsync("2025-01-01", "2027-01-01", Ct), t => t.Merchant == "Mercado Exemplo");
    }

    [Fact]
    public async Task The_seeded_data_gives_every_overview_something_to_show()
    {
        await using TestHost host = new(mongo, Demo());
        await host.Seeder.SeedAsync(Ct);

        FinanceOverview finance = await host.FinanceQuery.GetAsync(Ct);
        Assert.NotNull(finance.LastSuccessAt);
        Assert.NotNull(finance.NetWorth);
        Assert.Equal(90, finance.NetWorthSeries.Count);
        Assert.True(finance.MonthSpending.Current > 0);
        Assert.True(finance.MonthSpending.Previous > 0);
        Assert.NotEmpty(finance.SpendingByCategory);
        Assert.NotEmpty(finance.UpcomingBills);
        Assert.Equal(5, finance.TopExpenses.Count);
        Assert.All(finance.TopExpenses, t => Assert.Contains("EXEMPLO", t.Description, StringComparison.Ordinal));

        AiOverview ai = await host.AiQuery.GetAsync(Ct);
        Assert.NotNull(ai.LastSuccessAt);
        Assert.Equal(3, ai.Providers.Count);
        Assert.True(ai.Total.TokensToday > 0);
        Assert.All(ai.Providers, p => Assert.NotNull(p.FiveHourPercent));
        Assert.Contains(ai.Providers, p => p.CostPerMillionTokens is > 0);

        SitesOverview sites = await host.SitesQuery.GetAsync(Ct);
        Assert.NotNull(sites.AnalyticsLastSuccessAt);
        Assert.NotNull(sites.UptimeLastSuccessAt);
        Assert.Equal(["exemplo", "portfolio"], sites.Sites.Select(s => s.SiteId));
        Assert.All(sites.Sites, s =>
        {
            Assert.NotNull(s.LastCheck);
            Assert.NotNull(s.CertificateDaysLeft);
            Assert.NotNull(s.Availability7Days);
            Assert.True(s.VisitsToday > 0);
            Assert.True(s.Visits30Days > 0);
        });

        HealthOverview health = await host.HealthQuery.GetAsync(Ct);
        Assert.NotNull(health.LastSuccessAt);
        Assert.NotNull(health.LastNightSleep);
        Assert.True(health.LastNightSleep.HasStages);
        Assert.True(health.LastNightSleep.Start < health.LastNightSleep.End);
        Assert.Equal(health.LastNightSleep.Minutes, health.LastNightSleep.DeepMinutes + health.LastNightSleep.LightMinutes + health.LastNightSleep.RemMinutes);
        Assert.Equal(7, health.SleepWeek.Count);
        Assert.All(health.SleepWeek, n => Assert.NotNull(n.Value));
        Assert.All(health.Metrics, m =>
        {
            Assert.NotNull(m.Value);
            Assert.NotNull(m.Average7Days);
            Assert.NotNull(m.Average30Days);
        });

        TrainingOverview training = Assert.IsType<TrainingOverview>(health.Training);
        Assert.NotNull(training.LastSuccessAt);
        Assert.Equal(TrainingRules.RecentShown, training.Recent.Count);
        Assert.Equal(TrainingRules.WeeksShown, training.Weeks.Count);
        Assert.All(training.Weeks.SkipLast(1), w => Assert.True(w.Count > 0));
        Assert.Contains(training.YearTotals, t => t.Group == "run");
        Assert.Contains(training.Records, r => r.Name == "5k");
        Assert.Contains(training.Gear, g => g.Retired);
        Assert.All(training.Recent, a => Assert.False(string.IsNullOrEmpty(a.Name)));
    }

    [Fact]
    public async Task A_lost_key_still_stops_the_seeder()
    {
        AllstatsSettings settings = Demo();
        await using TestHost first = new(mongo, settings);
        await first.Seeder.SeedAsync(Ct);

        await using TestHost lost = new(mongo, settings);

        await Assert.ThrowsAsync<DataKeyException>(() => lost.Seeder.SeedAsync(Ct));
    }
}

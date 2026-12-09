using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Data.Documents;
using Allstats.Data.Tests.Support;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data.Tests;

public class InfrastructureTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<BsonDocument>> IndexesAsync(TestHost host, string collection) =>
        await (await host.Database.Database.GetCollection<BsonDocument>(collection).Indexes.ListAsync(Ct)).ToListAsync(Ct);

    [Fact]
    public async Task Creating_indexes_is_idempotent_and_creates_every_unique_key_and_ttl()
    {
        await using TestHost host = new(mongo);

        await host.Database.EnsureIndexesAsync(Ct);
        await host.Database.EnsureIndexesAsync(Ct);

        (string Collection, string Name, string Keys)[] unique =
        [
            (CollectionNames.FinanceAccounts, "providerId", "providerId"),
            (CollectionNames.FinanceTransactions, "providerId", "providerId"),
            (CollectionNames.FinanceBills, "providerId", "providerId"),
            (CollectionNames.FinanceInvestments, "providerId", "providerId"),
            (CollectionNames.FinanceDaily, "day", "day"),
            (CollectionNames.AiDaily, "provider_day", "provider,day"),
            (CollectionNames.AiStatus, "provider", "provider"),
            (CollectionNames.SitesDaily, "site_day", "site,day"),
            (CollectionNames.SitesChecks, "site_at", "site,at"),
            (CollectionNames.HealthDaily, "day", "day"),
            (CollectionNames.HealthRollupsDaily, "dataType_day", "dataType,day"),
            (CollectionNames.HealthIntraday, "dataType_day", "dataType,day"),
            (CollectionNames.HealthPoints, "dataType_day", "dataType,day"),
            (CollectionNames.SyncRuns, "source_startedAt", "source,startedAt"),
            (CollectionNames.StravaActivities, "activityId", "activityId"),
            (CollectionNames.StravaStreams, "activityId", "activityId"),
            (CollectionNames.StravaAthlete, "key", "key"),
        ];
        foreach ((string collection, string name, string keys) in unique)
        {
            BsonDocument index = Assert.Single(await IndexesAsync(host, collection), i => i["name"] == name);
            Assert.True(index.GetValue("unique", false).AsBoolean, $"{collection}.{name} should be unique");
            Assert.Equal(keys, string.Join(",", index["key"].AsBsonDocument.Names));
        }
    }

    [Theory]
    [InlineData(CollectionNames.SitesChecks, "at_ttl", 30)]
    [InlineData(CollectionNames.SyncRuns, "startedAt_ttl", 90)]
    [InlineData(CollectionNames.SignOutRequests, "requestedAt_ttl", 30)]
    public async Task Short_lived_collections_expire(string collection, string indexName, int days)
    {
        await using TestHost host = new(mongo);
        await host.Database.EnsureIndexesAsync(Ct);

        BsonDocument index = Assert.Single(await IndexesAsync(host, collection), i => i["name"] == indexName);

        Assert.Equal(days * 24L * 3600, index["expireAfterSeconds"].ToInt64());
    }

    [Fact]
    public async Task The_database_name_comes_from_settings_and_demo_mode_changes_it()
    {
        await using TestHost host = new(mongo);
        string real = host.DatabaseName;

        host.Settings.Current = host.Settings.Current with { DemoMode = true };

        Assert.Equal(real + "_demo", host.Database.Database.DatabaseNamespace.DatabaseName);
        host.Settings.Current = host.Settings.Current with { DemoMode = false };
        Assert.Equal(real, host.Database.Database.DatabaseNamespace.DatabaseName);
        await using TestHost demoCleanup = new(mongo, host.Settings.Current with { DemoMode = true });
    }

    [Fact]
    public async Task Reachability_is_reported_without_throwing()
    {
        await using TestHost host = new(mongo);
        Assert.True(await host.Database.IsReachableAsync(Ct));

        var vault = new InMemorySecretVault();
        var unconfigured = new AllstatsDatabase(new SecretStore(vault, new FakeEnvironment()), host.Settings);
        Assert.False(await unconfigured.IsReachableAsync(Ct));
        Assert.Throws<AllstatsConfigurationException>(() => unconfigured.Database);

        vault.Write(SecretCatalog.VaultName(SecretKey.MongoConnectionString), "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=300");
        Assert.False(await unconfigured.IsReachableAsync(Ct));
    }

    [Fact]
    public async Task Money_is_stored_as_Decimal128_dates_as_dates_and_enums_as_text_with_camelCase_names()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync([new FinanceAccountDocument
        {
            ProviderId = "a1",
            Kind = FinanceAccountKind.CreditCard,
            Balance = 1234.56m,
            CreditLimit = 5000.10m,
            UpdatedAt = TestHost.Now,
        }], Ct);

        BsonDocument raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.FinanceAccounts).Find(FilterDefinition<BsonDocument>.Empty).SingleAsync(Ct);

        Assert.Equal(BsonType.Decimal128, raw["balance"].BsonType);
        Assert.Equal(BsonType.Decimal128, raw["creditLimit"].BsonType);
        Assert.False(raw.Contains("availableCredit"));
        Assert.Equal(BsonType.DateTime, raw["updatedAt"].BsonType);
        Assert.Equal("CreditCard", raw["kind"].AsString);
        FinanceAccountDocument read = Assert.Single(await host.Accounts.GetAllAsync(Ct));
        Assert.Equal(1234.56m, read.Balance);
        Assert.Equal(5000.10m, read.CreditLimit);
        Assert.Null(read.AvailableCredit);
        Assert.Equal(TestHost.Now, read.UpdatedAt);
        Assert.Equal(TimeSpan.Zero, read.UpdatedAt.Offset);
    }

    [Fact]
    public async Task Sync_runs_keep_the_last_success_and_the_newest_first()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        DateTimeOffset t0 = TestHost.Now;
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Ai, t0, t0.AddSeconds(2), SyncRunStatus.Ok, null, null, 5), Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Ai, t0.AddMinutes(1), t0.AddMinutes(1).AddSeconds(2), SyncRunStatus.Error, CollectorErrorKind.Network, "The network is down.", 0), Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Finance, t0.AddMinutes(5), t0.AddMinutes(5).AddSeconds(1), SyncRunStatus.Ok, null, null, 1), Ct);

        Assert.Equal(t0.AddSeconds(2), await host.SyncRuns.GetLastSuccessAsync(SourceIds.Ai, Ct));
        Assert.Null(await host.SyncRuns.GetLastSuccessAsync(SourceIds.Health, Ct));

        IReadOnlyList<SyncRun> recent = await host.SyncRuns.GetRecentAsync(SourceIds.Ai, 10, Ct);
        Assert.Equal([SyncRunStatus.Error, SyncRunStatus.Ok], recent.Select(r => r.Status));
        Assert.Equal(CollectorErrorKind.Network, recent[0].ErrorKind);
        Assert.Equal("The network is down.", recent[0].Message);
        Assert.Single(await host.SyncRuns.GetRecentAsync(SourceIds.Ai, 1, Ct));
    }

    [Fact]
    public async Task A_run_recorded_twice_is_one_run()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var run = new SyncRun(SourceIds.Ai, TestHost.Now, TestHost.Now.AddSeconds(1), SyncRunStatus.Ok, null, null, 1);

        await host.SyncRuns.RecordAsync(run, Ct);
        await host.SyncRuns.RecordAsync(run, Ct);

        Assert.Single(await host.SyncRuns.GetRecentAsync(SourceIds.Ai, 10, Ct));
    }
}

public class DataKeyDatabaseTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_database_gets_a_key_in_the_vault_and_a_mark_in_meta()
    {
        await using TestHost host = new(mongo);

        await host.Initializer.InitializeAsync(Ct);

        string key = host.Secrets.Get(SecretKey.DataKey)!.Reveal();
        Assert.Equal(32, Convert.FromBase64String(key).Length);
        Assert.Equal(DataKeyManager.Fingerprint(Convert.FromBase64String(key)), await host.Meta.GetFingerprintAsync(Ct));
    }

    [Fact]
    public async Task Initializing_again_changes_nothing()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        string key = host.Secrets.Get(SecretKey.DataKey)!.Reveal();
        string? mark = await host.Meta.GetFingerprintAsync(Ct);

        await host.Initializer.InitializeAsync(Ct);

        Assert.Equal(key, host.Secrets.Get(SecretKey.DataKey)!.Reveal());
        Assert.Equal(mark, await host.Meta.GetFingerprintAsync(Ct));
    }

    [Fact]
    public async Task A_database_with_a_mark_refuses_to_start_without_the_key_and_does_not_make_a_new_one()
    {
        await using TestHost first = await new TestHost(mongo).InitializedAsync();
        string? mark = await first.Meta.GetFingerprintAsync(Ct);

        // Same database, empty vault: as if the credential vault was lost.
        await using TestHost lost = new(mongo, first.Settings.Current);
        await Assert.ThrowsAsync<DataKeyException>(() => lost.Initializer.InitializeAsync(Ct));

        Assert.Null(lost.Secrets.Get(SecretKey.DataKey));
        Assert.Equal(mark, await first.Meta.GetFingerprintAsync(Ct));
    }

    [Fact]
    public async Task A_database_with_a_mark_refuses_a_different_key()
    {
        await using TestHost first = await new TestHost(mongo).InitializedAsync();
        var otherVault = new InMemorySecretVault();
        otherVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), Convert.ToBase64String(new byte[32]));

        await using TestHost wrongKey = new(mongo, first.Settings.Current, otherVault);

        await Assert.ThrowsAsync<DataKeyException>(() => wrongKey.Initializer.InitializeAsync(Ct));
        Assert.Equal(Convert.ToBase64String(new byte[32]), wrongKey.Secrets.Get(SecretKey.DataKey)!.Reveal());
    }

    [Fact]
    public async Task The_mark_is_per_database()
    {
        await using TestHost one = await new TestHost(mongo).InitializedAsync();
        await using TestHost two = new(mongo);

        await two.Initializer.InitializeAsync(Ct);

        Assert.NotEqual(one.DatabaseName, two.DatabaseName);
        Assert.NotEqual(
            one.Secrets.Get(SecretKey.DataKey)!.Reveal(),
            two.Secrets.Get(SecretKey.DataKey)!.Reveal());
    }

    [Fact]
    public async Task The_mark_is_set_once()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        string? mark = await host.Meta.GetFingerprintAsync(Ct);

        string stored = await host.Meta.SetFingerprintIfAbsentAsync("ffffffffffffffff", Ct);

        Assert.Equal(mark, stored);
        Assert.Equal(mark, await host.Meta.GetFingerprintAsync(Ct));
    }
}

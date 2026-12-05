using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data.Tests;

public class RepositoryTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FinanceTransactionData Transaction(string id, string description = "COMPRA MERCADO EXEMPLO", decimal amount = 10m) => new()
    {
        ProviderId = id,
        AccountId = "acc-1",
        Date = "2026-03-10",
        Amount = amount,
        Direction = FinanceTransactionDirection.Out,
        Description = description,
        Merchant = "Mercado Exemplo",
        Category = "Alimentação",
        Status = FinanceTransactionStatus.Posted,
    };

    [Fact]
    public async Task Upsert_inserts_then_updates_by_the_unique_key()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        FinanceAccountDocument account = new() { ProviderId = "a1", Name = "Conta", Balance = 100m, UpdatedAt = TestHost.Now };

        Assert.Equal(2, await host.Accounts.UpsertAsync([account, account with { ProviderId = "a2" }], Ct));
        Assert.Equal(1, await host.Accounts.UpsertAsync([account with { Balance = 250.75m, Name = "Conta renomeada" }], Ct));

        IReadOnlyList<FinanceAccountDocument> all = await host.Accounts.GetAllAsync(Ct);
        Assert.Equal(2, all.Count);
        FinanceAccountDocument updated = all.Single(a => a.ProviderId == "a1");
        Assert.Equal(250.75m, updated.Balance);
        Assert.Equal("Conta renomeada", updated.Name);
    }

    [Fact]
    public async Task An_empty_batch_writes_nothing()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        Assert.Equal(0, await host.Accounts.UpsertAsync([], Ct));
        Assert.Empty(await host.Accounts.GetAllAsync(Ct));
    }

    [Fact]
    public async Task A_large_batch_is_written_in_one_call()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        List<AiDailyDocument> days = Enumerable.Range(0, 500)
            .Select(i => new AiDailyDocument { Provider = "claude", Day = TestHost.Day(-i), TotalTokens = i }).ToList();

        Assert.Equal(500, await host.AiDaily.UpsertAsync(days, Ct));
        Assert.Equal(500, await host.AiDaily.UpsertAsync(days, Ct));

        Assert.Equal(500, (await host.AiDaily.GetRangeAsync(TestHost.Day(-499), TestHost.Day(0), Ct)).Count);
    }

    [Fact]
    public async Task Composite_keys_separate_providers_sites_and_days()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.AiDaily.UpsertAsync(
        [
            new AiDailyDocument { Provider = "claude", Day = "2026-03-20", TotalTokens = 1 },
            new AiDailyDocument { Provider = "codex", Day = "2026-03-20", TotalTokens = 2 },
            new AiDailyDocument { Provider = "claude", Day = "2026-03-19", TotalTokens = 3 },
        ], Ct);
        await host.AiDaily.UpsertAsync([new AiDailyDocument { Provider = "claude", Day = "2026-03-20", TotalTokens = 99 }], Ct);
        await host.SitesDaily.UpsertAsync(
        [
            new SitesDailyDocument { Site = "s1", Day = "2026-03-20", Visits = 1 },
            new SitesDailyDocument { Site = "s2", Day = "2026-03-20", Visits = 2 },
        ], Ct);
        await host.SitesDaily.UpsertAsync([new SitesDailyDocument { Site = "s1", Day = "2026-03-20", Visits = 50 }], Ct);

        IReadOnlyList<AiDailyDocument> ai = await host.AiDaily.GetRangeAsync("2026-03-19", "2026-03-20", Ct);
        Assert.Equal(3, ai.Count);
        Assert.Equal(99, ai.Single(d => d.Provider == "claude" && d.Day == "2026-03-20").TotalTokens);
        Assert.Equal("2026-03-19", ai[0].Day);
        IReadOnlyList<SitesDailyDocument> sites = await host.SitesDaily.GetRangeAsync("2026-03-20", "2026-03-20", Ct);
        Assert.Equal([50L, 2L], sites.OrderBy(s => s.Site).Select(s => s.Visits!.Value));
    }

    [Fact]
    public async Task The_unique_index_rejects_a_duplicate_inserted_behind_the_repositorys_back()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.FinanceDaily.UpsertAsync([new FinanceDailyDocument { Day = "2026-03-20", NetWorth = 1m }], Ct);

        await Assert.ThrowsAsync<MongoWriteException>(() =>
            host.Database.Collection<FinanceDailyDocument>(CollectionNames.FinanceDaily)
                .InsertOneAsync(new FinanceDailyDocument { Day = "2026-03-20", NetWorth = 2m }, cancellationToken: Ct));
    }

    [Fact]
    public async Task Checks_are_unique_per_site_and_instant_and_read_back_by_time()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        DateTimeOffset at = TestHost.Now;
        await host.SiteChecks.UpsertAsync(
        [
            new SiteCheckDocument { Site = "s1", At = at.AddHours(-3), IsUp = true, HttpStatus = 200, LatencyMs = 100, CertificateDaysLeft = 30 },
            new SiteCheckDocument { Site = "s1", At = at, IsUp = false, HttpStatus = 503 },
            new SiteCheckDocument { Site = "s2", At = at.AddHours(-1), IsUp = true },
        ], Ct);
        await host.SiteChecks.UpsertAsync([new SiteCheckDocument { Site = "s1", At = at, IsUp = true, HttpStatus = 200, LatencyMs = 90 }], Ct);

        IReadOnlyList<SiteCheckDocument> since = await host.SiteChecks.GetSinceAsync(at.AddHours(-2), Ct);

        Assert.Equal(["s2", "s1"], since.Select(c => c.Site));
        SiteCheckDocument latest = (await host.SiteChecks.GetLatestAsync("s1", Ct))!;
        Assert.True(latest.IsUp);
        Assert.Equal(90, latest.LatencyMs);
        Assert.Equal(at, latest.At);
        Assert.Null(await host.SiteChecks.GetLatestAsync("nobody", Ct));
    }

    [Fact]
    public async Task Transactions_are_stored_encrypted_and_read_back_in_plain_text()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        await host.Transactions.UpsertAsync([Transaction("t1", "COMPRA MERCADO EXEMPLO 1234")], Ct);

        BsonDocument raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.FinanceTransactions)
            .Find(FilterDefinition<BsonDocument>.Empty).SingleAsync(Ct);
        string rawText = raw.ToJson();
        Assert.DoesNotContain("MERCADO", rawText);
        Assert.DoesNotContain("Mercado", rawText);
        Assert.StartsWith("v1:", raw["descriptionCipher"].AsString);
        Assert.StartsWith("v1:", raw["merchantCipher"].AsString);
        Assert.Equal(BsonType.Decimal128, raw["amount"].BsonType);
        Assert.Equal("Out", raw["direction"].AsString);
        Assert.Equal("Posted", raw["status"].AsString);

        FinanceTransactionData read = Assert.Single(await host.Transactions.GetRangeAsync("2026-03-01", "2026-03-31", Ct));
        Assert.Equal("COMPRA MERCADO EXEMPLO 1234", read.Description);
        Assert.Equal("Mercado Exemplo", read.Merchant);
        Assert.Equal("Alimentação", read.Category);
        Assert.Equal(10m, read.Amount);
    }

    [Fact]
    public async Task A_transaction_without_merchant_has_no_merchant_field()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        await host.Transactions.UpsertAsync([Transaction("t1") with { Merchant = null }], Ct);

        BsonDocument raw = await host.Database.Database.GetCollection<BsonDocument>(CollectionNames.FinanceTransactions)
            .Find(FilterDefinition<BsonDocument>.Empty).SingleAsync(Ct);
        Assert.False(raw.Contains("merchantCipher"));
        Assert.Null((await host.Transactions.GetRangeAsync("2026-03-01", "2026-03-31", Ct))[0].Merchant);
    }

    [Fact]
    public async Task Upserting_the_same_transaction_replaces_it()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        await host.Transactions.UpsertAsync([Transaction("t1", "ONE", 10m)], Ct);
        await host.Transactions.UpsertAsync([Transaction("t1", "TWO", 12.34m)], Ct);

        FinanceTransactionData read = Assert.Single(await host.Transactions.GetRangeAsync("2026-03-01", "2026-03-31", Ct));
        Assert.Equal("TWO", read.Description);
        Assert.Equal(12.34m, read.Amount);
    }

    [Fact]
    public async Task Negative_amounts_are_rejected()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => host.Transactions.UpsertAsync([Transaction("t1", amount: -5m)], Ct));
    }

    [Fact]
    public async Task A_description_moved_to_the_merchant_field_cannot_be_decrypted()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync([Transaction("t1")], Ct);
        IMongoCollection<FinanceTransactionDocument> collection = host.Database.Collection<FinanceTransactionDocument>(CollectionNames.FinanceTransactions);
        FinanceTransactionDocument stored = await collection.Find(FilterDefinition<FinanceTransactionDocument>.Empty).SingleAsync(Ct);
        await collection.ReplaceOneAsync(
            Builders<FinanceTransactionDocument>.Filter.Eq(d => d.ProviderId, "t1"),
            stored with { MerchantCipher = stored.DescriptionCipher },
            cancellationToken: Ct);

        await Assert.ThrowsAnyAsync<Exception>(() => host.Transactions.GetRangeAsync("2026-03-01", "2026-03-31", Ct));
    }

    [Fact]
    public async Task Outflows_exclude_money_in_and_respect_the_range()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Transaction("out-in-range"),
            Transaction("in") with { Direction = FinanceTransactionDirection.In },
            Transaction("out-before") with { Date = "2026-02-28" },
            Transaction("out-after") with { Date = "2026-03-21" },
        ], Ct);

        IReadOnlyList<FinanceTransactionDocument> outflows = await host.Transactions.GetOutflowsAsync("2026-03-01", "2026-03-20", Ct);

        Assert.Equal(["out-in-range"], outflows.Select(t => t.ProviderId));
    }

    [Fact]
    public async Task Bills_return_only_unpaid_ones_inside_the_window_soonest_first()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Bills.UpsertAsync(
        [
            new FinanceBillDocument { ProviderId = "late", DueDate = "2026-04-10", Total = 1m, Status = FinanceBillStatus.Open },
            new FinanceBillDocument { ProviderId = "soon", DueDate = "2026-03-25", Total = 2m, Status = FinanceBillStatus.Closed },
            new FinanceBillDocument { ProviderId = "paid", DueDate = "2026-03-22", Total = 3m, Status = FinanceBillStatus.Paid },
            new FinanceBillDocument { ProviderId = "overdue", DueDate = "2026-03-21", Total = 4m, Status = FinanceBillStatus.Overdue },
            new FinanceBillDocument { ProviderId = "outside", DueDate = "2026-07-01", Total = 5m, Status = FinanceBillStatus.Open },
        ], Ct);

        IReadOnlyList<FinanceBillDocument> bills = await host.Bills.GetUnpaidDueBetweenAsync("2026-03-20", "2026-05-19", Ct);

        Assert.Equal(["overdue", "soon", "late"], bills.Select(b => b.ProviderId));
    }

    [Fact]
    public async Task The_latest_daily_snapshot_is_the_newest_on_or_before_the_day()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.FinanceDaily.UpsertAsync(
        [
            new FinanceDailyDocument { Day = "2026-03-10", NetWorth = 1m },
            new FinanceDailyDocument { Day = "2026-03-18", NetWorth = 2m },
            new FinanceDailyDocument { Day = "2026-03-25", NetWorth = 3m },
        ], Ct);

        Assert.Equal(2m, (await host.FinanceDaily.GetLatestAsync("2026-03-20", Ct))!.NetWorth);
        Assert.Null(await host.FinanceDaily.GetLatestAsync("2026-03-01", Ct));
    }

    [Fact]
    public async Task Investments_status_and_health_round_trip_with_optional_fields()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Investments.UpsertAsync([new FinanceInvestmentDocument { ProviderId = "i1", Name = "CDB Exemplo", Balance = 10.5m }], Ct);
        await host.AiStatus.UpsertAsync([new AiStatusDocument { Provider = "claude", FiveHourPercent = 42.5, CostPerMillionTokens = 3.4567m, UpdatedAt = TestHost.Now }], Ct);
        await host.HealthDaily.UpsertAsync([new HealthDailyDocument { Day = "2026-03-20", Steps = 100, WeightKg = 70.5 }], Ct);

        Assert.Equal(10.5m, (await host.Investments.GetAllAsync(Ct)).Single().Balance);
        AiStatusDocument status = (await host.AiStatus.GetAllAsync(Ct)).Single();
        Assert.Equal(42.5, status.FiveHourPercent);
        Assert.Equal(3.4567m, status.CostPerMillionTokens);
        Assert.Null(status.WeeklyPercent);
        HealthDailyDocument health = (await host.HealthDaily.GetRangeAsync("2026-03-20", "2026-03-20", Ct)).Single();
        Assert.Equal(100, health.Steps);
        Assert.Null(health.RestingHeartRate);
    }
}

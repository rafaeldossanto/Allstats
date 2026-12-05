using Allstats.Core.Collection;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using MongoDB.Bson;

namespace Allstats.Mcp.Tests.Support;

/// <summary>Fictitious data written through the repositories, like the collectors do. Values are invented.</summary>
internal static class Seed
{
    public const string Description = "Padaria da Ana";
    public const string Merchant = "Ana Pães LTDA";
    public const double RestingHeartRate = 57.5;
    public const string SleepPointMarker = "sono-ficticio-marcador";
    public const string ActivityName = "Corrida no parque de exemplo";

    public static async Task AllAsync(McpHost host)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        await host.Repo<IFinanceAccountRepository>().UpsertAsync(
        [
            new FinanceAccountDocument { ProviderId = "acc-1", ItemId = "item-1", Institution = "Banco Exemplo", Name = "Conta corrente", Kind = FinanceAccountKind.Checking, Balance = 1500.25m, UpdatedAt = McpHost.Now },
            new FinanceAccountDocument { ProviderId = "acc-2", ItemId = "item-1", Institution = "Banco Exemplo", Name = "Cartão", Kind = FinanceAccountKind.CreditCard, Balance = 320m, CreditLimit = 5000m, AvailableCredit = 4680m, UpdatedAt = McpHost.Now },
        ], ct);

        var transactions = new List<FinanceTransactionData>();
        for (int i = 0; i < 5; i++)
        {
            transactions.Add(new FinanceTransactionData
            {
                ProviderId = $"tx-{i}",
                AccountId = i % 2 == 0 ? "acc-1" : "acc-2",
                Date = DayKey.AddDays("2026-03-20", -i),
                Amount = 10m + i,
                Direction = FinanceTransactionDirection.Out,
                Description = Description,
                Merchant = Merchant,
                Category = "Alimentação",
                Status = FinanceTransactionStatus.Posted,
            });
        }

        await host.Repo<IFinanceTransactionRepository>().UpsertAsync(transactions, ct);
        await host.Repo<IFinanceBillRepository>().UpsertAsync(
            [new FinanceBillDocument { ProviderId = "bill-1", AccountId = "acc-2", DueDate = "2026-03-25", ClosingDate = "2026-03-18", Total = 320m, Status = FinanceBillStatus.Closed }], ct);
        await host.Repo<IFinanceInvestmentRepository>().UpsertAsync(
            [new FinanceInvestmentDocument { ProviderId = "inv-1", ItemId = "item-1", Name = "Tesouro Exemplo", Type = "FIXED_INCOME", Balance = 9000m }], ct);
        await host.Repo<IFinanceDailyRepository>().UpsertAsync(
        [
            new FinanceDailyDocument { Day = "2026-03-19", TotalBalance = 1400m, Invested = 9000m, CardDebt = 300m, NetWorth = 10100m },
            new FinanceDailyDocument { Day = "2026-03-20", TotalBalance = 1500.25m, Invested = 9000m, CardDebt = 320m, NetWorth = 10180.25m },
        ], ct);

        await host.Repo<IAiDailyRepository>().UpsertAsync(
        [
            new AiDailyDocument { Provider = "claude", Day = "2026-03-20", InputTokens = 100, OutputTokens = 50, TotalTokens = 150 },
            new AiDailyDocument { Provider = "codex", Day = "2026-03-20", InputTokens = 10, OutputTokens = 5, TotalTokens = 15 },
        ], ct);
        await host.Repo<IAiStatusRepository>().UpsertAsync(
            [new AiStatusDocument { Provider = "claude", FiveHourPercent = 42, WeeklyPercent = 10, SubscriptionName = "Plano Exemplo", UpdatedAt = McpHost.Now }], ct);

        await host.Repo<ISitesDailyRepository>().UpsertAsync(
        [
            new SitesDailyDocument { Site = "exemplo", Day = "2026-03-20", Visits = 12, PageViews = 30 },
            new SitesDailyDocument { Site = "outro", Day = "2026-03-20", Visits = 3 },
        ], ct);
        await host.Repo<ISitesCheckRepository>().UpsertAsync(
        [
            new SiteCheckDocument { Site = "exemplo", At = McpHost.Now.AddMinutes(-5), IsUp = true, HttpStatus = 200, LatencyMs = 120, CertificateDaysLeft = 40 },
            new SiteCheckDocument { Site = "exemplo", At = McpHost.Now.AddHours(-30), IsUp = false, HttpStatus = 503 },
        ], ct);

        await host.Repo<IHealthDailyRepository>().UpsertAsync(
            [new HealthDailyDocument { Day = "2026-03-20", Steps = 8000, RestingHeartRate = 57, HeartRateVariabilityMs = RestingHeartRate, SleepMinutes = 420 }], ct);
        await host.Repo<IHealthRollupRepository>().UpsertAsync(
            [new HealthRollupDocument { DataType = "heart-rate", Day = "2026-03-20", Values = new BsonDocument { { "beatsPerMinuteAvg", 64.5 } } }], ct);
        await host.Repo<IHealthIntradayRepository>().UpsertAsync(
        [
            new HealthIntradayDocument
            {
                DataType = "heart-rate",
                Day = "2026-03-20",
                Windows = [new HealthIntradayWindow { Start = McpHost.Now.AddHours(-2), End = McpHost.Now.AddHours(-2).AddMinutes(5), Values = new BsonDocument { { "beatsPerMinuteAvg", 71 } } }],
            },
        ], ct);
        await host.Repo<IHealthPointRepository>().UpsertAsync(
            [new HealthPointsData("sleep", "2026-03-20", [$$"""{"note":"{{SleepPointMarker}}","minutes":420}"""])], ct);

        await host.Repo<IStravaActivityRepository>().UpsertSummariesAsync(
        [
            new StravaActivityData(9001, "2026-03-19", McpHost.Now.AddDays(-1), "Run", ActivityName, """{"id":9001,"map":{"summary_polyline":"abc"}}""")
            {
                DistanceMeters = 5000,
                MovingSeconds = 1500,
                AverageHeartRate = 150,
            },
        ], ct);
        await host.Repo<IStravaActivityRepository>().SaveDetailAsync(
            new StravaActivityDetailData(
                9001,
                """{"id":9001,"device_name":"Relógio Exemplo","start_latlng":[-23.5,-46.6],"map":{"polyline":"xyz"},"laps":[{"name":"Lap 1","start_latlng":[1,2],"distance":5000}],"athlete":{"id":1}}""",
                350,
                [new StravaBestEffortDocument { Name = "1k", DistanceMeters = 1000, ElapsedSeconds = 290 }]),
            ct);
        await host.Repo<IStravaStreamsRepository>().UpsertAsync(
            new StravaStreamsData(9001, ["heartrate", "latlng"], 3, """{"heartrate":{"data":[140,150,160]},"latlng":{"data":[[-23.5,-46.6],[-23.6,-46.7],[-23.7,-46.8]]}}"""),
            ct);
        await host.Repo<IStravaAthleteRepository>().SaveAsync(
            new StravaAthleteData(McpHost.Now, """{"id":1,"firstname":"Ana","city":"Cidade Exemplo","shoes":[{"id":"g1","name":"Tênis Exemplo"}]}""", """{"all_run_totals":{"count":10}}""", null),
            ct);

        await host.Repo<ISyncRunStore>().RecordAsync(
            new SyncRun(SourceIds.Finance, McpHost.Now.AddHours(-1), McpHost.Now.AddHours(-1).AddSeconds(3), SyncRunStatus.Ok, null, null, 7), ct);
        await host.Repo<ISyncRunStore>().RecordAsync(
            new SyncRun(SourceIds.Health, McpHost.Now.AddMinutes(-10), McpHost.Now.AddMinutes(-9), SyncRunStatus.Error, CollectorErrorKind.RateLimited, "Limite do provedor.", 0), ct);
    }
}

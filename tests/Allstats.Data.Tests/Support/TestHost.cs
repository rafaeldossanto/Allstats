using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Data.Demo;
using Allstats.Data.Overview;
using Allstats.Data.Repositories;
using Microsoft.Extensions.Time.Testing;
using MongoDB.Driver;

namespace Allstats.Data.Tests.Support;

internal sealed class FakeEnvironment : IEnvironmentVariables
{
    public string? Get(string name) => null;
}

internal sealed class FakeSettingsStore : ISettingsStore
{
    public FakeSettingsStore(AllstatsSettings settings) => Current = settings;

    public AllstatsSettings Current { get; set; }

    public event EventHandler<AllstatsSettings>? Changed;

    public Task SaveAsync(AllstatsSettings settings, CancellationToken cancellationToken = default)
    {
        Current = settings;
        Changed?.Invoke(this, settings);
        return Task.CompletedTask;
    }

    public void Reload() => Changed?.Invoke(this, Current);
}

/// <summary>
/// The Data layer wired by hand over a fresh database of the shared container, with a fake clock fixed at
/// 2026-03-20 12:00 UTC (local time zone UTC). Drops its database when disposed.
/// </summary>
internal sealed class TestHost : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly MongoClient _client;

    public TestHost(MongoFixture mongo, AllstatsSettings? settings = null, InMemorySecretVault? vault = null, DateTimeOffset? now = null)
    {
        Time = new FakeTimeProvider(now ?? Now);
        Vault = vault ?? new InMemorySecretVault();
        Secrets = new SecretStore(Vault, new FakeEnvironment());
        Secrets.Set(SecretKey.MongoConnectionString, mongo.ConnectionString);
        Settings = new FakeSettingsStore(settings ?? new AllstatsSettings { DatabaseName = "t_" + Guid.NewGuid().ToString("N")[..16] });
        _client = new MongoClient(mongo.ConnectionString);

        Database = new AllstatsDatabase(Secrets, Settings);
        Meta = new MetaRepository(Database, Time);
        DataKey = new DataKeyManager(Secrets, Meta);
        Initializer = new DatabaseInitializer(Database, DataKey);
        Accounts = new FinanceAccountRepository(Database);
        Transactions = new FinanceTransactionRepository(Database, DataKey);
        Bills = new FinanceBillRepository(Database);
        Investments = new FinanceInvestmentRepository(Database);
        FinanceDaily = new FinanceDailyRepository(Database);
        AiDaily = new AiDailyRepository(Database);
        AiStatus = new AiStatusRepository(Database);
        SitesDaily = new SitesDailyRepository(Database);
        SiteChecks = new SitesCheckRepository(Database);
        HealthDaily = new HealthDailyRepository(Database);
        SyncRuns = new SyncRunRepository(Database);
        StravaActivities = new StravaActivityRepository(Database, DataKey);
        StravaStreams = new StravaStreamsRepository(Database, DataKey);
        StravaAthlete = new StravaAthleteRepository(Database, DataKey);
        HealthPoints = new HealthPointRepository(Database, DataKey);
        Seeder = new DemoDataSeeder(Settings, Initializer, Time, Accounts, Transactions, Bills, Investments, FinanceDaily, AiDaily, AiStatus, SitesDaily, SiteChecks, HealthDaily, SyncRuns, StravaActivities, StravaAthlete);
        FinanceQuery = new FinanceOverviewQuery(FinanceDaily, Transactions, Bills, Accounts, SyncRuns, Time);
        AiQuery = new AiOverviewQuery(AiDaily, AiStatus, SyncRuns, Time);
        SitesQuery = new SitesOverviewQuery(SitesDaily, SiteChecks, SyncRuns, Settings, Time);
        HealthQuery = new HealthOverviewQuery(HealthDaily, StravaActivities, StravaAthlete, HealthPoints, SyncRuns, Time);
    }

    public FakeTimeProvider Time { get; }

    public InMemorySecretVault Vault { get; }

    public SecretStore Secrets { get; }

    public FakeSettingsStore Settings { get; }

    public AllstatsDatabase Database { get; }

    public MetaRepository Meta { get; }

    public DataKeyManager DataKey { get; }

    public DatabaseInitializer Initializer { get; }

    public FinanceAccountRepository Accounts { get; }

    public FinanceTransactionRepository Transactions { get; }

    public FinanceBillRepository Bills { get; }

    public FinanceInvestmentRepository Investments { get; }

    public FinanceDailyRepository FinanceDaily { get; }

    public AiDailyRepository AiDaily { get; }

    public AiStatusRepository AiStatus { get; }

    public SitesDailyRepository SitesDaily { get; }

    public SitesCheckRepository SiteChecks { get; }

    public HealthDailyRepository HealthDaily { get; }

    public SyncRunRepository SyncRuns { get; }

    public StravaActivityRepository StravaActivities { get; }

    public StravaStreamsRepository StravaStreams { get; }

    public StravaAthleteRepository StravaAthlete { get; }

    public HealthPointRepository HealthPoints { get; }

    public DemoDataSeeder Seeder { get; }

    public FinanceOverviewQuery FinanceQuery { get; }

    public AiOverviewQuery AiQuery { get; }

    public SitesOverviewQuery SitesQuery { get; }

    public HealthOverviewQuery HealthQuery { get; }

    public string DatabaseName => Settings.Current.EffectiveDatabaseName;

    /// <summary>A day relative to the fixed "today" (2026-03-20).</summary>
    public static string Day(int offset) => DayKey.AddDays("2026-03-20", offset);

    public async Task<TestHost> InitializedAsync()
    {
        await Initializer.InitializeAsync(TestContext.Current.CancellationToken);
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DropDatabaseAsync(DatabaseName);
    }
}

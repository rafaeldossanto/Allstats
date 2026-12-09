using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Allstats.Data;
using Allstats.Data.Repositories;
using Allstats.Worker.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Worker.Tests;

public sealed class WorkerHostTests(MongoFixture mongo) : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly TempFolder _folder = new();
    private readonly string _database = "w_" + Guid.NewGuid().ToString("N")[..16];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        new MongoClient(mongo.ConnectionString).DropDatabase(_database);
        _folder.Dispose();
    }

    [Fact]
    public void Registers_every_source_but_ai()
    {
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(), dataKey: null)).Build();

        CollectorScheduler scheduler = host.Services.GetRequiredService<CollectorScheduler>();

        Assert.Equal(
            new[] { SourceIds.Finance, SourceIds.Health, SourceIds.Strava, SourceIds.SitesAnalytics, SourceIds.SitesUptime }.Order(StringComparer.Ordinal),
            scheduler.GetStatuses().Select(s => s.SourceId).Order(StringComparer.Ordinal));
        Assert.StartsWith(WorkerApp.HolderRole + ":", scheduler.Holder, StringComparison.Ordinal);
        Assert.IsType<UnsupportedSecretVault>(host.Services.GetRequiredService<ISecretVault>());
    }

    [Fact]
    public async Task Collects_with_its_holder_writes_the_heartbeat_and_releases_the_lease()
    {
        string dataKey = await CreateAppDatabaseAsync();
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(), dataKey)).Build();

        await host.StartAsync(Ct);
        SyncRun run = await WaitForRunAsync(host, SourceIds.SitesUptime);
        await host.StopAsync(Ct);

        Assert.Equal(SyncRunStatus.NotConfigured, run.Status);
        Assert.StartsWith("worker:", run.Holder, StringComparison.Ordinal);
        Assert.True(Heartbeat.IsFresh(host.Services.GetRequiredService<AllstatsPaths>(), DateTime.UtcNow));
        Assert.Equal(0, host.Services.GetRequiredService<WorkerExit>().Code);
        long leases = await Db().GetCollection<BsonDocument>(CollectionNames.CollectorLeases).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: Ct);
        Assert.Equal(0, leases);
    }

    [Fact]
    public async Task Refuses_a_database_without_the_app_mark_and_creates_nothing()
    {
        string key = Convert.ToBase64String(new byte[32]);
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(), key)).Build();

        await RunUntilStoppedAsync(host);

        Assert.Equal(1, host.Services.GetRequiredService<WorkerExit>().Code);
        Assert.Equal(0, await Db().GetCollection<BsonDocument>(CollectionNames.Meta).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: Ct));
        Assert.False(File.Exists(_folder.File(Heartbeat.FileName)));
    }

    [Fact]
    public async Task Refuses_a_different_data_key()
    {
        await CreateAppDatabaseAsync();
        string other = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(), other)).Build();

        await RunUntilStoppedAsync(host);

        Assert.Equal(1, host.Services.GetRequiredService<WorkerExit>().Code);
    }

    [Fact]
    public async Task Refuses_demonstration_mode()
    {
        string dataKey = await CreateAppDatabaseAsync();
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(demo: true), dataKey)).Build();

        await RunUntilStoppedAsync(host);

        Assert.Equal(1, host.Services.GetRequiredService<WorkerExit>().Code);
    }

    [Fact]
    public async Task Skips_a_source_another_process_is_collecting()
    {
        string dataKey = await CreateAppDatabaseAsync();
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(), dataKey)).Build();
        var leases = host.Services.GetRequiredService<ICollectorLeaseStore>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.True(await leases.TryAcquireAsync(SourceIds.SitesUptime, "app:other", now, now.AddHours(1), Ct));

        await host.StartAsync(Ct);
        await WaitUntilAsync(() => File.Exists(_folder.File(Heartbeat.FileName)));
        await Task.Delay(500, Ct);
        await host.StopAsync(Ct);

        IReadOnlyList<SyncRun> runs = await host.Services.GetRequiredService<ISyncRunStore>().GetRecentAsync(SourceIds.SitesUptime, 5, Ct);
        Assert.Empty(runs);
    }

    [Fact]
    public async Task Handles_the_sign_out_requests_and_records_what_it_found()
    {
        string dataKey = await CreateAppDatabaseAsync();
        using IHost host = WorkerApp.CreateBuilder([], Environment(WriteSettings(), dataKey)).Build();
        ISignOutRequestStore requests = host.Services.GetRequiredService<ISignOutRequestStore>();
        string id = await requests.RequestAsync(SourceIds.Health, DateTimeOffset.UtcNow, Ct);

        await host.StartAsync(Ct);
        SignOutRequest? done = null;
        await WaitUntilAsync(async () => (done = await requests.GetAsync(id, Ct)) is { Outcome: not SignOutOutcome.Pending });
        await host.StopAsync(Ct);

        Assert.Equal(SignOutOutcome.NothingStored, done!.Outcome); // this worker's vault holds no Google login
        long leases = await Db().GetCollection<BsonDocument>(CollectionNames.CollectorLeases).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: Ct);
        Assert.Equal(0, leases);
    }

    [Fact]
    public void The_settings_path_is_required()
    {
        var environment = new FakeEnvironment().Set("ALLSTATS_DATA_DIR", _folder.Path);
        Assert.Throws<AllstatsConfigurationException>(() => WorkerConfig.FromEnvironment(environment));
        Assert.Throws<AllstatsConfigurationException>(() => WorkerConfig.FromEnvironment(environment.Set(WorkerConfig.SettingsPathVariable, _folder.File("missing.json"))));
    }

    private IMongoDatabase Db() => new MongoClient(mongo.ConnectionString).GetDatabase(_database);

    // The database the app would have created: indexes and the data key mark. Returns the key, as the owner would copy it.
    private async Task<string> CreateAppDatabaseAsync()
    {
        var vault = new InMemorySecretVault();
        var secrets = new SecretStore(vault, new FakeEnvironment().Set("ALLSTATS_MONGO_URI", mongo.ConnectionString));
        var settings = new ReadOnlySettingsStore(WriteSettings());
        var database = new AllstatsDatabase(secrets, settings);
        var initializer = new DatabaseInitializer(database, new DataKeyManager(secrets, new MetaRepository(database, TimeProvider.System)));
        await initializer.InitializeAsync(Ct);
        return vault.Read("DataKey")!;
    }

    private string WriteSettings(bool demo = false)
    {
        // Only the uptime probe runs, with no site (it records "not configured"): nothing leaves the machine.
        var sources = SourceIds.All.ToDictionary(id => id, id => new { enabled = id == SourceIds.SitesUptime });
        string path = _folder.File("settings.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { databaseName = _database, demoMode = demo, sources }));
        return path;
    }

    private FakeEnvironment Environment(string settingsPath, string? dataKey)
    {
        FakeEnvironment environment = new FakeEnvironment()
            .Set("ALLSTATS_MONGO_URI", mongo.ConnectionString)
            .Set(WorkerConfig.SettingsPathVariable, settingsPath)
            .Set(AllstatsPaths.DataDirectoryVariable, _folder.Path)
            .Set(AllstatsPaths.SettingsDirectoryVariable, _folder.Path);
        return dataKey is null ? environment : environment.Set("ALLSTATS_DATA_KEY", dataKey);
    }

    private static async Task RunUntilStoppedAsync(IHost host)
    {
        var stopped = new TaskCompletionSource();
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() => stopped.TrySetResult());
        await host.StartAsync(Ct);
        await stopped.Task.WaitAsync(Wait, Ct);
        await host.StopAsync(Ct);
    }

    private static async Task<SyncRun> WaitForRunAsync(IHost host, string source)
    {
        ISyncRunStore runs = host.Services.GetRequiredService<ISyncRunStore>();
        SyncRun? found = null;
        await WaitUntilAsync(async () => (found = (await runs.GetRecentAsync(source, 1, Ct)).FirstOrDefault()) is not null);
        return found!;
    }

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        DateTime deadline = DateTime.UtcNow + Wait;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition never held.");
            }

            await Task.Delay(50, Ct);
        }
    }
}

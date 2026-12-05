using Allstats.Core.Collection;
using Allstats.Core.Security;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;

namespace Allstats.Data.Tests;

public sealed class CollectorLeaseTests(MongoFixture mongo)
{
    private static readonly DateTimeOffset T0 = TestHost.Now;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_free_lease_is_taken_and_a_second_holder_is_refused_until_it_expires()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var leases = new CollectorLeaseRepository(host.Database);

        Assert.True(await leases.TryAcquireAsync(SourceIds.Finance, "worker:a", T0, T0.AddMinutes(10), Ct));
        Assert.False(await leases.TryAcquireAsync(SourceIds.Finance, "app:b", T0.AddMinutes(5), T0.AddMinutes(15), Ct));
        Assert.True(await leases.TryAcquireAsync(SourceIds.Finance, "app:b", T0.AddMinutes(10), T0.AddMinutes(20), Ct));
        Assert.False(await leases.TryAcquireAsync(SourceIds.Finance, "worker:a", T0.AddMinutes(11), T0.AddMinutes(21), Ct));
    }

    [Fact]
    public async Task The_holder_renews_and_sources_are_independent()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var leases = new CollectorLeaseRepository(host.Database);

        Assert.True(await leases.TryAcquireAsync(SourceIds.Strava, "worker:a", T0, T0.AddMinutes(10), Ct));
        Assert.True(await leases.TryAcquireAsync(SourceIds.Strava, "worker:a", T0.AddMinutes(3), T0.AddMinutes(13), Ct));
        Assert.False(await leases.TryAcquireAsync(SourceIds.Strava, "app:b", T0.AddMinutes(11), T0.AddMinutes(21), Ct));
        Assert.True(await leases.TryAcquireAsync(SourceIds.Health, "app:b", T0, T0.AddMinutes(10), Ct));
    }

    [Fact]
    public async Task Only_the_holder_releases()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var leases = new CollectorLeaseRepository(host.Database);
        Assert.True(await leases.TryAcquireAsync(SourceIds.Finance, "worker:a", T0, T0.AddMinutes(10), Ct));

        await leases.ReleaseAsync(SourceIds.Finance, "app:b", Ct);
        Assert.False(await leases.TryAcquireAsync(SourceIds.Finance, "app:b", T0, T0.AddMinutes(10), Ct));

        await leases.ReleaseAsync(SourceIds.Finance, "worker:a", Ct);
        Assert.True(await leases.TryAcquireAsync(SourceIds.Finance, "app:b", T0, T0.AddMinutes(10), Ct));
    }

    [Fact]
    public async Task Concurrent_takers_get_exactly_one_lease()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        var leases = new CollectorLeaseRepository(host.Database);

        bool[] results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(i => leases.TryAcquireAsync(SourceIds.SitesUptime, $"holder:{i}", T0, T0.AddMinutes(10), Ct)));

        Assert.Equal(1, results.Count(r => r));
    }

    [Fact]
    public async Task Sync_runs_keep_the_holder()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Finance, T0, T0.AddSeconds(5), SyncRunStatus.Ok, null, null, 3, "worker:abc"), Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Finance, T0.AddHours(1), T0.AddHours(1).AddSeconds(5), SyncRunStatus.Ok, null, null, 3), Ct);

        IReadOnlyList<SyncRun> runs = await host.SyncRuns.GetRecentAsync(SourceIds.Finance, 5, Ct);

        Assert.Null(runs[0].Holder);
        Assert.Equal("worker:abc", runs[1].Holder);
    }

    [Fact]
    public async Task Initializing_an_existing_database_never_creates_a_key()
    {
        await using TestHost host = new(mongo);

        await Assert.ThrowsAsync<DataKeyException>(() => host.Initializer.InitializeExistingAsync(Ct));
        Assert.Null(await host.Meta.GetFingerprintAsync(Ct));
        Assert.False(host.Secrets.IsConfigured(Allstats.Core.Config.SecretKey.DataKey));
    }

    [Fact]
    public async Task Initializing_an_existing_database_loads_the_matching_key()
    {
        await using TestHost writer = await new TestHost(mongo).InitializedAsync();
        await using TestHost server = new(mongo, writer.Settings.Current, writer.Vault);

        await server.Initializer.InitializeExistingAsync(Ct);

        string sealedText = writer.DataKey.Protect("Ana", "test.field");
        Assert.Equal("Ana", server.DataKey.Unprotect(sealedText, "test.field"));
    }
}

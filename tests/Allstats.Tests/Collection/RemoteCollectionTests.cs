using Allstats.App.Infrastructure;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Collection;

public sealed class RemoteCollectionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    private static SyncRun Run(string source, int minutes, SyncRunStatus status, CollectorErrorKind? kind = null, string? message = null) =>
        new(source, T0.AddMinutes(minutes), T0.AddMinutes(minutes).AddSeconds(3), status, kind, message, 1, "worker:abc");

    [Fact]
    public void A_source_without_runs_is_idle()
    {
        SourceStatus status = RemoteSourceStatus.From(SourceIds.Finance, [], null);

        Assert.Equal(SourceState.Idle, status.State);
        Assert.Null(status.LastSuccessAt);
    }

    [Fact]
    public void The_last_run_decides_the_state_and_failures_are_counted_until_a_success()
    {
        SyncRun[] recent =
        [
            Run(SourceIds.Finance, 30, SyncRunStatus.Error, CollectorErrorKind.RateLimited, "Limite da Pluggy."),
            Run(SourceIds.Finance, 20, SyncRunStatus.Error, CollectorErrorKind.Network, "Sem rede."),
            Run(SourceIds.Finance, 10, SyncRunStatus.Ok),
            Run(SourceIds.Finance, 0, SyncRunStatus.Error, CollectorErrorKind.Network, "Sem rede."),
        ];

        SourceStatus status = RemoteSourceStatus.From(SourceIds.Finance, recent, T0.AddMinutes(10).AddSeconds(3));

        Assert.Equal(SourceState.Error, status.State);
        Assert.Equal(2, status.ConsecutiveFailures);
        Assert.Equal(CollectorErrorKind.RateLimited, status.LastErrorKind);
        Assert.Equal("Limite da Pluggy.", status.LastMessage);
        Assert.Equal(T0.AddMinutes(10).AddSeconds(3), status.LastSuccessAt);
    }

    [Fact]
    public void Ok_and_not_configured_carry_no_failure()
    {
        SourceStatus ok = RemoteSourceStatus.From(SourceIds.Health, [Run(SourceIds.Health, 5, SyncRunStatus.Ok)], null);
        SourceStatus waiting = RemoteSourceStatus.From(SourceIds.Strava, [Run(SourceIds.Strava, 5, SyncRunStatus.NotConfigured, CollectorErrorKind.NotConfigured, "Entre no Strava.")], null);

        Assert.Equal(SourceState.Ok, ok.State);
        Assert.Equal(T0.AddMinutes(5).AddSeconds(3), ok.LastSuccessAt);
        Assert.Equal(SourceState.NotConfigured, waiting.State);
        Assert.Equal(0, waiting.ConsecutiveFailures);
    }

    [Fact]
    public void Local_is_the_default_and_the_mode_is_stored_as_text()
    {
        Assert.Equal(CollectionMode.Local, new AllstatsSettings().Collection.Mode);
        Assert.True(new AllstatsSettings().Collection.RunsInApp(SourceIds.Finance));

        var remote = new CollectionSettings { Mode = CollectionMode.Remote };
        Assert.True(remote.RunsInApp(SourceIds.Ai));
        Assert.False(remote.RunsInApp(SourceIds.Finance));
        Assert.False(remote.RunsInApp(SourceIds.Strava));

        string json = System.Text.Json.JsonSerializer.Serialize(new AllstatsSettings { Collection = remote }, JsonSettingsStore.JsonOptions);
        Assert.Contains("\"mode\": \"Remote\"", json, StringComparison.Ordinal);
        Assert.Equal(CollectionMode.Remote, System.Text.Json.JsonSerializer.Deserialize<AllstatsSettings>(json, JsonSettingsStore.JsonOptions)!.Collection.Mode);
    }

    [Fact]
    public async Task In_remote_mode_the_app_shows_the_status_the_worker_recorded()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var settings = new FakeSettingsStore(new AllstatsSettings { Collection = new CollectionSettings { Mode = CollectionMode.Remote } });
        var runs = new FakeSyncRunStore();
        await runs.RecordAsync(Run(SourceIds.Finance, 0, SyncRunStatus.Ok), ct);
        runs.LastSuccess[SourceIds.Finance] = T0.AddSeconds(3);
        await runs.RecordAsync(Run(SourceIds.Strava, 0, SyncRunStatus.Error, CollectorErrorKind.Unauthorized, "Entre no Strava de novo."), ct);
        await using var control = CreateControl(settings, runs, SourceIds.Ai, SourceIds.Finance, SourceIds.Strava);
        var raised = new List<SourceStatus>();
        control.StatusChanged += (_, s) => { lock (raised) { raised.Add(s); } };

        await control.PollAsync(ct);

        IReadOnlyList<SourceStatus> statuses = control.GetStatuses();
        Assert.Equal(SourceState.Ok, statuses.Single(s => s.SourceId == SourceIds.Finance).State);
        Assert.Equal(T0.AddSeconds(3), statuses.Single(s => s.SourceId == SourceIds.Finance).LastSuccessAt);
        Assert.Equal(CollectorErrorKind.Unauthorized, statuses.Single(s => s.SourceId == SourceIds.Strava).LastErrorKind);
        Assert.NotEqual(SourceState.Disabled, statuses.Single(s => s.SourceId == SourceIds.Ai).State);
        lock (raised)
        {
            Assert.Contains(raised, s => s.SourceId == SourceIds.Finance && s.State == SourceState.Ok);
        }

        // Nothing new: polling again raises nothing.
        lock (raised)
        {
            raised.Clear();
        }

        await control.PollAsync(ct);
        lock (raised)
        {
            Assert.Empty(raised);
        }
    }

    [Fact]
    public async Task In_local_mode_the_remote_status_is_not_read()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var runs = new FakeSyncRunStore();
        await runs.RecordAsync(Run(SourceIds.Finance, 0, SyncRunStatus.Error, CollectorErrorKind.Network, "Sem rede."), ct);
        await using var control = CreateControl(new FakeSettingsStore(), runs, SourceIds.Finance);

        await control.PollAsync(ct);

        Assert.Equal(SourceState.Idle, Assert.Single(control.GetStatuses()).State);
    }

    private sealed class NoopCollector(string id) : ICollector
    {
        public string SourceId { get; } = id;

        public TimeSpan DefaultInterval => TimeSpan.FromHours(1);

        public Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private static SchedulerCollectionControl CreateControl(ISettingsStore settings, ISyncRunStore runs, params string[] sources)
    {
        var time = new FakeTimeProvider(T0);
        var scheduler = new CollectorScheduler(sources.Select(s => (ICollector)new NoopCollector(s)), settings, runs, time, NullLogger<CollectorScheduler>.Instance);
        return new SchedulerCollectionControl(scheduler, settings, runs, time, NullLogger<SchedulerCollectionControl>.Instance);
    }
}

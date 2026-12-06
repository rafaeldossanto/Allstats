using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Collection;

public sealed class CollectorSchedulerTests : IAsyncDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly TrackingTimeProvider _clock;

    public CollectorSchedulerTests() => _clock = new TrackingTimeProvider(_time);
    private readonly FakeSettingsStore _settings = new();
    private readonly FakeSyncRunStore _runs = new();
    private readonly List<SourceStatus> _statuses = [];
    private readonly object _gate = new();
    private CollectorScheduler? _scheduler;
    private FakeLeaseStore? _leases;

    public async ValueTask DisposeAsync()
    {
        if (_scheduler is not null)
        {
            await _scheduler.DisposeAsync();
        }
    }

    private sealed class TestCollector(string id, TimeSpan interval) : ICollector
    {
        private readonly SemaphoreSlim _calls = new(0);
        private int _concurrent;

        public string SourceId { get; } = id;

        public TimeSpan DefaultInterval { get; } = interval;

        public int Calls { get; private set; }

        public int MaxConcurrent { get; private set; }

        public int Items { get; set; } = 7;

        public Func<int, CancellationToken, Task>? Behavior { get; set; }

        public List<CollectionContext> Contexts { get; } = [];

        public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
        {
            int now = Interlocked.Increment(ref _concurrent);
            MaxConcurrent = Math.Max(MaxConcurrent, now);
            Calls++;
            Contexts.Add(context);
            try
            {
                if (Behavior is not null)
                {
                    await Behavior(Calls, cancellationToken);
                }

                return Items;
            }
            finally
            {
                Interlocked.Decrement(ref _concurrent);
                _calls.Release();
            }
        }

        public Task WaitForCallAsync() => _calls.WaitAsync(Wait);
    }

    private CollectorScheduler Create(CollectorSchedulerOptions? options = null, params ICollector[] collectors)
    {
        _scheduler = new CollectorScheduler(collectors, _settings, _runs, _clock, NullLogger<CollectorScheduler>.Instance, options, _leases);
        _scheduler.StatusChanged += (_, status) =>
        {
            lock (_gate)
            {
                _statuses.Add(status);
            }
        };
        return _scheduler;
    }

    private async Task<SourceStatus> WaitForStatusAsync(string source, Func<SourceStatus, bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < deadline)
        {
            SourceStatus? match = _scheduler!.GetStatuses().FirstOrDefault(s => s.SourceId == source && predicate(s));
            if (match is not null)
            {
                return match;
            }

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"No matching status for {source}. Last: {_scheduler!.GetStatuses().FirstOrDefault(s => s.SourceId == source)}");
    }

    // The run is finished when the status stops being Running and the failure count/state match.
    private Task<SourceStatus> WaitForRunsAsync(TestCollector collector, int calls, SourceState state) =>
        WaitForStatusAsync(collector.SourceId, s => collector.Calls >= calls && s.State == state);

    private static async Task NothingHappensAsync() => await Task.Delay(100);

    // The scheduler loop computes its delay and only then creates its timer. Moving the fake clock between the two
    // leaves the timer due one whole delay later, and the test hangs (a real clock never jumps like that). So the
    // clock moves only once the loop is waiting on a timer; a loop that never creates one (a disabled source) is
    // given a short while and then the clock moves anyway.
    private async Task AdvanceAsync(TimeSpan by)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (_clock.ActiveTimers == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        _time.Advance(by);
    }

    /// <summary>A <see cref="FakeTimeProvider"/> that counts the timers alive, so a test knows when the scheduler waits.</summary>
    private sealed class TrackingTimeProvider(FakeTimeProvider inner) : TimeProvider
    {
        private int _active;

        public int ActiveTimers => Volatile.Read(ref _active);

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interlocked.Increment(ref _active);
            return new TrackedTimer(inner.CreateTimer(callback, state, dueTime, period), () => Interlocked.Decrement(ref _active));
        }

        private sealed class TrackedTimer(ITimer timer, Action onDispose) : ITimer
        {
            private int _disposed;

            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    onDispose();
                }

                timer.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task Runs_at_start_and_then_every_interval()
    {
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1));
        Create(null, collector).Start();

        await collector.WaitForCallAsync();
        SourceStatus first = await WaitForRunsAsync(collector, 1, SourceState.Ok);
        Assert.Equal(Start + TimeSpan.FromMinutes(1), first.NextRunAt);
        Assert.Equal(Start, first.LastSuccessAt);

        await AdvanceAsync(TimeSpan.FromSeconds(59));
        await NothingHappensAsync();
        Assert.Equal(1, collector.Calls);

        await AdvanceAsync(TimeSpan.FromSeconds(1));
        await collector.WaitForCallAsync();
        await WaitForRunsAsync(collector, 2, SourceState.Ok);

        await AdvanceAsync(TimeSpan.FromMinutes(1));
        await collector.WaitForCallAsync();
        Assert.Equal(3, collector.Calls);
    }

    [Fact]
    public async Task Uses_the_interval_from_settings_over_the_default()
    {
        await _settings.SaveAsync(new AllstatsSettings().WithSource(SourceIds.Ai, new SourceSettings { Interval = TimeSpan.FromSeconds(10) }), TestContext.Current.CancellationToken);
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromHours(1));
        Create(null, collector).Start();
        await collector.WaitForCallAsync();
        await WaitForRunsAsync(collector, 1, SourceState.Ok);

        await AdvanceAsync(TimeSpan.FromSeconds(10));

        await collector.WaitForCallAsync();
        Assert.Equal(2, collector.Calls);
    }

    [Fact]
    public async Task A_recent_success_delays_the_first_run()
    {
        _runs.LastSuccess[SourceIds.Finance] = Start.AddMinutes(-10);
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Finance, s => s.NextRunAt is not null);
        await NothingHappensAsync();

        Assert.Equal(0, collector.Calls);
        Assert.Equal(Start.AddMinutes(50), status.NextRunAt);
        Assert.Equal(Start.AddMinutes(-10), status.LastSuccessAt);

        await AdvanceAsync(TimeSpan.FromMinutes(50));
        await collector.WaitForCallAsync();
        Assert.Equal(1, collector.Calls);
    }

    [Fact]
    public async Task A_refresh_during_a_run_joins_it_and_never_overlaps()
    {
        var release = new TaskCompletionSource();
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1)) { Behavior = (_, _) => release.Task };
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.Start();
        await WaitForStatusAsync(SourceIds.Ai, s => s.State == SourceState.Running);

        Task refresh1 = scheduler.RefreshNowAsync(SourceIds.Ai, TestContext.Current.CancellationToken);
        Task refresh2 = scheduler.RefreshNowAsync(null, TestContext.Current.CancellationToken);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        await NothingHappensAsync();

        Assert.False(refresh1.IsCompleted);
        Assert.Equal(1, collector.Calls);

        release.SetResult();
        await Task.WhenAll(refresh1, refresh2).WaitAsync(Wait, TestContext.Current.CancellationToken);

        Assert.Equal(1, collector.MaxConcurrent);
    }

    [Fact]
    public async Task Refresh_now_runs_out_of_schedule_and_moves_the_next_run()
    {
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(10));
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.Start();
        await WaitForRunsAsync(collector, 1, SourceState.Ok);

        await AdvanceAsync(TimeSpan.FromMinutes(4));
        await scheduler.RefreshNowAsync(SourceIds.Ai, TestContext.Current.CancellationToken);

        Assert.Equal(2, collector.Calls);
        Assert.Equal(CollectionTrigger.Manual, collector.Contexts[1].Trigger);
        SourceStatus status = await WaitForStatusAsync(SourceIds.Ai, s => s.NextRunAt == Start.AddMinutes(14));
        Assert.Equal(SourceState.Ok, status.State);

        // The schedule moved with the manual run: the old due time (minute 10) passes without a run.
        await AdvanceAsync(TimeSpan.FromMinutes(6));
        await NothingHappensAsync();
        Assert.Equal(2, collector.Calls);
    }

    [Fact]
    public async Task Refresh_now_for_an_unknown_source_is_an_error()
    {
        CollectorScheduler scheduler = Create(null, new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1)));

        await Assert.ThrowsAsync<ArgumentException>(() => scheduler.RefreshNowAsync("nope", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Failures_back_off_exponentially_up_to_one_hour_then_a_success_resets()
    {
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromMinutes(1))
        {
            Behavior = (calls, _) => calls <= 9
                ? throw new CollectorException(CollectorErrorKind.Network, "The network is down.")
                : Task.CompletedTask,
        };
        Create(null, collector).Start();

        TimeSpan[] expected =
        [
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(240),
            TimeSpan.FromSeconds(480), TimeSpan.FromSeconds(960), TimeSpan.FromSeconds(1920), TimeSpan.FromHours(1), TimeSpan.FromHours(1),
        ];
        for (int i = 0; i < expected.Length; i++)
        {
            SourceStatus status = await WaitForStatusAsync(SourceIds.Finance, s => s.State == SourceState.Error && s.ConsecutiveFailures == i + 1);
            Assert.Equal(_time.GetUtcNow() + expected[i], status.NextRunAt);
            Assert.Equal(CollectorErrorKind.Network, status.LastErrorKind);
            Assert.Equal("The network is down.", status.LastMessage);

            await AdvanceAsync(expected[i] - TimeSpan.FromSeconds(1));
            await NothingHappensAsync();
            Assert.Equal(i + 1, collector.Calls);
            await AdvanceAsync(TimeSpan.FromSeconds(1));
        }

        SourceStatus ok = await WaitForRunsAsync(collector, 10, SourceState.Ok);
        Assert.Equal(0, ok.ConsecutiveFailures);
        Assert.Null(ok.LastMessage);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(1), ok.NextRunAt);
    }

    [Fact]
    public async Task Retry_after_is_respected_when_longer_than_the_backoff()
    {
        var collector = new TestCollector(SourceIds.Health, TimeSpan.FromHours(2))
        {
            Behavior = (_, _) => throw new CollectorException(CollectorErrorKind.RateLimited, "Rate limited.", TimeSpan.FromMinutes(10)),
        };
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Health, s => s.State == SourceState.Error);

        Assert.Equal(Start.AddMinutes(10), status.NextRunAt);
        Assert.Equal(CollectorErrorKind.RateLimited, status.LastErrorKind);
    }

    [Fact]
    public async Task A_short_retry_after_does_not_shorten_the_backoff()
    {
        var collector = new TestCollector(SourceIds.Health, TimeSpan.FromHours(2))
        {
            Behavior = (_, _) => throw new CollectorException(CollectorErrorKind.RateLimited, "Rate limited.", TimeSpan.FromSeconds(1)),
        };
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Health, s => s.State == SourceState.Error);

        Assert.Equal(Start.AddSeconds(30), status.NextRunAt);
    }

    [Fact]
    public async Task Another_exception_becomes_Unexpected_and_its_message_is_never_stored()
    {
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromMinutes(1))
        {
            Behavior = (_, _) => throw new InvalidOperationException("account 123 balance 9999 https://leak.example.com?token=abc"),
        };
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Finance, s => s.State == SourceState.Error);
        await WaitForRunRecordedAsync(1);

        SyncRun run = Assert.Single(_runs.Runs);
        Assert.Equal(CollectorErrorKind.Unexpected, status.LastErrorKind);
        Assert.Equal(CollectorErrorKind.Unexpected, run.ErrorKind);
        Assert.Equal(SyncRunStatus.Error, run.Status);
        foreach (string? text in new[] { status.LastMessage, run.Message })
        {
            Assert.NotNull(text);
            Assert.DoesNotContain("123", text);
            Assert.DoesNotContain("leak", text);
            Assert.DoesNotContain("token", text);
        }
    }

    [Fact]
    public async Task Records_every_run_with_its_outcome()
    {
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1)) { Items = 42 };
        Create(null, collector).Start();
        await WaitForRunsAsync(collector, 1, SourceState.Ok);
        await WaitForRunRecordedAsync(1);

        SyncRun run = Assert.Single(_runs.Runs);
        Assert.Equal(SourceIds.Ai, run.Source);
        Assert.Equal(SyncRunStatus.Ok, run.Status);
        Assert.Equal(42, run.ItemsWritten);
        Assert.Equal(Start, run.StartedAt);
        Assert.Null(run.ErrorKind);
    }

    [Fact]
    public async Task Not_configured_is_a_state_not_a_failure_and_a_settings_change_wakes_it()
    {
        var collector = new TestCollector(SourceIds.Health, TimeSpan.FromHours(2))
        {
            Behavior = (calls, _) => calls == 1
                ? throw new CollectorException(CollectorErrorKind.NotConfigured, "Sign in to Google first.")
                : Task.CompletedTask,
        };
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Health, s => s.State == SourceState.NotConfigured);
        await WaitForRunRecordedAsync(1);

        Assert.Equal(0, status.ConsecutiveFailures);
        Assert.Equal(Start.AddHours(2), status.NextRunAt);
        Assert.Equal(SyncRunStatus.NotConfigured, _runs.Runs[0].Status);
        Assert.Equal("Sign in to Google first.", status.LastMessage);

        await _settings.SaveAsync(_settings.Current with { DatabaseName = "changed" }, TestContext.Current.CancellationToken);
        await WaitForRunsAsync(collector, 2, SourceState.Ok);
    }

    [Fact]
    public async Task A_disabled_source_does_not_run_until_enabled()
    {
        await _settings.SaveAsync(new AllstatsSettings().WithSource(SourceIds.Ai, new SourceSettings { Enabled = false }), TestContext.Current.CancellationToken);
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1));
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.Start();

        SourceStatus disabled = await WaitForStatusAsync(SourceIds.Ai, s => s.State == SourceState.Disabled);
        await AdvanceAsync(TimeSpan.FromHours(1));
        await scheduler.RefreshNowAsync(null, TestContext.Current.CancellationToken);
        await NothingHappensAsync();

        Assert.Null(disabled.NextRunAt);
        Assert.Equal(0, collector.Calls);

        await _settings.SaveAsync(new AllstatsSettings(), TestContext.Current.CancellationToken);
        await collector.WaitForCallAsync();
        Assert.Equal(1, collector.Calls);
    }

    [Fact]
    public async Task Demonstration_mode_never_runs_real_collectors()
    {
        await _settings.SaveAsync(new AllstatsSettings { DemoMode = true }, TestContext.Current.CancellationToken);
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromMinutes(1));
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.Start();

        await WaitForStatusAsync(SourceIds.Finance, s => s.State == SourceState.Disabled);
        await scheduler.RefreshNowAsync(SourceIds.Finance, TestContext.Current.CancellationToken);

        Assert.Equal(0, collector.Calls);
    }

    [Fact]
    public async Task Publishes_state_changes_and_survives_a_throwing_handler()
    {
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1));
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.StatusChanged += (_, _) => throw new InvalidOperationException("handler failure");
        scheduler.Start();

        await WaitForRunsAsync(collector, 1, SourceState.Ok);

        lock (_gate)
        {
            Assert.Contains(_statuses, s => s.State == SourceState.Running);
            Assert.Contains(_statuses, s => s.State == SourceState.Ok);
        }
    }

    [Fact]
    public async Task Stopping_cancels_a_running_collection_without_recording_a_failure()
    {
        var started = new TaskCompletionSource();
        var collector = new TestCollector(SourceIds.Ai, TimeSpan.FromMinutes(1))
        {
            Behavior = async (_, ct) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            },
        };
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.Start();
        await started.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);

        await scheduler.StopAsync();

        Assert.Empty(_runs.Runs);
    }

    private async Task WaitForRunRecordedAsync(int count)
    {
        DateTime deadline = DateTime.UtcNow + Wait;
        while (_runs.Runs.Count < count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private sealed class FakeLeaseStore : ICollectorLeaseStore
    {
        private readonly object _gate = new();

        public Dictionary<string, (string Holder, DateTimeOffset ExpiresAt)> Leases { get; } = new(StringComparer.Ordinal);

        public List<string> Released { get; } = [];

        public bool Fail { get; set; }

        public Task<bool> TryAcquireAsync(string source, string holder, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("database down");
            }

            lock (_gate)
            {
                if (Leases.TryGetValue(source, out var lease) && lease.Holder != holder && lease.ExpiresAt > now)
                {
                    return Task.FromResult(false);
                }

                Leases[source] = (holder, expiresAt);
                return Task.FromResult(true);
            }
        }

        public Task ReleaseAsync(string source, string holder, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (Leases.TryGetValue(source, out var lease) && lease.Holder == holder)
                {
                    Leases.Remove(source);
                    Released.Add(source);
                }
            }

            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Takes_the_lease_records_the_holder_and_releases_it()
    {
        _leases = new FakeLeaseStore();
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        CollectorScheduler scheduler = Create(null, collector);
        scheduler.Start();

        await WaitForRunsAsync(collector, 1, SourceState.Ok);
        await WaitForReleaseAsync(SourceIds.Finance);

        Assert.StartsWith("app:", scheduler.Holder, StringComparison.Ordinal);
        Assert.Equal(scheduler.Holder, Assert.Single(_runs.Runs).Holder);
        Assert.Empty(_leases.Leases);
    }

    [Fact]
    public async Task Skips_a_source_another_process_holds_without_recording_a_failure()
    {
        _leases = new FakeLeaseStore();
        _leases.Leases[SourceIds.Finance] = ("worker:other", Start + TimeSpan.FromHours(2));
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Finance, s => s.NextRunAt == Start + TimeSpan.FromHours(1));
        await NothingHappensAsync();

        Assert.Equal(0, collector.Calls);
        Assert.Empty(_runs.Runs);
        Assert.Equal(0, status.ConsecutiveFailures);
        Assert.NotEqual(SourceState.Error, status.State);

        // The other process let go (its lease expired): the next interval collects here.
        await AdvanceAsync(TimeSpan.FromHours(2));
        await collector.WaitForCallAsync();
        await WaitForRunsAsync(collector, 1, SourceState.Ok);
    }

    [Fact]
    public async Task A_lease_store_that_fails_is_a_recorded_network_failure()
    {
        _leases = new FakeLeaseStore { Fail = true };
        var collector = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        Create(null, collector).Start();

        SourceStatus status = await WaitForStatusAsync(SourceIds.Finance, s => s.State == SourceState.Error);

        Assert.Equal(0, collector.Calls);
        Assert.Equal(CollectorErrorKind.Network, status.LastErrorKind);
        Assert.Equal(SyncRunStatus.Error, Assert.Single(_runs.Runs).Status);
    }

    [Fact]
    public async Task Remote_mode_runs_only_ai_in_the_app()
    {
        await _settings.SaveAsync(new AllstatsSettings { Collection = new CollectionSettings { Mode = CollectionMode.Remote } }, TestContext.Current.CancellationToken);
        var ai = new TestCollector(SourceIds.Ai, TimeSpan.FromHours(1));
        var finance = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        var strava = new TestCollector(SourceIds.Strava, TimeSpan.FromHours(1));
        Create(null, ai, finance, strava).Start();

        await WaitForRunsAsync(ai, 1, SourceState.Ok);
        await WaitForStatusAsync(SourceIds.Finance, s => s.State == SourceState.Disabled);
        await NothingHappensAsync();

        Assert.Equal(0, finance.Calls);
        Assert.Equal(0, strava.Calls);
        await _scheduler!.RefreshNowAsync(SourceIds.Finance, TestContext.Current.CancellationToken);
        Assert.Equal(0, finance.Calls);
    }

    [Fact]
    public async Task The_worker_ignores_the_collection_mode()
    {
        await _settings.SaveAsync(new AllstatsSettings { Collection = new CollectionSettings { Mode = CollectionMode.Remote } }, TestContext.Current.CancellationToken);
        var finance = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        CollectorScheduler scheduler = Create(new CollectorSchedulerOptions { HolderRole = "worker", ApplyCollectionMode = false }, finance);
        scheduler.Start();

        await WaitForRunsAsync(finance, 1, SourceState.Ok);
        Assert.StartsWith("worker:", scheduler.Holder, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switching_back_to_local_mode_collects_again()
    {
        await _settings.SaveAsync(new AllstatsSettings { Collection = new CollectionSettings { Mode = CollectionMode.Remote } }, TestContext.Current.CancellationToken);
        var finance = new TestCollector(SourceIds.Finance, TimeSpan.FromHours(1));
        Create(null, finance).Start();
        await WaitForStatusAsync(SourceIds.Finance, s => s.State == SourceState.Disabled);

        await _settings.SaveAsync(new AllstatsSettings(), TestContext.Current.CancellationToken);

        await finance.WaitForCallAsync();
        await WaitForRunsAsync(finance, 1, SourceState.Ok);
    }

    private async Task WaitForReleaseAsync(string source)
    {
        DateTime deadline = DateTime.UtcNow + Wait;
        while (!_leases!.Released.Contains(source))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The lease of {source} was never released.");
            }

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }
}

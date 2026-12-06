using Allstats.Core.Config;
using Microsoft.Extensions.Logging;

namespace Allstats.Core.Collection;

/// <summary>Tuning of the <see cref="CollectorScheduler"/> failure handling.</summary>
public sealed record CollectorSchedulerOptions
{
    /// <summary>Delay after the first failure; it doubles on each consecutive failure. Default 30 seconds.</summary>
    public TimeSpan BackoffBase { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Ceiling of the exponential backoff. Default 1 hour.</summary>
    public TimeSpan BackoffCap { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Ceiling applied to a provider's <c>RetryAfter</c>, so a bad value cannot stall a source forever. Default 24 hours.</summary>
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromHours(24);

    /// <summary>
    /// What kind of process runs the scheduler, the first part of <see cref="CollectorScheduler.Holder"/>: <c>app</c>
    /// (default) or <c>worker</c>.
    /// </summary>
    public string HolderRole { get; init; } = "app";

    /// <summary>
    /// How long a collector lease lasts (<see cref="ICollectorLeaseStore"/>). It is renewed every third of it while the
    /// collection runs, so it only matters when a process dies holding it. Default 10 minutes.
    /// </summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether <see cref="CollectionSettings.Mode"/> limits the sources (the app: in remote mode it runs only AI). The
    /// server worker turns it off: it runs every source it has, whatever the shared settings say. Default <c>true</c>.
    /// </summary>
    public bool ApplyCollectionMode { get; init; } = true;
}

/// <summary>
/// Runs every <see cref="ICollector"/> on its own interval.
/// <list type="bullet">
/// <item>A source runs only when enabled in settings and not in demonstration mode.</item>
/// <item>Two collections of the same source never overlap: a refresh during a run joins the run in progress.</item>
/// <item>On failure the next try waits an exponential backoff (<see cref="CollectorSchedulerOptions"/>), at least the
/// provider's <see cref="CollectorException.RetryAfter"/>; on success the normal interval returns.
/// <see cref="CollectorErrorKind.NotConfigured"/> is not a failure: the source waits for its normal interval, or until
/// settings change or <see cref="RefreshNowAsync"/> is called (call it after saving a secret).</item>
/// <item>With an <see cref="ICollectorLeaseStore"/>, each run first takes the source's lease. When another process
/// holds it, the run is skipped: nothing is recorded, it is not a failure, and the source waits for its normal interval.</item>
/// <item>Every run is stored through <see cref="ISyncRunStore"/>. The message stored and published is always the
/// collector's safe message; an exception of any other type becomes <see cref="CollectorErrorKind.Unexpected"/> and its
/// own message is discarded.</item>
/// </list>
/// </summary>
public sealed class CollectorScheduler : IAsyncDisposable
{
    private const string UnexpectedMessage = "Erro inesperado na coleta.";

    private readonly Dictionary<string, SourceRunner> _runners;
    private readonly ISettingsStore _settings;
    private readonly ISyncRunStore _runs;
    private readonly ICollectorLeaseStore? _leases;
    private readonly TimeProvider _time;
    private readonly ILogger<CollectorScheduler> _logger;
    private readonly CollectorSchedulerOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Task> _loops = [];
    private bool _started;

    /// <summary>Creates the scheduler. Collectors with the same <c>SourceId</c> are not allowed.</summary>
    public CollectorScheduler(
        IEnumerable<ICollector> collectors,
        ISettingsStore settings,
        ISyncRunStore runs,
        TimeProvider time,
        ILogger<CollectorScheduler> logger,
        CollectorSchedulerOptions? options = null,
        ICollectorLeaseStore? leases = null)
    {
        _settings = settings;
        _runs = runs;
        _time = time;
        _logger = logger;
        _options = options ?? new CollectorSchedulerOptions();
        _leases = leases;
        Holder = $"{_options.HolderRole}:{Guid.NewGuid():N}";
        _runners = collectors.ToDictionary(c => c.SourceId, c => new SourceRunner(c), StringComparer.Ordinal);
    }

    /// <summary>
    /// Raised whenever a source changes state. It runs on a scheduler thread: UI subscribers must marshal to the
    /// UI thread. A handler that throws does not affect the scheduler.
    /// </summary>
    public event EventHandler<SourceStatus>? StatusChanged;

    /// <summary>This process's identity in leases and <c>sync_runs</c>: the role and a random id, nothing about the machine.</summary>
    public string Holder { get; }

    /// <summary>The current status of every registered source.</summary>
    public IReadOnlyList<SourceStatus> GetStatuses()
    {
        var result = new List<SourceStatus>(_runners.Count);
        foreach (SourceRunner runner in _runners.Values)
        {
            lock (runner.Gate)
            {
                result.Add(Snapshot(runner));
            }
        }

        return result;
    }

    /// <summary>Starts the loops: each enabled source runs now (or when its interval since the last success ends) and then repeats.</summary>
    public void Start()
    {
        if (_started)
        {
            throw new InvalidOperationException("The scheduler is already started.");
        }

        _started = true;
        _settings.Changed += OnSettingsChanged;
        foreach (SourceRunner runner in _runners.Values)
        {
            _loops.Add(Task.Run(() => RunLoopAsync(runner, _lifetime.Token)));
        }
    }

    /// <summary>Stops the loops and waits for collections in progress to observe cancellation.</summary>
    public async Task StopAsync()
    {
        _settings.Changed -= OnSettingsChanged;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_loops).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }

    /// <summary>
    /// Collects now. With a source id, that source; with <c>null</c>, every active source. A source that is already
    /// running is not started again: the call waits for the run in progress. Disabled sources are skipped.
    /// </summary>
    /// <exception cref="ArgumentException">The source id is not registered.</exception>
    public Task RefreshNowAsync(string? sourceId = null, CancellationToken cancellationToken = default)
    {
        IEnumerable<SourceRunner> targets;
        if (sourceId is null)
        {
            targets = _runners.Values;
        }
        else if (_runners.TryGetValue(sourceId, out SourceRunner? runner))
        {
            targets = [runner];
        }
        else
        {
            throw new ArgumentException($"No collector is registered for source '{sourceId}'.", nameof(sourceId));
        }

        return Task.WhenAll(targets.Select(r => BeginRun(r, CollectionTrigger.Manual))).WaitAsync(cancellationToken);
    }

    private async Task RunLoopAsync(SourceRunner runner, CancellationToken ct)
    {
        await LoadLastSuccessAsync(runner, ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            TimeSpan delay;
            SourceStatus? change;
            lock (runner.Gate)
            {
                runner.Wake = wake;
                change = Reconcile(runner);
                delay = runner.Due is { } due ? due - _time.GetUtcNow() : Timeout.InfiniteTimeSpan;
                if (delay < TimeSpan.Zero && delay != Timeout.InfiniteTimeSpan)
                {
                    delay = TimeSpan.Zero;
                }
            }

            Publish(change);

            try
            {
                await Task.Delay(delay, _time, wake.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }
            finally
            {
                lock (runner.Gate)
                {
                    runner.Wake = null;
                }
            }

            await BeginRun(runner, CollectionTrigger.Scheduled).ConfigureAwait(false);
        }
    }

    private async Task LoadLastSuccessAsync(SourceRunner runner, CancellationToken ct)
    {
        DateTimeOffset? last = null;
        try
        {
            last = await _runs.GetLastSuccessAsync(runner.Collector.SourceId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            _logger.LogWarning("Could not read the last successful run of {Source}.", runner.Collector.SourceId);
        }

        lock (runner.Gate)
        {
            runner.LastSuccessAt = last;
        }
    }

    // Brings the runner in line with the current settings. Must be called with the gate held. Returns a status when it changed.
    private SourceStatus? Reconcile(SourceRunner runner)
    {
        AllstatsSettings settings = _settings.Current;
        string id = runner.Collector.SourceId;
        DateTimeOffset now = _time.GetUtcNow();
        SourceState before = runner.State;

        if (!IsActive(settings, id))
        {
            if (runner.Running is null)
            {
                runner.State = SourceState.Disabled;
                runner.Due = null;
            }
        }
        else
        {
            TimeSpan interval = EffectiveInterval(runner.Collector, settings);
            if (runner.State == SourceState.Disabled)
            {
                runner.State = SourceState.Idle;
                runner.Due = null;
            }

            if (runner.Due is null)
            {
                runner.Due = runner.LastSuccessAt is { } last && last + interval > now ? last + interval : now;
            }
            else if (runner.AppliedInterval != interval && runner.Failures == 0 && runner.State != SourceState.NotConfigured)
            {
                runner.Due = (runner.LastSuccessAt ?? now) + interval;
            }

            runner.AppliedInterval = interval;
        }

        return runner.State != before ? Snapshot(runner) : null;
    }

    private Task BeginRun(SourceRunner runner, CollectionTrigger trigger)
    {
        TaskCompletionSource completion;
        SourceStatus status;
        lock (runner.Gate)
        {
            if (runner.Running is { } running)
            {
                return running;
            }

            if (!IsActive(_settings.Current, runner.Collector.SourceId))
            {
                return Task.CompletedTask;
            }

            // A scheduled wake-up that arrives after a manual run already moved the due time is stale.
            if (trigger == CollectionTrigger.Scheduled && runner.Due is { } due && due > _time.GetUtcNow())
            {
                return Task.CompletedTask;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            runner.Running = completion.Task;
            runner.StateBeforeRun = runner.State;
            runner.State = SourceState.Running;
            status = Snapshot(runner);
        }

        Publish(status);
        _ = ExecuteAsync(runner, trigger, completion);
        return completion.Task;
    }

    private async Task ExecuteAsync(SourceRunner runner, CollectionTrigger trigger, TaskCompletionSource completion)
    {
        CancellationToken ct = _lifetime.Token;
        ICollector collector = runner.Collector;
        DateTimeOffset started = _time.GetUtcNow();
        SyncRunStatus status = SyncRunStatus.Ok;
        CollectorErrorKind? kind = null;
        string? message = null;
        TimeSpan? retryAfter = null;
        int items = 0;

        LeaseOutcome lease = await AcquireLeaseAsync(collector.SourceId, started, ct).ConfigureAwait(false);
        if (lease == LeaseOutcome.HeldElsewhere || (lease == LeaseOutcome.Cancelled && ct.IsCancellationRequested))
        {
            Skip(runner, lease == LeaseOutcome.HeldElsewhere);
            completion.SetResult();
            return;
        }

        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task renewing = lease == LeaseOutcome.Acquired ? RenewLeaseAsync(collector.SourceId, renewal.Token) : Task.CompletedTask;
        try
        {
            if (lease == LeaseOutcome.Failed)
            {
                // The lease store is the database: when it does not answer, the collection could not write either.
                throw new CollectorException(CollectorErrorKind.Network, "O banco de dados não respondeu.");
            }

            var context = new CollectionContext(_settings.Current, _time, started, trigger);
            items = Math.Max(0, await collector.CollectAsync(context, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down: not a failure and not recorded.
            await StopRenewalAsync(renewal, renewing).ConfigureAwait(false);
            await ReleaseLeaseAsync(collector.SourceId, lease).ConfigureAwait(false);
            SourceStatus? cancelled;
            lock (runner.Gate)
            {
                runner.Running = null;
                runner.State = runner.StateBeforeRun;
                cancelled = Snapshot(runner);
            }

            Publish(cancelled);
            completion.SetResult();
            return;
        }
        catch (CollectorException ex)
        {
            kind = ex.Kind;
            message = ex.Message;
            retryAfter = ex.RetryAfter;
            status = ex.Kind == CollectorErrorKind.NotConfigured ? SyncRunStatus.NotConfigured : SyncRunStatus.Error;
        }
        catch (Exception)
        {
            // The original message may hold data, so it is dropped on purpose.
            kind = CollectorErrorKind.Unexpected;
            message = UnexpectedMessage;
            status = SyncRunStatus.Error;
        }

        await StopRenewalAsync(renewal, renewing).ConfigureAwait(false);
        DateTimeOffset finished = _time.GetUtcNow();
        try
        {
            await _runs.RecordAsync(new SyncRun(collector.SourceId, started, finished, status, kind, message, items, Holder), ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _logger.LogWarning("Could not record the run of {Source}.", collector.SourceId);
        }

        SourceStatus changed;
        lock (runner.Gate)
        {
            TimeSpan interval = EffectiveInterval(collector, _settings.Current);
            runner.AppliedInterval = interval;
            runner.LastErrorKind = kind;
            runner.LastMessage = message;
            switch (status)
            {
                case SyncRunStatus.Ok:
                    runner.State = SourceState.Ok;
                    runner.Failures = 0;
                    runner.LastSuccessAt = finished;
                    runner.Due = finished + interval;
                    break;
                case SyncRunStatus.NotConfigured:
                    runner.State = SourceState.NotConfigured;
                    runner.Failures = 0;
                    runner.Due = finished + interval;
                    break;
                default:
                    runner.State = SourceState.Error;
                    runner.Failures++;
                    runner.Due = finished + Backoff(runner.Failures, retryAfter);
                    break;
            }

            runner.Running = null;
            changed = Snapshot(runner);
        }

        await ReleaseLeaseAsync(collector.SourceId, lease).ConfigureAwait(false);
        WakeUp(runner);

        if (status == SyncRunStatus.Ok)
        {
            _logger.LogInformation("Collector {Source} wrote {Items} items.", collector.SourceId, items);
        }
        else
        {
            _logger.LogWarning("Collector {Source} did not finish: {Kind}. {Message}", collector.SourceId, kind, message);
        }

        Publish(changed);
        completion.SetResult();
    }

    private enum LeaseOutcome
    {
        NoLeases,
        Acquired,
        HeldElsewhere,
        Failed,
        Cancelled,
    }

    private bool IsActive(AllstatsSettings settings, string sourceId) =>
        settings.IsSourceActive(sourceId) && (!_options.ApplyCollectionMode || settings.Collection.RunsInApp(sourceId));

    private async Task<LeaseOutcome> AcquireLeaseAsync(string source, DateTimeOffset now, CancellationToken ct)
    {
        if (_leases is null)
        {
            return LeaseOutcome.NoLeases;
        }

        try
        {
            bool held = await _leases.TryAcquireAsync(source, Holder, now, now + _options.LeaseDuration, ct).ConfigureAwait(false);
            return held ? LeaseOutcome.Acquired : LeaseOutcome.HeldElsewhere;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return LeaseOutcome.Cancelled;
        }
        catch (Exception)
        {
            _logger.LogWarning("Could not take the lease of {Source}.", source);
            return LeaseOutcome.Failed;
        }
    }

    private async Task RenewLeaseAsync(string source, CancellationToken ct)
    {
        TimeSpan every = _options.LeaseDuration / 3;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, _time, ct).ConfigureAwait(false);
                DateTimeOffset now = _time.GetUtcNow();
                if (!await _leases!.TryAcquireAsync(source, Holder, now, now + _options.LeaseDuration, ct).ConfigureAwait(false))
                {
                    _logger.LogWarning("The lease of {Source} was taken by another process during a collection.", source);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                _logger.LogWarning("Could not renew the lease of {Source}.", source);
            }
        }
    }

    private static async Task StopRenewalAsync(CancellationTokenSource renewal, Task renewing)
    {
        await renewal.CancelAsync().ConfigureAwait(false);
        await renewing.ConfigureAwait(false);
    }

    private async Task ReleaseLeaseAsync(string source, LeaseOutcome lease)
    {
        if (lease != LeaseOutcome.Acquired)
        {
            return;
        }

        try
        {
            await _leases!.ReleaseAsync(source, Holder, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // It expires by itself after LeaseDuration.
            _logger.LogWarning("Could not release the lease of {Source}.", source);
        }
    }

    // Another process holds the lease (or the scheduler is stopping): back to the state before the run, nothing recorded.
    private void Skip(SourceRunner runner, bool heldElsewhere)
    {
        SourceStatus skipped;
        lock (runner.Gate)
        {
            runner.Running = null;
            runner.State = runner.StateBeforeRun;
            if (heldElsewhere)
            {
                runner.Due = _time.GetUtcNow() + EffectiveInterval(runner.Collector, _settings.Current);
            }

            skipped = Snapshot(runner);
        }

        if (heldElsewhere)
        {
            _logger.LogInformation("Collector {Source} skipped: another process is collecting it.", runner.Collector.SourceId);
            WakeUp(runner);
        }

        Publish(skipped);
    }

    private TimeSpan Backoff(int failures, TimeSpan? retryAfter)
    {
        double factor = Math.Pow(2, Math.Min(failures - 1, 30));
        TimeSpan delay = TimeSpan.FromTicks((long)Math.Min(_options.BackoffBase.Ticks * factor, _options.BackoffCap.Ticks));
        if (retryAfter is { } requested)
        {
            TimeSpan bounded = requested > _options.MaxRetryAfter ? _options.MaxRetryAfter : requested;
            if (bounded > delay)
            {
                delay = bounded;
            }
        }

        return delay;
    }

    private static TimeSpan EffectiveInterval(ICollector collector, AllstatsSettings settings)
    {
        return settings.EffectiveInterval(collector.SourceId, collector.DefaultInterval);
    }

    private void OnSettingsChanged(object? sender, AllstatsSettings settings)
    {
        foreach (SourceRunner runner in _runners.Values)
        {
            lock (runner.Gate)
            {
                if (runner.State == SourceState.NotConfigured && runner.Running is null)
                {
                    runner.Due = _time.GetUtcNow();
                }
            }

            WakeUp(runner);
        }
    }

    // Interrupts the loop's wait so it recomputes. Cancelled outside the gate: the loop's continuation may run inline.
    private static void WakeUp(SourceRunner runner)
    {
        CancellationTokenSource? wake;
        lock (runner.Gate)
        {
            wake = runner.Wake;
        }

        try
        {
            wake?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private SourceStatus Snapshot(SourceRunner runner) => new(
        runner.Collector.SourceId,
        runner.State,
        runner.LastSuccessAt,
        runner.State == SourceState.Disabled ? null : runner.Due,
        runner.State is SourceState.Error or SourceState.NotConfigured ? runner.LastErrorKind : null,
        runner.State is SourceState.Error or SourceState.NotConfigured ? runner.LastMessage : null,
        runner.Failures);

    private void Publish(SourceStatus? status)
    {
        if (status is null || StatusChanged is null)
        {
            return;
        }

        foreach (Delegate handler in StatusChanged.GetInvocationList())
        {
            try
            {
                ((EventHandler<SourceStatus>)handler)(this, status);
            }
            catch (Exception)
            {
                _logger.LogWarning("A StatusChanged handler threw for {Source}.", status.SourceId);
            }
        }
    }

    private sealed class SourceRunner(ICollector collector)
    {
        public ICollector Collector { get; } = collector;

        public object Gate { get; } = new();

        public SourceState State { get; set; } = SourceState.Idle;

        public SourceState StateBeforeRun { get; set; } = SourceState.Idle;

        public DateTimeOffset? LastSuccessAt { get; set; }

        public DateTimeOffset? Due { get; set; }

        public CollectorErrorKind? LastErrorKind { get; set; }

        public string? LastMessage { get; set; }

        public int Failures { get; set; }

        public TimeSpan? AppliedInterval { get; set; }

        public Task? Running { get; set; }

        public CancellationTokenSource? Wake { get; set; }
    }
}

using Allstats.Core.Collection;
using Allstats.Core.Config;
using Microsoft.Extensions.Logging;

namespace Allstats.App.Infrastructure;

/// <summary>
/// What the screens need from the <see cref="CollectorScheduler"/>: status, "refresh now" and start/stop.
/// A seam so view models can be tested with a fake.
/// </summary>
public interface ICollectionControl
{
    /// <summary>Raised on a scheduler thread whenever a source changes state.</summary>
    event EventHandler<SourceStatus>? StatusChanged;

    /// <summary>The current status of every registered source (none when no collector is registered).</summary>
    IReadOnlyList<SourceStatus> GetStatuses();

    /// <summary>Starts the scheduler loops once; later calls do nothing.</summary>
    void StartOnce();

    /// <summary>Collects now: the given source (ignored if no collector is registered for it), or all of them.</summary>
    Task RefreshNowAsync(string? sourceId, CancellationToken cancellationToken = default);

    /// <summary>Stops the loops.</summary>
    Task StopAsync();
}

/// <summary>
/// <see cref="ICollectionControl"/> over the real scheduler. In remote collection mode
/// (<see cref="CollectionSettings.Mode"/>) the sources the app does not run show the status the server worker recorded in
/// <c>sync_runs</c>, read every <see cref="RemotePollInterval"/>; "refresh now" on them re-reads that status (the app cannot
/// start a collection on the server).
/// </summary>
public sealed class SchedulerCollectionControl : ICollectionControl, IAsyncDisposable
{
    /// <summary>How often the remote statuses are read.</summary>
    public static readonly TimeSpan RemotePollInterval = TimeSpan.FromMinutes(1);

    private readonly CollectorScheduler _scheduler;
    private readonly ISettingsStore _settings;
    private readonly ISyncRunStore _runs;
    private readonly TimeProvider _time;
    private readonly ILogger<SchedulerCollectionControl> _logger;
    private readonly Dictionary<string, SourceStatus> _remote = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private CancellationTokenSource? _wake;
    private Task _polling = Task.CompletedTask;
    private int _started;

    /// <summary>Creates the adapter.</summary>
    public SchedulerCollectionControl(
        CollectorScheduler scheduler,
        ISettingsStore settings,
        ISyncRunStore runs,
        TimeProvider time,
        ILogger<SchedulerCollectionControl> logger)
    {
        _scheduler = scheduler;
        _settings = settings;
        _runs = runs;
        _time = time;
        _logger = logger;
        _scheduler.StatusChanged += OnSchedulerStatusChanged;
        _settings.Changed += OnSettingsChanged;
    }

    /// <inheritdoc />
    public event EventHandler<SourceStatus>? StatusChanged;

    /// <inheritdoc />
    public IReadOnlyList<SourceStatus> GetStatuses()
    {
        IReadOnlyList<SourceStatus> local = _scheduler.GetStatuses();
        AllstatsSettings settings = _settings.Current;
        lock (_gate)
        {
            return local.Select(s => IsRemote(settings, s.SourceId) ? RemoteOrIdle(s.SourceId) : s).ToList();
        }
    }

    /// <inheritdoc />
    public void StartOnce()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _scheduler.Start();
            _polling = Task.Run(() => PollLoopAsync(_lifetime.Token));
        }
    }

    /// <inheritdoc />
    public Task RefreshNowAsync(string? sourceId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SourceStatus> known = _scheduler.GetStatuses();
        if (sourceId is not null && !known.Any(s => s.SourceId == sourceId))
        {
            return Task.CompletedTask;
        }

        AllstatsSettings settings = _settings.Current;
        if (sourceId is not null)
        {
            return IsRemote(settings, sourceId) ? PollAsync(cancellationToken) : _scheduler.RefreshNowAsync(sourceId, cancellationToken);
        }

        Task local = settings.Collection.Mode == CollectionMode.Remote
            ? Task.WhenAll(known.Where(s => !IsRemote(settings, s.SourceId)).Select(s => _scheduler.RefreshNowAsync(s.SourceId, cancellationToken)))
            : _scheduler.RefreshNowAsync(null, cancellationToken);
        return Task.WhenAll(local, PollAsync(cancellationToken));
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        if (_started == 0)
        {
            return;
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            await _polling.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await _scheduler.StopAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _scheduler.StatusChanged -= OnSchedulerStatusChanged;
        _settings.Changed -= OnSettingsChanged;
        await StopAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _pollLock.Dispose();
    }

    /// <summary>Reads the remote statuses now (in local mode it does nothing). Public for tests.</summary>
    public async Task PollAsync(CancellationToken cancellationToken = default)
    {
        AllstatsSettings settings = _settings.Current;
        if (settings.Collection.Mode != CollectionMode.Remote || settings.DemoMode)
        {
            return;
        }

        await _pollLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (string source in _scheduler.GetStatuses().Select(s => s.SourceId).Where(id => IsRemote(settings, id)))
            {
                SourceStatus status;
                try
                {
                    IReadOnlyList<SyncRun> recent = await _runs.GetRecentAsync(source, RemoteSourceStatus.RecentRuns, cancellationToken).ConfigureAwait(false);
                    DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(source, cancellationToken).ConfigureAwait(false);
                    status = RemoteSourceStatus.From(source, recent, lastSuccess);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    _logger.LogWarning("Could not read the remote status of {Source}.", source);
                    continue;
                }

                bool changed;
                lock (_gate)
                {
                    changed = !_remote.TryGetValue(source, out SourceStatus? before) || before != status;
                    _remote[source] = status;
                }

                if (changed)
                {
                    Raise(status);
                }
            }
        }
        finally
        {
            _pollLock.Release();
        }
    }

    // In remote mode the sources the app does not run (every one but AI). Demonstration mode keeps everything local (off).
    private static bool IsRemote(AllstatsSettings settings, string sourceId) =>
        !settings.DemoMode && !settings.Collection.RunsInApp(sourceId);

    private SourceStatus RemoteOrIdle(string sourceId) =>
        _remote.TryGetValue(sourceId, out SourceStatus? status) ? status : new SourceStatus(sourceId, SourceState.Idle, null, null, null, null, 0);

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_gate)
            {
                _wake = wake;
            }

            try
            {
                await PollAsync(ct).ConfigureAwait(false);
                await Task.Delay(RemotePollInterval, _time, wake.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Woken by a settings change: poll again now.
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                lock (_gate)
                {
                    _wake = null;
                }
            }
        }
    }

    private void OnSchedulerStatusChanged(object? sender, SourceStatus status)
    {
        if (!IsRemote(_settings.Current, status.SourceId))
        {
            Raise(status);
        }
    }

    private void OnSettingsChanged(object? sender, AllstatsSettings settings)
    {
        // The mode may have changed: republish what each source shows now, and read the remote statuses again.
        foreach (SourceStatus status in GetStatuses())
        {
            Raise(status);
        }

        CancellationTokenSource? wake;
        lock (_gate)
        {
            wake = _wake;
        }

        try
        {
            wake?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Raise(SourceStatus status)
    {
        if (StatusChanged is null)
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
}

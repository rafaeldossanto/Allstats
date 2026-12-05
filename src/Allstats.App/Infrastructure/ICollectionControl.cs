using Allstats.Core.Collection;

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

/// <summary><see cref="ICollectionControl"/> over the real scheduler.</summary>
public sealed class SchedulerCollectionControl : ICollectionControl
{
    private readonly CollectorScheduler _scheduler;
    private int _started;

    /// <summary>Creates the adapter.</summary>
    public SchedulerCollectionControl(CollectorScheduler scheduler) => _scheduler = scheduler;

    /// <inheritdoc />
    public event EventHandler<SourceStatus>? StatusChanged
    {
        add => _scheduler.StatusChanged += value;
        remove => _scheduler.StatusChanged -= value;
    }

    /// <inheritdoc />
    public IReadOnlyList<SourceStatus> GetStatuses() => _scheduler.GetStatuses();

    /// <inheritdoc />
    public void StartOnce()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _scheduler.Start();
        }
    }

    /// <inheritdoc />
    public Task RefreshNowAsync(string? sourceId, CancellationToken cancellationToken = default)
    {
        if (sourceId is not null && !_scheduler.GetStatuses().Any(s => s.SourceId == sourceId))
        {
            return Task.CompletedTask;
        }

        return _scheduler.RefreshNowAsync(sourceId, cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync() => _started == 0 ? Task.CompletedTask : _scheduler.StopAsync();
}

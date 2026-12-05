using Allstats.App.Infrastructure;
using Allstats.Core.Collection;
using Allstats.Core.Config;

namespace Allstats.App.ViewModels;

/// <summary>A source changed state. <paramref name="CompletedSuccessfully"/> is true when a run just finished well.</summary>
/// <param name="Status">The new status.</param>
/// <param name="CompletedSuccessfully">Whether a collection just ended with success (a new <c>LastSuccessAt</c>).</param>
public sealed record StatusUpdate(SourceStatus Status, bool CompletedSuccessfully);

/// <summary>
/// Brings scheduler and settings events to the UI thread and remembers the latest status of every source.
/// Area view models subscribe here, never to the scheduler, so they can assume the UI thread.
/// </summary>
public sealed class SourceStatusHub : IDisposable
{
    private readonly ICollectionControl _control;
    private readonly ISettingsStore _settings;
    private readonly IUiDispatcher _ui;
    private readonly Dictionary<string, SourceStatus> _statuses = new(StringComparer.Ordinal);

    /// <summary>Starts listening.</summary>
    public SourceStatusHub(ICollectionControl control, ISettingsStore settings, IUiDispatcher ui)
    {
        _control = control;
        _settings = settings;
        _ui = ui;
        _control.StatusChanged += OnStatusChanged;
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>Raised on the UI thread when a source changed state.</summary>
    public event EventHandler<StatusUpdate>? StatusChanged;

    /// <summary>Raised on the UI thread when the settings changed (they decide, for example, "off" and "demonstration").</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>The latest status of every source that has reported (none until a collector is registered).</summary>
    public IReadOnlyDictionary<string, SourceStatus> Statuses => _statuses;

    /// <summary>Reads the scheduler's statuses (call on the UI thread, after the scheduler started).</summary>
    public void Load()
    {
        foreach (SourceStatus status in _control.GetStatuses())
        {
            _statuses[status.SourceId] = status;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _control.StatusChanged -= OnStatusChanged;
        _settings.Changed -= OnSettingsChanged;
    }

    private void OnStatusChanged(object? sender, SourceStatus status) => _ui.Post(() => Apply(status));

    private void OnSettingsChanged(object? sender, AllstatsSettings settings) =>
        _ui.Post(() => SettingsChanged?.Invoke(this, EventArgs.Empty));

    private void Apply(SourceStatus status)
    {
        _statuses.TryGetValue(status.SourceId, out SourceStatus? before);
        _statuses[status.SourceId] = status;
        bool succeeded = status.State == SourceState.Ok && status.LastSuccessAt is not null && status.LastSuccessAt != before?.LastSuccessAt;
        StatusChanged?.Invoke(this, new StatusUpdate(status, succeeded));
    }
}

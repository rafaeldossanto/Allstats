using Allstats.App.Infrastructure;
using Allstats.Core.Config;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>Everything an area view model needs besides its own query. Registered once in DI.</summary>
/// <param name="Hub">Scheduler and settings events on the UI thread.</param>
/// <param name="Settings">The settings.</param>
/// <param name="Time">The clock.</param>
/// <param name="Display">Hide-values state.</param>
/// <param name="Navigation">Page navigation.</param>
/// <param name="Control">"Refresh now".</param>
public sealed record AreaContext(
    SourceStatusHub Hub,
    ISettingsStore Settings,
    TimeProvider Time,
    DisplayState Display,
    NavigationState Navigation,
    ICollectionControl Control);

/// <summary>
/// An area (Finance, AI, Sites, Health): reads its overview query, shows the status of its sources and offers
/// "refresh now". It reloads when one of its sources finishes with success and whenever the shell asks (every 60 s).
/// All members assume the UI thread.
/// </summary>
public abstract partial class AreaViewModel : ObservableObject, IDisposable
{
    private readonly AreaContext _context;
    private readonly IReadOnlyList<string> _sourceIds;
    private readonly IReadOnlyList<string> _companionIds;
    private bool _refreshing;
    private bool _again;

    /// <summary>
    /// Creates the area and starts listening to its sources. <paramref name="companionIds"/> are sources whose data shows on the
    /// page too (a success reloads it, "refresh now" runs them) but which have their own status, so they do not change the pill.
    /// </summary>
    protected AreaViewModel(AppPage page, string title, IReadOnlyList<string> sourceIds, AreaContext context, IReadOnlyList<string>? companionIds = null)
    {
        Page = page;
        Title = title;
        _sourceIds = sourceIds;
        _companionIds = companionIds ?? [];
        _context = context;
        _status = AreaStatus.Evaluate(sourceIds, context.Hub.Statuses, context.Settings.Current, context.Time.GetUtcNow());
        context.Hub.StatusChanged += OnStatusChanged;
        context.Hub.SettingsChanged += OnSettingsChanged;
        context.Display.PropertyChanged += OnDisplayChanged;
    }

    /// <summary>Raised when a read failed because the database cannot be reached.</summary>
    public event EventHandler? DatabaseUnreachable;

    /// <summary>Raised on the UI thread after every read of the query, whether it worked or not.</summary>
    public event EventHandler? Refreshed;

    /// <summary>The page this area owns.</summary>
    public AppPage Page { get; }

    /// <summary>The area name.</summary>
    public string Title { get; }

    /// <summary>The state of the area's sources.</summary>
    [ObservableProperty]
    private AreaStatus _status;

    /// <summary>Whether there is anything to show (otherwise the page shows its empty state).</summary>
    [ObservableProperty]
    private bool _hasData;

    /// <summary>Whether the first read has ended (the empty state is not shown before that).</summary>
    [ObservableProperty]
    private bool _isLoaded;

    /// <summary>Whether the empty state shows: loaded, and nothing to show.</summary>
    public bool ShowEmpty => IsLoaded && !HasData;

    /// <summary>A short message when the last read failed, otherwise <c>null</c>. Never carries data.</summary>
    [ObservableProperty]
    private string? _loadError;

    /// <summary>The big number of the overview card.</summary>
    [ObservableProperty]
    private string _cardHeadline = Formatting.PtBr.Missing;

    /// <summary>What the big number is.</summary>
    [ObservableProperty]
    private string _cardCaption = string.Empty;

    /// <summary>The lines under the headline of the overview card.</summary>
    [ObservableProperty]
    private IReadOnlyList<CardLine> _cardLines = [];

    /// <summary>A short trend under the strip figure (for example "+21% vs. média de 7 dias"), or empty.</summary>
    [ObservableProperty]
    private string _cardTrend = string.Empty;

    /// <summary>How <see cref="CardTrend"/> is colored.</summary>
    [ObservableProperty]
    private Tone _cardTrendTone;

    /// <summary>The recent series drawn as a sparkline next to the strip figure; empty to draw nothing (or while values are hidden).</summary>
    [ObservableProperty]
    private IReadOnlyList<double> _cardSpark = [];

    partial void OnHasDataChanged(bool value) => OnPropertyChanged(nameof(ShowEmpty));

    partial void OnIsLoadedChanged(bool value) => OnPropertyChanged(nameof(ShowEmpty));

    /// <summary>The text of the empty state.</summary>
    public abstract string EmptyText { get; }

    /// <summary>The settings the area is read with (demonstration mode, sites...).</summary>
    protected AllstatsSettings Settings => _context.Settings.Current;

    /// <summary>The clock.</summary>
    protected TimeProvider Time => _context.Time;

    /// <summary>Hide-values state.</summary>
    protected DisplayState Display => _context.Display;

    /// <summary>Hide-values state, for the views (charts are replaced by a notice while values are hidden).</summary>
    public DisplayState Privacy => _context.Display;

    /// <summary>Whether "refresh now" does anything (it does not in demonstration mode).</summary>
    public bool CanRefreshNow => !Settings.DemoMode;

    /// <summary>Shows the Settings page.</summary>
    [RelayCommand]
    private void OpenSettings() => _context.Navigation.GoTo(AppPage.Settings);

    /// <summary>Asks the scheduler to collect the area's sources now.</summary>
    [RelayCommand]
    private async Task RefreshNowAsync()
    {
        foreach (string source in _sourceIds.Concat(_companionIds))
        {
            await _context.Control.RefreshNowAsync(source);
        }
    }

    /// <summary>Recomputes the status pill (the "há X min" text ages with the clock).</summary>
    public void UpdateStatus()
    {
        Status = AreaStatus.Evaluate(_sourceIds, _context.Hub.Statuses, Settings, Time.GetUtcNow());
        OnPropertyChanged(nameof(CanRefreshNow));
        OnCompanionStatusChanged();
    }

    /// <summary>The status of a companion source, evaluated like the pill.</summary>
    protected AreaStatus CompanionStatus(string sourceId) =>
        AreaStatus.Evaluate([sourceId], _context.Hub.Statuses, Settings, Time.GetUtcNow());

    /// <summary>Called when a companion source reports, and whenever the pill is recomputed.</summary>
    protected virtual void OnCompanionStatusChanged()
    {
    }

    /// <summary>Re-reads the query and updates the status. Overlapping calls are merged into one more read.</summary>
    public async Task RefreshAsync()
    {
        UpdateStatus();
        if (_refreshing)
        {
            _again = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _again = false;
                try
                {
                    await LoadCoreAsync();
                    LoadError = null;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // The message is dropped on purpose: it can name hosts or hold data.
                    bool unreachable = DatabaseFailure.IsUnreachable(ex);
                    LoadError = unreachable ? "Não foi possível consultar o banco." : "Não foi possível ler os dados.";
                    if (unreachable)
                    {
                        DatabaseUnreachable?.Invoke(this, EventArgs.Empty);
                    }
                }

                IsLoaded = true;
                Refreshed?.Invoke(this, EventArgs.Empty);
            }
            while (_again);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Reads the query and projects the result. Implemented by <see cref="AreaViewModel{TOverview}"/>.</summary>
    protected abstract Task LoadCoreAsync();

    /// <summary>Rebuilds the text that depends on the hide-values choice or on the clock.</summary>
    protected abstract void Reproject();

    /// <inheritdoc />
    public void Dispose()
    {
        _context.Hub.StatusChanged -= OnStatusChanged;
        _context.Hub.SettingsChanged -= OnSettingsChanged;
        _context.Display.PropertyChanged -= OnDisplayChanged;
        GC.SuppressFinalize(this);
    }

    private void OnStatusChanged(object? sender, StatusUpdate update)
    {
        if (_companionIds.Contains(update.Status.SourceId))
        {
            OnCompanionStatusChanged();
            if (update.CompletedSuccessfully)
            {
                _ = RefreshAsync();
            }

            return;
        }

        if (!_sourceIds.Contains(update.Status.SourceId))
        {
            return;
        }

        UpdateStatus();
        if (update.CompletedSuccessfully)
        {
            _ = RefreshAsync();
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => UpdateStatus();

    private void OnDisplayChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DisplayState.HideValues))
        {
            Reproject();
        }
    }
}

/// <summary>An <see cref="AreaViewModel"/> over one overview query result.</summary>
/// <typeparam name="TOverview">The overview record of the area.</typeparam>
public abstract class AreaViewModel<TOverview> : AreaViewModel
    where TOverview : class
{
    private TOverview? _last;

    /// <summary>Creates the area.</summary>
    protected AreaViewModel(AppPage page, string title, IReadOnlyList<string> sourceIds, AreaContext context, IReadOnlyList<string>? companionIds = null)
        : base(page, title, sourceIds, context, companionIds)
    {
    }

    /// <summary>The last overview read, or <c>null</c> before the first read.</summary>
    protected TOverview? Last => _last;

    /// <summary>The last overview read, for the alert rules. <c>null</c> before the first read.</summary>
    public TOverview? Snapshot => _last;

    /// <summary>Reads the overview from the query.</summary>
    protected abstract Task<TOverview> QueryAsync();

    /// <summary>Turns the overview into the properties the views bind to.</summary>
    protected abstract void Project(TOverview overview);

    /// <inheritdoc />
    protected sealed override async Task LoadCoreAsync()
    {
        TOverview overview = await QueryAsync();
        _last = overview;
        Project(overview);
    }

    /// <inheritdoc />
    protected sealed override void Reproject()
    {
        if (_last is not null)
        {
            Project(_last);
        }
    }
}

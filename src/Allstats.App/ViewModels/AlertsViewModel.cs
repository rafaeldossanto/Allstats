using Allstats.App.Infrastructure;
using Allstats.Core.Alerts;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>One alert in the list of the overview. The explanation starts hidden and opens with a click.</summary>
public sealed partial class AlertItem : ObservableObject
{
    /// <summary>Creates the item.</summary>
    /// <param name="alert">The alert from the rules.</param>
    /// <param name="page">The tab of the area it is about.</param>
    /// <param name="areaName">The name of that area.</param>
    /// <param name="tone">The color of the dot: warning or bad.</param>
    public AlertItem(AppAlert alert, AppPage page, string areaName, Tone tone)
    {
        Alert = alert;
        Page = page;
        AreaName = areaName;
        Tone = tone;
    }

    /// <summary>The alert from the rules.</summary>
    public AppAlert Alert { get; }

    /// <summary>The tab of the area it is about.</summary>
    public AppPage Page { get; }

    /// <summary>The name of that area.</summary>
    public string AreaName { get; }

    /// <summary>The color of the dot.</summary>
    public Tone Tone { get; }

    /// <summary>The headline.</summary>
    public string Title => Alert.Title;

    /// <summary>The second line.</summary>
    public string Detail => Alert.Detail;

    /// <summary>Why the alert is on and what it is about (shown only while <see cref="IsExpanded"/>).</summary>
    public string Explanation => Alert.Explanation;

    /// <summary>Whether there is an explanation to open.</summary>
    public bool HasExplanation => Alert.Explanation.Length > 0;

    /// <summary>The label of the button that opens the area.</summary>
    public string OpenText => "Abrir " + AreaName;

    /// <summary>Whether the explanation is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool _isExpanded;

    /// <summary>The label of the link that opens or closes the explanation.</summary>
    public string ToggleText => IsExpanded ? "Ocultar detalhes" : "Ver detalhes";
}

/// <summary>
/// The alerts: runs the rules over what the area view models last read and over the source statuses, shows the list on the
/// overview, puts the count on the tray icon and pops a notification when a new alert appears. All members assume the UI thread.
/// </summary>
public sealed partial class AlertsViewModel : ObservableObject, IDisposable
{
    /// <summary>The title of every notification.</summary>
    public const string NotificationTitle = "Allstats";

    private readonly FinanceViewModel _finance;
    private readonly AiViewModel _ai;
    private readonly SitesViewModel _sites;
    private readonly HealthViewModel _health;
    private readonly SourceStatusHub _hub;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly IReadOnlyList<ICollector> _collectors;
    private readonly IAlertSink _sink;
    private readonly NavigationState _navigation;
    private readonly AlertTracker _tracker = new();
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private bool _lastDemo;
    private bool _bound;

    /// <summary>Creates the alerts and starts listening to the areas and the sources.</summary>
    public AlertsViewModel(
        FinanceViewModel finance,
        AiViewModel ai,
        SitesViewModel sites,
        HealthViewModel health,
        SourceStatusHub hub,
        ISettingsStore settings,
        TimeProvider time,
        IEnumerable<ICollector> collectors,
        IAlertSink sink,
        NavigationState navigation)
    {
        _finance = finance;
        _ai = ai;
        _sites = sites;
        _health = health;
        _hub = hub;
        _settings = settings;
        _time = time;
        _collectors = collectors.ToList();
        _sink = sink;
        _navigation = navigation;
        _lastDemo = settings.Current.DemoMode;

        foreach (AreaViewModel area in new AreaViewModel[] { finance, ai, sites, health })
        {
            area.Refreshed += OnChanged;
        }

        hub.StatusChanged += OnStatusChanged;
        hub.SettingsChanged += OnSettingsChanged;
        _bound = true;
    }

    /// <summary>The alerts now, most urgent first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlerts), nameof(HasNoAlerts), nameof(Count), nameof(Summary))]
    private IReadOnlyList<AlertItem> _items = [];

    /// <summary>Whether there is any alert.</summary>
    public bool HasAlerts => Items.Count > 0;

    /// <summary>Whether the list is empty (the page says everything is fine).</summary>
    public bool HasNoAlerts => Items.Count == 0;

    /// <summary>How many alerts there are.</summary>
    public int Count => Items.Count;

    /// <summary>The heading of the list: "Alertas (2)".</summary>
    public string Summary => Items.Count == 0 ? "Alertas" : $"Alertas ({Items.Count})";

    /// <summary>Runs the rules again. Cheap and pure, so it runs on every read and every status change.</summary>
    public void Recompute()
    {
        AllstatsSettings settings = _settings.Current;
        if (settings.DemoMode != _lastDemo)
        {
            // The alerts of the real database and of the synthetic one are unrelated: start the "new" bookkeeping over.
            _lastDemo = settings.DemoMode;
            _tracker.Reset();
        }

        var intervals = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        foreach (ICollector collector in _collectors)
        {
            intervals[collector.SourceId] = settings.EffectiveInterval(collector.SourceId, collector.DefaultInterval);
        }

        var input = new AlertInput(_finance.Snapshot, _ai.Snapshot, _sites.Snapshot, _hub.Statuses, intervals);
        IReadOnlyList<AppAlert> alerts = AlertEvaluator.Evaluate(input, settings, _time);
        IReadOnlyList<AppAlert> added = _tracker.Update(alerts);

        // The list is rebuilt on every read: an explanation the user opened stays open while its alert lasts.
        _expanded.IntersectWith(alerts.Select(a => a.Key));
        Items = alerts.Select(a =>
        {
            AlertItem item = ToItem(a);
            item.IsExpanded = _expanded.Contains(a.Key);
            return item;
        }).ToList();
        _sink.SetAlertCount(alerts.Count);

        // The tracker always advances, so switching notifications on later does not dump the alerts that were already there.
        // Demonstration data is not the owner's, so it never pops a notification.
        if (added.Count > 0 && settings.Alerts.NotificationsEnabled && !settings.DemoMode)
        {
            _sink.Notify(NotificationTitle, NotificationText(added));
        }
    }

    /// <summary>The text of the notification for the new alerts: one generic sentence, or just a count. Never a value or a name.</summary>
    public static string NotificationText(IReadOnlyList<AppAlert> added) =>
        added.Count == 1 ? added[0].NotificationText : $"{added.Count} alertas novos. Abra o Allstats para ver.";

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_bound)
        {
            return;
        }

        _bound = false;
        foreach (AreaViewModel area in new AreaViewModel[] { _finance, _ai, _sites, _health })
        {
            area.Refreshed -= OnChanged;
        }

        _hub.StatusChanged -= OnStatusChanged;
        _hub.SettingsChanged -= OnSettingsChanged;
    }

    /// <summary>Opens or closes the explanation of an alert.</summary>
    [RelayCommand]
    private void ToggleDetails(AlertItem item)
    {
        item.IsExpanded = !item.IsExpanded;
        if (item.IsExpanded)
        {
            _expanded.Add(item.Alert.Key);
        }
        else
        {
            _expanded.Remove(item.Alert.Key);
        }
    }

    /// <summary>Opens the tab of the area an alert is about.</summary>
    [RelayCommand]
    private void Open(AlertItem item) => _navigation.GoTo(item.Page);

    private static AlertItem ToItem(AppAlert alert)
    {
        AppPage page = alert.Area switch
        {
            AlertArea.Finance => AppPage.Finance,
            AlertArea.Ai => AppPage.Ai,
            AlertArea.Sites => AppPage.Sites,
            _ => AppPage.Health,
        };
        return new AlertItem(alert, page, AlertEvaluator.AreaName(alert.Area), alert.Severity == AlertSeverity.Critical ? Tone.Bad : Tone.Warning);
    }

    private void OnChanged(object? sender, EventArgs e) => Recompute();

    private void OnStatusChanged(object? sender, StatusUpdate update) => Recompute();

    private void OnSettingsChanged(object? sender, EventArgs e) => Recompute();
}

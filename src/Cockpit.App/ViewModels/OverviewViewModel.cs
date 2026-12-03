using CommunityToolkit.Mvvm.Input;

namespace Cockpit.App.ViewModels;

/// <summary>The overview page: one card per area, each a view of that area's view model.</summary>
public sealed partial class OverviewViewModel
{
    private readonly NavigationState _navigation;

    /// <summary>Creates the page.</summary>
    public OverviewViewModel(
        FinanceViewModel finance, AiViewModel ai, SitesViewModel sites, HealthViewModel health, AlertsViewModel alerts, NavigationState navigation,
        ActivityViewModel? activity = null)
    {
        _navigation = navigation;
        Alerts = alerts;
        Activity = activity;
        Areas = [finance, ai, sites, health];
    }

    /// <summary>The alerts list above the cards.</summary>
    public AlertsViewModel Alerts { get; }

    /// <summary>The GitHub-style calendar of tokens and spending (<c>null</c> in tests that do not need it).</summary>
    public ActivityViewModel? Activity { get; }

    /// <summary>The areas, in display order. The strip at the top and the cards below both show them.</summary>
    public IReadOnlyList<AreaViewModel> Areas { get; }

    /// <summary>Opens the page of an area.</summary>
    [RelayCommand]
    private void Open(AreaViewModel area) => _navigation.GoTo(area.Page);
}

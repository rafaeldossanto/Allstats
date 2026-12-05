using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>The overview page: one card per area, each a view of that area's view model.</summary>
public sealed partial class OverviewViewModel
{
    private readonly NavigationState _navigation;

    /// <summary>Creates the page.</summary>
    public OverviewViewModel(
        FinanceViewModel finance, AiViewModel ai, SitesViewModel sites, HealthViewModel health, AlertsViewModel alerts, NavigationState navigation,
        ActivityViewModel? activity = null, AgendaViewModel? agenda = null)
    {
        _navigation = navigation;
        Alerts = alerts;
        Activity = activity;
        Agenda = agenda;
        Areas = [finance, ai, sites, health];
        Strip = [finance, ai, sites, health, health.Sleep];
    }

    /// <summary>The figures at the top: one per area, then last night's sleep.</summary>
    public IReadOnlyList<object> Strip { get; }

    /// <summary>The alerts list above the cards.</summary>
    public AlertsViewModel Alerts { get; }

    /// <summary>The GitHub-style calendar of tokens and spending (<c>null</c> in tests that do not need it).</summary>
    public ActivityViewModel? Activity { get; }

    /// <summary>The "Próximos dias" card beside the alerts (<c>null</c> in tests that do not need it).</summary>
    public AgendaViewModel? Agenda { get; }

    /// <summary>The areas, in display order. The strip at the top and the cards below both show them.</summary>
    public IReadOnlyList<AreaViewModel> Areas { get; }

    /// <summary>Opens the page of an area.</summary>
    [RelayCommand]
    private void Open(object item)
    {
        if (item is AreaViewModel area)
        {
            _navigation.GoTo(area.Page);
        }
        else if (item is StripTile tile)
        {
            _navigation.GoTo(tile.Page);
        }
    }
}

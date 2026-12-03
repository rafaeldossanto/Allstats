using CommunityToolkit.Mvvm.Input;

namespace Cockpit.App.ViewModels;

/// <summary>The overview page: one card per area, each a view of that area's view model.</summary>
public sealed partial class OverviewViewModel
{
    private readonly NavigationState _navigation;

    /// <summary>Creates the page.</summary>
    public OverviewViewModel(FinanceViewModel finance, AiViewModel ai, SitesViewModel sites, HealthViewModel health, NavigationState navigation)
    {
        _navigation = navigation;
        Areas = [finance, ai, sites, health];
    }

    /// <summary>The areas, in display order.</summary>
    public IReadOnlyList<AreaViewModel> Areas { get; }

    /// <summary>Opens the page of an area.</summary>
    [RelayCommand]
    private void Open(AreaViewModel area) => _navigation.GoTo(area.Page);
}

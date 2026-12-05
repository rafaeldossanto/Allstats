using CommunityToolkit.Mvvm.ComponentModel;

namespace Allstats.App.ViewModels;

/// <summary>The page being shown. A singleton shared by the shell and the pages that link to Settings.</summary>
public sealed partial class NavigationState : ObservableObject
{
    [ObservableProperty]
    private AppPage _current = AppPage.Overview;

    /// <summary>Shows a page.</summary>
    public void GoTo(AppPage page) => Current = page;
}

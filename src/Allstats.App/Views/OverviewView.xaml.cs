using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Allstats.App.ViewModels;

namespace Allstats.App.Views;

/// <summary>The overview page.</summary>
public partial class OverviewView : UserControl
{
    /// <summary>Creates the page.</summary>
    public OverviewView() => InitializeComponent();

    private void OnCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AreaViewModel or StripTile } element && DataContext is OverviewViewModel overview)
        {
            overview.OpenCommand.Execute(element.DataContext);
        }
    }
}

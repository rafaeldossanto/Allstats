using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using Cockpit.App.ViewModels;

namespace Cockpit.App.Controls;

/// <summary>
/// The icon and the accent colour of an area: the round badge of its cards and of the navigation. Colour stays in these
/// small marks; cards and text keep the neutral night-blue theme.
/// </summary>
public static class AreaLook
{
    /// <summary>The area a bound object stands for: an <see cref="AppPage"/>, a nav item, an area or a strip tile.</summary>
    public static string KeyOf(object? item) => item switch
    {
        StripTile { Title: "Sono" } => "Sleep",
        StripTile tile => KeyOf(tile.Page),
        AreaViewModel area => KeyOf(area.Page),
        NavItem nav => KeyOf(nav.Page),
        AppPage.Finance => "Finance",
        AppPage.Ai => "Ai",
        AppPage.Sites => "Sites",
        AppPage.Health => "Health",
        AppPage.Settings => "Settings",
        AppPage.Overview => "Overview",
        _ => "Neutral",
    };

    /// <summary>The icon glyph (Segoe Fluent Icons / Segoe MDL2 Assets code point) of an area key.</summary>
    public static string Glyph(string key) => key switch
    {
        "Overview" => "",  // Home
        "Finance" => "",   // PaymentCard
        "Ai" => "",        // LightningBolt
        "Sites" => "",     // Globe
        "Health" => "",    // HeartFill
        "Sleep" => "",     // QuietHours (moon)
        "Settings" => "",  // Setting
        _ => "",           // Info
    };

    /// <summary>The resource key of the accent brush of an area key.</summary>
    public static string BrushKey(string key) => key switch
    {
        "Finance" => "FinanceBrush",
        "Ai" => "AiBrush",
        "Sites" => "SitesBrush",
        "Health" => "HealthBrush",
        "Sleep" => "SleepBrush",
        "Overview" => "AccentBrush",
        _ => "NeutralBrush",
    };
}

/// <summary>An area (see <see cref="AreaLook.KeyOf"/>) to its icon glyph.</summary>
public sealed class AreaGlyphConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => AreaLook.Glyph(AreaLook.KeyOf(value));

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>An area to its accent brush.</summary>
public sealed class AreaAccentConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Brushes.Get(AreaLook.BrushKey(AreaLook.KeyOf(value)));

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>An area to its accent colour, as a <see cref="Color"/> (for the sparkline).</summary>
public sealed class AreaTintConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Brushes.Get(AreaLook.BrushKey(AreaLook.KeyOf(value))) is SolidColorBrush brush ? brush.Color : Colors.Gray;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using Allstats.App.ViewModels;

namespace Allstats.App.Controls;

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

/// <summary>
/// An area to the background of its headline card: the solid dark card with a faint wash of the area's accent in the
/// top-left corner, fading out before the middle. Brushes are built once per area.
/// </summary>
public sealed class AreaGradientConverter : IValueConverter
{
    private readonly Dictionary<string, Brush> _cache = new(StringComparer.Ordinal);

    /// <summary>How strong the wash is at the corner (alpha, 0 to 255).</summary>
    public const byte WashAlpha = 0x38;

    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string key = AreaLook.KeyOf(value);
        if (_cache.TryGetValue(key, out Brush? cached))
        {
            return cached;
        }

        Color accent = Brushes.Get(AreaLook.BrushKey(key)) is SolidColorBrush a ? a.Color : Colors.Gray;
        Color card = Brushes.Get("SolidCardBrush") is SolidColorBrush c ? c.Color : Colors.Black;
        var brush = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 1) };
        brush.GradientStops.Add(new GradientStop(Blend(card, accent, WashAlpha), 0));
        brush.GradientStops.Add(new GradientStop(card, 0.55));
        brush.GradientStops.Add(new GradientStop(card, 1));
        brush.Freeze();
        _cache[key] = brush;
        return brush;
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    /// <summary><paramref name="top"/> laid over <paramref name="bottom"/> with <paramref name="alpha"/>, as an opaque colour.</summary>
    public static Color Blend(Color bottom, Color top, byte alpha)
    {
        double a = alpha / 255.0;
        byte Mix(byte b, byte t) => (byte)Math.Round((b * (1 - a)) + (t * a));
        return Color.FromRgb(Mix(bottom.R, top.R), Mix(bottom.G, top.G), Mix(bottom.B, top.B));
    }
}

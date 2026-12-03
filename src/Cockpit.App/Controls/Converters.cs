using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Cockpit.App.ViewModels;

namespace Cockpit.App.Controls;

/// <summary>Visible when the bound bool is <c>false</c>.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the bound enum value's name equals the converter parameter.</summary>
public sealed class EnumEqualsVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the bound text is not empty.</summary>
public sealed class StringNotEmptyVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Visible when the bound value is not <c>null</c>.</summary>
public sealed class NotNullVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Looks up a theme brush by key.</summary>
internal static class Brushes
{
    public static Brush Get(string key) => (Brush)Application.Current.Resources[key];
}

/// <summary><see cref="Tone"/> to a text brush.</summary>
public sealed class ToneBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Brushes.Get(value switch
    {
        Tone.Good => "GoodBrush",
        Tone.Warning => "WarnBrush",
        Tone.Bad => "BadBrush",
        Tone.Accent => "BlueBrush",
        _ => "TextBrush",
    });

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary><see cref="AreaStatusKind"/> to a pill color.</summary>
public sealed class AreaStatusBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Brushes.Get(value switch
    {
        AreaStatusKind.Ok => "GoodBrush",
        AreaStatusKind.Running => "BlueBrush",
        AreaStatusKind.Error => "BadBrush",
        AreaStatusKind.NotConfigured => "WarnBrush",
        AreaStatusKind.Demo => "AccentBrush",
        _ => "MutedBrush",
    });

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary><see cref="SiteState"/> to the color of the dot.</summary>
public sealed class SiteStateBrushConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Brushes.Get(value switch
    {
        SiteState.Up => "GoodBrush",
        SiteState.Down => "BadBrush",
        _ => "MutedBrush",
    });

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// The colour of a square of the activity calendar (<see cref="ActivityCell"/> or <see cref="ActivityLegendCell"/>):
/// an empty square for level 0, then blue (tokens) or sky blue (spending) getting stronger up to the last level.
/// </summary>
public sealed class ActivityBrushConverter : IValueConverter
{
    private static readonly byte[] Alphas = [0x48, 0x80, 0xB8, 0xFF];
    private static readonly Brush Empty = Freeze(new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2B)));
    private static readonly Brush[] Blue = Scale(Color.FromRgb(0x3D, 0x5A, 0xFE));
    private static readonly Brush[] Sky = Scale(Color.FromRgb(0x38, 0xBD, 0xF8));

    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        (int level, ActivityMetric metric) = value switch
        {
            ActivityCell cell => (cell.Level, cell.Metric),
            ActivityLegendCell legend => (legend.Level, legend.Metric),
            _ => (0, ActivityMetric.Tokens),
        };
        if (level <= 0)
        {
            return Empty;
        }

        Brush[] scale = metric == ActivityMetric.Spending ? Sky : Blue;
        return scale[Math.Min(level, scale.Length) - 1];
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    private static Brush[] Scale(Color color) =>
        Alphas.Select(a => Freeze(new SolidColorBrush(Color.FromArgb(a, color.R, color.G, color.B)))).ToArray();

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}

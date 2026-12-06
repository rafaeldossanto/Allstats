using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Allstats.App.ViewModels;

namespace Allstats.App.Controls;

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
/// an empty square for level 0, then the app's blue getting stronger up to the last level.
/// </summary>
public sealed class ActivityBrushConverter : IValueConverter
{
    private static readonly byte[] Alphas = [0x48, 0x80, 0xB8, 0xFF];
    private static readonly Brush Empty = Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x2A, 0x3C)));
    private static readonly Color BlueColor = Color.FromRgb(0x3D, 0x5A, 0xFE);
    private static readonly Color SpendingColor = Color.FromRgb(0xEF, 0x44, 0x44); // red, fuller than the alert red so spending does not read as a warning
    private static readonly Brush[] Blue = Scale(BlueColor);
    private static readonly Dictionary<(int, int), Brush> Split = [];

    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        // Both at once: the square is cut on the diagonal, tokens (blue) top left, spending (red) bottom right.
        switch (value)
        {
            case ActivityCell { Metric: ActivityMetric.Both } both:
                return SplitBrush(both.Level, both.SpendingLevel);
            case ActivityLegendCell { Metric: ActivityMetric.Both } key:
                return SplitBrush(key.Level, key.Level);
        }

        int level = value switch
        {
            ActivityCell cell => cell.Level,
            ActivityLegendCell legend => legend.Level,
            _ => 0,
        };
        if (level <= 0)
        {
            return Empty;
        }

        return Blue[Math.Min(level, Blue.Length) - 1];
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    private static Brush SplitBrush(int tokens, int spending)
    {
        if (tokens <= 0 && spending <= 0)
        {
            return Empty;
        }

        if (!Split.TryGetValue((tokens, spending), out Brush? brush))
        {
            Color top = Shade(BlueColor, tokens);
            Color bottom = Shade(SpendingColor, spending);
            brush = Freeze(new LinearGradientBrush(
                [new GradientStop(top, 0), new GradientStop(top, 0.5), new GradientStop(bottom, 0.5), new GradientStop(bottom, 1)],
                new Point(0, 0),
                new Point(1, 1)));
            Split[(tokens, spending)] = brush;
        }

        return brush;
    }

    private static Color Shade(Color color, int level) => level <= 0
        ? ((SolidColorBrush)Empty).Color
        : Color.FromArgb(Alphas[Math.Min(level, Alphas.Length) - 1], color.R, color.G, color.B);

    private static Brush[] Scale(Color color) =>
        Alphas.Select(a => Freeze(new SolidColorBrush(Color.FromArgb(a, color.R, color.G, color.B)))).ToArray();

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}

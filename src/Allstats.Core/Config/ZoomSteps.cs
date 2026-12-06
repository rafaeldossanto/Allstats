using System.Globalization;

namespace Allstats.Core.Config;

/// <summary>The window zoom levels, as a web browser offers them (Ctrl + mouse wheel, Ctrl + "+" / "-" / "0").</summary>
public static class ZoomSteps
{
    /// <summary>The normal size.</summary>
    public const double Default = 1.0;

    /// <summary>The levels, smallest first.</summary>
    public static IReadOnlyList<double> Levels { get; } = [0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0];

    /// <summary>The smallest level.</summary>
    public static double Min => Levels[0];

    /// <summary>The largest level.</summary>
    public static double Max => Levels[^1];

    /// <summary>The level nearest to <paramref name="zoom"/>; <see cref="Default"/> when it is not a finite number.</summary>
    public static double Nearest(double zoom) =>
        double.IsFinite(zoom) ? Levels.MinBy(level => Math.Abs(level - zoom)) : Default;

    /// <summary>The next larger level, or <see cref="Max"/> when already there.</summary>
    public static double In(double zoom)
    {
        double current = Nearest(zoom);
        return Levels.FirstOrDefault(level => level > current, Max);
    }

    /// <summary>The next smaller level, or <see cref="Min"/> when already there.</summary>
    public static double Out(double zoom)
    {
        double current = Nearest(zoom);
        return Levels.LastOrDefault(level => level < current, Min);
    }

    /// <summary>The level as a percentage for the screen, for example <c>110%</c>.</summary>
    public static string Percent(double zoom) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Round(Nearest(zoom) * 100):0}%");
}

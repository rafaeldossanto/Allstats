namespace Allstats.App.ViewModels;

/// <summary>The colors of the chart series, in order (the Wallet palette).</summary>
public static class Palette
{
    /// <summary>The series colors.</summary>
    public static IReadOnlyList<string> Series { get; } = ["#3D5AFE", "#8C9EFF", "#F472B6", "#22D3EE", "#FB923C", "#A78BFA", "#94A3B8"];

    /// <summary>The color of the series at <paramref name="index"/>, cycling.</summary>
    public static string At(int index) => Series[index % Series.Count];
}

/// <summary>How a value should be colored.</summary>
public enum Tone
{
    /// <summary>Normal text.</summary>
    Neutral,

    /// <summary>Income, good news.</summary>
    Good,

    /// <summary>Attention.</summary>
    Warning,

    /// <summary>Debt, bad news.</summary>
    Bad,

    /// <summary>The blue accent (limit meters up to 70%).</summary>
    Accent,
}

/// <summary>One line of an overview card.</summary>
/// <param name="Label">What it is.</param>
/// <param name="Value">The value, already formatted (and masked when values are hidden).</param>
/// <param name="Tone">How to color the value.</param>
public sealed record CardLine(string Label, string Value, Tone Tone = Tone.Neutral);

/// <summary>One series of a chart.</summary>
/// <param name="Name">Legend and tooltip name.</param>
/// <param name="Values">One value per label; <c>null</c> is a gap.</param>
/// <param name="Color">Hex color.</param>
public sealed record ChartSeries(string Name, IReadOnlyList<double?> Values, string Color);

/// <summary>What a chart control draws. View models build it; the controls turn it into LiveCharts series.</summary>
/// <param name="Labels">The X axis labels (days or categories).</param>
/// <param name="Series">The series.</param>
/// <param name="Format">Formats a value for the Y axis (short).</param>
/// <param name="FormatDetail">Formats a value for the tooltip (precise); <see cref="Format"/> when <c>null</c>.</param>
/// <param name="ZeroBased">Whether the Y axis starts at zero (not for net worth, where the variation is what matters).</param>
public sealed record ChartModel(
    IReadOnlyList<string> Labels,
    IReadOnlyList<ChartSeries> Series,
    Func<double, string> Format,
    Func<double, string>? FormatDetail = null,
    bool ZeroBased = true)
{
    /// <summary>A chart with nothing to draw.</summary>
    public static ChartModel Empty { get; } = new([], [], v => v.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Whether there is at least one value to draw.</summary>
    public bool HasValues => Series.Any(s => s.Values.Any(v => v.HasValue));
}

/// <summary>The small mark beside a step that takes a while: nothing, a spinner, or a green check once done.</summary>
public enum WorkMark
{
    /// <summary>No mark.</summary>
    None,

    /// <summary>A spinner: the step is running.</summary>
    Working,

    /// <summary>A green check in a circle: the step finished well.</summary>
    Done,
}

using System.Windows;
using System.Windows.Controls;
using Allstats.App.ViewModels;
using LiveChartsCore;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using SkiaSharp;

namespace Allstats.App.Controls;

/// <summary>
/// Draws a <see cref="ChartModel"/> with LiveCharts: lines for daily series (net worth, health, visits) and
/// columns for comparisons (spending by category, tokens per day). The view models stay free of chart types.
/// </summary>
public sealed class ChartView : UserControl
{
    private static readonly SKColor Muted = SKColor.Parse("#A3B0C2");
    private static readonly SKColor Grid = SKColor.Parse("#22324A");

    /// <summary>What to draw.</summary>
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(ChartModel), typeof(ChartView), new PropertyMetadata(null, (d, _) => ((ChartView)d).Rebuild()));

    /// <summary>Whether to draw columns instead of lines.</summary>
    public static readonly DependencyProperty IsColumnsProperty = DependencyProperty.Register(
        nameof(IsColumns), typeof(bool), typeof(ChartView), new PropertyMetadata(false, (d, _) => ((ChartView)d).Rebuild()));

    /// <summary>Whether to show a "values hidden" notice instead of the chart.</summary>
    public static readonly DependencyProperty IsMaskedProperty = DependencyProperty.Register(
        nameof(IsMasked), typeof(bool), typeof(ChartView), new PropertyMetadata(false, (d, _) => ((ChartView)d).ApplyMask()));

    /// <summary>Whether a chart with several series shows its legend (off where the page names the series itself, such as a table).</summary>
    public static readonly DependencyProperty ShowsLegendProperty = DependencyProperty.Register(
        nameof(ShowsLegend), typeof(bool), typeof(ChartView), new PropertyMetadata(true, (d, _) => ((ChartView)d).Rebuild()));

    private readonly CartesianChart _chart = new()
    {
        LegendPosition = LiveChartsCore.Measure.LegendPosition.Hidden,
        AnimationsSpeed = TimeSpan.FromMilliseconds(250),
    };

    /// <summary>
    /// 190 px is the default height, not a value set in the constructor: a local value would beat the height a template
    /// gives the chart (the per-AI cards, the health metric chart), and they would all stay at 190.
    /// </summary>
    static ChartView() => HeightProperty.OverrideMetadata(typeof(ChartView), new FrameworkPropertyMetadata(190.0));

    /// <summary>Creates the chart.</summary>
    public ChartView()
    {
        _chart.Background = System.Windows.Media.Brushes.Transparent; // the card behind shows through
        Content = _chart;
    }

    /// <summary>Whether to show a "values hidden" notice instead of the chart.</summary>
    public bool IsMasked
    {
        get => (bool)GetValue(IsMaskedProperty);
        set => SetValue(IsMaskedProperty, value);
    }

    /// <summary>What to draw.</summary>
    public ChartModel? Model
    {
        get => (ChartModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <summary>Whether to draw columns instead of lines.</summary>
    public bool IsColumns
    {
        get => (bool)GetValue(IsColumnsProperty);
        set => SetValue(IsColumnsProperty, value);
    }

    /// <summary>Whether a chart with several series shows its legend.</summary>
    public bool ShowsLegend
    {
        get => (bool)GetValue(ShowsLegendProperty);
        set => SetValue(ShowsLegendProperty, value);
    }

    private void ApplyMask()
    {
        Content = IsMasked
            ? new TextBlock
            {
                Text = "•••• valores ocultos ••••",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (System.Windows.Media.Brush)Application.Current.Resources["MutedBrush"],
            }
            : _chart;
    }

    private void Rebuild()
    {
        ChartModel? model = Model;
        if (model is null || model.Series.Count == 0)
        {
            _chart.Series = [];
            return;
        }

        Func<double, string> axisFormat = model.Format;
        Func<double, string> tipFormat = model.FormatDetail ?? model.Format;
        bool columns = IsColumns;
        bool legend = ShowsLegend && model.Series.Count > 1;

        // Without a single value the chart library picks an arbitrary range and draws the day labels out of place:
        // pin the axis to the labels so an empty chart still reads left to right, oldest to newest.
        bool empty = model.Series.All(series => series.Values.All(value => value is null));
        double? xMin = empty ? (columns ? -0.5 : 0) : null;
        double? xMax = empty ? Math.Max(0, model.Labels.Count - 1) + (columns ? 0.5 : 0) : null;

        _chart.LegendPosition = legend ? LiveChartsCore.Measure.LegendPosition.Bottom : LiveChartsCore.Measure.LegendPosition.Hidden;
        _chart.LegendTextPaint = new SolidColorPaint(Muted);
        _chart.LegendTextSize = 12;

        _chart.Series = model.Series.Select(s => columns ? Column(s, tipFormat) : Line(s, tipFormat)).ToArray();
        _chart.XAxes =
        [
            new Axis
            {
                Labeler = value => Label(model.Labels, value),
                LabelsPaint = new SolidColorPaint(Muted),
                TextSize = 11,
                SeparatorsPaint = null,
                MinStep = columns ? 1 : Math.Max(1, Math.Ceiling(model.Labels.Count / 6.0)),
                ForceStepToMin = true,
                MinLimit = xMin,
                MaxLimit = xMax,
            },
        ];
        _chart.YAxes =
        [
            new Axis
            {
                Labeler = axisFormat,
                LabelsPaint = new SolidColorPaint(Muted),
                TextSize = 11,
                SeparatorsPaint = new SolidColorPaint(Grid) { StrokeThickness = 1 },
                MinLimit = columns || model.ZeroBased ? 0 : null,
            },
        ];
    }

    private static string Label(IReadOnlyList<string> labels, double value)
    {
        int index = (int)Math.Round(value);
        return index >= 0 && index < labels.Count ? labels[index] : string.Empty;
    }

    private static ISeries Line(ChartSeries s, Func<double, string> format)
    {
        SKColor color = SKColor.Parse(s.Color);
        return new LineSeries<double?>
        {
            Name = s.Name,
            Values = s.Values.ToArray(),
            Stroke = new SolidColorPaint(color) { StrokeThickness = 2.5f },
            Fill = new SolidColorPaint(color.WithAlpha(40)),
            GeometrySize = 0,
            GeometryStroke = null,
            GeometryFill = null,
            LineSmoothness = 0.35,
            YToolTipLabelFormatter = point => format(point.Coordinate.PrimaryValue),
        };
    }

    private static ISeries Column(ChartSeries s, Func<double, string> format)
    {
        SKColor color = SKColor.Parse(s.Color);
        return new ColumnSeries<double?>
        {
            Name = s.Name,
            Values = s.Values.ToArray(),
            Fill = new SolidColorPaint(color),
            Stroke = null,
            Rx = 4,
            Ry = 4,
            MaxBarWidth = 36,
            YToolTipLabelFormatter = point => format(point.Coordinate.PrimaryValue),
        };
    }
}

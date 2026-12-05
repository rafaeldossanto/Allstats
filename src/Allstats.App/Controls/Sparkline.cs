using System.Windows;
using System.Windows.Media;

namespace Allstats.App.Controls;

/// <summary>
/// A small line chart without axes: the series scaled to the control, a soft fill under it and a dot on the last value.
/// Draws nothing with fewer than two values.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    /// <summary>The values, oldest first.</summary>
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The line color.</summary>
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Color), typeof(Sparkline),
        new FrameworkPropertyMetadata(Color.FromRgb(0x3D, 0x5A, 0xFE), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The values, oldest first.</summary>
    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>The line color.</summary>
    public Color Stroke
    {
        get => (Color)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        IReadOnlyList<double>? values = Values;
        double width = ActualWidth;
        double height = ActualHeight;
        if (values is null || values.Count < 2 || width <= 4 || height <= 4)
        {
            return;
        }

        const double pad = 3;
        double min = values.Min();
        double max = values.Max();
        double range = max - min;
        var points = new Point[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            double x = pad + ((width - (2 * pad)) * i / (values.Count - 1));
            double t = range <= 0 ? 0.5 : (values[i] - min) / range;
            points[i] = new Point(x, height - pad - ((height - (2 * pad)) * t));
        }

        var line = new StreamGeometry();
        using (StreamGeometryContext context = line.Open())
        {
            context.BeginFigure(points[0], false, false);
            context.PolyLineTo(points[1..], true, true);
        }

        line.Freeze();

        var area = new StreamGeometry();
        using (StreamGeometryContext context = area.Open())
        {
            context.BeginFigure(new Point(points[0].X, height), true, true);
            context.PolyLineTo([.. points, new Point(points[^1].X, height)], false, true);
        }

        area.Freeze();

        Color stroke = Stroke;
        var fill = new LinearGradientBrush(Color.FromArgb(0x55, stroke.R, stroke.G, stroke.B), Color.FromArgb(0x00, stroke.R, stroke.G, stroke.B), 90);
        fill.Freeze();
        var pen = new Pen(new SolidColorBrush(stroke), 1.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();

        drawingContext.DrawGeometry(fill, null, area);
        drawingContext.DrawGeometry(null, pen, line);
        drawingContext.DrawEllipse(new SolidColorBrush(stroke), null, points[^1], 2.6, 2.6);
    }
}

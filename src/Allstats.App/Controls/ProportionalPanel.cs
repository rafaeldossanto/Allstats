using System.Windows;
using System.Windows.Controls;

namespace Allstats.App.Controls;

/// <summary>
/// Lays its children out in one row, each as wide as its share of the total <see cref="WeightProperty"/> (a stacked bar).
/// Children without a weight get none of the width.
/// </summary>
public sealed class ProportionalPanel : Panel
{
    /// <summary>The share of a child: any non-negative number, relative to the other children's.</summary>
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached(
        "Weight", typeof(double), typeof(ProportionalPanel),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsParentArrange | FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>Gets a child's weight.</summary>
    public static double GetWeight(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (double)element.GetValue(WeightProperty);
    }

    /// <summary>Sets a child's weight.</summary>
    public static void SetWeight(DependencyObject element, double value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(WeightProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, double.IsInfinity(availableSize.Height) ? height : availableSize.Height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        double total = InternalChildren.Cast<UIElement>().Sum(c => Math.Max(0, GetWeight(c)));
        double x = 0;
        foreach (UIElement child in InternalChildren)
        {
            double width = total > 0 ? finalSize.Width * Math.Max(0, GetWeight(child)) / total : 0;
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }

        return finalSize;
    }
}

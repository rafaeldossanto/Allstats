using System.Windows;
using System.Windows.Controls;

namespace Allstats.App.Controls;

/// <summary>
/// Two-way binding for <see cref="PasswordBox"/> (which has no bindable value). Used for secrets: the view model
/// clears the bound text right after saving, which clears the box.
/// </summary>
public static class PasswordBoxAssist
{
    /// <summary>
    /// The bound text. The default is <c>null</c>, not empty: the box starts listening to typing when the bound value
    /// first arrives, and the view models start with an empty string, which would not count as a change from an empty default.
    /// </summary>
    public static readonly DependencyProperty BoundPasswordProperty = DependencyProperty.RegisterAttached(
        "BoundPassword", typeof(string), typeof(PasswordBoxAssist),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

    private static readonly DependencyProperty UpdatingProperty = DependencyProperty.RegisterAttached(
        "Updating", typeof(bool), typeof(PasswordBoxAssist), new PropertyMetadata(false));

    /// <summary>Gets the bound text.</summary>
    public static string GetBoundPassword(DependencyObject element) => (string?)element.GetValue(BoundPasswordProperty) ?? string.Empty;

    /// <summary>Sets the bound text.</summary>
    public static void SetBoundPassword(DependencyObject element, string? value) => element.SetValue(BoundPasswordProperty, value);

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        box.PasswordChanged -= OnPasswordChanged;
        if (!(bool)box.GetValue(UpdatingProperty))
        {
            box.Password = e.NewValue as string ?? string.Empty;
        }

        box.PasswordChanged += OnPasswordChanged;
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetValue(UpdatingProperty, true);
        SetBoundPassword(box, box.Password);
        box.SetValue(UpdatingProperty, false);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Allstats.App.ViewModels;

namespace Allstats.App.Controls;

/// <summary>Shows a <see cref="WorkMark"/>: nothing, a turning arc, or a green check that pops in.</summary>
public partial class StatusMark : UserControl
{
    /// <summary>What to show.</summary>
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(
        nameof(Mark), typeof(WorkMark), typeof(StatusMark), new PropertyMetadata(WorkMark.None, OnMarkChanged));

    private static readonly Duration TurnTime = new(TimeSpan.FromSeconds(0.9));
    private static readonly Duration PopTime = new(TimeSpan.FromMilliseconds(260));

    /// <summary>Creates the mark.</summary>
    public StatusMark()
    {
        InitializeComponent();
        Apply(WorkMark.None);
    }

    /// <summary>What to show.</summary>
    public WorkMark Mark
    {
        get => (WorkMark)GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    private static void OnMarkChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StatusMark)d).Apply((WorkMark)e.NewValue);

    private void Apply(WorkMark mark)
    {
        Visibility = mark == WorkMark.None ? Visibility.Collapsed : Visibility.Visible;

        Spinner.Visibility = mark == WorkMark.Working ? Visibility.Visible : Visibility.Collapsed;
        Spin.BeginAnimation(RotateTransform.AngleProperty, mark == WorkMark.Working
            ? new DoubleAnimation(0, 360, TurnTime) { RepeatBehavior = RepeatBehavior.Forever }
            : null);

        Check.Visibility = mark == WorkMark.Done ? Visibility.Visible : Visibility.Collapsed;
        if (mark == WorkMark.Done)
        {
            var pop = new DoubleAnimation(0.3, 1, PopTime) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            Pop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            Pop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
    }
}

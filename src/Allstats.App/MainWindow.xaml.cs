using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Allstats.App.Infrastructure;
using Allstats.App.ViewModels;
using Allstats.Core.Config;

namespace Allstats.App;

/// <summary>The main window. Closing hides it in the tray when that is switched on.</summary>
public partial class MainWindow : Window
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmBorderColor = 34;
    private const int DwmCaptionColor = 35;
    private const int DwmCornerRound = 2;

    // SetWindowThemeAttribute(WTA_NONCLIENT): draw neither the caption text nor the icon in the title bar.
    private const int WtaNonClient = 1;
    private const uint WtncaNoDrawCaption = 0x1;
    private const uint WtncaNoDrawIcon = 0x2;

    // COLORREF is 0x00BBGGRR: the sidebar colour (#111113) for the title bar and Surface4 (#2A2A2F) for the border.
    private const int CaptionColor = 0x00131111;
    private const int BorderColor = 0x002F2A2A;

    private static readonly TimeSpan ZoomBadgeTime = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan ZoomSaveDelay = TimeSpan.FromSeconds(0.8);

    private readonly ISettingsStore _settings;
    private readonly App _app;
    private readonly DispatcherTimer _zoomBadgeTimer;
    private readonly DispatcherTimer _zoomSaveTimer;
    private double _zoom = ZoomSteps.Default;

    /// <summary>Creates the window over the shell view model.</summary>
    public MainWindow(ShellViewModel shell, ISettingsStore settings, App app)
    {
        InitializeComponent();
        DataContext = shell;
        _settings = settings;
        _app = app;
        Icon = AppIcon.CreateImage();
        SourceInitialized += (_, _) => StyleFrame();

        _zoomBadgeTimer = new DispatcherTimer { Interval = ZoomBadgeTime };
        _zoomBadgeTimer.Tick += (_, _) =>
        {
            _zoomBadgeTimer.Stop();
            ZoomBadge.Visibility = Visibility.Collapsed;
        };
        _zoomSaveTimer = new DispatcherTimer { Interval = ZoomSaveDelay };
        _zoomSaveTimer.Tick += async (_, _) =>
        {
            _zoomSaveTimer.Stop();
            await SaveZoomAsync();
        };
        ApplyZoom(settings.Current.EffectiveZoom);
        settings.Changed += (_, current) => Dispatcher.BeginInvoke(() =>
        {
            if (!_zoomSaveTimer.IsEnabled)
            {
                ApplyZoom(current.EffectiveZoom);
            }
        });
    }

    /// <summary>Shows the window in front, restoring it from the tray or from minimized.</summary>
    public void ShowFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>Ctrl + mouse wheel zooms in and out, as in a web browser; the page under it does not scroll.</summary>
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Delta != 0)
        {
            ChangeZoom(e.Delta > 0 ? ZoomSteps.In(_zoom) : ZoomSteps.Out(_zoom));
            e.Handled = true;
            return;
        }

        base.OnPreviewMouseWheel(e);
    }

    /// <summary>Ctrl + "+" zooms in, Ctrl + "-" zooms out and Ctrl + "0" goes back to 100%, as in a web browser.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            double? target = e.Key switch
            {
                Key.OemPlus or Key.Add => ZoomSteps.In(_zoom),
                Key.OemMinus or Key.Subtract => ZoomSteps.Out(_zoom),
                Key.D0 or Key.NumPad0 => ZoomSteps.Default,
                _ => null,
            };
            if (target is { } zoom)
            {
                ChangeZoom(zoom);
                e.Handled = true;
                return;
            }
        }

        base.OnPreviewKeyDown(e);
    }

    // A button marked "close" in the notifications panel (open an area) also closes the panel.
    private void OnNotificationClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Tag: "close" })
        {
            NotificationsPopup.IsOpen = false;
        }
    }

    private void ChangeZoom(double zoom)
    {
        ApplyZoom(zoom);
        ZoomBadgeText.Text = ZoomSteps.Percent(_zoom);
        ZoomBadge.Visibility = Visibility.Visible;
        _zoomBadgeTimer.Stop();
        _zoomBadgeTimer.Start();

        // Saved once the wheel stops, so a few clicks write settings.json once.
        _zoomSaveTimer.Stop();
        _zoomSaveTimer.Start();
    }

    private void ApplyZoom(double zoom)
    {
        _zoom = ZoomSteps.Nearest(zoom);
        ZoomScale.ScaleX = _zoom;
        ZoomScale.ScaleY = _zoom;
    }

    private async Task SaveZoomAsync()
    {
        AllstatsSettings current = _settings.Current;
        if (current.EffectiveZoom.Equals(_zoom))
        {
            return;
        }

        try
        {
            await _settings.SaveAsync(current with { Zoom = _zoom });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The zoom still applies now; it is only not remembered for the next start.
        }
    }

    /// <inheritdoc />
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_app.IsExiting && _settings.Current.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
        if (!e.Cancel && !_app.IsExiting)
        {
            _app.Quit();
        }
    }

    /// <summary>
    /// Dark title bar, rounded window corners and a title bar and border in the app's colours. The corner and colour
    /// attributes exist on Windows 11; Windows 10 ignores them and keeps the dark title bar only. The title bar shows no
    /// name and no icon (it is a personal panel); the taskbar and Alt+Tab still show both, so the window can be found.
    /// </summary>
    private void StyleFrame()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        int on = 1;
        int round = DwmCornerRound;
        int caption = CaptionColor;
        int border = BorderColor;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref on, sizeof(int));
        _ = DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref round, sizeof(int));
        _ = DwmSetWindowAttribute(handle, DwmCaptionColor, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(handle, DwmBorderColor, ref border, sizeof(int));

        var options = new WindowThemeAttributeOptions { Flags = WtncaNoDrawCaption | WtncaNoDrawIcon, Mask = WtncaNoDrawCaption | WtncaNoDrawIcon };
        _ = SetWindowThemeAttribute(handle, WtaNonClient, ref options, (uint)Marshal.SizeOf<WindowThemeAttributeOptions>());
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll")]
    private static extern int SetWindowThemeAttribute(nint hwnd, int attribute, ref WindowThemeAttributeOptions options, uint size);

    // WTA_OPTIONS.
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowThemeAttributeOptions
    {
        public uint Flags;
        public uint Mask;
    }
}

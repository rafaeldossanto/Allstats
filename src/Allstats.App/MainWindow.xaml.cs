using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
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

    private readonly ISettingsStore _settings;
    private readonly App _app;

    /// <summary>Creates the window over the shell view model.</summary>
    public MainWindow(ShellViewModel shell, ISettingsStore settings, App app)
    {
        InitializeComponent();
        DataContext = shell;
        _settings = settings;
        _app = app;
        Icon = AppIcon.CreateImage();
        SourceInitialized += (_, _) => StyleFrame();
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

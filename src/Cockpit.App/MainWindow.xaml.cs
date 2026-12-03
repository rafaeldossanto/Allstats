using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Cockpit.App.Infrastructure;
using Cockpit.App.ViewModels;
using Cockpit.Core.Config;

namespace Cockpit.App;

/// <summary>The main window. Closing hides it in the tray when that is switched on.</summary>
public partial class MainWindow : Window
{
    private const int DwmUseImmersiveDarkMode = 20;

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
        SourceInitialized += (_, _) => UseDarkTitleBar();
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

    private void UseDarkTitleBar()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        int on = 1;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}

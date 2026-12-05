using System.Windows;
using Allstats.App.Infrastructure;
using Allstats.App.ViewModels;
using Allstats.Core.Config;
using Allstats.Core.Updates;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Allstats.App;

/// <summary>Startup: one instance, the host, the window and the tray icon.</summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private IHost? _host;
    private TrayIconService? _tray;
    private MainWindow? _window;
    private ShellViewModel? _shell;

    /// <summary>True once the user chose to quit (otherwise closing the window may only hide it).</summary>
    public bool IsExiting { get; private set; }

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The key is the settings folder, so an isolated run (ALLSTATS_SETTINGS_DIR) never collides with the real app.
        string key = AllstatsPaths.Resolve(new ProcessEnvironmentVariables()).SettingsDirectory;
        _instance = SingleInstance.Acquire(key);
        if (!_instance.IsFirst)
        {
            _instance.SignalFirst();
            _instance.Dispose();
            Shutdown();
            return;
        }

        LiveCharts.Configure(config => config.AddSkiaSharp().AddDefaultMappers().AddDarkTheme());

        _host = AllstatsHost.Build(new WpfUiDispatcher(Dispatcher));
        _shell = _host.Services.GetRequiredService<ShellViewModel>();
        _window = new MainWindow(_shell, _host.Services.GetRequiredService<ISettingsStore>(), this);

        _tray = new TrayIconService(
            show: ShowWindow,
            toggle: ToggleWindow,
            refreshNow: () => Dispatcher.BeginInvoke(() => _ = _shell.RefreshAllAsync()),
            exit: () => Dispatcher.BeginInvoke(Quit));
        _host.Services.GetRequiredService<TrayAlertSink>().Attach(_tray);
        _instance.ListenForActivation(() => Dispatcher.BeginInvoke(ShowWindow));

        if (!e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase))
        {
            _window.Show();
        }

        _ = _shell.StartAsync();

        // A new version is only announced in the window; nothing is downloaded or run until the user clicks "Atualizar".
        _host.Services.GetRequiredService<Updater>().Start();
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        if (_shell is not null)
        {
            _shell.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        _host?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Exits for real.</summary>
    public void Quit()
    {
        IsExiting = true;
        _window?.Close();
        Shutdown();
    }

    private void ShowWindow() => _window?.ShowFromTray();

    private void ToggleWindow()
    {
        if (_window is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            _window.Hide();
        }
        else
        {
            ShowWindow();
        }
    }
}

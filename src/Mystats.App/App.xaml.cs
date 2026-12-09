using System.Windows;
using Mystats.App.Infrastructure;
using Mystats.App.ViewModels;
using Mystats.Core.Config;
using Mystats.Core.Updates;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Mystats.App;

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

        // The key is the settings folder, so an isolated run (MYSTATS_SETTINGS_DIR) never collides with the real app.
        var environment = new ProcessEnvironmentVariables();
        string key = MystatsPaths.Resolve(environment).SettingsDirectory;
        _instance = SingleInstance.Acquire(key);
        if (!_instance.IsFirst)
        {
            _instance.SignalFirst();
            _instance.Dispose();
            Shutdown();
            return;
        }

        // Before the settings are read: an install from when the app was called Allstats (or Cockpit) is carried over once. If
        // that fails the app stops, so it never starts on a half-copied setup; the next start tries again.
        if (!CarryOverLegacyInstall(environment))
        {
            _instance.Dispose();
            _instance = null;
            Shutdown();
            return;
        }

        LiveCharts.Configure(config => config.AddSkiaSharp().AddDefaultMappers().AddDarkTheme());

        _host = MystatsHost.Build(new WpfUiDispatcher(Dispatcher));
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

    /// <summary>
    /// Runs <see cref="LegacyNameMigration"/> for the signed-in user (never in an isolated run) and, the first time, moves the
    /// former "open with Windows" shortcut over. Returns <c>false</c> when it failed and the app must not go on.
    /// </summary>
    private static bool CarryOverLegacyInstall(IEnvironmentVariables environment)
    {
        LegacyNameMigration? migration = LegacyNameMigration.ForCurrentUser(environment);
        if (migration is null)
        {
            return true;
        }

        try
        {
            if (migration.Run().Ran)
            {
                new StartupShortcut(StartupShortcut.DefaultFolder).ReplaceLegacy();
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or MystatsConfigurationException)
        {
            // The message names no path and no value.
            MessageBox.Show(
                "Não foi possível trazer as configurações da versão anterior. Feche o Allstats (ou o Cockpit), se estiver aberto, e abra de novo.",
                "Mystats",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }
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

using Allstats.App.Infrastructure;
using Allstats.Core.Config;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>What the window is showing instead of (or around) the pages.</summary>
public enum AppPhase
{
    /// <summary>Connecting to the database.</summary>
    Connecting,

    /// <summary>No usable connection string: the "Primeiros passos" panel.</summary>
    FirstSteps,

    /// <summary>Connected (or, with <see cref="ShellViewModel.IsMongoDown"/>, waiting for the database): the pages.</summary>
    Ready,

    /// <summary>The data key is missing or does not match the database.</summary>
    DataKeyBlocked,

    /// <summary><c>settings.json</c> cannot be read.</summary>
    ConfigError,
}

/// <summary>An entry of the navigation bar.</summary>
/// <param name="Page">The page.</param>
/// <param name="Title">The label.</param>
/// <param name="Content">The view model the page shows.</param>
/// <param name="Subtitle">The line under the page title.</param>
public sealed record NavItem(AppPage Page, string Title, object Content, string Subtitle = "");

/// <summary>
/// The window's brain: the startup sequence (connection string, database, data key, demonstration seed), the
/// navigation, the 60-second refresh and the reactions to settings and secret changes.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>The command that starts the local database (run in the folder of the repository, with <c>.env</c> filled in).</summary>
    public const string ComposeCommand = "docker compose up -d --wait";

    /// <summary>The refresh period of the pages.</summary>
    public static readonly TimeSpan RefreshPeriod = TimeSpan.FromSeconds(60);

    private readonly ISettingsStore _settings;
    private AllstatsSettings? _lastSettings;
    private readonly ISecretStore _secrets;
    private readonly IDatabaseConnector _connector;
    private readonly ICollectionControl _control;
    private readonly SourceStatusHub _hub;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly IClipboardService _clipboard;
    private readonly IReadOnlyList<AreaViewModel> _areas;
    private readonly NavigationState _navigation;
    private ITimer? _timer;
    private bool _connecting;
    private bool _connectAgain;
    private string _connectedDatabase;
    private bool _connectedDemo;

    /// <summary>Creates the shell. Call <see cref="StartAsync"/> once the window is up.</summary>
    public ShellViewModel(
        ISettingsStore settings,
        ISecretStore secrets,
        IDatabaseConnector connector,
        ICollectionControl control,
        SourceStatusHub hub,
        IUiDispatcher ui,
        TimeProvider time,
        IClipboardService clipboard,
        NavigationState navigation,
        DisplayState display,
        OverviewViewModel overview,
        FinanceViewModel finance,
        AiViewModel ai,
        SitesViewModel sites,
        HealthViewModel health,
        SettingsViewModel settingsPage,
        UpdateViewModel? updates = null)
    {
        _settings = settings;
        _lastSettings = settings.Current;
        _secrets = secrets;
        _connector = connector;
        _control = control;
        _hub = hub;
        _ui = ui;
        _time = time;
        _clipboard = clipboard;
        _navigation = navigation;
        Display = display;
        Overview = overview;
        SettingsPage = settingsPage;
        Updates = updates;
        _areas = [finance, ai, sites, health];
        _connectedDatabase = settings.Current.EffectiveDatabaseName;
        _connectedDemo = settings.Current.DemoMode;

        NavItems =
        [
            new NavItem(AppPage.Overview, "Visão geral", overview, "Tudo o que importa hoje, num lugar só."),
            new NavItem(AppPage.Finance, "Finanças", finance, "Saldo, gastos do mês e as próximas contas."),
            new NavItem(AppPage.Ai, "IA", ai, "Quanto você usou de cada assistente e quanto falta para o limite."),
            new NavItem(AppPage.Sites, "Sites", sites, "Seus sites no ar, certificados e visitas."),
            new NavItem(AppPage.Health, "Saúde", health, "Sono, atividade e treinos, do Google e do Strava."),
            new NavItem(AppPage.Settings, "Configurações", settingsPage, "Fontes, segredos e preferências."),
        ];
        _selectedNav = NavItems[0];

        navigation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NavigationState.Current))
            {
                SyncSelection();
            }
        };
        foreach (AreaViewModel area in _areas)
        {
            area.DatabaseUnreachable += (_, _) => IsMongoDown = true;
        }

        settings.Changed += (_, _) => ui.Post(OnSettingsChanged);
        settingsPage.SecretChanged += (_, key) => OnSecretChanged(key);
    }

    /// <summary>Hide-values state (the eye button).</summary>
    public DisplayState Display { get; }

    /// <summary>The overview page.</summary>
    public OverviewViewModel Overview { get; }

    /// <summary>The Settings page.</summary>
    public SettingsViewModel SettingsPage { get; }

    /// <summary>The notice about a new version (<c>null</c> in tests that do not need it).</summary>
    public UpdateViewModel? Updates { get; }

    /// <summary>The side navigation.</summary>
    public IReadOnlyList<NavItem> NavItems { get; }

    /// <summary>The command shown in the "Primeiros passos" and "banco fora do ar" panels.</summary>
    public string ComposeCommandText => ComposeCommand;

    /// <summary>What the window is showing.</summary>
    [ObservableProperty]
    private AppPhase _phase = AppPhase.Connecting;

    /// <summary>The text under the spinner while connecting.</summary>
    [ObservableProperty]
    private string _connectingText = "Conectando ao banco…";

    /// <summary>Whether the database did not answer (the strip with "Tentar de novo").</summary>
    [ObservableProperty]
    private bool _isMongoDown;

    /// <summary>Whether a connection attempt is running.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>What the user pasted in the "Primeiros passos" field. Cleared once saved; never shown again.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveConnectionCommand))]
    private string _connectionString = string.Empty;

    /// <summary>Whether to start in demonstration mode (checkbox of "Primeiros passos").</summary>
    [ObservableProperty]
    private bool _startInDemo;

    /// <summary>What is wrong with the first-steps form or the saved connection, if anything.</summary>
    [ObservableProperty]
    private string _firstStepsError = string.Empty;

    /// <summary>The safe explanation of a <see cref="AppPhase.ConfigError"/>.</summary>
    [ObservableProperty]
    private string _configErrorText = string.Empty;

    /// <summary>The selected navigation entry.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentContent))]
    [NotifyPropertyChangedFor(nameof(PageSubtitle))]
    private NavItem _selectedNav;

    /// <summary>The line under the page title; on the overview it starts with a greeting for the time of day.</summary>
    public string PageSubtitle => SelectedNav.Page == AppPage.Overview
        ? $"{Greeting(_time.GetLocalNow().Hour)} {SelectedNav.Subtitle}"
        : SelectedNav.Subtitle;

    /// <summary>"Bom dia", "Boa tarde" or "Boa noite", with a full stop.</summary>
    internal static string Greeting(int hour) => hour switch
    {
        >= 5 and < 12 => "Bom dia.",
        >= 12 and < 18 => "Boa tarde.",
        _ => "Boa noite.",
    };

    /// <summary>The view model of the page being shown.</summary>
    public object CurrentContent => SelectedNav.Content;

    /// <summary>Runs the startup sequence. Never throws for the known failures: they become a phase.</summary>
    public async Task StartAsync()
    {
        try
        {
            _ = _settings.Current;
        }
        catch (AllstatsConfigurationException ex)
        {
            ConfigErrorText = ex.Message;
            Phase = AppPhase.ConfigError;
            return;
        }

        if (!_secrets.IsConfigured(SecretKey.MongoConnectionString))
        {
            Phase = AppPhase.FirstSteps;
            return;
        }

        await ConnectAsync();
    }

    /// <summary>Connects (or reconnects) to the database and, when it works, starts the scheduler and loads the pages.</summary>
    [RelayCommand]
    public async Task ConnectAsync()
    {
        if (_connecting)
        {
            _connectAgain = true;
            return;
        }

        _connecting = true;
        IsBusy = true;
        try
        {
            do
            {
                _connectAgain = false;
                AllstatsSettings settings = _settings.Current;
                if (Phase != AppPhase.Ready)
                {
                    Phase = AppPhase.Connecting;
                    ConnectingText = settings.DemoMode ? "Preparando os dados de demonstração…" : "Conectando ao banco…";
                }

                ConnectionOutcome outcome = await _connector.ConnectAsync(settings.DemoMode);
                _connectedDatabase = settings.EffectiveDatabaseName;
                _connectedDemo = settings.DemoMode;
                await ApplyOutcomeAsync(outcome);
            }
            while (_connectAgain);
        }
        finally
        {
            _connecting = false;
            IsBusy = false;
        }
    }

    /// <summary>Stops the timer and the scheduler.</summary>
    public async ValueTask DisposeAsync()
    {
        _timer?.Dispose();
        await _control.StopAsync();
    }

    /// <summary>Re-reads every area now.</summary>
    public Task RefreshAllAsync() => Task.WhenAll(_areas.Select(a => a.RefreshAsync()));

    [RelayCommand]
    private void CopyComposeCommand() => _clipboard.TrySetText(ComposeCommand);

    [RelayCommand(CanExecute = nameof(CanSaveConnection))]
    private async Task SaveConnectionAsync()
    {
        string value = ConnectionString.Trim();
        ConnectionString = string.Empty;
        if (!value.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase))
        {
            FirstStepsError = "A connection string precisa começar com mongodb:// (ou mongodb+srv://).";
            return;
        }

        try
        {
            _secrets.Set(SecretKey.MongoConnectionString, value);
        }
        catch (Exception ex) when (ex is AllstatsConfigurationException or PlatformNotSupportedException)
        {
            FirstStepsError = "Não foi possível gravar no cofre do Windows.";
            return;
        }

        FirstStepsError = string.Empty;
        if (StartInDemo && !_settings.Current.DemoMode)
        {
            await _settings.SaveAsync(_settings.Current with { DemoMode = true });
        }

        await ConnectAsync();
    }

    private bool CanSaveConnection() => !string.IsNullOrWhiteSpace(ConnectionString);

    /// <summary>The 60-second tick: ages the status texts and re-reads the pages (or tries the database again).</summary>
    public async Task TickAsync()
    {
        if (Phase != AppPhase.Ready)
        {
            return;
        }

        OnPropertyChanged(nameof(PageSubtitle)); // the greeting follows the clock

        if (IsMongoDown)
        {
            foreach (AreaViewModel area in _areas)
            {
                area.UpdateStatus();
            }

            await ConnectAsync();
            return;
        }

        await RefreshAllAsync();
    }

    partial void OnSelectedNavChanged(NavItem value) => _navigation.GoTo(value.Page);

    private async Task ApplyOutcomeAsync(ConnectionOutcome outcome)
    {
        switch (outcome)
        {
            case ConnectionOutcome.Connected:
                IsMongoDown = false;
                FirstStepsError = string.Empty;
                Phase = AppPhase.Ready;
                _control.StartOnce();
                _hub.Load();
                _timer ??= _time.CreateTimer(_ => _ui.Post(() => _ = TickAsync()), null, RefreshPeriod, RefreshPeriod);
                await RefreshAllAsync();
                break;

            case ConnectionOutcome.Unreachable:
                // Keep the pages: they show their empty states, and the strip offers "Tentar de novo".
                IsMongoDown = true;
                Phase = AppPhase.Ready;
                foreach (AreaViewModel area in _areas)
                {
                    area.UpdateStatus();
                }

                break;

            case ConnectionOutcome.DataKeyProblem:
                Phase = AppPhase.DataKeyBlocked;
                break;

            default:
                FirstStepsError = "A connection string não foi aceita. Confira o formato e cole de novo.";
                Phase = AppPhase.FirstSteps;
                break;
        }
    }

    private void OnSettingsChanged()
    {
        AllstatsSettings settings = _settings.Current;
        AllstatsSettings? previous = _lastSettings;
        _lastSettings = settings;
        if (previous is not null && (settings with { Zoom = previous.Zoom }) == previous)
        {
            // Only the window zoom changed (Ctrl + mouse wheel): nothing to re-read.
            return;
        }

        bool databaseChanged = !string.Equals(settings.EffectiveDatabaseName, _connectedDatabase, StringComparison.Ordinal)
            || settings.DemoMode != _connectedDemo;
        if (databaseChanged && Phase == AppPhase.Ready)
        {
            _ = ConnectAsync();
        }
        else if (Phase == AppPhase.Ready && !IsMongoDown)
        {
            // Sites, Item IDs and switches changed: the pages re-read and the sources wake up.
            _ = RefreshAllAsync();
        }
    }

    private void OnSecretChanged(SecretKey key)
    {
        if (key == SecretKey.MongoConnectionString)
        {
            _ = ConnectAsync();
        }
        else
        {
            _ = _control.RefreshNowAsync(null);
        }
    }

    private void SyncSelection()
    {
        NavItem? item = NavItems.FirstOrDefault(n => n.Page == _navigation.Current);
        if (item is not null && !ReferenceEquals(item, SelectedNav))
        {
            SelectedNav = item;
        }
    }
}

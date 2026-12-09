using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Allstats.App.Formatting;
using Allstats.App.Infrastructure;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Strava;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>One source's switches in the Settings form.</summary>
public sealed partial class SourceSettingRow : ObservableObject
{
    /// <summary>Creates the row.</summary>
    public SourceSettingRow(string id, string label)
    {
        Id = id;
        Label = label;
    }

    /// <summary>One of <see cref="SourceIds"/>.</summary>
    public string Id { get; }

    /// <summary>The display name.</summary>
    public string Label { get; }

    /// <summary>Whether the source runs.</summary>
    [ObservableProperty]
    private bool _enabled = true;

    /// <summary>The interval in minutes as typed; empty means the default.</summary>
    [ObservableProperty]
    private string _intervalMinutes = string.Empty;
}

/// <summary>One site in the Settings form.</summary>
public sealed partial class SiteRow : ObservableObject
{
    /// <summary>Stable id used in the database.</summary>
    [ObservableProperty]
    private string _id = string.Empty;

    /// <summary>Display name.</summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>Public URL.</summary>
    [ObservableProperty]
    private string _url = string.Empty;

    /// <summary>Cloudflare zone id (optional).</summary>
    [ObservableProperty]
    private string _zoneId = string.Empty;

    /// <summary>Cloudflare Web Analytics site tag (optional).</summary>
    [ObservableProperty]
    private string _webAnalyticsTag = string.Empty;
}

/// <summary>
/// A secret in the Settings form. It shows only whether the secret is configured and where from; the value never
/// comes back from the store, and what the user types is cleared as soon as it is saved.
/// </summary>
public sealed partial class SecretFieldViewModel : ObservableObject
{
    private readonly ISecretStore _secrets;
    private readonly Action<SecretKey> _changed;

    /// <summary>Creates the field.</summary>
    public SecretFieldViewModel(SecretKey key, string label, ISecretStore secrets, Action<SecretKey> changed)
    {
        Key = key;
        Label = label;
        _secrets = secrets;
        _changed = changed;
        EnvironmentVariable = SecretCatalog.EnvironmentVariable(key);
        Refresh();
    }

    /// <summary>Which secret.</summary>
    public SecretKey Key { get; }

    /// <summary>The display name.</summary>
    public string Label { get; }

    /// <summary>The environment variable that can supply the secret, if any.</summary>
    public string? EnvironmentVariable { get; }

    /// <summary>"configurado (cofre)", "configurado (variável de ambiente)" or "não configurado".</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>Whether the secret is stored in the vault (so "Remover" applies).</summary>
    [ObservableProperty]
    private bool _canRemove;

    /// <summary>What the user typed. Cleared on save; never filled from the store.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _newValue = string.Empty;

    /// <summary>The result of the last save or removal.</summary>
    [ObservableProperty]
    private string _message = string.Empty;

    /// <summary>Re-reads where the secret comes from.</summary>
    public void Refresh()
    {
        SecretSource? source = _secrets.GetSource(Key);
        StatusText = source switch
        {
            SecretSource.Vault => "configurado (cofre)",
            SecretSource.Environment => "configurado (variável de ambiente)",
            _ => "não configurado",
        };
        CanRemove = source == SecretSource.Vault;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        string value = NewValue.Trim();
        NewValue = string.Empty;
        if (value.Length == 0)
        {
            return;
        }

        try
        {
            _secrets.Set(Key, value);
        }
        catch (Exception ex) when (ex is AllstatsConfigurationException or PlatformNotSupportedException)
        {
            Message = "Não foi possível gravar no cofre do Windows.";
            Refresh();
            return;
        }

        Message = "Salvo no cofre.";
        Refresh();
        _changed(Key);
    }

    private bool CanSave() => !string.IsNullOrWhiteSpace(NewValue);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove()
    {
        NewValue = string.Empty;
        try
        {
            _secrets.Delete(Key);
        }
        catch (AllstatsConfigurationException)
        {
            Message = "Não foi possível remover do cofre do Windows.";
            Refresh();
            return;
        }

        Message = "Removido do cofre.";
        Refresh();
        _changed(Key);
    }

    partial void OnCanRemoveChanged(bool value) => RemoveCommand.NotifyCanExecuteChanged();
}

/// <summary>The Settings page.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly Regex SiteIdPattern = new("^[a-z0-9][a-z0-9_-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly SecretKey[] HiddenSecrets = [SecretKey.DataKey, SecretKey.GoogleRefreshToken, SecretKey.StravaRefreshToken];

    private readonly ISettingsStore _settings;
    private readonly IStartupShortcut _startup;
    private readonly IHealthAccount _health;
    private readonly IStravaAccount _strava;
    private readonly ICollectionControl _control;
    private readonly RemoteSignOut _remoteSignOut;
    private bool _loading;

    // Where the owner removes the app's access by hand when a revocation was not confirmed.
    private const string GoogleAccessPage = "myaccount.google.com/connections";
    private const string StravaAccessPage = "strava.com/settings/apps";

    /// <summary>Creates the page from the current settings.</summary>
    public SettingsViewModel(
        ISettingsStore settings,
        ISecretStore secrets,
        IStartupShortcut startup,
        DisplayState display,
        IHealthAccount health,
        IStravaAccount strava,
        ICollectionControl control,
        RemoteSignOut remoteSignOut)
    {
        _settings = settings;
        _startup = startup;
        _health = health;
        _strava = strava;
        _control = control;
        _remoteSignOut = remoteSignOut;
        Display = display;
        Secrets = SecretCatalog.All
            .Where(k => !HiddenSecrets.Contains(k))
            .Select(k => new SecretFieldViewModel(k, SecretLabel(k), secrets, OnSecretChanged))
            .ToList();
        Load();
        display.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DisplayState.HideValues))
            {
                OnPropertyChanged(nameof(HideValues));
            }
        };
    }

    /// <summary>Raised after a secret was saved or removed.</summary>
    public event EventHandler<SecretKey>? SecretChanged;

    /// <summary>Hide-values state.</summary>
    public DisplayState Display { get; }

    /// <summary>One field per secret the user manages.</summary>
    public IReadOnlyList<SecretFieldViewModel> Secrets { get; }

    /// <summary>The switches of every source.</summary>
    public ObservableCollection<SourceSettingRow> Sources { get; } = [];

    /// <summary>The configured sites.</summary>
    public ObservableCollection<SiteRow> Sites { get; } = [];

    /// <summary>Demonstration mode (applied by Save).</summary>
    [ObservableProperty]
    private bool _demoMode;

    /// <summary>Remote collection: a server collects every source but AI (saved at once).</summary>
    [ObservableProperty]
    private bool _remoteCollection;

    /// <summary>Pluggy Item IDs, one per line.</summary>
    [ObservableProperty]
    private string _pluggyItemIds = string.Empty;


    /// <summary>Whether a Google login is stored (the button reads "Sair" instead of "Entrar com Google").</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInGoogleCommand))]
    [NotifyCanExecuteChangedFor(nameof(SignOutGoogleCommand))]
    private bool _healthSignedIn;

    /// <summary>Whether a login is in progress (the system browser is open).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInGoogleCommand))]
    [NotifyCanExecuteChangedFor(nameof(SignOutGoogleCommand))]
    private bool _healthBusy;

    /// <summary>The result of the last login or logout. Never carries a token, a code or a health value.</summary>
    [ObservableProperty]
    private string _healthMessage = string.Empty;

    /// <summary>Whether <see cref="HealthMessage"/> is an error.</summary>
    [ObservableProperty]
    private bool _healthMessageIsError;

    /// <summary>The mark beside <see cref="HealthMessage"/>: a spinner while the login and the first fetch run, a check once done.</summary>
    [ObservableProperty]
    private WorkMark _healthMark;

    /// <summary>Whether a Strava login is stored.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInStravaCommand))]
    [NotifyCanExecuteChangedFor(nameof(SignOutStravaCommand))]
    private bool _stravaSignedIn;

    /// <summary>Whether a Strava login is in progress.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInStravaCommand))]
    [NotifyCanExecuteChangedFor(nameof(SignOutStravaCommand))]
    private bool _stravaBusy;

    /// <summary>The result of the last Strava login or logout. Never carries a token or a code.</summary>
    [ObservableProperty]
    private string _stravaMessage = string.Empty;

    /// <summary>Whether <see cref="StravaMessage"/> is an error.</summary>
    [ObservableProperty]
    private bool _stravaMessageIsError;

    /// <summary>The mark beside <see cref="StravaMessage"/>: a spinner while the login and the first fetch run, a check once done.</summary>
    [ObservableProperty]
    private WorkMark _stravaMark;

    /// <summary>A fixed loopback port for the login redirect; empty means an ephemeral one (Desktop app clients).</summary>
    [ObservableProperty]
    private string _healthLoopbackPort = string.Empty;

    /// <summary>The nightly sleep goal in hours (<c>8</c>, <c>7,5</c>), used by the sleep debt.</summary>
    [ObservableProperty]
    private string _sleepGoalHours = "8";

    /// <summary>Whether closing the window hides the app in the tray (applied at once).</summary>

    [ObservableProperty]
    private bool _closeToTray = true;

    /// <summary>Whether a new alert pops a Windows notification from the tray icon (applied at once).</summary>
    [ObservableProperty]
    private bool _notificationsEnabled = true;

    /// <summary>Whether the app looks for a newer version when it opens and every 24 hours (applied at once).</summary>
    [ObservableProperty]
    private bool _updateCheckEnabled = true;

    /// <summary>Whether the app opens with Windows (applied at once).</summary>
    [ObservableProperty]
    private bool _startWithWindows;

    /// <summary>The result of the last save, or the first thing wrong with the form.</summary>
    [ObservableProperty]
    private string _message = string.Empty;

    /// <summary>Whether <see cref="Message"/> is an error.</summary>
    [ObservableProperty]
    private bool _messageIsError;

    /// <summary>Whether values are hidden (applied at once; the eye button of the top bar does the same).</summary>
    public bool HideValues
    {
        get => Display.HideValues;
        set
        {
            if (value != Display.HideValues)
            {
                _ = Display.SetAsync(value);
            }
        }
    }

    /// <summary>The display name of a source.</summary>
    public static string SourceLabel(string sourceId) => sourceId switch
    {
        SourceIds.Ai => "Uso de IA",
        SourceIds.Finance => "Finanças (Pluggy)",
        SourceIds.SitesAnalytics => "Sites: acessos (Cloudflare)",
        SourceIds.SitesUptime => "Sites: disponibilidade",
        SourceIds.Health => "Saúde (Google)",
        SourceIds.Strava => "Treinos (Strava)",
        _ => sourceId,
    };

    /// <summary>The display name of a secret.</summary>
    public static string SecretLabel(SecretKey key) => key switch
    {
        SecretKey.MongoConnectionString => "Connection string do MongoDB",
        SecretKey.PluggyClientId => "Pluggy: Client ID",
        SecretKey.PluggyClientSecret => "Pluggy: Client Secret",
        SecretKey.CloudflareApiToken => "Cloudflare: token de leitura",
        SecretKey.GoogleClientId => "Google: Client ID",
        SecretKey.GoogleClientSecret => "Google: Client Secret",
        SecretKey.StravaClientId => "Strava: Client ID",
        SecretKey.StravaClientSecret => "Strava: Client Secret",
        _ => key.ToString(),
    };

    /// <summary>Fills the form from the saved settings (discarding unsaved edits).</summary>
    [RelayCommand]
    private void Load()
    {
        _loading = true;
        try
        {
            AllstatsSettings current = _settings.Current;
            DemoMode = current.DemoMode;
            CloseToTray = current.CloseToTray;
            RemoteCollection = current.Collection.Mode == CollectionMode.Remote;
            NotificationsEnabled = current.Alerts.NotificationsEnabled;
            UpdateCheckEnabled = current.Updates.CheckEnabled;
            StartWithWindows = _startup.IsOn;
            PluggyItemIds = string.Join(Environment.NewLine, current.Finance.PluggyItemIds);
            HealthLoopbackPort = current.Health.LoopbackPort?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            SleepGoalHours = (current.Health.EffectiveSleepGoalMinutes / 60.0).ToString("0.##", CultureInfo.GetCultureInfo("pt-BR"));
            HealthSignedIn = _health.IsSignedIn;
            StravaSignedIn = _strava.IsSignedIn;

            Sources.Clear();
            foreach (string id in SourceIds.All)
            {
                SourceSettings source = current.GetSource(id);
                Sources.Add(new SourceSettingRow(id, SourceLabel(id))
                {
                    Enabled = source.Enabled,
                    IntervalMinutes = source.Interval is { } interval ? interval.TotalMinutes.ToString("0.##", PtBr.Culture) : string.Empty,
                });
            }

            Sites.Clear();
            foreach (SiteSettings site in current.Sites)
            {
                Sites.Add(new SiteRow
                {
                    Id = site.Id,
                    Name = site.Name,
                    Url = site.Url,
                    ZoneId = site.CloudflareZoneId ?? string.Empty,
                    WebAnalyticsTag = site.WebAnalyticsSiteTag ?? string.Empty,
                });
            }

            foreach (SecretFieldViewModel secret in Secrets)
            {
                secret.Refresh();
            }

            Message = string.Empty;
            MessageIsError = false;
        }
        finally
        {
            _loading = false;
        }
    }


    /// <summary>
    /// Opens the system browser on Google's consent page and waits for the return (the listener is open only meanwhile).
    /// On success the refresh token is in the vault and the health source runs at once.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSignIn))]
    private async Task SignInGoogleAsync()
    {
        HealthBusy = true;
        HealthMessage = "Aguardando o login no navegador…";
        HealthMessageIsError = false;
        HealthMark = WorkMark.Working;
        try
        {
            HealthSignInResult result = await _health.SignInAsync();
            HealthSignedIn = _health.IsSignedIn;
            StravaSignedIn = _strava.IsSignedIn;
            HealthMessage = result.Message;
            HealthMessageIsError = !result.Succeeded;
            if (result.Succeeded)
            {
                HealthMessage = "Login concluído. Buscando o histórico dos últimos 90 dias…";
                await _control.RefreshNowAsync(SourceIds.Health);
                HealthMessage = "Login concluído.";
                HealthMark = WorkMark.Done;
            }
        }
        finally
        {
            // A failed or interrupted login leaves no mark: the message says what happened.
            if (HealthMark == WorkMark.Working)
            {
                HealthMark = WorkMark.None;
            }

            HealthBusy = false;
        }
    }

    private bool CanSignIn() => !HealthBusy && !HealthSignedIn;

    /// <summary>
    /// Forgets the Google login and asks Google to revoke it. In remote collection mode the server, which holds the token
    /// in use, does it first (<see cref="RemoteSignOut"/>); the message says only what was confirmed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSignOut))]
    private async Task SignOutGoogleAsync()
    {
        HealthBusy = true;
        HealthMessageIsError = false;
        try
        {
            (string message, bool isError) = await SignOutEverywhereAsync(
                SourceIds.Health, "Google", GoogleAccessPage, _health.SignOutAsync, progress =>
                {
                    HealthMark = WorkMark.Working;
                    HealthMessage = progress;
                });
            HealthSignedIn = _health.IsSignedIn;
            StravaSignedIn = _strava.IsSignedIn;
            HealthMark = WorkMark.None;
            HealthMessage = message;
            HealthMessageIsError = isError;
            await _control.RefreshNowAsync(SourceIds.Health);
        }
        finally
        {
            HealthMark = WorkMark.None;
            HealthBusy = false;
        }
    }

    private bool CanSignOut() => !HealthBusy && HealthSignedIn;

    /// <summary>Opens the system browser on Strava's authorization page and waits for the return.</summary>
    [RelayCommand(CanExecute = nameof(CanSignInStrava))]
    private async Task SignInStravaAsync()
    {
        StravaBusy = true;
        StravaMessage = "Aguardando o login no navegador…";
        StravaMessageIsError = false;
        StravaMark = WorkMark.Working;
        try
        {
            HealthSignInResult result = await _strava.SignInAsync();
            StravaSignedIn = _strava.IsSignedIn;
            StravaMessage = result.Message;
            StravaMessageIsError = !result.Succeeded;
            if (result.Succeeded)
            {
                StravaMessage = "Login concluído. Buscando os treinos (o histórico completo chega aos poucos)…";
                await _control.RefreshNowAsync(SourceIds.Strava);
                StravaMessage = "Login concluído.";
                StravaMark = WorkMark.Done;
            }
        }
        finally
        {
            // A failed or interrupted login leaves no mark: the message says what happened.
            if (StravaMark == WorkMark.Working)
            {
                StravaMark = WorkMark.None;
            }

            StravaBusy = false;
        }
    }

    private bool CanSignInStrava() => !StravaBusy && !StravaSignedIn;

    /// <summary>
    /// Forgets the Strava login and revokes the app's access on Strava. In remote collection mode the server, which holds
    /// the token in use (Strava rotates it there), does it first; the message says only what was confirmed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSignOutStrava))]
    private async Task SignOutStravaAsync()
    {
        StravaBusy = true;
        StravaMessageIsError = false;
        try
        {
            (string message, bool isError) = await SignOutEverywhereAsync(
                SourceIds.Strava, "Strava", StravaAccessPage, _strava.SignOutAsync, progress =>
                {
                    StravaMark = WorkMark.Working;
                    StravaMessage = progress;
                });
            StravaSignedIn = _strava.IsSignedIn;
            StravaMark = WorkMark.None;
            StravaMessage = message;
            StravaMessageIsError = isError;
            await _control.RefreshNowAsync(SourceIds.Strava);
        }
        finally
        {
            StravaMark = WorkMark.None;
            StravaBusy = false;
        }
    }

    private bool CanSignOutStrava() => !StravaBusy && StravaSignedIn;

    /// <summary>What the server did with a sign-out, as the page tells it.</summary>
    internal enum ServerSignOut
    {
        /// <summary>Local collection: the server is not involved.</summary>
        NotAsked,

        /// <summary>The server's login is gone (deleted, or there was none).</summary>
        Gone,

        /// <summary>The server tried and the login is still stored there.</summary>
        Failed,

        /// <summary>The database of the server could not be reached.</summary>
        Unreachable,

        /// <summary>The server did not answer in time; the request stays.</summary>
        NoAnswer,
    }

    // In remote collection mode the server signs out first (it holds the token in use), then this PC forgets its copy. The
    // access counts as revoked when the provider confirmed it to either.
    private async Task<(string Message, bool IsError)> SignOutEverywhereAsync(
        string source, string provider, string accessPage, Func<CancellationToken, Task<bool>> signOutHere, Action<string> progress)
    {
        ServerSignOut server = ServerSignOut.NotAsked;
        bool revokedByServer = false;
        if (_settings.Current.Collection.Mode == CollectionMode.Remote)
        {
            progress($"Pedindo ao servidor para sair da conta do {provider}…");
            try
            {
                SignOutOutcome outcome = await _remoteSignOut.RunAsync(source);
                revokedByServer = outcome == SignOutOutcome.Revoked;
                server = outcome switch
                {
                    SignOutOutcome.Revoked or SignOutOutcome.Deleted or SignOutOutcome.NothingStored => ServerSignOut.Gone,
                    SignOutOutcome.Failed => ServerSignOut.Failed,
                    _ => ServerSignOut.NoAnswer,
                };
            }
            catch (Exception ex) when (DatabaseFailure.IsUnreachable(ex))
            {
                server = ServerSignOut.Unreachable;
            }
        }

        bool revokedHere = await signOutHere(CancellationToken.None);
        return SignOutMessage(provider, accessPage, server, revokedByServer || revokedHere);
    }

    /// <summary>The message after a sign-out: what was confirmed, and what to do when something was not.</summary>
    internal static (string Message, bool IsError) SignOutMessage(string provider, string accessPage, ServerSignOut server, bool revoked)
    {
        string kept = "Os dados já coletados continuam no painel.";
        string byHand = $"Para garantir, remova o acesso do Allstats em {accessPage}.";
        return (server, revoked) switch
        {
            (ServerSignOut.NotAsked, true) => ($"Você saiu da conta do {provider} e o acesso foi revogado. {kept}", false),
            (ServerSignOut.NotAsked, false) => ($"Você saiu da conta do {provider} neste PC, mas o {provider} não confirmou a revogação. {byHand}", true),
            (ServerSignOut.Gone, true) => ($"Você saiu da conta do {provider} no servidor e neste PC, e o acesso foi revogado. {kept}", false),
            (ServerSignOut.Gone, false) => ($"O servidor e este PC apagaram o login do {provider}, mas o {provider} não confirmou a revogação. {byHand}", true),
            (_, true) => ($"O acesso ao {provider} foi revogado e você saiu neste PC, então a coleta no servidor para. {ServerProblem(server)} {kept}", false),
            (_, false) => ($"{ServerProblem(server)} A coleta no servidor pode continuar. {byHand}", true),
        };
    }

    private static string ServerProblem(ServerSignOut server) => server switch
    {
        ServerSignOut.Failed => "O servidor não conseguiu apagar o login dele.",
        ServerSignOut.Unreachable => "Não foi possível falar com o banco do servidor.",
        _ => "O servidor não respondeu a tempo; o pedido continua e ele sai quando puder.",
    };

    /// <summary>Adds an empty site to the list.</summary>
    [RelayCommand]
    private void AddSite() => Sites.Add(new SiteRow());

    /// <summary>Removes a site from the list.</summary>
    [RelayCommand]
    private void RemoveSite(SiteRow? site)
    {
        if (site is not null)
        {
            Sites.Remove(site);
        }
    }

    /// <summary>Validates the form and saves it to <c>settings.json</c>.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!TryBuild(out AllstatsSettings? built, out string error))
        {
            Message = error;
            MessageIsError = true;
            return;
        }

        try
        {
            await _settings.SaveAsync(built!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = "Não foi possível gravar o settings.json.";
            MessageIsError = true;
            return;
        }

        Message = "Configurações salvas.";
        MessageIsError = false;
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_loading || _settings.Current.CloseToTray == value)
        {
            return;
        }

        _ = _settings.SaveAsync(_settings.Current with { CloseToTray = value });
    }

    partial void OnRemoteCollectionChanged(bool value)
    {
        CollectionMode mode = value ? CollectionMode.Remote : CollectionMode.Local;
        if (_loading || _settings.Current.Collection.Mode == mode)
        {
            return;
        }

        _ = _settings.SaveAsync(_settings.Current with { Collection = _settings.Current.Collection with { Mode = mode } });
    }

    partial void OnNotificationsEnabledChanged(bool value)
    {
        if (_loading || _settings.Current.Alerts.NotificationsEnabled == value)
        {
            return;
        }

        _ = _settings.SaveAsync(_settings.Current with { Alerts = _settings.Current.Alerts with { NotificationsEnabled = value } });
    }

    partial void OnUpdateCheckEnabledChanged(bool value)
    {
        if (_loading || _settings.Current.Updates.CheckEnabled == value)
        {
            return;
        }

        _ = _settings.SaveAsync(_settings.Current with { Updates = new UpdateSettings { CheckEnabled = value } });
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (!_loading)
        {
            _startup.IsOn = value;
        }
    }

    private void OnSecretChanged(SecretKey key) => SecretChanged?.Invoke(this, key);

    private bool TryBuild(out AllstatsSettings? settings, out string error)
    {
        settings = null;
        var sources = new Dictionary<string, SourceSettings>(StringComparer.Ordinal);
        foreach (SourceSettingRow row in Sources)
        {
            TimeSpan? interval = null;
            string text = row.IntervalMinutes.Trim();
            if (text.Length > 0)
            {
                if (!double.TryParse(text, NumberStyles.Float, PtBr.Culture, out double minutes)
                    && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out minutes))
                {
                    error = $"O intervalo de \"{row.Label}\" precisa ser um número de minutos.";
                    return false;
                }

                if (minutes < 1 || minutes > 7 * 24 * 60)
                {
                    error = $"O intervalo de \"{row.Label}\" precisa ficar entre 1 minuto e 7 dias.";
                    return false;
                }

                interval = TimeSpan.FromMinutes(minutes);
            }

            sources[row.Id] = new SourceSettings { Enabled = row.Enabled, Interval = interval };
        }

        var sites = new List<SiteSettings>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SiteRow row in Sites)
        {
            string id = row.Id.Trim();
            if (!SiteIdPattern.IsMatch(id))
            {
                error = "O id de cada site usa só letras minúsculas, números, hífen e sublinhado (por exemplo \"meu-site\").";
                return false;
            }

            if (!seen.Add(id))
            {
                error = $"Dois sites têm o mesmo id (\"{id}\").";
                return false;
            }

            string url = row.Url.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
            {
                error = $"A URL do site \"{id}\" precisa começar com http:// ou https://.";
                return false;
            }

            string name = row.Name.Trim();
            string zone = row.ZoneId.Trim();
            string tag = row.WebAnalyticsTag.Trim();
            sites.Add(new SiteSettings
            {
                Id = id,
                Name = name.Length > 0 ? name : id,
                Url = url,
                CloudflareZoneId = zone.Length > 0 ? zone : null,
                WebAnalyticsSiteTag = tag.Length > 0 ? tag : null,
            });
        }

        string[] itemIds = PluggyItemIds
            .Split(['\r', '\n', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();


        int? loopbackPort = null;
        string portText = HealthLoopbackPort.Trim();
        if (portText.Length > 0)
        {
            if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1024 or > 65535)
            {
                error = "A porta do login do Google precisa ser um número entre 1024 e 65535 (ou ficar vazia).";
                return false;
            }

            loopbackPort = port;
        }

        string goalText = SleepGoalHours.Trim().Replace('.', ',');
        if (!double.TryParse(goalText, NumberStyles.AllowDecimalPoint, CultureInfo.GetCultureInfo("pt-BR"), out double goalHours) || goalHours is < 3 or > 14)
        {
            error = "A meta de sono precisa ser um número de horas entre 3 e 14 (por exemplo 8 ou 7,5).";
            return false;
        }

        settings = _settings.Current with
        {
            DemoMode = DemoMode,
            Sources = sources,
            Sites = sites,
            Finance = new FinanceSettings { PluggyItemIds = itemIds },
            Health = _settings.Current.Health with { LoopbackPort = loopbackPort, SleepGoalMinutes = (int)Math.Round(goalHours * 60) },
        };
        error = string.Empty;
        return true;
    }
}

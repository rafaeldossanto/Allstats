using System.Security.Cryptography;
using Allstats.Core.Config;

namespace Allstats.Core.Updates;

/// <summary>Where an update stands, as the banner shows it.</summary>
public enum UpdateStage
{
    /// <summary>Nothing newer: the banner stays away.</summary>
    None,

    /// <summary>A newer version is announced and waits for the user's click.</summary>
    Available,

    /// <summary>The installer is being downloaded.</summary>
    Downloading,

    /// <summary>The installer was checked and handed to <c>launch</c>; the app is about to quit.</summary>
    Installing,

    /// <summary>The download or its check failed: asking again retries.</summary>
    Failed,
}

/// <summary>
/// Looks for a newer Allstats when the app opens and every 24 hours (unless switched off in the settings), and installs it
/// only when asked: downloads the installer to a temporary folder, checks it against the SHA-256 the owner signed and only
/// then hands it to <c>launch</c>. Only a release whose signature verifies with the key built into the app
/// (<see cref="ReleaseSigningKey"/>) is offered; an installer whose hash does not match is deleted and never run. A build
/// without the key never looks for updates.
/// </summary>
public sealed class Updater : IDisposable
{
    /// <summary>What the installer is run with: no windows, no restart, and open the new version when it is done.</summary>
    public const string InstallerArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1";

    /// <summary>The time between checks.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    /// <summary>The wait before the first check, so the window is up first.</summary>
    public static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(15);

    private readonly IUpdateSource _source;
    private readonly HttpClient _http;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly Version _current;
    private readonly ReleaseSigningKey? _key;
    private readonly Action<string> _launch;
    private readonly string _downloads;
    private readonly CancellationTokenSource _stop = new();
    private ITimer? _timer;

    /// <summary>Creates the updater. Call <see cref="Start"/> to begin the periodic checks.</summary>
    /// <param name="source">Where releases are announced.</param>
    /// <param name="http">The client that downloads the installer.</param>
    /// <param name="settings">The settings (the switch that turns the checks off).</param>
    /// <param name="time">The clock and timers.</param>
    /// <param name="current">The version that is running.</param>
    /// <param name="signingKey">The owner's release signing key built into the app; <c>null</c> turns the updates off.</param>
    /// <param name="launch">Runs the checked installer (and quits the app).</param>
    /// <param name="downloadDirectory">Where the installer is downloaded; a temporary folder by default.</param>
    public Updater(
        IUpdateSource source,
        HttpClient http,
        ISettingsStore settings,
        TimeProvider time,
        Version current,
        ReleaseSigningKey? signingKey,
        Action<string> launch,
        string? downloadDirectory = null)
    {
        _source = source;
        _http = http;
        _settings = settings;
        _time = time;
        _current = current;
        _key = signingKey;
        _launch = launch;
        _downloads = downloadDirectory ?? Path.Combine(Path.GetTempPath(), "Allstats-update");
    }

    /// <summary>Raised when the stage or the progress changed. It can run on any thread.</summary>
    public event Action? Changed;

    /// <summary>The stage.</summary>
    public UpdateStage Stage { get; private set; }

    /// <summary>The announced update, once there is one.</summary>
    public AvailableUpdate? Available { get; private set; }

    /// <summary>How much of the installer has come, from 0 to 1, while downloading.</summary>
    public double Progress { get; private set; }

    /// <summary>Whether the checks are on in the settings.</summary>
    public bool CheckEnabled
    {
        get
        {
            try
            {
                return _settings.Current.Updates.CheckEnabled;
            }
            catch (AllstatsConfigurationException)
            {
                return false;
            }
        }
    }

    /// <summary>Removes an installer left by an earlier update and schedules the checks: soon, then every 24 hours.</summary>
    public void Start()
    {
        DeleteDownloads();
        _timer ??= _time.CreateTimer(_ => _ = CheckAsync(), null, FirstCheckAfter, CheckEvery);
    }

    /// <summary>
    /// Asks the source for a newer release. Does nothing, and never touches the network, while the checks are off or the
    /// app has no release signing key. A failure (no network) leaves everything as it was, and a release the owner did not
    /// sign is never offered.
    /// </summary>
    public async Task CheckAsync()
    {
        if (!CheckEnabled || _key is null || Stage is UpdateStage.Downloading or UpdateStage.Installing)
        {
            return;
        }

        AvailableUpdate? update;
        try
        {
            update = await _source.NewerThanAsync(_current, _stop.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (update is null || update == Available || !ReleaseSignature.Verify(_key, update.Version, update.Sha256, update.Signature))
        {
            return;
        }

        Available = update;
        Stage = UpdateStage.Available;
        Changed?.Invoke();
    }

    /// <summary>Downloads, checks and launches the installer; a failure leaves the banner offering to try again.</summary>
    public async Task InstallAsync()
    {
        if (Available is not { } update || Stage is UpdateStage.Downloading or UpdateStage.Installing)
        {
            return;
        }

        Move(UpdateStage.Downloading, 0);
        try
        {
            string installer = await DownloadAsync(update);
            Move(UpdateStage.Installing, 1);
            _launch(installer);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Move(UpdateStage.Failed, 0);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer?.Dispose();
        _stop.Cancel();
        _stop.Dispose();
    }

    private void DeleteDownloads()
    {
        try
        {
            if (Directory.Exists(_downloads))
            {
                Directory.Delete(_downloads, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover installer is harmless: the next update overwrites it.
        }
    }

    private async Task<string> DownloadAsync(AvailableUpdate update)
    {
        Directory.CreateDirectory(_downloads);
        string installer = Path.Combine(_downloads, $"Allstats-Setup-{update.Version}.exe");

        using (HttpResponseMessage response = await _http.GetAsync(update.Installer, HttpCompletionOption.ResponseHeadersRead, _stop.Token))
        {
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            await using Stream body = await response.Content.ReadAsStreamAsync(_stop.Token);
            await using FileStream file = File.Create(installer);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, _stop.Token)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
                received += read;
                if (total > 0)
                {
                    Move(UpdateStage.Downloading, (double)received / total.Value);
                }
            }
        }

        // The file runs with the user's rights: only the exact bytes the owner signed may run, checked again on the file.
        await using (FileStream written = File.OpenRead(installer))
        {
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(written, _stop.Token));
            if (string.Equals(actual, update.Sha256, StringComparison.OrdinalIgnoreCase)
                && _key is not null
                && ReleaseSignature.Verify(_key, update.Version, actual, update.Signature))
            {
                return installer;
            }
        }

        File.Delete(installer);
        throw new InvalidDataException("The downloaded installer does not match the signed SHA-256 of the release.");
    }

    /// <summary>Moves on and says so; while downloading, only each whole percent is announced.</summary>
    private void Move(UpdateStage stage, double progress)
    {
        bool isNews = stage != Stage || (int)(progress * 100) != (int)(Progress * 100);
        Stage = stage;
        Progress = progress;
        if (isNews)
        {
            Changed?.Invoke();
        }
    }
}

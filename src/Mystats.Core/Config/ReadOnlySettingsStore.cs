using System.Text.Json;

namespace Mystats.Core.Config;

/// <summary>
/// <see cref="ISettingsStore"/> over a settings file the process only reads (the server worker's mounted
/// <c>settings.json</c>, same format as the app's). <see cref="SaveAsync"/> is refused; <see cref="ReloadIfChanged"/> picks
/// up edits made outside, and a file that stops parsing keeps the last good settings.
/// </summary>
public sealed class ReadOnlySettingsStore : ISettingsStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private volatile MystatsSettings _current;
    private (DateTime WrittenAt, long Length) _stamp;

    /// <summary>Loads the file.</summary>
    /// <exception cref="MystatsConfigurationException">The file is missing or is not valid settings JSON.</exception>
    public ReadOnlySettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _stamp = Stamp();
        _current = Load();
    }

    /// <inheritdoc />
    public MystatsSettings Current => _current;

    /// <inheritdoc />
    public event EventHandler<MystatsSettings>? Changed;

    /// <inheritdoc />
    public Task SaveAsync(MystatsSettings settings, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("These settings are read only: edit the mounted file instead.");

    /// <inheritdoc />
    public void Reload()
    {
        MystatsSettings settings;
        lock (_gate)
        {
            _stamp = Stamp();
            settings = Load();
            _current = settings;
        }

        Changed?.Invoke(this, settings);
    }

    /// <summary>Re-reads the file when its time or size changed. Returns whether new settings were applied.</summary>
    /// <exception cref="MystatsConfigurationException">The changed file is not valid; the previous settings stay current.</exception>
    public bool ReloadIfChanged()
    {
        MystatsSettings settings;
        lock (_gate)
        {
            (DateTime, long) stamp = Stamp();
            if (stamp == _stamp)
            {
                return false;
            }

            _stamp = stamp;
            settings = Load();
            _current = settings;
        }

        Changed?.Invoke(this, settings);
        return true;
    }

    private (DateTime, long) Stamp()
    {
        var info = new FileInfo(_path);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (DateTime.MinValue, -1);
    }

    private MystatsSettings Load()
    {
        try
        {
            using FileStream stream = File.OpenRead(_path);
            return JsonSerializer.Deserialize<MystatsSettings>(stream, JsonSettingsStore.JsonOptions) ?? new MystatsSettings();
        }
        catch (JsonException)
        {
            // The message of a JsonException can quote the content, so it is not propagated.
            throw new MystatsConfigurationException("The settings file is not valid JSON.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new MystatsConfigurationException("The settings file could not be read.");
        }
    }
}

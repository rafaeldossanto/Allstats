using System.Text.Json;
using System.Text.Json.Serialization;

namespace Allstats.Core.Config;

/// <summary>Holds the current <see cref="AllstatsSettings"/> and persists changes to <c>settings.json</c>.</summary>
public interface ISettingsStore
{
    /// <summary>The current settings. Never <c>null</c>; defaults when the file does not exist.</summary>
    AllstatsSettings Current { get; }

    /// <summary>
    /// Raised after <see cref="SaveAsync"/> (and <see cref="Reload"/>) replaced <see cref="Current"/>.
    /// It runs on the thread that saved: UI subscribers must marshal to the UI thread themselves.
    /// </summary>
    event EventHandler<AllstatsSettings>? Changed;

    /// <summary>Writes the settings atomically and makes them current.</summary>
    Task SaveAsync(AllstatsSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Re-reads the file from disk.</summary>
    void Reload();
}

/// <summary><see cref="ISettingsStore"/> over <c>settings.json</c> in <see cref="AllstatsPaths.SettingsDirectory"/>.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly AllstatsPaths _paths;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile AllstatsSettings _current;

    /// <summary>Creates the store and loads the file if it exists.</summary>
    public JsonSettingsStore(AllstatsPaths paths)
    {
        _paths = paths;
        _current = Load();
    }

    /// <inheritdoc />
    public AllstatsSettings Current => _current;

    /// <inheritdoc />
    public event EventHandler<AllstatsSettings>? Changed;

    /// <inheritdoc />
    public async Task SaveAsync(AllstatsSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_paths.SettingsDirectory);
            string temporary = Path.Combine(_paths.SettingsDirectory, $"{AllstatsPaths.SettingsFileName}.{Guid.NewGuid():N}.tmp");
            try
            {
                await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(_paths.SettingsFile))
                {
                    File.Replace(temporary, _paths.SettingsFile, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(temporary, _paths.SettingsFile);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }

            _current = settings;
        }
        finally
        {
            _writeLock.Release();
        }

        Changed?.Invoke(this, settings);
    }

    /// <inheritdoc />
    public void Reload()
    {
        AllstatsSettings settings = Load();
        _current = settings;
        Changed?.Invoke(this, settings);
    }

    private AllstatsSettings Load()
    {
        if (!File.Exists(_paths.SettingsFile))
        {
            return new AllstatsSettings();
        }

        try
        {
            using FileStream stream = File.OpenRead(_paths.SettingsFile);
            return JsonSerializer.Deserialize<AllstatsSettings>(stream, JsonOptions) ?? new AllstatsSettings();
        }
        catch (JsonException)
        {
            // The message of a JsonException can quote the content, so it is not propagated.
            throw new AllstatsConfigurationException($"{AllstatsPaths.SettingsFileName} is not valid JSON. Fix or delete the file.");
        }
    }
}

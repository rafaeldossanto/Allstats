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
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly AllstatsPaths _paths;
    private readonly string? _databaseName;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile AllstatsSettings _current;

    /// <summary>Creates the store and loads the file if it exists.</summary>
    /// <param name="paths">Where <c>settings.json</c> lives.</param>
    /// <param name="environment">When given, <see cref="DatabaseNameVariable"/> is read from it.</param>
    public JsonSettingsStore(AllstatsPaths paths, IEnvironmentVariables? environment = null)
    {
        _paths = paths;
        _databaseName = environment?.Get(DatabaseNameVariable);
        _current = Load();
    }

    /// <summary>
    /// Environment variable that, when set, names the database instead of <c>databaseName</c> in the file. It is meant for
    /// servers without a settings file (the MCP server image), for example to read a database created when the app was
    /// called Cockpit (<see cref="LegacyNames.DatabaseName"/>).
    /// </summary>
    public const string DatabaseNameVariable = "ALLSTATS_DATABASE";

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
            return WithDatabaseOverride(new AllstatsSettings());
        }

        try
        {
            using FileStream stream = File.OpenRead(_paths.SettingsFile);
            return WithDatabaseOverride(JsonSerializer.Deserialize<AllstatsSettings>(stream, JsonOptions) ?? new AllstatsSettings());
        }
        catch (JsonException)
        {
            // The message of a JsonException can quote the content, so it is not propagated.
            throw new AllstatsConfigurationException($"{AllstatsPaths.SettingsFileName} is not valid JSON. Fix or delete the file.");
        }
    }

    private AllstatsSettings WithDatabaseOverride(AllstatsSettings settings) =>
        _databaseName is null ? settings : settings with { DatabaseName = _databaseName };
}

namespace Allstats.Core.Config;

/// <summary>
/// Where Allstats keeps its files. Settings (<c>settings.json</c>, no secrets) live in
/// <c>%APPDATA%\Allstats</c>; local data lives in <c>%LOCALAPPDATA%\Allstats</c>.
/// Tests redirect them with <see cref="SettingsDirectoryVariable"/>, <see cref="DataDirectoryVariable"/> and
/// <see cref="MiniInfosSourceDirectoryVariable"/>.
/// </summary>
public sealed class AllstatsPaths
{
    /// <summary>Environment variable that overrides <see cref="SettingsDirectory"/>.</summary>
    public const string SettingsDirectoryVariable = "ALLSTATS_SETTINGS_DIR";

    /// <summary>Environment variable that overrides <see cref="DataDirectory"/>.</summary>
    public const string DataDirectoryVariable = "ALLSTATS_DATA_DIR";

    /// <summary>Environment variable that overrides <see cref="MiniInfosSourceDirectory"/> (tests point it at a temp folder).</summary>
    public const string MiniInfosSourceDirectoryVariable = "ALLSTATS_MINIINFOS_SOURCE_DIR";

    /// <summary>Name of the AI data folder inside <see cref="DataDirectory"/>.</summary>
    public const string AiDataFolderName = "ai";

    /// <summary>File name of the settings file inside <see cref="SettingsDirectory"/>.</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>Creates paths from explicit directories (no environment lookup).</summary>
    /// <param name="settingsDirectory">Directory of <c>settings.json</c>.</param>
    /// <param name="dataDirectory">Directory for local data.</param>
    /// <param name="miniInfosSourceDirectory">Where an installed MiniInfos keeps its files; <c>null</c> uses <c>%LOCALAPPDATA%\MiniInfos</c>.</param>
    public AllstatsPaths(string settingsDirectory, string dataDirectory, string? miniInfosSourceDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        SettingsDirectory = settingsDirectory;
        DataDirectory = dataDirectory;
        MiniInfosSourceDirectory = string.IsNullOrWhiteSpace(miniInfosSourceDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniInfos")
            : miniInfosSourceDirectory;
    }

    /// <summary>Directory of <c>settings.json</c>.</summary>
    public string SettingsDirectory { get; }

    /// <summary>Directory for local data (collector caches, imported files).</summary>
    public string DataDirectory { get; }

    /// <summary>
    /// Directory of the AI collector's own files (the token ledgers and <c>subscriptions.json</c>). It is handed to the
    /// MiniInfos code as <c>MINIINFOS_DATA_DIR</c>, so Allstats never writes into an installed MiniInfos' folder.
    /// </summary>
    public string AiDataDir => Path.Combine(DataDirectory, AiDataFolderName);

    /// <summary>Where an installed MiniInfos keeps its files. Read only, and only by the one-time import.</summary>
    public string MiniInfosSourceDirectory { get; }

    /// <summary>Full path of <c>settings.json</c>.</summary>
    public string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);

    /// <summary>Resolves the paths from the environment overrides, falling back to the per-user folders.</summary>
    public static AllstatsPaths Resolve(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string settings = environment.Get(SettingsDirectoryVariable)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Allstats");
        string data = environment.Get(DataDirectoryVariable)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Allstats");
        return new AllstatsPaths(settings, data, environment.Get(MiniInfosSourceDirectoryVariable));
    }
}

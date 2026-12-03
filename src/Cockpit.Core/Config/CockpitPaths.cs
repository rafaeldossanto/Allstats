namespace Cockpit.Core.Config;

/// <summary>
/// Where Cockpit keeps its files. Settings (<c>settings.json</c>, no secrets) live in
/// <c>%APPDATA%\Cockpit</c>; local data lives in <c>%LOCALAPPDATA%\Cockpit</c>.
/// Tests redirect both with <see cref="SettingsDirectoryVariable"/> and <see cref="DataDirectoryVariable"/>.
/// </summary>
public sealed class CockpitPaths
{
    /// <summary>Environment variable that overrides <see cref="SettingsDirectory"/>.</summary>
    public const string SettingsDirectoryVariable = "COCKPIT_SETTINGS_DIR";

    /// <summary>Environment variable that overrides <see cref="DataDirectory"/>.</summary>
    public const string DataDirectoryVariable = "COCKPIT_DATA_DIR";

    /// <summary>File name of the settings file inside <see cref="SettingsDirectory"/>.</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>Creates paths from explicit directories (no environment lookup).</summary>
    public CockpitPaths(string settingsDirectory, string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        SettingsDirectory = settingsDirectory;
        DataDirectory = dataDirectory;
    }

    /// <summary>Directory of <c>settings.json</c>.</summary>
    public string SettingsDirectory { get; }

    /// <summary>Directory for local data (collector caches, imported files).</summary>
    public string DataDirectory { get; }

    /// <summary>Full path of <c>settings.json</c>.</summary>
    public string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);

    /// <summary>Resolves the paths from the environment overrides, falling back to the per-user folders.</summary>
    public static CockpitPaths Resolve(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string settings = environment.Get(SettingsDirectoryVariable)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cockpit");
        string data = environment.Get(DataDirectoryVariable)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cockpit");
        return new CockpitPaths(settings, data);
    }
}

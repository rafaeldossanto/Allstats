using System.Text.Json;
using System.Text.Json.Nodes;

namespace Allstats.Core.Config;

/// <summary>
/// The names the app had before it became Allstats (it was called Cockpit). They are read only to carry an existing
/// install over: by <see cref="LegacyNameMigration"/> and by the environment fallback of <see cref="ProcessEnvironmentVariables"/>.
/// </summary>
public static class LegacyNames
{
    /// <summary>The former folder name, under <c>%APPDATA%</c> (settings) and <c>%LOCALAPPDATA%</c> (data).</summary>
    public const string FolderName = "Cockpit";

    /// <summary>The former Credential Manager prefix (<c>Cockpit:&lt;key&gt;</c>).</summary>
    public const string VaultTargetPrefix = "Cockpit:";

    /// <summary>
    /// The database an existing install keeps using. It is not renamed, so no data moves; a new install uses
    /// <see cref="AllstatsSettings.DatabaseName"/>'s default.
    /// </summary>
    public const string DatabaseName = "cockpit";

    /// <summary>The former startup shortcut, in the user's Startup folder.</summary>
    public const string StartupShortcutFileName = "Cockpit.lnk";

    /// <summary>Prefix of the current environment variables.</summary>
    public const string EnvironmentPrefix = "ALLSTATS_";

    /// <summary>Prefix of the former environment variables, still read when the current one is unset.</summary>
    public const string LegacyEnvironmentPrefix = "COCKPIT_";

    /// <summary>The former name of an <c>ALLSTATS_*</c> variable, or <c>null</c> for any other variable.</summary>
    public static string? EnvironmentVariable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length > EnvironmentPrefix.Length && name.StartsWith(EnvironmentPrefix, StringComparison.Ordinal)
            ? LegacyEnvironmentPrefix + name[EnvironmentPrefix.Length..]
            : null;
    }
}

/// <summary>What <see cref="LegacyNameMigration.Run"/> did. Counts only: it never carries a value or a path.</summary>
/// <param name="Ran">False when the marker said it had already run.</param>
/// <param name="FoundLegacyInstall">Whether a folder or a vault entry of the former name existed.</param>
/// <param name="FilesCopied">Files copied from the former settings and data folders.</param>
/// <param name="SecretsCopied">Vault entries copied from the former prefix.</param>
/// <param name="KeptLegacyDatabase">Whether <c>databaseName</c> was written to keep the install on its former database.</param>
public sealed record LegacyMigrationResult(bool Ran, bool FoundLegacyInstall, int FilesCopied, int SecretsCopied, bool KeptLegacyDatabase);

/// <summary>
/// Carries an install of the former Cockpit over to Allstats, once. It <b>copies</b> (never moves) the settings folder, the
/// data folder and the Credential Manager entries <c>Cockpit:*</c> to the new names, and keeps the install on the database
/// it already has (<see cref="LegacyNames.DatabaseName"/>) by writing <c>databaseName</c> into <c>settings.json</c> when the
/// file does not set one. The old folders and entries stay as they were, as a backup. A marker file in the data folder
/// makes every later start skip it. Nothing is logged and no value leaves this class.
/// </summary>
public sealed class LegacyNameMigration
{
    /// <summary>The marker written to the data folder once the migration has run.</summary>
    public const string MarkerFileName = "migrated-from-cockpit.done";

    private const string DatabaseNameProperty = "databaseName";

    private readonly AllstatsPaths _current;
    private readonly AllstatsPaths _legacy;
    private readonly ISecretVault _currentVault;
    private readonly ISecretVault _legacyVault;

    /// <summary>Creates the migration between explicit folders and vaults (tests use temp folders and in-memory vaults).</summary>
    public LegacyNameMigration(AllstatsPaths current, AllstatsPaths legacy, ISecretVault currentVault, ISecretVault legacyVault)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(legacy);
        ArgumentNullException.ThrowIfNull(currentVault);
        ArgumentNullException.ThrowIfNull(legacyVault);
        _current = current;
        _legacy = legacy;
        _currentVault = currentVault;
        _legacyVault = legacyVault;
    }

    /// <summary>
    /// The migration for the signed-in user, or <c>null</c> when it must not run: off Windows (no credential vault), or in an
    /// isolated run, where the settings, data or vault override is set (tests and the screenshot run), so it never reads the
    /// real folders or vault entries there.
    /// </summary>
    public static LegacyNameMigration? ForCurrentUser(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (environment.Get(AllstatsPaths.SettingsDirectoryVariable) is not null
            || environment.Get(AllstatsPaths.DataDirectoryVariable) is not null
            || environment.Get(SecretCatalog.VaultPrefixVariable) is not null)
        {
            return null;
        }

        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var legacy = new AllstatsPaths(Path.Combine(roaming, LegacyNames.FolderName), Path.Combine(local, LegacyNames.FolderName));
        return new LegacyNameMigration(
            AllstatsPaths.Resolve(environment),
            legacy,
            new WindowsCredentialVault(SecretCatalog.VaultTargetPrefix),
            new WindowsCredentialVault(LegacyNames.VaultTargetPrefix));
    }

    /// <summary>
    /// Runs the migration unless the marker says it already did. The order matters: the settings come first, so the install
    /// is on its former database before the data key is copied; a failure leaves no marker and the next start retries
    /// (each step skips what is already there).
    /// </summary>
    /// <exception cref="IOException">A file could not be copied (for example, the former app holds it open).</exception>
    /// <exception cref="AllstatsConfigurationException">The vault could not be read or written.</exception>
    public LegacyMigrationResult Run()
    {
        string marker = Path.Combine(_current.DataDirectory, MarkerFileName);
        if (File.Exists(marker))
        {
            return new LegacyMigrationResult(false, false, 0, 0, false);
        }

        bool legacySettings = Directory.Exists(_legacy.SettingsDirectory);
        bool legacyData = Directory.Exists(_legacy.DataDirectory);
        bool legacyKey = !string.IsNullOrEmpty(_legacyVault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
        bool found = legacySettings || legacyData || legacyKey;

        int files = 0;
        int secrets = 0;
        bool keptDatabase = false;
        if (found)
        {
            if (legacySettings)
            {
                files += CopyMissingFiles(_legacy.SettingsDirectory, _current.SettingsDirectory);
            }

            keptDatabase = KeepLegacyDatabase(_current.SettingsFile);
            secrets = CopyMissingSecrets();
            if (legacyData)
            {
                files += CopyMissingFiles(_legacy.DataDirectory, _current.DataDirectory);
            }
        }

        Directory.CreateDirectory(_current.DataDirectory);
        File.WriteAllText(marker, "Settings, data and vault entries of the former name (Cockpit) were copied here. The originals were left as they were.\n");
        return new LegacyMigrationResult(true, found, files, secrets, keptDatabase);
    }

    /// <summary>Copies every file of <paramref name="source"/> that <paramref name="target"/> does not have yet.</summary>
    private static int CopyMissingFiles(string source, string target)
    {
        int copied = 0;
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(target, Path.GetRelativePath(source, file));
            if (File.Exists(destination))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
            copied++;
        }

        return copied;
    }

    /// <summary>
    /// Writes <c>databaseName</c> = <see cref="LegacyNames.DatabaseName"/> into the settings when they do not name a database,
    /// because the default changed with the rename and the existing data is in the former database.
    /// </summary>
    private static bool KeepLegacyDatabase(string settingsFile)
    {
        JsonObject settings;
        if (File.Exists(settingsFile))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(settingsFile)) is not JsonObject parsed)
                {
                    return false;
                }

                settings = parsed;
            }
            catch (JsonException)
            {
                // A broken file is reported by the settings store when the app reads it; it is not touched here.
                return false;
            }

            if (settings.ContainsKey(DatabaseNameProperty))
            {
                return false;
            }
        }
        else
        {
            settings = [];
        }

        settings[DatabaseNameProperty] = LegacyNames.DatabaseName;
        Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
        File.WriteAllText(settingsFile, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }

    /// <summary>Copies each catalog secret the current vault lacks from the former prefix. Values are never logged.</summary>
    private int CopyMissingSecrets()
    {
        int copied = 0;
        foreach (SecretKey key in SecretCatalog.All)
        {
            string name = SecretCatalog.VaultName(key);
            if (!string.IsNullOrEmpty(_currentVault.Read(name)))
            {
                continue;
            }

            string? value = _legacyVault.Read(name);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            _currentVault.Write(name, value);
            copied++;
        }

        return copied;
    }
}

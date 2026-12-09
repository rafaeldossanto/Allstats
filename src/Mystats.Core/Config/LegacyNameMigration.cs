using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mystats.Core.Config;

/// <summary>One name the app had before it became Mystats, and where an install under that name kept its things.</summary>
/// <param name="Name">The name itself, as on screen.</param>
/// <param name="FolderName">The folder under <c>%APPDATA%</c> (settings) and <c>%LOCALAPPDATA%</c> (data).</param>
/// <param name="VaultTargetPrefix">The Credential Manager prefix (<c>&lt;Name&gt;:&lt;key&gt;</c>).</param>
/// <param name="DatabaseName">The database a new install got under this name, kept when its settings name none.</param>
/// <param name="StartupShortcutFileName">The "open with Windows" shortcut, in the user's Startup folder.</param>
/// <param name="EnvironmentPrefix">The prefix of its environment variables, still read when the current one is unset.</param>
public sealed record LegacyName(
    string Name,
    string FolderName,
    string VaultTargetPrefix,
    string DatabaseName,
    string StartupShortcutFileName,
    string EnvironmentPrefix);

/// <summary>
/// The names the app had before it became Mystats: Allstats, and before that Cockpit. They are read only to carry an
/// existing install over: by <see cref="LegacyNameMigration"/>, by <see cref="ProcessEnvironmentVariables"/>
/// (the environment fallback) and by the startup shortcut. Nothing else names them.
/// </summary>
public static class LegacyNames
{
    /// <summary>The name from December 2026 until the rename to Mystats.</summary>
    public static LegacyName Allstats { get; } = new("Allstats", "Allstats", "Allstats:", "allstats", "Allstats.lnk", "ALLSTATS_");

    /// <summary>The first name, until December 2026. Its database kept the name <c>cockpit</c> through the later renames.</summary>
    public static LegacyName Cockpit { get; } = new("Cockpit", "Cockpit", "Cockpit:", "cockpit", "Cockpit.lnk", "COCKPIT_");

    /// <summary>Every former name, the newest first: an install is carried over from the newest one it has.</summary>
    public static IReadOnlyList<LegacyName> All { get; } = [Allstats, Cockpit];

    /// <summary>
    /// The markers the earlier carry-overs left in their data folder. They describe that folder, so they are not copied.
    /// </summary>
    public static IReadOnlyList<string> MarkerFileNames { get; } = ["migrated-from-cockpit.done"];

    /// <summary>Prefix of the current environment variables.</summary>
    public const string EnvironmentPrefix = "MYSTATS_";

    /// <summary>
    /// The former names of a <c>MYSTATS_*</c> variable, the newest first (<c>ALLSTATS_X</c>, then <c>COCKPIT_X</c>), or none
    /// for any other variable.
    /// </summary>
    public static IReadOnlyList<string> EnvironmentVariables(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length <= EnvironmentPrefix.Length || !name.StartsWith(EnvironmentPrefix, StringComparison.Ordinal))
        {
            return [];
        }

        string suffix = name[EnvironmentPrefix.Length..];
        return [.. All.Select(legacy => legacy.EnvironmentPrefix + suffix)];
    }
}

/// <summary>An install under a former name: its folders and its vault entries (in tests, temp folders and in-memory vaults).</summary>
/// <param name="Name">The former name.</param>
/// <param name="Paths">Its settings and data folders.</param>
/// <param name="Vault">Its Credential Manager entries.</param>
public sealed record LegacyInstall(LegacyName Name, MystatsPaths Paths, ISecretVault Vault);

/// <summary>What <see cref="LegacyNameMigration.Run"/> did. Counts and a former name only: it never carries a value or a path.</summary>
/// <param name="Ran">False when the marker said it had already run.</param>
/// <param name="FoundLegacyInstall">Whether a folder or a vault entry of a former name existed.</param>
/// <param name="FilesCopied">Files copied from the former settings and data folders.</param>
/// <param name="SecretsCopied">Vault entries copied from the former prefix.</param>
/// <param name="KeptLegacyDatabase">Whether <c>databaseName</c> was written to keep the install on its former database.</param>
/// <param name="CopiedFrom">The former name the install was copied from, or <c>null</c> when none was found.</param>
public sealed record LegacyMigrationResult(
    bool Ran,
    bool FoundLegacyInstall,
    int FilesCopied,
    int SecretsCopied,
    bool KeptLegacyDatabase,
    string? CopiedFrom = null);

/// <summary>
/// Carries an install of a former name (<see cref="LegacyNames.All"/>) over to Mystats, once. It takes the newest former
/// name that has a settings folder, a data folder or a data key in the vault, and <b>copies</b> (never moves) its settings
/// folder, data folder and Credential Manager entries to the new names. It keeps the install on the database it already
/// has by writing that name's <see cref="LegacyName.DatabaseName"/> into <c>settings.json</c> when the file names none (an
/// Allstats install that came from Cockpit already names <c>cockpit</c>, which stays). Older names are not read: a secret
/// the newer install deleted (a sign-out) must not come back. The old folders and entries stay as they were, as a backup.
/// A marker file in the data folder makes every later start skip it. Nothing is logged and no value leaves this class.
/// </summary>
public sealed class LegacyNameMigration
{
    /// <summary>The marker written to the data folder once the migration has run.</summary>
    public const string MarkerFileName = "migrated-from-former-name.done";

    private const string DatabaseNameProperty = "databaseName";

    private readonly MystatsPaths _current;
    private readonly ISecretVault _currentVault;
    private readonly IReadOnlyList<LegacyInstall> _legacy;

    /// <summary>Creates the migration between explicit folders and vaults (tests use temp folders and in-memory vaults).</summary>
    /// <param name="current">The Mystats folders.</param>
    /// <param name="currentVault">The Mystats vault entries.</param>
    /// <param name="legacy">The installs of the former names, the newest first.</param>
    public LegacyNameMigration(MystatsPaths current, ISecretVault currentVault, IReadOnlyList<LegacyInstall> legacy)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(currentVault);
        ArgumentNullException.ThrowIfNull(legacy);
        _current = current;
        _currentVault = currentVault;
        _legacy = legacy;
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

        if (environment.Get(MystatsPaths.SettingsDirectoryVariable) is not null
            || environment.Get(MystatsPaths.DataDirectoryVariable) is not null
            || environment.Get(SecretCatalog.VaultPrefixVariable) is not null)
        {
            return null;
        }

        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // A loop rather than a lambda: the platform check above does not reach into a lambda.
        var legacy = new List<LegacyInstall>(LegacyNames.All.Count);
        foreach (LegacyName name in LegacyNames.All)
        {
            legacy.Add(new LegacyInstall(
                name,
                new MystatsPaths(Path.Combine(roaming, name.FolderName), Path.Combine(local, name.FolderName)),
                new WindowsCredentialVault(name.VaultTargetPrefix)));
        }

        return new LegacyNameMigration(
            MystatsPaths.Resolve(environment),
            new WindowsCredentialVault(SecretCatalog.VaultTargetPrefix),
            legacy);
    }

    /// <summary>
    /// Runs the migration unless the marker says it already did. The order matters: the settings come first, so the install
    /// is on its former database before the data key is copied; a failure leaves no marker and the next start retries
    /// (each step skips what is already there).
    /// </summary>
    /// <exception cref="IOException">A file could not be copied (for example, the former app holds it open).</exception>
    /// <exception cref="MystatsConfigurationException">The vault could not be read or written.</exception>
    public LegacyMigrationResult Run()
    {
        string marker = Path.Combine(_current.DataDirectory, MarkerFileName);
        if (File.Exists(marker))
        {
            return new LegacyMigrationResult(false, false, 0, 0, false);
        }

        int files = 0;
        int secrets = 0;
        bool keptDatabase = false;
        LegacyInstall? found = _legacy.FirstOrDefault(Exists);
        if (found is not null)
        {
            if (Directory.Exists(found.Paths.SettingsDirectory))
            {
                files += CopyMissingFiles(found.Paths.SettingsDirectory, _current.SettingsDirectory, skipMarkers: false);
            }

            keptDatabase = KeepLegacyDatabase(_current.SettingsFile, found.Name.DatabaseName);
            secrets = CopyMissingSecrets(found.Vault);
            if (Directory.Exists(found.Paths.DataDirectory))
            {
                files += CopyMissingFiles(found.Paths.DataDirectory, _current.DataDirectory, skipMarkers: true);
            }
        }

        Directory.CreateDirectory(_current.DataDirectory);
        File.WriteAllText(
            marker,
            found is null
                ? "No install of a former name (Allstats, Cockpit) was found.\n"
                : $"Settings, data and vault entries of the former name ({found.Name.Name}) were copied here. The originals were left as they were.\n");
        return new LegacyMigrationResult(true, found is not null, files, secrets, keptDatabase, found?.Name.Name);
    }

    private static bool Exists(LegacyInstall install) =>
        Directory.Exists(install.Paths.SettingsDirectory)
        || Directory.Exists(install.Paths.DataDirectory)
        || !string.IsNullOrEmpty(install.Vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));

    /// <summary>
    /// Copies every file of <paramref name="source"/> that <paramref name="target"/> does not have yet. With
    /// <paramref name="skipMarkers"/>, the markers of earlier carry-overs at the top of the folder stay behind.
    /// </summary>
    private static int CopyMissingFiles(string source, string target, bool skipMarkers)
    {
        int copied = 0;
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            if (skipMarkers && (relative == MarkerFileName || LegacyNames.MarkerFileNames.Contains(relative)))
            {
                continue;
            }

            string destination = Path.Combine(target, relative);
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
    /// Writes <c>databaseName</c> = <paramref name="databaseName"/> into the settings when they do not name a database,
    /// because the default changed with the rename and the existing data is in the former database.
    /// </summary>
    private static bool KeepLegacyDatabase(string settingsFile, string databaseName)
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

        settings[DatabaseNameProperty] = databaseName;
        Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
        File.WriteAllText(settingsFile, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }

    /// <summary>Copies each catalog secret the current vault lacks from the former prefix. Values are never logged.</summary>
    private int CopyMissingSecrets(ISecretVault legacyVault)
    {
        int copied = 0;
        foreach (SecretKey key in SecretCatalog.All)
        {
            string name = SecretCatalog.VaultName(key);
            if (!string.IsNullOrEmpty(_currentVault.Read(name)))
            {
                continue;
            }

            string? value = legacyVault.Read(name);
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

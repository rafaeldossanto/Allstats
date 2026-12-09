using System.Text.Json.Nodes;
using Mystats.Core.Config;
using Mystats.Tests.Support;

namespace Mystats.Tests.Config;

/// <summary>
/// The carry-over from the former names (Allstats, and before it Cockpit). Everything runs on temp folders and in-memory
/// vaults with invented values: no test reads the real <c>%APPDATA%</c>, <c>%LOCALAPPDATA%</c> or Credential Manager entries.
/// </summary>
public sealed class LegacyNameMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mystats-tests-" + Guid.NewGuid().ToString("N"));
    private readonly InMemorySecretVault _vault = new();
    private readonly InMemorySecretVault _allstatsVault = new();
    private readonly InMemorySecretVault _cockpitVault = new();

    public LegacyNameMigrationTests()
    {
        Current = PathsFor("Mystats");
        Allstats = PathsFor("Allstats");
        Cockpit = PathsFor("Cockpit");
    }

    private MystatsPaths Current { get; }

    private MystatsPaths Allstats { get; }

    private MystatsPaths Cockpit { get; }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private MystatsPaths PathsFor(string folder) => new(Path.Combine(_root, "roaming", folder), Path.Combine(_root, "local", folder));

    private LegacyNameMigration Migration() => new(
        Current,
        _vault,
        [
            new LegacyInstall(LegacyNames.Allstats, Allstats, _allstatsVault),
            new LegacyInstall(LegacyNames.Cockpit, Cockpit, _cockpitVault),
        ]);

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string? DatabaseNameIn(string settingsFile) =>
        JsonNode.Parse(File.ReadAllText(settingsFile))?["databaseName"]?.GetValue<string>();

    [Fact]
    public void An_allstats_install_is_copied_and_stays_on_its_database()
    {
        Write(Allstats.SettingsFile, """{ "closeToTray": false, "hideValues": true }""");
        Write(Path.Combine(Allstats.DataDirectory, "ai", "ledger-2026-01.json"), "ledger");
        Write(Path.Combine(Allstats.DataDirectory, "ai", "import.done"), "done");
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.StravaRefreshToken), "fake-refresh-token");

        LegacyMigrationResult result = Migration().Run();

        Assert.True(result.Ran);
        Assert.True(result.FoundLegacyInstall);
        Assert.Equal("Allstats", result.CopiedFrom);
        Assert.Equal(3, result.FilesCopied);
        Assert.Equal(2, result.SecretsCopied);
        Assert.True(result.KeptLegacyDatabase);

        Assert.Equal("ledger", File.ReadAllText(Path.Combine(Current.DataDirectory, "ai", "ledger-2026-01.json")));
        Assert.True(File.Exists(Path.Combine(Current.DataDirectory, "ai", "import.done")));
        Assert.Equal("fake-data-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
        Assert.Equal("fake-refresh-token", _vault.Read(SecretCatalog.VaultName(SecretKey.StravaRefreshToken)));

        // The settings the user had are kept, and the store reads the former database.
        MystatsSettings settings = new JsonSettingsStore(Current).Current;
        Assert.False(settings.CloseToTray);
        Assert.True(settings.HideValues);
        Assert.Equal(LegacyNames.Allstats.DatabaseName, settings.DatabaseName);
        Assert.Equal("allstats", settings.DatabaseName);
    }

    [Fact]
    public void A_cockpit_install_that_never_became_allstats_is_copied_and_stays_on_its_database()
    {
        Write(Cockpit.SettingsFile, """{ "hideValues": true }""");
        Write(Path.Combine(Cockpit.DataDirectory, "note.txt"), "x");
        _cockpitVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");

        LegacyMigrationResult result = Migration().Run();

        Assert.Equal("Cockpit", result.CopiedFrom);
        Assert.True(result.KeptLegacyDatabase);
        Assert.Equal("cockpit", DatabaseNameIn(Current.SettingsFile));
        Assert.Equal("x", File.ReadAllText(Path.Combine(Current.DataDirectory, "note.txt")));
        Assert.Equal("fake-data-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void With_both_former_names_only_the_newest_is_copied()
    {
        // An Allstats install that came from Cockpit: its settings already name the cockpit database, and the Cockpit
        // originals were left behind. A token signed out under Allstats must not come back from Cockpit.
        Write(Allstats.SettingsFile, """{ "databaseName": "cockpit" }""");
        Write(Path.Combine(Allstats.DataDirectory, "note.txt"), "allstats");
        Write(Path.Combine(Allstats.DataDirectory, "migrated-from-cockpit.done"), "marker");
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");
        Write(Cockpit.SettingsFile, """{ "hideValues": true }""");
        Write(Path.Combine(Cockpit.DataDirectory, "note.txt"), "cockpit");
        Write(Path.Combine(Cockpit.DataDirectory, "only-in-cockpit.txt"), "old");
        _cockpitVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");
        _cockpitVault.Write(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken), "fake-signed-out-token");

        LegacyMigrationResult result = Migration().Run();

        Assert.Equal("Allstats", result.CopiedFrom);
        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("cockpit", DatabaseNameIn(Current.SettingsFile));
        Assert.Equal("allstats", File.ReadAllText(Path.Combine(Current.DataDirectory, "note.txt")));
        Assert.False(File.Exists(Path.Combine(Current.DataDirectory, "only-in-cockpit.txt")));
        Assert.Null(_vault.Read(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken)));
        Assert.False(new JsonSettingsStore(Current).Current.HideValues);

        // The earlier carry-over's marker describes the Allstats folder; only this migration's marker is here.
        Assert.False(File.Exists(Path.Combine(Current.DataDirectory, "migrated-from-cockpit.done")));
        Assert.True(File.Exists(Path.Combine(Current.DataDirectory, LegacyNameMigration.MarkerFileName)));
        Assert.Equal(2, result.FilesCopied);
    }

    [Fact]
    public void The_originals_are_left_as_they_were()
    {
        Write(Allstats.SettingsFile, """{ "hideValues": true }""");
        Write(Path.Combine(Allstats.DataDirectory, "note.txt"), "x");
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");

        Migration().Run();

        Assert.Equal("""{ "hideValues": true }""", File.ReadAllText(Allstats.SettingsFile));
        Assert.True(File.Exists(Path.Combine(Allstats.DataDirectory, "note.txt")));
        Assert.Equal("fake-data-key", _allstatsVault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void A_database_the_former_settings_named_is_kept()
    {
        Write(Allstats.SettingsFile, """{ "databaseName": "minha_base" }""");

        LegacyMigrationResult result = Migration().Run();

        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("minha_base", DatabaseNameIn(Current.SettingsFile));
    }

    [Fact]
    public void A_vault_key_alone_still_keeps_the_former_database()
    {
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");

        LegacyMigrationResult result = Migration().Run();

        Assert.True(result.FoundLegacyInstall);
        Assert.True(result.KeptLegacyDatabase);
        Assert.Equal(LegacyNames.Allstats.DatabaseName, DatabaseNameIn(Current.SettingsFile));
        Assert.Equal("fake-data-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void What_already_exists_under_the_new_name_is_never_overwritten()
    {
        Write(Allstats.SettingsFile, """{ "hideValues": true }""");
        Write(Current.SettingsFile, """{ "hideValues": false, "databaseName": "mystats" }""");
        Write(Path.Combine(Allstats.DataDirectory, "note.txt"), "old");
        Write(Path.Combine(Current.DataDirectory, "note.txt"), "new");
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-old-key");
        _vault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-new-key");

        LegacyMigrationResult result = Migration().Run();

        Assert.Equal(0, result.FilesCopied);
        Assert.Equal(0, result.SecretsCopied);
        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("mystats", DatabaseNameIn(Current.SettingsFile));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Current.DataDirectory, "note.txt")));
        Assert.Equal("fake-new-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void It_runs_once_so_a_secret_deleted_later_does_not_come_back()
    {
        _allstatsVault.Write(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken), "fake-refresh-token");
        Write(Path.Combine(Allstats.DataDirectory, "note.txt"), "x");
        Migration().Run();
        Assert.True(File.Exists(Path.Combine(Current.DataDirectory, LegacyNameMigration.MarkerFileName)));

        // "Sign in again" deletes the token; the next start must not restore the old one.
        _vault.Delete(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken));
        LegacyMigrationResult second = Migration().Run();

        Assert.False(second.Ran);
        Assert.Null(_vault.Read(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken)));
    }

    [Fact]
    public void A_new_install_gets_only_the_marker()
    {
        LegacyMigrationResult result = Migration().Run();

        Assert.True(result.Ran);
        Assert.False(result.FoundLegacyInstall);
        Assert.Null(result.CopiedFrom);
        Assert.False(File.Exists(Current.SettingsFile));
        Assert.True(File.Exists(Path.Combine(Current.DataDirectory, LegacyNameMigration.MarkerFileName)));
        Assert.Equal("mystats", new JsonSettingsStore(Current).Current.DatabaseName);
    }

    [Fact]
    public void Broken_former_settings_are_copied_untouched_and_left_for_the_store_to_report()
    {
        Write(Allstats.SettingsFile, "{ not json");

        LegacyMigrationResult result = Migration().Run();

        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("{ not json", File.ReadAllText(Current.SettingsFile));
        Assert.Throws<MystatsConfigurationException>(() => new JsonSettingsStore(Current));
    }

    [Theory]
    [InlineData(MystatsPaths.SettingsDirectoryVariable)]
    [InlineData(MystatsPaths.DataDirectoryVariable)]
    [InlineData(SecretCatalog.VaultPrefixVariable)]
    public void An_isolated_run_never_migrates(string overrideVariable)
    {
        var environment = new FakeEnvironment().Set(overrideVariable, Path.Combine(_root, "isolated"));

        Assert.Null(LegacyNameMigration.ForCurrentUser(environment));
    }

    [Fact]
    public void The_former_names_are_listed_newest_first()
    {
        Assert.Equal(new[] { "Allstats", "Cockpit" }, LegacyNames.All.Select(name => name.Name));
        Assert.Equal(new[] { "Allstats:", "Cockpit:" }, LegacyNames.All.Select(name => name.VaultTargetPrefix));
        Assert.Equal(new[] { "allstats", "cockpit" }, LegacyNames.All.Select(name => name.DatabaseName));
        Assert.Equal(new[] { "Allstats.lnk", "Cockpit.lnk" }, LegacyNames.All.Select(name => name.StartupShortcutFileName));
    }

    [Theory]
    [InlineData("MYSTATS_MONGO_URI", "ALLSTATS_MONGO_URI", "COCKPIT_MONGO_URI")]
    [InlineData("MYSTATS_DATA_KEY", "ALLSTATS_DATA_KEY", "COCKPIT_DATA_KEY")]
    [InlineData("MYSTATS_X", "ALLSTATS_X", "COCKPIT_X")]
    public void Mystats_variables_have_their_former_names_newest_first(string name, string allstats, string cockpit)
    {
        Assert.Equal(new[] { allstats, cockpit }, LegacyNames.EnvironmentVariables(name));
    }

    [Theory]
    [InlineData("MYSTATS_")]
    [InlineData("PLUGGY_CLIENT_ID")]
    [InlineData("mystats_mongo_uri")]
    [InlineData("ALLSTATS_MONGO_URI")]
    public void Other_variables_have_no_former_name(string name)
    {
        Assert.Empty(LegacyNames.EnvironmentVariables(name));
    }

    [Fact]
    public void The_process_environment_falls_back_to_the_former_names_newest_first()
    {
        // Invented variable names, so the test never reads a real setting.
        string suffix = "TEST_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        string current = LegacyNames.EnvironmentPrefix + suffix;
        string allstats = LegacyNames.Allstats.EnvironmentPrefix + suffix;
        string cockpit = LegacyNames.Cockpit.EnvironmentPrefix + suffix;
        var environment = new ProcessEnvironmentVariables();
        try
        {
            Environment.SetEnvironmentVariable(cockpit, "oldest");
            Assert.Equal("oldest", environment.Get(current));

            Environment.SetEnvironmentVariable(allstats, "old");
            Assert.Equal("old", environment.Get(current));

            Environment.SetEnvironmentVariable(current, "new");
            Assert.Equal("new", environment.Get(current));
        }
        finally
        {
            Environment.SetEnvironmentVariable(current, null);
            Environment.SetEnvironmentVariable(allstats, null);
            Environment.SetEnvironmentVariable(cockpit, null);
        }

        Assert.Null(environment.Get(current));
    }

    [Fact]
    public void The_database_variable_overrides_the_file_for_servers()
    {
        Write(Current.SettingsFile, """{ "databaseName": "mystats", "demoMode": true }""");
        var environment = new FakeEnvironment().Set(JsonSettingsStore.DatabaseNameVariable, LegacyNames.Cockpit.DatabaseName);

        MystatsSettings settings = new JsonSettingsStore(Current, environment).Current;

        Assert.Equal("cockpit", settings.DatabaseName);
        Assert.Equal("cockpit" + MystatsSettings.DemoDatabaseSuffix, settings.EffectiveDatabaseName);
        Assert.Equal("cockpit", new JsonSettingsStore(Paths(), environment).Current.DatabaseName);
        Assert.Equal("mystats", new JsonSettingsStore(Paths()).Current.DatabaseName);
    }

    private MystatsPaths Paths() => new(Path.Combine(_root, "empty", "settings"), Path.Combine(_root, "empty", "data"));
}

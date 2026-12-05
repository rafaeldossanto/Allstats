using System.Text.Json.Nodes;
using Allstats.Core.Config;
using Allstats.Tests.Support;

namespace Allstats.Tests.Config;

/// <summary>
/// The carry-over from the former name (Cockpit). Everything runs on temp folders and in-memory vaults with invented values:
/// no test reads the real <c>%APPDATA%</c>, <c>%LOCALAPPDATA%</c> or Credential Manager entries.
/// </summary>
public sealed class LegacyNameMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "allstats-tests-" + Guid.NewGuid().ToString("N"));
    private readonly InMemorySecretVault _vault = new();
    private readonly InMemorySecretVault _legacyVault = new();

    public LegacyNameMigrationTests()
    {
        Current = new AllstatsPaths(Path.Combine(_root, "roaming", "Allstats"), Path.Combine(_root, "local", "Allstats"));
        Legacy = new AllstatsPaths(Path.Combine(_root, "roaming", "Cockpit"), Path.Combine(_root, "local", "Cockpit"));
    }

    private AllstatsPaths Current { get; }

    private AllstatsPaths Legacy { get; }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private LegacyNameMigration Migration() => new(Current, Legacy, _vault, _legacyVault);

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string? DatabaseNameIn(string settingsFile) =>
        JsonNode.Parse(File.ReadAllText(settingsFile))?["databaseName"]?.GetValue<string>();

    [Fact]
    public void A_former_install_is_copied_and_stays_on_its_database()
    {
        Write(Legacy.SettingsFile, """{ "closeToTray": false, "hideValues": true }""");
        Write(Path.Combine(Legacy.DataDirectory, "ai", "ledger-2026-01.json"), "ledger");
        Write(Path.Combine(Legacy.DataDirectory, "ai", "import.done"), "done");
        _legacyVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");
        _legacyVault.Write(SecretCatalog.VaultName(SecretKey.StravaRefreshToken), "fake-refresh-token");

        LegacyMigrationResult result = Migration().Run();

        Assert.True(result.Ran);
        Assert.True(result.FoundLegacyInstall);
        Assert.Equal(3, result.FilesCopied);
        Assert.Equal(2, result.SecretsCopied);
        Assert.True(result.KeptLegacyDatabase);

        Assert.Equal("ledger", File.ReadAllText(Path.Combine(Current.DataDirectory, "ai", "ledger-2026-01.json")));
        Assert.True(File.Exists(Path.Combine(Current.DataDirectory, "ai", "import.done")));
        Assert.Equal("fake-data-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
        Assert.Equal("fake-refresh-token", _vault.Read(SecretCatalog.VaultName(SecretKey.StravaRefreshToken)));

        // The settings the user had are kept, and the store reads the former database.
        AllstatsSettings settings = new JsonSettingsStore(Current).Current;
        Assert.False(settings.CloseToTray);
        Assert.True(settings.HideValues);
        Assert.Equal(LegacyNames.DatabaseName, settings.DatabaseName);
    }

    [Fact]
    public void The_originals_are_left_as_they_were()
    {
        Write(Legacy.SettingsFile, """{ "hideValues": true }""");
        Write(Path.Combine(Legacy.DataDirectory, "note.txt"), "x");
        _legacyVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");

        Migration().Run();

        Assert.Equal("""{ "hideValues": true }""", File.ReadAllText(Legacy.SettingsFile));
        Assert.True(File.Exists(Path.Combine(Legacy.DataDirectory, "note.txt")));
        Assert.Equal("fake-data-key", _legacyVault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void A_database_the_former_settings_named_is_kept()
    {
        Write(Legacy.SettingsFile, """{ "databaseName": "minha_base" }""");

        LegacyMigrationResult result = Migration().Run();

        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("minha_base", DatabaseNameIn(Current.SettingsFile));
    }

    [Fact]
    public void A_vault_key_alone_still_keeps_the_former_database()
    {
        _legacyVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-data-key");

        LegacyMigrationResult result = Migration().Run();

        Assert.True(result.FoundLegacyInstall);
        Assert.True(result.KeptLegacyDatabase);
        Assert.Equal(LegacyNames.DatabaseName, DatabaseNameIn(Current.SettingsFile));
        Assert.Equal("fake-data-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void What_already_exists_under_the_new_name_is_never_overwritten()
    {
        Write(Legacy.SettingsFile, """{ "hideValues": true }""");
        Write(Current.SettingsFile, """{ "hideValues": false, "databaseName": "allstats" }""");
        Write(Path.Combine(Legacy.DataDirectory, "note.txt"), "old");
        Write(Path.Combine(Current.DataDirectory, "note.txt"), "new");
        _legacyVault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-old-key");
        _vault.Write(SecretCatalog.VaultName(SecretKey.DataKey), "fake-new-key");

        LegacyMigrationResult result = Migration().Run();

        Assert.Equal(0, result.FilesCopied);
        Assert.Equal(0, result.SecretsCopied);
        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("allstats", DatabaseNameIn(Current.SettingsFile));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Current.DataDirectory, "note.txt")));
        Assert.Equal("fake-new-key", _vault.Read(SecretCatalog.VaultName(SecretKey.DataKey)));
    }

    [Fact]
    public void It_runs_once_so_a_secret_deleted_later_does_not_come_back()
    {
        _legacyVault.Write(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken), "fake-refresh-token");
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
        Assert.False(File.Exists(Current.SettingsFile));
        Assert.True(File.Exists(Path.Combine(Current.DataDirectory, LegacyNameMigration.MarkerFileName)));
        Assert.Equal("allstats", new JsonSettingsStore(Current).Current.DatabaseName);
    }

    [Fact]
    public void Broken_former_settings_are_copied_untouched_and_left_for_the_store_to_report()
    {
        Write(Legacy.SettingsFile, "{ not json");

        LegacyMigrationResult result = Migration().Run();

        Assert.False(result.KeptLegacyDatabase);
        Assert.Equal("{ not json", File.ReadAllText(Current.SettingsFile));
        Assert.Throws<AllstatsConfigurationException>(() => new JsonSettingsStore(Current));
    }

    [Theory]
    [InlineData(AllstatsPaths.SettingsDirectoryVariable)]
    [InlineData(AllstatsPaths.DataDirectoryVariable)]
    [InlineData(SecretCatalog.VaultPrefixVariable)]
    public void An_isolated_run_never_migrates(string overrideVariable)
    {
        var environment = new FakeEnvironment().Set(overrideVariable, Path.Combine(_root, "isolated"));

        Assert.Null(LegacyNameMigration.ForCurrentUser(environment));
    }

    [Theory]
    [InlineData("ALLSTATS_MONGO_URI", "COCKPIT_MONGO_URI")]
    [InlineData("ALLSTATS_DATA_KEY", "COCKPIT_DATA_KEY")]
    [InlineData("ALLSTATS_X", "COCKPIT_X")]
    [InlineData("ALLSTATS_", null)]
    [InlineData("PLUGGY_CLIENT_ID", null)]
    [InlineData("allstats_mongo_uri", null)]
    public void Only_allstats_variables_have_a_former_name(string name, string? expected)
    {
        Assert.Equal(expected, LegacyNames.EnvironmentVariable(name));
    }

    [Fact]
    public void The_process_environment_falls_back_to_the_former_name()
    {
        // Invented variable names, so the test never reads a real setting.
        string suffix = "TEST_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        string current = LegacyNames.EnvironmentPrefix + suffix;
        string legacy = LegacyNames.LegacyEnvironmentPrefix + suffix;
        var environment = new ProcessEnvironmentVariables();
        try
        {
            Environment.SetEnvironmentVariable(legacy, "old");
            Assert.Equal("old", environment.Get(current));

            Environment.SetEnvironmentVariable(current, "new");
            Assert.Equal("new", environment.Get(current));
        }
        finally
        {
            Environment.SetEnvironmentVariable(current, null);
            Environment.SetEnvironmentVariable(legacy, null);
        }

        Assert.Null(environment.Get(current));
    }

    [Fact]
    public void The_database_variable_overrides_the_file_for_servers()
    {
        Write(Current.SettingsFile, """{ "databaseName": "allstats", "demoMode": true }""");
        var environment = new FakeEnvironment().Set(JsonSettingsStore.DatabaseNameVariable, LegacyNames.DatabaseName);

        AllstatsSettings settings = new JsonSettingsStore(Current, environment).Current;

        Assert.Equal(LegacyNames.DatabaseName, settings.DatabaseName);
        Assert.Equal(LegacyNames.DatabaseName + AllstatsSettings.DemoDatabaseSuffix, settings.EffectiveDatabaseName);
        Assert.Equal(LegacyNames.DatabaseName, new JsonSettingsStore(Paths(), environment).Current.DatabaseName);
        Assert.Equal("allstats", new JsonSettingsStore(Paths()).Current.DatabaseName);
    }

    private AllstatsPaths Paths() => new(Path.Combine(_root, "empty", "settings"), Path.Combine(_root, "empty", "data"));
}

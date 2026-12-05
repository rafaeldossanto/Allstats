using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Tests.Support;

namespace Allstats.Tests.Config;

public sealed class SettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "allstats-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private AllstatsPaths Paths => new(Path.Combine(_directory, "settings"), Path.Combine(_directory, "data"));

    [Fact]
    public void Paths_follow_the_environment_overrides()
    {
        var environment = new FakeEnvironment()
            .Set(AllstatsPaths.SettingsDirectoryVariable, "C:\\x\\settings")
            .Set(AllstatsPaths.DataDirectoryVariable, "C:\\x\\data");

        AllstatsPaths paths = AllstatsPaths.Resolve(environment);

        Assert.Equal("C:\\x\\settings", paths.SettingsDirectory);
        Assert.Equal("C:\\x\\data", paths.DataDirectory);
        Assert.Equal(Path.Combine("C:\\x\\settings", "settings.json"), paths.SettingsFile);
    }

    [Fact]
    public void Paths_default_to_the_per_user_folders()
    {
        AllstatsPaths paths = AllstatsPaths.Resolve(new FakeEnvironment());

        Assert.EndsWith("Allstats", paths.SettingsDirectory);
        Assert.EndsWith("Allstats", paths.DataDirectory);
        Assert.NotEqual(paths.SettingsDirectory, paths.DataDirectory);
    }

    [Fact]
    public void Ai_data_dir_lives_under_the_data_directory_and_the_miniinfos_source_follows_its_override()
    {
        var environment = new FakeEnvironment()
            .Set(AllstatsPaths.DataDirectoryVariable, "C:\\x\\data")
            .Set(AllstatsPaths.MiniInfosSourceDirectoryVariable, "C:\\x\\miniinfos");

        AllstatsPaths paths = AllstatsPaths.Resolve(environment);

        Assert.Equal(Path.Combine("C:\\x\\data", "ai"), paths.AiDataDir);
        Assert.Equal("C:\\x\\miniinfos", paths.MiniInfosSourceDirectory);
    }

    [Fact]
    public void The_miniinfos_source_defaults_to_its_per_user_folder()
    {
        AllstatsPaths paths = AllstatsPaths.Resolve(new FakeEnvironment());

        Assert.EndsWith("MiniInfos", paths.MiniInfosSourceDirectory);
        Assert.NotEqual(paths.AiDataDir, paths.MiniInfosSourceDirectory);
    }

    [Fact]
    public void Defaults_when_there_is_no_file()
    {
        var store = new JsonSettingsStore(Paths);

        Assert.False(store.Current.DemoMode);
        Assert.Equal("allstats", store.Current.EffectiveDatabaseName);
        Assert.True(store.Current.IsSourceActive(SourceIds.Ai));
        Assert.Empty(store.Current.Sites);
    }

    [Fact]
    public void Demo_mode_switches_database_sites_and_stops_collectors()
    {
        var settings = new AllstatsSettings { DemoMode = true, Sites = [new SiteSettings { Id = "real", Name = "Real", Url = "https://real.example.com" }] };

        Assert.Equal("allstats_demo", settings.EffectiveDatabaseName);
        Assert.Equal(DemoCatalog.Sites, settings.EffectiveSites);
        Assert.All(SourceIds.All, id => Assert.False(settings.IsSourceActive(id)));
    }

    [Fact]
    public async Task Round_trips_through_the_file_and_raises_Changed()
    {
        var store = new JsonSettingsStore(Paths);
        AllstatsSettings? seen = null;
        store.Changed += (_, s) => seen = s;
        AllstatsSettings settings = new AllstatsSettings
        {
            DemoMode = true,
            DatabaseName = "other",
            Finance = new FinanceSettings { PluggyItemIds = ["item-1", "item-2"] },
            Sites = [new SiteSettings { Id = "s1", Name = "Site", Url = "https://example.com", CloudflareZoneId = "zone", WebAnalyticsSiteTag = "tag", CloudflareAccountId = "account" }],
        }.WithSource(SourceIds.Finance, new SourceSettings { Enabled = false, Interval = TimeSpan.FromHours(6) });

        await store.SaveAsync(settings, TestContext.Current.CancellationToken);

        Assert.Same(settings, seen);
        var reloaded = new JsonSettingsStore(Paths).Current;
        Assert.True(reloaded.DemoMode);
        Assert.Equal("other_demo", reloaded.EffectiveDatabaseName);
        Assert.Equal(["item-1", "item-2"], reloaded.Finance.PluggyItemIds);
        Assert.Equal("zone", reloaded.Sites[0].CloudflareZoneId);
        Assert.Equal("tag", reloaded.Sites[0].WebAnalyticsSiteTag);
        Assert.Equal("account", reloaded.Sites[0].CloudflareAccountId);
        Assert.False(reloaded.GetSource(SourceIds.Finance).Enabled);
        Assert.Equal(TimeSpan.FromHours(6), reloaded.GetSource(SourceIds.Finance).Interval);
        Assert.True(reloaded.GetSource(SourceIds.Ai).Enabled);
    }

    [Fact]
    public async Task Saving_leaves_no_temporary_file_and_replaces_an_existing_one()
    {
        var store = new JsonSettingsStore(Paths);

        await store.SaveAsync(new AllstatsSettings { DatabaseName = "one" }, TestContext.Current.CancellationToken);
        await store.SaveAsync(new AllstatsSettings { DatabaseName = "two" }, TestContext.Current.CancellationToken);

        Assert.Equal(["settings.json"], Directory.GetFiles(Paths.SettingsDirectory).Select(Path.GetFileName));
        Assert.Equal("two", new JsonSettingsStore(Paths).Current.DatabaseName);
    }

    [Fact]
    public async Task The_file_holds_no_secret_fields()
    {
        var store = new JsonSettingsStore(Paths);
        await store.SaveAsync(new AllstatsSettings(), TestContext.Current.CancellationToken);

        string json = await File.ReadAllTextAsync(Paths.SettingsFile, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mongodb://", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_corrupt_file_fails_with_a_message_that_does_not_quote_it()
    {
        Directory.CreateDirectory(Paths.SettingsDirectory);
        File.WriteAllText(Paths.SettingsFile, "{ \"databaseName\": \"leak-me\" ");

        AllstatsConfigurationException error = Assert.Throws<AllstatsConfigurationException>(() => new JsonSettingsStore(Paths));

        Assert.DoesNotContain("leak-me", error.Message);
    }
}

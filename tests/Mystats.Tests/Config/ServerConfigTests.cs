using Mystats.Core.Config;
using Mystats.Tests.Support;

namespace Mystats.Tests.Config;

public sealed class ServerConfigTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mystats-settings-" + Guid.NewGuid().ToString("N"));

    public ServerConfigTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_vault_is_the_default_unless_aws_is_asked()
    {
        Assert.Equal(new VaultConfig(VaultKind.Default, "mystats/"), VaultConfig.FromEnvironment(new FakeEnvironment()));
        Assert.Equal(new VaultConfig(VaultKind.Aws, "mystats/"), VaultConfig.FromEnvironment(new FakeEnvironment().Set("MYSTATS_VAULT", "AWS")));
        Assert.Equal("lab/mystats-", VaultConfig.FromEnvironment(new FakeEnvironment().Set("MYSTATS_VAULT", "aws").Set("MYSTATS_VAULT_AWS_PREFIX", "lab/mystats-")).AwsPrefix);
    }

    [Theory]
    [InlineData("MYSTATS_VAULT", "azure")]
    [InlineData("MYSTATS_VAULT_AWS_PREFIX", "bad prefix")]
    [InlineData("MYSTATS_VAULT_AWS_PREFIX", "bad*")]
    public void Bad_vault_settings_are_refused(string variable, string value)
    {
        Assert.Throws<MystatsConfigurationException>(() => VaultConfig.FromEnvironment(new FakeEnvironment().Set(variable, value)));
    }

    [Fact]
    public void The_worker_settings_path_must_exist()
    {
        string path = Path.Combine(_folder, "settings.json");
        Assert.Throws<MystatsConfigurationException>(() => WorkerConfig.FromEnvironment(new FakeEnvironment()));
        Assert.Throws<MystatsConfigurationException>(() => WorkerConfig.FromEnvironment(new FakeEnvironment().Set("MYSTATS_SETTINGS_PATH", path)));

        File.WriteAllText(path, "{}");
        Assert.Equal(path, WorkerConfig.FromEnvironment(new FakeEnvironment().Set("MYSTATS_SETTINGS_PATH", path)).SettingsPath);
    }

    [Fact]
    public async Task Read_only_settings_load_reload_on_change_and_refuse_saving()
    {
        string path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{ "databaseName": "mystats", "finance": { "pluggyItemIds": ["item-1"] } }""");
        var store = new ReadOnlySettingsStore(path);
        MystatsSettings? changed = null;
        store.Changed += (_, s) => changed = s;

        Assert.Equal(["item-1"], store.Current.Finance.PluggyItemIds);
        Assert.False(store.ReloadIfChanged());
        Assert.Null(changed);

        File.WriteAllText(path, """{ "databaseName": "mystats", "finance": { "pluggyItemIds": ["item-1", "item-2"] } }""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.True(store.ReloadIfChanged());
        Assert.Equal(2, changed!.Finance.PluggyItemIds.Count);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new MystatsSettings(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_broken_file_keeps_the_last_good_settings_and_the_error_quotes_nothing()
    {
        string path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{ "finance": { "pluggyItemIds": ["item-1"] } }""");
        var store = new ReadOnlySettingsStore(path);

        File.WriteAllText(path, """{ "finance": { "pluggyItemIds": ["secret-item-9" """);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

        var error = Assert.Throws<MystatsConfigurationException>(() => store.ReloadIfChanged());
        Assert.DoesNotContain("secret-item-9", error.Message, StringComparison.Ordinal);
        Assert.Equal(["item-1"], store.Current.Finance.PluggyItemIds);
    }
}

using Allstats.Core.Config;
using Allstats.Tests.Support;

namespace Allstats.Tests.Config;

public class SecretStoreTests
{
    private static (SecretStore Store, InMemorySecretVault Vault, FakeEnvironment Environment) Create()
    {
        var vault = new InMemorySecretVault();
        var environment = new FakeEnvironment();
        return (new SecretStore(vault, environment), vault, environment);
    }

    [Fact]
    public void Nothing_is_configured_at_first()
    {
        (SecretStore store, _, _) = Create();

        foreach (SecretKey key in SecretCatalog.All)
        {
            Assert.Null(store.Get(key));
            Assert.False(store.IsConfigured(key));
            Assert.Null(store.GetSource(key));
        }
    }

    [Fact]
    public void Reads_the_environment_when_the_vault_is_empty()
    {
        (SecretStore store, _, FakeEnvironment environment) = Create();
        environment.Set("PLUGGY_CLIENT_ID", "from-env");

        Assert.Equal("from-env", store.Get(SecretKey.PluggyClientId)!.Reveal());
        Assert.Equal(SecretSource.Environment, store.GetSource(SecretKey.PluggyClientId));
    }

    [Fact]
    public void The_vault_wins_over_the_environment()
    {
        (SecretStore store, _, FakeEnvironment environment) = Create();
        environment.Set("ALLSTATS_CLOUDFLARE_API_TOKEN", "from-env");
        store.Set(SecretKey.CloudflareApiToken, "from-vault");

        Assert.Equal("from-vault", store.Get(SecretKey.CloudflareApiToken)!.Reveal());
        Assert.Equal(SecretSource.Vault, store.GetSource(SecretKey.CloudflareApiToken));
    }

    [Fact]
    public void Delete_removes_only_the_vault_entry()
    {
        (SecretStore store, _, FakeEnvironment environment) = Create();
        environment.Set("ALLSTATS_GOOGLE_CLIENT_ID", "from-env");
        store.Set(SecretKey.GoogleClientId, "from-vault");

        store.Delete(SecretKey.GoogleClientId);

        Assert.Equal("from-env", store.Get(SecretKey.GoogleClientId)!.Reveal());
    }

    [Theory]
    [InlineData(SecretKey.GoogleRefreshToken)]
    [InlineData(SecretKey.StravaRefreshToken)]
    public void Vault_only_secrets_have_no_environment_variable(SecretKey key)
    {
        Assert.Null(SecretCatalog.EnvironmentVariable(key));
    }

    [Theory]
    [InlineData(SecretKey.MongoConnectionString, "ALLSTATS_MONGO_URI")]
    [InlineData(SecretKey.PluggyClientId, "PLUGGY_CLIENT_ID")]
    [InlineData(SecretKey.PluggyClientSecret, "PLUGGY_CLIENT_SECRET")]
    [InlineData(SecretKey.CloudflareApiToken, "ALLSTATS_CLOUDFLARE_API_TOKEN")]
    [InlineData(SecretKey.GoogleClientId, "ALLSTATS_GOOGLE_CLIENT_ID")]
    [InlineData(SecretKey.GoogleClientSecret, "ALLSTATS_GOOGLE_CLIENT_SECRET")]
    [InlineData(SecretKey.DataKey, "ALLSTATS_DATA_KEY")]
    public void The_catalog_names_the_environment_variables(SecretKey key, string variable)
    {
        Assert.Equal(variable, SecretCatalog.EnvironmentVariable(key));
    }

    [Fact]
    public void A_secret_never_prints_its_value()
    {
        var secret = new SecretValue("super-secret");

        Assert.Equal("***", secret.ToString());
        Assert.Equal("***", $"{secret}");
        Assert.Equal("super-secret", secret.Reveal());
    }
}

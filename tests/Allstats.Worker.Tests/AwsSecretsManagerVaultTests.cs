using Amazon.SecretsManager;
using Allstats.Core.Config;
using Allstats.Vault.Aws;
using Allstats.Worker.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Worker.Tests;

public sealed class AwsSecretsManagerVaultTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly IAmazonSecretsManager _client;
    private readonly FakeSecretsManager _aws;
    private readonly AwsSecretsManagerVault _vault;

    public AwsSecretsManagerVaultTests()
    {
        (_client, _aws) = FakeSecretsManager.Create();
        _vault = new AwsSecretsManagerVault(_client, "allstats/", _time);
    }

    [Fact]
    public void Reads_the_prefixed_secret_and_a_missing_one_is_null()
    {
        _aws.Secrets["allstats/PluggyClientId"] = "fake-client-id";

        Assert.Equal("fake-client-id", _vault.Read("PluggyClientId"));
        Assert.Null(_vault.Read("CloudflareApiToken"));
    }

    [Fact]
    public void Reads_are_cached_for_five_minutes_including_misses()
    {
        _aws.Secrets["allstats/PluggyClientId"] = "fake-client-id";
        _vault.Read("PluggyClientId");
        _vault.Read("CloudflareApiToken");
        _aws.Secrets["allstats/PluggyClientId"] = "changed";
        _aws.Secrets["allstats/CloudflareApiToken"] = "fake-token";

        Assert.Equal("fake-client-id", _vault.Read("PluggyClientId"));
        Assert.Null(_vault.Read("CloudflareApiToken"));
        Assert.Equal(2, _aws.Calls.Count);

        _time.Advance(AwsSecretsManagerVault.CacheDuration);
        Assert.Equal("changed", _vault.Read("PluggyClientId"));
        Assert.Equal("fake-token", _vault.Read("CloudflareApiToken"));
    }

    [Fact]
    public void Write_creates_the_secret_then_stores_new_versions()
    {
        _vault.Write("StravaRefreshToken", "fake-refresh-1");
        _vault.Write("StravaRefreshToken", "fake-refresh-2");

        Assert.Equal("fake-refresh-2", _aws.Secrets["allstats/StravaRefreshToken"]);
        Assert.Equal(["PutSecretValueAsync", "CreateSecretAsync", "PutSecretValueAsync"], _aws.Calls);
        Assert.Equal("fake-refresh-2", _vault.Read("StravaRefreshToken"));
    }

    [Fact]
    public void Delete_leaves_a_tombstone_that_reads_as_missing()
    {
        _aws.Secrets["allstats/GoogleRefreshToken"] = "fake-refresh";

        _vault.Delete("GoogleRefreshToken");
        _vault.Delete("NeverStored");

        Assert.Equal(AwsSecretsManagerVault.Tombstone, _aws.Secrets["allstats/GoogleRefreshToken"]);
        Assert.Null(_vault.Read("GoogleRefreshToken"));
        _time.Advance(AwsSecretsManagerVault.CacheDuration);
        Assert.Null(_vault.Read("GoogleRefreshToken"));
        Assert.False(_aws.Secrets.ContainsKey("allstats/NeverStored"));
    }

    [Fact]
    public void Errors_name_only_the_key()
    {
        _aws.Failure = new AmazonSecretsManagerException("User arn:aws:iam::123456789012:role/fake is not authorized on arn:aws:secretsmanager:sa-east-1:123456789012:secret:allstats/DataKey");

        var read = Assert.Throws<AllstatsConfigurationException>(() => _vault.Read("DataKey"));
        var write = Assert.Throws<AllstatsConfigurationException>(() => _vault.Write("DataKey", "fake"));

        foreach (string message in new[] { read.Message, write.Message })
        {
            Assert.Contains("DataKey", message, StringComparison.Ordinal);
            Assert.DoesNotContain("123456789012", message, StringComparison.Ordinal);
            Assert.DoesNotContain("arn:", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Works_under_the_secret_store_with_the_environment_as_fallback()
    {
        _aws.Secrets["allstats/PluggyClientId"] = "from-aws";
        var store = new SecretStore(_vault, new FakeEnvironment()
            .Set("PLUGGY_CLIENT_ID", "from-env")
            .Set("ALLSTATS_MONGO_URI", "mongodb://example.invalid"));

        Assert.Equal("from-aws", store.Get(SecretKey.PluggyClientId)!.Reveal());
        Assert.Equal("mongodb://example.invalid", store.Get(SecretKey.MongoConnectionString)!.Reveal());
    }

    [Fact]
    public void A_configured_prefix_is_used()
    {
        var vault = new AwsSecretsManagerVault(_client, "lab/allstats-", _time);

        vault.Write("PluggyClientId", "fake");

        Assert.True(_aws.Secrets.ContainsKey("lab/allstats-PluggyClientId"));
    }

    [Fact]
    public void An_empty_secret_string_reads_as_missing()
    {
        _aws.Secrets["allstats/PluggyClientId"] = "";

        Assert.Null(_vault.Read("PluggyClientId"));
    }
}

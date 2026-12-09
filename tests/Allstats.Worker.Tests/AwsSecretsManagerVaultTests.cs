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

    [Fact]
    public void The_worker_vault_never_asks_aws_for_a_key_the_role_cannot_read()
    {
        var vault = new AwsSecretsManagerVault(_client, "allstats/", _time, AwsSecretsManagerVault.WorkerKeys, AwsSecretsManagerVault.WorkerWritableKeys);
        _aws.Secrets["allstats/DataKey"] = "fake-data-key";
        _aws.Secrets["allstats/PluggyClientId"] = "fake-client-id";
        var store = new SecretStore(vault, new FakeEnvironment()
            .Set("ALLSTATS_DATA_KEY", "from-env")
            .Set("ALLSTATS_MONGO_URI", "mongodb://example.invalid"));

        Assert.Equal("from-env", store.Get(SecretKey.DataKey)!.Reveal());
        Assert.Equal("mongodb://example.invalid", store.Get(SecretKey.MongoConnectionString)!.Reveal());
        Assert.Equal("fake-client-id", store.Get(SecretKey.PluggyClientId)!.Reveal());
        Assert.Equal(["GetSecretValueAsync"], _aws.Calls);
    }

    [Fact]
    public void The_worker_vault_writes_only_the_refresh_tokens()
    {
        var vault = new AwsSecretsManagerVault(_client, "allstats/", _time, AwsSecretsManagerVault.WorkerKeys, AwsSecretsManagerVault.WorkerWritableKeys);
        _aws.Secrets["allstats/StravaRefreshToken"] = "fake-refresh-1";
        _aws.Secrets["allstats/GoogleRefreshToken"] = "fake-refresh";

        vault.Write("StravaRefreshToken", "fake-refresh-2");
        vault.Delete("GoogleRefreshToken");
        var write = Assert.Throws<AllstatsConfigurationException>(() => vault.Write("PluggyClientSecret", "fake"));
        var delete = Assert.Throws<AllstatsConfigurationException>(() => vault.Delete("DataKey"));

        Assert.Equal("fake-refresh-2", _aws.Secrets["allstats/StravaRefreshToken"]);
        Assert.Equal(AwsSecretsManagerVault.Tombstone, _aws.Secrets["allstats/GoogleRefreshToken"]);
        Assert.Equal(["PutSecretValueAsync", "PutSecretValueAsync"], _aws.Calls);
        Assert.Contains("PluggyClientSecret", write.Message, StringComparison.Ordinal);
        Assert.Contains("DataKey", delete.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_instance_role_allows_exactly_the_worker_keys()
    {
        string template = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "aws", "allstats.yaml"));
        int reads = template.IndexOf("Sid: ReadSourceSecrets", StringComparison.Ordinal);
        int writes = template.IndexOf("Sid: UpdateRefreshTokens", StringComparison.Ordinal);
        int end = template.IndexOf("InstanceProfile:", StringComparison.Ordinal);
        Assert.True(reads > 0 && writes > reads && end > writes, "The secrets statements of the instance role were not found.");

        Assert.Equal(Names(AwsSecretsManagerVault.WorkerKeys), SecretNames(template[reads..writes]));
        Assert.Equal(Names(AwsSecretsManagerVault.WorkerWritableKeys), SecretNames(template[writes..end]));
        Assert.DoesNotContain("secretsmanager:CreateSecret", template, StringComparison.Ordinal);
        Assert.DoesNotContain("AmazonSSMManagedInstanceCore", template, StringComparison.Ordinal);

        static string[] Names(IEnumerable<SecretKey> keys) => keys.Select(SecretCatalog.VaultName).Order(StringComparer.Ordinal).ToArray();

        static string[] SecretNames(string statement) =>
            System.Text.RegularExpressions.Regex.Matches(statement, @":secret:\$\{SecretPrefix\}([A-Za-z]+)-\?{6}")
                .Select(m => m.Groups[1].Value)
                .Order(StringComparer.Ordinal)
                .ToArray();
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "deploy", "aws", "allstats.yaml")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found above the test folder.");
    }
}

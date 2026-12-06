using Allstats.Core.Config;

namespace Allstats.Worker.Tests;

public sealed class SecretSeederTests
{
    [Fact]
    public void Copies_every_key_but_the_connection_string_and_prints_names_only()
    {
        var pc = new InMemorySecretVault();
        pc.Write("PluggyClientId", "pc-pluggy-id");
        pc.Write("StravaRefreshToken", "pc-strava-refresh");
        pc.Write("DataKey", "pc-data-key");
        pc.Write("MongoConnectionString", "mongodb://example.invalid/pc");
        var aws = new InMemorySecretVault();
        var output = new StringWriter();

        IReadOnlyDictionary<SecretKey, SeedOutcome> result = SecretSeeder.Copy(pc, aws, overwrite: false, output);

        Assert.Equal(SeedOutcome.Copied, result[SecretKey.PluggyClientId]);
        Assert.Equal(SeedOutcome.Copied, result[SecretKey.StravaRefreshToken]);
        Assert.Equal(SeedOutcome.Copied, result[SecretKey.DataKey]);
        Assert.Equal(SeedOutcome.Missing, result[SecretKey.CloudflareApiToken]);
        Assert.False(result.ContainsKey(SecretKey.MongoConnectionString));
        Assert.Null(aws.Read("MongoConnectionString"));
        Assert.Equal("pc-strava-refresh", aws.Read("StravaRefreshToken"));

        string printed = output.ToString();
        Assert.Contains("PluggyClientId: copiado", printed, StringComparison.Ordinal);
        Assert.Contains("CloudflareApiToken: ausente", printed, StringComparison.Ordinal);
        foreach (string secret in new[] { "pc-pluggy-id", "pc-strava-refresh", "pc-data-key", "mongodb://" })
        {
            Assert.DoesNotContain(secret, printed, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Keeps_what_is_already_on_the_server_unless_asked_to_overwrite()
    {
        var pc = new InMemorySecretVault();
        pc.Write("StravaRefreshToken", "stale-on-the-pc");
        var aws = new InMemorySecretVault();
        aws.Write("StravaRefreshToken", "rotated-by-the-worker");

        IReadOnlyDictionary<SecretKey, SeedOutcome> kept = SecretSeeder.Copy(pc, aws, overwrite: false, TextWriter.Null);
        Assert.Equal(SeedOutcome.Kept, kept[SecretKey.StravaRefreshToken]);
        Assert.Equal("rotated-by-the-worker", aws.Read("StravaRefreshToken"));

        SecretSeeder.Copy(pc, aws, overwrite: true, TextWriter.Null);
        Assert.Equal("stale-on-the-pc", aws.Read("StravaRefreshToken"));
    }

    [Fact]
    public void The_command_rejects_unknown_options()
    {
        var output = new StringWriter();

        Assert.Equal(2, SeedSecretsCommand.Run(["--force"], output));
        Assert.Contains("seed-secrets", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_copies_the_named_keys()
    {
        var pc = new InMemorySecretVault();
        pc.Write("GoogleRefreshToken", "new-google-refresh");
        pc.Write("StravaRefreshToken", "stale-on-the-pc");
        var aws = new InMemorySecretVault();
        aws.Write("StravaRefreshToken", "rotated-by-the-worker");

        var parsed = SeedSecretsCommand.Parse(["--overwrite", "--only", "GoogleRefreshToken"]);
        Assert.NotNull(parsed);
        SecretSeeder.Copy(pc, aws, parsed.Value.Overwrite, TextWriter.Null, parsed.Value.Keys);

        Assert.Equal("new-google-refresh", aws.Read("GoogleRefreshToken"));
        Assert.Equal("rotated-by-the-worker", aws.Read("StravaRefreshToken"));
    }

    [Theory]
    [InlineData("--only")]
    [InlineData("--only", "MongoConnectionString")]
    [InlineData("--only", "googlerefreshtoken")]
    [InlineData("--overwrite", "extra")]
    public void Bad_options_are_refused(params string[] options)
    {
        Assert.Null(SeedSecretsCommand.Parse(options));
    }
}

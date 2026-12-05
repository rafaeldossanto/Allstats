using Allstats.Core.Config;

namespace Allstats.Tests.Config;

/// <summary>
/// Exercises the real Credential Manager, but only under a random <c>Allstats-Test-&lt;guid&gt;:</c> prefix, and
/// deletes every entry it creates. It never reads the owner's <c>Allstats:</c> entries.
/// </summary>
public sealed class WindowsCredentialVaultTests : IDisposable
{
    private readonly string _prefix = $"Allstats-Test-{Guid.NewGuid():N}:";
    private readonly WindowsCredentialVault _vault;
    private readonly List<string> _names = [];

    public WindowsCredentialVaultTests()
    {
        _vault = new WindowsCredentialVault(_prefix);
    }

    public void Dispose()
    {
        foreach (string name in _names)
        {
            _vault.Delete(name);
        }
    }

    private string Name(string suffix)
    {
        _names.Add(suffix);
        return suffix;
    }

    [Fact]
    public void A_missing_entry_reads_as_null()
    {
        Assert.Null(_vault.Read(Name("missing")));
    }

    [Fact]
    public void Writes_reads_overwrites_and_deletes()
    {
        string name = Name("roundtrip");

        _vault.Write(name, "first-value-é");
        Assert.Equal("first-value-é", _vault.Read(name));

        _vault.Write(name, "second");
        Assert.Equal("second", _vault.Read(name));

        _vault.Delete(name);
        Assert.Null(_vault.Read(name));
    }

    [Fact]
    public void Deleting_a_missing_entry_is_not_an_error()
    {
        _vault.Delete(Name("never-written"));
    }

    [Fact]
    public void Holds_a_value_the_size_of_a_refresh_token()
    {
        string name = Name("long");
        string value = new('x', 2000);

        _vault.Write(name, value);

        Assert.Equal(value, _vault.Read(name));
    }

    [Fact]
    public void Refuses_a_value_over_the_vault_limit()
    {
        Assert.Throws<AllstatsConfigurationException>(() => _vault.Write(Name("too-long"), new string('x', 3000)));
    }

    [Fact]
    public void The_secret_store_works_over_the_real_vault()
    {
        var store = new SecretStore(_vault, new Support.FakeEnvironment());
        Name(SecretCatalog.VaultName(SecretKey.GoogleRefreshToken));

        store.Set(SecretKey.GoogleRefreshToken, "token-value");

        Assert.Equal("token-value", store.Get(SecretKey.GoogleRefreshToken)!.Reveal());
        Assert.Equal(SecretSource.Vault, store.GetSource(SecretKey.GoogleRefreshToken));
    }
}

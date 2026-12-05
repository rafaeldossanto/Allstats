namespace Allstats.Core.Config;

/// <summary>The default <see cref="ISecretStore"/>: vault first, environment second.</summary>
public sealed class SecretStore : ISecretStore
{
    private readonly ISecretVault _vault;
    private readonly IEnvironmentVariables _environment;

    /// <summary>Creates the store over a vault and the process environment.</summary>
    public SecretStore(ISecretVault vault, IEnvironmentVariables environment)
    {
        _vault = vault;
        _environment = environment;
    }

    /// <inheritdoc />
    public SecretValue? Get(SecretKey key)
    {
        string? fromVault = _vault.Read(SecretCatalog.VaultName(key));
        if (!string.IsNullOrEmpty(fromVault))
        {
            return new SecretValue(fromVault);
        }

        string? variable = SecretCatalog.EnvironmentVariable(key);
        string? fromEnvironment = variable is null ? null : _environment.Get(variable);
        return string.IsNullOrEmpty(fromEnvironment) ? null : new SecretValue(fromEnvironment);
    }

    /// <inheritdoc />
    public void Set(SecretKey key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        _vault.Write(SecretCatalog.VaultName(key), value);
    }

    /// <inheritdoc />
    public void Delete(SecretKey key) => _vault.Delete(SecretCatalog.VaultName(key));

    /// <inheritdoc />
    public bool IsConfigured(SecretKey key) => GetSource(key) is not null;

    /// <inheritdoc />
    public SecretSource? GetSource(SecretKey key)
    {
        if (!string.IsNullOrEmpty(_vault.Read(SecretCatalog.VaultName(key))))
        {
            return SecretSource.Vault;
        }

        string? variable = SecretCatalog.EnvironmentVariable(key);
        return variable is not null && _environment.Get(variable) is not null ? SecretSource.Environment : null;
    }
}

/// <summary>An in-memory vault, for tests and for platforms without a credential manager.</summary>
public sealed class InMemorySecretVault : ISecretVault
{
    private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <inheritdoc />
    public string? Read(string name)
    {
        lock (_gate)
        {
            return _entries.GetValueOrDefault(name);
        }
    }

    /// <inheritdoc />
    public void Write(string name, string value)
    {
        lock (_gate)
        {
            _entries[name] = value;
        }
    }

    /// <inheritdoc />
    public void Delete(string name)
    {
        lock (_gate)
        {
            _entries.Remove(name);
        }
    }
}

/// <summary>
/// The vault used where no credential manager exists: reads find nothing (the environment still works) and
/// writes fail with a clear message.
/// </summary>
public sealed class UnsupportedSecretVault : ISecretVault
{
    /// <inheritdoc />
    public string? Read(string name) => null;

    /// <inheritdoc />
    public void Write(string name, string value) =>
        throw new PlatformNotSupportedException("The credential vault is only available on Windows. Use the environment variables instead.");

    /// <inheritdoc />
    public void Delete(string name)
    {
    }
}

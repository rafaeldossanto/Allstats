namespace Allstats.Core.Config;

/// <summary>Where a secret was found.</summary>
public enum SecretSource
{
    /// <summary>The Windows Credential Manager (target <c>Allstats:&lt;key&gt;</c>).</summary>
    Vault,

    /// <summary>The environment variable listed in <see cref="SecretCatalog"/>.</summary>
    Environment,
}

/// <summary>
/// Access to the secrets in <see cref="SecretKey"/>. Reads the vault first and then the environment variable
/// (when the key has one). Writes and deletes only touch the vault.
/// </summary>
public interface ISecretStore
{
    /// <summary>Returns the secret, or <c>null</c> when it is not configured anywhere.</summary>
    SecretValue? Get(SecretKey key);

    /// <summary>Stores the secret in the vault.</summary>
    void Set(SecretKey key, string value);

    /// <summary>Removes the secret from the vault. An environment variable, if any, is untouched.</summary>
    void Delete(SecretKey key);

    /// <summary>Whether <see cref="Get"/> would return a value.</summary>
    bool IsConfigured(SecretKey key);

    /// <summary>Where the secret comes from, or <c>null</c> when it is not configured.</summary>
    SecretSource? GetSource(SecretKey key);
}

/// <summary>
/// The low-level vault behind <see cref="ISecretStore"/>. Names are <see cref="SecretCatalog.VaultName"/> values;
/// the implementation adds its own target prefix.
/// </summary>
public interface ISecretVault
{
    /// <summary>Returns the stored text, or <c>null</c> when the entry does not exist.</summary>
    string? Read(string name);

    /// <summary>Creates or overwrites the entry.</summary>
    void Write(string name, string value);

    /// <summary>Deletes the entry. Does nothing when it does not exist.</summary>
    void Delete(string name);
}

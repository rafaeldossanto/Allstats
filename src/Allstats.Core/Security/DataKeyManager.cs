using System.Security.Cryptography;
using Allstats.Core.Config;

namespace Allstats.Core.Security;

/// <summary>
/// Persists the fingerprint of the data key in the database (collection <c>meta</c>). Implemented by <c>Allstats.Data</c>.
/// The mark tells whether the database already holds data encrypted with some key.
/// </summary>
public interface IDataKeyMarkStore
{
    /// <summary>The stored fingerprint, or <c>null</c> when the database has no mark yet.</summary>
    Task<string?> GetFingerprintAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores the fingerprint if none exists yet. Returns the fingerprint that ends up stored.</summary>
    Task<string> SetFingerprintIfAbsentAsync(string fingerprint, CancellationToken cancellationToken = default);
}

/// <summary>Thrown when the data key is missing or does not match the database. Never generates a replacement key.</summary>
public sealed class DataKeyException : Exception
{
    /// <summary>Creates the exception with a safe message.</summary>
    public DataKeyException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Owns the data key. <see cref="InitializeAsync"/> must run once the database is reachable (the Data layer calls it
/// from <c>DatabaseInitializer.InitializeAsync</c>); afterwards the instance is the app's <see cref="IFieldProtector"/>.
/// </summary>
/// <remarks>
/// The key (32 random bytes, base64) lives in the vault as <see cref="SecretKey.DataKey"/>. A new key is generated
/// <b>only</b> when the database has no mark. If the database has a mark and the vault key is absent or different,
/// initialization fails with <see cref="DataKeyException"/>: generating another key would make the stored data unreadable.
/// </remarks>
public sealed class DataKeyManager : IFieldProtector
{
    private readonly ISecretStore _secrets;
    private readonly IDataKeyMarkStore _marks;
    private volatile AesGcmFieldProtector? _protector;

    /// <summary>Creates the manager.</summary>
    public DataKeyManager(ISecretStore secrets, IDataKeyMarkStore marks)
    {
        _secrets = secrets;
        _marks = marks;
    }

    /// <summary>The fingerprint of a key: the first 8 bytes of its SHA-256, as lowercase hex.</summary>
    public static string Fingerprint(ReadOnlySpan<byte> key) =>
        Convert.ToHexStringLower(SHA256.HashData(key)[..8]);

    /// <summary>Loads (or, for a database with no mark, creates) the key and checks it against the database mark.</summary>
    /// <exception cref="DataKeyException">The key is missing or differs from the one that encrypted the database.</exception>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        string? mark = await _marks.GetFingerprintAsync(cancellationToken).ConfigureAwait(false);
        byte[]? key = ReadKeyFromVault();

        if (mark is null)
        {
            if (key is null)
            {
                key = RandomNumberGenerator.GetBytes(AesGcmFieldProtector.KeySize);
                _secrets.Set(SecretKey.DataKey, Convert.ToBase64String(key));
            }

            // Another process may have marked the database in the meantime: whatever is stored wins and is verified below.
            mark = await _marks.SetFingerprintIfAbsentAsync(Fingerprint(key), cancellationToken).ConfigureAwait(false);
        }
        else if (key is null)
        {
            throw new DataKeyException(
                "The database has encrypted data but the data key is missing from the credential vault. " +
                "Restore the key (secret DataKey); Allstats will not generate a new one, because that would make the data unreadable.");
        }

        if (!string.Equals(Fingerprint(key), mark, StringComparison.Ordinal))
        {
            throw new DataKeyException(
                "The data key in the credential vault is not the one that encrypted this database. " +
                "Restore the original key (secret DataKey); Allstats will not replace it.");
        }

        _protector = new AesGcmFieldProtector(key);
        Array.Clear(key);
    }

    /// <summary>
    /// Loads the key for a reader that must never write (the MCP server): the database must already have a mark and the key
    /// must match it. Never generates a key and never writes the mark.
    /// </summary>
    /// <exception cref="DataKeyException">The database has no mark, or the key is missing or different.</exception>
    public async Task InitializeReadOnlyAsync(CancellationToken cancellationToken = default)
    {
        string? mark = await _marks.GetFingerprintAsync(cancellationToken).ConfigureAwait(false);
        if (mark is null)
        {
            throw new DataKeyException("The database has no data key mark yet. A read-only reader needs a database written by Allstats.");
        }

        byte[] key = ReadKeyFromVault()
            ?? throw new DataKeyException("The data key is not configured (secret DataKey). Allstats will not generate one for a reader.");
        if (!string.Equals(Fingerprint(key), mark, StringComparison.Ordinal))
        {
            Array.Clear(key);
            throw new DataKeyException("The configured data key is not the one that encrypted this database.");
        }

        _protector = new AesGcmFieldProtector(key);
        Array.Clear(key);
    }

    /// <inheritdoc />
    public string Protect(string plaintext, string context) => Current.Protect(plaintext, context);

    /// <inheritdoc />
    public string Unprotect(string protectedValue, string context) => Current.Unprotect(protectedValue, context);

    private AesGcmFieldProtector Current =>
        _protector ?? throw new InvalidOperationException("The data key is not loaded yet. Call DatabaseInitializer.InitializeAsync first.");

    private byte[]? ReadKeyFromVault()
    {
        SecretValue? secret = _secrets.Get(SecretKey.DataKey);
        if (secret is null)
        {
            return null;
        }

        try
        {
            byte[] key = Convert.FromBase64String(secret.Reveal());
            if (key.Length == AesGcmFieldProtector.KeySize)
            {
                return key;
            }
        }
        catch (FormatException)
        {
        }

        throw new DataKeyException("The data key in the credential vault is not a valid 32-byte key. Restore the original key (secret DataKey).");
    }
}

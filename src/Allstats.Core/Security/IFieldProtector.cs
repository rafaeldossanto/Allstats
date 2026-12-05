namespace Allstats.Core.Security;

/// <summary>
/// Field-level encryption for sensitive text stored in MongoDB (transaction descriptions and merchants).
/// The encrypted form is <c>v1:&lt;base64&gt;</c> (AES-256-GCM: 12-byte nonce, ciphertext, 16-byte tag), and the
/// <c>context</c> (for example <c>finance_transactions.description</c>) is bound as associated data, so a value
/// copied to another field fails to decrypt.
/// </summary>
public interface IFieldProtector
{
    /// <summary>Encrypts <paramref name="plaintext"/> for the given context.</summary>
    string Protect(string plaintext, string context);

    /// <summary>Decrypts a value produced by <see cref="Protect"/> with the same context.</summary>
    /// <exception cref="FieldProtectionException">The value is malformed, tampered with, or the key or context is wrong.</exception>
    string Unprotect(string protectedValue, string context);
}

/// <summary>Thrown when a protected field cannot be decrypted. The message never contains the data.</summary>
public sealed class FieldProtectionException : Exception
{
    /// <summary>Creates the exception with a safe message.</summary>
    public FieldProtectionException(string message)
        : base(message)
    {
    }
}

using System.Security.Cryptography;
using System.Text;

namespace Allstats.Core.Security;

/// <summary><see cref="IFieldProtector"/> with AES-256-GCM and a fixed key.</summary>
public sealed class AesGcmFieldProtector : IFieldProtector
{
    /// <summary>Size of the key in bytes.</summary>
    public const int KeySize = 32;

    private const string Prefix = "v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key;

    /// <summary>Creates a protector. The key is copied.</summary>
    public AesGcmFieldProtector(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException($"The key must have {KeySize} bytes.", nameof(key));
        }

        _key = key.ToArray();
    }

    /// <inheritdoc />
    public string Protect(string plaintext, string context)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentException.ThrowIfNullOrEmpty(context);

        byte[] data = Encoding.UTF8.GetBytes(plaintext);
        byte[] associated = Encoding.UTF8.GetBytes(context);
        byte[] output = new byte[NonceSize + data.Length + TagSize];
        Span<byte> nonce = output.AsSpan(0, NonceSize);
        Span<byte> cipher = output.AsSpan(NonceSize, data.Length);
        Span<byte> tag = output.AsSpan(NonceSize + data.Length, TagSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, data, cipher, tag, associated);
        Array.Clear(data);
        return Prefix + Convert.ToBase64String(output);
    }

    /// <inheritdoc />
    public string Unprotect(string protectedValue, string context)
    {
        ArgumentNullException.ThrowIfNull(protectedValue);
        ArgumentException.ThrowIfNullOrEmpty(context);

        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new FieldProtectionException("The protected value has an unknown format.");
        }

        byte[] input;
        try
        {
            input = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch (FormatException)
        {
            throw new FieldProtectionException("The protected value has an unknown format.");
        }

        if (input.Length < NonceSize + TagSize)
        {
            throw new FieldProtectionException("The protected value has an unknown format.");
        }

        int dataLength = input.Length - NonceSize - TagSize;
        byte[] data = new byte[dataLength];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(
                input.AsSpan(0, NonceSize),
                input.AsSpan(NonceSize, dataLength),
                input.AsSpan(NonceSize + dataLength, TagSize),
                data,
                Encoding.UTF8.GetBytes(context));
            return Encoding.UTF8.GetString(data);
        }
        catch (CryptographicException)
        {
            throw new FieldProtectionException("The value could not be decrypted: wrong key, wrong context or corrupted data.");
        }
        finally
        {
            Array.Clear(data);
        }
    }
}

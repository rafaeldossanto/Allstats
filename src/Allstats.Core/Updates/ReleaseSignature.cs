using System.Security.Cryptography;
using System.Text;

namespace Allstats.Core.Updates;

/// <summary>
/// The public half of the owner's release signing key (ECDSA P-256). The private half never goes to GitHub: the owner signs
/// each release on the PC with <c>installer/release-signing.cs</c>, so whoever can change a release on GitHub (the workflow,
/// a stolen token) still cannot make the app run another installer. The app carries the key from
/// <c>installer/release-signing.pub</c>, embedded at build time; a build without it never looks for updates.
/// </summary>
public sealed class ReleaseSigningKey
{
    /// <summary>The name of the embedded resource that holds the key (<c>installer/release-signing.pub</c>).</summary>
    public const string ResourceName = "Allstats.ReleaseSigning.pub";

    private const string PublicKeyLabel = "PUBLIC KEY";

    private readonly byte[] _subjectPublicKeyInfo;

    private ReleaseSigningKey(byte[] subjectPublicKeyInfo) => _subjectPublicKeyInfo = subjectPublicKeyInfo;

    /// <summary>The SHA-256 of the key, in upper case hex: to compare the key the app carries with the owner's.</summary>
    public string Fingerprint => Convert.ToHexString(SHA256.HashData(_subjectPublicKeyInfo));

    /// <summary>
    /// Reads a PEM public key: exactly one <c>BEGIN PUBLIC KEY</c> block holding an ECDSA P-256 key. A private key, another
    /// algorithm or curve, or more than one block is refused.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not one ECDSA P-256 public key.</exception>
    public static ReleaseSigningKey FromPem(string pem)
    {
        ArgumentNullException.ThrowIfNull(pem);
        if (!PemEncoding.TryFind(pem, out PemFields fields)
            || !pem.AsSpan()[fields.Label].SequenceEqual(PublicKeyLabel)
            || PemEncoding.TryFind(pem.AsSpan(fields.Location.End.GetOffset(pem.Length)), out _))
        {
            throw NotAKey(nameof(pem));
        }

        return P256(pem) is { } key ? new ReleaseSigningKey(key) : throw NotAKey(nameof(pem));
    }

    /// <summary>The key built into this app, or <c>null</c> when the build had no <c>installer/release-signing.pub</c> (or a broken one).</summary>
    public static ReleaseSigningKey? Embedded()
    {
        using Stream? stream = typeof(ReleaseSigningKey).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        try
        {
            return FromPem(reader.ReadToEnd());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="signature"/> (IEEE P1363, 64 bytes) is this key's signature of <paramref name="data"/>.</summary>
    public bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        using ECDsa key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(_subjectPublicKeyInfo, out _);
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    // The key, re-encoded on P-256 from its point: a key on any other curve fails here or encodes differently.
    private static byte[]? P256(string pem)
    {
        try
        {
            using ECDsa imported = ECDsa.Create();
            imported.ImportFromPem(pem);
            ECParameters parameters = imported.ExportParameters(includePrivateParameters: false);
            using ECDsa p256 = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = parameters.Q });
            byte[] canonical = p256.ExportSubjectPublicKeyInfo();
            return canonical.AsSpan().SequenceEqual(imported.ExportSubjectPublicKeyInfo()) ? canonical : null;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or NotSupportedException)
        {
            // Windows reports a point of another curve as an unsupported platform.
            return null;
        }
    }

    private static ArgumentException NotAKey(string parameter) =>
        new("The release signing key must be one ECDSA P-256 public key in PEM (BEGIN PUBLIC KEY).", parameter);
}

/// <summary>
/// What the owner signs for each release and how the app checks it. The signature covers a short text that names the
/// version, the installer and its SHA-256, so it cannot be moved to another version or another file. The signature file
/// (<see cref="GitHubReleases.SignatureName"/>) holds the 64-byte IEEE P1363 ECDSA P-256 signature in base64.
/// </summary>
public static class ReleaseSignature
{
    /// <summary>The first line of the signed text; a new format would get a new one.</summary>
    public const string Header = "Allstats release signature v1";

    private const int SignatureBytes = 64;

    /// <summary>The signed text: the header, then the version (three parts), the installer name and its SHA-256 (upper case), one per line.</summary>
    /// <exception cref="ArgumentException"><paramref name="sha256"/> is not 64 hexadecimal characters.</exception>
    public static byte[] Manifest(Version version, string sha256)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!IsSha256(sha256))
        {
            throw new ArgumentException("The SHA-256 must be 64 hexadecimal characters.", nameof(sha256));
        }

        string text = $"{Header}\nversion {GitHubReleases.Comparable(version).ToString(3)}\nfile {GitHubReleases.InstallerName}\nsha256 {sha256.ToUpperInvariant()}\n";
        return Encoding.UTF8.GetBytes(text);
    }

    /// <summary>Signs a release with the owner's private key; returns the content of the signature file.</summary>
    public static string Sign(ECDsa privateKey, Version version, string sha256)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return Convert.ToBase64String(privateKey.SignData(
            Manifest(version, sha256), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    /// <summary>The signature a signature file holds (base64 of 64 bytes, blanks around it ignored), or <c>null</c> when it holds none.</summary>
    public static string? ParseFile(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string trimmed = text.Trim();
        return Decode(trimmed) is null ? null : trimmed;
    }

    /// <summary>Whether <paramref name="signature"/> is the owner's signature of this version and installer hash.</summary>
    public static bool Verify(ReleaseSigningKey key, Version version, string sha256, string? signature)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(version);
        return signature is not null && IsSha256(sha256) && Decode(signature) is { } bytes && key.Verify(Manifest(version, sha256), bytes);
    }

    private static byte[]? Decode(string signature)
    {
        var bytes = new byte[SignatureBytes];
        return Convert.TryFromBase64String(signature, bytes, out int written) && written == SignatureBytes ? bytes : null;
    }

    private static bool IsSha256(string? text) => text is { Length: 64 } && text.All(Uri.IsHexDigit);
}

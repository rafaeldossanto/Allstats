using System.Security.Cryptography;
using System.Text;
using Allstats.Core.Updates;

namespace Allstats.Tests.Updates;

public class ReleaseSignatureTests
{
    private static readonly Version V120 = new(1, 2, 0);
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("pretend installer")));

    [Fact]
    public void The_signed_text_names_the_version_the_installer_and_its_hash()
    {
        string text = Encoding.UTF8.GetString(ReleaseSignature.Manifest(new Version(1, 2), Hash.ToLowerInvariant()));

        Assert.Equal($"Allstats release signature v1\nversion 1.2.0\nfile Allstats-Setup.exe\nsha256 {Hash}\n", text);
    }

    [Fact]
    public void The_owner_signature_holds_for_that_version_and_that_installer_only()
    {
        string signature = TestSigner.Sign(V120, Hash);

        Assert.True(ReleaseSignature.Verify(TestSigner.Key, V120, Hash, signature));
        Assert.True(ReleaseSignature.Verify(TestSigner.Key, new Version(1, 2), Hash.ToLowerInvariant(), signature));
        Assert.False(ReleaseSignature.Verify(TestSigner.Key, new Version(1, 2, 1), Hash, signature));
        Assert.False(ReleaseSignature.Verify(TestSigner.Key, V120, new string('A', 64), signature));
        Assert.False(ReleaseSignature.Verify(TestSigner.Key, V120, Hash, TestSigner.SignWithAnotherKey(V120, Hash)));
        Assert.False(ReleaseSignature.Verify(TestSigner.Key, V120, Hash, null));
        Assert.False(ReleaseSignature.Verify(TestSigner.Key, V120, "not a hash", signature));
    }

    [Fact]
    public void A_changed_bit_breaks_the_signature()
    {
        byte[] bytes = Convert.FromBase64String(TestSigner.Sign(V120, Hash));
        bytes[^1] ^= 1;

        Assert.False(ReleaseSignature.Verify(TestSigner.Key, V120, Hash, Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void A_signature_file_holds_the_base64_of_64_bytes()
    {
        string signature = TestSigner.Sign(V120, Hash);

        Assert.Equal(signature, ReleaseSignature.ParseFile($"  {signature}\r\n"));
        Assert.Null(ReleaseSignature.ParseFile(string.Empty));
        Assert.Null(ReleaseSignature.ParseFile("not base64!"));
        Assert.Null(ReleaseSignature.ParseFile(Convert.ToBase64String(new byte[63])));
        Assert.Null(ReleaseSignature.ParseFile(Convert.ToBase64String(new byte[65])));
    }

    [Fact]
    public void Only_one_ecdsa_p256_public_key_is_accepted()
    {
        using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using RSA rsa = RSA.Create(2048);
        string publicPem = p256.ExportSubjectPublicKeyInfoPem();

        Assert.Equal(64, ReleaseSigningKey.FromPem(publicPem).Fingerprint.Length);
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem(p256.ExportPkcs8PrivateKeyPem()));
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem(p256.ExportECPrivateKeyPem()));
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem(p384.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem(rsa.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem(publicPem + "\n" + publicPem));
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem("not a key"));
        Assert.Throws<ArgumentException>(() => ReleaseSigningKey.FromPem(string.Empty));
    }

    [Fact]
    public void The_fingerprint_is_the_sha256_of_the_key()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        ReleaseSigningKey read = ReleaseSigningKey.FromPem(key.ExportSubjectPublicKeyInfoPem());

        Assert.Equal(Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())), read.Fingerprint);
        Assert.NotEqual(read.Fingerprint, ReleaseSigningKey.FromPem(other.ExportSubjectPublicKeyInfoPem()).Fingerprint);
    }

    [Fact]
    public void The_key_built_into_the_app_is_valid_when_there_is_one()
    {
        bool built = typeof(ReleaseSigningKey).Assembly.GetManifestResourceInfo(ReleaseSigningKey.ResourceName) is not null;
        Assert.SkipUnless(built, "This build has no installer/release-signing.pub yet.");

        Assert.NotNull(ReleaseSigningKey.Embedded());
    }
}

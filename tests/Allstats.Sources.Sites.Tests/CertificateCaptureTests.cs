using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Allstats.Sources.Sites.Uptime;

namespace Allstats.Sources.Sites.Tests;

public sealed class CertificateCaptureTests
{
    internal static X509Certificate2 SelfSigned(string host, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 certificate = request.CreateSelfSigned(notBefore, notAfter);
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    [Fact]
    public void It_records_the_expiry_in_utc_whatever_the_verdict()
    {
        DateTimeOffset expires = new(2027, 1, 20, 8, 30, 0, TimeSpan.Zero);
        using X509Certificate2 certificate = SelfSigned("exemplo.com", expires.AddYears(-1), expires);
        var capture = new CertificateCapture();

        capture.Validate(this, certificate, null, SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.Equal(expires, capture.NotAfter);
        Assert.Equal(TimeSpan.Zero, capture.NotAfter!.Value.Offset);
    }

    [Theory]
    [InlineData(SslPolicyErrors.None, true)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, false)]
    [InlineData(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, false)]
    public void The_validation_verdict_stays_the_normal_one(SslPolicyErrors errors, bool accepted)
    {
        using X509Certificate2 certificate = SelfSigned("exemplo.com", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        bool verdict = new CertificateCapture().Validate(this, certificate, null, errors);

        Assert.Equal(accepted, verdict);
    }

    [Fact]
    public void Without_a_certificate_nothing_is_recorded_and_the_verdict_still_follows_the_errors()
    {
        var capture = new CertificateCapture();

        bool verdict = capture.Validate(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable);

        Assert.False(verdict);
        Assert.Null(capture.NotAfter);
    }
}

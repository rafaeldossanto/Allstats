using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Allstats.Sources.Sites.Uptime;

/// <summary>
/// Remembers the expiry of the certificate a TLS handshake presented, and leaves the validation decision exactly as the
/// platform made it: the callback returns <c>true</c> only when there were no policy errors, which is what the default
/// validation does. A site with an invalid or expired certificate is therefore still reported as down, and the days left are
/// still known.
/// </summary>
internal sealed class CertificateCapture
{
    /// <summary>The expiry of the last certificate seen.</summary>
    public DateTimeOffset? NotAfter { get; private set; }

    /// <summary>The <c>RemoteCertificateValidationCallback</c>: records the expiry, then applies the normal verdict.</summary>
    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is not null)
        {
            using var copy = new X509Certificate2(certificate);
            NotAfter = new DateTimeOffset(copy.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        }

        return errors == SslPolicyErrors.None;
    }
}

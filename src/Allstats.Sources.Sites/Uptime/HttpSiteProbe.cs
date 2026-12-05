using System.Net.Sockets;
using System.Security.Authentication;

namespace Allstats.Sources.Sites.Uptime;

/// <summary>
/// The real probe: a <c>GET</c> that reads only the response headers, with a 10-second timeout and at most 5 redirects. It
/// uses a new connection per probe, so the TLS handshake (and so the certificate) is always seen. Nothing is logged and no
/// exception carries the URL.
/// </summary>
internal sealed class HttpSiteProbe : ISiteProbe
{
    /// <summary>How long a probe waits for the headers.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>How many redirects a probe follows.</summary>
    public const int MaxRedirects = 5;

    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;

    /// <summary>Creates the probe with the default 10-second timeout.</summary>
    public HttpSiteProbe(TimeProvider time)
        : this(time, Timeout)
    {
    }

    /// <summary>Creates the probe with an explicit timeout (tests use a short one).</summary>
    public HttpSiteProbe(TimeProvider time, TimeSpan timeout)
    {
        _time = time;
        _timeout = timeout;
    }

    /// <inheritdoc />
    public async Task<SiteProbeResult> ProbeAsync(Uri url, CancellationToken cancellationToken)
    {
        var capture = new CertificateCapture();
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = MaxRedirects,
            UseCookies = false,
            ConnectTimeout = _timeout,
            SslOptions = { RemoteCertificateValidationCallback = capture.Validate },
        };
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = _timeout };
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        long started = _time.GetTimestamp();
        try
        {
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return new SiteProbeResult((int)response.StatusCode, _time.GetElapsedTime(started), capture.NotAfter);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or AuthenticationException or IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Down is data: refused, unreachable, timed out (HttpClient's own cancellation) or a rejected certificate.
            return new SiteProbeResult(null, null, capture.NotAfter);
        }
    }
}

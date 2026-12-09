using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Allstats.Sources.Sites.Uptime;

/// <summary>
/// The real probe: a <c>GET</c> that reads only the response headers, with a 10-second timeout and at most 5 redirects. It
/// uses a new connection per probe, so the TLS handshake (and so the certificate) is always seen. Every connection, the
/// first and each redirect's, goes only to an address the filter allows (by default <see cref="PublicAddress.IsPublic"/>),
/// checked on the addresses it actually connects to, and never through a proxy: a site that resolves or redirects to the
/// machine, the local network or the cloud metadata service counts as down and is never contacted. Nothing is logged and no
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
    private readonly Func<IPAddress, bool> _allows;

    /// <summary>Creates the probe with the default 10-second timeout, for public addresses only.</summary>
    public HttpSiteProbe(TimeProvider time)
        : this(time, Timeout)
    {
    }

    /// <summary>
    /// Creates the probe with an explicit timeout and address filter (tests use a short timeout, and allow the loopback
    /// address of their throw-away server).
    /// </summary>
    public HttpSiteProbe(TimeProvider time, TimeSpan timeout, Func<IPAddress, bool>? allows = null)
    {
        _time = time;
        _timeout = timeout;
        _allows = allows ?? PublicAddress.IsPublic;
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
            UseProxy = false,
            ConnectTimeout = _timeout,
            ConnectCallback = ConnectAsync,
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
            // Down is data: refused, unreachable, not a public address, timed out (HttpClient's own cancellation) or a
            // rejected certificate.
            return new SiteProbeResult(null, null, capture.NotAfter);
        }
    }

    // Resolves the host itself and connects only to the allowed addresses it got: the check and the connection see the same
    // addresses, so a name that changes its answer between the two (DNS rebinding) cannot slip through.
    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        DnsEndPoint target = context.DnsEndPoint;
        IPAddress[] resolved = IPAddress.TryParse(target.Host, out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(target.Host, cancellationToken).ConfigureAwait(false);
        IPAddress[] allowed = resolved.Where(_allows).ToArray();
        if (allowed.Length == 0)
        {
            throw new HttpRequestException("The site's address is not public.");
        }

        // One socket per address, in the resolver's order: a socket whose connect failed is not reused.
        SocketException? last = null;
        foreach (IPAddress address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, target.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last!;
    }
}

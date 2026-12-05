namespace Allstats.Sources.Sites.Uptime;

/// <summary>What one availability probe saw.</summary>
/// <param name="HttpStatus">The HTTP status of the final answer; <c>null</c> when nothing answered (timeout, refused, bad certificate).</param>
/// <param name="Latency">Time until the response headers arrived; <c>null</c> when nothing answered.</param>
/// <param name="CertificateNotAfter">When the TLS certificate of the last handshake expires; <c>null</c> for plain HTTP or no handshake.</param>
internal sealed record SiteProbeResult(int? HttpStatus, TimeSpan? Latency, DateTimeOffset? CertificateNotAfter)
{
    /// <summary>The site is up when it answered 2xx or 3xx.</summary>
    public bool IsUp => HttpStatus is >= 200 and < 400;
}

/// <summary>
/// The HTTP and TLS side of the uptime check, behind a small interface so the collector is tested with a fake. A site that
/// is down is a result, not an exception.
/// </summary>
internal interface ISiteProbe
{
    /// <summary>Probes one URL.</summary>
    Task<SiteProbeResult> ProbeAsync(Uri url, CancellationToken cancellationToken);
}

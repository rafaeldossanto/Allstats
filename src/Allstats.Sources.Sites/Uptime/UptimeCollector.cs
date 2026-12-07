using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Sources.Sites.Uptime;

/// <summary>
/// Checks, every 5 minutes, whether each configured site answers: one <c>GET</c> per site, stored in <c>sites_checks</c> with
/// the status, the latency and the days until the TLS certificate expires. A site that is down is data (<c>IsUp = false</c>),
/// not a collector error. Messages are fixed text: no site, URL or domain.
/// </summary>
internal sealed class UptimeCollector : ICollector
{
    private const int MaxParallelProbes = 4;

    private readonly ISiteProbe _probe;
    private readonly ISitesCheckRepository _checks;

    /// <summary>Creates the collector.</summary>
    public UptimeCollector(ISiteProbe probe, ISitesCheckRepository checks)
    {
        _probe = probe;
        _checks = checks;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.SitesUptime;

    /// <inheritdoc />
    public TimeSpan DefaultInterval { get; } = SourceDefaults.Interval(SourceIds.SitesUptime);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<(SiteSettings Site, Uri Url)> sites = SiteList.ForUptime(context.Settings.Sites);
        if (sites.Count == 0)
        {
            throw new CollectorException(CollectorErrorKind.NotConfigured, "Nenhum site está configurado.");
        }

        var results = new SiteCheckDocument[sites.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, sites.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelProbes, CancellationToken = cancellationToken },
            async (index, token) => results[index] = await CheckAsync(sites[index], context.Time, token).ConfigureAwait(false)).ConfigureAwait(false);

        return await _checks.UpsertAsync(results, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SiteCheckDocument> CheckAsync((SiteSettings Site, Uri Url) site, TimeProvider time, CancellationToken cancellationToken)
    {
        DateTimeOffset at = time.GetUtcNow();
        SiteProbeResult result = await _probe.ProbeAsync(site.Url, cancellationToken).ConfigureAwait(false);
        return new SiteCheckDocument
        {
            Site = site.Site.Id,
            At = at,
            IsUp = result.IsUp,
            HttpStatus = result.HttpStatus,
            LatencyMs = result.Latency is { } latency ? (int)Math.Round(latency.TotalMilliseconds) : null,
            CertificateDaysLeft = result.CertificateNotAfter is { } expires ? (int)Math.Floor((expires - at).TotalDays) : null,
        };
    }
}

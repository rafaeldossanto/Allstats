using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Sources.Sites.Analytics;

/// <summary>
/// Reads the traffic of the configured sites from the Cloudflare GraphQL Analytics API every hour and keeps it in
/// <c>sites_daily</c>.
/// <list type="bullet">
/// <item>A site with a <c>CloudflareZoneId</c> gets the zone dataset (requests, unique visitors, bytes and page views).</item>
/// <item>A site with a <c>WebAnalyticsSiteTag</c> and a <c>CloudflareAccountId</c> gets the Web Analytics dataset (visits and
/// page views). When a site has both, the page views and visits come from Web Analytics, which counts real browsers.</item>
/// </list>
/// A site never seen in the last 30 days is read for 30 days; otherwise for the last 3, because recent days still change.
/// <b>The day is Cloudflare's UTC date</b> (<c>yyyy-MM-dd</c>), not the PC's local day. A day Cloudflare returns nothing for
/// is stored as zero, and a field a failed dataset did not provide keeps its stored value.
/// <para>
/// A GraphQL error for one site (dataset outside the plan, window too large) does not stop the others: the run ends with a
/// <see cref="CollectorErrorKind.ProviderError"/> of fixed text. The messages never carry a domain, zone, account or token.
/// </para>
/// </summary>
internal sealed class AnalyticsCollector : ICollector
{
    /// <summary>Days read for a site with no data yet.</summary>
    public const int FirstRunDays = 30;

    /// <summary>Days re-read on every later run.</summary>
    public const int RefreshDays = 3;

    private readonly CloudflareClient _client;
    private readonly ISitesDailyRepository _daily;

    /// <summary>Creates the collector.</summary>
    public AnalyticsCollector(CloudflareClient client, ISitesDailyRepository daily)
    {
        _client = client;
        _daily = daily;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.SitesAnalytics;

    /// <inheritdoc />
    public TimeSpan DefaultInterval { get; } = SourceDefaults.Interval(SourceIds.SitesAnalytics);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<SiteSettings> sites = context.Settings.Sites
            .Where(s => !string.IsNullOrWhiteSpace(s.Id) && (HasZone(s) || HasWebAnalytics(s)))
            .DistinctBy(s => s.Id, StringComparer.Ordinal)
            .ToList();
        if (sites.Count == 0)
        {
            throw new CollectorException(
                CollectorErrorKind.NotConfigured,
                "Nenhum site tem zona ou Web Analytics da Cloudflare configurado (o Web Analytics também precisa do ID da conta).");
        }

        _client.EnsureConfigured();

        // Cloudflare's days are UTC dates.
        DateOnly today = DateOnly.FromDateTime(context.Time.GetUtcNow().UtcDateTime);
        DateOnly firstRunStart = today.AddDays(1 - FirstRunDays);
        IReadOnlyList<SitesDailyDocument> stored =
            await _daily.GetRangeAsync(DayKey.ToText(firstRunStart), DayKey.ToText(today), cancellationToken).ConfigureAwait(false);

        int written = 0;
        int failedSites = 0;
        foreach (SiteSettings site in sites)
        {
            Dictionary<string, SitesDailyDocument> known = stored
                .Where(d => d.Site == site.Id)
                .GroupBy(d => d.Day, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            DateOnly from = known.Count == 0 ? firstRunStart : today.AddDays(1 - RefreshDays);

            (IReadOnlyList<SitesDailyDocument> documents, bool failed) =
                await ReadSiteAsync(site, known, from, today, cancellationToken).ConfigureAwait(false);
            failedSites += failed ? 1 : 0;
            if (documents.Count > 0)
            {
                written += await _daily.UpsertAsync(documents, cancellationToken).ConfigureAwait(false);
            }
        }

        if (failedSites > 0)
        {
            throw new CollectorException(
                CollectorErrorKind.ProviderError,
                "A Cloudflare não devolveu os dados de um ou mais sites (o plano ou o período pode não permitir).");
        }

        return written;
    }

    private static bool HasZone(SiteSettings site) => !string.IsNullOrWhiteSpace(site.CloudflareZoneId);

    private static bool HasWebAnalytics(SiteSettings site) =>
        !string.IsNullOrWhiteSpace(site.WebAnalyticsSiteTag) && !string.IsNullOrWhiteSpace(site.CloudflareAccountId);

    private async Task<(IReadOnlyList<SitesDailyDocument> Documents, bool Failed)> ReadSiteAsync(
        SiteSettings site,
        Dictionary<string, SitesDailyDocument> known,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> days = DayKey.Range(DayKey.ToText(from), DayKey.ToText(to));
        Dictionary<string, SitesDailyDocument> fresh = days.ToDictionary(
            d => d,
            d => known.GetValueOrDefault(d) ?? new SitesDailyDocument { Site = site.Id, Day = d },
            StringComparer.Ordinal);
        var touched = new HashSet<string>(StringComparer.Ordinal);
        bool failed = false;
        bool hasWebAnalytics = HasWebAnalytics(site);

        if (HasZone(site))
        {
            IReadOnlyList<ZoneDay>? rows = await _client.GetZoneDaysAsync(site.CloudflareZoneId!.Trim(), from, to, cancellationToken).ConfigureAwait(false);
            if (rows is null)
            {
                failed = true;
            }
            else
            {
                Dictionary<string, ZoneDay> byDay = Sum(rows, d => d.Day, (a, b) => new ZoneDay(a.Day, a.Requests + b.Requests, a.PageViews + b.PageViews, a.UniqueVisitors + b.UniqueVisitors, a.Bytes + b.Bytes));
                foreach (string day in days)
                {
                    ZoneDay row = byDay.GetValueOrDefault(day) ?? new ZoneDay(day, 0, 0, 0, 0);
                    SitesDailyDocument document = fresh[day] with
                    {
                        Requests = row.Requests,
                        UniqueVisitors = row.UniqueVisitors,
                        Bytes = row.Bytes,
                        // Web Analytics, when the site has it, owns the page views.
                        PageViews = hasWebAnalytics ? fresh[day].PageViews : row.PageViews,
                    };
                    fresh[day] = document;
                    touched.Add(day);
                }
            }
        }

        if (hasWebAnalytics)
        {
            IReadOnlyList<WebAnalyticsDay>? rows = await _client
                .GetWebAnalyticsDaysAsync(site.CloudflareAccountId!.Trim(), site.WebAnalyticsSiteTag!.Trim(), from, to, cancellationToken).ConfigureAwait(false);
            if (rows is null)
            {
                failed = true;
            }
            else
            {
                Dictionary<string, WebAnalyticsDay> byDay = Sum(rows, d => d.Day, (a, b) => new WebAnalyticsDay(a.Day, a.Visits + b.Visits, a.PageViews + b.PageViews));
                foreach (string day in days)
                {
                    WebAnalyticsDay row = byDay.GetValueOrDefault(day) ?? new WebAnalyticsDay(day, 0, 0);
                    fresh[day] = fresh[day] with { Visits = row.Visits, PageViews = row.PageViews };
                    touched.Add(day);
                }
            }
        }

        return (days.Where(touched.Contains).Select(d => fresh[d]).ToList(), failed);
    }

    /// <summary>Rows by day, adding up duplicates of the same day (the caller reads only the days of its window).</summary>
    private static Dictionary<string, T> Sum<T>(IEnumerable<T> rows, Func<T, string> day, Func<T, T, T> add)
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (T row in rows)
        {
            string key = day(row);
            result[key] = result.TryGetValue(key, out T? existing) ? add(existing, row) : row;
        }

        return result;
    }
}

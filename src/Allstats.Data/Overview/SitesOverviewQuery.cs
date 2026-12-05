using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Overview;

/// <summary>
/// <see cref="ISitesOverviewQuery"/> over <c>sites_daily</c> and <c>sites_checks</c>. The list of sites is
/// <see cref="AllstatsSettings.EffectiveSites"/>, so demonstration mode never shows the owner's real sites.
/// </summary>
public sealed class SitesOverviewQuery : ISitesOverviewQuery
{
    private const int SeriesDays = 30;
    private const int AvailabilityDays = 7;

    private readonly ISitesDailyRepository _daily;
    private readonly ISitesCheckRepository _checks;
    private readonly ISyncRunStore _runs;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;

    /// <summary>Creates the query.</summary>
    public SitesOverviewQuery(
        ISitesDailyRepository daily,
        ISitesCheckRepository checks,
        ISyncRunStore runs,
        ISettingsStore settings,
        TimeProvider time)
    {
        _daily = daily;
        _checks = checks;
        _runs = runs;
        _settings = settings;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<SitesOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        string today = DayKey.Today(_time);
        IReadOnlyList<string> days = DayKey.Range(DayKey.AddDays(today, -(SeriesDays - 1)), today);
        string sevenDaysStart = DayKey.AddDays(today, -(AvailabilityDays - 1));

        DateTimeOffset? analytics = await _runs.GetLastSuccessAsync(SourceIds.SitesAnalytics, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? uptime = await _runs.GetLastSuccessAsync(SourceIds.SitesUptime, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SitesDailyDocument> daily = await _daily.GetRangeAsync(days[0], today, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SiteCheckDocument> recentChecks = await _checks
            .GetSinceAsync(_time.GetUtcNow().AddDays(-AvailabilityDays), cancellationToken).ConfigureAwait(false);

        var sites = new List<SiteOverview>();
        foreach (SiteSettings site in _settings.Current.EffectiveSites)
        {
            Dictionary<string, SitesDailyDocument> byDay = daily.Where(d => d.Site == site.Id).ToDictionary(d => d.Day, StringComparer.Ordinal);
            List<DailyPoint<long?>> series = days
                .Select(d => new DailyPoint<long?>(d, byDay.TryGetValue(d, out SitesDailyDocument? doc) ? doc.Visits : null)).ToList();

            List<SiteCheckDocument> checks = recentChecks.Where(c => c.Site == site.Id).ToList();
            SiteCheckDocument? latest = checks.Count > 0 ? checks[^1] : await _checks.GetLatestAsync(site.Id, cancellationToken).ConfigureAwait(false);
            int? certificate = checks.LastOrDefault(c => c.CertificateDaysLeft.HasValue)?.CertificateDaysLeft ?? latest?.CertificateDaysLeft;
            double? availability = checks.Count == 0 ? null : 100.0 * checks.Count(c => c.IsUp) / checks.Count;

            sites.Add(new SiteOverview(
                site.Id,
                site.Name,
                site.Url,
                latest is null ? null : new SiteCheckSummary(latest.At, latest.IsUp, latest.HttpStatus, latest.LatencyMs),
                certificate,
                availability,
                series[^1].Value,
                SumOrNull(series.Where(p => string.CompareOrdinal(p.Day, sevenDaysStart) >= 0)),
                SumOrNull(series),
                series));
        }

        return new SitesOverview(analytics, uptime, sites);
    }

    private static long? SumOrNull(IEnumerable<DailyPoint<long?>> points)
    {
        long[] present = points.Where(p => p.Value.HasValue).Select(p => p.Value!.Value).ToArray();
        return present.Length == 0 ? null : present.Sum();
    }
}

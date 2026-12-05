using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

/// <summary>Reads the Sites area ready for the screen. Reads only MongoDB and the configured site list.</summary>
public interface ISitesOverviewQuery
{
    /// <summary>Builds the overview for today (local day).</summary>
    Task<SitesOverview> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The Sites card and tab.</summary>
/// <param name="AnalyticsLastSuccessAt">End of the last successful <see cref="SourceIds.SitesAnalytics"/> run.</param>
/// <param name="UptimeLastSuccessAt">End of the last successful <see cref="SourceIds.SitesUptime"/> run.</param>
/// <param name="Sites">The effective sites (configured, or the demonstration ones), in configured order.</param>
public sealed record SitesOverview(DateTimeOffset? AnalyticsLastSuccessAt, DateTimeOffset? UptimeLastSuccessAt, IReadOnlyList<SiteOverview> Sites);

/// <summary>One site.</summary>
/// <param name="SiteId">The site id from settings.</param>
/// <param name="Name">Display name.</param>
/// <param name="Url">Public URL.</param>
/// <param name="LastCheck">The most recent availability check, if any.</param>
/// <param name="CertificateDaysLeft">Days until the certificate expires, from the latest check that knows it.</param>
/// <param name="Availability7Days">Percent of checks in the last 7 days that found the site up (0 to 100), <c>null</c> without checks.</param>
/// <param name="VisitsToday">Visits today, <c>null</c> when there is no data.</param>
/// <param name="Visits7Days">Visits in the last 7 days including today, <c>null</c> when there is no data.</param>
/// <param name="Visits30Days">Visits in the last 30 days including today, <c>null</c> when there is no data.</param>
/// <param name="Visits30DaySeries">Visits per day for the last 30 days including today, ascending; a day without data has a <c>null</c> value.</param>
public sealed record SiteOverview(
    string SiteId,
    string Name,
    string Url,
    SiteCheckSummary? LastCheck,
    int? CertificateDaysLeft,
    double? Availability7Days,
    long? VisitsToday,
    long? Visits7Days,
    long? Visits30Days,
    IReadOnlyList<DailyPoint<long?>> Visits30DaySeries);

/// <summary>An availability check.</summary>
/// <param name="At">When it ran (UTC).</param>
/// <param name="IsUp">Whether the site answered successfully.</param>
/// <param name="HttpStatus">The HTTP status, when there was an answer.</param>
/// <param name="LatencyMs">Response time in milliseconds.</param>
public sealed record SiteCheckSummary(DateTimeOffset At, bool IsUp, int? HttpStatus, int? LatencyMs);

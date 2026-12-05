namespace Allstats.Core.Collection;

/// <summary>Identifiers of the data sources, used by collectors, <c>settings.json</c> and <c>sync_runs</c>.</summary>
public static class SourceIds
{
    /// <summary>AI usage (MiniInfos code).</summary>
    public const string Ai = "ai";

    /// <summary>Finance (Pluggy).</summary>
    public const string Finance = "finance";

    /// <summary>Site analytics (Cloudflare).</summary>
    public const string SitesAnalytics = "sites.analytics";

    /// <summary>Site availability checks (own HTTP probe).</summary>
    public const string SitesUptime = "sites.uptime";

    /// <summary>Health (Google Health API).</summary>
    public const string Health = "health";

    /// <summary>Workouts (Strava API), shown on the Saúde page next to the Google data.</summary>
    public const string Strava = "health.strava";

    /// <summary>All known sources, in display order.</summary>
    public static IReadOnlyList<string> All { get; } = [Ai, Finance, SitesAnalytics, SitesUptime, Health, Strava];
}

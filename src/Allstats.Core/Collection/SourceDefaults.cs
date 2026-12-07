namespace Allstats.Core.Collection;

/// <summary>
/// The default interval of every source, in one place: the collectors use it as their <c>DefaultInterval</c>, and readers that
/// run no collector (the MCP server, which still tells a late source apart) read it here.
/// </summary>
public static class SourceDefaults
{
    private static readonly Dictionary<string, TimeSpan> Intervals = new(StringComparer.Ordinal)
    {
        [SourceIds.Ai] = TimeSpan.FromMinutes(1),
        [SourceIds.Finance] = TimeSpan.FromHours(6),
        [SourceIds.SitesAnalytics] = TimeSpan.FromHours(1),
        [SourceIds.SitesUptime] = TimeSpan.FromMinutes(5),
        [SourceIds.Health] = TimeSpan.FromHours(2),
        [SourceIds.Strava] = TimeSpan.FromHours(1),
    };

    /// <summary>The default interval of <paramref name="sourceId"/>.</summary>
    /// <exception cref="ArgumentException">The source is not one of <see cref="SourceIds.All"/>.</exception>
    public static TimeSpan Interval(string sourceId) =>
        Intervals.TryGetValue(sourceId, out TimeSpan interval)
            ? interval
            : throw new ArgumentException("Unknown source.", nameof(sourceId));
}

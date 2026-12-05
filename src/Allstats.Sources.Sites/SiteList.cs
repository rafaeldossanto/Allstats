using Allstats.Core.Config;

namespace Allstats.Sources.Sites;

/// <summary>Picks the sites of the settings that a collector can use.</summary>
internal static class SiteList
{
    /// <summary>Sites with an id and an absolute <c>http</c> or <c>https</c> URL, once per id.</summary>
    public static IReadOnlyList<(SiteSettings Site, Uri Url)> ForUptime(IEnumerable<SiteSettings> sites)
    {
        var result = new List<(SiteSettings, Uri)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SiteSettings site in sites)
        {
            if (string.IsNullOrWhiteSpace(site.Id)
                || !Uri.TryCreate(site.Url?.Trim(), UriKind.Absolute, out Uri? url)
                || url.Scheme is not ("http" or "https")
                || !seen.Add(site.Id))
            {
                continue;
            }

            result.Add((site, url));
        }

        return result;
    }
}

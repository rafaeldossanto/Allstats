using Allstats.Core.Collection;
using Allstats.Sources.Sites.Analytics;
using Allstats.Sources.Sites.Uptime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Allstats.Sources.Sites;

/// <summary>DI registration of the sites source.</summary>
public static class SitesSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the two collectors, <c>sites.uptime</c> (every 5 minutes) and <c>sites.analytics</c> (every hour), as
    /// <see cref="ICollector"/>, with the typed Cloudflare client and the HTTP probe. Requires <c>AddAllstatsCore</c> and
    /// <c>AddAllstatsData</c>. The HTTP client's built-in request logging is removed: it would write URLs to the log. The
    /// Cloudflare client follows no redirect (<see cref="ApiHttpHandler"/>); the probe follows them, to public addresses only.
    /// </summary>
    public static IServiceCollection AddAllstatsSitesSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient<CloudflareClient>(http =>
            {
                http.BaseAddress = CloudflareClient.BaseAddress;
                http.Timeout = CloudflareClient.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => ApiHttpHandler.Create())
            .RemoveAllLoggers();

        services.TryAddSingleton<ISiteProbe>(sp => new HttpSiteProbe(sp.GetRequiredService<TimeProvider>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, UptimeCollector>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, AnalyticsCollector>());
        return services;
    }
}

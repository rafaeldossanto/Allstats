using Cockpit.Core.Collection;
using Cockpit.Sources.Sites.Analytics;
using Cockpit.Sources.Sites.Uptime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cockpit.Sources.Sites;

/// <summary>DI registration of the sites source.</summary>
public static class SitesSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the two collectors, <c>sites.uptime</c> (every 5 minutes) and <c>sites.analytics</c> (every hour), as
    /// <see cref="ICollector"/>, with the typed Cloudflare client and the HTTP probe. Requires <c>AddCockpitCore</c> and
    /// <c>AddCockpitData</c>. The HTTP client's built-in request logging is removed: it would write URLs to the log.
    /// </summary>
    public static IServiceCollection AddCockpitSitesSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient<CloudflareClient>(http =>
            {
                http.BaseAddress = CloudflareClient.BaseAddress;
                http.Timeout = CloudflareClient.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();

        services.TryAddSingleton<ISiteProbe>(sp => new HttpSiteProbe(sp.GetRequiredService<TimeProvider>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, UptimeCollector>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, AnalyticsCollector>());
        return services;
    }
}

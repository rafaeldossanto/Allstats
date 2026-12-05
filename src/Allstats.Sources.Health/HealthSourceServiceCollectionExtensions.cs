using Allstats.Core.Collection;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Auth;
using Allstats.Sources.Health.Strava;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Allstats.Sources.Health;

/// <summary>DI registration of the health source.</summary>
public static class HealthSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <c>health</c> collector (every 2 hours) and the <c>health.strava</c> collector (every hour) as
    /// <see cref="ICollector"/>, the Google login (<see cref="IHealthAccount"/>), the Strava login (<see cref="IStravaAccount"/>) and
    /// their HTTP clients. Requires <c>AddAllstatsCore</c> and <c>AddAllstatsData</c>. The HTTP
    /// clients' built-in request logging is removed: it would write URLs to the log.
    /// </summary>
    public static IServiceCollection AddAllstatsHealthSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient<GoogleOAuthClient>(http => http.Timeout = GoogleOAuthClient.RequestTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();
        services
            .AddHttpClient<GoogleHealthClient>(http =>
            {
                http.BaseAddress = GoogleHealthClient.BaseAddress;
                http.Timeout = GoogleHealthClient.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();

        services
            .AddHttpClient<StravaOAuthClient>(http => http.Timeout = StravaOAuthClient.RequestTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();
        services
            .AddHttpClient<StravaClient>(http =>
            {
                http.BaseAddress = StravaClient.BaseAddress;
                http.Timeout = StravaClient.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();

        services.TryAddSingleton<GoogleAccessTokenProvider>();
        services.TryAddSingleton<StravaAccessTokenProvider>();
        services.TryAddSingleton<IStravaAccount, StravaAccount>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, StravaCollector>());
        services.TryAddSingleton<IRequestPacer, RequestPacer>();
        services.TryAddSingleton<IBrowserLauncher, ShellBrowserLauncher>();
        services.TryAddSingleton<IHealthAccount, GoogleHealthAccount>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, HealthCollector>());
        return services;
    }
}

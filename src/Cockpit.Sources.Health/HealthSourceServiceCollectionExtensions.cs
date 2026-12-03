using Cockpit.Core.Collection;
using Cockpit.Sources.Health.Api;
using Cockpit.Sources.Health.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cockpit.Sources.Health;

/// <summary>DI registration of the health source.</summary>
public static class HealthSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <c>health</c> collector (every 2 hours) as <see cref="ICollector"/>, the Google login
    /// (<see cref="IHealthAccount"/>) and their HTTP clients. Requires <c>AddCockpitCore</c> and <c>AddCockpitData</c>. The HTTP
    /// clients' built-in request logging is removed: it would write URLs to the log.
    /// </summary>
    public static IServiceCollection AddCockpitHealthSource(this IServiceCollection services)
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

        services.TryAddSingleton<GoogleAccessTokenProvider>();
        services.TryAddSingleton<IRequestPacer, RequestPacer>();
        services.TryAddSingleton<IBrowserLauncher, ShellBrowserLauncher>();
        services.TryAddSingleton<IHealthAccount, GoogleHealthAccount>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, HealthCollector>());
        return services;
    }
}

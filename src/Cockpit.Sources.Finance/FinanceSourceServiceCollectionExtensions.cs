using Cockpit.Core.Collection;
using Cockpit.Sources.Finance.Pluggy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cockpit.Sources.Finance;

/// <summary>DI registration of the finance source.</summary>
public static class FinanceSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the typed Pluggy client and the finance collector as an <see cref="ICollector"/>. Requires
    /// <c>AddCockpitCore</c> and <c>AddCockpitData</c>. The HTTP client's built-in request logging is removed: it would write
    /// the full URL, which carries the Item ID, to the log.
    /// </summary>
    public static IServiceCollection AddCockpitFinanceSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient<PluggyClient>(http =>
            {
                http.BaseAddress = PluggyClient.BaseAddress;
                http.Timeout = PluggyClient.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, FinanceCollector>());
        return services;
    }
}

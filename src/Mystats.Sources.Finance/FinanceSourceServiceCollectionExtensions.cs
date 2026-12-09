using Mystats.Core.Collection;
using Mystats.Sources.Finance.Pluggy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mystats.Sources.Finance;

/// <summary>DI registration of the finance source.</summary>
public static class FinanceSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the typed Pluggy client and the finance collector as an <see cref="ICollector"/>. Requires
    /// <c>AddMystatsCore</c> and <c>AddMystatsData</c>. The HTTP client's built-in request logging is removed: it would write
    /// the full URL, which carries the Item ID, to the log. It follows no redirect (<see cref="ApiHttpHandler"/>): one would carry
    /// the API key header to another host.
    /// </summary>
    public static IServiceCollection AddMystatsFinanceSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services
            .AddHttpClient<PluggyClient>(http =>
            {
                http.BaseAddress = PluggyClient.BaseAddress;
                http.Timeout = PluggyClient.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(() => ApiHttpHandler.Create())
            .RemoveAllLoggers();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, FinanceCollector>());
        return services;
    }
}

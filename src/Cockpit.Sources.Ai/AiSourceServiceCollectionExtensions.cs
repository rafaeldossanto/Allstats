using Cockpit.Core.Collection;
using Cockpit.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cockpit.Sources.Ai;

/// <summary>DI registration of <c>Cockpit.Sources.Ai</c>.</summary>
public static class AiSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the AI collector (as an <see cref="ICollector"/>), its importer and the MiniInfos-backed source. Requires
    /// <c>AddCockpitCore</c> and <c>AddCockpitData</c>. It also sets <c>MINIINFOS_DATA_DIR</c> to
    /// <see cref="CockpitPaths.AiDataDir"/> right now, so the MiniInfos code can never see another folder: MiniInfos reads
    /// the variable once, when its first type is touched, and this call comes before that.
    /// </summary>
    public static IServiceCollection AddCockpitAiSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AiDataEnvironment.Apply(CockpitPaths.Resolve(new ProcessEnvironmentVariables()));

        services.TryAddSingleton<IAiUsageSource>(sp => new MiniInfosUsageSource(sp.GetRequiredService<CockpitPaths>()));
        services.TryAddSingleton(sp => new AiDataImporter(sp.GetRequiredService<CockpitPaths>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, AiCollector>());
        return services;
    }
}

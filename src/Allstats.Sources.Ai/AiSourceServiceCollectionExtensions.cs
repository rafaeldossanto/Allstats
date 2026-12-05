using Allstats.Core.Collection;
using Allstats.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Allstats.Sources.Ai;

/// <summary>DI registration of <c>Allstats.Sources.Ai</c>.</summary>
public static class AiSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the AI collector (as an <see cref="ICollector"/>), its importer and the MiniInfos-backed source. Requires
    /// <c>AddAllstatsCore</c> and <c>AddAllstatsData</c>. It also sets <c>MINIINFOS_DATA_DIR</c> to
    /// <see cref="AllstatsPaths.AiDataDir"/> right now, so the MiniInfos code can never see another folder: MiniInfos reads
    /// the variable once, when its first type is touched, and this call comes before that.
    /// </summary>
    public static IServiceCollection AddAllstatsAiSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AiDataEnvironment.Apply(AllstatsPaths.Resolve(new ProcessEnvironmentVariables()));

        services.TryAddSingleton<IAiUsageSource>(sp => new MiniInfosUsageSource(sp.GetRequiredService<AllstatsPaths>()));
        services.TryAddSingleton(sp => new AiDataImporter(sp.GetRequiredService<AllstatsPaths>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, AiCollector>());
        return services;
    }
}

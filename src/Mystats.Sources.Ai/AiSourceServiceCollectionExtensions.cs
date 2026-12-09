using Mystats.Core.Collection;
using Mystats.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mystats.Sources.Ai;

/// <summary>DI registration of <c>Mystats.Sources.Ai</c>.</summary>
public static class AiSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the AI collector (as an <see cref="ICollector"/>), its importer and the MiniInfos-backed source. Requires
    /// <c>AddMystatsCore</c> and <c>AddMystatsData</c>. It also sets <c>MINIINFOS_DATA_DIR</c> to
    /// <see cref="MystatsPaths.AiDataDir"/> right now, so the MiniInfos code can never see another folder: MiniInfos reads
    /// the variable once, when its first type is touched, and this call comes before that.
    /// </summary>
    public static IServiceCollection AddMystatsAiSource(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AiDataEnvironment.Apply(MystatsPaths.Resolve(new ProcessEnvironmentVariables()));

        services.TryAddSingleton<IAiUsageSource>(sp => new MiniInfosUsageSource(sp.GetRequiredService<MystatsPaths>()));
        services.TryAddSingleton(sp => new AiDataImporter(sp.GetRequiredService<MystatsPaths>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICollector, AiCollector>());
        return services;
    }
}

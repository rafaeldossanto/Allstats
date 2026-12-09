using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Allstats.Core;

/// <summary>DI registration of <c>Allstats.Core</c>.</summary>
public static class AllstatsCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers config (paths, settings, secrets), the data key and the collector scheduler. Everything uses
    /// <c>TryAdd</c>, so a test can register its own implementation first. The scheduler is not started here, and
    /// <see cref="IDataKeyMarkStore"/> and <see cref="ISyncRunStore"/> come from <c>AddAllstatsData</c>.
    /// </summary>
    public static IServiceCollection AddAllstatsCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IEnvironmentVariables, ProcessEnvironmentVariables>();
        services.TryAddSingleton(sp => AllstatsPaths.Resolve(sp.GetRequiredService<IEnvironmentVariables>()));
        services.TryAddSingleton<ISettingsStore>(sp => new JsonSettingsStore(sp.GetRequiredService<AllstatsPaths>(), sp.GetRequiredService<IEnvironmentVariables>()));
        services.TryAddSingleton<ISecretVault>(CreateVault);
        services.TryAddSingleton<ISecretStore, SecretStore>();
        services.TryAddSingleton<DataKeyManager>();
        services.TryAddSingleton<IFieldProtector>(sp => sp.GetRequiredService<DataKeyManager>());
        services.TryAddSingleton<CollectorScheduler>();
        services.TryAddSingleton<RemoteSignOut>();
        return services;
    }

    private static ISecretVault CreateVault(IServiceProvider services) =>
        OperatingSystem.IsWindows()
            ? new WindowsCredentialVault(SecretCatalog.ResolveVaultPrefix(services.GetRequiredService<IEnvironmentVariables>()))
            : new UnsupportedSecretVault();
}

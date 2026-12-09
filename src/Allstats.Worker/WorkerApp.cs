using Allstats.Core;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data;
using Allstats.Sources.Finance;
using Allstats.Sources.Health;
using Allstats.Sources.Sites;
using Allstats.Vault.Aws;

namespace Allstats.Worker;

/// <summary>
/// The server worker: runs the collectors that do not need the owner's PC (finance, Google Health, Strava, sites) against
/// the shared MongoDB. AI usage is not here: it reads local files and stays in the app.
/// </summary>
public static class WorkerApp
{
    /// <summary>The <see cref="CollectorSchedulerOptions.HolderRole"/> of the worker.</summary>
    public const string HolderRole = "worker";

    /// <summary>Builds and runs the worker until it is stopped. Returns the process exit code.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        IHost host = CreateBuilder(args).Build();
        WorkerExit exit = host.Services.GetRequiredService<WorkerExit>();
        await host.RunAsync().ConfigureAwait(false); // disposes the host
        return exit.Code;
    }

    /// <summary>The host builder, so tests can replace services before building.</summary>
    /// <param name="args">Command line arguments.</param>
    /// <param name="environment">The environment to read (tests pass a fake); the process environment by default.</param>
    public static HostApplicationBuilder CreateBuilder(string[] args, IEnvironmentVariables? environment = null)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args });

        // Only warnings from the frameworks: at Debug they log URLs and commands. The collectors log safe messages only.
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);
        builder.Logging.AddFilter("MongoDB", LogLevel.Warning);

        ConfigureServices(builder.Services, environment ?? new ProcessEnvironmentVariables());
        return builder;
    }

    /// <summary>Registers everything the worker needs.</summary>
    public static IServiceCollection ConfigureServices(IServiceCollection services, IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(environment);

        services.AddSingleton(environment);
        services.AddSingleton(_ => WorkerConfig.FromEnvironment(environment));
        services.AddSingleton(_ => VaultConfig.FromEnvironment(environment));
        services.AddSingleton(sp => new ReadOnlySettingsStore(sp.GetRequiredService<WorkerConfig>().SettingsPath));
        services.AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<ReadOnlySettingsStore>());
        services.AddSingleton<ISecretVault>(CreateVault);
        services.AddSingleton(new CollectorSchedulerOptions { HolderRole = HolderRole, ApplyCollectionMode = false });

        services.AddAllstatsCore();
        services.AddAllstatsData();
        services.AddAllstatsFinanceSource();
        services.AddAllstatsSitesSource();
        services.AddAllstatsHealthSource();

        services.AddSingleton<Heartbeat>();
        services.AddSingleton<SignOutProcessor>();
        services.AddSingleton<WorkerExit>();
        services.AddHostedService<CollectionWorker>();
        return services;
    }

    // AWS Secrets Manager with ALLSTATS_VAULT=aws; otherwise no vault at all, and secrets come only from the environment.
    private static ISecretVault CreateVault(IServiceProvider services)
    {
        VaultConfig config = services.GetRequiredService<VaultConfig>();
        return config.Kind == VaultKind.Aws
            ? AwsSecretsManagerVault.CreateForWorker(config, services.GetRequiredService<TimeProvider>())
            : new UnsupportedSecretVault();
    }
}

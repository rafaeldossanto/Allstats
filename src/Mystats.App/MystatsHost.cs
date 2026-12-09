using Mystats.App.Infrastructure;
using Mystats.App.ViewModels;
using Mystats.Core;
using Mystats.Core.Config;
using Mystats.Core.Updates;
using Mystats.Data;
using Mystats.Sources.Ai;
using Mystats.Sources.Finance;
using Mystats.Sources.Health;
using Mystats.Sources.Sites;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Mystats.App;

/// <summary>The Generic Host of the app: dependency injection and logging. Configuration lives only in <c>Mystats.Core.Config</c>.</summary>
public static class MystatsHost
{
    /// <summary>Builds the host. The UI dispatcher is passed in so tests and the app can differ.</summary>
    public static IHost Build(IUiDispatcher dispatcher)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddLogging(logging => logging.AddDebug());
        ConfigureServices(builder.Services, dispatcher);
        return builder.Build();
    }

    /// <summary>Registers everything the app needs.</summary>
    public static IServiceCollection ConfigureServices(IServiceCollection services, IUiDispatcher dispatcher)
    {
        services.AddMystatsCore();
        services.AddMystatsData();

        // Data sources: one line each. They add ICollector implementations; the scheduler (started by the shell) picks
        // them up and the screens read the results through the overview queries, so nothing else changes.
        // Demonstration mode switches every collector off in the scheduler, so registering them is always safe.
        services.AddMystatsAiSource();
        services.AddMystatsFinanceSource();
        services.AddMystatsSitesSource();
        services.AddMystatsHealthSource();

        services.AddSingleton(dispatcher);
        services.AddSingleton<ICollectionControl, SchedulerCollectionControl>();
        services.AddSingleton<IDatabaseConnector, MongoDatabaseConnector>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IStartupShortcut>(_ => new StartupShortcut(StartupShortcut.DefaultFolder));

        services.AddSingleton<NavigationState>();
        services.AddSingleton<DisplayState>();
        services.AddSingleton<SourceStatusHub>();
        services.AddSingleton<IInstallerLauncher, ProcessInstallerLauncher>();
        services.AddSingleton<IUpdateSource>(_ => new GitHubReleases(GitHubReleases.CreateClient()));
        services.AddSingleton(sp => new Updater(
            sp.GetRequiredService<IUpdateSource>(),
            GitHubReleases.CreateClient(),
            sp.GetRequiredService<ISettingsStore>(),
            sp.GetRequiredService<TimeProvider>(),
            AppVersion.Current,
            ReleaseSigningKey.Embedded(),
            sp.GetRequiredService<IInstallerLauncher>().Run));
        services.AddSingleton<UpdateViewModel>();
        services.AddSingleton<TrayAlertSink>();
        services.AddSingleton<IAlertSink>(sp => sp.GetRequiredService<TrayAlertSink>());
        services.AddSingleton<AreaContext>();
        services.AddSingleton<FinanceViewModel>();
        services.AddSingleton<AiViewModel>();
        services.AddSingleton<SitesViewModel>();
        services.AddSingleton<HealthViewModel>();
        services.AddSingleton<AlertsViewModel>();
        services.AddSingleton<ActivityViewModel>();
        services.AddSingleton<AgendaViewModel>();
        services.AddSingleton<OverviewViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ShellViewModel>();
        return services;
    }
}

using Cockpit.Core.Collection;
using Cockpit.Core.Overview;
using Cockpit.Core.Security;
using Cockpit.Data.Archive;
using Cockpit.Data.Demo;
using Cockpit.Data.Overview;
using Cockpit.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cockpit.Data;

/// <summary>DI registration of <c>Cockpit.Data</c>.</summary>
public static class CockpitDataServiceCollectionExtensions
{
    /// <summary>
    /// Registers the database accessor, repositories, overview queries and the demonstration seeder, plus the Core
    /// contracts they implement (<see cref="ISyncRunStore"/>, <see cref="IDataKeyMarkStore"/>). Requires
    /// <c>AddCockpitCore</c>. Everything uses <c>TryAdd</c> so tests can override.
    /// </summary>
    public static IServiceCollection AddCockpitData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<CockpitDatabase>();
        services.TryAddSingleton<DatabaseInitializer>();

        services.TryAddSingleton<IFinanceAccountRepository, FinanceAccountRepository>();
        services.TryAddSingleton<IFinanceTransactionRepository, FinanceTransactionRepository>();
        services.TryAddSingleton<IFinanceBillRepository, FinanceBillRepository>();
        services.TryAddSingleton<IFinanceInvestmentRepository, FinanceInvestmentRepository>();
        services.TryAddSingleton<IFinanceDailyRepository, FinanceDailyRepository>();
        services.TryAddSingleton<IAiDailyRepository, AiDailyRepository>();
        services.TryAddSingleton<IAiStatusRepository, AiStatusRepository>();
        services.TryAddSingleton<ISitesDailyRepository, SitesDailyRepository>();
        services.TryAddSingleton<ISitesCheckRepository, SitesCheckRepository>();
        services.TryAddSingleton<IHealthDailyRepository, HealthDailyRepository>();
        services.TryAddSingleton<IHealthRollupRepository, HealthRollupRepository>();
        services.TryAddSingleton<IHealthIntradayRepository, HealthIntradayRepository>();
        services.TryAddSingleton<IHealthPointRepository, HealthPointRepository>();
        services.TryAddSingleton<IStravaActivityRepository, StravaActivityRepository>();
        services.TryAddSingleton<IStravaStreamsRepository, StravaStreamsRepository>();
        services.TryAddSingleton<IStravaAthleteRepository, StravaAthleteRepository>();
        services.TryAddSingleton<SyncRunRepository>();
        services.TryAddSingleton<ISyncRunStore>(sp => sp.GetRequiredService<SyncRunRepository>());
        services.TryAddSingleton<ICollectorLeaseStore, CollectorLeaseRepository>();
        services.TryAddSingleton<MetaRepository>();
        services.TryAddSingleton<IDataKeyMarkStore>(sp => sp.GetRequiredService<MetaRepository>());

        services.TryAddSingleton<IFinanceOverviewQuery, FinanceOverviewQuery>();
        services.TryAddSingleton<IAiOverviewQuery, AiOverviewQuery>();
        services.TryAddSingleton<ISitesOverviewQuery, SitesOverviewQuery>();
        services.TryAddSingleton<IHealthOverviewQuery, HealthOverviewQuery>();
        services.TryAddSingleton<IActivityQuery, ActivityQuery>();

        services.TryAddSingleton<ArchiveReader>();
        services.TryAddSingleton<DemoDataSeeder>();
        return services;
    }
}

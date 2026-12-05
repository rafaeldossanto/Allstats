using Allstats.Core.Config;
using Allstats.Data.Repositories;

namespace Allstats.Data.Demo;

/// <summary>
/// Fills the demonstration database (<c>allstats_demo</c>) with 90 days of synthetic data for every collection (a year of Strava workouts), with
/// the same field-encryption rules as real data. Deterministic and idempotent: running it again leaves the same data
/// (transactions are encrypted again with a new nonce, which is the only difference). It refuses to run unless
/// demonstration mode is on, so it can never touch the real database.
/// </summary>
public sealed class DemoDataSeeder
{
    private readonly ISettingsStore _settings;
    private readonly DatabaseInitializer _initializer;
    private readonly TimeProvider _time;
    private readonly IFinanceAccountRepository _accounts;
    private readonly IFinanceTransactionRepository _transactions;
    private readonly IFinanceBillRepository _bills;
    private readonly IFinanceInvestmentRepository _investments;
    private readonly IFinanceDailyRepository _financeDaily;
    private readonly IAiDailyRepository _aiDaily;
    private readonly IAiStatusRepository _aiStatus;
    private readonly ISitesDailyRepository _sitesDaily;
    private readonly ISitesCheckRepository _siteChecks;
    private readonly IHealthDailyRepository _healthDaily;
    private readonly SyncRunRepository _syncRuns;
    private readonly IStravaActivityRepository _stravaActivities;
    private readonly IStravaAthleteRepository _stravaAthlete;

    /// <summary>Creates the seeder.</summary>
    public DemoDataSeeder(
        ISettingsStore settings,
        DatabaseInitializer initializer,
        TimeProvider time,
        IFinanceAccountRepository accounts,
        IFinanceTransactionRepository transactions,
        IFinanceBillRepository bills,
        IFinanceInvestmentRepository investments,
        IFinanceDailyRepository financeDaily,
        IAiDailyRepository aiDaily,
        IAiStatusRepository aiStatus,
        ISitesDailyRepository sitesDaily,
        ISitesCheckRepository siteChecks,
        IHealthDailyRepository healthDaily,
        SyncRunRepository syncRuns,
        IStravaActivityRepository stravaActivities,
        IStravaAthleteRepository stravaAthlete)
    {
        _settings = settings;
        _initializer = initializer;
        _time = time;
        _accounts = accounts;
        _transactions = transactions;
        _bills = bills;
        _investments = investments;
        _financeDaily = financeDaily;
        _aiDaily = aiDaily;
        _aiStatus = aiStatus;
        _sitesDaily = sitesDaily;
        _siteChecks = siteChecks;
        _healthDaily = healthDaily;
        _syncRuns = syncRuns;
        _stravaActivities = stravaActivities;
        _stravaAthlete = stravaAthlete;
    }

    /// <summary>Writes the demonstration data.</summary>
    /// <exception cref="InvalidOperationException">Demonstration mode is off.</exception>
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!_settings.Current.DemoMode)
        {
            throw new InvalidOperationException("The demonstration seeder runs only in demonstration mode.");
        }

        await _initializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        DemoDataSet data = DemoDataGenerator.Generate(_time);

        await _accounts.UpsertAsync(data.Accounts.ToList(), cancellationToken).ConfigureAwait(false);
        await _transactions.UpsertAsync(data.Transactions.ToList(), cancellationToken).ConfigureAwait(false);
        await _bills.UpsertAsync(data.Bills.ToList(), cancellationToken).ConfigureAwait(false);
        await _investments.UpsertAsync(data.Investments.ToList(), cancellationToken).ConfigureAwait(false);
        await _financeDaily.UpsertAsync(data.FinanceDaily.ToList(), cancellationToken).ConfigureAwait(false);
        await _aiDaily.UpsertAsync(data.AiDaily.ToList(), cancellationToken).ConfigureAwait(false);
        await _aiStatus.UpsertAsync(data.AiStatus.ToList(), cancellationToken).ConfigureAwait(false);
        await _sitesDaily.UpsertAsync(data.SitesDaily.ToList(), cancellationToken).ConfigureAwait(false);
        await _siteChecks.UpsertAsync(data.SiteChecks.ToList(), cancellationToken).ConfigureAwait(false);
        await _healthDaily.UpsertAsync(data.HealthDaily.ToList(), cancellationToken).ConfigureAwait(false);
        await _stravaActivities.UpsertSummariesAsync(data.StravaActivities.ToList(), cancellationToken).ConfigureAwait(false);
        foreach (StravaActivityDetailData detail in data.StravaDetails)
        {
            await _stravaActivities.SaveDetailAsync(detail, cancellationToken).ConfigureAwait(false);
        }

        if (data.StravaAthlete is not null)
        {
            await _stravaAthlete.SaveAsync(data.StravaAthlete, cancellationToken).ConfigureAwait(false);
        }

        // Runs carry "now" timestamps, so they are replaced rather than accumulated.
        await _syncRuns.DeleteAllAsync(cancellationToken).ConfigureAwait(false);
        foreach (var run in data.SyncRuns)
        {
            await _syncRuns.RecordAsync(run, cancellationToken).ConfigureAwait(false);
        }
    }
}

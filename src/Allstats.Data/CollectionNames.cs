namespace Allstats.Data;

/// <summary>Names of the MongoDB collections.</summary>
public static class CollectionNames
{
    /// <summary>Pluggy accounts.</summary>
    public const string FinanceAccounts = "finance_accounts";

    /// <summary>Pluggy transactions (description and merchant encrypted).</summary>
    public const string FinanceTransactions = "finance_transactions";

    /// <summary>Credit card bills.</summary>
    public const string FinanceBills = "finance_bills";

    /// <summary>Investments.</summary>
    public const string FinanceInvestments = "finance_investments";

    /// <summary>Daily balance and net worth snapshots.</summary>
    public const string FinanceDaily = "finance_daily";

    /// <summary>Daily token usage per AI provider.</summary>
    public const string AiDaily = "ai_daily";

    /// <summary>Latest limits and subscription per AI provider.</summary>
    public const string AiStatus = "ai_status";

    /// <summary>Daily analytics per site.</summary>
    public const string SitesDaily = "sites_daily";

    /// <summary>Availability checks per site (TTL 30 days).</summary>
    public const string SitesChecks = "sites_checks";

    /// <summary>Daily health metrics.</summary>
    public const string HealthDaily = "health_daily";

    /// <summary>Daily roll-ups of every Google Health data type that has one.</summary>
    public const string HealthRollupsDaily = "health_rollups_daily";

    /// <summary>5-minute roll-ups (heart rate, steps, calories…), one document per type and day.</summary>
    public const string HealthIntraday = "health_intraday";

    /// <summary>Raw Google Health points (sleep, workouts, measurements…), one encrypted document per type and day.</summary>
    public const string HealthPoints = "health_points";

    /// <summary>Strava activities (name and raw JSON encrypted).</summary>
    public const string StravaActivities = "strava_activities";

    /// <summary>Strava streams of each activity (encrypted).</summary>
    public const string StravaStreams = "strava_streams";

    /// <summary>The Strava athlete: profile, gear, totals and zones (encrypted).</summary>
    public const string StravaAthlete = "strava_athlete";

    /// <summary>Collector executions (TTL 90 days).</summary>
    public const string SyncRuns = "sync_runs";

    /// <summary>One lease per source, so only one process collects it at a time.</summary>
    public const string CollectorLeases = "collector_leases";

    /// <summary>Sign-outs the app asked the server worker to do in remote collection mode (TTL 30 days).</summary>
    public const string SignOutRequests = "sign_out_requests";

    /// <summary>Database metadata, such as the data key mark.</summary>
    public const string Meta = "meta";
}

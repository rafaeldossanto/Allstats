using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

/// <summary>Reads the AI usage area ready for the screen. Reads only MongoDB.</summary>
public interface IAiOverviewQuery
{
    /// <summary>Builds the overview for today (local day).</summary>
    Task<AiOverview> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The AI usage card and tab.</summary>
/// <param name="LastSuccessAt">End of the last successful <see cref="SourceIds.Ai"/> run.</param>
/// <param name="Total">Sums over all providers.</param>
/// <param name="Providers">One entry per provider, the one used last first (<see cref="AiProviderOrder"/>).</param>
public sealed record AiOverview(DateTimeOffset? LastSuccessAt, AiTotalOverview Total, IReadOnlyList<AiProviderOverview> Providers)
{
    /// <summary>How many days the long series cover (the 30-day chart and table of the AI page).</summary>
    public const int HistoryDays = 30;
}

/// <summary>Usage summed over every provider.</summary>
/// <param name="TokensToday">Total tokens today.</param>
/// <param name="Last7Days">Total tokens per day for the last 7 days including today, ascending, zero where nothing was recorded.</param>
/// <param name="WeekTokens">Sum of the providers' weekly tokens, <c>null</c> when none reports it.</param>
/// <param name="CycleTokens">Sum of the providers' cycle tokens, <c>null</c> when none reports it.</param>
public sealed record AiTotalOverview(long TokensToday, IReadOnlyList<DailyPoint<long>> Last7Days, long? WeekTokens, long? CycleTokens)
{
    /// <summary>Total tokens per day for the last <see cref="AiOverview.HistoryDays"/> days including today, ascending, zero where nothing was recorded.</summary>
    public IReadOnlyList<DailyPoint<long>> Last30Days { get; init; } = [];
}

/// <summary>One AI provider.</summary>
/// <param name="Provider">Provider id as stored by the AI collector.</param>
/// <param name="TokensToday">Total tokens today.</param>
/// <param name="Last7Days">Total tokens per day for the last 7 days including today, ascending, zero where nothing was recorded.</param>
/// <param name="FiveHourPercent">Use of the 5-hour limit, 0 to 100.</param>
/// <param name="FiveHourResetsAt">When the 5-hour window resets (UTC).</param>
/// <param name="WeeklyPercent">Use of the weekly limit, 0 to 100.</param>
/// <param name="WeeklyResetsAt">When the weekly window resets (UTC).</param>
/// <param name="FiveHourTokens">Tokens in the last 5 hours.</param>
/// <param name="WeekTokens">Tokens in the last week.</param>
/// <param name="CycleTokens">Tokens in the billing cycle.</param>
/// <param name="SubscriptionName">Plan name.</param>
/// <param name="SubscriptionPrice">Plan price per cycle.</param>
/// <param name="Currency">Currency of the price.</param>
/// <param name="CycleStart">Start of the billing cycle (UTC).</param>
/// <param name="CycleEnd">End of the billing cycle (UTC).</param>
/// <param name="CostPerMillionTokens">Subscription price divided by the cycle's tokens, per million.</param>
public sealed record AiProviderOverview(
    string Provider,
    long TokensToday,
    IReadOnlyList<DailyPoint<long>> Last7Days,
    double? FiveHourPercent,
    DateTimeOffset? FiveHourResetsAt,
    double? WeeklyPercent,
    DateTimeOffset? WeeklyResetsAt,
    long? FiveHourTokens,
    long? WeekTokens,
    long? CycleTokens,
    string? SubscriptionName,
    decimal? SubscriptionPrice,
    string? Currency,
    DateTimeOffset? CycleStart,
    DateTimeOffset? CycleEnd,
    decimal? CostPerMillionTokens)
{
    /// <summary>Tokens per day for the last <see cref="AiOverview.HistoryDays"/> days including today, ascending, zero where nothing was recorded.</summary>
    public IReadOnlyList<DailyPoint<long>> Last30Days { get; init; } = [];
}

/// <summary>The order of the AI providers on screen: the one used last comes first.</summary>
public static class AiProviderOrder
{
    /// <summary>How far back <see cref="ByLastUse"/> looks for a provider's last day of use.</summary>
    public const int LookbackDays = 366;

    /// <summary>
    /// Orders <paramref name="providers"/> by their last day with tokens, newest first. On the same day the one with more
    /// tokens in the last 5 hours (the most recent use), then more tokens today, comes first; providers never used go last;
    /// the name breaks any remaining tie, so the order is stable.
    /// </summary>
    /// <param name="providers">The providers to order.</param>
    /// <param name="lastUsedDay">Each provider's last local day (<c>yyyy-MM-dd</c>) with tokens; missing when never used.</param>
    public static IReadOnlyList<AiProviderOverview> ByLastUse(
        IEnumerable<AiProviderOverview> providers,
        IReadOnlyDictionary<string, string> lastUsedDay)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(lastUsedDay);
        return providers
            .OrderByDescending(p => lastUsedDay.GetValueOrDefault(p.Provider) ?? string.Empty, StringComparer.Ordinal)
            .ThenByDescending(p => p.FiveHourTokens ?? 0)
            .ThenByDescending(p => p.TokensToday)
            .ThenBy(p => p.Provider, StringComparer.Ordinal)
            .ToList();
    }
}

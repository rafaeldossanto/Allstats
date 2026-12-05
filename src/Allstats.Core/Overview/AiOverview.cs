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
/// <param name="Providers">One entry per provider, by name.</param>
public sealed record AiOverview(DateTimeOffset? LastSuccessAt, AiTotalOverview Total, IReadOnlyList<AiProviderOverview> Providers);

/// <summary>Usage summed over every provider.</summary>
/// <param name="TokensToday">Total tokens today.</param>
/// <param name="Last7Days">Total tokens per day for the last 7 days including today, ascending, zero where nothing was recorded.</param>
/// <param name="WeekTokens">Sum of the providers' weekly tokens, <c>null</c> when none reports it.</param>
/// <param name="CycleTokens">Sum of the providers' cycle tokens, <c>null</c> when none reports it.</param>
public sealed record AiTotalOverview(long TokensToday, IReadOnlyList<DailyPoint<long>> Last7Days, long? WeekTokens, long? CycleTokens);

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
    decimal? CostPerMillionTokens);

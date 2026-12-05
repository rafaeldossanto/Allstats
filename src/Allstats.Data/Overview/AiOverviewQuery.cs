using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Overview;

/// <summary><see cref="IAiOverviewQuery"/> over <c>ai_daily</c> and <c>ai_status</c>.</summary>
public sealed class AiOverviewQuery : IAiOverviewQuery
{
    private const int SeriesDays = 7;

    private readonly IAiDailyRepository _daily;
    private readonly IAiStatusRepository _status;
    private readonly ISyncRunStore _runs;
    private readonly TimeProvider _time;

    /// <summary>Creates the query.</summary>
    public AiOverviewQuery(IAiDailyRepository daily, IAiStatusRepository status, ISyncRunStore runs, TimeProvider time)
    {
        _daily = daily;
        _status = status;
        _runs = runs;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<AiOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        string today = DayKey.Today(_time);
        IReadOnlyList<string> days = DayKey.Range(DayKey.AddDays(today, -(SeriesDays - 1)), today);
        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceIds.Ai, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<AiDailyDocument> usage = await _daily.GetRangeAsync(days[0], today, cancellationToken).ConfigureAwait(false);
        Dictionary<string, AiStatusDocument> status = (await _status.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.Provider, StringComparer.Ordinal);

        List<string> providers = usage.Select(u => u.Provider).Concat(status.Keys).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();

        var overviews = new List<AiProviderOverview>();
        foreach (string provider in providers)
        {
            Dictionary<string, long> byDay = usage.Where(u => u.Provider == provider)
                .ToDictionary(u => u.Day, u => u.TotalTokens, StringComparer.Ordinal);
            status.TryGetValue(provider, out AiStatusDocument? s);
            overviews.Add(new AiProviderOverview(
                provider,
                byDay.GetValueOrDefault(today),
                days.Select(d => new DailyPoint<long>(d, byDay.GetValueOrDefault(d))).ToList(),
                s?.FiveHourPercent,
                s?.FiveHourResetsAt,
                s?.WeeklyPercent,
                s?.WeeklyResetsAt,
                s?.FiveHourTokens,
                s?.WeekTokens,
                s?.CycleTokens,
                s?.SubscriptionName,
                s?.SubscriptionPrice,
                s?.Currency,
                s?.CycleStart,
                s?.CycleEnd,
                s?.CostPerMillionTokens));
        }

        List<DailyPoint<long>> totalSeries = days
            .Select(d => new DailyPoint<long>(d, usage.Where(u => u.Day == d).Sum(u => u.TotalTokens))).ToList();
        var total = new AiTotalOverview(
            totalSeries[^1].Value,
            totalSeries,
            SumOrNull(overviews.Select(o => o.WeekTokens)),
            SumOrNull(overviews.Select(o => o.CycleTokens)));

        return new AiOverview(lastSuccess, total, overviews);
    }

    private static long? SumOrNull(IEnumerable<long?> values)
    {
        long[] present = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return present.Length == 0 ? null : present.Sum();
    }
}

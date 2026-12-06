using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Overview;

/// <summary><see cref="IAiOverviewQuery"/> over <c>ai_daily</c> and <c>ai_status</c>. Providers come in <see cref="AiProviderOrder"/>.</summary>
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
        IReadOnlyList<string> month = DayKey.Range(DayKey.AddDays(today, -(AiOverview.HistoryDays - 1)), today);
        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceIds.Ai, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<AiDailyDocument> history = await _daily
            .GetRangeAsync(DayKey.AddDays(today, -AiProviderOrder.LookbackDays), today, cancellationToken).ConfigureAwait(false);
        List<AiDailyDocument> usage = history.Where(u => string.CompareOrdinal(u.Day, month[0]) >= 0).ToList();
        Dictionary<string, string> lastUsedDay = history.Where(u => u.TotalTokens > 0)
            .GroupBy(u => u.Provider, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(u => u.Day).Max(StringComparer.Ordinal)!, StringComparer.Ordinal);
        Dictionary<string, AiStatusDocument> status = (await _status.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.Provider, StringComparer.Ordinal);

        List<string> providers = usage.Select(u => u.Provider).Concat(status.Keys).Distinct(StringComparer.Ordinal).ToList();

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
                s?.CostPerMillionTokens)
            {
                Last30Days = month.Select(d => new DailyPoint<long>(d, byDay.GetValueOrDefault(d))).ToList(),
            });
        }

        List<DailyPoint<long>> totalMonth = month
            .Select(d => new DailyPoint<long>(d, usage.Where(u => u.Day == d).Sum(u => u.TotalTokens))).ToList();
        List<DailyPoint<long>> totalSeries = totalMonth.TakeLast(SeriesDays).ToList();
        var total = new AiTotalOverview(
            totalSeries[^1].Value,
            totalSeries,
            SumOrNull(overviews.Select(o => o.WeekTokens)),
            SumOrNull(overviews.Select(o => o.CycleTokens)))
        {
            Last30Days = totalMonth,
        };

        return new AiOverview(lastSuccess, total, AiProviderOrder.ByLastUse(overviews, lastUsedDay));
    }

    private static long? SumOrNull(IEnumerable<long?> values)
    {
        long[] present = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return present.Length == 0 ? null : present.Sum();
    }
}

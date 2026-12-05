using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Overview;

/// <summary>
/// <see cref="IActivityQuery"/> over <c>ai_daily</c> and the finance transactions. Spending follows <see cref="SpendingRules"/>,
/// as in <see cref="FinanceOverviewQuery"/>. Only dates and amounts are read: no description is decrypted.
/// </summary>
public sealed class ActivityQuery : IActivityQuery
{
    private readonly IAiDailyRepository _ai;
    private readonly IFinanceTransactionRepository _transactions;
    private readonly IFinanceAccountRepository _accounts;
    private readonly TimeProvider _time;

    /// <summary>Creates the query.</summary>
    public ActivityQuery(IAiDailyRepository ai, IFinanceTransactionRepository transactions, IFinanceAccountRepository accounts, TimeProvider time)
    {
        _ai = ai;
        _transactions = transactions;
        _accounts = accounts;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<ActivityOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        string today = DayKey.Today(_time);
        string from = ActivityCalendar.FirstDay(today);
        IReadOnlyList<string> days = DayKey.Range(from, today);

        IReadOnlyList<AiDailyDocument> usage = await _ai.GetRangeAsync(from, today, cancellationToken).ConfigureAwait(false);
        Dictionary<string, long> tokens = usage.GroupBy(u => u.Day, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(u => u.TotalTokens), StringComparer.Ordinal);

        Dictionary<string, FinanceAccountKind> kinds = (await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(a => a.ProviderId, a => a.Kind, StringComparer.Ordinal);
        IReadOnlyList<FinanceTransactionDocument> transactions = await _transactions
            .GetDocumentsAsync(from, today, cancellationToken).ConfigureAwait(false);
        Dictionary<string, decimal> spending = transactions
            .Where(t => SpendingRules.CountsAsSpending(t, kinds.GetValueOrDefault(t.AccountId, FinanceAccountKind.Other)))
            .GroupBy(t => t.Date, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount), StringComparer.Ordinal);

        return new ActivityOverview(
            from,
            today,
            days.Select(d => new DailyPoint<long>(d, tokens.GetValueOrDefault(d))).ToList(),
            days.Select(d => new DailyPoint<decimal>(d, spending.GetValueOrDefault(d))).ToList());
    }
}

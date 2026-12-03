using Cockpit.Core.Collection;
using Cockpit.Core.Overview;
using Cockpit.Data.Documents;
using Cockpit.Data.Repositories;

namespace Cockpit.Data.Overview;

/// <summary>
/// <see cref="IFinanceOverviewQuery"/> over the finance collections. Simple rules for now (T06 refines transfers between own
/// accounts and card cycles): spending is every money-out transaction (settled or pending) of the period; the month
/// comparison is day 1 to today against day 1 to the same day of the previous month (clamped to its last day).
/// </summary>
public sealed class FinanceOverviewQuery : IFinanceOverviewQuery
{
    private const int SeriesDays = 90;
    private const int BillWindowDays = 60;
    private const int TopCount = 5;

    private readonly IFinanceDailyRepository _daily;
    private readonly IFinanceTransactionRepository _transactions;
    private readonly IFinanceBillRepository _bills;
    private readonly IFinanceAccountRepository _accounts;
    private readonly ISyncRunStore _runs;
    private readonly TimeProvider _time;

    /// <summary>Creates the query.</summary>
    public FinanceOverviewQuery(
        IFinanceDailyRepository daily,
        IFinanceTransactionRepository transactions,
        IFinanceBillRepository bills,
        IFinanceAccountRepository accounts,
        ISyncRunStore runs,
        TimeProvider time)
    {
        _daily = daily;
        _transactions = transactions;
        _bills = bills;
        _accounts = accounts;
        _runs = runs;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<FinanceOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        string today = DayKey.Today(_time);
        DateOnly todayDate = DayKey.Parse(today);
        DateOnly monthStart = new(todayDate.Year, todayDate.Month, 1);
        DateOnly previousStart = monthStart.AddMonths(-1);
        DateOnly previousEnd = previousStart.AddDays(Math.Min(todayDate.Day, DateTime.DaysInMonth(previousStart.Year, previousStart.Month)) - 1);

        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceIds.Finance, cancellationToken).ConfigureAwait(false);
        FinanceDailyDocument? latest = await _daily.GetLatestAsync(today, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FinanceDailyDocument> series = await _daily
            .GetRangeAsync(DayKey.AddDays(today, -(SeriesDays - 1)), today, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<FinanceTransactionDocument> outflows = await _transactions
            .GetOutflowsAsync(DayKey.ToText(previousStart), today, cancellationToken).ConfigureAwait(false);
        string monthStartText = DayKey.ToText(monthStart);
        string previousStartText = DayKey.ToText(previousStart);
        string previousEndText = DayKey.ToText(previousEnd);
        var current = outflows.Where(t => string.CompareOrdinal(t.Date, monthStartText) >= 0).ToList();
        var previous = outflows.Where(t => string.CompareOrdinal(t.Date, previousStartText) >= 0 && string.CompareOrdinal(t.Date, previousEndText) <= 0).ToList();

        List<CategorySpending> categories = current.Select(t => t.Category).Concat(previous.Select(t => t.Category)).Distinct()
            .Select(category => new CategorySpending(
                category,
                current.Where(t => t.Category == category).Sum(t => t.Amount),
                previous.Where(t => t.Category == category).Sum(t => t.Amount)))
            .OrderByDescending(c => c.Current).ThenByDescending(c => c.Previous).ThenBy(c => c.Category, StringComparer.Ordinal)
            .ToList();

        List<TopExpense> top = current
            .OrderByDescending(t => t.Amount).ThenBy(t => t.ProviderId, StringComparer.Ordinal)
            .Take(TopCount)
            .Select(_transactions.Decrypt)
            .Select(t => new TopExpense(t.Date, t.Amount, t.Description, t.Merchant, t.Category))
            .ToList();

        IReadOnlyList<FinanceBillDocument> bills = await _bills
            .GetUnpaidDueBetweenAsync(today, DayKey.AddDays(today, BillWindowDays), cancellationToken).ConfigureAwait(false);
        Dictionary<string, FinanceAccountDocument> accounts = (await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(a => a.ProviderId, StringComparer.Ordinal);
        List<UpcomingBill> upcoming = bills.Select(b =>
        {
            accounts.TryGetValue(b.AccountId, out FinanceAccountDocument? account);
            return new UpcomingBill(b.ProviderId, account?.Institution, account?.Name, b.DueDate, b.ClosingDate, b.Total, b.MinimumPayment);
        }).ToList();

        return new FinanceOverview(
            lastSuccess,
            latest?.Day,
            latest?.TotalBalance,
            latest?.Invested,
            latest?.CardDebt,
            latest?.NetWorth,
            series.Select(d => new DailyPoint<decimal>(d.Day, d.NetWorth)).ToList(),
            new SpendingComparison(current.Sum(t => t.Amount), previous.Sum(t => t.Amount)),
            categories,
            upcoming,
            top);
    }
}

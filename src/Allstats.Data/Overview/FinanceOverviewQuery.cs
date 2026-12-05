using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Overview;

/// <summary>
/// <see cref="IFinanceOverviewQuery"/> over the finance collections. Spending follows <see cref="SpendingRules"/>: card purchases
/// and bank debits, without card bill payments and transfers between the owner's own accounts, pending ones included. The month
/// comparison is day 1 to today against day 1 to the same day of the previous month (clamped to its last day). Categories are
/// returned as Pluggy sent them and labelled by <see cref="CategorySpending.Label"/>. Cards carry their open bill
/// (<see cref="CardBillCycles"/>), next closed bill and limit.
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

        IReadOnlyList<FinanceAccountDocument> accountList = await _accounts.GetAllAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, FinanceAccountDocument> accounts = accountList.ToDictionary(a => a.ProviderId, StringComparer.Ordinal);
        IReadOnlyList<FinanceBillDocument> bills = await _bills.GetAllAsync(cancellationToken).ConfigureAwait(false);

        // One read covers the spending periods and the open cycle of every card.
        Dictionary<string, OpenCycle> cycles = [];
        foreach (FinanceAccountDocument card in accountList.Where(a => a.Kind == FinanceAccountKind.CreditCard))
        {
            OpenCycle? cycle = CardBillCycles.OpenCycleAfter(bills.Where(b => b.AccountId == card.ProviderId));
            if (cycle is not null)
            {
                cycles[card.ProviderId] = cycle.Value;
            }
        }

        DateOnly readFrom = cycles.Count == 0 ? previousStart : new[] { previousStart, cycles.Values.Min(c => c.Start) }.Min();
        IReadOnlyList<FinanceTransactionDocument> documents = await _transactions
            .GetDocumentsAsync(DayKey.ToText(readFrom), today, cancellationToken).ConfigureAwait(false);

        string monthStartText = DayKey.ToText(monthStart);
        string previousStartText = DayKey.ToText(previousStart);
        string previousEndText = DayKey.ToText(previousEnd);
        List<FinanceTransactionDocument> spending = documents
            .Where(t => string.CompareOrdinal(t.Date, previousStartText) >= 0
                && SpendingRules.CountsAsSpending(t, accounts.TryGetValue(t.AccountId, out FinanceAccountDocument? account) ? account.Kind : FinanceAccountKind.Other))
            .ToList();
        var current = spending.Where(t => string.CompareOrdinal(t.Date, monthStartText) >= 0).ToList();
        var previous = spending.Where(t => string.CompareOrdinal(t.Date, previousEndText) <= 0).ToList();

        List<CategorySpending> categories = current.Select(t => Normalize(t.Category)).Concat(previous.Select(t => Normalize(t.Category))).Distinct()
            .Select(category => new CategorySpending(
                category,
                current.Where(t => Normalize(t.Category) == category).Sum(t => t.Amount),
                previous.Where(t => Normalize(t.Category) == category).Sum(t => t.Amount)))
            .OrderByDescending(c => c.Current).ThenByDescending(c => c.Previous).ThenBy(c => c.Category, StringComparer.Ordinal)
            .ToList();

        List<TopExpense> top = current
            .OrderByDescending(t => t.Amount).ThenBy(t => t.ProviderId, StringComparer.Ordinal)
            .Take(TopCount)
            .Select(_transactions.Decrypt)
            .Select(t => new TopExpense(t.Date, t.Amount, t.Description, t.Merchant, t.Category))
            .ToList();

        string billsTo = DayKey.AddDays(today, BillWindowDays);
        List<UpcomingBill> upcoming = bills
            .Where(b => b.Status != FinanceBillStatus.Paid && string.CompareOrdinal(b.DueDate, today) >= 0 && string.CompareOrdinal(b.DueDate, billsTo) <= 0)
            .OrderBy(b => b.DueDate, StringComparer.Ordinal)
            .Select(b => ToUpcoming(b, accounts))
            .ToList();

        List<CardOverview> cards = accountList
            .Where(a => a.Kind == FinanceAccountKind.CreditCard)
            .OrderBy(a => a.Institution, StringComparer.Ordinal).ThenBy(a => a.Name, StringComparer.Ordinal)
            .Select(card =>
            {
                OpenCardBill? open = cycles.TryGetValue(card.ProviderId, out OpenCycle cycle)
                    ? CardBillCycles.BuildOpenBill(cycle, documents.Where(t => t.AccountId == card.ProviderId))
                    : null;
                FinanceBillDocument? next = CardBillCycles.NextUnpaid(bills.Where(b => b.AccountId == card.ProviderId));
                return new CardOverview(
                    card.ProviderId,
                    card.Institution,
                    card.Name,
                    card.CreditLimit,
                    card.AvailableCredit,
                    card.Balance,
                    open,
                    next is null ? null : ToUpcoming(next, accounts));
            })
            .ToList();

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
            top)
        {
            Cards = cards,
        };
    }

    // A blank category is no category.
    private static string? Normalize(string? category) => string.IsNullOrWhiteSpace(category) ? null : category;

    private static UpcomingBill ToUpcoming(FinanceBillDocument bill, Dictionary<string, FinanceAccountDocument> accounts)
    {
        accounts.TryGetValue(bill.AccountId, out FinanceAccountDocument? account);
        return new UpcomingBill(bill.ProviderId, account?.Institution, account?.Name, bill.DueDate, bill.ClosingDate, bill.Total, bill.MinimumPayment);
    }
}

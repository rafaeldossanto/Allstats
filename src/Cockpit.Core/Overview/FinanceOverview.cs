using Cockpit.Core.Collection;

namespace Cockpit.Core.Overview;

/// <summary>Reads the finance area ready for the screen. Reads only MongoDB.</summary>
public interface IFinanceOverviewQuery
{
    /// <summary>Builds the overview for today (local day).</summary>
    Task<FinanceOverview> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The Finance card and tab. Empty lists and <c>null</c> values mean "no data yet".</summary>
/// <param name="LastSuccessAt">End of the last successful <see cref="SourceIds.Finance"/> run.</param>
/// <param name="AsOfDay">The day of the snapshot behind the totals (latest <c>finance_daily</c>).</param>
/// <param name="TotalBalance">Sum of the balances of the non-card accounts.</param>
/// <param name="Invested">Total in investments.</param>
/// <param name="CardDebt">Amount owed on credit cards.</param>
/// <param name="NetWorth">Total balance plus invested minus card debt.</param>
/// <param name="NetWorthSeries">Net worth for the last 90 days that have a snapshot, ascending.</param>
/// <param name="MonthSpending">Spending of the current month so far, with the same period of the previous month.</param>
/// <param name="SpendingByCategory">Spending per category, largest current amount first.</param>
/// <param name="UpcomingBills">Unpaid bills due from today to 60 days ahead, soonest first.</param>
/// <param name="TopExpenses">The 5 largest spendings of the month, with the decrypted description.</param>
public sealed record FinanceOverview(
    DateTimeOffset? LastSuccessAt,
    string? AsOfDay,
    decimal? TotalBalance,
    decimal? Invested,
    decimal? CardDebt,
    decimal? NetWorth,
    IReadOnlyList<DailyPoint<decimal>> NetWorthSeries,
    SpendingComparison MonthSpending,
    IReadOnlyList<CategorySpending> SpendingByCategory,
    IReadOnlyList<UpcomingBill> UpcomingBills,
    IReadOnlyList<TopExpense> TopExpenses);

/// <summary>Spending from day 1 of this month to today against day 1 to the same day of the previous month.</summary>
/// <param name="Current">Spending in the current period.</param>
/// <param name="Previous">Spending in the equivalent period of the previous month.</param>
public sealed record SpendingComparison(decimal Current, decimal Previous);

/// <summary>Spending of one category in both periods.</summary>
/// <param name="Category">The category, or <c>null</c> for spending without a category.</param>
/// <param name="Current">Current period.</param>
/// <param name="Previous">Equivalent period of the previous month.</param>
public sealed record CategorySpending(string? Category, decimal Current, decimal Previous);

/// <summary>An unpaid bill due soon.</summary>
/// <param name="ProviderId">The provider's bill id.</param>
/// <param name="Institution">Institution of the card account.</param>
/// <param name="AccountName">Name of the card account.</param>
/// <param name="DueDate">Due date, <c>yyyy-MM-dd</c>.</param>
/// <param name="ClosingDate">Closing date, <c>yyyy-MM-dd</c>, when known.</param>
/// <param name="Total">Bill total.</param>
/// <param name="MinimumPayment">Minimum payment, when known.</param>
public sealed record UpcomingBill(
    string ProviderId,
    string? Institution,
    string? AccountName,
    string DueDate,
    string? ClosingDate,
    decimal Total,
    decimal? MinimumPayment);

/// <summary>One of the biggest spendings of the month.</summary>
/// <param name="Date">Transaction day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Amount">Positive amount.</param>
/// <param name="Description">Decrypted description. Never log it.</param>
/// <param name="Merchant">Decrypted merchant name, when there is one. Never log it.</param>
/// <param name="Category">Category, when known.</param>
public sealed record TopExpense(string Date, decimal Amount, string Description, string? Merchant, string? Category);

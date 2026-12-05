using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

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
/// <remarks>
/// "Spending" is money that really left the owner: card purchases and bank debits, without the bills paid from the bank
/// (the purchases are already on the card) and without transfers between the owner's own accounts. A card refund does not
/// lower it. See <see cref="FinanceCategories"/>. Anything added after <see cref="TopExpenses"/> is an optional property:
/// code that builds the record positionally keeps compiling and reads an empty value.
/// </remarks>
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
    IReadOnlyList<TopExpense> TopExpenses)
{
    /// <summary>
    /// One entry per credit card, by institution and name: the debt, the available limit, the bill still being built and the
    /// next closed bill waiting for payment. Empty when there is no card.
    /// </summary>
    public IReadOnlyList<CardOverview> Cards { get; init; } = [];
}

/// <summary>Spending from day 1 of this month to today against day 1 to the same day of the previous month.</summary>
/// <param name="Current">Spending in the current period.</param>
/// <param name="Previous">Spending in the equivalent period of the previous month.</param>
public sealed record SpendingComparison(decimal Current, decimal Previous);

/// <summary>Spending of one category in both periods.</summary>
/// <param name="Category">The provider's category (Pluggy, in English), or <c>null</c> for spending without a category.</param>
/// <param name="Current">Current period.</param>
/// <param name="Previous">Equivalent period of the previous month.</param>
public sealed record CategorySpending(string? Category, decimal Current, decimal Previous)
{
    /// <summary>What the screen shows: the Portuguese name of <see cref="Category"/>, or "Sem categoria" when it is missing.</summary>
    public string Label => FinanceCategories.Label(Category);
}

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
/// <param name="Category">The provider's category (Pluggy, in English), when known.</param>
public sealed record TopExpense(string Date, decimal Amount, string Description, string? Merchant, string? Category)
{
    /// <summary>What the screen shows: the Portuguese name of <see cref="Category"/>, or "Sem categoria" when it is missing.</summary>
    public string CategoryLabel => FinanceCategories.Label(Category);
}

/// <summary>
/// One credit card. The bill still being built and the next closed bill are separate: the first is an estimate from the last
/// closed bill's cycle, the second is the bank's own figure.
/// </summary>
/// <param name="AccountId">The provider's account id.</param>
/// <param name="Institution">Institution name.</param>
/// <param name="Name">Card name.</param>
/// <param name="CreditLimit">The card limit, when the bank reports it.</param>
/// <param name="AvailableCredit">The limit still available, when the bank reports it.</param>
/// <param name="Debt">What is owed on the card now (the account balance), as read at the last collection.</param>
/// <param name="OpenBill">The bill being built, or <c>null</c> when no closed bill is known to base the cycle on.</param>
/// <param name="NextBill">The next closed bill not yet paid (the earliest due date), or <c>null</c> when there is none.</param>
public sealed record CardOverview(
    string AccountId,
    string? Institution,
    string? Name,
    decimal? CreditLimit,
    decimal? AvailableCredit,
    decimal Debt,
    OpenCardBill? OpenBill,
    UpcomingBill? NextBill);

/// <summary>
/// The bill after the last closed one, estimated by the cycle: it starts the day after the last known closing and closes a
/// month after it. Pluggy only delivers closed bills, so every date here is an estimate and the total is partial: it grows
/// until the bank closes the bill. If <see cref="EstimatedClosingDate"/> is already in the past, the bank has probably closed
/// it and the real bill arrives with the next collection.
/// </summary>
/// <param name="CycleStart">First day of the cycle, <c>yyyy-MM-dd</c>.</param>
/// <param name="EstimatedClosingDate">Estimated closing date, <c>yyyy-MM-dd</c>.</param>
/// <param name="EstimatedDueDate">Estimated due date, <c>yyyy-MM-dd</c>: a month after the last bill's.</param>
/// <param name="Total">Purchases of the cycle so far minus refunds, without bill payments. Can be zero.</param>
/// <param name="PurchaseCount">How many transactions (purchases and refunds) the total adds up.</param>
public sealed record OpenCardBill(string CycleStart, string EstimatedClosingDate, string EstimatedDueDate, decimal Total, int PurchaseCount);

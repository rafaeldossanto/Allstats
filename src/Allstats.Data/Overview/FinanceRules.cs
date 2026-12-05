using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;

namespace Allstats.Data.Overview;

/// <summary>
/// What counts as spending. Money out of a credit card or a bank account is spending, except:
/// <list type="bullet">
/// <item>paying a card bill from a bank account (<c>Credit card payment</c> on a non-card account): the purchases are already
/// counted on the card (the Wallet's rule, <c>BankingAggregates.spendingByCategory</c>);</item>
/// <item>a transfer between the owner's own accounts (<c>Same person transfer</c>), on either side: the money stayed with the
/// owner. The Wallet only labels this category ("Entre minhas contas") and counts it; Allstats leaves it out.</item>
/// </list>
/// A refund on the card is money in and does not lower spending (the Wallet's spending queries only add outflows); it does
/// lower the open bill (<see cref="CardBillCycles"/>). Pending transactions count.
/// </summary>
internal static class SpendingRules
{
    /// <summary>Whether a stored transaction of an account of <paramref name="accountKind"/> is spending.</summary>
    public static bool CountsAsSpending(FinanceTransactionDocument transaction, FinanceAccountKind accountKind)
    {
        if (transaction.Direction != FinanceTransactionDirection.Out || FinanceCategories.IsOwnTransfer(transaction.Category))
        {
            return false;
        }

        return accountKind == FinanceAccountKind.CreditCard || !FinanceCategories.IsCardPayment(transaction.Category);
    }
}

/// <summary>
/// The cycle of a credit card and its open bill, translated from the Wallet's <c>BillCycles</c> and
/// <c>BankingReadService.openBillDueIn</c>. Pluggy only delivers closed bills, so the bill being built is estimated from the
/// last closed one:
/// <list type="bullet">
/// <item>closing: the bank's closing date, or seven days before the due date when it sent none;</item>
/// <item>the open cycle starts the day after the last known closing and closes one calendar month after it (a month that is
/// shorter ends on its last day: the 31st becomes the 28th); the due date is a month after the last bill's;</item>
/// <item>the open total is the purchases of the cycle minus refunds, without bill payments (<c>Credit card payment</c>:
/// paying the previous bill shows on the card but is not something the open bill charges);</item>
/// <item>closing dates are not moved off weekends: banks keep the day, and the Wallet does not shift it;</item>
/// <item>a bill whose status is <see cref="FinanceBillStatus.Open"/> is not a closed bill and is not used as the base.</item>
/// </list>
/// Deviation from the Wallet: a cycle with no purchases yet is an open bill of zero, not "nothing". The Wallet's link between a
/// transaction and its bill (<c>creditCardMetadata.billId</c>) is not stored, so purchases are assigned by date only.
/// </summary>
internal static class CardBillCycles
{
    /// <summary>Without a closing date from the bank, brazilian cards usually close about a week before the due date.</summary>
    public const int DefaultDaysFromClosingToDue = 7;

    /// <summary>The closing date of a closed bill.</summary>
    public static DateOnly ClosingOf(FinanceBillDocument bill) =>
        string.IsNullOrEmpty(bill.ClosingDate) ? DayKey.Parse(bill.DueDate).AddDays(-DefaultDaysFromClosingToDue) : DayKey.Parse(bill.ClosingDate);

    /// <summary>The cycle after the last closed bill of a card, or <c>null</c> when the card has no closed bill to base it on.</summary>
    public static OpenCycle? OpenCycleAfter(IEnumerable<FinanceBillDocument> cardBills)
    {
        FinanceBillDocument? last = cardBills
            .Where(b => b.Status != FinanceBillStatus.Open)
            .OrderBy(b => b.DueDate, StringComparer.Ordinal)
            .LastOrDefault();
        if (last is null)
        {
            return null;
        }

        DateOnly lastClosing = ClosingOf(last);
        return new OpenCycle(lastClosing.AddDays(1), lastClosing.AddMonths(1), DayKey.Parse(last.DueDate).AddMonths(1));
    }

    /// <summary>The open bill of a cycle from the card's transactions (any other date or account is ignored).</summary>
    public static OpenCardBill BuildOpenBill(OpenCycle cycle, IEnumerable<FinanceTransactionDocument> cardTransactions)
    {
        string from = DayKey.ToText(cycle.Start);
        string to = DayKey.ToText(cycle.Closing);
        decimal total = 0m;
        int count = 0;
        foreach (FinanceTransactionDocument transaction in cardTransactions)
        {
            if (string.CompareOrdinal(transaction.Date, from) < 0
                || string.CompareOrdinal(transaction.Date, to) > 0
                || FinanceCategories.IsCardPayment(transaction.Category))
            {
                continue;
            }

            total += transaction.Direction == FinanceTransactionDirection.In ? -transaction.Amount : transaction.Amount;
            count++;
        }

        return new OpenCardBill(from, to, DayKey.ToText(cycle.Due), total, count);
    }

    /// <summary>The next closed bill still to be paid: the earliest due date among the closed and overdue ones.</summary>
    public static FinanceBillDocument? NextUnpaid(IEnumerable<FinanceBillDocument> cardBills) => cardBills
        .Where(b => b.Status is FinanceBillStatus.Closed or FinanceBillStatus.Overdue)
        .OrderBy(b => b.DueDate, StringComparer.Ordinal)
        .FirstOrDefault();
}

/// <summary>The open cycle of a card: first day, estimated closing day and estimated due date.</summary>
/// <param name="Start">First day of the cycle.</param>
/// <param name="Closing">Estimated closing day.</param>
/// <param name="Due">Estimated due date.</param>
internal readonly record struct OpenCycle(DateOnly Start, DateOnly Closing, DateOnly Due);

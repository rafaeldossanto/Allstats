using Allstats.Data.Documents;

namespace Allstats.Sources.Finance;

/// <summary>The rules of the daily picture stored in <c>finance_daily</c>.</summary>
internal static class FinanceSnapshot
{
    /// <summary>
    /// <list type="bullet">
    /// <item>total balance: checking and savings accounts;</item>
    /// <item>invested: the sum of the investments;</item>
    /// <item>card debt: the balances of the credit cards (what is owed);</item>
    /// <item>net worth: total balance + invested - card debt.</item>
    /// </list>
    /// Accounts of any other kind do not count.
    /// </summary>
    public static FinanceDailyDocument Compute(
        string day,
        IEnumerable<FinanceAccountDocument> accounts,
        IEnumerable<FinanceInvestmentDocument> investments)
    {
        decimal balance = 0m;
        decimal debt = 0m;
        foreach (FinanceAccountDocument account in accounts)
        {
            switch (account.Kind)
            {
                case FinanceAccountKind.Checking:
                case FinanceAccountKind.Savings:
                    balance += account.Balance;
                    break;
                case FinanceAccountKind.CreditCard:
                    debt += account.Balance;
                    break;
            }
        }

        decimal invested = investments.Sum(i => i.Balance);
        return new FinanceDailyDocument
        {
            Day = day,
            TotalBalance = balance,
            Invested = invested,
            CardDebt = debt,
            NetWorth = balance + invested - debt,
        };
    }
}

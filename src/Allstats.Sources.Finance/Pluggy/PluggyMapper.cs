using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Sources.Finance.Pluggy;

/// <summary>How Allstats reads an item's status.</summary>
internal enum PluggyItemState
{
    /// <summary>Last sync finished; data is ready to read.</summary>
    Ready,

    /// <summary>Pluggy is collecting data right now; what it has is readable and nothing is wrong.</summary>
    Updating,

    /// <summary>The user has to act: log in again, approve at the bank, renew the consent.</summary>
    NeedsUserAction,

    /// <summary>The last sync failed on Pluggy's side, or the item is outdated.</summary>
    Failed,
}

/// <summary>
/// Pluggy JSON to Allstats documents. Two decisions live here and nowhere else: the sign convention and how a Pluggy
/// timestamp becomes a calendar date (<see cref="PluggyDates"/>). Translated from the Wallet's <c>PluggyMapper</c>.
/// Amounts are rounded to the cent, half to even, like the Wallet's <c>Money</c>.
/// </summary>
internal static class PluggyMapper
{
    private const string DefaultCurrency = "BRL";

    /// <summary>The Wallet's reading of Pluggy's item status.</summary>
    public static PluggyItemState ToItemState(string? status) => status switch
    {
        "UPDATED" => PluggyItemState.Ready,
        "UPDATING" or "MERGING" => PluggyItemState.Updating,
        "WAITING_USER_INPUT" or "WAITING_USER_ACTION" or "LOGIN_ERROR" => PluggyItemState.NeedsUserAction,
        _ => PluggyItemState.Failed,
    };

    /// <summary>
    /// The institution name: the real bank behind a Meu Pluggy item when the accounts reveal it, otherwise the connector's
    /// name.
    /// </summary>
    public static string InstitutionOf(PluggyItem item, IReadOnlyList<PluggyAccount> accounts)
    {
        string? bank = item.Connector?.Id == MeuPluggyInstitutions.ConnectorId ? MeuPluggyInstitutions.Resolve(accounts) : null;
        return bank ?? item.Connector?.Name ?? "";
    }

    /// <summary>Maps an account; <c>null</c> when it has no id.</summary>
    public static FinanceAccountDocument? ToAccount(PluggyAccount account, string itemId, string institution, DateTimeOffset readAt)
    {
        if (string.IsNullOrEmpty(account.Id))
        {
            return null;
        }

        FinanceAccountKind kind = ToAccountKind(account.Type, account.Subtype);
        PluggyCreditData? credit = kind == FinanceAccountKind.CreditCard ? account.CreditData : null;
        return new FinanceAccountDocument
        {
            ProviderId = account.Id,
            ItemId = itemId,
            Institution = institution,
            Name = account.Name ?? account.MarketingName ?? "",
            Kind = kind,
            Currency = account.CurrencyCode ?? DefaultCurrency,
            Balance = Round(account.Balance ?? 0m),
            CreditLimit = RoundOrNull(credit?.CreditLimit),
            AvailableCredit = RoundOrNull(credit?.AvailableCreditLimit),
            UpdatedAt = readAt,
        };
    }

    /// <summary>A credit card is <c>CREDIT</c> or <c>CREDIT_CARD</c>; for the rest the subtype decides.</summary>
    public static FinanceAccountKind ToAccountKind(string? type, string? subtype)
    {
        if (type == "CREDIT" || subtype == "CREDIT_CARD")
        {
            return FinanceAccountKind.CreditCard;
        }

        return subtype switch
        {
            "CHECKING_ACCOUNT" => FinanceAccountKind.Checking,
            "SAVINGS_ACCOUNT" => FinanceAccountKind.Savings,
            _ => FinanceAccountKind.Other,
        };
    }

    /// <summary>
    /// Maps a transaction: the amount is always positive and the direction carries the sign. <c>null</c> when it has no id or
    /// no date, because it could not be stored.
    /// </summary>
    public static FinanceTransactionData? ToTransaction(PluggyTransaction transaction, string accountId, FinanceAccountKind accountKind)
    {
        DateOnly? date = PluggyDates.ToLocalDate(transaction.Date);
        if (string.IsNullOrEmpty(transaction.Id) || date is null)
        {
            return null;
        }

        decimal amount = transaction.Amount ?? 0m;
        string? merchant = transaction.Merchant?.Name ?? transaction.Merchant?.BusinessName;
        return new FinanceTransactionData
        {
            ProviderId = transaction.Id,
            AccountId = accountId,
            Date = Allstats.Core.Collection.DayKey.ToText(date.Value),
            Amount = Math.Abs(Round(amount)),
            Direction = ToDirection(transaction.Type, amount, accountKind),
            Description = transaction.Description ?? "",
            Merchant = string.IsNullOrWhiteSpace(merchant) ? null : merchant,
            Category = transaction.Category,
            Status = transaction.Status == "PENDING" ? FinanceTransactionStatus.Pending : FinanceTransactionStatus.Posted,
        };
    }

    /// <summary>
    /// Checking and savings: <c>type</c> is reliable (DEBIT out, CREDIT in). Credit cards: a positive amount is a new charge
    /// and a negative one is a payment or refund, so the sign decides (the opposite of the checking convention).
    /// </summary>
    public static FinanceTransactionDirection ToDirection(string? type, decimal amount, FinanceAccountKind accountKind)
    {
        if (accountKind == FinanceAccountKind.CreditCard)
        {
            return amount < 0 ? FinanceTransactionDirection.In : FinanceTransactionDirection.Out;
        }

        return type switch
        {
            "CREDIT" => FinanceTransactionDirection.In,
            "DEBIT" => FinanceTransactionDirection.Out,
            _ => amount < 0 ? FinanceTransactionDirection.Out : FinanceTransactionDirection.In,
        };
    }

    /// <summary>
    /// Maps a card bill; <c>null</c> when it has no id or no due date. Pluggy tells nothing about payment, so a bill whose due
    /// date has not passed is <see cref="FinanceBillStatus.Closed"/> (waiting for payment) and an older one is
    /// <see cref="FinanceBillStatus.Paid"/>: the card's balance shows what is really owed.
    /// </summary>
    public static FinanceBillDocument? ToBill(PluggyBill bill, string accountId, DateOnly today)
    {
        DateOnly? due = PluggyDates.ToLocalDate(bill.DueDate);
        if (string.IsNullOrEmpty(bill.Id) || due is null)
        {
            return null;
        }

        DateOnly? closing = PluggyDates.ToLocalDate(bill.BillClosingDate);
        return new FinanceBillDocument
        {
            ProviderId = bill.Id,
            AccountId = accountId,
            DueDate = Allstats.Core.Collection.DayKey.ToText(due.Value),
            ClosingDate = closing is null ? null : Allstats.Core.Collection.DayKey.ToText(closing.Value),
            Total = Round(bill.TotalAmount ?? 0m),
            MinimumPayment = RoundOrNull(bill.MinimumPaymentAmount),
            Status = due.Value >= today ? FinanceBillStatus.Closed : FinanceBillStatus.Paid,
        };
    }

    /// <summary>
    /// Maps an investment; <c>null</c> when it has no id. A fully withdrawn position keeps its row with a zero balance, so it
    /// stops counting instead of carrying its old value forward (the Wallet closes it).
    /// </summary>
    public static FinanceInvestmentDocument? ToInvestment(PluggyInvestment investment, string itemId)
    {
        if (string.IsNullOrEmpty(investment.Id))
        {
            return null;
        }

        bool withdrawn = investment.Status == "TOTAL_WITHDRAWAL";
        return new FinanceInvestmentDocument
        {
            ProviderId = investment.Id,
            ItemId = itemId,
            Name = investment.Name ?? "",
            Type = ToInvestmentKind(investment.Type, investment.Subtype),
            Balance = withdrawn ? 0m : Round(investment.Balance ?? 0m),
        };
    }

    /// <summary>The Wallet's investment kinds, as text: <c>Treasury</c>, <c>Retirement</c>, <c>FixedIncome</c>, <c>Fund</c>, <c>Equity</c> or <c>Other</c>.</summary>
    public static string ToInvestmentKind(string? type, string? subtype)
    {
        if (subtype == "TREASURY")
        {
            return "Treasury";
        }

        if (subtype == "RETIREMENT")
        {
            return "Retirement";
        }

        return type switch
        {
            "FIXED_INCOME" => "FixedIncome",
            "MUTUAL_FUND" => "Fund",
            "EQUITY" or "ETF" => "Equity",
            _ => "Other",
        };
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven);

    private static decimal? RoundOrNull(decimal? value) => value is null ? null : Round(value.Value);
}

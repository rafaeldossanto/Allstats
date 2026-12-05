namespace Allstats.Data.Documents;

/// <summary>The kind of a finance account.</summary>
public enum FinanceAccountKind
{
    /// <summary>Checking account.</summary>
    Checking,

    /// <summary>Savings account.</summary>
    Savings,

    /// <summary>Credit card. Its <see cref="FinanceAccountDocument.Balance"/> is the amount owed.</summary>
    CreditCard,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>An account (<c>finance_accounts</c>). Unique key: <see cref="ProviderId"/>.</summary>
public sealed record FinanceAccountDocument
{
    /// <summary>The provider's account id.</summary>
    public string ProviderId { get; init; } = "";

    /// <summary>The Pluggy Item the account belongs to.</summary>
    public string ItemId { get; init; } = "";

    /// <summary>Institution name.</summary>
    public string Institution { get; init; } = "";

    /// <summary>Account name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Account kind.</summary>
    public FinanceAccountKind Kind { get; init; }

    /// <summary>ISO currency code, for example <c>BRL</c>.</summary>
    public string Currency { get; init; } = "BRL";

    /// <summary>Balance. For a credit card, the amount currently owed.</summary>
    public decimal Balance { get; init; }

    /// <summary>Credit card limit.</summary>
    public decimal? CreditLimit { get; init; }

    /// <summary>Credit card limit still available.</summary>
    public decimal? AvailableCredit { get; init; }

    /// <summary>When the provider data was read (UTC).</summary>
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Direction of a transaction. The amount is always positive.</summary>
public enum FinanceTransactionDirection
{
    /// <summary>Money in.</summary>
    In,

    /// <summary>Money out (spending).</summary>
    Out,
}

/// <summary>Whether a transaction settled.</summary>
public enum FinanceTransactionStatus
{
    /// <summary>Settled.</summary>
    Posted,

    /// <summary>Not settled yet.</summary>
    Pending,
}

/// <summary>
/// A transaction as stored (<c>finance_transactions</c>). Unique key: <see cref="ProviderId"/>. The description and
/// merchant are encrypted; repositories take and return <see cref="Repositories.FinanceTransactionData"/> with plain text.
/// </summary>
public sealed record FinanceTransactionDocument
{
    /// <summary>The provider's transaction id.</summary>
    public string ProviderId { get; init; } = "";

    /// <summary>The provider's account id.</summary>
    public string AccountId { get; init; } = "";

    /// <summary>Transaction day, <c>yyyy-MM-dd</c>.</summary>
    public string Date { get; init; } = "";

    /// <summary>Always positive; the sign is in <see cref="Direction"/>.</summary>
    public decimal Amount { get; init; }

    /// <summary>In or out.</summary>
    public FinanceTransactionDirection Direction { get; init; }

    /// <summary>Description, encrypted (<c>v1:...</c>).</summary>
    public string DescriptionCipher { get; init; } = "";

    /// <summary>Merchant name, encrypted (<c>v1:...</c>).</summary>
    public string? MerchantCipher { get; init; }

    /// <summary>Category.</summary>
    public string? Category { get; init; }

    /// <summary>Settled or pending.</summary>
    public FinanceTransactionStatus Status { get; init; }
}

/// <summary>Whether a card bill still needs payment.</summary>
public enum FinanceBillStatus
{
    /// <summary>The cycle is still open.</summary>
    Open,

    /// <summary>Closed and waiting for payment.</summary>
    Closed,

    /// <summary>Paid.</summary>
    Paid,

    /// <summary>Past the due date and unpaid.</summary>
    Overdue,
}

/// <summary>A credit card bill (<c>finance_bills</c>). Unique key: <see cref="ProviderId"/>.</summary>
public sealed record FinanceBillDocument
{
    /// <summary>The provider's bill id.</summary>
    public string ProviderId { get; init; } = "";

    /// <summary>The provider's account id (the card).</summary>
    public string AccountId { get; init; } = "";

    /// <summary>Due date, <c>yyyy-MM-dd</c>.</summary>
    public string DueDate { get; init; } = "";

    /// <summary>Closing date, <c>yyyy-MM-dd</c>.</summary>
    public string? ClosingDate { get; init; }

    /// <summary>Bill total.</summary>
    public decimal Total { get; init; }

    /// <summary>Minimum payment.</summary>
    public decimal? MinimumPayment { get; init; }

    /// <summary>Payment status.</summary>
    public FinanceBillStatus Status { get; init; }
}

/// <summary>An investment (<c>finance_investments</c>). Unique key: <see cref="ProviderId"/>.</summary>
public sealed record FinanceInvestmentDocument
{
    /// <summary>The provider's investment id.</summary>
    public string ProviderId { get; init; } = "";

    /// <summary>The Pluggy Item it belongs to.</summary>
    public string ItemId { get; init; } = "";

    /// <summary>Name.</summary>
    public string Name { get; init; } = "";

    /// <summary>The provider's type (free text).</summary>
    public string? Type { get; init; }

    /// <summary>Current balance.</summary>
    public decimal Balance { get; init; }
}

/// <summary>
/// A daily snapshot (<c>finance_daily</c>), needed because Open Finance returns no past balance. Unique key: <see cref="Day"/>.
/// </summary>
public sealed record FinanceDailyDocument
{
    /// <summary>The local day, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = "";

    /// <summary>Sum of the balances of non-card accounts.</summary>
    public decimal TotalBalance { get; init; }

    /// <summary>Total invested.</summary>
    public decimal Invested { get; init; }

    /// <summary>Amount owed on credit cards.</summary>
    public decimal CardDebt { get; init; }

    /// <summary>Total balance plus invested minus card debt.</summary>
    public decimal NetWorth { get; init; }
}

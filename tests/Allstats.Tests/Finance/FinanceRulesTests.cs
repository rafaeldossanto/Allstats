using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Overview;

namespace Allstats.Tests.Finance;

public class FinanceCategoriesTests
{
    [Theory]
    [InlineData("Groceries", "Mercado")]
    [InlineData("groceries", "Mercado")]
    [InlineData("  Eating out ", "Restaurantes")]
    [InlineData("Same person transfer", "Entre minhas contas")]
    [InlineData("Credit card payment", "Pagamento de cartão")]
    [InlineData("Salary", "Salário")]
    [InlineData("Tax on financial operations", "IOF")]
    [InlineData("Other", "Outros")]
    public void Translates_the_pluggy_category(string category, string expected) =>
        Assert.Equal(expected, FinanceCategories.Label(category));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("UNCATEGORIZED")]
    [InlineData("uncategorized")]
    public void A_missing_category_is_sem_categoria(string? category) =>
        Assert.Equal("Sem categoria", FinanceCategories.Label(category));

    [Fact]
    public void An_unknown_category_is_shown_as_it_came()
    {
        Assert.Equal("Alimentação", FinanceCategories.Label("Alimentação"));
        Assert.Equal("Something New", FinanceCategories.Label(" Something New "));
    }

    [Fact]
    public void The_overview_records_label_themselves_without_changing_their_equality()
    {
        Assert.Equal("Mercado", new CategorySpending("Groceries", 1m, 2m).Label);
        Assert.Equal("Sem categoria", new CategorySpending(null, 1m, 2m).Label);
        Assert.Equal("Restaurantes", new TopExpense("2026-03-01", 1m, "X", null, "Eating out").CategoryLabel);
        Assert.Equal(new CategorySpending("Groceries", 1m, 2m), new CategorySpending("Groceries", 1m, 2m));
    }

    [Theory]
    [InlineData("Credit card payment", true)]
    [InlineData("credit card payment", true)]
    [InlineData(" Credit Card Payment ", true)]
    [InlineData("Credit card fees", false)]
    [InlineData(null, false)]
    public void Recognizes_a_card_bill_payment(string? category, bool expected) =>
        Assert.Equal(expected, FinanceCategories.IsCardPayment(category));

    [Theory]
    [InlineData("Same person transfer", true)]
    [InlineData("SAME PERSON TRANSFER", true)]
    [InlineData("Transfer - PIX", false)]
    [InlineData("Transfers", false)]
    [InlineData(null, false)]
    public void Recognizes_a_transfer_between_own_accounts(string? category, bool expected) =>
        Assert.Equal(expected, FinanceCategories.IsOwnTransfer(category));
}

public class SpendingRulesTests
{
    private static FinanceTransactionDocument Tx(FinanceTransactionDirection direction, string? category) => new()
    {
        ProviderId = "t",
        AccountId = "a",
        Date = "2026-03-10",
        Amount = 10m,
        Direction = direction,
        Category = category,
    };

    [Theory]
    [InlineData(FinanceAccountKind.Checking, "Groceries", true)]
    [InlineData(FinanceAccountKind.Checking, null, true)]
    [InlineData(FinanceAccountKind.Savings, "Rent", true)]
    [InlineData(FinanceAccountKind.CreditCard, "Shopping", true)]
    [InlineData(FinanceAccountKind.Other, "Shopping", true)]
    // Paying the bill from the account: the purchases are already on the card.
    [InlineData(FinanceAccountKind.Checking, "Credit card payment", false)]
    [InlineData(FinanceAccountKind.Savings, "credit card payment", false)]
    // Between the owner's own accounts, on either kind of account.
    [InlineData(FinanceAccountKind.Checking, "Same person transfer", false)]
    [InlineData(FinanceAccountKind.Savings, "Same person transfer", false)]
    [InlineData(FinanceAccountKind.CreditCard, "Same person transfer", false)]
    // A transfer to someone else is spending.
    [InlineData(FinanceAccountKind.Checking, "Transfer - PIX", true)]
    [InlineData(FinanceAccountKind.Checking, "Transfers", true)]
    // On the card the category alone does not hide an outflow (the Wallet only filters bank accounts).
    [InlineData(FinanceAccountKind.CreditCard, "Credit card payment", true)]
    public void Money_out_counts_unless_it_is_a_bill_payment_or_an_own_transfer(FinanceAccountKind kind, string? category, bool expected) =>
        Assert.Equal(expected, SpendingRules.CountsAsSpending(Tx(FinanceTransactionDirection.Out, category), kind));

    [Theory]
    [InlineData(FinanceAccountKind.Checking)]
    [InlineData(FinanceAccountKind.CreditCard)]
    public void Money_in_is_never_spending_so_a_refund_does_not_lower_it(FinanceAccountKind kind)
    {
        Assert.False(SpendingRules.CountsAsSpending(Tx(FinanceTransactionDirection.In, "Shopping"), kind));
        Assert.False(SpendingRules.CountsAsSpending(Tx(FinanceTransactionDirection.In, null), kind));
    }
}

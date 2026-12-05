using System.Text.Json;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Finance.Pluggy;

namespace Allstats.Sources.Finance.Tests;

public sealed class PluggyMapperTests
{
    private static PluggyTransaction Transaction(string? type, decimal amount, DateTimeOffset? date = null, string status = "POSTED") =>
        new("tx-1", "acc-1", date ?? new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero), "Compra Exemplo", type, amount, "Shopping", status, null);

    // ---- sign convention ----

    [Theory]
    [InlineData("DEBIT", -50.00, FinanceTransactionDirection.Out)]
    [InlineData("DEBIT", 50.00, FinanceTransactionDirection.Out)]
    [InlineData("CREDIT", 3000.00, FinanceTransactionDirection.In)]
    [InlineData("CREDIT", -3000.00, FinanceTransactionDirection.In)]
    [InlineData(null, -10.00, FinanceTransactionDirection.Out)]
    [InlineData(null, 10.00, FinanceTransactionDirection.In)]
    [InlineData("OTHER", -10.00, FinanceTransactionDirection.Out)]
    public void A_checking_or_savings_transaction_follows_its_type_then_the_sign(string? type, double amount, FinanceTransactionDirection expected)
    {
        foreach (FinanceAccountKind kind in new[] { FinanceAccountKind.Checking, FinanceAccountKind.Savings })
        {
            FinanceTransactionData data = PluggyMapper.ToTransaction(Transaction(type, (decimal)amount), "acc-1", kind)!;

            Assert.Equal(expected, data.Direction);
            Assert.Equal(Math.Abs((decimal)amount), data.Amount);
        }
    }

    [Theory]
    [InlineData("DEBIT", 120.40, FinanceTransactionDirection.Out)]
    [InlineData("CREDIT", -300.00, FinanceTransactionDirection.In)]
    [InlineData("DEBIT", -15.00, FinanceTransactionDirection.In)] // a refund: the sign decides, not the type
    [InlineData("CREDIT", 15.00, FinanceTransactionDirection.Out)]
    [InlineData(null, 0.00, FinanceTransactionDirection.Out)]
    public void On_a_credit_card_a_positive_amount_is_a_charge_and_a_negative_one_a_payment_or_refund(string? type, double amount, FinanceTransactionDirection expected)
    {
        FinanceTransactionData data = PluggyMapper.ToTransaction(Transaction(type, (decimal)amount), "acc-1", FinanceAccountKind.CreditCard)!;

        Assert.Equal(expected, data.Direction);
        Assert.Equal(Math.Abs((decimal)amount), data.Amount);
    }

    [Fact]
    public void Maps_the_text_status_and_category_and_prefers_the_merchant_name()
    {
        PluggyTransaction pending = Transaction("DEBIT", -1m, status: "PENDING") with { Merchant = new PluggyMerchant(null, "Razão Exemplo SA") };
        PluggyTransaction posted = Transaction("DEBIT", -1m) with { Merchant = new PluggyMerchant("Loja Exemplo", "Razão Exemplo SA") };

        FinanceTransactionData a = PluggyMapper.ToTransaction(pending, "acc-1", FinanceAccountKind.Checking)!;
        FinanceTransactionData b = PluggyMapper.ToTransaction(posted, "acc-1", FinanceAccountKind.Checking)!;

        Assert.Equal(FinanceTransactionStatus.Pending, a.Status);
        Assert.Equal(FinanceTransactionStatus.Posted, b.Status);
        Assert.Equal("Razão Exemplo SA", a.Merchant);
        Assert.Equal("Loja Exemplo", b.Merchant);
        Assert.Equal("Compra Exemplo", b.Description);
        Assert.Equal("Shopping", b.Category);
        Assert.Equal("acc-1", b.AccountId);
    }

    [Fact]
    public void A_transaction_without_id_or_date_is_dropped_and_a_missing_description_is_empty()
    {
        Assert.Null(PluggyMapper.ToTransaction(Transaction("DEBIT", -1m) with { Id = null }, "acc-1", FinanceAccountKind.Checking));
        Assert.Null(PluggyMapper.ToTransaction(Transaction("DEBIT", -1m) with { Date = null }, "acc-1", FinanceAccountKind.Checking));
        Assert.Equal("", PluggyMapper.ToTransaction(Transaction("DEBIT", -1m) with { Description = null }, "acc-1", FinanceAccountKind.Checking)!.Description);
    }

    // ---- money ----

    [Theory]
    [InlineData("10.005", "10.00")] // half to even, like the Wallet's Money
    [InlineData("10.015", "10.02")]
    [InlineData("10.016", "10.02")]
    [InlineData("-10.005", "10.00")]
    public void Amounts_are_rounded_to_the_cent_half_to_even(string input, string expected)
    {
        FinanceTransactionData data = PluggyMapper.ToTransaction(Transaction("DEBIT", decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture)), "acc-1", FinanceAccountKind.Checking)!;

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), data.Amount);
    }

    [Fact]
    public void Money_is_read_from_the_exact_digits_of_the_json_with_no_binary_float_in_between()
    {
        PluggyAccount account = JsonSerializer.Deserialize<PluggyAccount>("""{"id":"a","balance":1234567890123.45}""", PluggyJson.Options)!;

        Assert.Equal(1234567890123.45m, account.Balance);
    }

    // ---- dates ----

    public static TheoryData<string, string> Dates => new()
    {
        // An exact 00:00 UTC is a calendar date and keeps its day.
        { "2026-12-01T00:00:00.000Z", "2026-12-01" },
        { "2026-01-01T00:00:00Z", "2026-01-01" },
        // Anything else is a real moment, read in Brazil (UTC-3): an evening purchase stays on its day...
        { "2026-12-01T01:00:00.000Z", "2026-11-30" }, // month turn
        { "2026-03-01T02:59:59Z", "2026-02-28" },
        { "2026-03-01T03:00:00Z", "2026-03-01" },
        { "2026-01-01T02:30:00Z", "2025-12-31" }, // year turn
        { "2026-12-01T12:00:00Z", "2026-12-01" },
        // An offset is honored.
        { "2026-12-01T22:00:00-03:00", "2026-12-01" },
        // A plain date is that day; a timestamp without offset is UTC.
        { "2026-12-10", "2026-12-10" },
        { "2026-12-10T12:00:00", "2026-12-10" },
        { "2026-12-10T01:00:00", "2026-12-09" },
    };

    [Theory]
    [MemberData(nameof(Dates))]
    public void Reads_pluggy_dates_by_the_wallet_rules(string text, string expected)
    {
        PluggyTransaction transaction = JsonSerializer.Deserialize<PluggyTransaction>($$"""{"id":"tx-1","date":"{{text}}","amount":1}""", PluggyJson.Options)!;

        FinanceTransactionData data = PluggyMapper.ToTransaction(transaction, "acc-1", FinanceAccountKind.Checking)!;

        Assert.Equal(expected, data.Date);
    }

    [Theory]
    [InlineData("""{"date":"31/12/2026"}""")]
    [InlineData("""{"date":"yesterday"}""")]
    public void An_unreadable_date_is_an_error_that_does_not_quote_it(string json)
    {
        JsonException error = Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<PluggyTransaction>(json, PluggyJson.Options));

        Assert.DoesNotContain("2026", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("yesterday", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_or_blank_dates_are_absent()
    {
        PluggyBill bill = JsonSerializer.Deserialize<PluggyBill>("""{"id":"b","dueDate":null,"billClosingDate":null}""", PluggyJson.Options)!;

        Assert.Null(bill.DueDate);
        Assert.Null(PluggyDates.ToLocalDate(null));
    }

    // ---- accounts ----

    [Theory]
    [InlineData("BANK", "CHECKING_ACCOUNT", FinanceAccountKind.Checking)]
    [InlineData("BANK", "SAVINGS_ACCOUNT", FinanceAccountKind.Savings)]
    [InlineData("CREDIT", "CREDIT_CARD", FinanceAccountKind.CreditCard)]
    [InlineData("CREDIT", null, FinanceAccountKind.CreditCard)]
    [InlineData("BANK", "CREDIT_CARD", FinanceAccountKind.CreditCard)]
    [InlineData("BANK", "PAYMENT_ACCOUNT", FinanceAccountKind.Other)]
    [InlineData(null, null, FinanceAccountKind.Other)]
    public void Maps_the_account_kind(string? type, string? subtype, FinanceAccountKind expected) =>
        Assert.Equal(expected, PluggyMapper.ToAccountKind(type, subtype));

    [Fact]
    public void A_card_account_keeps_balance_as_debt_and_its_limits_and_other_accounts_have_none()
    {
        DateTimeOffset readAt = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var credit = new PluggyCreditData(5000m, 4199.75m);
        var card = new PluggyAccount("acc-3", "item-1", "CREDIT", "CREDIT_CARD", null, "Cartão Exemplo", 800.25m, null, credit, null);
        var checking = new PluggyAccount("acc-1", "item-1", "BANK", "CHECKING_ACCOUNT", "Conta Exemplo", null, 10m, "BRL", credit, null);

        FinanceAccountDocument cardDocument = PluggyMapper.ToAccount(card, "item-1", "Banco Exemplo", readAt)!;
        FinanceAccountDocument checkingDocument = PluggyMapper.ToAccount(checking, "item-1", "Banco Exemplo", readAt)!;

        Assert.Equal(800.25m, cardDocument.Balance);
        Assert.Equal(5000m, cardDocument.CreditLimit);
        Assert.Equal(4199.75m, cardDocument.AvailableCredit);
        Assert.Equal("BRL", cardDocument.Currency); // missing currency defaults to BRL
        Assert.Equal("Banco Exemplo", cardDocument.Institution);
        Assert.Equal("item-1", cardDocument.ItemId);
        Assert.Equal(readAt, cardDocument.UpdatedAt);
        Assert.Null(checkingDocument.CreditLimit);
        Assert.Null(checkingDocument.AvailableCredit);
        Assert.Null(PluggyMapper.ToAccount(card with { Id = null }, "item-1", "x", readAt));
    }

    // ---- institution ----

    private static PluggyAccount Bank(string transferNumber, string? name = "Conta Exemplo") =>
        new("acc", "item", "BANK", "CHECKING_ACCOUNT", name, null, 0m, null, null, new PluggyBankData(transferNumber));

    private static PluggyItem Item(int connectorId, string name) =>
        new("item", new PluggyConnector(connectorId, name), "UPDATED", null, null, null);

    [Fact]
    public void A_regular_connector_gives_its_own_name()
    {
        Assert.Equal("Banco Exemplo", PluggyMapper.InstitutionOf(Item(1, "Banco Exemplo"), [Bank("237/0001/1-1")]));
    }

    [Theory]
    [InlineData("237/0001/12345-6", "Bradesco")]
    [InlineData("260/0001/1-1", "Nubank")]
    [InlineData("001/1234/5-6", "Banco do Brasil")] // 001 and 1 are the same bank
    [InlineData("1/1234/5-6", "Banco do Brasil")]
    [InlineData(" 341 /0001/1-1", "Itaú")]
    [InlineData("102/0001/1-1", "XP")]
    public void Meu_pluggy_shows_the_real_bank_from_the_compe_code(string transferNumber, string expected) =>
        Assert.Equal(expected, PluggyMapper.InstitutionOf(Item(MeuPluggyInstitutions.ConnectorId, "MeuPluggy"), [Bank(transferNumber)]));

    [Theory]
    [InlineData("999/0001/1-1")] // not in the table
    [InlineData("237")] // no slash
    [InlineData("12345/0001/1-1")] // too many digits
    [InlineData("abc/0001/1-1")]
    [InlineData("/0001/1-1")]
    public void Meu_pluggy_keeps_the_connector_name_when_the_code_is_unusable(string transferNumber) =>
        Assert.Equal("MeuPluggy", PluggyMapper.InstitutionOf(Item(MeuPluggyInstitutions.ConnectorId, "MeuPluggy"), [Bank(transferNumber)]));

    [Fact]
    public void Meu_pluggy_skips_card_accounts_and_uses_the_first_known_bank()
    {
        var card = new PluggyAccount("c", "item", "CREDIT", "CREDIT_CARD", null, null, 0m, null, null, new PluggyBankData("237/0001/1-1"));

        string name = PluggyMapper.InstitutionOf(Item(MeuPluggyInstitutions.ConnectorId, "MeuPluggy"), [card, Bank("999/1/1"), Bank("260/1/1"), Bank("237/1/1")]);

        Assert.Equal("Nubank", name);
    }

    [Theory]
    [InlineData("Rico Investimentos", "Rico Investimentos")]
    [InlineData("conta rico", "Rico Investimentos")]
    [InlineData("Conta Corrente", "XP")]
    [InlineData("Americo Conta", "XP")] // "rico" inside a word is not Rico
    public void Rico_shares_xps_codes_and_is_told_apart_by_the_account_name(string accountName, string expected) =>
        Assert.Equal(expected, PluggyMapper.InstitutionOf(Item(MeuPluggyInstitutions.ConnectorId, "MeuPluggy"), [Bank("348/0001/1-1", accountName)]));

    // ---- item, bills, investments ----

    [Theory]
    [InlineData("UPDATED", "Ready")]
    [InlineData("UPDATING", "Updating")]
    [InlineData("MERGING", "Updating")]
    [InlineData("WAITING_USER_INPUT", "NeedsUserAction")]
    [InlineData("WAITING_USER_ACTION", "NeedsUserAction")]
    [InlineData("LOGIN_ERROR", "NeedsUserAction")]
    [InlineData("OUTDATED", "Failed")]
    [InlineData("ERROR", "Failed")]
    [InlineData(null, "Failed")]
    public void Maps_the_item_status(string? status, string expected) =>
        Assert.Equal(expected, PluggyMapper.ToItemState(status).ToString());

    [Fact]
    public void A_bill_has_due_closing_total_and_minimum_and_its_status_follows_the_due_date()
    {
        var bill = new PluggyBill("bill-1", new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero), 800.25m, 120.04m);

        FinanceBillDocument upcoming = PluggyMapper.ToBill(bill, "acc-3", new DateOnly(2026, 12, 10))!; // due today: still to pay
        FinanceBillDocument past = PluggyMapper.ToBill(bill, "acc-3", new DateOnly(2026, 12, 11))!;

        Assert.Equal("2026-12-10", upcoming.DueDate);
        Assert.Equal("2026-12-03", upcoming.ClosingDate);
        Assert.Equal(800.25m, upcoming.Total);
        Assert.Equal(120.04m, upcoming.MinimumPayment);
        Assert.Equal("acc-3", upcoming.AccountId);
        Assert.Equal(FinanceBillStatus.Closed, upcoming.Status);
        Assert.Equal(FinanceBillStatus.Paid, past.Status);
    }

    [Fact]
    public void A_bill_without_closing_or_minimum_keeps_them_empty_and_one_without_due_date_is_dropped()
    {
        var bill = new PluggyBill("bill-1", new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), null, null, null);

        FinanceBillDocument document = PluggyMapper.ToBill(bill, "acc-3", new DateOnly(2026, 12, 1))!;

        Assert.Null(document.ClosingDate);
        Assert.Null(document.MinimumPayment);
        Assert.Equal(0m, document.Total);
        Assert.Null(PluggyMapper.ToBill(bill with { DueDate = null }, "acc-3", new DateOnly(2026, 12, 1)));
    }

    [Theory]
    [InlineData("FIXED_INCOME", "CDB", "FixedIncome")]
    [InlineData("FIXED_INCOME", "TREASURY", "Treasury")]
    [InlineData("MUTUAL_FUND", null, "Fund")]
    [InlineData("EQUITY", "STOCK", "Equity")]
    [InlineData("ETF", null, "Equity")]
    [InlineData("SECURITY", "RETIREMENT", "Retirement")]
    [InlineData("COE", null, "Other")]
    [InlineData(null, null, "Other")]
    public void Maps_the_investment_kind(string? type, string? subtype, string expected) =>
        Assert.Equal(expected, PluggyMapper.ToInvestmentKind(type, subtype));

    [Fact]
    public void A_fully_withdrawn_investment_keeps_its_row_with_a_zero_balance()
    {
        var active = new PluggyInvestment("inv-1", "item-1", "FIXED_INCOME", "CDB", "CDB Exemplo", 10000m, "ACTIVE");
        PluggyInvestment withdrawn = active with { Id = "inv-2", Status = "TOTAL_WITHDRAWAL" };

        Assert.Equal(10000m, PluggyMapper.ToInvestment(active, "item-1")!.Balance);
        Assert.Equal(0m, PluggyMapper.ToInvestment(withdrawn, "item-1")!.Balance);
        Assert.Null(PluggyMapper.ToInvestment(active with { Id = null }, "item-1"));
    }
}

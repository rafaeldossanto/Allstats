using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;

namespace Allstats.Data.Tests;

public class FinanceOverviewTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FinanceTransactionData Out(string id, string date, decimal amount, string? category, string description = "COMPRA EXEMPLO", FinanceTransactionStatus status = FinanceTransactionStatus.Posted) => new()
    {
        ProviderId = id,
        AccountId = "acc",
        Date = date,
        Amount = amount,
        Direction = FinanceTransactionDirection.Out,
        Description = description,
        Merchant = "Loja Exemplo",
        Category = category,
        Status = status,
    };

    [Fact]
    public async Task Nothing_collected_gives_an_empty_overview()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Null(overview.LastSuccessAt);
        Assert.Null(overview.AsOfDay);
        Assert.Null(overview.NetWorth);
        Assert.Empty(overview.NetWorthSeries);
        Assert.Equal(new SpendingComparison(0m, 0m), overview.MonthSpending);
        Assert.Empty(overview.SpendingByCategory);
        Assert.Empty(overview.UpcomingBills);
        Assert.Empty(overview.TopExpenses);
    }

    [Fact]
    public async Task Totals_and_the_90_day_series_come_from_the_daily_snapshots()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.FinanceDaily.UpsertAsync(
        [
            new FinanceDailyDocument { Day = "2025-12-20", NetWorth = 1m },
            new FinanceDailyDocument { Day = "2025-12-21", NetWorth = 900m },
            new FinanceDailyDocument { Day = "2026-03-19", NetWorth = 1050.25m },
            new FinanceDailyDocument { Day = "2026-03-20", TotalBalance = 800m, Invested = 500m, CardDebt = 200m, NetWorth = 1100m },
            new FinanceDailyDocument { Day = "2026-03-21", NetWorth = 7777m },
        ], Ct);
        await host.SyncRuns.RecordAsync(new SyncRun(SourceIds.Finance, TestHost.Now, TestHost.Now.AddSeconds(5), SyncRunStatus.Ok, null, null, 3), Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(TestHost.Now.AddSeconds(5), overview.LastSuccessAt);
        Assert.Equal("2026-03-20", overview.AsOfDay);
        Assert.Equal(800m, overview.TotalBalance);
        Assert.Equal(500m, overview.Invested);
        Assert.Equal(200m, overview.CardDebt);
        Assert.Equal(1100m, overview.NetWorth);
        Assert.Equal(
            [new DailyPoint<decimal>("2025-12-21", 900m), new DailyPoint<decimal>("2026-03-19", 1050.25m), new DailyPoint<decimal>("2026-03-20", 1100m)],
            overview.NetWorthSeries);
    }

    [Fact]
    public async Task The_totals_use_the_latest_snapshot_when_today_has_none()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.FinanceDaily.UpsertAsync([new FinanceDailyDocument { Day = "2026-03-18", NetWorth = 42m }], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal("2026-03-18", overview.AsOfDay);
        Assert.Equal(42m, overview.NetWorth);
    }

    [Fact]
    public async Task Month_spending_is_compared_with_the_same_period_of_the_previous_month_by_category()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            // Current period: 2026-03-01 to 2026-03-20.
            Out("m1", "2026-03-02", 100m, "Alimentação", "COMPRA MERCADO"),
            Out("m2", "2026-03-10", 50.5m, "Alimentação", "PADARIA"),
            Out("m3", "2026-03-15", 200m, "Transporte", "POSTO"),
            Out("m4", "2026-03-12", 40m, null, "STREAMING"),
            Out("m5", "2026-03-19", 30m, "Alimentação", "RESTAURANTE", FinanceTransactionStatus.Pending),
            Out("m6", "2026-03-03", 20m, "Lazer", "CINEMA"),
            Out("future", "2026-03-25", 999m, "Alimentação"),
            new FinanceTransactionData { ProviderId = "salary", AccountId = "acc", Date = "2026-03-05", Amount = 5000m, Direction = FinanceTransactionDirection.In, Description = "SALARIO", Category = "Renda" },

            // Previous period: 2026-02-01 to 2026-02-20.
            Out("f1", "2026-02-05", 80m, "Alimentação"),
            Out("f2", "2026-02-20", 150m, "Transporte"),
            Out("f3", "2026-02-21", 500m, "Alimentação"),
            Out("f4", "2026-01-31", 999m, "Alimentação"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(new SpendingComparison(440.5m, 230m), overview.MonthSpending);
        Assert.Equal(
        [
            new CategorySpending("Transporte", 200m, 150m),
            new CategorySpending("Alimentação", 180.5m, 80m),
            new CategorySpending(null, 40m, 0m),
            new CategorySpending("Lazer", 20m, 0m),
        ], overview.SpendingByCategory);
    }

    [Fact]
    public async Task The_top_expenses_are_the_five_largest_of_the_month_with_decrypted_text()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Out("a", "2026-03-02", 100m, "Alimentação", "COMPRA MERCADO"),
            Out("b", "2026-03-10", 50.5m, "Alimentação", "PADARIA"),
            Out("c", "2026-03-15", 200m, "Transporte", "POSTO"),
            Out("d", "2026-03-12", 40m, null, "STREAMING"),
            Out("e", "2026-03-19", 30m, "Alimentação", "RESTAURANTE"),
            Out("f", "2026-03-03", 20m, "Lazer", "CINEMA"),
            Out("old", "2026-02-10", 5000m, "Moradia", "ALUGUEL ANTIGO"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(["POSTO", "COMPRA MERCADO", "PADARIA", "STREAMING", "RESTAURANTE"], overview.TopExpenses.Select(t => t.Description));
        Assert.Equal(new TopExpense("2026-03-15", 200m, "POSTO", "Loja Exemplo", "Transporte"), overview.TopExpenses[0]);
    }

    [Fact]
    public async Task The_previous_period_is_cut_at_the_end_of_a_shorter_month()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        host.Time.SetUtcNow(new DateTimeOffset(2026, 3, 31, 12, 0, 0, TimeSpan.Zero));
        await host.Transactions.UpsertAsync(
        [
            Out("feb-end", "2026-02-28", 10m, "A"),
            Out("jan-end", "2026-01-31", 77m, "A"),
            Out("mar-start", "2026-03-01", 5m, "A"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(new SpendingComparison(5m, 10m), overview.MonthSpending);
    }

    [Fact]
    public async Task January_compares_with_December_of_the_previous_year()
    {
        await using TestHost host = await new TestHost(mongo, now: new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero)).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Out("dec", "2025-12-10", 60m, "A"),
            Out("dec-late", "2025-12-20", 99m, "A"),
            Out("jan", "2026-01-02", 25m, "A"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(new SpendingComparison(25m, 60m), overview.MonthSpending);
    }

    [Fact]
    public async Task Upcoming_bills_are_unpaid_due_within_60_days_with_the_card_account()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync([new FinanceAccountDocument { ProviderId = "card-1", Institution = "Banco Exemplo", Name = "Cartão Exemplo", Kind = FinanceAccountKind.CreditCard }], Ct);
        await host.Bills.UpsertAsync(
        [
            new FinanceBillDocument { ProviderId = "b-exactly-60", AccountId = "card-1", DueDate = "2026-05-19", Total = 100m, Status = FinanceBillStatus.Open },
            new FinanceBillDocument { ProviderId = "b-soon", AccountId = "card-1", DueDate = "2026-03-25", ClosingDate = "2026-03-18", Total = 500.55m, MinimumPayment = 75m, Status = FinanceBillStatus.Closed },
            new FinanceBillDocument { ProviderId = "b-61", AccountId = "card-1", DueDate = "2026-05-20", Total = 1m, Status = FinanceBillStatus.Open },
            new FinanceBillDocument { ProviderId = "b-yesterday", AccountId = "card-1", DueDate = "2026-03-19", Total = 2m, Status = FinanceBillStatus.Overdue },
            new FinanceBillDocument { ProviderId = "b-paid", AccountId = "card-1", DueDate = "2026-03-22", Total = 3m, Status = FinanceBillStatus.Paid },
            new FinanceBillDocument { ProviderId = "b-unknown-account", AccountId = "gone", DueDate = "2026-04-01", Total = 4m, Status = FinanceBillStatus.Open },
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(["b-soon", "b-unknown-account", "b-exactly-60"], overview.UpcomingBills.Select(b => b.ProviderId));
        Assert.Equal(new UpcomingBill("b-soon", "Banco Exemplo", "Cartão Exemplo", "2026-03-25", "2026-03-18", 500.55m, 75m), overview.UpcomingBills[0]);
        Assert.Null(overview.UpcomingBills[1].Institution);
    }

    // ---- spending rules ----

    private static FinanceAccountDocument Account(string id, FinanceAccountKind kind, decimal balance = 0m, decimal? limit = null, decimal? available = null) => new()
    {
        ProviderId = id,
        ItemId = "item-1",
        Institution = "Banco Exemplo",
        Name = id,
        Kind = kind,
        Balance = balance,
        CreditLimit = limit,
        AvailableCredit = available,
    };

    private static FinanceTransactionData Tx(string id, string account, string date, decimal amount, FinanceTransactionDirection direction, string? category) => new()
    {
        ProviderId = id,
        AccountId = account,
        Date = date,
        Amount = amount,
        Direction = direction,
        Description = "MOVIMENTO EXEMPLO",
        Category = category,
    };

    [Fact]
    public async Task Bill_payments_and_transfers_between_own_accounts_are_not_spending_but_card_purchases_are()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync([Account("checking", FinanceAccountKind.Checking), Account("savings", FinanceAccountKind.Savings), Account("card", FinanceAccountKind.CreditCard)], Ct);
        await host.Transactions.UpsertAsync(
        [
            Tx("purchase", "card", "2026-03-05", 200m, FinanceTransactionDirection.Out, "Groceries"),
            Tx("debit", "checking", "2026-03-06", 50m, FinanceTransactionDirection.Out, "Groceries"),
            // The bill is paid from the account, and the card shows the payment as money in: neither is spending.
            Tx("bill-out", "checking", "2026-03-10", 800m, FinanceTransactionDirection.Out, "Credit card payment"),
            Tx("bill-in", "card", "2026-03-10", 800m, FinanceTransactionDirection.In, "Credit card payment"),
            // A transfer to the savings: out of one, into the other.
            Tx("transfer-out", "checking", "2026-03-12", 300m, FinanceTransactionDirection.Out, "Same person transfer"),
            Tx("transfer-in", "savings", "2026-03-12", 300m, FinanceTransactionDirection.In, "Same person transfer"),
            // And the way back, in the previous month's period.
            Tx("back-out", "savings", "2026-02-12", 90m, FinanceTransactionDirection.Out, "Same person transfer"),
            Tx("back-in", "checking", "2026-02-12", 90m, FinanceTransactionDirection.In, "Same person transfer"),
            Tx("prev-bill", "checking", "2026-02-10", 700m, FinanceTransactionDirection.Out, "Credit card payment"),
            Tx("prev-purchase", "card", "2026-02-08", 120m, FinanceTransactionDirection.Out, "Groceries"),
            // A Pix to someone else is spending.
            Tx("pix", "checking", "2026-03-15", 75m, FinanceTransactionDirection.Out, "Transfer - PIX"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(new SpendingComparison(325m, 120m), overview.MonthSpending);
        Assert.Equal(
        [
            new CategorySpending("Groceries", 250m, 120m),
            new CategorySpending("Transfer - PIX", 75m, 0m),
        ], overview.SpendingByCategory);
        Assert.Equal(["Mercado", "Pix"], overview.SpendingByCategory.Select(c => c.Label));
        Assert.Equal(["purchase", "pix", "debit"], overview.TopExpenses.Select(t => t.Date == "2026-03-05" ? "purchase" : t.Date == "2026-03-15" ? "pix" : "debit"));
        Assert.Equal(["Mercado", "Pix", "Mercado"], overview.TopExpenses.Select(t => t.CategoryLabel));
    }

    [Fact]
    public async Task A_card_refund_does_not_lower_spending()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync([Account("card", FinanceAccountKind.CreditCard)], Ct);
        await host.Transactions.UpsertAsync(
        [
            Tx("purchase", "card", "2026-03-05", 200m, FinanceTransactionDirection.Out, "Shopping"),
            Tx("refund", "card", "2026-03-07", 80m, FinanceTransactionDirection.In, "Shopping"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(200m, overview.MonthSpending.Current);
    }

    [Fact]
    public async Task Missing_and_blank_categories_are_one_sem_categoria_entry()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Tx("a", "acc", "2026-03-05", 10m, FinanceTransactionDirection.Out, null),
            Tx("b", "acc", "2026-03-06", 5m, FinanceTransactionDirection.Out, "  "),
            Tx("c", "acc", "2026-03-07", 1m, FinanceTransactionDirection.Out, "Groceries"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(new CategorySpending(null, 15m, 0m), overview.SpendingByCategory[0]);
        Assert.Equal(["Sem categoria", "Mercado"], overview.SpendingByCategory.Select(c => c.Label));
    }

    // ---- cards ----

    [Fact]
    public async Task A_card_has_its_debt_limit_open_bill_and_next_closed_bill()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync(); // today is 2026-03-20
        await host.Accounts.UpsertAsync(
        [
            Account("card", FinanceAccountKind.CreditCard, balance: 1500m, limit: 5000m, available: 3500m),
            Account("checking", FinanceAccountKind.Checking),
        ], Ct);
        await host.Bills.UpsertAsync(
        [
            new FinanceBillDocument { ProviderId = "feb", AccountId = "card", DueDate = "2026-02-10", ClosingDate = "2026-02-03", Total = 600m, Status = FinanceBillStatus.Paid },
            new FinanceBillDocument { ProviderId = "mar", AccountId = "card", DueDate = "2026-03-25", ClosingDate = "2026-03-18", Total = 900m, Status = FinanceBillStatus.Closed },
        ], Ct);
        await host.Transactions.UpsertAsync(
        [
            Tx("in-previous-cycle", "card", "2026-03-18", 900m, FinanceTransactionDirection.Out, "Shopping"),
            Tx("first-day", "card", "2026-03-19", 100m, FinanceTransactionDirection.Out, "Shopping"),
            Tx("today", "card", "2026-03-20", 60m, FinanceTransactionDirection.Out, "Groceries"),
            Tx("refund", "card", "2026-03-20", 10m, FinanceTransactionDirection.In, "Shopping"),
            Tx("payment", "card", "2026-03-20", 600m, FinanceTransactionDirection.In, "Credit card payment"),
            Tx("other-account", "checking", "2026-03-20", 999m, FinanceTransactionDirection.Out, "Shopping"),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        CardOverview card = Assert.Single(overview.Cards);
        Assert.Equal(("card", "Banco Exemplo", 1500m, 5000m, 3500m), (card.AccountId, card.Institution, card.Debt, card.CreditLimit, card.AvailableCredit));
        Assert.Equal(new OpenCardBill("2026-03-19", "2026-04-18", "2026-04-25", 150m, 3), card.OpenBill);
        Assert.Equal(new UpcomingBill("mar", "Banco Exemplo", "card", "2026-03-25", "2026-03-18", 900m, null), card.NextBill);
    }

    [Fact]
    public async Task A_card_with_no_closed_bill_has_no_open_bill_and_no_next_bill()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync([Account("card", FinanceAccountKind.CreditCard, balance: 10m)], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        CardOverview card = Assert.Single(overview.Cards);
        Assert.Null(card.OpenBill);
        Assert.Null(card.NextBill);
        Assert.Equal(10m, card.Debt);
    }

    [Fact]
    public async Task An_open_cycle_older_than_the_spending_period_is_still_read()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync([Account("card", FinanceAccountKind.CreditCard)], Ct);
        await host.Bills.UpsertAsync([new FinanceBillDocument { ProviderId = "old", AccountId = "card", DueDate = "2025-12-10", ClosingDate = "2025-12-03", Status = FinanceBillStatus.Paid }], Ct);
        await host.Transactions.UpsertAsync([Tx("p", "card", "2025-12-20", 40m, FinanceTransactionDirection.Out, "Shopping")], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(new OpenCardBill("2025-12-04", "2026-01-03", "2026-01-10", 40m, 1), overview.Cards.Single().OpenBill);
        Assert.Equal(0m, overview.MonthSpending.Current);
    }

    [Fact]
    public async Task Cards_are_sorted_by_institution_and_name_and_other_accounts_are_not_cards()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Accounts.UpsertAsync(
        [
            Account("z-card", FinanceAccountKind.CreditCard) with { Name = "Zeta" },
            Account("a-card", FinanceAccountKind.CreditCard) with { Name = "Alfa" },
            Account("checking", FinanceAccountKind.Checking),
        ], Ct);

        FinanceOverview overview = await host.FinanceQuery.GetAsync(Ct);

        Assert.Equal(["Alfa", "Zeta"], overview.Cards.Select(c => c.Name));
    }
}

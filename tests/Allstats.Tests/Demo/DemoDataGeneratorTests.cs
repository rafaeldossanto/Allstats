using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Demo;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Demo;

public class DemoDataGeneratorTests
{
    private static FakeTimeProvider At(int day) => new(new DateTimeOffset(2026, 3, day, 15, 30, 0, TimeSpan.Zero));

    [Fact]
    public void Every_collection_has_data_for_90_days()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        Assert.Equal(90, data.FinanceDaily.Count);
        Assert.Equal("2025-12-21", data.FinanceDaily[0].Day);
        Assert.Equal("2026-03-20", data.FinanceDaily[^1].Day);
        Assert.Equal(3, data.Accounts.Count);
        Assert.NotEmpty(data.Transactions);
        Assert.NotEmpty(data.Bills);
        Assert.Equal(2, data.Investments.Count);
        Assert.Equal(90 * 3, data.AiDaily.Count);
        Assert.Equal(3, data.AiStatus.Count);
        Assert.Equal(90 * 2, data.SitesDaily.Count);
        Assert.NotEmpty(data.SiteChecks);
        Assert.Equal(90, data.HealthDaily.Count);
        Assert.Equal(SourceIds.All.Count * 5, data.SyncRuns.Count);
    }

    [Fact]
    public void Generation_is_deterministic_and_the_past_does_not_change_with_the_date()
    {
        DemoDataSet first = DemoDataGenerator.Generate(At(20));
        DemoDataSet again = DemoDataGenerator.Generate(At(20));
        DemoDataSet later = DemoDataGenerator.Generate(At(21));

        Assert.Equal(first.AiDaily, again.AiDaily);
        Assert.Equal(first.Transactions, again.Transactions);
        Assert.Equal(first.HealthDaily, again.HealthDaily);

        // Same day, same values, whichever day the generator runs on.
        Assert.Equal(
            first.AiDaily.Where(d => d.Day == "2026-03-10").ToList(),
            later.AiDaily.Where(d => d.Day == "2026-03-10").ToList());
        Assert.Equal(
            first.HealthDaily.Single(d => d.Day == "2026-03-10"),
            later.HealthDaily.Single(d => d.Day == "2026-03-10"));
    }

    [Fact]
    public void Everything_is_fictitious()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        Assert.All(data.Accounts, a => Assert.Equal("Banco Exemplo", a.Institution));
        Assert.Contains(data.Transactions, t => t.Merchant == "Mercado Exemplo");
        Assert.All(data.Transactions, t => Assert.Contains("EXEMPLO", t.Description, StringComparison.OrdinalIgnoreCase));
        Assert.All(data.AiDaily.Select(d => d.Provider).Distinct(), p => Assert.Contains(p, new[] { "claude", "codex", "gemini" }));
        Assert.All(data.SitesDaily.Select(d => d.Site).Distinct(), s => Assert.Contains(s, DemoCatalogIds));
        Assert.Equal(
            ["https://exemplo.com", "https://portfolio.example.com"],
            Allstats.Core.Config.DemoCatalog.Sites.Select(s => s.Url));
    }

    private static readonly string[] DemoCatalogIds = ["exemplo", "portfolio"];

    [Fact]
    public void Money_is_positive_with_two_decimals_and_ids_are_unique()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        Assert.All(data.Transactions, t =>
        {
            Assert.True(t.Amount > 0);
            Assert.Equal(t.Amount, Math.Round(t.Amount, 2));
        });
        Assert.Equal(data.Transactions.Count, data.Transactions.Select(t => t.ProviderId).Distinct().Count());
        Assert.Equal(data.SiteChecks.Count, data.SiteChecks.Select(c => (c.Site, c.At)).Distinct().Count());
        Assert.Contains(data.Transactions, t => t.Direction == FinanceTransactionDirection.In);
        Assert.Contains(data.Transactions, t => t.Status == FinanceTransactionStatus.Pending);
    }

    [Fact]
    public void Daily_snapshots_are_consistent()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        Assert.All(data.FinanceDaily, d => Assert.Equal(d.TotalBalance + d.Invested - d.CardDebt, d.NetWorth));
        Assert.All(data.AiDaily, d => Assert.Equal(d.InputTokens + d.OutputTokens + d.CacheReadTokens + d.CacheWriteTokens, d.TotalTokens));
        FinanceAccountDocument card = data.Accounts.Single(a => a.Kind == FinanceAccountKind.CreditCard);
        Assert.Equal(data.FinanceDaily[^1].CardDebt, card.Balance);
        Assert.Equal(card.CreditLimit - card.Balance, card.AvailableCredit);
    }

    [Fact]
    public void There_is_at_least_one_unpaid_bill_due_within_60_days()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        Assert.Contains(data.Bills, b => b.Status != FinanceBillStatus.Paid && string.CompareOrdinal(b.DueDate, "2026-03-20") >= 0 && string.CompareOrdinal(b.DueDate, "2026-05-19") <= 0);
    }

    [Fact]
    public void Transfers_between_own_accounts_come_in_matching_pairs_in_both_directions()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        var transfers = data.Transactions.Where(t => FinanceCategories.IsOwnTransfer(t.Category)).ToList();

        Assert.NotEmpty(transfers);
        foreach (var legs in transfers.GroupBy(t => (t.Date, t.Amount)))
        {
            Assert.Equal(2, legs.Count());
            Assert.Single(legs, t => t.Direction == FinanceTransactionDirection.Out);
            Assert.Single(legs, t => t.Direction == FinanceTransactionDirection.In);
            Assert.Equal(2, legs.Select(t => t.AccountId).Distinct().Count());
        }

        Assert.Contains(transfers, t => t.AccountId == "demo-account-checking" && t.Direction == FinanceTransactionDirection.Out);
        Assert.Contains(transfers, t => t.AccountId == "demo-account-savings" && t.Direction == FinanceTransactionDirection.Out);
    }

    [Fact]
    public void A_card_bill_payment_leaves_the_checking_account_and_reaches_the_card()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        var payments = data.Transactions.Where(t => FinanceCategories.IsCardPayment(t.Category)).ToList();

        Assert.NotEmpty(payments);
        Assert.All(payments.GroupBy(t => t.Date), legs =>
        {
            Assert.Equal(2, legs.Count());
            Assert.Single(legs, t => t.AccountId == "demo-account-checking" && t.Direction == FinanceTransactionDirection.Out);
            Assert.Single(legs, t => t.AccountId == "demo-account-card" && t.Direction == FinanceTransactionDirection.In);
        });
    }

    [Fact]
    public void The_card_has_a_refund_and_purchases_inside_the_open_cycle()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        Assert.Contains(data.Transactions, t => t.AccountId == "demo-account-card" && t.Direction == FinanceTransactionDirection.In && !FinanceCategories.IsCardPayment(t.Category));

        FinanceBillDocument lastClosed = data.Bills.Where(b => b.Status != FinanceBillStatus.Open).OrderBy(b => b.DueDate, StringComparer.Ordinal).Last();
        Assert.Contains(data.Transactions, t => t.AccountId == "demo-account-card" && t.Direction == FinanceTransactionDirection.Out && string.CompareOrdinal(t.Date, lastClosed.ClosingDate) > 0);
    }

    [Fact]
    public void Categories_are_the_provider_names_that_the_labels_translate()
    {
        DemoDataSet data = DemoDataGenerator.Generate(At(20));

        foreach (string? category in data.Transactions.Select(t => t.Category).Distinct())
        {
            Assert.NotEqual(FinanceCategories.Uncategorized, FinanceCategories.Label(category));
        }

        Assert.Contains(data.Transactions, t => FinanceCategories.Label(t.Category) == "Mercado");
    }

    [Fact]
    public void Site_checks_sit_on_a_two_hour_grid_inside_the_ttl_window()
    {
        FakeTimeProvider time = At(20);
        DemoDataSet data = DemoDataGenerator.Generate(time);

        Assert.All(data.SiteChecks, c =>
        {
            Assert.Equal(0, c.At.Hour % 2);
            Assert.Equal(0, c.At.Minute);
            Assert.True(c.At > time.GetUtcNow().AddDays(-30).AddHours(-2));
            Assert.True(c.At <= time.GetUtcNow());
        });
    }
}

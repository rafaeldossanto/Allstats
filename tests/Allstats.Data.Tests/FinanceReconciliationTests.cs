using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Data.Tests.Support;

namespace Allstats.Data.Tests;

public class FinanceReconciliationTests(MongoFixture mongo)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FinanceTransactionData Tx(string id, string account, string date, FinanceTransactionDirection direction = FinanceTransactionDirection.Out) => new()
    {
        ProviderId = id,
        AccountId = account,
        Date = date,
        Amount = 10m,
        Direction = direction,
        Description = "COMPRA EXEMPLO",
        Merchant = "Loja Exemplo",
        Category = "Shopping",
    };

    private static async Task<string[]> IdsAsync(TestHost host) =>
        (await host.Transactions.GetDocumentsAsync("2000-01-01", "2100-01-01", Ct)).Select(t => t.ProviderId).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Deletes_what_is_inside_the_window_and_was_not_kept()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Tx("keep-1", "acc-1", "2026-03-05"),
            Tx("recreated", "acc-1", "2026-03-06"),
            Tx("recreated-too", "acc-1", "2026-03-18", FinanceTransactionDirection.In),
        ], Ct);

        long deleted = await host.Transactions.DeleteMissingAsync("acc-1", "2026-03-01", "2026-03-19", ["keep-1"], Ct);

        Assert.Equal(2, deleted);
        Assert.Equal(["keep-1"], await IdsAsync(host));
    }

    [Fact]
    public async Task The_window_edges_are_included_and_the_days_around_it_are_not()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Tx("day-before", "acc-1", "2026-02-28"),
            Tx("first-day", "acc-1", "2026-03-01"),
            Tx("last-day", "acc-1", "2026-03-19"),
            Tx("day-after", "acc-1", "2026-03-20"),
        ], Ct);

        long deleted = await host.Transactions.DeleteMissingAsync("acc-1", "2026-03-01", "2026-03-19", [], Ct);

        Assert.Equal(2, deleted);
        Assert.Equal(["day-after", "day-before"], await IdsAsync(host));
    }

    [Fact]
    public async Task Another_account_is_never_touched()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Tx("mine", "acc-1", "2026-03-10"),
            Tx("theirs", "acc-2", "2026-03-10"),
        ], Ct);

        long deleted = await host.Transactions.DeleteMissingAsync("acc-1", "2026-03-01", "2026-03-19", [], Ct);

        Assert.Equal(1, deleted);
        Assert.Equal(["theirs"], await IdsAsync(host));
    }

    [Fact]
    public async Task A_kept_id_that_is_on_another_account_does_not_protect_this_one()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync([Tx("x", "acc-1", "2026-03-10")], Ct);

        long deleted = await host.Transactions.DeleteMissingAsync("acc-1", "2026-03-01", "2026-03-19", ["other"], Ct);

        Assert.Equal(1, deleted);
    }

    [Fact]
    public async Task Nothing_to_delete_returns_zero_and_a_large_keep_list_works()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        string[] keep = Enumerable.Range(0, 5000).Select(i => $"id-{i}").ToArray();
        await host.Transactions.UpsertAsync(keep.Take(3).Select(id => Tx(id, "acc-1", "2026-03-10")).ToList(), Ct);

        long deleted = await host.Transactions.DeleteMissingAsync("acc-1", "2026-03-01", "2026-03-19", keep, Ct);

        Assert.Equal(0, deleted);
        Assert.Equal(3, (await IdsAsync(host)).Length);
    }

    [Fact]
    public async Task An_empty_account_id_is_refused_instead_of_matching_everything()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync([Tx("x", "acc-1", "2026-03-10")], Ct);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => host.Transactions.DeleteMissingAsync("", "2026-03-01", "2026-03-19", [], Ct));

        Assert.Equal(["x"], await IdsAsync(host));
    }

    [Fact]
    public async Task Documents_come_in_both_directions_still_encrypted()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Transactions.UpsertAsync(
        [
            Tx("out", "acc-1", "2026-03-10"),
            Tx("in", "acc-1", "2026-03-11", FinanceTransactionDirection.In),
            Tx("outside", "acc-1", "2026-04-01"),
        ], Ct);

        IReadOnlyList<FinanceTransactionDocument> documents = await host.Transactions.GetDocumentsAsync("2026-03-01", "2026-03-31", Ct);

        Assert.Equal(["in", "out"], documents.Select(t => t.ProviderId).Order(StringComparer.Ordinal));
        Assert.All(documents, d => Assert.StartsWith("v1:", d.DescriptionCipher, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_bill_is_listed_soonest_due_date_first()
    {
        await using TestHost host = await new TestHost(mongo).InitializedAsync();
        await host.Bills.UpsertAsync(
        [
            new FinanceBillDocument { ProviderId = "c", DueDate = "2026-05-10", Status = FinanceBillStatus.Open },
            new FinanceBillDocument { ProviderId = "a", DueDate = "2025-11-10", Status = FinanceBillStatus.Paid },
            new FinanceBillDocument { ProviderId = "b", DueDate = "2026-03-10", Status = FinanceBillStatus.Closed },
        ], Ct);

        IReadOnlyList<FinanceBillDocument> bills = await host.Bills.GetAllAsync(Ct);

        Assert.Equal(["a", "b", "c"], bills.Select(b => b.ProviderId));
    }
}

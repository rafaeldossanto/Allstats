using System.Net;
using System.Net.Http.Headers;
using Cockpit.Core.Collection;
using Cockpit.Core.Config;
using Cockpit.Data.Documents;
using Cockpit.Data.Repositories;
using Cockpit.Sources.Finance.Pluggy;
using Cockpit.Sources.Finance.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Cockpit.Sources.Finance.Tests;

public sealed class FinanceCollectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider _time = new(Now);
    private readonly FakePluggyHandler _handler = new();
    private readonly FakeAccountRepository _accounts = new();
    private readonly FakeTransactionRepository _transactions = new();
    private readonly FakeBillRepository _bills = new();
    private readonly FakeInvestmentRepository _investments = new();
    private readonly FakeDailyRepository _daily = new();
    private readonly FakeSyncRunStore _runs = new();
    private FakeSecretStore _secrets = FakeSecretStore.WithCredentials();

    public FinanceCollectorTests()
    {
        // A healthy item-0001 by default; a test overrides one route to break something.
        _handler.OnAuth("key-1")
            .OnGet("/items/item-0001", Fixtures.Item())
            .OnGet("/accounts", Fixtures.Accounts)
            .OnGet("/v2/transactions", request =>
            {
                string json = request.Query.Contains("accountId=acc-0001", StringComparison.Ordinal) ? Fixtures.CheckingTransactions
                    : request.Query.Contains("accountId=acc-0003", StringComparison.Ordinal) ? Fixtures.CardTransactions
                    : Fixtures.EmptyCursorPage;
                return FakePluggyHandler.Json(json);
            })
            .OnGet("/bills", Fixtures.Bills)
            .OnGet("/investments", Fixtures.Investments);
    }

    private FinanceCollector Collector() => new(
        new PluggyClient(new HttpClient(_handler) { BaseAddress = PluggyClient.BaseAddress }, _secrets, _time),
        _accounts, _transactions, _bills, _investments, _daily, _runs);

    private CollectionContext Context(params string[] itemIds) => new(
        new CockpitSettings { Finance = new FinanceSettings { PluggyItemIds = itemIds } },
        _time,
        _time.GetUtcNow(),
        CollectionTrigger.Scheduled);

    private string TransactionsFrom(string accountId) =>
        _handler.RequestsTo("/v2/transactions").First(r => r.Query.Contains($"accountId={accountId}", StringComparison.Ordinal)).Query;

    // ---- contract ----

    [Fact]
    public void Is_the_finance_source_with_a_six_hour_interval()
    {
        FinanceCollector collector = Collector();

        Assert.Equal(SourceIds.Finance, collector.SourceId);
        Assert.Equal(TimeSpan.FromHours(6), collector.DefaultInterval);
    }

    // ---- the happy path ----

    [Fact]
    public async Task Reads_one_item_and_writes_accounts_transactions_bills_investments_and_the_daily_picture()
    {
        int written = await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal(3 + 4 + 2 + 2 + 1, written);

        Assert.Equal(3, _accounts.Stored.Count);
        FinanceAccountDocument checking = _accounts.Stored[Fixtures.Checking];
        Assert.Equal(("Banco Exemplo", "Conta Exemplo", FinanceAccountKind.Checking, 1500.50m), (checking.Institution, checking.Name, checking.Kind, checking.Balance));
        Assert.Equal(Fixtures.ItemId, checking.ItemId);
        Assert.Equal(Now, checking.UpdatedAt);
        FinanceAccountDocument card = _accounts.Stored[Fixtures.Card];
        Assert.Equal((FinanceAccountKind.CreditCard, 800.25m, 5000.00m, 4199.75m), (card.Kind, card.Balance, card.CreditLimit, card.AvailableCredit));

        // Positive amounts with a direction; the card has the opposite sign convention.
        Assert.Equal(4, _transactions.Stored.Count);
        Assert.Equal((50.00m, FinanceTransactionDirection.Out, "2026-11-30"), Of("tx-0001"));
        Assert.Equal((3000.00m, FinanceTransactionDirection.In, "2026-12-01"), Of("tx-0002"));
        Assert.Equal((120.40m, FinanceTransactionDirection.Out, "2026-11-20"), Of("tx-0101"));
        Assert.Equal((300.00m, FinanceTransactionDirection.In, "2026-11-25"), Of("tx-0102"));
        FinanceTransactionData pending = _transactions.Stored["tx-0101"];
        Assert.Equal(FinanceTransactionStatus.Pending, pending.Status);
        Assert.Equal("Loja Exemplo", pending.Description);
        Assert.Equal("Loja Exemplo Ltda", pending.Merchant);
        Assert.Equal("Shopping", pending.Category);
        Assert.Equal(Fixtures.Card, pending.AccountId);

        Assert.Equal(2, _bills.Stored.Count);
        FinanceBillDocument bill = _bills.Stored["bill-0001"];
        Assert.Equal(("2026-12-10", "2026-12-03", 800.25m, 120.04m, FinanceBillStatus.Closed), (bill.DueDate, bill.ClosingDate, bill.Total, bill.MinimumPayment, bill.Status));
        Assert.Equal(Fixtures.Card, bill.AccountId);
        Assert.Equal(FinanceBillStatus.Paid, _bills.Stored["bill-0000"].Status);

        Assert.Equal(10000.00m, _investments.Stored["inv-0001"].Balance);
        Assert.Equal(0m, _investments.Stored["inv-0002"].Balance);

        // Only the card gets bills.
        Assert.Contains("accountId=acc-0003", Assert.Single(_handler.RequestsTo("/bills")).Query, StringComparison.Ordinal);

        FinanceDailyDocument day = Assert.Single(_daily.Stored.Values);
        Assert.Equal(("2026-12-02", 3500.50m, 10000.00m, 800.25m, 12700.25m), (day.Day, day.TotalBalance, day.Invested, day.CardDebt, day.NetWorth));

        (decimal Amount, FinanceTransactionDirection Direction, string Date) Of(string id) =>
            (_transactions.Stored[id].Amount, _transactions.Stored[id].Direction, _transactions.Stored[id].Date);
    }

    [Fact]
    public async Task Collecting_again_changes_nothing_because_everything_is_an_upsert()
    {
        FinanceCollector collector = Collector();
        await collector.CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        await collector.CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal((3, 4, 2, 2, 1), (_accounts.Stored.Count, _transactions.Stored.Count, _bills.Stored.Count, _investments.Stored.Count, _daily.Stored.Count));
    }

    [Fact]
    public async Task Authenticates_once_for_the_whole_collection()
    {
        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Single(_handler.RequestsTo("/auth"));
        Assert.All(_handler.Requests.Where(r => r.Path != "/auth"), r => Assert.Equal("key-1", r.ApiKey));
    }

    [Fact]
    public async Task Duplicated_blank_and_padded_item_ids_are_read_once()
    {
        await Collector().CollectAsync(Context(" item-0001 ", "item-0001", "", "  "), CancellationToken.None);

        Assert.Single(_handler.RequestsTo("/items/item-0001"));
    }

    [Fact]
    public async Task A_meu_pluggy_item_shows_the_real_bank_on_every_account()
    {
        _handler.OnGet("/items/item-0001", """{"id":"item-0001","connector":{"id":200,"name":"MeuPluggy"},"status":"UPDATED"}""");
        _handler.OnGet("/accounts", Fixtures.Accounts.Replace("999/0001", "237/0001", StringComparison.Ordinal));

        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.All(_accounts.Stored.Values, a => Assert.Equal("Bradesco", a.Institution));
    }

    // ---- the transaction window ----

    [Fact]
    public async Task The_first_collection_reads_365_days()
    {
        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal("?accountId=acc-0001&dateFrom=2025-12-02&dateTo=2026-12-02", TransactionsFrom("acc-0001"));
    }

    [Fact]
    public async Task Later_collections_start_30_days_before_the_last_success()
    {
        SeedKnownItem();
        _runs.LastSuccess = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal("?accountId=acc-0001&dateFrom=2026-11-01&dateTo=2026-12-02", TransactionsFrom("acc-0001"));
    }

    [Theory]
    [InlineData("2026-12-10T12:00:00Z", "2026-12-05T08:00:00Z", "2026-11-05")] // month turn
    [InlineData("2026-03-10T12:00:00Z", "2026-03-01T08:00:00Z", "2026-01-30")] // 30 days back over February
    [InlineData("2027-01-10T12:00:00Z", "2027-01-05T08:00:00Z", "2026-12-06")] // year turn
    [InlineData("2026-12-10T12:00:00Z", "2026-12-10T08:00:00Z", "2026-11-10")]
    [InlineData("2026-12-10T12:00:00Z", "2025-01-01T08:00:00Z", "2025-12-10")] // never more than 365 days
    public async Task The_overlap_is_30_days_of_calendar_across_month_and_year_borders(string now, string lastSuccess, string expectedFrom)
    {
        _time = new FakeTimeProvider(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        SeedKnownItem();
        _runs.LastSuccess = DateTimeOffset.Parse(lastSuccess, System.Globalization.CultureInfo.InvariantCulture);

        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        string today = DayKey.Today(_time);
        Assert.Equal($"?accountId=acc-0001&dateFrom={expectedFrom}&dateTo={today}", TransactionsFrom("acc-0001"));
    }

    [Fact]
    public async Task An_item_never_collected_before_reads_365_days_even_when_other_items_were_collected()
    {
        _accounts.Stored["acc-other"] = new FinanceAccountDocument { ProviderId = "acc-other", ItemId = "item-other" };
        _runs.LastSuccess = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.StartsWith("?accountId=acc-0001&dateFrom=2025-12-02", TransactionsFrom("acc-0001"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_known_item_without_any_successful_run_also_reads_365_days()
    {
        SeedKnownItem();

        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.StartsWith("?accountId=acc-0001&dateFrom=2025-12-02", TransactionsFrom("acc-0001"), StringComparison.Ordinal);
    }

    // ---- items that need the user ----

    [Theory]
    [InlineData("LOGIN_ERROR")]
    [InlineData("WAITING_USER_INPUT")]
    [InlineData("WAITING_USER_ACTION")]
    [InlineData("OUTDATED")]
    [InlineData("ERROR")]
    public async Task An_item_that_needs_to_be_refreshed_still_writes_what_came_and_ends_with_a_provider_error(string status)
    {
        _handler.OnGet("/items/item-0001", Fixtures.Item(status));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.ProviderError, error.Kind);
        Assert.Equal("A conexão com o banco precisa ser atualizada no Meu Pluggy.", error.Message);
        Assert.DoesNotContain("item-0001", error.Message, StringComparison.Ordinal);
        Assert.Equal((3, 4, 2, 2), (_accounts.Stored.Count, _transactions.Stored.Count, _bills.Stored.Count, _investments.Stored.Count));
        Assert.Equal(12700.25m, Assert.Single(_daily.Stored.Values).NetWorth);
    }

    [Fact]
    public async Task An_expired_consent_is_the_same_as_an_item_that_needs_refreshing()
    {
        _handler.OnGet("/items/item-0001", Fixtures.Item(consentExpiresAt: "2026-12-01T00:00:00.000Z"));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None));

        Assert.Equal("A conexão com o banco precisa ser atualizada no Meu Pluggy.", error.Message);
        Assert.Equal(3, _accounts.Stored.Count);
    }

    [Fact]
    public async Task An_item_pluggy_is_updating_right_now_or_with_a_future_consent_is_fine()
    {
        _handler.OnGet("/items/item-0001", Fixtures.Item("UPDATING", consentExpiresAt: "2027-06-01T00:00:00.000Z"));

        int written = await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal(12, written);
    }

    // ---- failures ----

    [Fact]
    public async Task One_item_failing_on_pluggys_side_does_not_stop_the_others()
    {
        _handler.OnGet("/items/item-0002", _ => FakePluggyHandler.Status(HttpStatusCode.InternalServerError));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(Fixtures.SecondItemId, Fixtures.ItemId), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.ProviderError, error.Kind);
        Assert.Equal("Não foi possível ler uma das conexões com a Pluggy.", error.Message);
        Assert.DoesNotContain("item-000", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, _accounts.Stored.Count);
        Assert.Single(_daily.Stored);
    }

    [Fact]
    public async Task Rejected_credentials_stop_the_collection_at_once()
    {
        _handler.OnGet("/items/item-0001", _ => FakePluggyHandler.Status(HttpStatusCode.Forbidden));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(Fixtures.ItemId, Fixtures.SecondItemId), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.Unauthorized, error.Kind);
        Assert.Empty(_handler.RequestsTo("/items/item-0002"));
        Assert.Empty(_daily.Stored);
    }

    [Fact]
    public async Task Rate_limiting_stops_the_collection_and_passes_the_wait_on()
    {
        _handler.OnGet("/accounts", _ =>
        {
            HttpResponseMessage response = FakePluggyHandler.Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        });

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.RateLimited, error.Kind);
        Assert.Equal(TimeSpan.FromSeconds(120), error.RetryAfter);
    }

    [Fact]
    public async Task A_network_failure_stops_the_collection_as_a_network_error()
    {
        var collector = new FinanceCollector(
            new PluggyClient(new HttpClient(new ThrowingHandler(_ => new HttpRequestException("down"))) { BaseAddress = PluggyClient.BaseAddress }, _secrets, _time),
            _accounts, _transactions, _bills, _investments, _daily, _runs);

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => collector.CollectAsync(Context(Fixtures.ItemId), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.Network, error.Kind);
    }

    [Fact]
    public async Task Refused_bills_and_investments_do_not_fail_the_collection_nor_clear_what_was_stored()
    {
        _investments.Stored["inv-old"] = new FinanceInvestmentDocument { ProviderId = "inv-old", ItemId = Fixtures.ItemId, Balance = 77m };
        _handler.OnGet("/bills", _ => FakePluggyHandler.Status(HttpStatusCode.Forbidden));
        _handler.OnGet("/investments", _ => FakePluggyHandler.Status(HttpStatusCode.Forbidden));

        int written = await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal(3 + 4 + 1, written);
        Assert.Empty(_bills.Stored);
        Assert.Equal(77m, Assert.Single(_investments.Stored.Values).Balance);
        Assert.Equal(77m, Assert.Single(_daily.Stored.Values).Invested);
    }

    // ---- not configured ----

    [Fact]
    public async Task Without_item_ids_it_is_not_configured_and_asks_nothing_of_pluggy()
    {
        CollectorException error = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.NotConfigured, error.Kind);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task Without_client_id_or_secret_it_is_not_configured_and_asks_nothing_of_pluggy()
    {
        foreach (FakeSecretStore secrets in new[]
        {
            new FakeSecretStore(),
            new FakeSecretStore().With(SecretKey.PluggyClientId, TestCredentials.ClientId),
            new FakeSecretStore().With(SecretKey.PluggyClientSecret, TestCredentials.ClientSecret),
        })
        {
            _secrets = secrets;

            CollectorException error = await Assert.ThrowsAsync<CollectorException>(
                () => Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None));

            Assert.Equal(CollectorErrorKind.NotConfigured, error.Kind);
            Assert.DoesNotContain(TestCredentials.ClientId, error.Message, StringComparison.Ordinal);
        }

        Assert.Empty(_handler.Requests);
        Assert.Empty(_accounts.Stored);
    }

    [Fact]
    public async Task Nothing_is_written_to_the_daily_picture_when_no_account_is_known()
    {
        _handler.OnGet("/accounts", Fixtures.EmptyPage);

        int written = await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal(0 + 0 + 2, written); // only the investments
        Assert.Empty(_daily.Stored);
    }

    [Fact]
    public async Task The_daily_picture_counts_only_the_configured_items()
    {
        _accounts.Stored["acc-gone"] = new FinanceAccountDocument { ProviderId = "acc-gone", ItemId = "item-removed", Kind = FinanceAccountKind.Checking, Balance = 999m };

        await Collector().CollectAsync(Context(Fixtures.ItemId), CancellationToken.None);

        Assert.Equal(3500.50m, Assert.Single(_daily.Stored.Values).TotalBalance);
    }

    private void SeedKnownItem() =>
        _accounts.Stored[Fixtures.Checking] = new FinanceAccountDocument { ProviderId = Fixtures.Checking, ItemId = Fixtures.ItemId };
}

public sealed class FinanceSnapshotTests
{
    private static FinanceAccountDocument Account(FinanceAccountKind kind, decimal balance) =>
        new() { ProviderId = Guid.NewGuid().ToString("N"), Kind = kind, Balance = balance };

    private static FinanceInvestmentDocument Investment(decimal balance) =>
        new() { ProviderId = Guid.NewGuid().ToString("N"), Balance = balance };

    [Fact]
    public void Total_balance_is_checking_plus_savings_and_net_worth_adds_investments_and_subtracts_card_debt()
    {
        FinanceDailyDocument day = FinanceSnapshot.Compute(
            "2026-12-02",
            [
                Account(FinanceAccountKind.Checking, 1000.10m),
                Account(FinanceAccountKind.Checking, 200.20m),
                Account(FinanceAccountKind.Savings, 3000m),
                Account(FinanceAccountKind.CreditCard, 450.55m),
                Account(FinanceAccountKind.CreditCard, 100m),
            ],
            [Investment(5000m), Investment(250.25m)]);

        Assert.Equal("2026-12-02", day.Day);
        Assert.Equal(4200.30m, day.TotalBalance);
        Assert.Equal(5250.25m, day.Invested);
        Assert.Equal(550.55m, day.CardDebt);
        Assert.Equal(4200.30m + 5250.25m - 550.55m, day.NetWorth);
    }

    [Fact]
    public void Accounts_of_other_kinds_do_not_count()
    {
        FinanceDailyDocument day = FinanceSnapshot.Compute("2026-12-02", [Account(FinanceAccountKind.Other, 9999m)], []);

        Assert.Equal((0m, 0m, 0m, 0m), (day.TotalBalance, day.Invested, day.CardDebt, day.NetWorth));
    }

    [Fact]
    public void Net_worth_can_be_negative()
    {
        FinanceDailyDocument day = FinanceSnapshot.Compute("2026-12-02", [Account(FinanceAccountKind.CreditCard, 700m), Account(FinanceAccountKind.Checking, 100m)], []);

        Assert.Equal(-600m, day.NetWorth);
    }
}

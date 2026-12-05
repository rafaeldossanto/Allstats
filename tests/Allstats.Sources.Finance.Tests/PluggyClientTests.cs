using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Sources.Finance.Pluggy;
using Allstats.Sources.Finance.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Finance.Tests;

public sealed class PluggyClientTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakePluggyHandler _handler = new();

    private PluggyClient Client(FakeSecretStore? secrets = null, HttpMessageHandler? handler = null) =>
        new(new HttpClient(handler ?? _handler) { BaseAddress = PluggyClient.BaseAddress }, secrets ?? FakeSecretStore.WithCredentials(), _time);

    private FakePluggyHandler WithAuth(string apiKey = "key-1")
    {
        _handler.OnAuth(apiKey);
        return _handler;
    }

    // ---- authentication ----

    [Fact]
    public async Task Authenticates_with_the_credentials_from_the_vault_and_sends_the_key_in_the_header()
    {
        WithAuth("key-1").OnGet("/items/item-0001", Fixtures.Item());

        PluggyItem item = await Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None);

        Assert.Equal("item-0001", item.Id);
        RecordedRequest auth = Assert.Single(_handler.RequestsTo("/auth"));
        using JsonDocument body = JsonDocument.Parse(auth.Body);
        Assert.Equal(TestCredentials.ClientId, body.RootElement.GetProperty("clientId").GetString());
        Assert.Equal(TestCredentials.ClientSecret, body.RootElement.GetProperty("clientSecret").GetString());
        Assert.False(body.RootElement.GetProperty("nonExpiring").GetBoolean());
        Assert.Equal("key-1", Assert.Single(_handler.RequestsTo("/items/item-0001")).ApiKey);
    }

    [Fact]
    public async Task Reuses_the_api_key_until_shortly_before_it_expires_and_then_renews_it()
    {
        int auths = 0;
        _handler.On(HttpMethod.Post, "/auth", _ => FakePluggyHandler.Json($$"""{"apiKey":"key-{{++auths}}"}"""));
        _handler.OnGet("/items/item-0001", Fixtures.Item());
        PluggyClient client = Client();

        await client.GetItemAsync(Fixtures.ItemId, CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(109)); // 2 h key, renewed 10 min early: 1 h 50 min
        await client.GetItemAsync(Fixtures.ItemId, CancellationToken.None);
        Assert.Equal(1, auths);

        _time.Advance(TimeSpan.FromMinutes(2));
        await client.GetItemAsync(Fixtures.ItemId, CancellationToken.None);

        Assert.Equal(2, auths);
        Assert.Equal(["key-1", "key-1", "key-2"], _handler.RequestsTo("/items/item-0001").Select(r => r.ApiKey));
    }

    [Fact]
    public async Task A_401_on_a_resource_renews_the_key_once_and_retries()
    {
        int auths = 0;
        _handler.On(HttpMethod.Post, "/auth", _ => FakePluggyHandler.Json($$"""{"apiKey":"key-{{++auths}}"}"""));
        _handler.OnGet("/items/item-0001", request =>
            request.ApiKey == "key-1" ? FakePluggyHandler.Status(HttpStatusCode.Unauthorized) : FakePluggyHandler.Json(Fixtures.Item()));

        PluggyItem item = await Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None);

        Assert.Equal("item-0001", item.Id);
        Assert.Equal(2, auths);
    }

    [Fact]
    public async Task A_second_401_is_unauthorized()
    {
        WithAuth().OnGet("/items/item-0001", _ => FakePluggyHandler.Status(HttpStatusCode.Unauthorized));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.Unauthorized, error.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Rejected_credentials_are_unauthorized(HttpStatusCode status)
    {
        _handler.On(HttpMethod.Post, "/auth", _ => FakePluggyHandler.Status(status));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.Unauthorized, error.Kind);
        Assert.Empty(_handler.RequestsTo("/items/item-0001"));
    }

    [Fact]
    public async Task Missing_credentials_are_not_configured_and_nothing_is_sent()
    {
        foreach (FakeSecretStore secrets in new[]
        {
            new FakeSecretStore(),
            new FakeSecretStore().With(SecretKey.PluggyClientId, TestCredentials.ClientId),
            new FakeSecretStore().With(SecretKey.PluggyClientSecret, TestCredentials.ClientSecret),
        })
        {
            PluggyClient client = Client(secrets);

            CollectorException early = Assert.Throws<CollectorException>(client.EnsureConfigured);
            CollectorException late = await Assert.ThrowsAsync<CollectorException>(() => client.GetItemAsync(Fixtures.ItemId, CancellationToken.None));

            Assert.Equal(CollectorErrorKind.NotConfigured, early.Kind);
            Assert.Equal(CollectorErrorKind.NotConfigured, late.Kind);
        }

        Assert.Empty(_handler.Requests);
    }

    // ---- pagination ----

    [Fact]
    public async Task Reads_every_page_of_a_page_based_list()
    {
        WithAuth().OnGet("/accounts", request => request.Query.Contains("page=1", StringComparison.Ordinal)
            ? FakePluggyHandler.Json("""{"results":[{"id":"acc-0001"},{"id":"acc-0002"}],"page":1,"total":3,"totalPages":2}""")
            : FakePluggyHandler.Json("""{"results":[{"id":"acc-0003"}],"page":2,"total":3,"totalPages":2}"""));

        IReadOnlyList<PluggyAccount> accounts = await Client().GetAccountsAsync(Fixtures.ItemId, CancellationToken.None);

        Assert.Equal(["acc-0001", "acc-0002", "acc-0003"], accounts.Select(a => a.Id));
        IReadOnlyList<RecordedRequest> requests = _handler.RequestsTo("/accounts");
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Contains("itemId=item-0001", r.Query, StringComparison.Ordinal));
        Assert.All(requests, r => Assert.Contains("pageSize=500", r.Query, StringComparison.Ordinal));
        Assert.Contains("page=2", requests[1].Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Follows_the_cursor_of_the_v2_transactions_and_encodes_it_strictly()
    {
        // The cursor has '+' and '/': sent as a literal, '+' would arrive at Pluggy as a space.
        WithAuth().OnGet("/v2/transactions", request => request.Query.Contains("after=", StringComparison.Ordinal)
            ? FakePluggyHandler.Json("""{"results":[{"id":"tx-0002"}],"next":null}""")
            : FakePluggyHandler.Json("""{"results":[{"id":"tx-0001"}],"next":"https://api.example.com/v2/transactions?accountId=acc-0001&after=ab%2Bc%2Fd%3D%3D"}"""));

        IReadOnlyList<PluggyTransaction> transactions = await Client()
            .GetTransactionsAsync(Fixtures.Checking, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 2), CancellationToken.None);

        Assert.Equal(["tx-0001", "tx-0002"], transactions.Select(t => t.Id));
        IReadOnlyList<RecordedRequest> requests = _handler.RequestsTo("/v2/transactions");
        Assert.Equal(2, requests.Count);
        Assert.Equal("?accountId=acc-0001&dateFrom=2026-11-01&dateTo=2026-12-02", requests[0].Query);
        Assert.Equal("?accountId=acc-0001&dateFrom=2026-11-01&dateTo=2026-12-02&after=ab%2Bc%2Fd%3D%3D", requests[1].Query);
    }

    [Fact]
    public async Task A_cursor_that_does_not_advance_is_an_error_not_an_endless_loop()
    {
        WithAuth().OnGet("/v2/transactions", _ => FakePluggyHandler.Json("""{"results":[],"next":"https://api.example.com/v2/transactions?after=same"}"""));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client()
            .GetTransactionsAsync(Fixtures.Checking, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 2), CancellationToken.None));

        Assert.Equal(CollectorErrorKind.ProviderError, error.Kind);
    }

    [Fact]
    public async Task Reads_bills_and_investments_by_account_and_by_item()
    {
        WithAuth().OnGet("/bills", Fixtures.Bills).OnGet("/investments", Fixtures.Investments);
        PluggyClient client = Client();

        IReadOnlyList<PluggyBill>? bills = await client.GetBillsAsync(Fixtures.Card, CancellationToken.None);
        IReadOnlyList<PluggyInvestment>? investments = await client.GetInvestmentsAsync(Fixtures.ItemId, CancellationToken.None);

        Assert.Equal(2, bills!.Count);
        Assert.Equal(2, investments!.Count);
        Assert.Contains("accountId=acc-0003", Assert.Single(_handler.RequestsTo("/bills")).Query, StringComparison.Ordinal);
        Assert.Contains("itemId=item-0001", Assert.Single(_handler.RequestsTo("/investments")).Query, StringComparison.Ordinal);
    }

    // ---- errors ----

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, CollectorErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, CollectorErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, CollectorErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, CollectorErrorKind.ProviderError)]
    [InlineData(HttpStatusCode.BadGateway, CollectorErrorKind.ProviderError)]
    [InlineData(HttpStatusCode.ServiceUnavailable, CollectorErrorKind.ProviderError)]
    [InlineData(HttpStatusCode.NotFound, CollectorErrorKind.ProviderError)]
    [InlineData(HttpStatusCode.BadRequest, CollectorErrorKind.ProviderError)]
    public async Task Each_http_error_maps_to_a_kind_with_a_safe_message(HttpStatusCode status, CollectorErrorKind expected)
    {
        WithAuth().OnGet("/items/item-0001", _ =>
        {
            // A real error body can echo what was sent or describe the account: it must never reach the message.
            HttpResponseMessage response = FakePluggyHandler.Json("""{"message":"echo item-0001 secret-detail 1234.56"}""", status);
            return response;
        });

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(expected, error.Kind);
        AssertSafe(error);
    }

    [Fact]
    public async Task A_429_carries_the_seconds_of_retry_after()
    {
        WithAuth().OnGet("/items/item-0001", _ =>
        {
            HttpResponseMessage response = FakePluggyHandler.Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return response;
        });

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.RateLimited, error.Kind);
        Assert.Equal(TimeSpan.FromSeconds(90), error.RetryAfter);
    }

    [Fact]
    public async Task A_429_with_a_retry_after_date_is_turned_into_a_wait()
    {
        WithAuth().OnGet("/items/item-0001", _ =>
        {
            HttpResponseMessage response = FakePluggyHandler.Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(Start.AddMinutes(5));
            return response;
        });

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(TimeSpan.FromMinutes(5), error.RetryAfter);
    }

    [Fact]
    public async Task A_429_without_retry_after_has_none()
    {
        WithAuth().OnGet("/items/item-0001", _ => FakePluggyHandler.Status(HttpStatusCode.TooManyRequests));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Null(error.RetryAfter);
    }

    [Fact]
    public async Task A_network_failure_is_a_network_error_with_a_safe_message()
    {
        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client(handler: new ThrowingHandler(_ =>
            new HttpRequestException("connect failed to api.pluggy.ai item-0001"))).GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.Network, error.Kind);
        AssertSafe(error);
    }

    [Fact]
    public async Task A_timeout_is_a_network_error()
    {
        // HttpClient's own timeout cancels the request without the caller's token being cancelled.
        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client(handler: new ThrowingHandler(_ =>
            new TaskCanceledException("timed out", new TimeoutException()))).GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.Network, error.Kind);
        AssertSafe(error);
    }

    [Fact]
    public async Task A_cancellation_by_the_caller_is_not_reported_as_a_network_error()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler: new ThrowingHandler(token =>
            new OperationCanceledException(token))).GetItemAsync(Fixtures.ItemId, cts.Token));
    }

    [Fact]
    public async Task A_malformed_or_empty_body_is_a_provider_error_that_does_not_quote_it()
    {
        WithAuth().OnGet("/items/item-0001", _ => FakePluggyHandler.Json("""{"id": "item-0001", "lastUpdatedAt": "not a date 1234.56"}"""));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.ProviderError, error.Kind);
        AssertSafe(error);
    }

    [Fact]
    public async Task An_auth_answer_without_a_key_is_a_provider_error()
    {
        _handler.On(HttpMethod.Post, "/auth", _ => FakePluggyHandler.Json("{}"));

        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => Client().GetItemAsync(Fixtures.ItemId, CancellationToken.None));

        Assert.Equal(CollectorErrorKind.ProviderError, error.Kind);
    }

    [Fact]
    public async Task A_refused_product_is_null_for_bills_and_investments_but_an_error_for_the_rest()
    {
        WithAuth()
            .OnGet("/bills", _ => FakePluggyHandler.Status(HttpStatusCode.Forbidden))
            .OnGet("/investments", _ => FakePluggyHandler.Status(HttpStatusCode.Forbidden))
            .OnGet("/accounts", _ => FakePluggyHandler.Status(HttpStatusCode.Forbidden));
        PluggyClient client = Client();

        Assert.Null(await client.GetBillsAsync(Fixtures.Card, CancellationToken.None));
        Assert.Null(await client.GetInvestmentsAsync(Fixtures.ItemId, CancellationToken.None));
        CollectorException error = await Assert.ThrowsAsync<CollectorException>(() => client.GetAccountsAsync(Fixtures.ItemId, CancellationToken.None));
        Assert.Equal(CollectorErrorKind.Unauthorized, error.Kind);
    }

    private static void AssertSafe(CollectorException error)
    {
        Assert.Null(error.InnerException);
        foreach (string forbidden in new[] { "item-0001", "acc-0001", "secret-detail", "1234.56", "pluggy.ai", "http", TestCredentials.ClientId, TestCredentials.ClientSecret, "key-1" })
        {
            Assert.DoesNotContain(forbidden, error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}

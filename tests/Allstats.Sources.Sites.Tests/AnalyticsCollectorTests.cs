using System.Net;
using System.Net.Http.Headers;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Sources.Sites.Analytics;
using Allstats.Sources.Sites.Tests.Support;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Sites.Tests;

public sealed class AnalyticsCollectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider _time = new(Now);
    private readonly FakeCloudflareHandler _handler = new();
    private readonly FakeSitesDailyRepository _daily = new();
    private FakeSecretStore _secrets = FakeSecretStore.WithToken();

    private AnalyticsCollector Collector()
    {
        var http = new HttpClient(_handler) { BaseAddress = CloudflareClient.BaseAddress };
        return new AnalyticsCollector(new CloudflareClient(http, _secrets, _time), _daily);
    }

    private CollectionContext Context(params SiteSettings[] sites) =>
        new(new AllstatsSettings { Sites = sites }, _time, _time.GetUtcNow(), CollectionTrigger.Scheduled);

    private static SiteSettings ZoneSite(string id = "exemplo", string zone = TestValues.ZoneTag) =>
        new() { Id = id, Name = id, Url = $"https://{id}.example.com", CloudflareZoneId = zone };

    private static SiteSettings WebAnalyticsSite(string id = "portfolio") => new()
    {
        Id = id,
        Name = id,
        Url = $"https://{id}.example.com",
        WebAnalyticsSiteTag = TestValues.SiteTag,
        CloudflareAccountId = TestValues.AccountTag,
    };

    private static string ZoneJson(params (string Day, long Requests, long PageViews, long Uniques, long Bytes)[] rows) =>
        """{"data":{"viewer":{"zones":[{"httpRequests1dGroups":[""" + string.Join(',', rows.Select(r =>
            $$$"""{"dimensions":{"date":"{{{r.Day}}}"},"sum":{"requests":{{{r.Requests}}},"pageViews":{{{r.PageViews}}},"bytes":{{{r.Bytes}}}},"uniq":{"uniques":{{{r.Uniques}}}}}""")) + """]}]}},"errors":null}""";

    private static string WebAnalyticsJson(params (string Day, long Visits, long PageViews)[] rows) =>
        """{"data":{"viewer":{"accounts":[{"rumPageloadEventsAdaptiveGroups":[""" + string.Join(',', rows.Select(r =>
            $$$"""{"count":{{{r.PageViews}}},"sum":{"visits":{{{r.Visits}}}},"dimensions":{"date":"{{{r.Day}}}"}}""")) + """]}]}},"errors":null}""";

    private const string GraphQlErrorJson =
        """{"data":null,"errors":[{"message":"zone 'x' does not have access to the path","path":["viewer","zones","0","httpRequests1dGroups"],"extensions":{"timestamp":"2026-03-15T12:00:00Z"}}]}""";

    [Fact]
    public void It_is_the_analytics_source_and_runs_every_hour()
    {
        AnalyticsCollector collector = Collector();

        Assert.Equal(SourceIds.SitesAnalytics, collector.SourceId);
        Assert.Equal("sites.analytics", collector.SourceId);
        Assert.Equal(TimeSpan.FromHours(1), collector.DefaultInterval);
    }

    [Fact]
    public async Task The_zone_query_goes_to_the_graphql_endpoint_with_the_bearer_token_and_the_tags_in_variables()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson());

        await Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        RecordedGraphQl request = Assert.Single(_handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/client/v4/graphql", request.Path);
        Assert.Equal("Bearer " + TestValues.Token, request.Authorization);
        Assert.True(request.IsZone);
        Assert.DoesNotContain('\n', request.Query);
        Assert.Contains("zones(filter: { zoneTag: $zoneTag })", request.Query);
        Assert.Contains("date_geq: $from, date_leq: $to", request.Query);
        Assert.Contains("sum { requests pageViews bytes } uniq { uniques }", request.Query);
        Assert.DoesNotContain(TestValues.ZoneTag, request.Query);
        Assert.Equal(TestValues.ZoneTag, request.Variables["zoneTag"]);
    }

    [Fact]
    public async Task The_web_analytics_query_is_scoped_to_the_account_and_filters_by_site_tag()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(WebAnalyticsJson());

        await Collector().CollectAsync(Context(WebAnalyticsSite()), TestContext.Current.CancellationToken);

        RecordedGraphQl request = Assert.Single(_handler.Requests);
        Assert.True(request.IsWebAnalytics);
        Assert.DoesNotContain('\n', request.Query);
        Assert.Contains("accounts(filter: { accountTag: $accountTag })", request.Query);
        Assert.Contains("rumPageloadEventsAdaptiveGroups(limit: 40, filter: { siteTag: $siteTag, date_geq: $from, date_leq: $to }", request.Query);
        Assert.Contains("count sum { visits } dimensions { date }", request.Query);
        Assert.DoesNotContain(TestValues.AccountTag, request.Query);
        Assert.DoesNotContain(TestValues.SiteTag, request.Query);
        Assert.Equal(TestValues.AccountTag, request.Variables["accountTag"]);
        Assert.Equal(TestValues.SiteTag, request.Variables["siteTag"]);
    }

    [Fact]
    public async Task It_maps_the_zone_dataset_and_reads_30_days_the_first_time()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson(
            ("2026-03-14", 1200, 900, 300, 5_000_000), ("2026-03-15", 80, 60, 20, 400_000)));

        int written = await Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        RecordedGraphQl request = Assert.Single(_handler.Requests);
        Assert.Equal("2026-02-14", request.Variables["from"]); // 30 days ending today
        Assert.Equal("2026-03-15", request.Variables["to"]);
        Assert.Equal(30, written); // every day of the window is stored; the ones without traffic as zero
        SitesDailyDocument day = _daily.Stored[("exemplo", "2026-03-14")];
        Assert.Equal(1200, day.Requests);
        Assert.Equal(900, day.PageViews);
        Assert.Equal(300, day.UniqueVisitors);
        Assert.Equal(5_000_000, day.Bytes);
        Assert.Null(day.Visits);
        Assert.Equal(0, _daily.Stored[("exemplo", "2026-02-14")].Requests);
        Assert.Equal(0, _daily.Stored[("exemplo", "2026-02-20")].Bytes);
    }

    [Fact]
    public async Task It_maps_the_web_analytics_dataset_to_visits_and_page_views()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(WebAnalyticsJson(("2026-03-14", 150, 400), ("2026-03-15", 20, 35)));

        await Collector().CollectAsync(Context(WebAnalyticsSite()), TestContext.Current.CancellationToken);

        SitesDailyDocument day = _daily.Stored[("portfolio", "2026-03-14")];
        Assert.Equal(150, day.Visits);
        Assert.Equal(400, day.PageViews);
        Assert.Null(day.Requests);
        Assert.Null(day.UniqueVisitors);
        Assert.Null(day.Bytes);
        Assert.Equal(0, _daily.Stored[("portfolio", "2026-02-20")].Visits);
    }

    [Fact]
    public async Task A_site_with_both_gets_requests_from_the_zone_and_visits_and_page_views_from_web_analytics()
    {
        SiteSettings both = ZoneSite() with { WebAnalyticsSiteTag = TestValues.SiteTag, CloudflareAccountId = TestValues.AccountTag };
        _handler.Respond = request => FakeCloudflareHandler.Json(request.IsZone
            ? ZoneJson(("2026-03-15", 1000, 700, 250, 9_000))
            : WebAnalyticsJson(("2026-03-15", 120, 333)));

        await Collector().CollectAsync(Context(both), TestContext.Current.CancellationToken);

        Assert.Equal(2, _handler.Requests.Count);
        SitesDailyDocument day = _daily.Stored[("exemplo", "2026-03-15")];
        Assert.Equal(1000, day.Requests);
        Assert.Equal(250, day.UniqueVisitors);
        Assert.Equal(9_000, day.Bytes);
        Assert.Equal(120, day.Visits);
        Assert.Equal(333, day.PageViews); // web analytics wins, not the zone's 700
    }

    [Fact]
    public async Task Later_runs_read_only_the_last_3_days()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson(("2026-03-13", 10, 9, 8, 7)));
        AnalyticsCollector collector = Collector();
        await collector.CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromHours(1));

        int written = await collector.CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        RecordedGraphQl second = _handler.Requests[1];
        Assert.Equal("2026-03-13", second.Variables["from"]);
        Assert.Equal("2026-03-15", second.Variables["to"]);
        Assert.Equal(3, written);
    }

    [Fact]
    public async Task A_new_site_gets_30_days_even_when_another_site_already_has_data()
    {
        _handler.Respond = request => FakeCloudflareHandler.Json(request.IsZone ? ZoneJson() : WebAnalyticsJson());
        await Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        await Collector().CollectAsync(Context(ZoneSite(), WebAnalyticsSite()), TestContext.Current.CancellationToken);

        RecordedGraphQl[] later = _handler.Requests.Skip(1).ToArray();
        Assert.Equal("2026-03-13", later.Single(r => r.IsZone).Variables["from"]);
        Assert.Equal("2026-02-14", later.Single(r => r.IsWebAnalytics).Variables["from"]);
    }

    [Fact]
    public async Task The_day_is_the_utc_date_not_the_local_one()
    {
        // 01:30 UTC on the 15th is still the 14th at UTC-3.
        _time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 15, 1, 30, 0, TimeSpan.Zero));
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Test-3", TimeSpan.FromHours(-3), "Test", "Test"));
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson(("2026-03-15", 5, 5, 5, 5)));

        await Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        Assert.Equal("2026-03-15", _handler.Requests.Single().Variables["to"]);
        Assert.Equal(5, _daily.Stored[("exemplo", "2026-03-15")].Requests);
    }

    [Fact]
    public async Task A_day_of_a_later_run_replaces_the_stored_one_and_older_days_stay()
    {
        _daily.Stored[("exemplo", "2026-03-14")] = new SitesDailyDocument { Site = "exemplo", Day = "2026-03-14", Requests = 1, PageViews = 1, UniqueVisitors = 1, Bytes = 1 };
        _daily.Stored[("exemplo", "2026-03-01")] = new SitesDailyDocument { Site = "exemplo", Day = "2026-03-01", Requests = 77 };
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson(("2026-03-14", 500, 400, 100, 9)));

        await Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        Assert.Equal(500, _daily.Stored[("exemplo", "2026-03-14")].Requests);
        Assert.Equal(77, _daily.Stored[("exemplo", "2026-03-01")].Requests);
    }

    [Fact]
    public async Task One_site_failing_with_a_graphql_error_does_not_stop_the_others_and_the_run_ends_in_a_provider_error()
    {
        _handler.Respond = request => request.Variables.GetValueOrDefault("zoneTag") == TestValues.OtherZoneTag
            ? FakeCloudflareHandler.Json(GraphQlErrorJson)
            : FakeCloudflareHandler.Json(request.IsZone ? ZoneJson(("2026-03-15", 10, 9, 8, 7)) : WebAnalyticsJson(("2026-03-15", 4, 6)));
        SiteSettings[] sites = [ZoneSite("a", TestValues.OtherZoneTag), WebAnalyticsSite("b"), ZoneSite("c")];

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(sites), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.Equal("A Cloudflare não devolveu os dados de um ou mais sites (o plano ou o período pode não permitir).", exception.Message);
        Assert.DoesNotContain(_daily.Stored.Keys, k => k.Site == "a");
        Assert.Contains(_daily.Stored.Keys, k => k.Site == "b");
        Assert.Contains(_daily.Stored.Keys, k => k.Site == "c");
        Assert.All(TestValues.Forbidden, text => Assert.DoesNotContain(text, exception.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task One_dataset_failing_keeps_what_the_site_already_had_and_stores_the_other()
    {
        SiteSettings both = ZoneSite() with { WebAnalyticsSiteTag = TestValues.SiteTag, CloudflareAccountId = TestValues.AccountTag };
        _daily.Stored[("exemplo", "2026-03-15")] = new SitesDailyDocument { Site = "exemplo", Day = "2026-03-15", Requests = 999, Bytes = 888, UniqueVisitors = 777, PageViews = 1 };
        _handler.Respond = request => request.IsZone
            ? FakeCloudflareHandler.Json(GraphQlErrorJson)
            : FakeCloudflareHandler.Json(WebAnalyticsJson(("2026-03-15", 12, 34)));

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(both), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        SitesDailyDocument day = _daily.Stored[("exemplo", "2026-03-15")];
        Assert.Equal(999, day.Requests); // the zone numbers are still the old ones
        Assert.Equal(12, day.Visits);
        Assert.Equal(34, day.PageViews);
    }

    [Fact]
    public async Task A_zone_the_token_cannot_see_is_a_site_error()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json("""{"data":{"viewer":{"zones":[]}},"errors":null}""");

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.Empty(_daily.Stored);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_token_is_unauthorized_and_stops_the_run(HttpStatusCode status)
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json("""{"success":false,"errors":[{"message":"Authentication error"}]}""", status);

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite("a"), ZoneSite("b")), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.Unauthorized, exception.Kind);
        Assert.Single(_handler.Requests);
        AssertSafe(exception);
    }

    [Fact]
    public async Task Too_many_requests_is_rate_limited_with_the_retry_after_in_seconds()
    {
        _handler.Respond = _ =>
        {
            HttpResponseMessage response = FakeCloudflareHandler.Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        };

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.RateLimited, exception.Kind);
        Assert.Equal(TimeSpan.FromSeconds(120), exception.RetryAfter);
        AssertSafe(exception);
    }

    [Fact]
    public async Task Retry_after_as_a_date_is_turned_into_a_wait_and_a_past_date_is_zero()
    {
        _handler.Respond = _ =>
        {
            HttpResponseMessage response = FakeCloudflareHandler.Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(Now.AddMinutes(5));
            return response;
        };
        CollectorException future = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        _handler.Respond = _ =>
        {
            HttpResponseMessage response = FakeCloudflareHandler.Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(Now.AddMinutes(-5));
            return response;
        };
        CollectorException past = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(TimeSpan.FromMinutes(5), future.RetryAfter);
        Assert.Equal(TimeSpan.Zero, past.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Other_http_errors_are_provider_errors(HttpStatusCode status)
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json("""{"errors":[{"message":"zone-0001-fictitious"}]}""", status);

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        AssertSafe(exception);
    }

    [Fact]
    public async Task A_network_failure_and_a_timeout_are_network_errors()
    {
        var down = new AnalyticsCollector(
            new CloudflareClient(new HttpClient(new ThrowingHandler(_ => new HttpRequestException("dns failure for api.cloudflare.com"))) { BaseAddress = CloudflareClient.BaseAddress }, _secrets, _time),
            _daily);
        var timeout = new AnalyticsCollector(
            new CloudflareClient(new HttpClient(new ThrowingHandler(_ => new TaskCanceledException("timed out"))) { BaseAddress = CloudflareClient.BaseAddress }, _secrets, _time),
            _daily);

        CollectorException first = await Assert.ThrowsAsync<CollectorException>(() => down.CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));
        CollectorException second = await Assert.ThrowsAsync<CollectorException>(() => timeout.CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.Network, first.Kind);
        Assert.Equal(CollectorErrorKind.Network, second.Kind);
        AssertSafe(first);
        AssertSafe(second);
    }

    [Fact]
    public async Task Cancelling_the_run_is_not_a_network_error()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Collector().CollectAsync(Context(ZoneSite()), cancellation.Token));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("""{"data":{"viewer":{"zones":[{"httpRequests1dGroups":[{"dimensions":{"date":"2026-03-15"},"sum":{"requests":"many"}}]}]}}}""")]
    public async Task An_unreadable_answer_is_a_provider_error_without_quoting_it(string body)
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(body);

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.DoesNotContain("many", exception.Message);
        AssertSafe(exception);
    }

    [Fact]
    public async Task A_row_with_a_bad_date_makes_the_site_fail_and_nothing_of_it_is_written()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson(("15/03/2026", 1, 1, 1, 1)));

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.ProviderError, exception.Kind);
        Assert.Empty(_daily.Stored);
    }

    [Fact]
    public async Task Without_a_token_it_is_not_configured_and_sends_nothing()
    {
        _secrets = new FakeSecretStore();

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.NotConfigured, exception.Kind);
        Assert.Empty(_handler.Requests);
        AssertSafe(exception);
    }

    [Fact]
    public async Task Without_a_zone_or_a_complete_web_analytics_site_it_is_not_configured()
    {
        SiteSettings tagWithoutAccount = new() { Id = "x", Name = "x", Url = "https://x.example.com", WebAnalyticsSiteTag = TestValues.SiteTag };
        SiteSettings plain = new() { Id = "y", Name = "y", Url = "https://y.example.com" };

        CollectorException none = await Assert.ThrowsAsync<CollectorException>(() => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));
        CollectorException incomplete = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(tagWithoutAccount, plain), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.NotConfigured, none.Kind);
        Assert.Equal(CollectorErrorKind.NotConfigured, incomplete.Kind);
        Assert.Empty(_handler.Requests);
        AssertSafe(incomplete);
    }

    [Fact]
    public async Task The_token_is_only_sent_as_the_authorization_header()
    {
        _handler.Respond = _ => FakeCloudflareHandler.Json(ZoneJson());

        await Collector().CollectAsync(Context(ZoneSite()), TestContext.Current.CancellationToken);

        RecordedGraphQl request = Assert.Single(_handler.Requests);
        Assert.DoesNotContain(TestValues.Token, request.Query);
        Assert.DoesNotContain(request.Variables.Values, v => v.Contains(TestValues.Token, StringComparison.Ordinal));
    }

    private static void AssertSafe(CollectorException exception) =>
        Assert.All(TestValues.Forbidden, text => Assert.DoesNotContain(text, exception.Message, StringComparison.OrdinalIgnoreCase));
}

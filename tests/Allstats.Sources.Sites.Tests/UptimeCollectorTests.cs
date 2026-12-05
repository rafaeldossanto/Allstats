using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Sources.Sites.Tests.Support;
using Allstats.Sources.Sites.Uptime;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Sources.Sites.Tests;

public sealed class UptimeCollectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeSiteProbe _probe = new();
    private readonly FakeSitesCheckRepository _checks = new();

    private UptimeCollector Collector() => new(_probe, _checks);

    private CollectionContext Context(params SiteSettings[] sites) =>
        new(new AllstatsSettings { Sites = sites }, _time, _time.GetUtcNow(), CollectionTrigger.Scheduled);

    private static SiteSettings Site(string id, string url) => new() { Id = id, Name = id, Url = url };

    [Fact]
    public void It_is_the_uptime_source_and_runs_every_five_minutes()
    {
        UptimeCollector collector = Collector();

        Assert.Equal(SourceIds.SitesUptime, collector.SourceId);
        Assert.Equal("sites.uptime", collector.SourceId);
        Assert.Equal(TimeSpan.FromMinutes(5), collector.DefaultInterval);
    }

    [Fact]
    public async Task A_site_that_answers_is_up_with_status_latency_and_the_days_left_on_the_certificate()
    {
        _probe.Answers["https://exemplo.com/"] = new SiteProbeResult(200, TimeSpan.FromMilliseconds(123.6), Now.AddDays(47).AddHours(5));

        int written = await Collector().CollectAsync(Context(Site("exemplo", "https://exemplo.com")), TestContext.Current.CancellationToken);

        Assert.Equal(1, written);
        SiteCheckDocument check = Assert.Single(_checks.Stored);
        Assert.Equal("exemplo", check.Site);
        Assert.Equal(Now, check.At);
        Assert.True(check.IsUp);
        Assert.Equal(200, check.HttpStatus);
        Assert.Equal(124, check.LatencyMs);
        Assert.Equal(47, check.CertificateDaysLeft); // whole days, rounded down
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(204, true)]
    [InlineData(301, true)]
    [InlineData(399, true)]
    [InlineData(400, false)]
    [InlineData(404, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    public async Task Only_2xx_and_3xx_count_as_up_and_the_status_is_kept_either_way(int status, bool up)
    {
        _probe.Answers["https://exemplo.com/"] = new SiteProbeResult(status, TimeSpan.FromMilliseconds(80), null);

        await Collector().CollectAsync(Context(Site("exemplo", "https://exemplo.com")), TestContext.Current.CancellationToken);

        SiteCheckDocument check = Assert.Single(_checks.Stored);
        Assert.Equal(up, check.IsUp);
        Assert.Equal(status, check.HttpStatus);
        Assert.Equal(80, check.LatencyMs);
    }

    [Fact]
    public async Task A_site_that_does_not_answer_is_data_not_an_error()
    {
        // The fake probe knows no answer for this URL: a timeout or a refused connection.
        int written = await Collector().CollectAsync(Context(Site("exemplo", "https://exemplo.com")), TestContext.Current.CancellationToken);

        Assert.Equal(1, written);
        SiteCheckDocument check = Assert.Single(_checks.Stored);
        Assert.False(check.IsUp);
        Assert.Null(check.HttpStatus);
        Assert.Null(check.LatencyMs);
        Assert.Null(check.CertificateDaysLeft);
    }

    [Fact]
    public async Task An_expired_certificate_is_a_site_down_with_negative_days_left()
    {
        _probe.Answers["https://exemplo.com/"] = new SiteProbeResult(null, null, Now.AddDays(-3).AddHours(-1));

        await Collector().CollectAsync(Context(Site("exemplo", "https://exemplo.com")), TestContext.Current.CancellationToken);

        SiteCheckDocument check = Assert.Single(_checks.Stored);
        Assert.False(check.IsUp);
        Assert.Equal(-4, check.CertificateDaysLeft);
    }

    [Fact]
    public async Task Every_configured_site_is_checked_and_one_down_does_not_hide_the_other()
    {
        _probe.Answers["https://portfolio.example.com/"] = new SiteProbeResult(200, TimeSpan.FromMilliseconds(200), Now.AddDays(9));

        int written = await Collector().CollectAsync(
            Context(Site("exemplo", "https://exemplo.com"), Site("portfolio", "https://portfolio.example.com")),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, written);
        Assert.False(_checks.Stored.Single(c => c.Site == "exemplo").IsUp);
        Assert.True(_checks.Stored.Single(c => c.Site == "portfolio").IsUp);
    }

    [Fact]
    public async Task No_site_configured_is_not_configured_and_probes_nothing()
    {
        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));

        Assert.Equal(CollectorErrorKind.NotConfigured, exception.Kind);
        Assert.Empty(_probe.Probed);
    }

    [Fact]
    public async Task Sites_without_a_usable_url_or_id_are_skipped_and_only_those_means_not_configured()
    {
        _probe.Answers["https://exemplo.com/"] = new SiteProbeResult(200, TimeSpan.FromMilliseconds(10), null);
        SiteSettings[] unusable =
        [
            Site("sem-url", ""),
            Site("relativa", "/pagina"),
            Site("ftp", "ftp://exemplo.com"),
            Site("", "https://exemplo.com"),
        ];

        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(unusable), TestContext.Current.CancellationToken));
        Assert.Equal(CollectorErrorKind.NotConfigured, exception.Kind);

        await Collector().CollectAsync(Context([.. unusable, Site("exemplo", "https://exemplo.com"), Site("exemplo", "https://exemplo.com")]), TestContext.Current.CancellationToken);

        Assert.Equal("exemplo", Assert.Single(_checks.Stored).Site);
        Assert.Single(_probe.Probed);
    }

    [Fact]
    public async Task A_plain_http_site_has_no_certificate_days()
    {
        _probe.Answers["http://exemplo.com/"] = new SiteProbeResult(200, TimeSpan.FromMilliseconds(30), null);

        await Collector().CollectAsync(Context(Site("exemplo", "http://exemplo.com")), TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(_checks.Stored).CertificateDaysLeft);
    }

    [Fact]
    public async Task The_message_of_a_failure_has_no_site_in_it()
    {
        CollectorException exception = await Assert.ThrowsAsync<CollectorException>(
            () => Collector().CollectAsync(Context(), TestContext.Current.CancellationToken));

        Assert.All(TestValues.Forbidden, text => Assert.DoesNotContain(text, exception.Message, StringComparison.OrdinalIgnoreCase));
    }
}

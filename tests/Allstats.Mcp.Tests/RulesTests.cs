using System.Text.Json;
using System.Text.Json.Nodes;
using Allstats.Core.Collection;
using Allstats.Mcp.Tools;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;

namespace Allstats.Mcp.Tests;

/// <summary>The pure helpers of the tools, without a server.</summary>
public sealed class RulesTests
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 3, 20, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_long_list_is_cut_to_fit_and_says_so()
    {
        List<string> items = Enumerable.Range(0, 100).Select(i => $"item-{i:000}-" + new string('x', 90)).ToList();

        string json = McpJson.WriteList(items, false);
        Assert.Contains("\"truncated\":false", json);

        string fitted = McpJson.WriteFitted(items, false, (some, cut) => ListResult<string>.Of(some, cut), maxChars: 2_000);
        Assert.True(fitted.Length <= 2_000);
        using JsonDocument document = JsonDocument.Parse(fitted);
        Assert.True(document.RootElement.GetProperty("truncated").GetBoolean());
        int count = document.RootElement.GetProperty("count").GetInt32();
        Assert.InRange(count, 1, 99);
        Assert.Equal(items.Take(count), document.RootElement.GetProperty("items").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void A_month_compares_with_the_same_days_of_the_month_before()
    {
        DayPeriod march = ToolInput.Period(null, null, "2026-03", Clock);
        Assert.Equal(new DayPeriod("2026-03-01", "2026-03-20", "2026-03"), march);
        Assert.Equal(new DayPeriod("2026-02-01", "2026-02-20", "2026-02"), march.Previous());

        DayPeriod january = ToolInput.Period(null, null, "2026-01", Clock);
        Assert.Equal("2026-01-31", january.To);
        Assert.Equal(new DayPeriod("2025-12-01", "2025-12-31", "2025-12"), january.Previous());

        DayPeriod fullMarch = new("2026-03-01", "2026-03-31", "2026-03");
        Assert.Equal("2026-02-28", fullMarch.Previous().To);
    }

    [Fact]
    public void A_range_compares_with_the_same_number_of_days_before()
    {
        DayPeriod week = ToolInput.Period("2026-03-14", "2026-03-20", null, Clock);

        Assert.Equal(7, week.Days);
        Assert.Equal(new DayPeriod("2026-03-07", "2026-03-13", null), week.Previous());
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("março")]
    public void A_bad_or_future_month_is_refused(string month)
    {
        Assert.Throws<McpException>(() => ToolInput.Period(null, null, month, Clock));
        Assert.Throws<McpException>(() => ToolInput.Period(null, null, "2026-04", Clock));
        Assert.Throws<McpException>(() => ToolInput.Period("2026-03-01", null, "2026-03", Clock));
    }

    [Fact]
    public void Text_is_folded_for_search()
    {
        Assert.Equal("pao de acucar", ToolInput.Fold("  Pão   de AÇÚCAR "));
        Assert.Equal("netflix com", FinanceAnalysis.PayeeKey("NETFLIX.COM 12/03"));
        Assert.Equal(FinanceAnalysis.PayeeKey("Netflix.com 14/04"), FinanceAnalysis.PayeeKey("NETFLIX.COM 12/03"));
    }

    [Fact]
    public void A_weekly_habit_is_recurring_but_not_a_subscription()
    {
        List<Charge> coffee = Enumerable.Range(0, 12)
            .Select(i => new Charge("Café Exemplo", DayKey.AddDays("2026-01-02", 7 * i), 8m + (i % 3), "Eating out"))
            .ToList();

        RecurringCharge found = Assert.Single(FinanceAnalysis.Recurring(coffee, 3, 3, "2026-03-20"));

        Assert.Equal("weekly", found.Cadence);
        Assert.False(found.LikelySubscription);
        Assert.True(found.Active);
        Assert.Equal("Eating out", found.Category);
    }

    [Fact]
    public void A_subscription_that_stopped_is_not_active()
    {
        List<Charge> gym = new[] { "2025-10-10", "2025-11-10", "2025-12-10" }.Select(d => new Charge("ACADEMIA EXEMPLO", d, 99m, null)).ToList();

        RecurringCharge found = Assert.Single(FinanceAnalysis.Recurring(gym, 6, 3, "2026-03-20"));

        Assert.True(found.LikelySubscription);
        Assert.False(found.Active);
        Assert.Equal(49.5m, found.MonthlyAverage);
    }

    [Fact]
    public void A_payee_seen_in_too_few_months_is_left_out()
    {
        List<Charge> once = [new("Loja Exemplo", "2026-03-01", 10m, null), new("Loja Exemplo", "2026-03-02", 10m, null)];

        Assert.Empty(FinanceAnalysis.Recurring(once, 6, 2, "2026-03-20"));
    }

    [Theory]
    [InlineData(new[] { "23:30", "00:30" }, "00:00")]
    [InlineData(new[] { "22:00", "23:00" }, "22:30")]
    [InlineData(new[] { "07:00", "08:00" }, "07:30")]
    public void Clock_times_average_across_midnight(string[] clocks, string expected)
    {
        Assert.Equal(expected, HealthTools.AverageClock(clocks));
    }

    [Fact]
    public void Every_source_has_a_default_interval()
    {
        Assert.All(SourceIds.All, s => Assert.True(SourceDefaults.Interval(s) > TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromHours(6), SourceDefaults.Interval(SourceIds.Finance));
        Assert.Throws<ArgumentException>(() => SourceDefaults.Interval("desconhecida"));
    }

    [Fact]
    public void Stream_summary_keeps_every_point_up_to_the_asked_count_and_averages_beyond()
    {
        JsonNode streams = JsonNode.Parse("""{"watts":{"data":[100,200,300,400]},"latlng":{"data":[[1,2]]}}""")!;

        StravaTools.StreamSummary whole = StravaTools.Summarize(streams, 10).Single();
        Assert.Equal([100d, 200d, 300d, 400d], whole.Series);

        StravaTools.StreamSummary halved = StravaTools.Summarize(streams, 2).Single();
        Assert.Equal([150d, 350d], halved.Series);
        Assert.Equal(4, halved.Samples);
    }

    [Theory]
    [InlineData("map", true)]
    [InlineData("city", true)]
    [InlineData("State", true)]
    [InlineData("country", true)]
    [InlineData("start_latlng", true)]
    [InlineData("summary_polyline", true)]
    [InlineData("location_city", true)]
    [InlineData("start_latitude", true)]
    [InlineData("end_longitude", true)]
    [InlineData("resource_state", false)]
    [InlineData("timezone", false)]
    [InlineData("device_name", false)]
    [InlineData("distance", false)]
    public void Place_fields_are_known_by_name(string key, bool place) => Assert.Equal(place, StravaTools.IsLocationKey(key));

    [Fact]
    public void Places_are_removed_at_any_depth()
    {
        JsonNode? node = StravaTools.WithoutLocation(JsonNode.Parse("""
            {"resource_state":3,"city":"Cidade Exemplo","clubs":[{"name":"Clube Exemplo","state":"Estado Exemplo","country":"Pais Exemplo"}],
             "segment_efforts":[{"segment":{"distance":800,"location_city":"Cidade Exemplo","start_latitude":-23.5,"end_latlng":[1,2]}}]}
            """));

        Assert.Equal(
            """{"resource_state":3,"clubs":[{"name":"Clube Exemplo"}],"segment_efforts":[{"segment":{"distance":800}}]}""",
            node!.ToJsonString());
    }
}

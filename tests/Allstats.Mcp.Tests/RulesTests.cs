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

    [Fact]
    public void A_shape_keeps_only_its_fields_each_with_the_kind_it_names()
    {
        JsonShape shape = JsonShape.Values("a", "b").With("c", JsonShape.Values("d"));

        JsonNode? kept = shape.Apply(JsonNode.Parse("""{"a":1,"b":{"x":1},"c":[{"d":2,"e":3},5],"z":"novo campo"}"""));

        Assert.Equal("""{"a":1,"c":[{"d":2}]}""", kept!.ToJsonString());
        Assert.Null(shape.Apply(JsonValue.Create(1)));
        Assert.Null(shape.Apply(null));
    }

    [Fact]
    public void An_activity_keeps_its_numbers_and_loses_every_place()
    {
        JsonNode? kept = StravaFields.Activity.Apply(JsonNode.Parse("""
            {"id":9,"name":"Corrida","distance":5000,"sport_type":"Run","timezone":"(GMT-03:00) America/Exemplo","utc_offset":-10800,
             "start_latlng":[-23.5,-46.6],"end_latlng":[-23.6,-46.7],"map":{"id":"a9","summary_polyline":"abc"},
             "location_city":"Cidade Exemplo","location_state":"Estado Exemplo","location_country":"Pais Exemplo",
             "description":"Volta pela Rua Exemplo","embed_token":"token-exemplo","photos":{"count":1},"athlete":{"id":1},
             "gear":{"id":"g1","name":"Tênis Exemplo","distance":42000},
             "laps":[{"name":"Lap 1","distance":5000,"athlete":{"id":1},"activity":{"id":9}}],
             "best_efforts":[{"name":"1k","elapsed_time":290,"segment":{"id":5}}],
             "segment_efforts":[{"name":"Subida Exemplo","elapsed_time":120,"segment":{"id":77,"name":"Subida Exemplo","city":"Cidade Exemplo",
               "state":"Estado Exemplo","country":"Pais Exemplo","start_latlng":[1,2],"distance":800,"average_grade":4.5}}]}
            """));

        Assert.Equal(
            """{"id":9,"name":"Corrida","distance":5000,"sport_type":"Run","gear":{"id":"g1","name":"Tênis Exemplo","distance":42000},"laps":[{"name":"Lap 1","distance":5000}],"best_efforts":[{"name":"1k","elapsed_time":290}],"segment_efforts":[{"elapsed_time":120,"segment":{"distance":800,"average_grade":4.5}}]}""",
            kept!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public void The_profile_keeps_the_athlete_and_the_gear_and_loses_every_place()
    {
        JsonNode? kept = StravaFields.Profile.Apply(JsonNode.Parse("""
            {"id":1,"username":"ana-exemplo","firstname":"Ana","city":"Cidade Exemplo","state":"Estado Exemplo","country":"Pais Exemplo",
             "bio":"Corro na Praia Exemplo","profile":"https://example.com/foto.jpg","weight":60.5,"measurement_preference":"meters",
             "clubs":[{"name":"Clube Exemplo","city":"Cidade Exemplo"}],"shoes":[{"id":"g1","name":"Tênis Exemplo","distance":42000,"primary":true}]}
            """));

        Assert.Equal(
            """{"firstname":"Ana","weight":60.5,"measurement_preference":"meters","shoes":[{"id":"g1","name":"Tênis Exemplo","distance":42000,"primary":true}]}""",
            kept!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public void Totals_and_zones_keep_their_numbers()
    {
        JsonNode? stats = StravaFields.Stats.Apply(JsonNode.Parse("""{"biggest_ride_distance":80000,"ytd_run_totals":{"count":40,"distance":300000},"novo":{"x":1}}"""));
        JsonNode? zones = StravaFields.Zones.Apply(JsonNode.Parse("""{"heart_rate":{"custom_zones":false,"zones":[{"min":0,"max":120}]},"power":{"zones":[{"min":0,"max":150}]}}"""));

        Assert.Equal("""{"biggest_ride_distance":80000,"ytd_run_totals":{"count":40,"distance":300000}}""", stats!.ToJsonString());
        Assert.Equal("""{"heart_rate":{"custom_zones":false,"zones":[{"min":0,"max":120}]},"power":{"zones":[{"min":0,"max":150}]}}""", zones!.ToJsonString());
    }
}

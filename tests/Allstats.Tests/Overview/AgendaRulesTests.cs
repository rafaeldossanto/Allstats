using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Microsoft.Extensions.Time.Testing;

namespace Allstats.Tests.Overview;

public class AgendaRulesTests
{
    private static FakeTimeProvider Clock()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        return time;
    }

    private static FinanceOverview Bills(params UpcomingBill[] bills) => new(
        null, null, null, null, null, null, [], new SpendingComparison(0, 0), [], bills, []);

    private static UpcomingBill Bill(string due, decimal total = 100m, string? institution = "Banco Exemplo", string? account = "Cartão") =>
        new("b-" + due, institution, account, due, null, total, null);

    private static AiOverview Ai(params AiProviderOverview[] providers) => new(null, new AiTotalOverview(0, [], null, null), providers);

    private static AiProviderOverview Provider(string id, DateTimeOffset? weeklyReset = null, DateTimeOffset? cycleEnd = null) =>
        new(id, 0, [], null, null, null, weeklyReset, null, null, null, null, null, null, null, cycleEnd, null);

    private static SitesOverview Sites(params (string Name, int? Days)[] sites) => new(
        null, null, sites.Select(s => new SiteOverview(s.Name, s.Name, "https://" + s.Name + ".example.com", null, s.Days, null, null, null, null, [])).ToList());

    [Fact]
    public void It_puts_bills_ai_limits_and_certificates_in_date_order()
    {
        FakeTimeProvider time = Clock();
        var reset = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

        IReadOnlyList<AgendaItem> items = AgendaRules.Build(
            Bills(Bill("2026-12-05", 450m)),
            Ai(Provider("claude", weeklyReset: reset, cycleEnd: new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero))),
            Sites(("a", 9)),
            time);

        Assert.Equal(
            [AgendaKind.AiWeeklyReset, AgendaKind.Bill, AgendaKind.Certificate, AgendaKind.AiCycleEnd],
            items.Select(i => i.Kind));
        Assert.Equal(["2026-12-05", "2026-12-05", "2026-12-11", "2026-12-20"], items.Select(i => i.Day));
        Assert.Equal("Banco Exemplo · Cartão", items[1].Subject);
        Assert.Equal(450m, items[1].Amount);
        Assert.Equal(reset, items[0].At);
        Assert.Equal("a", items[2].Subject);
    }

    [Fact]
    public void Past_and_far_away_items_are_left_out()
    {
        FakeTimeProvider time = Clock();

        IReadOnlyList<AgendaItem> items = AgendaRules.Build(
            Bills(Bill("2026-12-01"), Bill("2026-12-02"), Bill(DayKey.AddDays("2026-12-02", AgendaRules.HorizonDays + 1))),
            Ai(Provider("claude", weeklyReset: time.GetUtcNow().AddHours(-1), cycleEnd: time.GetUtcNow().AddDays(45))),
            Sites(("expired", -2), ("far", 90), ("unknown", null)),
            time);

        AgendaItem only = Assert.Single(items);
        Assert.Equal("2026-12-02", only.Day);
    }

    [Fact]
    public void It_keeps_at_most_six_items_and_names_a_bill_without_names()
    {
        FakeTimeProvider time = Clock();
        UpcomingBill[] bills = Enumerable.Range(3, 10).Select(d => Bill($"2026-12-{d:00}", institution: null, account: " ")).ToArray();

        IReadOnlyList<AgendaItem> items = AgendaRules.Build(Bills(bills), null, null, time);

        Assert.Equal(AgendaRules.MaxItems, items.Count);
        Assert.Equal("2026-12-03", items[0].Day);
        Assert.All(items, i => Assert.Equal("Cartão", i.Subject));
    }

    [Fact]
    public void Nothing_read_gives_nothing()
    {
        Assert.Empty(AgendaRules.Build(null, null, null, Clock()));
    }
}

public class ActivityHighlightsTests
{
    private static (List<string> Days, List<decimal> Values) Series(params decimal[] values)
    {
        string first = DayKey.AddDays("2026-12-02", -(values.Length - 1));
        return (DayKey.Range(first, "2026-12-02").ToList(), values.ToList());
    }

    [Fact]
    public void The_current_streak_may_end_yesterday_and_the_longest_is_kept()
    {
        // ... 4 days on, 1 off, 2 on, today still empty.
        (List<string> days, List<decimal> values) = Series(0, 1, 2, 3, 4, 0, 5, 6, 0);

        ActivityHighlights h = ActivityHighlights.From(days, values);

        Assert.True(h.HasActivity);
        Assert.Equal(9, h.Days);
        Assert.Equal(6, h.ActiveDays);
        Assert.Equal(2, h.CurrentStreak);
        Assert.Equal(4, h.LongestStreak);
        Assert.Equal(days[7], h.BestDay);
        Assert.Equal(6m, h.BestValue);
        Assert.Equal(21m / 6, h.AveragePerActiveDay);
    }

    [Fact]
    public void A_gap_before_yesterday_ends_the_current_streak()
    {
        (List<string> days, List<decimal> values) = Series(3, 0, 0);

        Assert.Equal(0, ActivityHighlights.From(days, values).CurrentStreak);
    }

    [Fact]
    public void It_compares_the_last_30_days_with_the_30_before_and_finds_the_strongest_weekday()
    {
        var values = new decimal[90];
        values[0] = 1000; // older than 60 days: in neither window
        values[45] = 10; // 44 days ago
        values[80] = 20; // 9 days ago
        values[89] = 5; // today
        (List<string> days, List<decimal> list) = Series(values);

        ActivityHighlights h = ActivityHighlights.From(days, list);

        Assert.Equal(25m, h.Last30);
        Assert.Equal(10m, h.Previous30);
        Assert.Equal(DayKey.Parse(days[0]).DayOfWeek, h.StrongestWeekday);
        Assert.Equal(1, h.CurrentStreak);
    }

    [Fact]
    public void No_activity_has_nothing_to_tell()
    {
        (List<string> days, List<decimal> values) = Series(0, 0, 0);

        ActivityHighlights h = ActivityHighlights.From(days, values);

        Assert.False(h.HasActivity);
        Assert.Null(h.BestDay);
        Assert.Null(h.StrongestWeekday);
        Assert.Equal(0m, h.AveragePerActiveDay);
    }
}

using Allstats.App.Formatting;
using Allstats.App.ViewModels;
using Allstats.Core.Collection;
using Allstats.Core.Overview;

namespace Allstats.Tests.App;

public class ActivityViewModelTests
{
    private sealed class FakeActivityQuery(ActivityOverview value) : IActivityQuery
    {
        public int Calls { get; private set; }

        public Task<ActivityOverview> GetAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(value);
        }
    }

    private static ActivityOverview Sample(string today)
    {
        string from = ActivityCalendar.FirstDay(today);
        IReadOnlyList<string> days = DayKey.Range(from, today);
        return new ActivityOverview(
            from,
            today,
            days.Select((d, i) => new DailyPoint<long>(d, i % 3 == 0 ? 0 : 1_000_000L * (i % 7))).ToList(),
            days.Select((d, i) => new DailyPoint<decimal>(d, i % 2 == 0 ? 0m : 12.5m * (i % 5))).ToList());
    }

    private static (Harness H, FakeActivityQuery Query, AiViewModel Ai, ActivityViewModel Activity) Rig()
    {
        var h = new Harness();
        var query = new FakeActivityQuery(Sample(DayKey.Today(h.Time)));
        var finance = new FinanceViewModel(new FakeQuery<FinanceOverview>(Samples.Finance()), h.Context);
        var ai = new AiViewModel(new FakeQuery<AiOverview>(Samples.Ai()), h.Context);
        return (h, query, ai, new ActivityViewModel(query, h.Display, ai, finance));
    }

    [Fact]
    public async Task It_reads_after_the_AI_area_and_lays_out_53_weeks_of_seven_squares()
    {
        (_, FakeActivityQuery query, AiViewModel ai, ActivityViewModel activity) = Rig();

        await ai.RefreshAsync();

        Assert.Equal(1, query.Calls);
        Assert.True(activity.HasData);
        Assert.Equal(ActivityCalendar.Weeks, activity.Weeks.Count);
        Assert.All(activity.Weeks, w => Assert.Equal(7, w.Days.Count));
        Assert.All(activity.Weeks, w => Assert.Equal(DayOfWeek.Sunday, DayKey.Parse(w.Days[0].Day).DayOfWeek));
        Assert.Contains(activity.Weeks, w => w.MonthLabel.Length > 0);
        Assert.Equal(ActivityCalendar.Levels + 1, activity.Legend.Count);
        Assert.Contains("tokens", activity.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clicking_the_money_icon_shows_spending_and_hidden_values_mask_it()
    {
        (Harness h, _, AiViewModel ai, ActivityViewModel activity) = Rig();
        await ai.RefreshAsync();

        activity.IsSpending = true;

        Assert.Equal(ActivityMetric.Spending, activity.Metric);
        Assert.False(activity.IsTokens);
        Assert.All(activity.Weeks.SelectMany(w => w.Days), c => Assert.Equal(ActivityMetric.Spending, c.Metric));
        Assert.Contains("R$", activity.Summary, StringComparison.Ordinal);

        h.Display.HideValues = true;

        Assert.True(activity.IsMasked);
        Assert.Contains(PtBr.Mask, activity.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(activity.Weeks.SelectMany(w => w.Days), c => c.Tooltip.Contains("R$", StringComparison.Ordinal));

        activity.IsTokens = true;

        Assert.False(activity.IsMasked);
    }

    [Fact]
    public async Task The_third_icon_shows_tokens_and_spending_together_in_split_squares()
    {
        (Harness h, _, AiViewModel ai, ActivityViewModel activity) = Rig();
        await ai.RefreshAsync();

        activity.IsBoth = true;

        Assert.Equal(ActivityMetric.Both, activity.Metric);
        Assert.False(activity.IsTokens || activity.IsSpending);
        List<ActivityCell> cells = activity.Weeks.SelectMany(w => w.Days).Where(c => c.IsVisible).ToList();
        Assert.All(cells, c => Assert.Equal(ActivityMetric.Both, c.Metric));
        Assert.Contains(cells, c => c.Level == 0 && c.SpendingLevel > 0); // spending on a day without AI
        Assert.Contains(cells, c => c.Level > 0 && c.SpendingLevel == 0); // AI on a day without spending
        Assert.All(cells, c => Assert.Contains(" tokens · R$", c.Tooltip, StringComparison.Ordinal));
        Assert.Contains("tokens e R$", activity.Summary, StringComparison.Ordinal);
        Assert.Equal(["Dias com IA", "Dias com gasto", "Tokens · 30 dias", "Gastos · 30 dias", "Dias com os dois", "Sequência de IA"],
            activity.Highlights.Select(f => f.Label));

        h.Display.HideValues = true;

        Assert.True(activity.IsMasked);
        Assert.DoesNotContain(activity.Weeks.SelectMany(w => w.Days), c => c.Tooltip.Contains("R$", StringComparison.Ordinal));
        Assert.DoesNotContain(activity.Highlights, f => f.Value.Contains("R$", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_highlights_follow_the_metric_and_hide_money()
    {
        (Harness h, _, AiViewModel ai, ActivityViewModel activity) = Rig();
        await ai.RefreshAsync();

        Assert.Equal(6, activity.Highlights.Count);
        Assert.Equal("Dias ativos", activity.Highlights[0].Label);
        Assert.All(activity.Highlights.Skip(2).Take(3), f => Assert.Contains(" mi", f.Value, StringComparison.Ordinal));

        activity.IsSpending = true;

        Assert.All(activity.Highlights.Skip(2).Take(3), f => Assert.Contains("R$", f.Value, StringComparison.Ordinal));

        h.Display.HideValues = true;

        Assert.DoesNotContain(activity.Highlights, f => f.Value.Contains("R$", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_year_without_activity_says_so_instead_of_facts()
    {
        var h = new Harness();
        string today = DayKey.Today(h.Time);
        string from = ActivityCalendar.FirstDay(today);
        IReadOnlyList<string> days = DayKey.Range(from, today);
        var query = new FakeActivityQuery(new ActivityOverview(
            from, today, days.Select(d => new DailyPoint<long>(d, 0)).ToList(), days.Select(d => new DailyPoint<decimal>(d, 0m)).ToList()));
        var finance = new FinanceViewModel(new FakeQuery<FinanceOverview>(Samples.Finance()), h.Context);
        var ai = new AiViewModel(new FakeQuery<AiOverview>(Samples.Ai()), h.Context);
        var activity = new ActivityViewModel(query, h.Display, ai, finance);

        await ai.RefreshAsync();

        ActivityFact only = Assert.Single(activity.Highlights);
        Assert.Equal("Sem atividade", only.Label);
    }

    [Theory]
    [InlineData(120, 100, "+20% vs. anterior")]
    [InlineData(80, 100, "−20% vs. anterior")]
    [InlineData(100, 100, "0% vs. anterior")]
    [InlineData(50, 0, "nada antes disso")]
    [InlineData(0, 0, "igual ao anterior")]
    public void The_30_day_change_reads_as_a_percentage(int last, int previous, string expected)
    {
        Assert.Equal(expected, ActivityViewModel.Change(last, previous));
    }
}


using Cockpit.App.Formatting;
using Cockpit.App.ViewModels;
using Cockpit.Core.Collection;
using Cockpit.Core.Overview;

namespace Cockpit.Tests.App;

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
}

using Allstats.Core.Collection;
using Allstats.Core.Overview;

namespace Allstats.Tests.Overview;

public class ActivityCalendarTests
{
    [Theory]
    [InlineData("2026-12-03")] // Thursday
    [InlineData("2026-12-06")] // Sunday
    [InlineData("2026-12-05")] // Saturday
    public void The_calendar_starts_on_a_Sunday_and_spans_53_weeks_up_to_today(string today)
    {
        DateOnly first = DayKey.Parse(ActivityCalendar.FirstDay(today));
        DateOnly last = DayKey.Parse(today);

        Assert.Equal(DayOfWeek.Sunday, first.DayOfWeek);
        int columns = ((last.DayNumber - first.DayNumber) / 7) + 1;
        Assert.Equal(ActivityCalendar.Weeks, columns);
    }

    [Fact]
    public void Nothing_is_level_zero_and_the_rest_split_into_quartiles()
    {
        decimal[] values = [0m, 1m, 2m, 3m, 4m, 5m, 6m, 7m, 8m, 0m];

        IReadOnlyList<int> levels = ActivityCalendar.Intensity(values);

        Assert.Equal(0, levels[0]);
        Assert.Equal(0, levels[^1]);
        Assert.Equal(1, levels[1]);
        Assert.Equal(ActivityCalendar.Levels, levels[8]);
        Assert.All(levels, l => Assert.InRange(l, 0, ActivityCalendar.Levels));
        Assert.Equal(levels.Skip(1).Take(8).Order(), levels.Skip(1).Take(8));
    }

    [Fact]
    public void One_huge_day_does_not_turn_every_other_day_pale()
    {
        decimal[] values = [10m, 11m, 12m, 13m, 1_000_000m];

        IReadOnlyList<int> levels = ActivityCalendar.Intensity(values);

        Assert.Equal(ActivityCalendar.Levels, levels[^1]);
        Assert.True(levels[3] >= 3);
    }

    [Fact]
    public void An_empty_year_is_all_level_zero()
    {
        Assert.All(ActivityCalendar.Intensity([0m, 0m, 0m]), l => Assert.Equal(0, l));
    }
}

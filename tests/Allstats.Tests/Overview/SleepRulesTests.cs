using Allstats.Core.Config;
using Allstats.Core.Overview;

namespace Allstats.Tests.Overview;

public class SleepRulesTests
{
    [Fact]
    public void The_debt_sums_what_each_night_fell_short_of_the_goal()
    {
        SleepDebt debt = SleepRules.Debt([420, 480, 400, 500, null, 450, 470], 480);

        Assert.Equal(60 + 0 + 80 + 0 + 30 + 10, debt.DebtMinutes);
        Assert.Equal(6, debt.NightsWithData);
        Assert.Equal(4, debt.NightsBelowGoal);
        Assert.Equal((420 + 480 + 400 + 500 + 450 + 470) / 6.0, debt.AverageMinutes);
    }

    [Fact]
    public void A_long_night_does_not_pay_back_a_short_one()
    {
        SleepDebt debt = SleepRules.Debt([360, 600], 480);

        Assert.Equal(120, debt.DebtMinutes);
        Assert.Equal(1, debt.NightsBelowGoal);
    }

    [Fact]
    public void Nights_without_a_record_are_unknown_not_zero()
    {
        SleepDebt none = SleepRules.Debt([null, null, null], 480);

        Assert.Equal(0, none.DebtMinutes);
        Assert.Equal(0, none.NightsWithData);
        Assert.Null(none.AverageMinutes);
        Assert.Equal(0, SleepRules.Debt([], 480).NightsWithData);
    }

    [Theory]
    [InlineData(480, 480)]
    [InlineData(420, 420)]
    [InlineData(180, 180)]
    [InlineData(840, 840)]
    [InlineData(179, 480)]
    [InlineData(841, 480)]
    [InlineData(0, 480)]
    public void The_sleep_goal_falls_back_to_eight_hours_outside_a_sane_range(int goal, int effective)
    {
        Assert.Equal(effective, new HealthSettings { SleepGoalMinutes = goal }.EffectiveSleepGoalMinutes);
    }

    [Fact]
    public void Efficiency_is_the_share_of_the_time_in_bed_spent_asleep()
    {
        Assert.Equal(90, new SleepSummary("2026-12-02", 432) { InBedMinutes = 480 }.Efficiency);
        Assert.Null(new SleepSummary("2026-12-02", 432).Efficiency);
        Assert.Equal(100, new SleepSummary("2026-12-02", 500) { InBedMinutes = 480 }.Efficiency);
    }
}

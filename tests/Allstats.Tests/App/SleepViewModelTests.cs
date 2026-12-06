using Allstats.App.Formatting;
using Allstats.App.ViewModels;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;

namespace Allstats.Tests.App;

public class SleepViewModelTests
{
    private static readonly int?[] Week = [420, 480, null, 450, 500, 390, 452];

    private static readonly SleepSummary LastNight = new("2026-12-02", 452)
    {
        Start = new DateTimeOffset(2026, 12, 1, 23, 10, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 12, 2, 7, 0, 0, TimeSpan.Zero),
        InBedMinutes = 470,
        DeepMinutes = 80,
        LightMinutes = 260,
        RemMinutes = 112,
        AwakeMinutes = 18,
        MinutesToFallAsleep = 12,
    };

    private static HealthOverview WithSleep() => Samples.Health() with
    {
        LastNightSleep = LastNight,
        SleepWeek = Week.Select((v, i) => new DailyPoint<int?>(DayKey.AddDays("2026-11-26", i), v)).ToList(),
        SleepNights = Week
            .Select((v, i) => (Day: DayKey.AddDays("2026-11-26", i), Minutes: v))
            .Where(n => n.Minutes.HasValue)
            .Select(n => n.Day == LastNight.Day ? LastNight : new SleepSummary(n.Day, n.Minutes!.Value))
            .ToList(),
    };

    private static async Task<(Harness H, HealthViewModel Vm)> Load(AllstatsSettings? settings = null)
    {
        var h = new Harness(settings);
        var vm = new HealthViewModel(new FakeQuery<HealthOverview>(WithSleep()), h.Context);
        await vm.RefreshAsync();
        return (h, vm);
    }

    [Fact]
    public async Task Last_night_shows_its_window_stages_efficiency_and_time_to_fall_asleep()
    {
        (_, HealthViewModel vm) = await Load();

        Assert.Equal("23:10 → 07:00 · 7 h 50 min na cama", vm.SleepWindowText);
        Assert.True(vm.HasSleepStages);
        Assert.Equal(["Profundo", "Leve", "REM", "Acordado"], vm.SleepStages.Select(s => s.Name));
        Assert.StartsWith("1 h 20 min · ", vm.SleepStages[0].Text, StringComparison.Ordinal);
        Assert.Equal("96%", vm.SleepEfficiencyText);
        Assert.Equal("12 min", vm.SleepFallAsleepText);
    }

    [Fact]
    public async Task The_debt_adds_up_the_hours_missing_from_the_goal_over_seven_nights()
    {
        (_, HealthViewModel vm) = await Load();

        // 60 + 0 + 30 + 0 + 90 + 28 minutes short of 8 hours; the night without a record is left out.
        Assert.Equal("3 h 28 min", vm.SleepDebtText);
        Assert.Equal("4 de 6 noites abaixo da meta", vm.SleepDebtCaption);
        Assert.Equal(Tone.Warning, vm.SleepDebtTone);
        Assert.Equal("meta de 8 h por noite", vm.SleepGoalText);
        Assert.Equal("8 h", vm.SleepGoalValueText);
        Assert.Equal(7, vm.SleepWeekBars.Count);
        Assert.False(vm.SleepWeekBars[2].HasData);
        Assert.True(vm.SleepWeekBars[0].IsBelowGoal);
        Assert.False(vm.SleepWeekBars[4].IsBelowGoal);
        Assert.Contains("faltaram 1 h", vm.SleepWeekBars[0].Tooltip, StringComparison.Ordinal);
        Assert.Equal("7 h 29 min", vm.SleepAverage7Text);
    }

    [Fact]
    public async Task The_debt_follows_the_goal_in_the_settings()
    {
        (_, HealthViewModel vm) = await Load(new AllstatsSettings { Health = new HealthSettings { SleepGoalMinutes = 420 } });

        Assert.Equal("30 min", vm.SleepDebtText);
        Assert.Equal("1 de 6 noites abaixo da meta", vm.SleepDebtCaption);
        Assert.Equal("meta de 7 h por noite", vm.SleepGoalText);
    }

    [Fact]
    public async Task Hidden_values_mask_the_sleep_card()
    {
        (Harness h, HealthViewModel vm) = await Load();

        await h.Display.SetAsync(true);

        Assert.Equal(PtBr.Mask, vm.SleepWindowText);
        Assert.Equal(PtBr.Mask, vm.SleepDebtText);
        Assert.Equal(PtBr.Mask, vm.SleepEfficiencyText);
        Assert.Equal(PtBr.Mask, vm.SleepAverage7Text);
        Assert.Equal("em 6 noites registradas", vm.SleepDebtCaption);
        Assert.Empty(vm.SleepStages);
        Assert.Empty(vm.SleepWeekBars);
        Assert.Equal(0, vm.SleepGoalShare);
        Assert.Equal(PtBr.Mask, vm.SleepGoalShareText);
    }

    [Fact]
    public async Task The_ring_shows_last_night_against_the_goal()
    {
        (_, HealthViewModel vm) = await Load(); // 452 min against the default 8 h

        Assert.Equal(452 / 480.0, vm.SleepGoalShare, 6);
        Assert.Equal("94%", vm.SleepGoalShareText);

        (_, HealthViewModel longNight) = await Load(new AllstatsSettings { Health = new HealthSettings { SleepGoalMinutes = 420 } });
        Assert.Equal(1, longNight.SleepGoalShare); // a night above the goal fills the ring
        Assert.Equal("108%", longNight.SleepGoalShareText);
    }

    [Fact]
    public async Task A_week_without_records_has_no_debt_to_show()
    {
        var h = new Harness();
        var vm = new HealthViewModel(new FakeQuery<HealthOverview>(Samples.Health()), h.Context);
        await vm.RefreshAsync();

        Assert.Equal(PtBr.Missing, vm.SleepDebtText);
        Assert.Equal(Tone.Neutral, vm.SleepDebtTone);
        Assert.False(vm.HasSleepStages);
    }

    [Fact]
    public async Task Clicking_a_night_splits_its_bar_by_stage_and_shows_its_times_and_a_second_click_goes_back()
    {
        (_, HealthViewModel vm) = await Load();
        Assert.False(vm.HasSelectedNight);

        vm.ToggleNightCommand.Execute(vm.SleepWeekBars[6]);

        Assert.True(vm.HasSelectedNight);
        Assert.Equal("7 h 32 min", vm.SelectedNightText);
        Assert.StartsWith("Noite de ", vm.SelectedNightTitle, StringComparison.Ordinal);
        Assert.Equal(["Profundo", "Leve", "REM", "Acordado"], vm.SelectedNightStages.Select(s => s.Name));
        Assert.Equal("1 h 20 min", vm.SelectedNightStages[0].Text);
        SleepNightBar bar = vm.SleepWeekBars[6];
        Assert.True(bar.IsSelected);
        Assert.Equal(["#FBBF24", "#C084FC", "#93A5FF", "#3D5AFE"], bar.Segments.Select(s => s.Color)); // awake on top, deep at the bottom
        Assert.Equal(bar.Height, bar.Segments.Sum(s => s.Height), 3);
        Assert.True(vm.SleepWeekBars[0].IsDimmed);
        Assert.IsType<System.Windows.Media.LinearGradientBrush>(bar.StagesBrush);

        vm.ToggleNightCommand.Execute(vm.SleepWeekBars[6]);

        Assert.False(vm.HasSelectedNight);
        Assert.All(vm.SleepWeekBars, b => Assert.False(b.IsSelected || b.IsDimmed));
    }

    [Fact]
    public async Task A_night_without_stages_shows_its_time_only_and_an_empty_night_cannot_be_picked()
    {
        (_, HealthViewModel vm) = await Load();

        vm.ToggleNightCommand.Execute(vm.SleepWeekBars[2]); // no record
        Assert.False(vm.HasSelectedNight);

        vm.ToggleNightCommand.Execute(vm.SleepWeekBars[0]);
        Assert.True(vm.HasSelectedNight);
        Assert.Equal("7 h", vm.SelectedNightText);
        Assert.Empty(vm.SelectedNightStages);
        Assert.True(vm.SelectedNightHasNoStages);
        Assert.False(vm.SleepWeekBars[0].ShowsSegments);
    }

    [Fact]
    public async Task Hidden_values_drop_the_selected_night()
    {
        (Harness h, HealthViewModel vm) = await Load();
        vm.ToggleNightCommand.Execute(vm.SleepWeekBars[6]);

        await h.Display.SetAsync(true);

        Assert.False(vm.HasSelectedNight);
        Assert.Empty(vm.SelectedNightStages);
    }
}

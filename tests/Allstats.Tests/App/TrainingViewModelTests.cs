using Allstats.App.Formatting;
using Allstats.App.ViewModels;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Tests.Support;

namespace Allstats.Tests.App;

public class TrainingViewModelTests
{
    private const string Today = "2026-12-02"; // a Wednesday

    private static readonly AreaStatus Ok = new(AreaStatusKind.Ok, "atualizado há 5 min");

    private static TrainingOverview Sample()
    {
        var weeks = new List<TrainingWeek>();
        for (int i = 11; i >= 0; i--)
        {
            string monday = Allstats.Core.Collection.DayKey.AddDays("2026-11-30", -7 * i);
            weeks.Add(i == 0
                ? new TrainingWeek(monday, 2, 24_000, 7200, 180, 95)
                : new TrainingWeek(monday, 3, 20_000, 6600, 150, 80));
        }

        return new TrainingOverview(
            new DateTimeOffset(2026, 12, 2, 14, 0, 0, TimeSpan.Zero),
            [
                new TrainingActivity(2, "2026-12-01", new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), "Run", "Corrida Exemplo")
                {
                    DistanceMeters = 10_000, MovingSeconds = 2950, ElevationGainMeters = 42, AverageSpeed = 10_000 / 2950.0, AverageHeartRate = 151.4, RelativeEffort = 61, PrCount = 2,
                },
                new TrainingActivity(1, "2026-11-29", new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero), "Ride", null)
                {
                    DistanceMeters = 42_000, MovingSeconds = 5400, AverageSpeed = 42_000 / 5400.0,
                },
                new TrainingActivity(0, "2026-11-25", new DateTimeOffset(2026, 11, 25, 19, 0, 0, TimeSpan.Zero), "WeightTraining", "Treino Exemplo")
                {
                    MovingSeconds = 2700,
                },
            ],
            weeks,
            [new TrainingTotal("run", 120, 1_204_500, 400_000, 9000), new TrainingTotal("other", 40, 0, 100_000, 0)],
            [new TrainingRecord("5k", 5000, 1361, "2026-09-12")],
            [new TrainingGear("Tênis Exemplo", 650_000, true, false), new TrainingGear("Tênis Velho", 900_000, true, true), new TrainingGear("Bicicleta Exemplo", 2_000_000, false, false)])
        {
            ActivityCount = 160,
        };
    }

    private static DisplayState Display(bool hide) => new(new FakeSettingsStore(new AllstatsSettings { HideValues = hide }));

    [Fact]
    public void This_week_is_compared_with_the_four_before()
    {
        var vm = new TrainingViewModel();

        vm.Project(Sample(), Display(false), Today, Ok);

        Assert.True(vm.HasData);
        Assert.Equal("atualizado há 5 min", vm.StatusText);
        Assert.Equal("24,0 km", vm.WeekDistanceText);
        Assert.Equal("2 atividades · 2 h · 180 m de subida", vm.WeekDetailText);
        Assert.Equal("+20% vs. média de 4 semanas", vm.WeekTrendText);
        Assert.Equal(Tone.Good, vm.WeekTrendTone);
        Assert.Equal("95", vm.WeekEffortText);

        Assert.Equal(12, vm.WeekBars.Count);
        Assert.True(vm.WeekBars[^1].IsCurrent);
        Assert.Equal(TrainingViewModel.ChartHeight, vm.WeekBars[^1].Height);
        Assert.Equal("30/11", vm.WeekBars[^1].Label);
        Assert.Single(vm.WeekBars, b => b.IsCurrent);
    }

    [Fact]
    public void Activities_show_pace_for_runs_speed_for_rides_and_the_sport_when_unnamed()
    {
        var vm = new TrainingViewModel();

        vm.Project(Sample(), Display(false), Today, Ok);

        TrainingActivityItem run = vm.Recent[0];
        Assert.Equal("Corrida Exemplo", run.Name);
        Assert.Equal("Corrida", run.SportText);
        Assert.Equal("10,0 km", run.DistanceText);
        Assert.Equal("49:10", run.TimeText);
        Assert.Equal("4:55 /km", run.PaceText);
        Assert.Equal("151 bpm", run.HeartText);
        Assert.Equal("42 m", run.ElevationText);
        Assert.True(run.HasRecord);

        TrainingActivityItem ride = vm.Recent[1];
        Assert.Equal("Pedal", ride.Name);
        Assert.Equal("28,0 km/h", ride.PaceText);
        Assert.Equal("1:30:00", ride.TimeText);

        TrainingActivityItem gym = vm.Recent[2];
        Assert.Equal("Musculação", gym.SportText);
        Assert.Equal(string.Empty, gym.DistanceText);
        Assert.Equal(string.Empty, gym.PaceText);
    }

    [Fact]
    public void A_google_session_is_marked_and_the_title_names_both_sources()
    {
        var vm = new TrainingViewModel();
        TrainingOverview sample = Sample();
        TrainingActivity walk = new(0, "2026-12-02", new DateTimeOffset(2026, 12, 2, 7, 0, 0, TimeSpan.Zero), "Walk", null)
        {
            Source = TrainingSource.Google, DistanceMeters = 3000, MovingSeconds = 1800,
        };

        vm.Project(sample, Display(false), Today, Ok);
        Assert.Equal(" · Strava", vm.SourcesText);

        vm.Project(sample with { Recent = [walk, .. sample.Recent] }, Display(false), Today, Ok);
        Assert.Equal(" · Strava e Google", vm.SourcesText);
        Assert.Equal("Caminhada · Google", vm.Recent[0].SportText);
        Assert.Equal("Caminhada", vm.Recent[0].Name);
        Assert.Equal("Corrida", vm.Recent[1].SportText);

        vm.Project(new TrainingOverview(null, [walk], sample.Weeks, [], [], []) { ActivityCount = 1 }, Display(false), Today, Ok);
        Assert.Equal(" · Google", vm.SourcesText);
        Assert.True(vm.HasData);
    }

    [Fact]
    public void Records_year_totals_and_gear_are_written_in_portuguese()
    {
        var vm = new TrainingViewModel();

        vm.Project(Sample(), Display(false), Today, Ok);

        TrainingRecordItem record = Assert.Single(vm.Records);
        Assert.Equal(new TrainingRecordItem("5 km", "22:41", "4:32 /km", "12/09/2026"), record);
        Assert.True(vm.HasRecords);

        Assert.Equal("Em 2026", vm.YearTitle);
        TrainingTotalItem run = vm.YearTotals[0];
        Assert.Equal("Corrida", run.SportText);
        Assert.Equal("120 atividades", run.CountText);
        Assert.Equal("1.205 km", run.DistanceText);
        Assert.Equal("9.000 m", run.ElevationText);
        Assert.Equal("Outros treinos", vm.YearTotals[1].SportText);
        Assert.Equal(string.Empty, vm.YearTotals[1].DistanceText);

        Assert.True(vm.HasGear);
        TrainingGearItem shoes = vm.Gear[0];
        Assert.True(shoes.ShowWear);
        Assert.Equal(650_000 / TrainingViewModel.ShoeLifeMeters, shoes.Wear, 3);
        Assert.False(shoes.IsWorn);
        Assert.Equal("81% de 800 km", shoes.Caption);
        Assert.Equal("tênis aposentado", vm.Gear[1].Caption);
        Assert.False(vm.Gear[1].ShowWear);
        Assert.Equal("bicicleta", vm.Gear[2].Caption);
    }

    [Fact]
    public void Hidden_values_mask_names_numbers_and_the_chart()
    {
        var vm = new TrainingViewModel();

        vm.Project(Sample(), Display(true), Today, Ok);

        Assert.Equal(PtBr.Mask, vm.WeekDistanceText);
        Assert.Equal(PtBr.Mask, vm.WeekEffortText);
        Assert.Empty(vm.WeekBars);
        Assert.All(vm.Recent, a =>
        {
            Assert.Equal(PtBr.Mask, a.Name);
            Assert.DoesNotContain("km", a.DistanceText + a.PaceText, StringComparison.Ordinal);
            Assert.DoesNotContain("bpm", a.HeartText, StringComparison.Ordinal);
        });
        Assert.Equal(PtBr.Mask, vm.Records[0].TimeText);
        Assert.All(vm.Gear, g =>
        {
            Assert.Equal(PtBr.Mask, g.Name);
            Assert.Equal(PtBr.Mask, g.DistanceText);
            Assert.False(g.ShowWear);
        });
    }

    [Fact]
    public void Without_strava_the_block_invites_to_connect_or_shows_the_error()
    {
        var vm = new TrainingViewModel();

        vm.Project(null, Display(false), Today, new AreaStatus(AreaStatusKind.NotConfigured, AreaStatus.NotConfiguredText));
        Assert.False(vm.HasData);
        Assert.Contains("Configurações", vm.EmptyText, StringComparison.Ordinal);
        Assert.Empty(vm.Recent);

        vm.Project(null, Display(false), Today, new AreaStatus(AreaStatusKind.Error, "entre de novo"));
        Assert.Equal("entre de novo", vm.EmptyText);
    }
}

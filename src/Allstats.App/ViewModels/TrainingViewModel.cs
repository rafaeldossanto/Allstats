using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Allstats.App.ViewModels;

/// <summary>One activity of the recent list.</summary>
/// <param name="DateText">Weekday and date: <c>ter 01/12</c>.</param>
/// <param name="SportText">The sport in Portuguese.</param>
/// <param name="Name">The name given on Strava (masked while values are hidden).</param>
/// <param name="DistanceText">Distance, or empty.</param>
/// <param name="TimeText">Time in motion.</param>
/// <param name="PaceText">Pace (runs) or speed (rides), or empty.</param>
/// <param name="HeartText">Average heart rate, or empty.</param>
/// <param name="ElevationText">Elevation gain, or empty.</param>
/// <param name="EffortText">Relative effort, or empty.</param>
/// <param name="HasRecord">Whether a personal record was set in it.</param>
public sealed record TrainingActivityItem(
    string DateText, string SportText, string Name, string DistanceText, string TimeText, string PaceText, string HeartText, string ElevationText, string EffortText, bool HasRecord);

/// <summary>One week of the weekly chart.</summary>
/// <param name="Label">The Monday, <c>dd/MM</c>.</param>
/// <param name="Height">The bar height in pixels.</param>
/// <param name="IsCurrent">Whether it is the current week.</param>
/// <param name="Tooltip">The week's totals.</param>
public sealed record TrainingWeekBar(string Label, double Height, bool IsCurrent, string Tooltip);

/// <summary>A personal record.</summary>
/// <param name="Name">The distance (<c>5 km</c>).</param>
/// <param name="TimeText">The time (<c>22:41</c>).</param>
/// <param name="PaceText">The pace (<c>4:32 /km</c>).</param>
/// <param name="DayText">When (<c>12/09/2026</c>).</param>
public sealed record TrainingRecordItem(string Name, string TimeText, string PaceText, string DayText);

/// <summary>This year's total of a sport group.</summary>
/// <param name="SportText">The group in Portuguese.</param>
/// <param name="CountText">Activities.</param>
/// <param name="DistanceText">Distance, or empty.</param>
/// <param name="TimeText">Time in motion.</param>
/// <param name="ElevationText">Elevation gain, or empty.</param>
public sealed record TrainingTotalItem(string SportText, string CountText, string DistanceText, string TimeText, string ElevationText);

/// <summary>A pair of shoes or a bike.</summary>
/// <param name="Name">The name.</param>
/// <param name="DistanceText">The distance logged.</param>
/// <param name="Caption">"tênis", "bicicleta", "aposentado"; for active shoes, the share of a typical life.</param>
/// <param name="Wear">For active shoes, the share of <see cref="TrainingViewModel.ShoeLifeMeters"/> used (0 to 1); 0 otherwise.</param>
/// <param name="ShowWear">Whether the wear bar shows.</param>
/// <param name="IsWorn">Whether the shoes passed the typical life.</param>
public sealed record TrainingGearItem(string Name, string DistanceText, string Caption, double Wear, bool ShowWear, bool IsWorn);

/// <summary>
/// The workouts block of the Saúde page, from Strava: this week against the last four, the last 12 weeks, the latest activities,
/// the year per sport, the running records and the gear. Activity and gear names are masked while values are hidden.
/// </summary>
public sealed partial class TrainingViewModel : ObservableObject
{
    /// <summary>The height of the weekly chart, in pixels (the view uses the same number).</summary>
    public const double ChartHeight = 64;

    /// <summary>A typical running shoe life, used for the wear bar: 800 km.</summary>
    public const double ShoeLifeMeters = 800_000;

    /// <summary>Whether there is anything from Strava to show.</summary>
    [ObservableProperty]
    private bool _hasData;

    /// <summary>The Strava source's state: "atualizado há 5 min", "não configurado"…</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>What the empty block says.</summary>
    [ObservableProperty]
    private string _emptyText = "Conecte o Strava em Configurações → Treinos (Strava) para ver treinos, recordes e equipamentos aqui.";

    /// <summary>This week's distance.</summary>
    [ObservableProperty]
    private string _weekDistanceText = PtBr.Missing;

    /// <summary>This week's activities, time and elevation: <c>4 atividades · 3 h 10 min · 410 m</c>.</summary>
    [ObservableProperty]
    private string _weekDetailText = string.Empty;

    /// <summary>This week against the average of the four before: <c>+12% vs. média de 4 semanas</c>.</summary>
    [ObservableProperty]
    private string _weekTrendText = string.Empty;

    /// <summary>How <see cref="WeekTrendText"/> is colored.</summary>
    [ObservableProperty]
    private Tone _weekTrendTone;

    /// <summary>This week's relative effort.</summary>
    [ObservableProperty]
    private string _weekEffortText = PtBr.Missing;

    /// <summary>The last 12 weeks (empty while values are hidden).</summary>
    [ObservableProperty]
    private IReadOnlyList<TrainingWeekBar> _weekBars = [];

    /// <summary>The latest activities.</summary>
    [ObservableProperty]
    private IReadOnlyList<TrainingActivityItem> _recent = [];

    /// <summary>The running records.</summary>
    [ObservableProperty]
    private IReadOnlyList<TrainingRecordItem> _records = [];

    /// <summary>Whether there are records to show.</summary>
    [ObservableProperty]
    private bool _hasRecords;

    /// <summary>This year per sport.</summary>
    [ObservableProperty]
    private IReadOnlyList<TrainingTotalItem> _yearTotals = [];

    /// <summary>The title of the year block: <c>Em 2026</c>.</summary>
    [ObservableProperty]
    private string _yearTitle = string.Empty;

    /// <summary>Shoes and bikes.</summary>
    [ObservableProperty]
    private IReadOnlyList<TrainingGearItem> _gear = [];

    /// <summary>Whether there is gear to show.</summary>
    [ObservableProperty]
    private bool _hasGear;

    /// <summary>Rebuilds every text from the overview.</summary>
    public void Project(TrainingOverview? overview, DisplayState display, string today, AreaStatus status)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(status);
        StatusText = status.Text;
        bool hide = display.HideValues;
        HasData = overview is { ActivityCount: > 0 } || overview?.Gear.Count > 0;
        EmptyText = status.Kind == AreaStatusKind.Error
            ? status.Text
            : "Conecte o Strava em Configurações → Treinos (Strava) para ver treinos, recordes e equipamentos aqui.";
        if (overview is null)
        {
            WeekBars = [];
            Recent = [];
            Records = [];
            YearTotals = [];
            Gear = [];
            HasRecords = HasGear = false;
            return;
        }

        // This week against the four before.
        TrainingWeek? current = overview.Weeks.Count > 0 ? overview.Weeks[^1] : null;
        List<TrainingWeek> before = overview.Weeks.Count > 1 ? overview.Weeks.SkipLast(1).TakeLast(4).ToList() : [];
        bool byDistance = overview.Weeks.Any(w => w.DistanceMeters > 0);
        WeekDistanceText = current is null
            ? PtBr.Missing
            : display.Sensitive(byDistance ? TrainingFormat.Distance(current.DistanceMeters) : PtBr.Hours(current.MovingSeconds / 60.0));
        WeekDetailText = current is null
            ? string.Empty
            : display.Sensitive($"{Count(current.Count)} · {PtBr.Hours(current.MovingSeconds / 60.0)} · {PtBr.Integer(current.ElevationGainMeters)} m de subida");
        WeekEffortText = current is null ? PtBr.Missing : display.Sensitive(PtBr.Integer(current.RelativeEffort));
        double Measure(TrainingWeek w) => byDistance ? w.DistanceMeters : w.MovingSeconds;
        double average = before.Count == 0 ? 0 : before.Average(Measure);
        if (current is not null && average > 0)
        {
            double change = (Measure(current) - average) / average * 100;
            WeekTrendText = display.Sensitive(PtBr.SignedPercent(change)) + " vs. média de 4 semanas";
            WeekTrendTone = change >= 0 ? Tone.Good : Tone.Neutral;
        }
        else
        {
            WeekTrendText = string.Empty;
            WeekTrendTone = Tone.Neutral;
        }

        double top = overview.Weeks.Select(Measure).DefaultIfEmpty(0).Max();
        string currentStart = TrainingRules.WeekStart(today);
        WeekBars = hide
            ? []
            : overview.Weeks.Select(w => new TrainingWeekBar(
                PtBr.ShortDay(w.WeekStart),
                top <= 0 ? 0 : Math.Max(Measure(w) > 0 ? 3 : 0, Math.Round(Measure(w) / top * ChartHeight)),
                w.WeekStart == currentStart,
                $"Semana de {PtBr.ShortDay(w.WeekStart)}: {TrainingFormat.Distance(w.DistanceMeters)} · {PtBr.Hours(w.MovingSeconds / 60.0)} · {Count(w.Count)}"))
            .ToList();

        Recent = overview.Recent.Select(a => new TrainingActivityItem(
            DayKey.Parse(a.Day).ToString("ddd dd/MM", PtBr.Culture),
            TrainingFormat.Sport(a.SportType),
            hide ? PtBr.Mask : a.Name ?? TrainingFormat.Sport(a.SportType),
            a.DistanceMeters is > 0 and var meters ? display.Sensitive(TrainingFormat.Distance(meters)) : string.Empty,
            a.MovingSeconds is { } moving ? display.Sensitive(TrainingFormat.Clock(moving)) : PtBr.Missing,
            display.Sensitive(TrainingFormat.PaceOrSpeed(a.SportType, a.AverageSpeed)),
            a.AverageHeartRate is { } heart ? display.Sensitive(PtBr.Integer(heart) + " bpm") : string.Empty,
            a.ElevationGainMeters is > 0 and var up ? display.Sensitive(PtBr.Integer(up) + " m") : string.Empty,
            a.RelativeEffort is { } effort ? display.Sensitive(PtBr.Integer(effort)) : string.Empty,
            a.PrCount is > 0)).ToList();

        Records = overview.Records.Select(r => new TrainingRecordItem(
            TrainingFormat.RecordName(r.Name),
            display.Sensitive(TrainingFormat.Clock(r.ElapsedSeconds)),
            display.Sensitive(TrainingFormat.Pace(r.DistanceMeters / r.ElapsedSeconds)),
            DayKey.Parse(r.Day).ToString("dd/MM/yyyy", PtBr.Culture))).ToList();
        HasRecords = Records.Count > 0;

        YearTitle = "Em " + today[..4];
        YearTotals = overview.YearTotals.Select(t => new TrainingTotalItem(
            TrainingFormat.Group(t.Group),
            Count(t.Count),
            t.DistanceMeters > 0 ? display.Sensitive(TrainingFormat.Distance(t.DistanceMeters)) : string.Empty,
            display.Sensitive(PtBr.Hours(t.MovingSeconds / 60.0)),
            t.ElevationGainMeters > 0 ? display.Sensitive(PtBr.Integer(t.ElevationGainMeters) + " m") : string.Empty)).ToList();

        Gear = overview.Gear.Select(g =>
        {
            bool wear = g.IsShoe && !g.Retired;
            double share = wear ? Math.Min(1, g.DistanceMeters / ShoeLifeMeters) : 0;
            string caption = g.Retired
                ? (g.IsShoe ? "tênis aposentado" : "bicicleta aposentada")
                : g.IsShoe ? display.Sensitive(PtBr.Percent(Math.Round(g.DistanceMeters / ShoeLifeMeters * 100))) + " de 800 km" : "bicicleta";
            return new TrainingGearItem(
                hide ? PtBr.Mask : g.Name,
                display.Sensitive(TrainingFormat.Distance(g.DistanceMeters)),
                caption,
                hide ? 0 : share,
                wear && !hide,
                wear && g.DistanceMeters >= ShoeLifeMeters);
        }).ToList();
        HasGear = Gear.Count > 0;
    }

    private static string Count(int count) => count == 1 ? "1 atividade" : $"{count} atividades";
}

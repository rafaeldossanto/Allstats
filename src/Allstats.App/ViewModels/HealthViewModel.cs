using System.Windows;
using System.Windows.Media;
using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using CommunityToolkit.Mvvm.Input;

namespace Allstats.App.ViewModels;

/// <summary>One metric block of the Health page.</summary>
/// <param name="Metric">Which metric.</param>
/// <param name="Name">Display name.</param>
/// <param name="TodayText">Today's value (or the latest one).</param>
/// <param name="TodayCaption">"hoje", or the day of the latest value.</param>
/// <param name="Average7Text">Average of the 7 days before today.</param>
/// <param name="Average30Text">Average of the 30 days before today.</param>
/// <param name="Series30Days">The last 30 days (hidden by the view while values are hidden).</param>
/// <param name="Spark">The 30 days as a small line (empty while values are hidden).</param>
/// <param name="IsSelected">Whether this metric is the one drawn in the 30-day chart.</param>
public sealed record HealthMetricBlock(
    HealthMetric Metric,
    string Name,
    string TodayText,
    string TodayCaption,
    string Average7Text,
    string Average30Text,
    ChartModel Series30Days,
    IReadOnlyList<double> Spark,
    bool IsSelected);

/// <summary>One stage of last night's sleep: a slice of the bar and a line of the legend.</summary>
/// <param name="Name">"Profundo", "Leve", "REM", "Acordado".</param>
/// <param name="Text">Duration and share: <c>1 h 12 min · 17%</c>.</param>
/// <param name="Color">The slice color.</param>
/// <param name="Weight">The slice's share of the bar (its minutes).</param>
public sealed record SleepStageItem(string Name, string Text, string Color, double Weight);

/// <summary>One night in the sleep-debt chart.</summary>
/// <param name="Label">The weekday initial.</param>
/// <param name="Height">The bar height in pixels (0 without a record).</param>
/// <param name="IsBelowGoal">Whether the night fell short of the goal (drawn in the warning color).</param>
/// <param name="HasData">Whether the night has a record.</param>
/// <param name="Tooltip">Day, duration and what it missed.</param>
public sealed record SleepNightBar(string Label, double Height, bool IsBelowGoal, bool HasData, string Tooltip)
{
    /// <summary>The night's day, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; init; } = string.Empty;

    /// <summary>Whether this night was clicked: the bar is split by stage and the side column shows it.</summary>
    public bool IsSelected { get; init; }

    /// <summary>Whether another night is selected (the bar fades).</summary>
    public bool IsDimmed { get; init; }

    /// <summary>The stage slices of the selected bar, top to bottom (empty when not selected or without stages).</summary>
    public IReadOnlyList<SleepBarSegment> Segments { get; init; } = [];

    /// <summary>Whether the bar is drawn split by stage.</summary>
    public bool ShowsSegments => Segments.Count > 0;

    /// <summary>The selected bar's fill: the stage colors stacked top to bottom with hard edges, so it stays one bar with no gaps.</summary>
    public Brush? StagesBrush => Segments.Count == 0 ? null : StackedBrush(Segments);

    private static LinearGradientBrush StackedBrush(IReadOnlyList<SleepBarSegment> segments)
    {
        double total = segments.Sum(s => s.Height);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        double at = 0;
        foreach (SleepBarSegment segment in segments)
        {
            Color color = (Color)ColorConverter.ConvertFromString(segment.Color);
            brush.GradientStops.Add(new GradientStop(color, at / total));
            at += segment.Height;
            brush.GradientStops.Add(new GradientStop(color, at / total));
        }

        brush.Freeze();
        return brush;
    }
}

/// <summary>One stage slice of a selected night's bar.</summary>
/// <param name="Color">The stage color.</param>
/// <param name="Height">The slice height in pixels.</param>
public sealed record SleepBarSegment(string Color, double Height);

/// <summary>The Health area.</summary>
public sealed partial class HealthViewModel : AreaViewModel<HealthOverview>
{
    /// <summary>The height of the sleep-debt chart, in pixels (the view uses the same number).</summary>
    public const double SleepChartHeight = 64;

    private readonly IHealthOverviewQuery _query;
    private HealthMetric _selected = HealthMetric.Distance;
    private HealthOverview? _last;
    private IReadOnlyList<HealthMetricBlock> _metrics = [];
    private string _lastNightText = PtBr.Missing;
    private string _lastNightCaption = string.Empty;
    private string? _selectedNight;

    /// <summary>Creates the area.</summary>
    public HealthViewModel(IHealthOverviewQuery query, AreaContext context)
        : base(AppPage.Health, "Saúde", [SourceIds.Health], context, [SourceIds.Strava])
    {
        _query = query;
        CardCaption = "passos hoje";
        Sleep = new StripTile("Sono", AppPage.Health, Status) { CardCaption = "última noite" };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Status))
            {
                Sleep.Status = Status;
                OnPropertyChanged(nameof(NeedsSignIn));
                OnPropertyChanged(nameof(ShowSignInNotice));
                OnPropertyChanged(nameof(EmptyText));
            }
            else if (e.PropertyName == nameof(HasData))
            {
                OnPropertyChanged(nameof(ShowSignInNotice));
            }
        };
    }

    /// <summary>Last night's sleep for the overview strip.</summary>
    public StripTile Sleep { get; }

    /// <summary>The workouts block (Strava).</summary>
    public TrainingViewModel Training { get; } = new();

    /// <inheritdoc />
    public override string EmptyText => NeedsSignIn
        ? "O login com o Google expirou ou foi revogado. Entre de novo em Configurações; os dados já coletados continuam guardados."
        : "Ainda não há dados de saúde. Entre com a conta do Google em Configurações para começar.";

    /// <summary>Whether the Google login is gone and the user must sign in again (the page keeps showing the stored data).</summary>
    public bool NeedsSignIn => Status is { Kind: AreaStatusKind.Error, OffersSettings: true };

    /// <summary>Whether the notice shows: sign-in is needed and there is stored data to keep showing (otherwise the empty state says it).</summary>
    public bool ShowSignInNotice => NeedsSignIn && HasData;

    /// <summary>The notice shown above the stored data while <see cref="NeedsSignIn"/>.</summary>
    public string SignInNotice => "Entre de novo com o Google em Configurações para voltar a atualizar a saúde. Os dados abaixo são os últimos coletados.";

    /// <summary>One block per metric.</summary>
    public IReadOnlyList<HealthMetricBlock> Metrics
    {
        get => _metrics;
        private set
        {
            if (SetProperty(ref _metrics, value))
            {
                OnPropertyChanged(nameof(TilesTop));
                OnPropertyChanged(nameof(TilesBottom));
            }
        }
    }

    /// <summary>The metrics shown as tiles: all but oxygen and weight, which the activity streak replaces on screen.</summary>
    public IReadOnlyList<HealthMetricBlock> Tiles => Metrics.Where(m => m.Metric is not (HealthMetric.Spo2 or HealthMetric.Weight)).ToList();

    /// <summary>The first line of tiles (four).</summary>
    public IReadOnlyList<HealthMetricBlock> TilesTop => Tiles.Take(4).ToList();

    /// <summary>The second line of tiles, beside the activity streak.</summary>
    public IReadOnlyList<HealthMetricBlock> TilesBottom => Tiles.Skip(4).ToList();

    /// <summary>The sleep of the last night.</summary>
    public string LastNightText
    {
        get => _lastNightText;
        private set => SetProperty(ref _lastNightText, value);
    }

    /// <summary>The day of the last night's record.</summary>
    public string LastNightCaption
    {
        get => _lastNightCaption;
        private set => SetProperty(ref _lastNightCaption, value);
    }

    /// <summary>Bedtime, wake time and time in bed: <c>23:41 → 07:05 · 7 h 24 min na cama</c>.</summary>
    public string SleepWindowText { get; private set; } = string.Empty;

    /// <summary>The stages of last night (empty without them or while values are hidden).</summary>
    public IReadOnlyList<SleepStageItem> SleepStages { get; private set; } = [];

    /// <summary>Whether the stage bar shows.</summary>
    public bool HasSleepStages => SleepStages.Count > 0;

    /// <summary>Minutes asleep over minutes in bed.</summary>
    public string SleepEfficiencyText { get; private set; } = PtBr.Missing;

    /// <summary>Minutes to fall asleep.</summary>
    public string SleepFallAsleepText { get; private set; } = PtBr.Missing;

    /// <summary>The sleep debt of the last 7 nights.</summary>
    public string SleepDebtText { get; private set; } = PtBr.Missing;

    /// <summary>The goal and how many nights fell short.</summary>
    public string SleepDebtCaption { get; private set; } = string.Empty;

    /// <summary>The color of the debt: good without debt, warning with some, bad above 5 hours.</summary>
    public Tone SleepDebtTone { get; private set; } = Tone.Neutral;

    /// <summary>The last 7 nights against the goal (empty while values are hidden).</summary>
    public IReadOnlyList<SleepNightBar> SleepWeekBars { get; private set; } = [];

    /// <summary>Where the goal line sits, from the bottom of the chart.</summary>
    public Thickness SleepGoalLineMargin { get; private set; }

    /// <summary>The nightly goal: <c>meta 8 h</c>.</summary>
    public string SleepGoalText { get; private set; } = string.Empty;

    /// <summary>The nightly goal alone (<c>8 h</c>), for the goal column.</summary>
    public string SleepGoalValueText { get; private set; } = string.Empty;

    /// <summary>Last night against the goal, 0 to 1, for the ring (0 while values are hidden or without a night).</summary>
    public double SleepGoalShare { get; private set; }

    /// <summary>The same share as text inside the ring: <c>79%</c>.</summary>
    public string SleepGoalShareText { get; private set; } = PtBr.Missing;

    /// <summary>Average of the last 7 nights with data.</summary>
    public string SleepAverage7Text { get; private set; } = PtBr.Missing;

    /// <summary>Average of the 30 nights before today.</summary>
    public string SleepAverage30Text { get; private set; } = PtBr.Missing;

    /// <summary>Whether a night of the debt chart is selected: the side column shows its stages instead of the averages.</summary>
    public bool HasSelectedNight { get; private set; }

    /// <summary>The selected night: <c>noite de sex 05/12</c>.</summary>
    public string SelectedNightTitle { get; private set; } = string.Empty;

    /// <summary>The selected night's time asleep.</summary>
    public string SelectedNightText { get; private set; } = string.Empty;

    /// <summary>The selected night's stages in time (empty without stages).</summary>
    public IReadOnlyList<SleepStageItem> SelectedNightStages { get; private set; } = [];

    /// <summary>Whether the selected night has no stages to show.</summary>
    public bool SelectedNightHasNoStages => HasSelectedNight && SelectedNightStages.Count == 0;

    /// <summary>Selects a night of the debt chart; clicking the selected night again goes back to the averages.</summary>
    [RelayCommand]
    private void ToggleNight(SleepNightBar? bar)
    {
        if (bar is not { HasData: true })
        {
            return;
        }

        _selectedNight = string.Equals(_selectedNight, bar.Day, StringComparison.Ordinal) ? null : bar.Day;
        if (_last is not null)
        {
            Project(_last);
        }
    }

    /// <summary>The metric drawn in the 30-day chart.</summary>
    public HealthMetricBlock? SelectedMetric => Metrics.FirstOrDefault(m => m.IsSelected);

    /// <summary>Draws another metric in the 30-day chart.</summary>
    [RelayCommand]
    private void SelectMetric(HealthMetricBlock block)
    {
        _selected = block.Metric;
        if (_last is not null)
        {
            Project(_last);
        }
    }

    /// <inheritdoc />
    protected override Task<HealthOverview> QueryAsync() => _query.GetAsync();

    /// <inheritdoc />
    protected override void Project(HealthOverview overview)
    {
        _last = overview;
        string today = DayKey.Today(Time);
        HasData = overview.LastNightSleep is not null || overview.Metrics.Any(m => m.Value.HasValue) || overview.Training is { ActivityCount: > 0 };

        Metrics = overview.Metrics.Select(m => Block(m, today)).ToList();
        OnPropertyChanged(nameof(SelectedMetric));
        ProjectSleep(overview);
        Training.Project(overview.Training, Display, today, CompanionStatus(SourceIds.Strava));
        LastNightText = overview.LastNightSleep is { } sleep ? Display.Sensitive(PtBr.Hours(sleep.Minutes)) : PtBr.Missing;
        LastNightCaption = overview.LastNightSleep is { } night ? "noite de " + PtBr.ShortDay(night.Day) : string.Empty;

        HealthMetricOverview? steps = overview.Metrics.FirstOrDefault(m => m.Metric == HealthMetric.Steps);
        HealthMetricOverview? resting = overview.Metrics.FirstOrDefault(m => m.Metric == HealthMetric.RestingHeartRate);
        CardHeadline = Display.Health(HealthMetric.Steps, steps?.Value);

        string comparison = PtBr.Missing;
        Tone tone = Tone.Neutral;
        if (steps?.Average7Days is { } average)
        {
            comparison = Display.Health(HealthMetric.Steps, average);
            if (steps.Value is { } value && average > 0)
            {
                double change = (value - average) / average * 100;
                comparison += $" ({PtBr.SignedPercent(change)})";
                tone = change >= 0 ? Tone.Good : Tone.Neutral;
            }
        }

        CardLines =
        [
            new CardLine("Média de 7 dias", comparison, tone),
            new CardLine("Sono da última noite", LastNightText),
            new CardLine("FC de repouso", Display.Health(HealthMetric.RestingHeartRate, resting?.Value)),
            new CardLine("VFC", Display.Health(HealthMetric.HeartRateVariability, Value(HealthMetric.HeartRateVariability))),
            new CardLine("Minutos em zona ativa", Display.Health(HealthMetric.ActiveZoneMinutes, Value(HealthMetric.ActiveZoneMinutes))),
            new CardLine("Distância", Display.Health(HealthMetric.Distance, Value(HealthMetric.Distance))),
            new CardLine("Peso", Display.Health(HealthMetric.Weight, Value(HealthMetric.Weight))),
        ];

        // The strip: steps over the last 30 days (health values, so nothing is drawn while values are hidden).
        CardSpark = Display.HideValues || steps is null ? [] : steps.Series30Days.Where(p => p.Value.HasValue).Select(p => p.Value!.Value).ToList();
        CardTrend = steps?.Average30Days is { } month ? "média 30 d: " + Display.Health(HealthMetric.Steps, month) : string.Empty;
        CardTrendTone = Tone.Neutral;

        // The sleep tile: last night, against the 7 nights before, and the last 30 nights.
        HealthMetricOverview? sleepMetric = overview.Metrics.FirstOrDefault(m => m.Metric == HealthMetric.SleepMinutes);
        Sleep.CardHeadline = LastNightText;
        Sleep.CardCaption = overview.LastNightSleep is { } lastNight ? "noite de " + PtBr.ShortDay(lastNight.Day) : "última noite";
        Sleep.CardSpark = Display.HideValues || sleepMetric is null
            ? []
            : sleepMetric.Series30Days.Where(p => p.Value.HasValue).Select(p => p.Value!.Value).ToList();
        if (overview.LastNightSleep is { } night7 && sleepMetric?.Average7Days is { } sleepAverage && sleepAverage > 0)
        {
            double difference = night7.Minutes - sleepAverage;
            Sleep.CardTrend = Display.Sensitive((difference >= 0 ? "+" : "-") + PtBr.Hours(Math.Abs(difference)) + " vs. 7 d");
            Sleep.CardTrendTone = difference >= 0 ? Tone.Good : Tone.Warning;
        }
        else
        {
            Sleep.CardTrend = string.Empty;
            Sleep.CardTrendTone = Tone.Neutral;
        }

        double? Value(HealthMetric metric) => overview.Metrics.FirstOrDefault(m => m.Metric == metric)?.Value;
    }

    /// <inheritdoc />
    protected override void OnCompanionStatusChanged()
    {
        // Called from the base constructor too, before the fields are set.
        if (Training is not null)
        {
            Training.StatusText = CompanionStatus(SourceIds.Strava).Text;
        }
    }

    private HealthMetricBlock Block(HealthMetricOverview m, string today) => new(
        m.Metric,
        HealthFormat.Name(m.Metric),
        Display.Health(m.Metric, m.Value),
        m.Value is null ? string.Empty : m.ValueDay == today ? "hoje" : m.ValueDay is { } day ? "em " + PtBr.ShortDay(day) : string.Empty,
        Display.Health(m.Metric, m.Average7Days),
        Display.Health(m.Metric, m.Average30Days),
        new ChartModel(
            m.Series30Days.Select(p => PtBr.ShortDay(p.Day)).ToList(),
            [new ChartSeries(HealthFormat.Name(m.Metric), m.Series30Days.Select(p => p.Value).ToList(), Palette.At(0))],
            v => HealthFormat.Value(m.Metric, v)),
        Display.HideValues ? [] : m.Series30Days.Where(p => p.Value.HasValue).Select(p => p.Value!.Value).ToList(),
        m.Metric == _selected);

    private void ProjectSleep(HealthOverview overview)
    {
        SleepSummary? night = overview.LastNightSleep;
        bool hide = Display.HideValues;
        TimeZoneInfo zone = Time.LocalTimeZone;

        // Last night: the window, the stages, efficiency and time to fall asleep.
        string window = string.Empty;
        if (night is { Start: { } start, End: { } end })
        {
            window = $"{TimeZoneInfo.ConvertTime(start, zone):HH:mm} → {TimeZoneInfo.ConvertTime(end, zone):HH:mm}";
        }

        if (night?.InBedMinutes is { } bed)
        {
            window += (window.Length > 0 ? " · " : string.Empty) + PtBr.Hours(bed) + " na cama";
        }

        SleepWindowText = hide && window.Length > 0 ? PtBr.Mask : window;
        SleepEfficiencyText = night?.Efficiency is { } efficiency ? Display.Sensitive(PtBr.Percent(Math.Round(efficiency))) : PtBr.Missing;
        SleepFallAsleepText = night?.MinutesToFallAsleep is { } fall ? Display.Sensitive(PtBr.Hours(fall)) : PtBr.Missing;

        SleepStages = hide || night is null
            ? []
            : StageParts(night).Select(p => new SleepStageItem(p.Name, $"{PtBr.Hours(p.Minutes)} · {PtBr.Percent(Math.Round(p.Minutes * 100.0 / p.Total))}", p.Color, p.Minutes)).ToList();

        // The debt: the last 7 nights against the goal.
        int goal = Settings.Health.EffectiveSleepGoalMinutes;
        SleepDebt debt = SleepRules.Debt(overview.SleepWeek.Select(p => p.Value), goal);
        SleepGoalText = "meta de " + PtBr.Hours(goal) + " por noite";
        SleepGoalValueText = PtBr.Hours(goal);
        double? share = night is { Minutes: > 0 } && goal > 0 ? (double)night.Minutes / goal : null;
        SleepGoalShare = hide || share is null ? 0 : Math.Min(1, share.Value);
        SleepGoalShareText = share is { } s ? Display.Sensitive(PtBr.Percent(Math.Round(s * 100))) : PtBr.Missing;
        if (debt.NightsWithData == 0)
        {
            SleepDebtText = PtBr.Missing;
            SleepDebtCaption = "sem noites registradas nos últimos 7 dias";
            SleepDebtTone = Tone.Neutral;
        }
        else
        {
            SleepDebtText = Display.Sensitive(debt.DebtMinutes == 0 ? "0 h" : PtBr.Hours(debt.DebtMinutes));
            string nights = debt.NightsWithData == 1 ? "1 noite" : $"{debt.NightsWithData} noites";
            SleepDebtCaption = hide
                ? $"em {nights} registradas"
                : $"{debt.NightsBelowGoal} de {nights} abaixo da meta";
            SleepDebtTone = debt.DebtMinutes == 0 ? Tone.Good : debt.DebtMinutes > 300 ? Tone.Bad : Tone.Warning;
        }

        SleepAverage7Text = debt.AverageMinutes is { } average ? Display.Sensitive(PtBr.Hours(average)) : PtBr.Missing;
        SleepAverage30Text = overview.Metrics.FirstOrDefault(m => m.Metric == HealthMetric.SleepMinutes)?.Average30Days is { } month
            ? Display.Sensitive(PtBr.Hours(month))
            : PtBr.Missing;

        double scale = Math.Max(goal * 1.25, overview.SleepWeek.Select(p => p.Value ?? 0).DefaultIfEmpty(0).Max());
        SleepGoalLineMargin = new Thickness(0, 0, 0, Math.Round(goal / scale * SleepChartHeight));
        Dictionary<string, SleepSummary> nightsByDay = overview.SleepNights.ToDictionary(n => n.Day, StringComparer.Ordinal);
        SleepSummary? selected = !hide && _selectedNight is { } selectedDay && nightsByDay.TryGetValue(selectedDay, out SleepSummary? found) ? found : null;
        HasSelectedNight = selected is not null;
        SelectedNightTitle = selected is null ? string.Empty : "Noite de " + DayKey.Parse(selected.Day).ToString("ddd dd/MM", PtBr.Culture);
        SelectedNightText = selected is null ? string.Empty : PtBr.Hours(selected.Minutes);
        SelectedNightStages = selected is null
            ? []
            : StageParts(selected).Select(p => new SleepStageItem(p.Name, PtBr.Hours(p.Minutes), p.Color, p.Minutes)).ToList();

        SleepWeekBars = hide
            ? []
            : overview.SleepWeek.Select(p =>
            {
                DateOnly date = DayKey.Parse(p.Day);
                string label = PtBr.Culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek)[..1].ToUpperInvariant();
                string when = date.ToString("ddd dd/MM", PtBr.Culture);
                if (p.Value is not { } minutes)
                {
                    return new SleepNightBar(label, 0, false, false, $"{when}: sem registro") { Day = p.Day, IsDimmed = selected is not null };
                }

                string missing = minutes < goal ? $" (faltaram {PtBr.Hours(goal - minutes)})" : " (meta cumprida)";
                double height = Math.Max(2, Math.Round(minutes / scale * SleepChartHeight));
                bool isSelected = selected is not null && string.Equals(selected.Day, p.Day, StringComparison.Ordinal);
                IReadOnlyList<SleepBarSegment> segments = isSelected ? Segments(StageParts(selected!).Reverse().ToList(), height) : [];
                return new SleepNightBar(label, height, minutes < goal, true, $"{when}: {PtBr.Hours(minutes)}{missing} · clique para ver as fases")
                {
                    Day = p.Day,
                    IsSelected = isSelected,
                    IsDimmed = selected is not null && !isSelected,
                    Segments = segments,
                };
            }).ToList();

        foreach (string name in new[]
        {
            nameof(SleepWindowText), nameof(SleepStages), nameof(HasSleepStages), nameof(SleepEfficiencyText), nameof(SleepFallAsleepText),
            nameof(SleepDebtText), nameof(SleepDebtCaption), nameof(SleepDebtTone), nameof(SleepWeekBars), nameof(SleepGoalLineMargin),
            nameof(SleepGoalText), nameof(SleepGoalValueText), nameof(SleepAverage7Text), nameof(SleepAverage30Text),
            nameof(SleepGoalShare), nameof(SleepGoalShareText), nameof(HasSelectedNight), nameof(SelectedNightTitle),
            nameof(SelectedNightText), nameof(SelectedNightStages), nameof(SelectedNightHasNoStages),
        })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>The smallest slice of a selected bar, in pixels, so a short stage still shows.</summary>
    private const double MinSegmentHeight = 5;

    /// <summary>Splits a bar of <paramref name="height"/> pixels by stage: each slice gets the minimum, the rest is shared by minutes.</summary>
    private static List<SleepBarSegment> Segments(IReadOnlyList<(string Name, int Minutes, string Color, double Total)> parts, double height)
    {
        double floor = height >= MinSegmentHeight * parts.Count ? MinSegmentHeight : 0;
        double rest = height - (floor * parts.Count);
        return parts.Select(p => new SleepBarSegment(p.Color, floor + (rest * p.Minutes / p.Total))).ToList();
    }

    /// <summary>The known stages of a night with their minutes (more than zero), deep sleep first, and the sum of them all.</summary>
    private static IEnumerable<(string Name, int Minutes, string Color, double Total)> StageParts(SleepSummary night)
    {
        (string Name, int? Minutes, string Color)[] parts =
        [
            ("Profundo", night.DeepMinutes, "#3D5AFE"),
            ("Leve", night.LightMinutes, "#93A5FF"),
            ("REM", night.RemMinutes, "#C084FC"),
            ("Acordado", night.AwakeMinutes, "#FBBF24"),
        ];
        double total = parts.Sum(p => p.Minutes ?? 0);
        return total <= 0
            ? []
            : parts.Where(p => p.Minutes > 0).Select(p => (p.Name, p.Minutes!.Value, p.Color, total)).ToList();
    }
}

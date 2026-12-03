using Cockpit.App.Formatting;
using Cockpit.Core.Collection;
using Cockpit.Core.Overview;

namespace Cockpit.App.ViewModels;

/// <summary>One metric block of the Health page.</summary>
/// <param name="Metric">Which metric.</param>
/// <param name="Name">Display name.</param>
/// <param name="TodayText">Today's value (or the latest one).</param>
/// <param name="TodayCaption">"hoje", or the day of the latest value.</param>
/// <param name="Average7Text">Average of the 7 days before today.</param>
/// <param name="Average30Text">Average of the 30 days before today.</param>
/// <param name="Series30Days">The last 30 days (hidden by the view while values are hidden).</param>
public sealed record HealthMetricBlock(
    HealthMetric Metric,
    string Name,
    string TodayText,
    string TodayCaption,
    string Average7Text,
    string Average30Text,
    ChartModel Series30Days);

/// <summary>The Health area.</summary>
public sealed class HealthViewModel : AreaViewModel<HealthOverview>
{
    private readonly IHealthOverviewQuery _query;
    private IReadOnlyList<HealthMetricBlock> _metrics = [];
    private string _lastNightText = PtBr.Missing;
    private string _lastNightCaption = string.Empty;

    /// <summary>Creates the area.</summary>
    public HealthViewModel(IHealthOverviewQuery query, AreaContext context)
        : base(AppPage.Health, "Saúde", [SourceIds.Health], context)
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
        private set => SetProperty(ref _metrics, value);
    }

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

    /// <inheritdoc />
    protected override Task<HealthOverview> QueryAsync() => _query.GetAsync();

    /// <inheritdoc />
    protected override void Project(HealthOverview overview)
    {
        string today = DayKey.Today(Time);
        HasData = overview.LastNightSleep is not null || overview.Metrics.Any(m => m.Value.HasValue);

        Metrics = overview.Metrics.Select(m => Block(m, today)).ToList();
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

    private HealthMetricBlock Block(HealthMetricOverview m, string today) => new(
        m.Metric,
        HealthFormat.Name(m.Metric),
        Display.Health(m.Metric, m.Value),
        m.Value is null ? string.Empty : m.ValueDay == today ? "hoje" : m.ValueDay is { } day ? "em " + PtBr.ShortDay(day) : string.Empty,
        Display.Health(m.Metric, m.Average7Days),
        Display.Health(m.Metric, m.Average30Days),
        new ChartModel(
            m.Series30Days.Select(p => PtBr.ShortDay(p.Day)).ToList(),
            [new ChartSeries(HealthFormat.Name(m.Metric), m.Series30Days.Select(p => p.Value).ToList(), Palette.At(3))],
            v => HealthFormat.Value(m.Metric, v)));
}

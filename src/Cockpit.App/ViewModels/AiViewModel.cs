using Cockpit.App.Formatting;
using Cockpit.Core.Collection;
using Cockpit.Core.Overview;

namespace Cockpit.App.ViewModels;

/// <summary>A usage limit (5 hours or weekly) as a bar.</summary>
/// <param name="Label">"5 horas" or "Semana".</param>
/// <param name="Percent">The use, 0 to 100, or <c>null</c> when the AI does not report it.</param>
/// <param name="PercentText">The percent as text.</param>
/// <param name="ResetText">When the limit resets.</param>
/// <param name="Tone">Blue up to 70%, yellow up to 90%, red above.</param>
/// <param name="Fraction">The bar fill, 0 to 1.</param>
public sealed record LimitMeter(string Label, double? Percent, string PercentText, string ResetText, Tone Tone, double Fraction);

/// <summary>One AI provider block of the AI page.</summary>
/// <param name="Name">Display name.</param>
/// <param name="TokensTodayText">Tokens today.</param>
/// <param name="Last7Days">Tokens per day, last 7 days.</param>
/// <param name="FiveHour">The 5-hour limit.</param>
/// <param name="Weekly">The weekly limit.</param>
/// <param name="FiveHourTokensText">Tokens in the last 5 hours.</param>
/// <param name="WeekTokensText">Tokens in the last week.</param>
/// <param name="CycleTokensText">Tokens in the billing cycle.</param>
/// <param name="SubscriptionText">Plan name and price.</param>
/// <param name="CostPerMillionText">Cost per million tokens.</param>
public sealed record AiProviderBlock(
    string Name,
    string TokensTodayText,
    ChartModel Last7Days,
    LimitMeter FiveHour,
    LimitMeter Weekly,
    string FiveHourTokensText,
    string WeekTokensText,
    string CycleTokensText,
    string SubscriptionText,
    string CostPerMillionText);

/// <summary>The AI usage area.</summary>
public sealed class AiViewModel : AreaViewModel<AiOverview>
{
    /// <summary>Up to this percent a limit is blue.</summary>
    public const double AccentLimit = 70;

    /// <summary>Up to this percent a limit is yellow; above it, red.</summary>
    public const double WarningLimit = 90;

    private readonly IAiOverviewQuery _query;
    private IReadOnlyList<AiProviderBlock> _providers = [];
    private string _tokensTodayText = PtBr.Missing;
    private ChartModel _totalChart = ChartModel.Empty;

    /// <summary>Creates the area.</summary>
    public AiViewModel(IAiOverviewQuery query, AreaContext context)
        : base(AppPage.Ai, "IA", [SourceIds.Ai], context)
    {
        _query = query;
        CardCaption = "Tokens hoje";
    }

    /// <inheritdoc />
    public override string EmptyText => "Ainda não há uso de IA registrado. Ele aparece aqui depois da primeira leitura dos registros das suas IAs.";

    /// <summary>One block per AI.</summary>
    public IReadOnlyList<AiProviderBlock> Providers
    {
        get => _providers;
        private set => SetProperty(ref _providers, value);
    }

    /// <summary>Tokens today across every AI.</summary>
    public string TokensTodayText
    {
        get => _tokensTodayText;
        private set => SetProperty(ref _tokensTodayText, value);
    }

    /// <summary>Tokens per day across every AI, last 7 days.</summary>
    public ChartModel TotalChart
    {
        get => _totalChart;
        private set => SetProperty(ref _totalChart, value);
    }

    /// <summary>The tone of a limit: blue up to 70%, yellow up to 90%, red above.</summary>
    public static Tone ToneFor(double percent) =>
        percent <= AccentLimit ? Tone.Accent : percent <= WarningLimit ? Tone.Warning : Tone.Bad;

    /// <inheritdoc />
    protected override Task<AiOverview> QueryAsync() => _query.GetAsync();

    /// <inheritdoc />
    protected override void Project(AiOverview overview)
    {
        DateTimeOffset now = Time.GetUtcNow();
        HasData = overview.Providers.Count > 0 || overview.Total.TokensToday > 0;
        TokensTodayText = PtBr.Tokens(overview.Total.TokensToday);
        TotalChart = TokensChart("Tokens", overview.Total.Last7Days);
        Providers = overview.Providers.Select(p => Block(p, now)).ToList();

        CardHeadline = TokensTodayText;
        List<CardLine> lines = [];
        (string Provider, string Window, double Percent, DateTimeOffset? Reset)? worst = Worst(overview.Providers);
        if (worst is { } w)
        {
            string clock = w.Reset is { } at ? PtBr.ClockTime(at, now, Time.LocalTimeZone) : string.Empty;
            string reset = clock.Length == 0 ? string.Empty : clock.Contains('/') ? " · reinicia " + clock : " · reinicia às " + clock;
            lines.Add(new CardLine("Maior limite", $"{ProviderName(w.Provider)} {PtBr.Percent(w.Percent)} ({w.Window}){reset}", ToneFor(w.Percent)));
        }
        else
        {
            lines.Add(new CardLine("Maior limite", PtBr.Missing));
        }

        foreach (AiProviderOverview p in overview.Providers)
        {
            var parts = new List<string> { PtBr.Tokens(p.TokensToday) + " hoje" };
            if (p.FiveHourPercent is { } five)
            {
                parts.Add("5 h " + PtBr.Percent(five));
            }

            if (p.WeeklyPercent is { } weekly)
            {
                parts.Add("sem. " + PtBr.Percent(weekly));
            }

            double highest = Math.Max(p.FiveHourPercent ?? 0, p.WeeklyPercent ?? 0);
            lines.Add(new CardLine(ProviderName(p.Provider), string.Join(" · ", parts), highest > AccentLimit ? ToneFor(highest) : Tone.Neutral));
        }

        lines.Add(new CardLine("Semana", overview.Total.WeekTokens is { } week ? PtBr.Tokens(week) : PtBr.Missing));
        if (overview.Total.CycleTokens is { } cycle)
        {
            lines.Add(new CardLine("Ciclo", PtBr.Tokens(cycle)));
        }

        CardLines = lines;

        // The strip: tokens of the last 7 days, and today against the average of the 6 days before it.
        IReadOnlyList<DailyPoint<long>> days = overview.Total.Last7Days;
        CardSpark = days.Select(d => (double)d.Value).ToList();
        double average = days.Count > 1 ? days.Take(days.Count - 1).Average(d => (double)d.Value) : 0;
        if (average > 0)
        {
            double change = (overview.Total.TokensToday - average) / average * 100;
            CardTrend = PtBr.SignedPercent(change) + " vs. média da semana";
            CardTrendTone = change >= 0 ? Tone.Accent : Tone.Neutral;
        }
        else
        {
            CardTrend = string.Empty;
            CardTrendTone = Tone.Neutral;
        }
    }

    private static (string Provider, string Window, double Percent, DateTimeOffset? Reset)? Worst(IReadOnlyList<AiProviderOverview> providers)
    {
        (string, string, double, DateTimeOffset?)? best = null;
        foreach (AiProviderOverview p in providers)
        {
            if (p.FiveHourPercent is { } five && (best is null || five > best.Value.Item3))
            {
                best = (p.Provider, "5 h", five, p.FiveHourResetsAt);
            }

            if (p.WeeklyPercent is { } weekly && (best is null || weekly > best.Value.Item3))
            {
                best = (p.Provider, "semana", weekly, p.WeeklyResetsAt);
            }
        }

        return best;
    }

    private AiProviderBlock Block(AiProviderOverview p, DateTimeOffset now)
    {
        string subscription = p.SubscriptionName is { Length: > 0 } name
            ? p.SubscriptionPrice is { } price ? $"{name} · {Display.Money(price, p.Currency)}" : name
            : "sem assinatura";
        string cycleTokens = p.CycleTokens is { } cycle ? PtBr.Tokens(cycle) : PtBr.Missing;
        if (p.CycleTokens is not null && p.CycleStart is { } start && p.CycleEnd is { } end)
        {
            cycleTokens += $" ({PtBr.ShortDay(DayKey.Of(start, Time))} a {PtBr.ShortDay(DayKey.Of(end, Time))})";
        }

        return new AiProviderBlock(
            ProviderName(p.Provider),
            PtBr.Tokens(p.TokensToday),
            TokensChart(ProviderName(p.Provider), p.Last7Days),
            Meter("5 horas", p.FiveHourPercent, p.FiveHourResetsAt, now),
            Meter("Semana", p.WeeklyPercent, p.WeeklyResetsAt, now),
            p.FiveHourTokens is { } five ? PtBr.Tokens(five) : PtBr.Missing,
            p.WeekTokens is { } week ? PtBr.Tokens(week) : PtBr.Missing,
            cycleTokens,
            subscription,
            p.CostPerMillionTokens is { } cost ? Display.Money(cost, p.Currency) : PtBr.Missing);
    }

    private LimitMeter Meter(string label, double? percent, DateTimeOffset? resetsAt, DateTimeOffset now)
    {
        string reset = resetsAt is { } at
            ? $"reinicia {PtBr.In(at, now)} ({PtBr.ClockTime(at, now, Time.LocalTimeZone)})"
            : string.Empty;
        return percent is { } value
            ? new LimitMeter(label, value, PtBr.Percent(value), reset, ToneFor(value), Math.Clamp(value / 100, 0, 1))
            : new LimitMeter(label, null, PtBr.Missing, "sem leitura do limite", Tone.Neutral, 0);
    }

    private static ChartModel TokensChart(string name, IReadOnlyList<DailyPoint<long>> points) => new(
        points.Select(p => PtBr.ShortDay(p.Day)).ToList(),
        [new ChartSeries(name, points.Select(p => (double?)p.Value).ToList(), Palette.At(0))],
        v => PtBr.Compact(v));

    /// <summary>The display name of a provider id.</summary>
    public static string ProviderName(string provider) => provider switch
    {
        "claude" => "Claude",
        "codex" => "Codex",
        "gemini" => "Gemini",
        { Length: 0 } => "IA",
        _ => char.ToUpperInvariant(provider[0]) + provider[1..],
    };
}

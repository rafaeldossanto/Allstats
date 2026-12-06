using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Overview;

namespace Allstats.App.ViewModels;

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

/// <summary>A figure of the AI page's summary strip.</summary>
/// <param name="Label">What it is: "Hoje", "Últimos 30 dias"…</param>
/// <param name="Value">The figure.</param>
/// <param name="Caption">A line under it.</param>
public sealed record AiStat(string Label, string Value, string Caption);

/// <summary>One AI in the 30-day table; its color matches its line in the chart.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Color">The color of its line.</param>
/// <param name="TodayText">Tokens today.</param>
/// <param name="WeekText">Tokens in the last 7 days.</param>
/// <param name="MonthText">Tokens in the last 30 days.</param>
/// <param name="AverageText">Average per active day over the 30 days.</param>
/// <param name="PeakText">The best day: tokens and date.</param>
/// <param name="ActiveDaysText">Days with use out of 30.</param>
/// <param name="ShareText">Its share of the 30 days' tokens.</param>
/// <param name="Share">The same share, 0 to 1, for the bar.</param>
public sealed record AiUsageRow(
    string Name,
    string Color,
    string TodayText,
    string WeekText,
    string MonthText,
    string AverageText,
    string PeakText,
    string ActiveDaysText,
    string ShareText,
    double Share);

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
    private ChartModel _usageChart = ChartModel.Empty;
    private IReadOnlyList<AiUsageRow> _usageRows = [];
    private IReadOnlyList<AiStat> _summary = [];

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

    /// <summary>Tokens per day of each AI over the last 30 days, one line per AI.</summary>
    public ChartModel UsageChart
    {
        get => _usageChart;
        private set => SetProperty(ref _usageChart, value);
    }

    /// <summary>Each AI over the last 30 days, in the order of the page.</summary>
    public IReadOnlyList<AiUsageRow> UsageRows
    {
        get => _usageRows;
        private set => SetProperty(ref _usageRows, value);
    }

    /// <summary>The summary strip at the top of the page.</summary>
    public IReadOnlyList<AiStat> Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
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
        ProjectMonth(overview);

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
            CardTrend = PtBr.SignedPercent(change) + " vs. semana";
            CardTrendTone = change >= 0 ? Tone.Accent : Tone.Neutral;
        }
        else
        {
            CardTrend = string.Empty;
            CardTrendTone = Tone.Neutral;
        }
    }

    private void ProjectMonth(AiOverview overview)
    {
        IReadOnlyList<DailyPoint<long>> month = overview.Total.Last30Days;
        IReadOnlyList<string> labels = month.Select(p => PtBr.ShortDay(p.Day)).ToList();
        UsageChart = month.Count == 0
            ? ChartModel.Empty
            : new ChartModel(
                labels,
                overview.Providers.Select((p, i) => new ChartSeries(
                    ProviderName(p.Provider),
                    Align(month, p.Last30Days).Select(v => (double?)v).ToList(),
                    Palette.At(i))).ToList(),
                v => PtBr.Compact(v),
                v => PtBr.Tokens((long)Math.Round(v)));

        long monthTotal = month.Sum(p => p.Value);
        UsageRows = overview.Providers.Select((p, i) =>
        {
            IReadOnlyList<DailyPoint<long>> days = p.Last30Days;
            long sum = days.Sum(d => d.Value);
            int active = days.Count(d => d.Value > 0);
            DailyPoint<long>? peak = days.Where(d => d.Value > 0).OrderByDescending(d => d.Value).ThenByDescending(d => d.Day, StringComparer.Ordinal).FirstOrDefault();
            double share = monthTotal > 0 ? (double)sum / monthTotal : 0;
            return new AiUsageRow(
                ProviderName(p.Provider),
                Palette.At(i),
                PtBr.Tokens(p.TokensToday),
                PtBr.Tokens(days.TakeLast(7).Sum(d => d.Value)),
                PtBr.Tokens(sum),
                active > 0 ? PtBr.Tokens(sum / active) : PtBr.Missing,
                peak is null ? PtBr.Missing : $"{PtBr.Tokens(peak.Value)} · {PtBr.ShortDay(peak.Day)}",
                $"{active} de {days.Count}",
                monthTotal > 0 ? PtBr.Percent(Math.Round(share * 100)) : PtBr.Missing,
                share);
        }).ToList();

        Summary = month.Count == 0 ? [] : Stats(month);
    }

    /// <summary>The summary strip: today, the last 7 and 30 days, the best day and the days in use.</summary>
    private static List<AiStat> Stats(IReadOnlyList<DailyPoint<long>> month)
    {
        long today = month[^1].Value;
        IReadOnlyList<DailyPoint<long>> week = month.TakeLast(7).ToList();
        long weekSum = week.Sum(d => d.Value);
        long monthSum = month.Sum(d => d.Value);
        int active = month.Count(d => d.Value > 0);
        double before = week.Count > 1 ? week.Take(week.Count - 1).Average(d => (double)d.Value) : 0;
        string todayCaption = before > 0 ? PtBr.SignedPercent((today - before) / before * 100) + " vs. média de 6 dias" : "sem uso nos 6 dias antes";
        DailyPoint<long>? peak = month.Where(d => d.Value > 0).OrderByDescending(d => d.Value).ThenByDescending(d => d.Day, StringComparer.Ordinal).FirstOrDefault();

        // Days in a row with use, up to today (or yesterday, when today has nothing yet).
        int streak = 0;
        int last = today > 0 ? month.Count - 1 : month.Count - 2;
        for (int i = last; i >= 0 && month[i].Value > 0; i--)
        {
            streak++;
        }

        return
        [
            new AiStat("Hoje", PtBr.Tokens(today), todayCaption),
            new AiStat("Últimos 7 dias", PtBr.Tokens(weekSum), PtBr.Tokens(weekSum / 7) + " por dia"),
            new AiStat("Últimos 30 dias", PtBr.Tokens(monthSum), PtBr.Tokens(monthSum / Math.Max(1, month.Count)) + " por dia"),
            new AiStat("Maior dia", peak is null ? PtBr.Missing : PtBr.Tokens(peak.Value), peak is null ? "nos últimos 30 dias" : PtBr.ShortDay(peak.Day)),
            new AiStat("Dias com uso", $"{active} de {month.Count}", streak == 1 ? "1 dia seguido" : $"{streak} dias seguidos"),
        ];
    }

    /// <summary>A provider's values on the days of <paramref name="days"/> (zero where it has none).</summary>
    private static IEnumerable<long> Align(IReadOnlyList<DailyPoint<long>> days, IReadOnlyList<DailyPoint<long>> values)
    {
        Dictionary<string, long> byDay = values.ToDictionary(v => v.Day, v => v.Value, StringComparer.Ordinal);
        return days.Select(d => byDay.GetValueOrDefault(d.Day));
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

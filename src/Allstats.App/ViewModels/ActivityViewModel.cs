using System.Globalization;
using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Allstats.App.ViewModels;

/// <summary>What the activity calendar shows.</summary>
public enum ActivityMetric
{
    /// <summary>AI tokens per day.</summary>
    Tokens,

    /// <summary>Money spent per day.</summary>
    Spending,
}

/// <summary>One square of the calendar.</summary>
/// <param name="Day">The local day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Level">Intensity, 0 to <see cref="ActivityCalendar.Levels"/>.</param>
/// <param name="Metric">Which metric the square belongs to (picks the colour).</param>
/// <param name="Tooltip">The value and the date, masked for money while values are hidden.</param>
/// <param name="IsVisible">False for the days after today in the last column (the square is left empty).</param>
public sealed record ActivityCell(string Day, int Level, ActivityMetric Metric, string Tooltip, bool IsVisible = true);

/// <summary>One fact of the "Destaques" panel beside the calendar.</summary>
/// <param name="Label">What it is: <c>Sequência atual</c>.</param>
/// <param name="Value">The figure, masked for money while values are hidden.</param>
/// <param name="Note">A short context line, or empty.</param>
public sealed record ActivityFact(string Label, string Value, string Note);

/// <summary>One column of the calendar: a week from Sunday to Saturday.</summary>
/// <param name="MonthLabel">The month name when this column starts a month, otherwise empty.</param>
/// <param name="Days">Seven cells, Sunday first.</param>
public sealed record ActivityWeek(string MonthLabel, IReadOnlyList<ActivityCell> Days);

/// <summary>A square of the legend.</summary>
/// <param name="Level">Intensity, 0 to <see cref="ActivityCalendar.Levels"/>.</param>
/// <param name="Metric">The metric (picks the colour).</param>
public sealed record ActivityLegendCell(int Level, ActivityMetric Metric);

/// <summary>
/// The GitHub-style calendar of the overview: one square per day over the last year, coloured by AI tokens or by money spent.
/// It reloads after every read of the AI and finance areas, so it follows their 60-second refresh and their collections.
/// All members assume the UI thread.
/// </summary>
public sealed partial class ActivityViewModel : ObservableObject
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");

    private readonly IActivityQuery _query;
    private readonly DisplayState _display;
    private ActivityOverview? _last;
    private bool _loading;
    private bool _again;

    /// <summary>Creates the calendar and reloads it whenever the AI or the finance area is read.</summary>
    public ActivityViewModel(IActivityQuery query, DisplayState display, AiViewModel ai, FinanceViewModel finance)
    {
        _query = query;
        _display = display;
        ai.Refreshed += (_, _) => _ = RefreshAsync();
        finance.Refreshed += (_, _) => _ = RefreshAsync();
        display.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DisplayState.HideValues))
            {
                Project();
            }
        };
    }

    /// <summary>The metric shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTokens), nameof(IsSpending))]
    private ActivityMetric _metric = ActivityMetric.Tokens;

    /// <summary>The columns of the calendar, oldest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<ActivityWeek> _weeks = [];

    /// <summary>The legend squares, from "menos" to "mais".</summary>
    [ObservableProperty]
    private IReadOnlyList<ActivityLegendCell> _legend = [];

    /// <summary>The total of the year for the metric shown.</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>The facts beside the calendar for the metric shown (one notice when the year has nothing).</summary>
    [ObservableProperty]
    private IReadOnlyList<ActivityFact> _highlights = [];

    /// <summary>Whether anything was read yet.</summary>
    [ObservableProperty]
    private bool _hasData;

    /// <summary>Whether the calendar is hidden because money values are hidden.</summary>
    [ObservableProperty]
    private bool _isMasked;

    /// <summary>Whether tokens are shown (the token icon is selected).</summary>
    public bool IsTokens
    {
        get => Metric == ActivityMetric.Tokens;
        set
        {
            if (value)
            {
                Metric = ActivityMetric.Tokens;
            }
        }
    }

    /// <summary>Whether money spent is shown (the money icon is selected).</summary>
    public bool IsSpending
    {
        get => Metric == ActivityMetric.Spending;
        set
        {
            if (value)
            {
                Metric = ActivityMetric.Spending;
            }
        }
    }

    partial void OnMetricChanged(ActivityMetric value) => Project();

    /// <summary>Reads the query again. Overlapping calls are merged into one more read; a failure keeps what was shown.</summary>
    public async Task RefreshAsync()
    {
        if (_loading)
        {
            _again = true;
            return;
        }

        _loading = true;
        try
        {
            do
            {
                _again = false;
                try
                {
                    _last = await _query.GetAsync();
                    Project();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The areas already report database problems; the calendar keeps its last state.
                }
            }
            while (_again);
        }
        finally
        {
            _loading = false;
        }
    }

    private void Project()
    {
        if (_last is null)
        {
            return;
        }

        ActivityMetric metric = Metric;
        bool hide = _display.HideValues;
        IsMasked = hide && metric == ActivityMetric.Spending;
        HasData = true;

        List<decimal> values = metric == ActivityMetric.Tokens
            ? _last.Tokens.Select(p => (decimal)p.Value).ToList()
            : _last.Spending.Select(p => p.Value).ToList();
        IReadOnlyList<int> levels = ActivityCalendar.Intensity(values);

        decimal total = values.Sum();
        Summary = metric == ActivityMetric.Tokens
            ? $"{PtBr.Tokens((long)total)} tokens no último ano"
            : $"{_display.Money(total)} gastos no último ano";

        var cells = new List<ActivityCell>(values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            string day = _last.Tokens[i].Day;
            string date = DayKey.Parse(day).ToString("ddd, dd/MM/yyyy", Culture);
            string value = metric == ActivityMetric.Tokens
                ? $"{PtBr.Tokens((long)values[i])} tokens"
                : _display.Money(values[i]);
            cells.Add(new ActivityCell(day, levels[i], metric, $"{value} · {date}"));
        }

        // Pad the last week after today, so every column has seven squares.
        while (cells.Count % 7 != 0)
        {
            cells.Add(new ActivityCell(string.Empty, 0, metric, string.Empty, IsVisible: false));
        }

        var weeks = new List<ActivityWeek>(cells.Count / 7);
        int lastMonth = -1;
        for (int w = 0; w < cells.Count / 7; w++)
        {
            IReadOnlyList<ActivityCell> days = cells.GetRange(w * 7, 7);
            DateOnly first = DayKey.Parse(days[0].Day);
            string label = string.Empty;
            if (first.Month != lastMonth)
            {
                // The first column is often a partial month; label it only if the month has most of its week there.
                label = w == 0 && first.Day > 24 ? string.Empty : Culture.DateTimeFormat.GetAbbreviatedMonthName(first.Month).TrimEnd('.');
                lastMonth = first.Month;
            }

            weeks.Add(new ActivityWeek(label, days));
        }

        Weeks = weeks;
        Highlights = Facts(ActivityHighlights.From(_last.Tokens.Select(p => p.Day).ToList(), values), metric);
        Legend = Enumerable.Range(0, ActivityCalendar.Levels + 1).Select(l => new ActivityLegendCell(l, metric)).ToList();
    }

    private IReadOnlyList<ActivityFact> Facts(ActivityHighlights h, ActivityMetric metric)
    {
        bool tokens = metric == ActivityMetric.Tokens;
        if (!h.HasActivity)
        {
            return
            [
                new ActivityFact(
                    "Sem atividade",
                    PtBr.Missing,
                    tokens ? "Nenhum uso de IA no último ano." : "Nenhum gasto no último ano."),
            ];
        }

        string Amount(decimal value) => tokens ? PtBr.Tokens((long)value) : _display.Money(value);
        static string Days(int count) => count == 1 ? "1 dia" : $"{count} dias";

        string best = string.Empty;
        if (h.BestDay is not null)
        {
            DateOnly date = DayKey.Parse(h.BestDay);
            best = $"{Culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek).TrimEnd('.')} {date.ToString("dd/MM/yyyy", Culture)}";
        }
        string weekday = h.StrongestWeekday is { } day ? Culture.DateTimeFormat.GetDayName(day) : PtBr.Missing;
        weekday = weekday.Length > 0 ? char.ToUpper(weekday[0], Culture) + weekday[1..] : weekday;

        return
        [
            new ActivityFact("Dias ativos", h.ActiveDays.ToString(Culture), $"de {h.Days} dias"),
            new ActivityFact("Sequência", Days(h.CurrentStreak), $"recorde {Days(h.LongestStreak)}"),
            new ActivityFact("Melhor dia", Amount(h.BestValue), best),
            new ActivityFact("Últimos 30 dias", Amount(h.Last30), Change(h.Last30, h.Previous30)),
            new ActivityFact("Média diária", Amount(h.AveragePerActiveDay), tokens ? "nos dias com uso" : "nos dias com gasto"),
            new ActivityFact("Dia mais forte", weekday, tokens ? "mais tokens" : "mais gastos"),
        ];
    }

    /// <summary><c>+12% vs. anterior</c>, or a note when there is nothing to compare with.</summary>
    internal static string Change(decimal last, decimal previous)
    {
        if (previous <= 0)
        {
            return last > 0 ? "nada antes disso" : "igual ao anterior";
        }

        decimal percent = Math.Round((last - previous) / previous * 100, MidpointRounding.AwayFromZero);
        string sign = percent > 0 ? "+" : percent < 0 ? "−" : string.Empty;
        return $"{sign}{Math.Abs(percent).ToString("0", Culture)}% vs. anterior";
    }
}

using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Allstats.App.ViewModels;

/// <summary>An upcoming bill row.</summary>
/// <param name="Title">Institution and account.</param>
/// <param name="DueText">When it is due.</param>
/// <param name="TotalText">The total (masked when values are hidden).</param>
/// <param name="MinimumText">The minimum payment, or <c>null</c>.</param>
public sealed record BillRow(string Title, string DueText, string TotalText, string? MinimumText);

/// <summary>A top expense row.</summary>
/// <param name="DateText">Day and month.</param>
/// <param name="Description">The description (masked when values are hidden).</param>
/// <param name="Category">The category, or <c>null</c>.</param>
/// <param name="AmountText">The amount (masked when values are hidden).</param>
public sealed record ExpenseRow(string DateText, string Description, string? Category, string AmountText);

/// <summary>The Finance area: net worth, month spending, upcoming bills and the biggest expenses.</summary>
public sealed partial class FinanceViewModel : AreaViewModel<FinanceOverview>
{
    private const int MaxCategories = 8;
    private readonly IFinanceOverviewQuery _query;

    /// <summary>Creates the area.</summary>
    public FinanceViewModel(IFinanceOverviewQuery query, AreaContext context)
        : base(AppPage.Finance, "Finanças", [SourceIds.Finance], context)
    {
        _query = query;
        CardCaption = "Patrimônio";
    }

    /// <inheritdoc />
    public override string EmptyText => "Ainda não há dados de finanças. Configure a Pluggy em Configurações para começar.";

    /// <summary>Net worth.</summary>
    [ObservableProperty]
    private string _netWorthText = PtBr.Missing;

    /// <summary>Sum of the account balances.</summary>
    [ObservableProperty]
    private string _balanceText = PtBr.Missing;

    /// <summary>Total invested.</summary>
    [ObservableProperty]
    private string _investedText = PtBr.Missing;

    /// <summary>Credit card debt.</summary>
    [ObservableProperty]
    private string _cardDebtText = PtBr.Missing;

    /// <summary>The day the totals refer to.</summary>
    [ObservableProperty]
    private string _asOfText = string.Empty;

    /// <summary>Spending of the month so far.</summary>
    [ObservableProperty]
    private string _spendingText = PtBr.Missing;

    /// <summary>The same period of the previous month.</summary>
    [ObservableProperty]
    private string _spendingPreviousText = PtBr.Missing;

    /// <summary>The change against the previous month.</summary>
    [ObservableProperty]
    private string _spendingDeltaText = string.Empty;

    /// <summary>How the change is colored.</summary>
    [ObservableProperty]
    private Tone _spendingDeltaTone;

    /// <summary>Net worth over the last 90 days.</summary>
    [ObservableProperty]
    private ChartModel _netWorthChart = ChartModel.Empty;

    /// <summary>Spending by category: this month against the previous one.</summary>
    [ObservableProperty]
    private ChartModel _categoryChart = ChartModel.Empty;

    /// <summary>Unpaid bills, soonest first.</summary>
    [ObservableProperty]
    private IReadOnlyList<BillRow> _upcomingBills = [];

    /// <summary>The five biggest expenses of the month.</summary>
    [ObservableProperty]
    private IReadOnlyList<ExpenseRow> _topExpenses = [];

    /// <inheritdoc />
    protected override Task<FinanceOverview> QueryAsync() => _query.GetAsync();

    /// <summary>The percent change from <paramref name="previous"/> to <paramref name="current"/>, or <c>null</c> without a base.</summary>
    public static double? Change(decimal current, decimal previous) =>
        previous == 0 ? null : (double)((current - previous) / previous * 100m);

    /// <inheritdoc />
    protected override void Project(FinanceOverview overview)
    {
        HasData = overview.AsOfDay is not null
            || overview.NetWorthSeries.Count > 0
            || overview.SpendingByCategory.Count > 0
            || overview.UpcomingBills.Count > 0
            || overview.TopExpenses.Count > 0;

        NetWorthText = Display.Money(overview.NetWorth);
        BalanceText = Display.Money(overview.TotalBalance);
        InvestedText = Display.Money(overview.Invested);
        CardDebtText = Display.Money(overview.CardDebt);
        AsOfText = overview.AsOfDay is { } day ? "Posição de " + PtBr.ShortDay(day) : string.Empty;

        SpendingComparison spending = overview.MonthSpending;
        SpendingText = Display.Money(spending.Current);
        SpendingPreviousText = Display.Money(spending.Previous);
        (string deltaText, Tone deltaTone) = DescribeChange(spending);
        SpendingDeltaText = deltaText;
        SpendingDeltaTone = deltaTone;

        NetWorthChart = new ChartModel(
            overview.NetWorthSeries.Select(p => PtBr.ShortDay(p.Day)).ToList(),
            [new ChartSeries("Patrimônio", overview.NetWorthSeries.Select(p => (double?)(double)p.Value).ToList(), Palette.At(0))],
            PtBr.MoneyCompact,
            v => PtBr.Money((decimal)v),
            ZeroBased: false);

        List<CategorySpending> categories = overview.SpendingByCategory.Take(MaxCategories).ToList();
        CategoryChart = new ChartModel(
            categories.Select(c => c.Category ?? "Sem categoria").ToList(),
            [
                new ChartSeries("Mês atual", categories.Select(c => (double?)(double)c.Current).ToList(), Palette.At(0)),
                new ChartSeries("Mês anterior", categories.Select(c => (double?)(double)c.Previous).ToList(), Palette.At(6)),
            ],
            PtBr.MoneyCompact,
            v => PtBr.Money((decimal)v));

        string today = DayKey.Today(Time);
        UpcomingBills = overview.UpcomingBills.Select(b => new BillRow(
            BillTitle(b),
            DescribeDue(b.DueDate, today),
            Display.Money(b.Total),
            b.MinimumPayment is { } minimum ? "mínimo " + Display.Money(minimum) : null)).ToList();

        TopExpenses = overview.TopExpenses.Select(e => new ExpenseRow(
            PtBr.ShortDay(e.Date),
            Display.Sensitive(string.IsNullOrWhiteSpace(e.Merchant) ? e.Description : e.Merchant),
            e.Category,
            Display.Money(e.Amount))).ToList();

        CardHeadline = NetWorthText;
        CategorySpending? topCategory = overview.SpendingByCategory.FirstOrDefault(c => c.Current > 0);
        UpcomingBill? next = overview.UpcomingBills.FirstOrDefault();
        CardLines =
        [
            new("Saldo", BalanceText),
            new("Investido", InvestedText),
            new("Dívida no cartão", CardDebtText, overview.CardDebt > 0 ? Tone.Bad : Tone.Neutral),
            new("Gastos no mês", spending.Current == 0 && spending.Previous == 0 ? PtBr.Missing : SpendingText + (deltaText.Length > 0 ? " · " + deltaText : string.Empty), deltaTone),
            new("Maior categoria", topCategory is null ? PtBr.Missing : $"{topCategory.Label} · {Display.Money(topCategory.Current)}"),
            new("Próxima fatura", next is null ? PtBr.Missing : $"{Display.Money(next.Total)} · {DescribeDue(next.DueDate, today)}"),
        ];

        // The strip: net worth over the last 30 days and its change (money, so nothing is drawn while values are hidden).
        List<decimal> recent = overview.NetWorthSeries.TakeLast(30).Select(p => p.Value).ToList();
        CardSpark = Display.HideValues ? [] : recent.Select(v => (double)v).ToList();
        if (recent.Count >= 2)
        {
            decimal change = recent[^1] - recent[0];
            CardTrend = (change >= 0 ? "+" : "-") + Display.Money(Math.Abs(change)) + $" ({recent.Count} d)";
            CardTrendTone = change >= 0 ? Tone.Good : Tone.Bad;
        }
        else
        {
            CardTrend = string.Empty;
            CardTrendTone = Tone.Neutral;
        }
    }

    private static (string Text, Tone Tone) DescribeChange(SpendingComparison spending)
    {
        if (spending.Current == 0 && spending.Previous == 0)
        {
            return (string.Empty, Tone.Neutral);
        }

        double? change = Change(spending.Current, spending.Previous);
        if (change is null)
        {
            return ("sem base no mês anterior", Tone.Neutral);
        }

        string text = PtBr.SignedPercent(change.Value) + " vs. mês anterior";
        double rounded = Math.Round(change.Value, MidpointRounding.AwayFromZero);
        return (text, rounded > 0 ? Tone.Warning : rounded < 0 ? Tone.Good : Tone.Neutral);
    }

    private static string BillTitle(UpcomingBill bill)
    {
        string?[] parts = [bill.Institution, bill.AccountName];
        string title = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return title.Length > 0 ? title : "Fatura";
    }

    private static string DescribeDue(string dueDay, string today)
    {
        int days = DayKey.Parse(dueDay).DayNumber - DayKey.Parse(today).DayNumber;
        string when = days switch
        {
            0 => "hoje",
            1 => "amanhã",
            < 0 => $"atrasada {-days} d",
            _ => $"em {days} dias",
        };
        return $"vence {PtBr.ShortDay(dueDay)} ({when})";
    }
}

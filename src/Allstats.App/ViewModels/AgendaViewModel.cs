using Allstats.App.Formatting;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Allstats.App.ViewModels;

/// <summary>One line of the "Próximos dias" card.</summary>
/// <param name="Page">The area it belongs to (its badge and the page a click opens).</param>
/// <param name="DateText">Weekday and date: <c>qua 10/12</c>.</param>
/// <param name="WhenText"><c>hoje</c>, <c>amanhã</c>, <c>em 7 dias</c>.</param>
/// <param name="Title">What happens: <c>Fatura do Banco Exemplo · Cartão</c>.</param>
/// <param name="Detail">One more fact: the amount (masked while values are hidden) or the time.</param>
public sealed record AgendaRow(AppPage Page, string DateText, string WhenText, string Title, string Detail);

/// <summary>
/// The "Próximos dias" card of the overview: bills, AI limits and cycles, certificates, from the overviews the areas already
/// read (<see cref="AgendaRules"/>). It follows every read of those areas and the eye button. All members assume the UI thread.
/// </summary>
public sealed partial class AgendaViewModel : ObservableObject
{
    private readonly FinanceViewModel _finance;
    private readonly AiViewModel _ai;
    private readonly SitesViewModel _sites;
    private readonly DisplayState _display;
    private readonly TimeProvider _time;

    /// <summary>Creates the card and rebuilds it on every read of finance, AI and sites.</summary>
    public AgendaViewModel(FinanceViewModel finance, AiViewModel ai, SitesViewModel sites, DisplayState display, TimeProvider time)
    {
        _finance = finance;
        _ai = ai;
        _sites = sites;
        _display = display;
        _time = time;
        foreach (AreaViewModel area in new AreaViewModel[] { finance, ai, sites })
        {
            area.Refreshed += (_, _) => Rebuild();
        }

        display.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DisplayState.HideValues))
            {
                Rebuild();
            }
        };
    }

    /// <summary>The lines, soonest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    private IReadOnlyList<AgendaRow> _items = [];

    /// <summary>Whether there is anything coming; without it the card leaves its room to the alerts.</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>Builds the lines again from the last overviews.</summary>
    public void Rebuild()
    {
        string today = DayKey.Today(_time);
        Items = AgendaRules.Build(_finance.Snapshot, _ai.Snapshot, _sites.Snapshot, _time)
            .Select(item => Row(item, today))
            .ToList();
    }

    private AgendaRow Row(AgendaItem item, string today)
    {
        DateOnly date = DayKey.Parse(item.Day);
        int days = date.DayNumber - DayKey.Parse(today).DayNumber;
        string when = days switch
        {
            0 => "hoje",
            1 => "amanhã",
            _ => $"em {days} dias",
        };
        string time = item.At is { } at ? "às " + TimeZoneInfo.ConvertTime(at, _time.LocalTimeZone).ToString("HH:mm", PtBr.Culture) : string.Empty;
        string provider = AiViewModel.ProviderName(item.Subject);
        (AppPage page, string title, string detail) = item.Kind switch
        {
            AgendaKind.Bill => (AppPage.Finance, $"Fatura · {item.Subject}", item.Amount is { } amount ? _display.Money(amount) : string.Empty),
            AgendaKind.AiWeeklyReset => (AppPage.Ai, $"Limite semanal do {provider} reinicia", time),
            AgendaKind.AiCycleEnd => (AppPage.Ai, $"Ciclo do {provider} renova", time),
            _ => (AppPage.Sites, $"Certificado de {item.Subject} vence", "renove antes"),
        };
        string weekday = PtBr.Culture.DateTimeFormat.GetAbbreviatedDayName(date.DayOfWeek).TrimEnd('.');
        return new AgendaRow(page, $"{weekday} {date.ToString("dd/MM", PtBr.Culture)}", when, title, detail);
    }
}

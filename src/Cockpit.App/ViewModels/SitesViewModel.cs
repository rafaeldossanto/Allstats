using Cockpit.App.Formatting;
using Cockpit.Core.Collection;
using Cockpit.Core.Overview;

namespace Cockpit.App.ViewModels;

/// <summary>Whether a site answered its last check.</summary>
public enum SiteState
{
    /// <summary>No check yet.</summary>
    Unknown,

    /// <summary>The last check succeeded.</summary>
    Up,

    /// <summary>The last check failed.</summary>
    Down,
}

/// <summary>One site block of the Sites page.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Url">Public URL.</param>
/// <param name="State">Up, down or unknown (the colored dot).</param>
/// <param name="StateText">"no ar", "fora do ar" or "sem checagem".</param>
/// <param name="LatencyText">Response time of the last check.</param>
/// <param name="CertificateText">Days until the certificate expires.</param>
/// <param name="CertificateTone">Warning below 14 days.</param>
/// <param name="AvailabilityText">Availability over 7 days.</param>
/// <param name="VisitsTodayText">Visits today.</param>
/// <param name="Visits7DaysText">Visits in 7 days.</param>
/// <param name="Visits30DaysText">Visits in 30 days.</param>
/// <param name="Visits30Days">Visits per day, last 30 days.</param>
public sealed record SiteBlock(
    string Name,
    string Url,
    SiteState State,
    string StateText,
    string LatencyText,
    string CertificateText,
    Tone CertificateTone,
    string AvailabilityText,
    string VisitsTodayText,
    string Visits7DaysText,
    string Visits30DaysText,
    ChartModel Visits30Days);

/// <summary>The Sites area.</summary>
public sealed class SitesViewModel : AreaViewModel<SitesOverview>
{
    /// <summary>The certificate warns below this many days.</summary>
    public const int CertificateWarningDays = 14;

    private readonly ISitesOverviewQuery _query;
    private IReadOnlyList<SiteBlock> _sites = [];

    /// <summary>Creates the area.</summary>
    public SitesViewModel(ISitesOverviewQuery query, AreaContext context)
        : base(AppPage.Sites, "Sites", [SourceIds.SitesAnalytics, SourceIds.SitesUptime], context)
    {
        _query = query;
        CardCaption = "sites no ar";
    }

    /// <inheritdoc />
    public override string EmptyText => "Nenhum site configurado. Cadastre seus sites em Configurações para acompanhar acessos e disponibilidade.";

    /// <summary>One block per site.</summary>
    public IReadOnlyList<SiteBlock> Sites
    {
        get => _sites;
        private set => SetProperty(ref _sites, value);
    }

    /// <inheritdoc />
    protected override Task<SitesOverview> QueryAsync() => _query.GetAsync();

    /// <inheritdoc />
    protected override void Project(SitesOverview overview)
    {
        HasData = overview.Sites.Count > 0;
        Sites = overview.Sites.Select(Block).ToList();

        int up = Sites.Count(s => s.State == SiteState.Up);
        CardHeadline = overview.Sites.Count == 0 ? PtBr.Missing : $"{up} de {overview.Sites.Count}";

        long? visitsToday = overview.Sites.Any(s => s.VisitsToday.HasValue) ? overview.Sites.Sum(s => s.VisitsToday ?? 0) : null;
        List<CardLine> lines = [new("Visitas hoje", visitsToday is { } v ? PtBr.Integer(v) : PtBr.Missing)];
        List<string> down = Sites.Where(s => s.State == SiteState.Down).Select(s => s.Name).ToList();
        if (down.Count > 0)
        {
            lines.Add(new CardLine("Fora do ar", string.Join(", ", down), Tone.Bad));
        }

        foreach (SiteBlock site in Sites)
        {
            Tone tone = site.State == SiteState.Down ? Tone.Bad : site.CertificateTone is Tone.Warning or Tone.Bad ? site.CertificateTone : Tone.Neutral;
            string[] parts = [site.StateText, site.LatencyText, site.AvailabilityText.Length > 0 && site.AvailabilityText != PtBr.Missing ? site.AvailabilityText + " em 7 dias" : string.Empty];
            lines.Add(new CardLine(site.Name, string.Join(" · ", parts.Where(p => p.Length > 0 && p != PtBr.Missing)), tone));
        }

        long? visits30 = overview.Sites.Any(s => s.Visits30Days.HasValue) ? overview.Sites.Sum(s => s.Visits30Days ?? 0) : null;
        lines.Add(new CardLine("Visitas em 30 dias", visits30 is { } v30 ? PtBr.Integer(v30) : PtBr.Missing));
        int? certificate = overview.Sites.Where(s => s.CertificateDaysLeft.HasValue).Select(s => s.CertificateDaysLeft).Min();
        if (certificate is { } daysLeft)
        {
            lines.Add(new CardLine("Certificado mais próximo", daysLeft == 1 ? "1 dia" : $"{daysLeft} dias", daysLeft < 14 ? Tone.Warning : Tone.Neutral));
        }

        CardLines = lines;

        // The strip: visits per day over the last 30 days (all sites), and the last 7 days.
        int length = overview.Sites.Select(s => s.Visits30DaySeries.Count).DefaultIfEmpty(0).Max();
        CardSpark = Enumerable.Range(0, length)
            .Select(i => (double)overview.Sites.Sum(s => i < s.Visits30DaySeries.Count ? s.Visits30DaySeries[i].Value ?? 0 : 0))
            .ToList();
        long? visits7 = overview.Sites.Any(s => s.Visits7Days.HasValue) ? overview.Sites.Sum(s => s.Visits7Days ?? 0) : null;
        CardTrend = visits7 is { } v7 ? PtBr.Integer(v7) + " visitas em 7 dias" : string.Empty;
        CardTrendTone = Tone.Neutral;
    }

    private static SiteBlock Block(SiteOverview site)
    {
        SiteState state = site.LastCheck is null ? SiteState.Unknown : site.LastCheck.IsUp ? SiteState.Up : SiteState.Down;
        string stateText = state switch
        {
            SiteState.Up => "no ar",
            SiteState.Down => "fora do ar",
            _ => "sem checagem",
        };

        string certificate = site.CertificateDaysLeft is { } days
            ? days < 0 ? "vencido" : days == 1 ? "vence em 1 dia" : $"vence em {days} dias"
            : PtBr.Missing;
        Tone certificateTone = site.CertificateDaysLeft is { } left && left < CertificateWarningDays ? Tone.Warning : Tone.Neutral;

        return new SiteBlock(
            site.Name,
            site.Url,
            state,
            stateText,
            site.LastCheck?.LatencyMs is { } ms ? $"{PtBr.Integer(ms)} ms" : PtBr.Missing,
            certificate,
            certificateTone,
            site.Availability7Days is { } availability ? PtBr.Percent(availability) : PtBr.Missing,
            Visits(site.VisitsToday),
            Visits(site.Visits7Days),
            Visits(site.Visits30Days),
            new ChartModel(
                site.Visits30DaySeries.Select(p => PtBr.ShortDay(p.Day)).ToList(),
                [new ChartSeries("Visitas", site.Visits30DaySeries.Select(p => (double?)p.Value).ToList(), Palette.At(1))],
                v => PtBr.Compact(v)));
    }

    private static string Visits(long? value) => value is { } v ? PtBr.Integer(v) : PtBr.Missing;
}

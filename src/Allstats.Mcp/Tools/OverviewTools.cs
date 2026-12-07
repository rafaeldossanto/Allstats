using System.ComponentModel;
using Allstats.Core.Alerts;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>
/// The app's overview page, across areas: everything at a glance, the alerts of the bell, the coming days and the activity
/// calendar. Built from the same queries and pure rules the app uses, over what the app and the worker recorded.
/// </summary>
[McpServerToolType]
public sealed class OverviewTools
{
    /// <summary>Furthest the agenda looks ahead, in days.</summary>
    public const int MaxAgendaDays = 60;

    private readonly IFinanceOverviewQuery _finance;
    private readonly IAiOverviewQuery _ai;
    private readonly ISitesOverviewQuery _sites;
    private readonly IHealthOverviewQuery _health;
    private readonly IActivityQuery _activity;
    private readonly SourceStatusReader _sources;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public OverviewTools(
        IFinanceOverviewQuery finance,
        IAiOverviewQuery ai,
        ISitesOverviewQuery sites,
        IHealthOverviewQuery health,
        IActivityQuery activity,
        SourceStatusReader sources,
        ISettingsStore settings,
        TimeProvider time)
    {
        _finance = finance;
        _ai = ai;
        _sites = sites;
        _health = health;
        _activity = activity;
        _sources = sources;
        _settings = settings;
        _time = time;
    }

    /// <summary>Everything at a glance.</summary>
    [McpServerTool(Name = "allstats_overview", Title = "Visão geral do Allstats", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Tudo de uma vez, enxuto, como a visão geral do app: finanças (saldo, patrimônio, gastos do mês contra o mês passado, principais categorias, próxima fatura), " +
        "IA (tokens de hoje e da semana, limites por IA), sites (no ar ou fora, certificados), saúde (cada métrica com as médias, última noite e dívida de sono), " +
        "treinos (sequência e semana atual), avisos ativos e os próximos 7 dias (next_days). A dívida de sono soma as 7 noites até hoje. Bom primeiro passo para perguntas gerais (\"como estou?\").")]
    public async Task<string> Overview(CancellationToken cancellationToken)
    {
        Snapshot snapshot = await ReadAsync(cancellationToken).ConfigureAwait(false);
        AllstatsSettings settings = _settings.Current;
        string today = DayKey.Today(_time);

        FinanceOverview f = snapshot.Finance;
        var finance = new FinanceGlance(
            f.AsOfDay,
            f.TotalBalance,
            f.Invested,
            f.CardDebt,
            f.NetWorth,
            f.NetWorthSeries.Count > 1 ? f.NetWorthSeries[^1].Value - f.NetWorthSeries[0].Value : null,
            f.NetWorthSeries.Count > 1 ? f.NetWorthSeries[0].Day : null,
            f.MonthSpending.Current,
            f.MonthSpending.Previous,
            Figures.Change(f.MonthSpending.Current, f.MonthSpending.Previous),
            f.SpendingByCategory.Take(5).Select(c => new CategoryGlance(c.Label, c.Current, c.Previous)).ToList(),
            f.UpcomingBills.FirstOrDefault(),
            f.LastSuccessAt);

        AiOverview a = snapshot.Ai;
        var ai = new AiGlance(
            a.Total.TokensToday,
            a.Total.Last7Days.Sum(p => p.Value),
            a.Providers.Select(p => new AiProviderGlance(
                p.Provider, p.TokensToday, p.FiveHourPercent, p.FiveHourResetsAt, p.WeeklyPercent, p.WeeklyResetsAt, p.SubscriptionName)).ToList(),
            a.LastSuccessAt);

        var sites = new SitesGlance(
            snapshot.Sites.Sites.Count,
            snapshot.Sites.Sites.Count(s => s.LastCheck is { IsUp: true }),
            snapshot.Sites.Sites.Select(s => new SiteGlance(s.SiteId, s.Name, s.LastCheck?.IsUp, s.LastCheck?.LatencyMs, s.CertificateDaysLeft, s.Availability7Days, s.Visits7Days)).ToList(),
            snapshot.Sites.UptimeLastSuccessAt);

        HealthOverview h = snapshot.Health;
        int goal = settings.Health.EffectiveSleepGoalMinutes;
        SleepDebt debt = SleepRules.Debt(h.SleepWeek.Select(n => n.Value), goal);
        var health = new HealthGlance(
            h.Metrics.Select(m => new MetricGlance(m.Metric, Figures.Round(m.Value, 2), m.ValueDay, Figures.Round(m.Average7Days, 2), Figures.Round(m.Average30Days, 2))).ToList(),
            h.LastNightSleep,
            goal,
            debt.DebtMinutes,
            debt.NightsWithData,
            h.LastSuccessAt);

        TrainingGlance? training = h.Training is { } t
            ? new TrainingGlance(
                t.Streak?.Weeks,
                t.Weeks.Count > 0 ? t.Weeks[^1] : null,
                t.Recent.FirstOrDefault() is { } last ? new LastActivityGlance(last.Day, last.SportType, last.DistanceMeters, last.MovingSeconds) : null,
                t.ActivityCount,
                t.LastSuccessAt)
            : null;

        IReadOnlyList<AgendaItem> agenda = AgendaRules.Build(snapshot.Finance, snapshot.Ai, snapshot.Sites, _time, 7, 20);
        return McpJson.Write(new OverviewResult(
            today,
            finance,
            ai,
            sites,
            health,
            training,
            snapshot.Alerts.Select(AlertResult.From).ToList(),
            agenda.Select(AgendaResult.From).ToList()));
    }

    /// <summary>The alerts of the bell.</summary>
    [McpServerTool(Name = "allstats_alerts", Title = "Avisos", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Os avisos ativos, como no sino do app, do mais urgente para o menos: fatura vencendo, limite de IA perto do fim, site fora do ar, certificado vencendo, " +
        "login do Google ou do Strava expirado e coleta atrasada. Cada um traz a área, a gravidade e a explicação (por que apareceu e o que fazer).")]
    public async Task<string> Alerts(CancellationToken cancellationToken)
    {
        Snapshot snapshot = await ReadAsync(cancellationToken).ConfigureAwait(false);
        AlertSettings rules = _settings.Current.Alerts;
        return McpJson.Write(new AlertsResult(
            snapshot.Alerts.Count,
            new AlertThresholds(rules.BillDueDays, rules.AiLimitPercent, rules.CertificateDays, rules.StaleIntervalMultiplier),
            snapshot.Alerts.Select(AlertResult.From).ToList()));
    }

    /// <summary>What is coming in the next days.</summary>
    [McpServerTool(Name = "allstats_agenda", Title = "Próximos dias", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "O que vem pela frente, do mais próximo para o mais distante, como em \"Próximos dias\" do app: faturas de cartão a vencer (com o total), " +
        "limites semanais de IA que reiniciam, ciclos de assinatura de IA que renovam e certificados de sites que vencem.")]
    public async Task<string> Agenda(
        [Description("Quantos dias olhar à frente, de 1 a 60. Padrão: 30.")] int? days = null,
        [Description("Máximo de itens, de 1 a 200. Padrão: 50.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        int horizon = ToolInput.Number(days, nameof(days), AgendaRules.HorizonDays, 1, MaxAgendaDays);
        int max = ToolInput.Number(limit, nameof(limit), 50, 1, 200);
        FinanceOverview finance = await _finance.GetAsync(cancellationToken).ConfigureAwait(false);
        AiOverview ai = await _ai.GetAsync(cancellationToken).ConfigureAwait(false);
        SitesOverview sites = await _sites.GetAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<AgendaItem> all = AgendaRules.Build(finance, ai, sites, _time, horizon, max + 1);
        List<AgendaResult> items = all.Take(max).Select(AgendaResult.From).ToList();
        return McpJson.WriteFitted(items, all.Count > max, (fitted, cut) =>
            new AgendaListResult(DayKey.Today(_time), DayKey.AddDays(DayKey.Today(_time), horizon), fitted.Count, cut, fitted));
    }

    /// <summary>The activity calendar and its highlights.</summary>
    [McpServerTool(Name = "allstats_activity", Title = "Calendário de atividade", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "O calendário de atividade do app (as últimas 53 semanas, até hoje) em tokens de IA e em gastos por dia, com os destaques de cada um: dias ativos, sequência atual e mais longa, " +
        "melhor dia, últimos 30 dias contra os 30 anteriores, média por dia ativo e dia da semana mais forte. Os dias vêm só quando têm valor.")]
    public async Task<string> Activity(
        [Description("tokens, spending ou both (padrão).")] string? metric = null,
        CancellationToken cancellationToken = default)
    {
        string which = ToolInput.Choice(metric, nameof(metric), "both", "tokens", "spending", "both");
        ActivityOverview overview = await _activity.GetAsync(cancellationToken).ConfigureAwait(false);
        ActivitySeries? tokens = which is "tokens" or "both"
            ? Series(overview.Tokens.Select(p => p.Day).ToList(), overview.Tokens.Select(p => (decimal)p.Value).ToList())
            : null;
        ActivitySeries? spending = which is "spending" or "both"
            ? Series(overview.Spending.Select(p => p.Day).ToList(), overview.Spending.Select(p => p.Value).ToList())
            : null;
        return McpJson.Write(new ActivityResult(overview.FromDay, overview.ToDay, tokens, spending));
    }

    private static ActivitySeries Series(IReadOnlyList<string> days, IReadOnlyList<decimal> values)
    {
        ActivityHighlights h = ActivityHighlights.From(days, values);
        var highlights = new HighlightsResult(
            h.Days, h.ActiveDays, h.CurrentStreak, h.LongestStreak, h.BestDay, h.BestValue, h.Last30, h.Previous30, Figures.Change(h.Last30, h.Previous30),
            Math.Round(h.AveragePerActiveDay, 2), h.StrongestWeekday is { } day ? Figures.Weekday(day) : null);
        List<ActivityDay> active = days.Zip(values).Where(p => p.Second > 0).Select(p => new ActivityDay(p.First, p.Second)).ToList();
        return new ActivitySeries(values.Sum(), highlights, active);
    }

    private async Task<Snapshot> ReadAsync(CancellationToken cancellationToken)
    {
        FinanceOverview finance = await _finance.GetAsync(cancellationToken).ConfigureAwait(false);
        AiOverview ai = await _ai.GetAsync(cancellationToken).ConfigureAwait(false);
        SitesOverview sites = await _sites.GetAsync(cancellationToken).ConfigureAwait(false);
        HealthOverview health = await _health.GetAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SourceReading> readings = await _sources.ReadAsync(cancellationToken).ConfigureAwait(false);
        var input = new AlertInput(
            finance,
            ai,
            sites,
            readings.ToDictionary(r => r.Status.SourceId, r => r.Status, StringComparer.Ordinal),
            readings.ToDictionary(r => r.Status.SourceId, r => r.Interval, StringComparer.Ordinal));
        IReadOnlyList<AppAlert> alerts = AlertEvaluator.Evaluate(input, _settings.Current, _time);
        return new Snapshot(finance, ai, sites, health, alerts);
    }

    private sealed record Snapshot(FinanceOverview Finance, AiOverview Ai, SitesOverview Sites, HealthOverview Health, IReadOnlyList<AppAlert> Alerts);

    private sealed record CategoryGlance(string Category, decimal Current, decimal Previous);

    private sealed record FinanceGlance(
        string? AsOfDay, decimal? TotalBalance, decimal? Invested, decimal? CardDebt, decimal? NetWorth, decimal? NetWorthChange, string? NetWorthChangeSince,
        decimal MonthSpending, decimal MonthSpendingPrevious, double? MonthSpendingChangePercent, IReadOnlyList<CategoryGlance> TopCategories,
        UpcomingBill? NextBill, DateTimeOffset? LastSuccessAt);

    private sealed record AiProviderGlance(
        string Provider, long TokensToday, double? FiveHourPercent, DateTimeOffset? FiveHourResetsAt, double? WeeklyPercent, DateTimeOffset? WeeklyResetsAt,
        string? SubscriptionName);

    private sealed record AiGlance(long TokensToday, long TokensLast7Days, IReadOnlyList<AiProviderGlance> Providers, DateTimeOffset? LastSuccessAt);

    private sealed record SiteGlance(string SiteId, string Name, bool? IsUp, int? LatencyMs, int? CertificateDaysLeft, double? Availability7Days, long? Visits7Days);

    private sealed record SitesGlance(int Count, int Up, IReadOnlyList<SiteGlance> Sites, DateTimeOffset? LastSuccessAt);

    private sealed record MetricGlance(HealthMetric Metric, double? Value, string? ValueDay, double? Average7Days, double? Average30Days);

    private sealed record HealthGlance(
        IReadOnlyList<MetricGlance> Metrics, SleepSummary? LastNightSleep, int SleepGoalMinutes, int SleepDebtMinutes, int SleepDebtNights,
        DateTimeOffset? LastSuccessAt);

    private sealed record LastActivityGlance(string Day, string SportType, double? DistanceMeters, int? MovingSeconds);

    private sealed record TrainingGlance(int? StreakWeeks, TrainingWeek? ThisWeek, LastActivityGlance? LastActivity, int ActivityCount, DateTimeOffset? LastSuccessAt);

    private sealed record OverviewResult(
        string Today, FinanceGlance Finance, AiGlance Ai, SitesGlance Sites, HealthGlance Health, TrainingGlance? Training,
        IReadOnlyList<AlertResult> Alerts, IReadOnlyList<AgendaResult> NextDays);

    private sealed record AlertResult(string Key, AlertKind Kind, AlertArea Area, AlertSeverity Severity, string Title, string Detail, string Explanation)
    {
        public static AlertResult From(AppAlert a) => new(a.Key, a.Kind, a.Area, a.Severity, a.Title, a.Detail, a.Explanation);
    }

    private sealed record AlertThresholds(int BillDueDays, double AiLimitPercent, int CertificateDays, double StaleIntervalMultiplier);

    private sealed record AlertsResult(int Count, AlertThresholds Thresholds, IReadOnlyList<AlertResult> Alerts);

    private sealed record AgendaResult(string Day, DateTimeOffset? At, AgendaKind Kind, string Subject, decimal? Amount)
    {
        public static AgendaResult From(AgendaItem i) => new(i.Day, i.At, i.Kind, i.Subject, i.Amount);
    }

    private sealed record AgendaListResult(string From, string To, int Count, bool Truncated, IReadOnlyList<AgendaResult> Items);

    private sealed record HighlightsResult(
        int Days, int ActiveDays, int CurrentStreak, int LongestStreak, string? BestDay, decimal BestValue, decimal Last30Days, decimal Previous30Days,
        double? ChangePercent, decimal AveragePerActiveDay, string? StrongestWeekday);

    private sealed record ActivityDay(string Day, decimal Value);

    private sealed record ActivitySeries(decimal Total, HighlightsResult Highlights, IReadOnlyList<ActivityDay> Days);

    private sealed record ActivityResult(string From, string To, ActivitySeries? Tokens, ActivitySeries? Spending);
}

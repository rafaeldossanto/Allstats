using System.ComponentModel;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>AI usage: limits, subscriptions and tokens per day.</summary>
[McpServerToolType]
public sealed class AiTools
{
    private readonly IAiOverviewQuery _overview;
    private readonly IAiStatusRepository _status;
    private readonly IAiDailyRepository _daily;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public AiTools(IAiOverviewQuery overview, IAiStatusRepository status, IAiDailyRepository daily, TimeProvider time)
    {
        _overview = overview;
        _status = status;
        _daily = daily;
        _time = time;
    }

    /// <summary>The AI page of the app.</summary>
    [McpServerTool(Name = "ai_overview", Title = "Resumo do uso de IA", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "O uso de IA como na tela do Allstats: tokens de hoje, dos últimos 7 e 30 dias (no total e por IA, dia a dia) e, por IA, o uso dos limites de 5 horas e da semana, " +
        "quando reiniciam, plano, preço, ciclo e custo por milhão de tokens. As IAs vêm da usada por último para a mais antiga.")]
    public async Task<string> Overview(CancellationToken cancellationToken) =>
        McpJson.Write(await _overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Limits and subscription per provider.</summary>
    [McpServerTool(Name = "ai_status", Title = "Limites e assinaturas de IA", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Por provedor de IA, como o coletor gravou: uso do limite de 5 horas e semanal (%), quando reiniciam, tokens recentes, plano, preço, ciclo e custo por milhão de tokens.")]
    public async Task<string> Status(CancellationToken cancellationToken)
    {
        IReadOnlyList<AiStatusDocument> providers = await _status.GetAllAsync(cancellationToken).ConfigureAwait(false);
        List<AiStatusDocument> items = providers.OrderBy(p => p.Provider, StringComparer.Ordinal).ToList();
        return McpJson.WriteList(items, false);
    }

    /// <summary>Tokens per provider and day.</summary>
    [McpServerTool(Name = "ai_usage_daily", Title = "Tokens de IA por dia", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Tokens de entrada, saída, cache (leitura e escrita) e total por provedor e dia.")]
    public async Task<string> UsageDaily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Só este provedor (por exemplo claude). Veja os provedores em ai_overview.")] string? provider = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        string? only = ToolInput.Identifier(provider, nameof(provider));
        IReadOnlyList<AiDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        List<AiDailyDocument> items = days
            .Where(d => only is null || string.Equals(d.Provider, only, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Day, StringComparer.Ordinal).ThenBy(d => d.Provider, StringComparer.Ordinal)
            .ToList();
        return McpJson.WriteList(items, false);
    }

    /// <summary>Tokens added up by provider or time, against the period before.</summary>
    [McpServerTool(Name = "ai_usage_summary", Title = "Uso de IA agrupado", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Soma os tokens de um período agrupados por provedor, mês, semana, dia da semana ou dia: entrada, saída, cache, total, dias com uso e a parte de cada grupo. " +
        "Traz o dia de maior uso e a comparação com o período anterior (o mesmo trecho do mês anterior quando se pede um month; senão, o mesmo número de dias logo antes).")]
    public async Task<string> UsageSummary(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Um mês inteiro, yyyy-MM, no lugar de from/to.")] string? month = null,
        [Description("provider (padrão), month, week, weekday ou day.")] string? group_by = null,
        [Description("Só este provedor.")] string? provider = null,
        CancellationToken cancellationToken = default)
    {
        DayPeriod period = ToolInput.Period(from, to, month, _time);
        DayPeriod previous = period.Previous();
        string grouping = ToolInput.Choice(group_by, nameof(group_by), "provider", "provider", "month", "week", "weekday", "day");
        string? only = ToolInput.Identifier(provider, nameof(provider));

        IReadOnlyList<AiDailyDocument> days = await _daily.GetRangeAsync(previous.From, period.To, cancellationToken).ConfigureAwait(false);
        List<AiDailyDocument> selected = days
            .Where(d => only is null || string.Equals(d.Provider, only, StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<AiDailyDocument> current = selected.Where(d => period.Contains(d.Day)).ToList();
        long previousTotal = selected.Where(d => previous.Contains(d.Day)).Sum(d => d.TotalTokens);
        long total = current.Sum(d => d.TotalTokens);

        IEnumerable<AiGroup> groups = current
            .GroupBy(d => grouping switch
            {
                "month" => ToolInput.MonthKey(d.Day),
                "week" => TrainingRules.WeekStart(d.Day),
                "weekday" => ((int)DayKey.Parse(d.Day).DayOfWeek).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "day" => d.Day,
                _ => d.Provider,
            }, StringComparer.Ordinal)
            .Select(g => new AiGroup(
                g.Key,
                grouping == "weekday" ? Figures.Weekday(DayKey.Parse(g.First().Day).DayOfWeek) : g.Key,
                g.Sum(d => d.InputTokens),
                g.Sum(d => d.OutputTokens),
                g.Sum(d => d.CacheReadTokens),
                g.Sum(d => d.CacheWriteTokens),
                g.Sum(d => d.TotalTokens),
                g.Where(d => d.TotalTokens > 0).Select(d => d.Day).Distinct(StringComparer.Ordinal).Count(),
                Figures.Percent(g.Sum(d => d.TotalTokens), total)));
        List<AiGroup> ordered = grouping is "provider" or "weekday"
            ? groups.OrderByDescending(g => g.TotalTokens).ThenBy(g => g.Key, StringComparer.Ordinal).ToList()
            : groups.OrderBy(g => g.Key, StringComparer.Ordinal).ToList();

        var byDay = current.GroupBy(d => d.Day, StringComparer.Ordinal).Select(g => (Day: g.Key, Tokens: g.Sum(d => d.TotalTokens))).ToList();
        (string Day, long Tokens)? busiest = byDay.Count == 0 ? null : byDay.OrderByDescending(d => d.Tokens).ThenBy(d => d.Day, StringComparer.Ordinal).First();
        int activeDays = byDay.Count(d => d.Tokens > 0);

        return McpJson.WriteFitted(ordered, false, (fitted, cut) => new AiSummaryResult(
            period.From,
            period.To,
            grouping,
            total,
            current.Sum(d => d.InputTokens),
            current.Sum(d => d.OutputTokens),
            current.Sum(d => d.CacheReadTokens),
            current.Sum(d => d.CacheWriteTokens),
            activeDays,
            activeDays == 0 ? 0 : total / activeDays,
            busiest?.Day,
            busiest?.Tokens,
            previous.From,
            previous.To,
            previousTotal,
            Figures.Change((decimal)total, previousTotal),
            fitted.Count,
            cut,
            fitted));
    }

    private sealed record AiGroup(
        string Key, string Label, long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, long TotalTokens, int ActiveDays,
        double? SharePercent);

    private sealed record AiSummaryResult(
        string From, string To, string GroupBy, long TotalTokens, long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens,
        int ActiveDays, long AveragePerActiveDay, string? BusiestDay, long? BusiestDayTokens, string PreviousFrom, string PreviousTo, long PreviousTotalTokens,
        double? ChangePercent, int Count, bool Truncated, IReadOnlyList<AiGroup> Groups);
}

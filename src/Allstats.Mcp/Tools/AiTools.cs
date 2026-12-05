using System.ComponentModel;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>AI usage: limits, subscriptions and tokens per day.</summary>
[McpServerToolType]
public sealed class AiTools
{
    private readonly IAiStatusRepository _status;
    private readonly IAiDailyRepository _daily;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public AiTools(IAiStatusRepository status, IAiDailyRepository daily, TimeProvider time)
    {
        _status = status;
        _daily = daily;
        _time = time;
    }

    /// <summary>Limits and subscription per provider.</summary>
    [McpServerTool(Name = "ai_status", Title = "Limites e assinaturas de IA", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Por provedor de IA: uso do limite de 5 horas e semanal (%), quando reiniciam, tokens recentes, plano, preço e custo por milhão de tokens.")]
    public async Task<string> Status(CancellationToken cancellationToken)
    {
        IReadOnlyList<AiStatusDocument> providers = await _status.GetAllAsync(cancellationToken).ConfigureAwait(false);
        List<AiStatusDocument> items = providers.OrderBy(p => p.Provider, StringComparer.Ordinal).ToList();
        return McpJson.Write(ListResult<AiStatusDocument>.Of(items, false));
    }

    /// <summary>Tokens per provider and day.</summary>
    [McpServerTool(Name = "ai_usage_daily", Title = "Tokens de IA por dia", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Tokens de entrada, saída, cache e total por provedor e dia.")]
    public async Task<string> UsageDaily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Só este provedor (por exemplo claude). Veja os provedores em ai_status.")] string? provider = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        string? only = ToolInput.Identifier(provider, nameof(provider));
        IReadOnlyList<AiDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        List<AiDailyDocument> items = days
            .Where(d => only is null || string.Equals(d.Provider, only, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Day, StringComparer.Ordinal).ThenBy(d => d.Provider, StringComparer.Ordinal)
            .ToList();
        return McpJson.Write(ListResult<AiDailyDocument>.Of(items, false));
    }
}

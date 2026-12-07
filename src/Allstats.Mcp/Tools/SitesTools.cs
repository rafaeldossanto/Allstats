using System.ComponentModel;
using Allstats.Core.Overview;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>Sites: visits per day and availability checks.</summary>
[McpServerToolType]
public sealed class SitesTools
{
    /// <summary>Most hours of checks a call can ask for (the checks live 30 days).</summary>
    public const int MaxCheckHours = 30 * 24;

    private readonly ISitesOverviewQuery _overview;
    private readonly ISitesDailyRepository _daily;
    private readonly ArchiveReader _archive;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public SitesTools(ISitesOverviewQuery overview, ISitesDailyRepository daily, ArchiveReader archive, TimeProvider time)
    {
        _overview = overview;
        _daily = daily;
        _archive = archive;
        _time = time;
    }

    /// <summary>The sites summary the app shows.</summary>
    [McpServerTool(Name = "sites_overview", Title = "Resumo dos sites", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Cada site: se está no ar, tempo de resposta, dias até o certificado vencer e acessos recentes.")]
    public async Task<string> Overview(CancellationToken cancellationToken) =>
        McpJson.Write(await _overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Analytics per site and day.</summary>
    [McpServerTool(Name = "sites_analytics_daily", Title = "Acessos dos sites por dia", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Visitas, visualizações de página, requisições, visitantes únicos e bytes por site e dia (Cloudflare).")]
    public async Task<string> AnalyticsDaily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Só este site (site_id de sites_overview).")] string? site = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        string? only = ToolInput.Identifier(site, nameof(site));
        IReadOnlyList<SitesDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        List<SitesDailyDocument> items = days
            .Where(d => only is null || string.Equals(d.Site, only, StringComparison.Ordinal))
            .OrderBy(d => d.Day, StringComparer.Ordinal).ThenBy(d => d.Site, StringComparer.Ordinal)
            .ToList();
        return McpJson.WriteList(items, false);
    }

    /// <summary>Availability checks.</summary>
    [McpServerTool(Name = "sites_checks", Title = "Verificações de disponibilidade", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Verificações de disponibilidade das últimas horas: no ar ou fora, status HTTP, latência e dias do certificado. Guardadas por 30 dias.")]
    public async Task<string> Checks(
        [Description("Só este site (site_id de sites_overview).")] string? site = null,
        [Description("Quantas horas para trás, de 1 a 720. Padrão: 24.")] int? hours = null,
        [Description("Máximo de itens, de 1 a 1000. Padrão: 200.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        int window = hours ?? 24;
        if (window is < 1 or > MaxCheckHours)
        {
            throw new McpException($"O parâmetro hours precisa ficar entre 1 e {MaxCheckHours}.");
        }

        string? only = ToolInput.Identifier(site, nameof(site));
        Page<SiteCheckDocument> page = await _archive
            .SiteChecksAsync(_time.GetUtcNow().AddHours(-window), only, ToolInput.Limit(limit), cancellationToken).ConfigureAwait(false);
        return McpJson.WriteList(page.Items, page.Truncated);
    }
}

using System.ComponentModel;
using System.Text.Json.Nodes;
using Allstats.Core.Overview;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>Health (Google Health): daily metrics and the full archive (roll-ups, 5-minute windows, raw points).</summary>
[McpServerToolType]
public sealed class HealthTools
{
    /// <summary>Widest range of raw points per call, in days (sleep sessions and workouts are large).</summary>
    public const int MaxPointDays = 31;

    private readonly IHealthOverviewQuery _overview;
    private readonly IHealthDailyRepository _daily;
    private readonly IHealthRollupRepository _rollups;
    private readonly IHealthIntradayRepository _intraday;
    private readonly ArchiveReader _archive;
    private readonly FieldReader _fields;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public HealthTools(
        IHealthOverviewQuery overview,
        IHealthDailyRepository daily,
        IHealthRollupRepository rollups,
        IHealthIntradayRepository intraday,
        ArchiveReader archive,
        FieldReader fields,
        TimeProvider time)
    {
        _overview = overview;
        _daily = daily;
        _rollups = rollups;
        _intraday = intraday;
        _archive = archive;
        _fields = fields;
        _time = time;
    }

    /// <summary>The health summary the app shows.</summary>
    [McpServerTool(Name = "health_overview", Title = "Resumo da saúde", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Resumo da saúde como na tela do Allstats: métricas recentes, sono da última noite e da semana, treinos.")]
    public async Task<string> Overview(CancellationToken cancellationToken) =>
        McpJson.Write(await _overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Daily metrics.</summary>
    [McpServerTool(Name = "health_daily", Title = "Saúde por dia", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Por dia: passos, minutos em zona ativa, frequência cardíaca de repouso, VFC, SpO2, sono (duração, horários e fases), peso e distância.")]
    public async Task<string> Daily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        IReadOnlyList<HealthDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        return McpJson.Write(ListResult<HealthDailyDocument>.Of(days, false));
    }

    /// <summary>The data types in the archive.</summary>
    [McpServerTool(Name = "health_types", Title = "Tipos de dado de saúde", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Quais tipos de dado do Google Health existem no arquivo (por exemplo heart-rate, steps, sleep), separados por coleção: rollups (por dia), intraday (janelas de 5 minutos) e points (registros brutos).")]
    public async Task<string> Types(CancellationToken cancellationToken) =>
        McpJson.Write(await _archive.HealthTypesAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Daily roll-ups of one type.</summary>
    [McpServerTool(Name = "health_rollups", Title = "Saúde: totais diários por tipo", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Totais diários de um tipo de dado do Google Health (veja health_types → rollups), com os valores como a API envia.")]
    public async Task<string> Rollups(
        [Description("Tipo de dado, por exemplo heart-rate.")] string type,
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        string dataType = RequiredType(type);
        (string start, string end) = ToolInput.Range(from, to, _time);
        IReadOnlyList<HealthRollupDocument> days = await _rollups.GetRangeAsync(dataType, start, end, cancellationToken).ConfigureAwait(false);
        List<RollupResult> items = days.Select(d => new RollupResult(d.Day, McpJson.FromBson(d.Values))).ToList();
        return McpJson.Write(new TypedResult<RollupResult>(dataType, items.Count, false, items));
    }

    /// <summary>5-minute windows of one type on one day.</summary>
    [McpServerTool(Name = "health_intraday", Title = "Saúde: janelas de 5 minutos", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Janelas de 5 minutos de um tipo de dado num dia (por exemplo frequência cardíaca mínima, média e máxima). Veja health_types → intraday.")]
    public async Task<string> Intraday(
        [Description("Tipo de dado, por exemplo heart-rate.")] string type,
        [Description("O dia, yyyy-MM-dd.")] string date,
        CancellationToken cancellationToken = default)
    {
        string dataType = RequiredType(type);
        string day = ToolInput.Day(date, nameof(date));
        IReadOnlyList<HealthIntradayDocument> days = await _intraday.GetRangeAsync(dataType, day, day, cancellationToken).ConfigureAwait(false);
        List<WindowResult> windows = days
            .SelectMany(d => d.Windows)
            .Select(w => new WindowResult(w.Start, w.End, McpJson.FromBson(w.Values)))
            .ToList();
        return McpJson.Write(new TypedResult<WindowResult>(dataType, windows.Count, false, windows) { Day = day });
    }

    /// <summary>Raw points of one type.</summary>
    [McpServerTool(Name = "health_points", Title = "Saúde: registros brutos", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Registros brutos de um tipo de dado, como a API do Google Health envia: sessões de sono com fases, exercícios, medições. Até 31 dias por chamada. Veja health_types → points.")]
    public async Task<string> Points(
        [Description("Tipo de dado, por exemplo sleep.")] string type,
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        string dataType = RequiredType(type);
        (string start, string end) = ToolInput.Range(from, to, _time, MaxPointDays);
        Page<HealthPointsDocument> page = await _archive
            .HealthPointsAsync(dataType, start, end, MaxPointDays, cancellationToken).ConfigureAwait(false);
        List<PointsDayResult> items = page.Items.Select(d =>
        {
            bool failed = false;
            JsonNode? points = McpJson.Parse(_fields.Read(d.PointsCipher, HealthPointRepository.PointsContext, ref failed));
            return new PointsDayResult(d.Day, d.Count, points, failed ? true : null);
        }).ToList();
        return McpJson.Write(new TypedResult<PointsDayResult>(dataType, items.Count, page.Truncated, items));
    }

    private static string RequiredType(string? type) =>
        ToolInput.Identifier(type, "type") ?? throw new McpException("Informe o parâmetro type (veja health_types).");

    private sealed record TypedResult<T>(string Type, int Count, bool Truncated, IReadOnlyList<T> Items)
    {
        public string? Day { get; init; }
    }

    private sealed record RollupResult(string Day, JsonNode? Values);

    private sealed record WindowResult(DateTimeOffset Start, DateTimeOffset End, JsonNode? Values);

    private sealed record PointsDayResult(string Day, int Count, JsonNode? Points, bool? DecryptError);
}

using System.ComponentModel;
using System.Text.Json.Nodes;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Core.Overview;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>Health (Google Health): daily metrics, sleep, trends and the full archive (roll-ups, 5-minute windows, raw points).</summary>
[McpServerToolType]
public sealed class HealthTools
{
    /// <summary>Widest range of raw points per call, in days (sleep sessions and workouts are large).</summary>
    public const int MaxPointDays = 31;

    private static readonly (HealthMetric Metric, string Unit, bool Summed, Func<HealthDailyDocument, double?> Read)[] Metrics =
    [
        (HealthMetric.Steps, "passos", true, d => d.Steps),
        (HealthMetric.ActiveZoneMinutes, "min", true, d => d.ActiveZoneMinutes),
        (HealthMetric.Distance, "km", true, d => d.DistanceKm),
        (HealthMetric.RestingHeartRate, "bpm", false, d => d.RestingHeartRate),
        (HealthMetric.HeartRateVariability, "ms", false, d => d.HeartRateVariabilityMs),
        (HealthMetric.Spo2, "%", false, d => d.Spo2Percent),
        (HealthMetric.SleepMinutes, "min", false, d => d.SleepMinutes),
        (HealthMetric.Weight, "kg", false, d => d.WeightKg),
    ];

    private readonly IHealthOverviewQuery _overview;
    private readonly IHealthDailyRepository _daily;
    private readonly IHealthRollupRepository _rollups;
    private readonly IHealthIntradayRepository _intraday;
    private readonly ArchiveReader _archive;
    private readonly FieldReader _fields;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public HealthTools(
        IHealthOverviewQuery overview,
        IHealthDailyRepository daily,
        IHealthRollupRepository rollups,
        IHealthIntradayRepository intraday,
        ArchiveReader archive,
        FieldReader fields,
        ISettingsStore settings,
        TimeProvider time)
    {
        _overview = overview;
        _daily = daily;
        _rollups = rollups;
        _intraday = intraday;
        _archive = archive;
        _fields = fields;
        _settings = settings;
        _time = time;
    }

    /// <summary>The health summary the app shows.</summary>
    [McpServerTool(Name = "health_overview", Title = "Resumo da saúde", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Resumo da saúde como na tela do Allstats: cada métrica (valor de hoje ou o último, médias dos 7 e 30 dias anteriores e a série de 30 dias), " +
        "a última noite e as noites da semana com fases, e os treinos do Strava (semanas, sequência, recordes, equipamentos).")]
    public async Task<string> Overview(CancellationToken cancellationToken) =>
        McpJson.Write(await _overview.GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Daily metrics.</summary>
    [McpServerTool(Name = "health_daily", Title = "Saúde por dia", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Por dia: passos, minutos em zona ativa, frequência cardíaca de repouso, VFC (ms), SpO2 (%), sono (duração, horários em UTC e fases em minutos), peso (kg) e distância (km).")]
    public async Task<string> Daily(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        IReadOnlyList<HealthDailyDocument> days = await _daily.GetRangeAsync(start, end, cancellationToken).ConfigureAwait(false);
        return McpJson.WriteList(days, false);
    }

    /// <summary>Sleep night by night, with averages and the sleep debt.</summary>
    [McpServerTool(Name = "health_sleep", Title = "Sono", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Sono noite a noite (o dia é o dia em que acordou): duração, horário de deitar e de acordar no fuso local, tempo na cama, fases (profundo, leve, REM, acordado), " +
        "tempo para dormir e eficiência. Traz médias do período (inclusive horários médios), a pior e a melhor noite, a meta de sono e a dívida de sono: " +
        "a soma do que faltou para a meta em cada noite com registro (uma noite longa não paga uma curta), no período e nas 7 noites até o último dia.")]
    public async Task<string> Sleep(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        int goal = _settings.Current.Health.EffectiveSleepGoalMinutes;
        string weekStart = DayKey.AddDays(end, -(SleepRules.WeekNights - 1));
        string readFrom = string.CompareOrdinal(weekStart, start) < 0 ? weekStart : start;
        IReadOnlyList<HealthDailyDocument> days = await _daily.GetRangeAsync(readFrom, end, cancellationToken).ConfigureAwait(false);

        List<NightResult> nights = days
            .Where(d => d.SleepMinutes is > 0 && string.CompareOrdinal(d.Day, start) >= 0)
            .OrderBy(d => d.Day, StringComparer.Ordinal)
            .Select(d => new NightResult(
                d.Day,
                d.SleepMinutes!.Value,
                LocalClock(d.SleepStart),
                LocalClock(d.SleepEnd),
                d.SleepInBedMinutes,
                d.SleepDeepMinutes,
                d.SleepLightMinutes,
                d.SleepRemMinutes,
                d.SleepAwakeMinutes,
                d.SleepToFallAsleepMinutes,
                d.SleepInBedMinutes is > 0 and var bed ? Math.Round(Math.Min(100, d.SleepMinutes.Value * 100.0 / bed), 1) : null,
                d.SleepMinutes.Value < goal))
            .ToList();

        SleepDebt periodDebt = SleepRules.Debt(nights.Select(n => (int?)n.Minutes), goal);
        Dictionary<string, int?> byDay = days.ToDictionary(d => d.Day, d => d.SleepMinutes is > 0 ? d.SleepMinutes : null, StringComparer.Ordinal);
        SleepDebt weekDebt = SleepRules.Debt(DayKey.Range(weekStart, end).Select(day => byDay.GetValueOrDefault(day)), goal);

        NightResult? best = nights.OrderByDescending(n => n.Minutes).ThenBy(n => n.Day, StringComparer.Ordinal).FirstOrDefault();
        NightResult? worst = nights.OrderBy(n => n.Minutes).ThenBy(n => n.Day, StringComparer.Ordinal).FirstOrDefault();
        var summary = new SleepPeriodResult(
            nights.Count,
            Figures.Round(Average(nights.Select(n => (double?)n.Minutes)), 0),
            Figures.Round(Average(nights.Select(n => n.EfficiencyPercent))),
            Figures.Round(Average(nights.Select(n => (double?)n.DeepMinutes)), 0),
            Figures.Round(Average(nights.Select(n => (double?)n.LightMinutes)), 0),
            Figures.Round(Average(nights.Select(n => (double?)n.RemMinutes)), 0),
            Figures.Round(Average(nights.Select(n => (double?)n.AwakeMinutes)), 0),
            AverageClock(nights.Select(n => n.Bedtime)),
            AverageClock(nights.Select(n => n.WakeTime)),
            periodDebt.NightsBelowGoal,
            periodDebt.DebtMinutes,
            best?.Day,
            best?.Minutes,
            worst?.Day,
            worst?.Minutes);

        return McpJson.WriteFitted(nights, false, (fitted, cut) =>
            new SleepResult(start, end, goal, summary, new WeekDebtResult(weekStart, end, weekDebt.DebtMinutes, weekDebt.NightsWithData, weekDebt.NightsBelowGoal, Figures.Round(weekDebt.AverageMinutes, 0)), fitted.Count, cut, fitted));
    }

    /// <summary>Each metric over a period against the period before.</summary>
    [McpServerTool(Name = "health_summary", Title = "Tendências de saúde", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Cada métrica de saúde num período: média, mínimo e máximo (com o dia), dias com dado, o último valor e, para passos, minutos ativos e distância, o total. " +
        "Compara a média com o período anterior (o mesmo trecho do mês anterior quando se pede um month; senão, o mesmo número de dias logo antes).")]
    public async Task<string> Summary(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Um mês inteiro, yyyy-MM, no lugar de from/to.")] string? month = null,
        CancellationToken cancellationToken = default)
    {
        DayPeriod period = ToolInput.Period(from, to, month, _time);
        DayPeriod previous = period.Previous();
        IReadOnlyList<HealthDailyDocument> days = await _daily.GetRangeAsync(previous.From, period.To, cancellationToken).ConfigureAwait(false);
        List<HealthDailyDocument> current = days.Where(d => period.Contains(d.Day)).OrderBy(d => d.Day, StringComparer.Ordinal).ToList();
        List<HealthDailyDocument> before = days.Where(d => previous.Contains(d.Day)).ToList();

        var metrics = new List<MetricSummary>();
        foreach ((HealthMetric metric, string unit, bool summed, Func<HealthDailyDocument, double?> read) in Metrics)
        {
            List<(string Day, double Value)> values = current
                .Select(d => (d.Day, Value: read(d)))
                .Where(v => v.Value.HasValue)
                .Select(v => (v.Day, v.Value!.Value))
                .ToList();
            double? average = values.Count == 0 ? null : values.Average(v => v.Value);
            double? previousAverage = Average(before.Select(read));
            (string Day, double Value)? min = values.Count == 0 ? null : values.MinBy(v => v.Value);
            (string Day, double Value)? max = values.Count == 0 ? null : values.MaxBy(v => v.Value);
            metrics.Add(new MetricSummary(
                metric,
                unit,
                values.Count,
                Figures.Round(average, 2),
                min?.Value,
                min?.Day,
                max?.Value,
                max?.Day,
                summed && values.Count > 0 ? Math.Round(values.Sum(v => v.Value), 2) : null,
                values.Count > 0 ? values[^1].Value : null,
                values.Count > 0 ? values[^1].Day : null,
                Figures.Round(previousAverage, 2),
                Figures.Change(average, previousAverage)));
        }

        return McpJson.Write(new HealthSummaryResult(period.From, period.To, previous.From, previous.To, current.Count, metrics));
    }

    /// <summary>The data types in the archive.</summary>
    [McpServerTool(Name = "health_types", Title = "Tipos de dado de saúde", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Quais tipos de dado do Google Health existem no arquivo (por exemplo heart-rate, steps, sleep), separados por coleção: rollups (por dia), intraday (janelas de 5 minutos) e points (registros brutos).")]
    public async Task<string> Types(CancellationToken cancellationToken) =>
        McpJson.Write(await _archive.HealthTypesAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>Daily roll-ups of one type.</summary>
    [McpServerTool(Name = "health_rollups", Title = "Saúde: totais diários por tipo", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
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
        return McpJson.WriteFitted(items, false, (fitted, cut) => new TypedResult<RollupResult>(dataType, fitted.Count, cut, fitted));
    }

    /// <summary>5-minute windows of one type on one day.</summary>
    [McpServerTool(Name = "health_intraday", Title = "Saúde: janelas de 5 minutos", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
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
        return McpJson.WriteFitted(windows, false, (fitted, cut) => new TypedResult<WindowResult>(dataType, fitted.Count, cut, fitted) { Day = day });
    }

    /// <summary>Raw points of one type.</summary>
    [McpServerTool(Name = "health_points", Title = "Saúde: registros brutos", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Registros brutos de um tipo de dado, como a API do Google Health envia: sessões de sono com fases, exercícios, medições. Até 31 dias por chamada; " +
        "tipos densos (como frequência cardíaca) podem vir cortados (truncated): peça menos dias ou use health_intraday. Veja health_types → points.")]
    public async Task<string> Points(
        [Description("Tipo de dado, por exemplo sleep.")] string type,
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        CancellationToken cancellationToken = default)
    {
        string dataType = RequiredType(type);
        (string start, string end) = ToolInput.Range(from, to, _time, MaxPointDays);

        // Day by day, and only while the answer can still hold them: one day of a dense type can take megabytes once
        // decrypted, and the answer is cut at McpJson.MaxResultChars anyway.
        var items = new List<PointsDayResult>();
        long size = 0;
        bool truncated = false;
        await foreach (HealthPointsDocument day in _archive.HealthPointsAsync(dataType, start, end, MaxPointDays, cancellationToken).ConfigureAwait(false))
        {
            bool failed = false;
            string? json = _fields.Read(day.PointsCipher, HealthPointRepository.PointsContext, ref failed);
            size += json?.Length ?? 0;
            if (size > McpJson.MaxResultChars)
            {
                truncated = true;
                break;
            }

            items.Add(new PointsDayResult(day.Day, day.Count, McpJson.Parse(json), failed ? true : null));
        }

        return McpJson.WriteFitted(items, truncated, (fitted, cut) => new TypedResult<PointsDayResult>(dataType, fitted.Count, cut, fitted));
    }

    private static string RequiredType(string? type) =>
        ToolInput.Identifier(type, "type") ?? throw new McpException("Informe o parâmetro type (veja health_types).");

    private static double? Average(IEnumerable<double?> values)
    {
        double[] known = values.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return known.Length == 0 ? null : known.Average();
    }

    /// <summary>The local clock time of an instant, <c>HH:mm</c>.</summary>
    private string? LocalClock(DateTimeOffset? instant) =>
        instant is { } at ? TimeZoneInfo.ConvertTime(at, _time.LocalTimeZone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// The average of clock times, <c>HH:mm</c>, counted from noon so that times around midnight (23:30 and 00:30) average to
    /// midnight instead of noon.
    /// </summary>
    internal static string? AverageClock(IEnumerable<string?> clocks)
    {
        int[] fromNoon = clocks
            .Where(c => c is not null)
            .Select(c => TimeOnly.ParseExact(c!, "HH:mm", System.Globalization.CultureInfo.InvariantCulture))
            .Select(t => ((t.Hour * 60) + t.Minute - 720 + 1440) % 1440)
            .ToArray();
        if (fromNoon.Length == 0)
        {
            return null;
        }

        int minutes = ((int)Math.Round(fromNoon.Average()) + 720) % 1440;
        return new TimeOnly(minutes / 60, minutes % 60).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed record TypedResult<T>(string Type, int Count, bool Truncated, IReadOnlyList<T> Items)
    {
        public string? Day { get; init; }
    }

    private sealed record RollupResult(string Day, JsonNode? Values);

    private sealed record WindowResult(DateTimeOffset Start, DateTimeOffset End, JsonNode? Values);

    private sealed record PointsDayResult(string Day, int Count, JsonNode? Points, bool? DecryptError);

    private sealed record NightResult(
        string Day, int Minutes, string? Bedtime, string? WakeTime, int? InBedMinutes, int? DeepMinutes, int? LightMinutes, int? RemMinutes,
        int? AwakeMinutes, int? MinutesToFallAsleep, double? EfficiencyPercent, bool BelowGoal);

    private sealed record SleepPeriodResult(
        int Nights, double? AverageMinutes, double? AverageEfficiencyPercent, double? AverageDeepMinutes, double? AverageLightMinutes,
        double? AverageRemMinutes, double? AverageAwakeMinutes, string? AverageBedtime, string? AverageWakeTime, int NightsBelowGoal, int DebtMinutes,
        string? LongestNight, int? LongestMinutes, string? ShortestNight, int? ShortestMinutes);

    private sealed record WeekDebtResult(string From, string To, int DebtMinutes, int NightsWithData, int NightsBelowGoal, double? AverageMinutes);

    private sealed record SleepResult(
        string From, string To, int GoalMinutes, SleepPeriodResult Summary, WeekDebtResult LastSevenNights, int Count, bool Truncated,
        IReadOnlyList<NightResult> Nights);

    private sealed record MetricSummary(
        HealthMetric Metric, string Unit, int DaysWithData, double? Average, double? Min, string? MinDay, double? Max, string? MaxDay, double? Total,
        double? Latest, string? LatestDay, double? PreviousAverage, double? ChangePercent);

    private sealed record HealthSummaryResult(
        string From, string To, string PreviousFrom, string PreviousTo, int DaysWithRecords, IReadOnlyList<MetricSummary> Metrics);
}

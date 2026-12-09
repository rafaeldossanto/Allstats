using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Archive;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Allstats.Mcp.Tools;

/// <summary>
/// Strava: the athlete, activities and one activity in detail. Places are never returned: map polylines, start and end
/// coordinates and the position stream are removed.
/// </summary>
[McpServerToolType]
public sealed class StravaTools
{
    /// <summary>Points per stream in the downsampled series of <c>strava_activity</c>.</summary>
    public const int StreamSamples = 60;

    /// <summary>Most points per stream a caller may ask for; the result is still cut to fit the size limit.</summary>
    public const int MaxStreamSamples = 20_000;

    // Field names that carry a place, at any depth: these exact names, and any name with one of the parts (start_latlng,
    // summary_polyline, location_city, start_longitude…). Names that only end like one (resource_state) stay.
    private static readonly HashSet<string> LocationNames = new(StringComparer.OrdinalIgnoreCase) { "map", "city", "state", "country" };
    private static readonly string[] LocationParts = ["latlng", "latitude", "longitude", "polyline", "location"];

    /// <summary>Most activities <c>strava_totals</c> adds up in one call.</summary>
    public const int ScanLimit = 20_000;

    private readonly IHealthOverviewQuery _health;
    private readonly ArchiveReader _archive;
    private readonly FieldReader _fields;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public StravaTools(IHealthOverviewQuery health, ArchiveReader archive, FieldReader fields, TimeProvider time)
    {
        _health = health;
        _archive = archive;
        _fields = fields;
        _time = time;
    }

    /// <summary>The workouts block of the app's health page.</summary>
    [McpServerTool(Name = "strava_training", Title = "Resumo dos treinos", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Os treinos como na tela de saúde do Allstats: atividades recentes, as últimas 12 semanas (quantidade, distância, tempo, elevação e esforço), " +
        "a sequência de semanas com atividade e a semana atual dia a dia, os totais do ano por esporte, os recordes de corrida (1k a maratona) e os tênis e bikes com a quilometragem.")]
    public async Task<string> Training(CancellationToken cancellationToken)
    {
        HealthOverview overview = await _health.GetAsync(cancellationToken).ConfigureAwait(false);
        return overview.Training is { } training
            ? McpJson.Write(training)
            : McpJson.Write(new { found = false });
    }

    /// <summary>Activities added up by sport or time.</summary>
    [McpServerTool(Name = "strava_totals", Title = "Totais de treino", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Soma as atividades do Strava de um período agrupadas por grupo de esporte (run, ride, swim, walk, other), tipo de esporte, semana ou mês: quantidade, distância (km), " +
        "tempo em movimento (h), elevação (m), ritmo médio (min/km, corrida e caminhada), velocidade média (km/h), FC média ponderada pelo tempo, esforço relativo e calorias. " +
        "Compara com o período anterior (o mesmo trecho do mês anterior quando se pede um month; senão, o mesmo número de dias logo antes).")]
    public async Task<string> Totals(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Um mês inteiro, yyyy-MM, no lugar de from/to.")] string? month = null,
        [Description("sport (padrão), sport_type, week ou month.")] string? group_by = null,
        [Description("Só um grupo (run, ride, swim, walk, other) ou um tipo do Strava (Run, TrailRun, Ride...).")] string? sport = null,
        CancellationToken cancellationToken = default)
    {
        DayPeriod period = ToolInput.Period(from, to, month, _time);
        DayPeriod previous = period.Previous();
        string grouping = ToolInput.Choice(group_by, nameof(group_by), "sport", "sport", "sport_type", "week", "month");
        string? only = ToolInput.Identifier(sport, nameof(sport));

        Page<StravaActivityDocument> page = await _archive
            .StravaActivitiesAsync(previous.From, period.To, ScanLimit, cancellationToken).ConfigureAwait(false);
        List<StravaActivityDocument> selected = page.Items
            .Where(a => only is null
                || string.Equals(a.SportType, only, StringComparison.OrdinalIgnoreCase)
                || string.Equals(TrainingRules.Group(a.SportType), only, StringComparison.OrdinalIgnoreCase))
            .ToList();
        List<StravaActivityDocument> current = selected.Where(a => period.Contains(a.Day)).ToList();
        List<StravaActivityDocument> before = selected.Where(a => previous.Contains(a.Day)).ToList();

        IEnumerable<TrainingTotalResult> groups = current
            .GroupBy(a => grouping switch
            {
                "sport_type" => a.SportType,
                "week" => TrainingRules.WeekStart(a.Day),
                "month" => ToolInput.MonthKey(a.Day),
                _ => TrainingRules.Group(a.SportType),
            }, StringComparer.Ordinal)
            .Select(g => Total(g.Key, g.ToList()));
        List<TrainingTotalResult> ordered = grouping is "week" or "month"
            ? groups.OrderBy(g => g.Key, StringComparer.Ordinal).ToList()
            : groups.OrderByDescending(g => g.MovingHours).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();

        TrainingTotalResult all = Total("total", current);
        TrainingTotalResult previousAll = Total("total", before);
        return McpJson.WriteFitted(ordered, page.Truncated, (fitted, cut) => new TrainingTotalsResult(
            period.From, period.To, grouping, all, previous.From, previous.To, previousAll, fitted.Count, cut, fitted));
    }

    /// <summary>The athlete: profile, gear, totals and zones.</summary>
    [McpServerTool(Name = "strava_athlete", Title = "Atleta no Strava", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Perfil do atleta no Strava com tênis e bikes, totais (recentes, do ano e de sempre por esporte) e zonas de frequência cardíaca e potência.")]
    public async Task<string> Athlete(CancellationToken cancellationToken)
    {
        StravaAthleteDocument? athlete = await _archive.StravaAthleteAsync(cancellationToken).ConfigureAwait(false);
        if (athlete is null)
        {
            return McpJson.Write(new { found = false });
        }

        bool failed = false;
        JsonNode? profile = WithoutLocation(McpJson.Parse(_fields.Read(athlete.AthleteCipher, StravaAthleteRepository.AthleteContext, ref failed)));
        JsonNode? stats = WithoutLocation(McpJson.Parse(_fields.Read(athlete.StatsCipher, StravaAthleteRepository.StatsContext, ref failed)));
        JsonNode? zones = WithoutLocation(McpJson.Parse(_fields.Read(athlete.ZonesCipher, StravaAthleteRepository.ZonesContext, ref failed)));
        return McpJson.Write(new AthleteResult(true, athlete.UpdatedAt, profile, stats, zones, failed ? true : null));
    }

    /// <summary>Activities in a date range.</summary>
    [McpServerTool(Name = "strava_activities", Title = "Atividades do Strava", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Atividades do Strava (corrida, pedal…) com nome, distância, tempo, ritmo, elevação, frequência cardíaca, potência, calorias e esforço, da mais recente para a mais antiga.")]
    public async Task<string> Activities(
        [Description("Dia inicial, yyyy-MM-dd. Padrão: 30 dias antes de to.")] string? from = null,
        [Description("Dia final, yyyy-MM-dd. Padrão: hoje.")] string? to = null,
        [Description("Máximo de itens, de 1 a 1000. Padrão: 200.")] int? limit = null,
        CancellationToken cancellationToken = default)
    {
        (string start, string end) = ToolInput.Range(from, to, _time);
        Page<StravaActivityDocument> page = await _archive
            .StravaActivitiesAsync(start, end, ToolInput.Limit(limit), cancellationToken).ConfigureAwait(false);
        List<ActivityResult> items = page.Items.Select(ToResult).ToList();
        return McpJson.WriteList(items, page.Truncated);
    }

    /// <summary>One activity with its detail and a summary of its streams.</summary>
    [McpServerTool(Name = "strava_activity", Title = "Detalhe de uma atividade", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Uma atividade em detalhe: parciais, voltas, melhores esforços, dispositivo e cada série (frequência cardíaca, ritmo, altitude, cadência, potência…) com mínimo, média, máximo e os pontos ao longo da atividade. " +
        "Sem o detalhe ainda baixado, vem o resumo que o Strava manda na lista. Sem mapa nem coordenadas.")]
    public async Task<string> Activity(
        [Description("activity_id de strava_activities.")] long activity_id,
        [Description("Pontos por série, de 10 a 20000. Padrão: 60 (médias de trechos iguais). Um número maior que o de pontos gravados devolve a série inteira; se não couber, o número cai até caber (truncated).")] int? samples = null,
        CancellationToken cancellationToken = default)
    {
        int wanted = ToolInput.Number(samples, nameof(samples), StreamSamples, 10, MaxStreamSamples);
        if (activity_id <= 0)
        {
            throw new McpException("O parâmetro activity_id é inválido.");
        }

        StravaActivityDocument? activity = await _archive.StravaActivityAsync(activity_id, cancellationToken).ConfigureAwait(false);
        if (activity is null)
        {
            throw new McpException("Atividade não encontrada.");
        }

        bool failed = false;
        JsonNode? detail = WithoutLocation(McpJson.Parse(activity.DetailCipher is null
            ? _fields.Read(activity.SummaryCipher, StravaActivityRepository.SummaryContext, ref failed)
            : _fields.Read(activity.DetailCipher, StravaActivityRepository.DetailContext, ref failed)));
        if (detail is JsonObject detailObject)
        {
            detailObject.Remove("athlete");
        }

        JsonNode? rawStreams = null;
        StravaStreamsDocument? stored = await _archive.StravaStreamsAsync(activity_id, cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            rawStreams = McpJson.Parse(_fields.Read(stored.StreamsCipher, StravaStreamsRepository.StreamsContext, ref failed));
        }

        ActivityResult summary = ToResult(activity);
        bool? decryptError = failed || summary.DecryptError == true ? true : null;
        bool truncated = false;
        while (true)
        {
            List<StreamSummary>? streams = stored is null ? null : Summarize(rawStreams, wanted);
            string text = McpJson.Write(new ActivityDetailResult(summary, detail, streams, truncated ? true : null, decryptError));
            if (text.Length <= McpJson.MaxResultChars || wanted <= 10)
            {
                return text;
            }

            wanted = Math.Max(10, wanted / 2);
            truncated = true;
        }
    }

    private static TrainingTotalResult Total(string key, IReadOnlyList<StravaActivityDocument> activities)
    {
        double meters = activities.Sum(a => a.DistanceMeters ?? 0);
        int seconds = activities.Sum(a => a.MovingSeconds ?? 0);
        List<StravaActivityDocument> paced = activities
            .Where(a => TrainingRules.Group(a.SportType) is "run" or "walk" && a.DistanceMeters is > 0 && a.MovingSeconds is > 0)
            .ToList();
        double pacedMeters = paced.Sum(a => a.DistanceMeters!.Value);
        double? pace = pacedMeters > 0 ? Math.Round(paced.Sum(a => a.MovingSeconds!.Value) / 60.0 / (pacedMeters / 1000), 2) : null;
        List<StravaActivityDocument> withHeart = activities.Where(a => a.AverageHeartRate is > 0 && a.MovingSeconds is > 0).ToList();
        int heartSeconds = withHeart.Sum(a => a.MovingSeconds!.Value);
        double? heart = heartSeconds > 0 ? Math.Round(withHeart.Sum(a => a.AverageHeartRate!.Value * a.MovingSeconds!.Value) / heartSeconds, 1) : null;
        return new TrainingTotalResult(
            key,
            activities.Count,
            activities.Select(a => a.Day).Distinct(StringComparer.Ordinal).Count(),
            Math.Round(meters / 1000, 2),
            Math.Round(seconds / 3600.0, 2),
            Math.Round(activities.Sum(a => a.ElevationGainMeters ?? 0), 0),
            pace,
            seconds > 0 && meters > 0 ? Math.Round(meters / 1000 / (seconds / 3600.0), 2) : null,
            heart,
            Math.Round(activities.Sum(a => a.RelativeEffort ?? 0), 0),
            Math.Round(activities.Sum(a => a.Calories ?? 0), 0),
            activities.Sum(a => a.PrCount ?? 0));
    }

    private ActivityResult ToResult(StravaActivityDocument a)
    {
        bool failed = false;
        string? name = _fields.Read(a.NameCipher, StravaActivityRepository.NameContext, ref failed);
        return new ActivityResult(
            a.ActivityId, a.Day, a.Start, a.SportType, name, a.DistanceMeters, a.MovingSeconds, a.ElapsedSeconds, a.ElevationGainMeters,
            a.AverageSpeed, a.MaxSpeed, a.AverageHeartRate, a.MaxHeartRate, a.AverageCadence, a.AverageWatts, a.Kilojoules, a.Calories,
            a.RelativeEffort, a.Trainer, a.Commute, a.Manual, a.GearId, a.PrCount, a.AchievementCount, a.KudosCount, a.BestEfforts,
            a.HasDetail, a.HasStreams, failed ? true : null);
    }

    /// <summary>Whether a field name carries a place.</summary>
    internal static bool IsLocationKey(string key) =>
        LocationNames.Contains(key) || LocationParts.Any(part => key.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Removes every location field, at any depth.</summary>
    internal static JsonNode? WithoutLocation(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (string key in obj.Select(p => p.Key).Where(IsLocationKey).ToList())
                {
                    obj.Remove(key);
                }

                foreach (KeyValuePair<string, JsonNode?> property in obj.ToList())
                {
                    WithoutLocation(property.Value);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    WithoutLocation(item);
                }

                break;
        }

        return node;
    }

    /// <summary>
    /// Summarizes the numeric streams (Strava's object keyed by type, or its array form): min, mean, max and a downsampled series.
    /// The position stream is dropped.
    /// </summary>
    internal static List<StreamSummary> Summarize(JsonNode? streams, int samples = StreamSamples)
    {
        IEnumerable<(string Type, JsonArray? Data)> entries = streams switch
        {
            JsonObject obj => obj.Select(p => (p.Key, p.Value?["data"] as JsonArray)),
            JsonArray array => array.OfType<JsonObject>().Select(s => (s["type"]?.GetValue<string>() ?? "", s["data"] as JsonArray)),
            _ => [],
        };

        var result = new List<StreamSummary>();
        foreach ((string type, JsonArray? data) in entries)
        {
            if (data is null || IsLocationKey(type))
            {
                continue;
            }

            List<double> values = data.Select(Number).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (values.Count == 0)
            {
                continue;
            }

            result.Add(new StreamSummary(type, values.Count, values.Min(), Math.Round(values.Average(), 2), values.Max(), Downsample(values, samples)));
        }

        return result.OrderBy(s => s.Type, StringComparer.Ordinal).ToList();
    }

    private static double? Number(JsonNode? node) => node switch
    {
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => value.GetValue<double>(),
        JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False => value.GetValue<bool>() ? 1 : 0,
        _ => null,
    };

    private static IReadOnlyList<double> Downsample(List<double> values, int count)
    {
        if (values.Count <= count)
        {
            return values.Select(v => Math.Round(v, 2)).ToList();
        }

        var samples = new List<double>(count);
        double step = values.Count / (double)count;
        for (int i = 0; i < count; i++)
        {
            int from = (int)(i * step);
            int to = Math.Min(values.Count, (int)((i + 1) * step));
            samples.Add(Math.Round(values.Skip(from).Take(Math.Max(1, to - from)).Average(), 2));
        }

        return samples;
    }

    private sealed record TrainingTotalResult(
        string Key, int Activities, int ActiveDays, double DistanceKm, double MovingHours, double ElevationGainMeters, double? PaceMinPerKm,
        double? AverageSpeedKmh, double? AverageHeartRate, double RelativeEffort, double Calories, int PrCount);

    private sealed record TrainingTotalsResult(
        string From, string To, string GroupBy, TrainingTotalResult Total, string PreviousFrom, string PreviousTo, TrainingTotalResult Previous,
        int Count, bool Truncated, IReadOnlyList<TrainingTotalResult> Groups);

    private sealed record AthleteResult(bool Found, DateTimeOffset UpdatedAt, JsonNode? Profile, JsonNode? Stats, JsonNode? Zones, bool? DecryptError);

    private sealed record ActivityResult(
        long ActivityId, string Day, DateTimeOffset Start, string SportType, string? Name, double? DistanceMeters, int? MovingSeconds,
        int? ElapsedSeconds, double? ElevationGainMeters, double? AverageSpeed, double? MaxSpeed, double? AverageHeartRate, double? MaxHeartRate,
        double? AverageCadence, double? AverageWatts, double? Kilojoules, double? Calories, double? RelativeEffort, bool Trainer, bool Commute,
        bool Manual, string? GearId, int? PrCount, int? AchievementCount, int? KudosCount, List<StravaBestEffortDocument>? BestEfforts,
        bool HasDetail, bool HasStreams, bool? DecryptError);

    private sealed record ActivityDetailResult(ActivityResult Activity, JsonNode? Detail, IReadOnlyList<StreamSummary>? Streams, bool? Truncated, bool? DecryptError);

    /// <summary>The summary of one stream.</summary>
    internal sealed record StreamSummary(string Type, int Samples, double Min, double Mean, double Max, IReadOnlyList<double> Series);
}

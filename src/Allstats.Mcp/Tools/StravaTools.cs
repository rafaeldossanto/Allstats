using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    private static readonly HashSet<string> LocationKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "map", "polyline", "summary_polyline", "start_latlng", "end_latlng", "latlng", "start_latitude", "start_longitude",
    };

    private readonly ArchiveReader _archive;
    private readonly FieldReader _fields;
    private readonly TimeProvider _time;

    /// <summary>Creates the tools.</summary>
    public StravaTools(ArchiveReader archive, FieldReader fields, TimeProvider time)
    {
        _archive = archive;
        _fields = fields;
        _time = time;
    }

    /// <summary>The athlete: profile, gear, totals and zones.</summary>
    [McpServerTool(Name = "strava_athlete", Title = "Atleta no Strava", ReadOnly = true, Idempotent = true, OpenWorld = false)]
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
        JsonNode? stats = McpJson.Parse(_fields.Read(athlete.StatsCipher, StravaAthleteRepository.StatsContext, ref failed));
        JsonNode? zones = McpJson.Parse(_fields.Read(athlete.ZonesCipher, StravaAthleteRepository.ZonesContext, ref failed));
        return McpJson.Write(new AthleteResult(true, athlete.UpdatedAt, profile, stats, zones, failed ? true : null));
    }

    /// <summary>Activities in a date range.</summary>
    [McpServerTool(Name = "strava_activities", Title = "Atividades do Strava", ReadOnly = true, Idempotent = true, OpenWorld = false)]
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
        return McpJson.Write(ListResult<ActivityResult>.Of(items, page.Truncated));
    }

    /// <summary>One activity with its detail and a summary of its streams.</summary>
    [McpServerTool(Name = "strava_activity", Title = "Detalhe de uma atividade", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Uma atividade em detalhe: parciais, voltas, melhores esforços, dispositivo e um resumo de cada série (mínimo, média, máximo e 60 pontos ao longo da atividade). Sem mapa nem coordenadas.")]
    public async Task<string> Activity(
        [Description("activity_id de strava_activities.")] long activity_id,
        CancellationToken cancellationToken = default)
    {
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
        JsonNode? detail = WithoutLocation(McpJson.Parse(_fields.Read(activity.DetailCipher, StravaActivityRepository.DetailContext, ref failed)));
        if (detail is JsonObject detailObject)
        {
            detailObject.Remove("athlete");
        }

        List<StreamSummary>? streams = null;
        StravaStreamsDocument? stored = await _archive.StravaStreamsAsync(activity_id, cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            streams = Summarize(McpJson.Parse(_fields.Read(stored.StreamsCipher, StravaStreamsRepository.StreamsContext, ref failed)));
        }

        ActivityResult summary = ToResult(activity);
        return McpJson.Write(new ActivityDetailResult(summary, detail, streams, failed || summary.DecryptError == true ? true : null));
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

    /// <summary>Removes every location field, at any depth.</summary>
    internal static JsonNode? WithoutLocation(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (string key in obj.Select(p => p.Key).Where(LocationKeys.Contains).ToList())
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
    internal static List<StreamSummary> Summarize(JsonNode? streams)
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
            if (data is null || LocationKeys.Contains(type))
            {
                continue;
            }

            List<double> values = data.Select(Number).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (values.Count == 0)
            {
                continue;
            }

            result.Add(new StreamSummary(type, values.Count, values.Min(), Math.Round(values.Average(), 2), values.Max(), Downsample(values)));
        }

        return result.OrderBy(s => s.Type, StringComparer.Ordinal).ToList();
    }

    private static double? Number(JsonNode? node) => node switch
    {
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => value.GetValue<double>(),
        JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False => value.GetValue<bool>() ? 1 : 0,
        _ => null,
    };

    private static IReadOnlyList<double> Downsample(List<double> values)
    {
        if (values.Count <= StreamSamples)
        {
            return values.Select(v => Math.Round(v, 2)).ToList();
        }

        var samples = new List<double>(StreamSamples);
        double step = values.Count / (double)StreamSamples;
        for (int i = 0; i < StreamSamples; i++)
        {
            int from = (int)(i * step);
            int to = Math.Min(values.Count, (int)((i + 1) * step));
            samples.Add(Math.Round(values.Skip(from).Take(Math.Max(1, to - from)).Average(), 2));
        }

        return samples;
    }

    private sealed record AthleteResult(bool Found, DateTimeOffset UpdatedAt, JsonNode? Profile, JsonNode? Stats, JsonNode? Zones, bool? DecryptError);

    private sealed record ActivityResult(
        long ActivityId, string Day, DateTimeOffset Start, string SportType, string? Name, double? DistanceMeters, int? MovingSeconds,
        int? ElapsedSeconds, double? ElevationGainMeters, double? AverageSpeed, double? MaxSpeed, double? AverageHeartRate, double? MaxHeartRate,
        double? AverageCadence, double? AverageWatts, double? Kilojoules, double? Calories, double? RelativeEffort, bool Trainer, bool Commute,
        bool Manual, string? GearId, int? PrCount, int? AchievementCount, int? KudosCount, List<StravaBestEffortDocument>? BestEfforts,
        bool HasDetail, bool HasStreams, bool? DecryptError);

    private sealed record ActivityDetailResult(ActivityResult Activity, JsonNode? Detail, IReadOnlyList<StreamSummary>? Streams, bool? DecryptError);

    /// <summary>The summary of one stream.</summary>
    internal sealed record StreamSummary(string Type, int Samples, double Min, double Mean, double Max, IReadOnlyList<double> Series);
}

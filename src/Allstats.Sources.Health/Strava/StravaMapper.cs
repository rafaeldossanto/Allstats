using System.Globalization;
using System.Text.Json;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Sources.Health.Strava;

/// <summary>Turns Strava's JSON into what the repositories store. Pure; never logs.</summary>
internal static class StravaMapper
{
    /// <summary>
    /// An activity of the list endpoint (a <c>SummaryActivity</c>). The day is the date part of <c>start_date_local</c> (Strava's
    /// local time of the activity, written with a <c>Z</c> that does not mean UTC). <c>null</c> when the id or the start is missing.
    /// </summary>
    public static StravaActivityData? Summary(JsonElement activity)
    {
        if (activity.ValueKind != JsonValueKind.Object || Long(activity, "id") is not { } id || Text(activity, "start_date") is not { } startText
            || !DateTimeOffset.TryParse(startText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset start))
        {
            return null;
        }

        string? local = Text(activity, "start_date_local");
        string day = local is { Length: >= 10 } && DateOnly.TryParseExact(local[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? local[..10]
            : start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string sport = Text(activity, "sport_type") ?? Text(activity, "type") ?? "Workout";

        return new StravaActivityData(id, day, start, sport, Text(activity, "name"), activity.GetRawText())
        {
            DistanceMeters = Number(activity, "distance"),
            MovingSeconds = Int(activity, "moving_time"),
            ElapsedSeconds = Int(activity, "elapsed_time"),
            ElevationGainMeters = Number(activity, "total_elevation_gain"),
            AverageSpeed = Number(activity, "average_speed"),
            MaxSpeed = Number(activity, "max_speed"),
            AverageHeartRate = Number(activity, "average_heartrate"),
            MaxHeartRate = Number(activity, "max_heartrate"),
            AverageCadence = Number(activity, "average_cadence"),
            AverageWatts = Number(activity, "average_watts"),
            Kilojoules = Number(activity, "kilojoules"),
            RelativeEffort = Number(activity, "suffer_score"),
            Trainer = Bool(activity, "trainer"),
            Commute = Bool(activity, "commute"),
            Manual = Bool(activity, "manual"),
            GearId = Text(activity, "gear_id"),
            PrCount = Int(activity, "pr_count"),
            AchievementCount = Int(activity, "achievement_count"),
            KudosCount = Int(activity, "kudos_count"),
        };
    }

    /// <summary>The detail of an activity (a <c>DetailedActivity</c>): calories and the best efforts, plus the whole JSON.</summary>
    public static StravaActivityDetailData Detail(long activityId, JsonElement detail)
    {
        var efforts = new List<StravaBestEffortDocument>();
        if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("best_efforts", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement effort in list.EnumerateArray())
            {
                if (Text(effort, "name") is { } name && Int(effort, "elapsed_time") is { } elapsed && elapsed > 0)
                {
                    efforts.Add(new StravaBestEffortDocument { Name = name, DistanceMeters = Number(effort, "distance") ?? 0, ElapsedSeconds = elapsed });
                }
            }
        }

        return new StravaActivityDetailData(
            activityId,
            detail.ValueKind == JsonValueKind.Object ? detail.GetRawText() : "{}",
            detail.ValueKind == JsonValueKind.Object ? Number(detail, "calories") : null,
            efforts);
    }

    /// <summary>The streams keyed by type (<c>{"heartrate":{"data":[…],…},…}</c>), or <c>null</c> when there are none.</summary>
    public static StravaStreamsData? Streams(long activityId, JsonElement streams)
    {
        if (streams.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var types = new List<string>();
        int count = 0;
        foreach (JsonProperty stream in streams.EnumerateObject())
        {
            types.Add(stream.Name);
            if (stream.Value.ValueKind == JsonValueKind.Object && stream.Value.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
            {
                count = Math.Max(count, data.GetArrayLength());
            }
        }

        return types.Count == 0 ? null : new StravaStreamsData(activityId, types, count, streams.GetRawText());
    }

    /// <summary>The athlete's id, from the profile.</summary>
    public static long? AthleteId(JsonElement athlete) => athlete.ValueKind == JsonValueKind.Object ? Long(athlete, "id") : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) ? number : null;

    private static int? Int(JsonElement element, string name) =>
        Number(element, name) is { } number ? (int)Math.Round(number) : null;

    private static long? Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
}

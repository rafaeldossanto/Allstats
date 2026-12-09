using System.Globalization;
using System.Text.Json;

namespace Allstats.Core.Overview;

/// <summary>
/// Reads the Google Health <c>exercise</c> points (kept whole in <c>health_points</c>) as workouts, so the Saúde page can show
/// the sessions Strava does not have (<see cref="TrainingRules.Merge"/>). The interval (<c>startTime</c>, <c>endTime</c>) has the
/// same shape as the sleep interval; the other field names (<c>exerciseType</c>, <c>displayName</c>, <c>activeDuration</c>,
/// <c>metricsSummary</c>) are read tolerantly: a field that is missing or named otherwise is left empty, and a point without a
/// start is skipped. Never log a point or a field of one.
/// </summary>
public static class GoogleWorkouts
{
    /// <summary>The data type of the sessions in <c>health_points</c>.</summary>
    public const string DataType = "exercise";

    /// <summary>The workouts of one stored day, in the order stored; points that cannot be read are skipped.</summary>
    /// <param name="day">The local day the points were stored under (the civil start day).</param>
    /// <param name="points">Each point's JSON object, as the API sent it.</param>
    public static IReadOnlyList<TrainingActivity> Read(string day, IEnumerable<string> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var result = new List<TrainingActivity>();
        foreach (string point in points)
        {
            if (Parse(day, point) is { } workout)
            {
                result.Add(workout);
            }
        }

        return result;
    }

    /// <summary>One point as a workout (<see cref="TrainingSource.Google"/>, id 0), or <c>null</c> when it has no readable start.</summary>
    public static TrainingActivity? Parse(string day, string pointJson)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(pointJson);
            JsonElement root = document.RootElement;
            JsonElement exercise = Child(root, "exercise") ?? root;
            if (Child(exercise, "interval") is not { } interval || Instant(interval, "startTime") is not { } start)
            {
                return null;
            }

            DateTimeOffset? end = Instant(interval, "endTime");
            int? elapsed = end > start ? (int)Math.Round((end.Value - start).TotalSeconds) : null;
            int? active = Seconds(exercise, "activeDuration");
            int? moving = active is > 0 ? active : elapsed;

            JsonElement summary = Child(exercise, "metricsSummary") ?? exercise;
            double? distance = Number(summary, "distanceMillimeters") / 1000 ?? Number(summary, "distanceMeters");
            double? elevation = Number(summary, "elevationGainMillimeters") / 1000 ?? Number(summary, "elevationGainMeters");
            string? name = Text(exercise, "displayName");

            return new TrainingActivity(0, day, start, SportType(Text(exercise, "exerciseType")), string.IsNullOrWhiteSpace(name) ? null : name)
            {
                Source = TrainingSource.Google,
                ElapsedSeconds = elapsed ?? moving,
                MovingSeconds = moving,
                DistanceMeters = distance is > 0 ? distance : null,
                ElevationGainMeters = elevation is > 0 ? elevation : null,
                AverageSpeed = distance is > 0 && moving is > 0 ? distance / moving : null,
                AverageHeartRate = Number(summary, "averageHeartRateBeatsPerMinute") ?? Number(summary, "heartRateBeatsPerMinuteAvg"),
                MaxHeartRate = Number(summary, "maxHeartRateBeatsPerMinute") ?? Number(summary, "heartRateBeatsPerMinuteMax"),
                Calories = Number(summary, "caloriesKcal") ?? Number(summary, "calories"),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The Strava sport type closest to a Google exercise type (<c>RUNNING</c>, <c>WALKING</c>…), so the screen names, groups and
    /// draws it like a Strava activity; anything unknown is a <c>Workout</c>.
    /// </summary>
    public static string SportType(string? exerciseType)
    {
        string type = (exerciseType ?? string.Empty).ToUpperInvariant();
        bool Has(string part) => type.Contains(part, StringComparison.Ordinal);
        return type switch
        {
            _ when Has("TREADMILL") => "VirtualRun",
            _ when Has("TRAIL") && Has("RUN") => "TrailRun",
            _ when Has("RUN") => "Run",
            _ when Has("HIK") => "Hike",
            _ when Has("WALK") => "Walk",
            _ when Has("MOUNTAIN") && Has("BIK") => "MountainBikeRide",
            _ when (Has("STATIONARY") || Has("SPINNING") || Has("INDOOR")) && (Has("BIK") || Has("CYCL")) => "VirtualRide",
            _ when Has("BIK") || Has("CYCL") => "Ride",
            _ when Has("SWIM") => "Swim",
            _ when Has("WEIGHT") || Has("STRENGTH") => "WeightTraining",
            _ when Has("HIIT") || Has("INTERVAL") => "HighIntensityIntervalTraining",
            _ when Has("CROSSFIT") => "Crossfit",
            _ when Has("YOGA") => "Yoga",
            _ when Has("PILATES") => "Pilates",
            _ when Has("ELLIPTICAL") => "Elliptical",
            _ when Has("STAIR") => "StairStepper",
            _ when Has("ROW") => "Rowing",
            _ when Has("SOCCER") || Has("FOOTBALL") => "Soccer",
            _ when Has("PADEL") => "Padel",
            _ when Has("TENNIS") => "Tennis",
            _ when Has("SURF") => "Surfing",
            _ => "Workout",
        };
    }

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement child) && child.ValueKind == JsonValueKind.Object
            ? child
            : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? Instant(JsonElement parent, string name) =>
        Text(parent, name) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset instant)
            ? instant
            : null;

    /// <summary>A protobuf duration as text (<c>"1830s"</c>, <c>"1830.5s"</c>), in whole seconds.</summary>
    private static int? Seconds(JsonElement parent, string name) =>
        Text(parent, name) is { Length: > 1 } text && text.EndsWith('s')
        && double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
        && seconds >= 0 && seconds < int.MaxValue
            ? (int)Math.Round(seconds)
            : null;

    /// <summary>A number, or a number sent as text (the API sends <c>int64</c> fields as text).</summary>
    private static double? Number(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out double number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => null,
        };
    }
}

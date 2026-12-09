using System.Text.Json.Nodes;

namespace Allstats.Mcp.Tools;

/// <summary>
/// An allowlist of JSON fields. <see cref="Apply"/> builds a new node from the fields named here only: a field missing from
/// the shape, or holding the wrong kind of value, is left out, so a field Strava adds later never reaches an answer.
/// </summary>
internal sealed class JsonShape
{
    // null: a plain value (text, number, true/false); a shape: an object, or a list of objects, of that shape.
    private readonly Dictionary<string, JsonShape?> _fields = new(StringComparer.Ordinal);

    private JsonShape()
    {
    }

    /// <summary>A shape that keeps these fields when they hold a plain value.</summary>
    public static JsonShape Values(params string[] names)
    {
        var shape = new JsonShape();
        foreach (string name in names)
        {
            shape._fields[name] = null;
        }

        return shape;
    }

    /// <summary>A copy that also keeps <paramref name="name"/> when it holds an object, or a list of objects, of <paramref name="shape"/>.</summary>
    public JsonShape With(string name, JsonShape shape)
    {
        var copy = new JsonShape();
        foreach (KeyValuePair<string, JsonShape?> field in _fields)
        {
            copy._fields[field.Key] = field.Value;
        }

        copy._fields[name] = shape;
        return copy;
    }

    /// <summary>The node with only the fields of the shape; <c>null</c> for anything but an object or a list of objects.</summary>
    public JsonNode? Apply(JsonNode? node) => node switch
    {
        JsonObject obj => ApplyObject(obj),
        JsonArray array => new JsonArray(array.OfType<JsonObject>().Select(item => (JsonNode?)ApplyObject(item)).ToArray()),
        _ => null,
    };

    private JsonObject ApplyObject(JsonObject source)
    {
        var result = new JsonObject();
        foreach ((string key, JsonNode? value) in source)
        {
            if (!_fields.TryGetValue(key, out JsonShape? shape))
            {
                continue;
            }

            if (shape is null)
            {
                if (value is null or JsonValue)
                {
                    result[key] = value?.DeepClone();
                }
            }
            else if (value is JsonObject or JsonArray)
            {
                result[key] = shape.Apply(value);
            }
        }

        return result;
    }
}

/// <summary>
/// What the Strava answers may carry, field by field (the names of Strava's API). Nothing that places the athlete passes:
/// no map, polyline, coordinates, city, state, country, time zone, segment name or id, club, photo, description or bio.
/// </summary>
internal static class StravaFields
{
    private static readonly JsonShape Gear = JsonShape.Values(
        "id", "name", "nickname", "primary", "retired", "distance", "converted_distance", "brand_name", "model_name", "frame_type", "weight");

    private static readonly JsonShape Totals = JsonShape.Values("count", "distance", "moving_time", "elapsed_time", "elevation_gain", "achievement_count");

    private static readonly JsonShape Zone = JsonShape.Values("min", "max");

    private static readonly JsonShape Lap = JsonShape.Values(
        "name", "lap_index", "split", "start_date", "start_date_local", "start_index", "end_index", "distance", "moving_time", "elapsed_time",
        "total_elevation_gain", "average_speed", "max_speed", "average_cadence", "average_watts", "device_watts", "average_heartrate",
        "max_heartrate", "pace_zone");

    private static readonly JsonShape Split = JsonShape.Values(
        "split", "distance", "moving_time", "elapsed_time", "elevation_difference", "average_speed", "average_grade_adjusted_speed",
        "average_heartrate", "pace_zone");

    // Best efforts are named by distance ("1k", "5k"); a segment effort is named after its segment, so it keeps only numbers.
    private static readonly JsonShape BestEffort = JsonShape.Values(
        "name", "distance", "moving_time", "elapsed_time", "start_date", "start_date_local", "start_index", "end_index", "pr_rank");

    private static readonly JsonShape SegmentEffort = JsonShape.Values(
            "distance", "moving_time", "elapsed_time", "start_date", "start_date_local", "start_index", "end_index", "average_cadence",
            "average_watts", "device_watts", "average_heartrate", "max_heartrate", "pr_rank", "kom_rank", "hidden")
        .With("segment", JsonShape.Values("activity_type", "distance", "average_grade", "maximum_grade", "climb_category"));

    /// <summary>The athlete's profile, with shoes and bikes.</summary>
    public static readonly JsonShape Profile = JsonShape.Values(
            "firstname", "sex", "premium", "summit", "created_at", "updated_at", "weight", "ftp", "measurement_preference", "date_preference",
            "athlete_type", "follower_count", "friend_count")
        .With("shoes", Gear)
        .With("bikes", Gear);

    /// <summary>The athlete's totals: biggest ride and climb, and recent, year and all-time totals per sport.</summary>
    public static readonly JsonShape Stats = new[] { "recent", "ytd", "all" }
        .SelectMany(period => new[] { "ride", "run", "swim" }.Select(sport => $"{period}_{sport}_totals"))
        .Aggregate(JsonShape.Values("biggest_ride_distance", "biggest_climb_elevation_gain"), (shape, name) => shape.With(name, Totals));

    /// <summary>The heart-rate and power zones.</summary>
    public static readonly JsonShape Zones = JsonShape.Values()
        .With("heart_rate", JsonShape.Values("custom_zones").With("zones", Zone))
        .With("power", JsonShape.Values().With("zones", Zone));

    /// <summary>One activity, from its detail or, before the detail is read, from its summary.</summary>
    public static readonly JsonShape Activity = JsonShape.Values(
            "id", "name", "sport_type", "type", "workout_type", "start_date", "start_date_local", "distance", "moving_time", "elapsed_time",
            "total_elevation_gain", "elev_high", "elev_low", "average_speed", "max_speed", "average_cadence", "average_temp", "average_watts",
            "max_watts", "weighted_average_watts", "kilojoules", "device_watts", "has_heartrate", "average_heartrate", "max_heartrate",
            "calories", "suffer_score", "perceived_exertion", "achievement_count", "kudos_count", "comment_count", "athlete_count",
            "photo_count", "total_photo_count", "pr_count", "trainer", "commute", "manual", "private", "flagged", "visibility", "gear_id",
            "device_name")
        .With("gear", Gear)
        .With("laps", Lap)
        .With("splits_metric", Split)
        .With("splits_standard", Split)
        .With("best_efforts", BestEffort)
        .With("segment_efforts", SegmentEffort);

    /// <summary>The streams summarized by <c>strava_activity</c>: never <c>latlng</c>.</summary>
    public static readonly IReadOnlySet<string> Streams = new HashSet<string>(StringComparer.Ordinal)
    {
        "time", "distance", "altitude", "velocity_smooth", "heartrate", "cadence", "watts", "temp", "moving", "grade_smooth",
    };
}

using System.Globalization;
using System.Text.Json;
using Allstats.Core.Collection;

namespace Allstats.Sources.Health.Api;

/// <summary>
/// Turns the API's JSON points into one number per local day, per metric. Values arrive as numbers or as strings
/// (<c>int64</c> fields are strings in this API), so both are read. A point with the wrong shape is skipped, never quoted.
/// </summary>
internal static class HealthMapper
{
    /// <summary>The API's data type ids (path form) for each metric, as in Google's data-types list.</summary>
    public static class DataTypes
    {
        public const string Steps = "steps";
        public const string Distance = "distance";
        public const string ActiveZoneMinutes = "active-zone-minutes";
        public const string Weight = "weight";
        public const string RestingHeartRate = "daily-resting-heart-rate";
        public const string HeartRateVariability = "daily-heart-rate-variability";
        public const string OxygenSaturation = "daily-oxygen-saturation";
        public const string Sleep = "sleep";
    }

    /// <summary>Steps per day: <c>steps.countSum</c>.</summary>
    public static Dictionary<string, double> Steps(IEnumerable<JsonElement> rollups) =>
        Rollup(rollups, "steps", value => Number(value, "countSum"));

    /// <summary>Distance per day in kilometres: <c>distance.millimetersSum</c> / 1,000,000.</summary>
    public static Dictionary<string, double> DistanceKm(IEnumerable<JsonElement> rollups) =>
        Rollup(rollups, "distance", value => Number(value, "millimetersSum") is { } mm ? Math.Round(mm / 1_000_000d, 3) : null);

    /// <summary>Active zone minutes per day: the sum of the cardio, peak and fat-burn fields that are present.</summary>
    public static Dictionary<string, double> ActiveZoneMinutes(IEnumerable<JsonElement> rollups) =>
        Rollup(rollups, "activeZoneMinutes", value =>
        {
            double? cardio = Number(value, "sumInCardioHeartZone");
            double? peak = Number(value, "sumInPeakHeartZone");
            double? fatBurn = Number(value, "sumInFatBurnHeartZone");
            return cardio is null && peak is null && fatBurn is null ? null : (cardio ?? 0) + (peak ?? 0) + (fatBurn ?? 0);
        });

    /// <summary>Weight per day in kilograms: <c>weight.weightGramsAvg</c> / 1000.</summary>
    public static Dictionary<string, double> WeightKg(IEnumerable<JsonElement> rollups) =>
        Rollup(rollups, "weight", value => Number(value, "weightGramsAvg") is { } grams ? Math.Round(grams / 1000d, 2) : null);

    /// <summary>Resting heart rate per day: <c>dailyRestingHeartRate.beatsPerMinute</c>.</summary>
    public static Dictionary<string, double> RestingHeartRate(IEnumerable<JsonElement> points) =>
        Daily(points, "dailyRestingHeartRate", value => Number(value, "beatsPerMinute"));

    /// <summary>Heart rate variability per day in milliseconds: <c>dailyHeartRateVariability.averageHeartRateVariabilityMilliseconds</c>.</summary>
    public static Dictionary<string, double> HeartRateVariability(IEnumerable<JsonElement> points) =>
        Daily(points, "dailyHeartRateVariability", value => Number(value, "averageHeartRateVariabilityMilliseconds"));

    /// <summary>Blood oxygen per day in percent: <c>dailyOxygenSaturation.averagePercentage</c>.</summary>
    public static Dictionary<string, double> Spo2(IEnumerable<JsonElement> points) =>
        Daily(points, "dailyOxygenSaturation", value => Number(value, "averagePercentage"));

    /// <summary>
    /// Minutes asleep per day: <c>sleep.summary.minutesAsleep</c> summed over the sleep records, each attributed to the
    /// local day it ended on (the morning you woke up), using the record's own UTC offset.
    /// </summary>
    public static Dictionary<string, double> SleepMinutes(IEnumerable<JsonElement> points, TimeProvider time)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (JsonElement point in points)
        {
            if (!Child(point, "sleep", out JsonElement sleep)
                || !Child(sleep, "summary", out JsonElement summary)
                || Number(summary, "minutesAsleep") is not { } minutes
                || !Child(sleep, "interval", out JsonElement interval)
                || !TryEndDay(interval, time, out string day))
            {
                continue;
            }

            result[day] = result.GetValueOrDefault(day) + minutes;
        }

        return result;
    }

    /// <summary>The details of the main sleep of a day, as the screen shows them.</summary>
    public sealed record SleepDetail(
        DateTimeOffset? Start,
        DateTimeOffset? End,
        int? InBedMinutes,
        int? DeepMinutes,
        int? LightMinutes,
        int? RemMinutes,
        int? AwakeMinutes,
        int? MinutesToFallAsleep);

    /// <summary>
    /// The main sleep of each day (the day it ended, as in <see cref="SleepMinutes"/>): the record marked <c>metadata.mainSleep</c>,
    /// or the longest one. Stage minutes come from <c>summary.stagesSummary</c>; without it, from the <c>stages</c> intervals.
    /// </summary>
    public static Dictionary<string, SleepDetail> MainSleep(IEnumerable<JsonElement> points, TimeProvider time)
    {
        var best = new Dictionary<string, (bool Main, double Asleep, JsonElement Sleep)>(StringComparer.Ordinal);
        foreach (JsonElement point in points)
        {
            if (!Child(point, "sleep", out JsonElement sleep)
                || !Child(sleep, "interval", out JsonElement interval)
                || !TryEndDay(interval, time, out string day))
            {
                continue;
            }

            bool main = Child(sleep, "metadata", out JsonElement metadata)
                && metadata.TryGetProperty("mainSleep", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
            double asleep = Child(sleep, "summary", out JsonElement summary) ? Number(summary, "minutesAsleep") ?? 0 : 0;
            if (!best.TryGetValue(day, out var current) || (main && !current.Main) || (main == current.Main && asleep > current.Asleep))
            {
                best[day] = (main, asleep, sleep);
            }
        }

        return best.ToDictionary(b => b.Key, b => Detail(b.Value.Sleep), StringComparer.Ordinal);
    }

    private static SleepDetail Detail(JsonElement sleep)
    {
        Child(sleep, "interval", out JsonElement interval);
        Child(sleep, "summary", out JsonElement summary);
        var stages = new Dictionary<string, double>(StringComparer.Ordinal);
        if (summary.ValueKind == JsonValueKind.Object
            && summary.TryGetProperty("stagesSummary", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stage in list.EnumerateArray())
            {
                if (stage.ValueKind == JsonValueKind.Object && stage.TryGetProperty("type", out JsonElement type)
                    && type.ValueKind == JsonValueKind.String && Number(stage, "minutes") is { } minutes)
                {
                    stages[type.GetString()!] = stages.GetValueOrDefault(type.GetString()!) + minutes;
                }
            }
        }
        else if (sleep.TryGetProperty("stages", out JsonElement intervals) && intervals.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stage in intervals.EnumerateArray())
            {
                if (stage.ValueKind == JsonValueKind.Object && stage.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
                    && TryInstant(stage, "startTime", out DateTimeOffset from) && TryInstant(stage, "endTime", out DateTimeOffset to) && to > from)
                {
                    stages[type.GetString()!] = stages.GetValueOrDefault(type.GetString()!) + (to - from).TotalMinutes;
                }
            }
        }

        int? Stage(string type) => stages.TryGetValue(type, out double minutes) ? (int)Math.Round(minutes) : null;
        int? Whole(string name) => Number(summary, name) is { } value ? (int)Math.Round(value) : null;
        return new SleepDetail(
            TryInstant(interval, "startTime", out DateTimeOffset start) ? start.ToUniversalTime() : null,
            TryInstant(interval, "endTime", out DateTimeOffset end) ? end.ToUniversalTime() : null,
            Whole("minutesInSleepPeriod"),
            Stage("DEEP"),
            Stage("LIGHT"),
            Stage("REM"),
            Stage("AWAKE") ?? Whole("minutesAwake"),
            Whole("minutesToFallAsleep"));
    }

    /// <summary>The properties of a point or a roll-up that are not its value.</summary>
    private static readonly HashSet<string> NotValues = new(StringComparer.Ordinal)
    {
        "name", "dataPointName", "dataSource", "civilStartTime", "civilEndTime", "startTime", "endTime",
    };

    /// <summary>The value object of a point or a roll-up: its one object property that is not time or identity (for example <c>heartRate</c>).</summary>
    public static bool TryValue(JsonElement point, out JsonElement value)
    {
        value = default;
        if (point.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (JsonProperty property in point.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object && !NotValues.Contains(property.Name))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    /// <summary>The local civil day of a daily roll-up (<c>civilStartTime.date</c>).</summary>
    public static bool TryRollupDay(JsonElement rollup, out string day)
    {
        day = "";
        return Child(rollup, "civilStartTime", out JsonElement start) && Child(start, "date", out JsonElement date) && TryDate(date, out day);
    }

    /// <summary>The physical start and end of a windowed roll-up (<c>startTime</c>, <c>endTime</c>).</summary>
    public static bool TryWindow(JsonElement rollup, out DateTimeOffset start, out DateTimeOffset end)
    {
        start = default;
        end = default;
        return TryInstant(rollup, "startTime", out start) && TryInstant(rollup, "endTime", out end);
    }

    /// <summary>
    /// The local civil day of a point: the same civil field the type's filter uses (the start of an interval, the time of a sample,
    /// the date of a daily summary, the end of a sleep session), or, without it, the physical time with the point's own UTC offset.
    /// </summary>
    public static bool TryPointDay(JsonElement point, HealthRecordKind kind, TimeProvider time, out string day)
    {
        day = "";
        if (!TryValue(point, out JsonElement value))
        {
            return false;
        }

        switch (kind)
        {
            case HealthRecordKind.Daily:
                return Child(value, "date", out JsonElement date) && TryDate(date, out day);
            case HealthRecordKind.Sample:
                return Child(value, "sampleTime", out JsonElement sample)
                    && (CivilDay(sample, "civilTime", out day) || TryLocalDay(sample, "physicalTime", "utcOffset", time, out day));
            case HealthRecordKind.Sleep:
                return Child(value, "interval", out JsonElement sleep)
                    && (CivilDay(sleep, "civilEndTime", out day) || TryLocalDay(sleep, "endTime", "endUtcOffset", time, out day));
            default:
                return Child(value, "interval", out JsonElement interval)
                    && (CivilDay(interval, "civilStartTime", out day) || TryLocalDay(interval, "startTime", "startUtcOffset", time, out day));
        }
    }

    private static bool CivilDay(JsonElement parent, string name, out string day)
    {
        day = "";
        return Child(parent, name, out JsonElement civil) && Child(civil, "date", out JsonElement date) && TryDate(date, out day);
    }

    private static bool TryInstant(JsonElement parent, string name, out DateTimeOffset instant)
    {
        instant = default;
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out JsonElement text) && text.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(text.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out instant);
    }

    /// <summary>The local day of <paramref name="instantName"/> shifted by <paramref name="offsetName"/> (<c>"-10800s"</c>), or by the PC's zone without it.</summary>
    private static bool TryLocalDay(JsonElement parent, string instantName, string offsetName, TimeProvider time, out string day)
    {
        day = "";
        if (!TryInstant(parent, instantName, out DateTimeOffset instant))
        {
            return false;
        }

        if (parent.TryGetProperty(offsetName, out JsonElement offset) && offset.ValueKind == JsonValueKind.String
            && offset.GetString() is { } text && text.EndsWith('s')
            && double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            day = DayKey.ToText(DateOnly.FromDateTime(instant.UtcDateTime.AddSeconds(seconds)));
            return true;
        }

        day = DayKey.Of(instant, time);
        return true;
    }

    private static Dictionary<string, double> Rollup(IEnumerable<JsonElement> rollups, string property, Func<JsonElement, double?> read)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (JsonElement point in rollups)
        {
            if (Child(point, "civilStartTime", out JsonElement start)
                && Child(start, "date", out JsonElement date)
                && TryDate(date, out string day)
                && Child(point, property, out JsonElement value)
                && read(value) is { } number)
            {
                result[day] = number;
            }
        }

        return result;
    }

    private static Dictionary<string, double> Daily(IEnumerable<JsonElement> points, string property, Func<JsonElement, double?> read)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (JsonElement point in points)
        {
            if (Child(point, property, out JsonElement value)
                && Child(value, "date", out JsonElement date)
                && TryDate(date, out string day)
                && read(value) is { } number)
            {
                result[day] = number;
            }
        }

        return result;
    }

    private static bool Child(JsonElement parent, string name, out JsonElement child)
    {
        child = default;
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out child)
            && child.ValueKind == JsonValueKind.Object;
    }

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

    /// <summary>Reads a civil date: <c>{ "year", "month", "day" }</c>, or text <c>yyyy-MM-dd</c>.</summary>
    private static bool TryDate(JsonElement date, out string day)
    {
        day = "";
        if (Number(date, "year") is { } year && Number(date, "month") is { } month && Number(date, "day") is { } dayOfMonth)
        {
            try
            {
                day = DayKey.ToText(new DateOnly((int)year, (int)month, (int)dayOfMonth));
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryEndDay(JsonElement interval, TimeProvider time, out string day) =>
        TryLocalDay(interval, "endTime", "endUtcOffset", time, out day);
}

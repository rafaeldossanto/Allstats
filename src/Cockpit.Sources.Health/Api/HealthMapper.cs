using System.Globalization;
using System.Text.Json;
using Cockpit.Core.Collection;

namespace Cockpit.Sources.Health.Api;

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

    private static bool TryEndDay(JsonElement interval, TimeProvider time, out string day)
    {
        day = "";
        if (!interval.TryGetProperty("endTime", out JsonElement end) || end.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(end.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset instant))
        {
            return false;
        }

        // The record carries the UTC offset of where it was recorded ("-14400s"); without it, use the PC's zone.
        if (interval.TryGetProperty("endUtcOffset", out JsonElement offset) && offset.ValueKind == JsonValueKind.String
            && offset.GetString() is { } text && text.EndsWith('s')
            && double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            day = DayKey.ToText(DateOnly.FromDateTime(instant.UtcDateTime.AddSeconds(seconds)));
            return true;
        }

        day = DayKey.Of(instant, time);
        return true;
    }
}

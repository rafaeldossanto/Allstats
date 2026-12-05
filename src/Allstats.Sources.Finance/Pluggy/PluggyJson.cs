using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Allstats.Sources.Finance.Pluggy;

/// <summary>Serializer settings for Pluggy's JSON.</summary>
internal static class PluggyJson
{
    /// <summary>Case-insensitive camelCase, unknown fields ignored, dates through <see cref="PluggyDateConverter"/>.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new PluggyDateConverter());
        return options;
    }
}

/// <summary>
/// Pluggy's dates as they really arrive: most are UTC timestamps (<c>2026-10-10T03:00:00.000Z</c>), but some banks seen
/// through Meu Pluggy send a plain date (<c>2026-12-10</c>). A plain date becomes 00:00 UTC of that day, which
/// <see cref="PluggyDates.ToLocalDate"/> reads as a calendar date; a timestamp without an offset is taken as UTC.
/// Anything else is an error.
/// </summary>
internal sealed class PluggyDateConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();
        if (text is null)
        {
            throw new JsonException("Expected a date.");
        }

        return Parse(text);
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);

    /// <summary>Parses a Pluggy date or timestamp.</summary>
    /// <exception cref="JsonException">The text is neither. The message never quotes it.</exception>
    public static DateTimeOffset Parse(string text)
    {
        text = text.Trim();
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            return new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset moment))
        {
            return moment;
        }

        throw new JsonException("Not an ISO-8601 timestamp or date.");
    }
}

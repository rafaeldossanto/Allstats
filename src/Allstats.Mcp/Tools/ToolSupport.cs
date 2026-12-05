using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Allstats.Core.Collection;
using Allstats.Core.Security;
using ModelContextProtocol;
using MongoDB.Bson;
using MongoDB.Bson.IO;

namespace Allstats.Mcp.Tools;

/// <summary>How tool results are written: compact JSON, snake_case, no nulls, enums as text.</summary>
public static class McpJson
{
    /// <summary>The serializer options of every result.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        WriteIndented = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>Serializes a result.</summary>
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>A stored BSON document (health roll-up values) as JSON.</summary>
    public static JsonNode? FromBson(BsonDocument document) =>
        JsonNode.Parse(document.ToJson(new JsonWriterSettings { OutputMode = JsonOutputMode.RelaxedExtendedJson }));

    /// <summary>Parses JSON text the collectors stored; <c>null</c> when it is not valid JSON.</summary>
    public static JsonNode? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A list result: the items, how many, and whether more matched than were returned.</summary>
/// <typeparam name="T">The item.</typeparam>
/// <param name="Count">How many items are in <paramref name="Items"/>.</param>
/// <param name="Truncated">Whether more items matched; narrow the dates or raise <c>limit</c>.</param>
/// <param name="Items">The items.</param>
public sealed record ListResult<T>(int Count, bool Truncated, IReadOnlyList<T> Items)
{
    /// <summary>Creates a result.</summary>
    public static ListResult<T> Of(IReadOnlyList<T> items, bool truncated) => new(items.Count, truncated, items);
}

/// <summary>Validation of tool arguments. Errors become a tool error with a Portuguese message and no data.</summary>
public static class ToolInput
{
    /// <summary>Widest date range a tool accepts, in days.</summary>
    public const int MaxRangeDays = 400;

    /// <summary>Default number of list items.</summary>
    public const int DefaultLimit = 200;

    /// <summary>Largest number of list items.</summary>
    public const int MaxLimit = 1000;

    /// <summary>Days used when no date is given.</summary>
    public const int DefaultDays = 30;

    /// <summary>
    /// Resolves an optional <c>from</c>/<c>to</c> pair: no dates means the last <see cref="DefaultDays"/> days up to today;
    /// only <c>to</c> or only <c>from</c> extends <see cref="DefaultDays"/> from it.
    /// </summary>
    public static (string From, string To) Range(string? from, string? to, TimeProvider time, int maxDays = MaxRangeDays)
    {
        string? start = from is null ? null : Day(from, "from");
        string end = to is not null
            ? Day(to, "to")
            : start is null ? DayKey.Today(time) : DayKey.AddDays(start, DefaultDays - 1);
        start ??= DayKey.AddDays(end, -(DefaultDays - 1));
        int days = DayKey.Parse(end).DayNumber - DayKey.Parse(start).DayNumber + 1;
        if (days < 1)
        {
            throw new McpException("A data inicial (from) precisa ser igual ou anterior à final (to).");
        }

        if (days > maxDays)
        {
            throw new McpException($"O intervalo pode ter no máximo {maxDays} dias.");
        }

        return (start, end);
    }

    /// <summary>Validates one day.</summary>
    public static string Day(string value, string name)
    {
        if (!DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
        {
            throw new McpException($"O parâmetro {name} precisa estar no formato yyyy-MM-dd.");
        }

        return DayKey.ToText(day);
    }

    /// <summary>Validates a list limit.</summary>
    public static int Limit(int? limit, int max = MaxLimit)
    {
        int value = limit ?? Math.Min(DefaultLimit, max);
        if (value < 1 || value > max)
        {
            throw new McpException($"O parâmetro limit precisa ficar entre 1 e {max}.");
        }

        return value;
    }

    /// <summary>Validates an identifier-like argument (site id, provider, data type).</summary>
    public static string? Identifier(string? value, string name)
    {
        if (value is null)
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length is 0 or > 128 || !trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':'))
        {
            throw new McpException($"O parâmetro {name} tem um valor inválido.");
        }

        return trimmed;
    }
}

/// <summary>Decrypts stored fields one at a time, so one bad value never hides the rest of a result.</summary>
public sealed class FieldReader
{
    private readonly IFieldProtector _protector;

    /// <summary>Creates the reader.</summary>
    public FieldReader(IFieldProtector protector)
    {
        _protector = protector;
    }

    /// <summary>
    /// Decrypts <paramref name="cipher"/>; returns <c>null</c> for a missing value, and also for one that does not decrypt, in which
    /// case <paramref name="failed"/> becomes <c>true</c>. The reason is never returned.
    /// </summary>
    public string? Read(string? cipher, string context, ref bool failed)
    {
        if (string.IsNullOrEmpty(cipher))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(cipher, context);
        }
        catch (FieldProtectionException)
        {
            failed = true;
            return null;
        }
    }
}

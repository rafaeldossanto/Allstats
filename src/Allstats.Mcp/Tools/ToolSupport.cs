using System.Globalization;
using System.Text;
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

    /// <summary>
    /// Longest result a list tool writes, in characters. Claude cuts tool results at about 150,000 characters (and Claude Code at
    /// 25,000 tokens), so a list that would be longer loses items from its end and says <c>truncated</c> instead of being cut mid-JSON.
    /// </summary>
    public const int MaxResultChars = 90_000;

    /// <summary>Serializes a result.</summary>
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Serializes a list result, keeping it within <see cref="MaxResultChars"/> (see <see cref="WriteFitted{T}"/>).</summary>
    public static string WriteList<T>(IReadOnlyList<T> items, bool truncated) =>
        WriteFitted(items, truncated, (fitted, cut) => ListResult<T>.Of(fitted, cut));

    /// <summary>
    /// Serializes the result <paramref name="envelope"/> builds around <paramref name="items"/>. When it is longer than
    /// <paramref name="maxChars"/>, the longest first part of the items that fits is written instead, with <c>truncated</c> set,
    /// so the answer is always valid JSON that says it was cut.
    /// </summary>
    /// <param name="items">The items, in the order they matter (the first ones are kept).</param>
    /// <param name="truncated">Whether the items are already a cut of what matched.</param>
    /// <param name="envelope">Builds the result from some of the items and the truncated flag.</param>
    /// <param name="maxChars">The budget, <see cref="MaxResultChars"/> by default.</param>
    public static string WriteFitted<T>(IReadOnlyList<T> items, bool truncated, Func<IReadOnlyList<T>, bool, object> envelope, int maxChars = MaxResultChars)
    {
        string json = Write(envelope(items, truncated));
        if (json.Length <= maxChars)
        {
            return json;
        }

        string best = Write(envelope([], true));
        int low = 0, high = items.Count - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            string candidate = Write(envelope(items.Take(middle).ToList(), true));
            if (candidate.Length <= maxChars)
            {
                best = candidate;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return best;
    }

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

    /// <summary>
    /// Resolves a period given either as <c>from</c>/<c>to</c> (see <see cref="Range"/>) or as a <c>month</c> (<c>yyyy-MM</c>):
    /// a month runs from its first day to its last, or to today while it is the current one.
    /// </summary>
    public static DayPeriod Period(string? from, string? to, string? month, TimeProvider time, int maxDays = MaxRangeDays)
    {
        if (month is null)
        {
            (string start, string end) = Range(from, to, time, maxDays);
            return new DayPeriod(start, end, null);
        }

        if (from is not null || to is not null)
        {
            throw new McpException("Informe month ou from/to, não os dois.");
        }

        DateOnly first = MonthStart(month, nameof(month));
        DateOnly today = DayKey.Parse(DayKey.Today(time));
        if (first > today)
        {
            throw new McpException("O mês pedido ainda não começou.");
        }

        DateOnly last = first.AddMonths(1).AddDays(-1);
        return new DayPeriod(DayKey.ToText(first), DayKey.ToText(last > today ? today : last), MonthKey(first));
    }

    /// <summary>Validates a month, <c>yyyy-MM</c>, and returns its first day.</summary>
    public static DateOnly MonthStart(string value, string name)
    {
        if (!DateOnly.TryParseExact(value.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly first))
        {
            throw new McpException($"O parâmetro {name} precisa estar no formato yyyy-MM.");
        }

        return first;
    }

    /// <summary>The month of a day, <c>yyyy-MM</c>.</summary>
    public static string MonthKey(DateOnly day) => day.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>The month of a day key, <c>yyyy-MM</c>.</summary>
    public static string MonthKey(string day) => day[..7];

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

    /// <summary>Longest free-text argument (a search term or a category).</summary>
    public const int MaxTextLength = 100;

    /// <summary>Validates an optional free-text argument: trimmed, not blank, at most <see cref="MaxTextLength"/> characters.</summary>
    public static string? Text(string? value, string name)
    {
        if (value is null)
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length is 0 or > MaxTextLength || trimmed.Any(char.IsControl))
        {
            throw new McpException($"O parâmetro {name} precisa ter de 1 a {MaxTextLength} caracteres.");
        }

        return trimmed;
    }

    /// <summary>Validates an optional amount: zero or more.</summary>
    public static decimal? Amount(decimal? value, string name)
    {
        if (value is < 0)
        {
            throw new McpException($"O parâmetro {name} não pode ser negativo.");
        }

        return value;
    }

    /// <summary>
    /// Validates an argument that takes one of a few words (case ignored) and returns it in lower case; <paramref name="fallback"/>
    /// when it is missing.
    /// </summary>
    public static string Choice(string? value, string name, string fallback, params string[] allowed)
    {
        if (value is null)
        {
            return fallback;
        }

        string word = value.Trim().ToLowerInvariant();
        if (!allowed.Contains(word, StringComparer.Ordinal))
        {
            throw new McpException($"O parâmetro {name} aceita: {string.Join(", ", allowed)}.");
        }

        return word;
    }

    /// <summary>Validates a whole number in a range; <paramref name="fallback"/> when it is missing.</summary>
    public static int Number(int? value, string name, int fallback, int min, int max)
    {
        int number = value ?? fallback;
        if (number < min || number > max)
        {
            throw new McpException($"O parâmetro {name} precisa ficar entre {min} e {max}.");
        }

        return number;
    }

    /// <summary>Text folded for search: lower case, without accents, spaces collapsed.</summary>
    public static string Fold(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        bool space = false;
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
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

/// <summary>A resolved period of whole local days.</summary>
/// <param name="From">First day, <c>yyyy-MM-dd</c>.</param>
/// <param name="To">Last day, <c>yyyy-MM-dd</c>.</param>
/// <param name="Month">The month, <c>yyyy-MM</c>, when the period was asked for as one.</param>
public sealed record DayPeriod(string From, string To, string? Month)
{
    /// <summary>How many days it has.</summary>
    public int Days => DayKey.Parse(To).DayNumber - DayKey.Parse(From).DayNumber + 1;

    /// <summary>
    /// The period to compare with: for a month, the same days of the month before (as the app compares this month so far with
    /// the same stretch of the last one); otherwise the same number of days right before <see cref="From"/>.
    /// </summary>
    public DayPeriod Previous()
    {
        if (Month is not null)
        {
            DateOnly first = DayKey.Parse(From).AddMonths(-1);
            DateOnly monthEnd = first.AddMonths(1).AddDays(-1);
            DateOnly last = first.AddDays(Days - 1);
            return new DayPeriod(DayKey.ToText(first), DayKey.ToText(last > monthEnd ? monthEnd : last), ToolInput.MonthKey(first));
        }

        return new DayPeriod(DayKey.AddDays(From, -Days), DayKey.AddDays(From, -1), null);
    }

    /// <summary>Whether <paramref name="day"/> falls in it.</summary>
    public bool Contains(string day) => string.CompareOrdinal(day, From) >= 0 && string.CompareOrdinal(day, To) <= 0;
}

/// <summary>Small helpers for figures in results.</summary>
public static class Figures
{
    /// <summary><paramref name="part"/> as a percent of <paramref name="whole"/>, one decimal; <c>null</c> when the whole is zero.</summary>
    public static double? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : Math.Round((double)(part / whole * 100m), 1);

    /// <summary>The change from <paramref name="before"/> to <paramref name="now"/>, in percent, one decimal; <c>null</c> without a base.</summary>
    public static double? Change(decimal now, decimal before) =>
        before == 0 ? null : Math.Round((double)((now - before) / before * 100m), 1);

    /// <summary>The change from <paramref name="before"/> to <paramref name="now"/>, in percent, one decimal; <c>null</c> without a base.</summary>
    public static double? Change(double? now, double? before) =>
        now is null || before is null or 0 ? null : Math.Round((now.Value - before.Value) / before.Value * 100, 1);

    /// <summary>Rounds to <paramref name="digits"/> decimals, keeping <c>null</c>.</summary>
    public static double? Round(double? value, int digits = 1) => value is null ? null : Math.Round(value.Value, digits);

    /// <summary>The Portuguese name of a weekday, as the screens write it.</summary>
    public static string Weekday(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "segunda",
        DayOfWeek.Tuesday => "terça",
        DayOfWeek.Wednesday => "quarta",
        DayOfWeek.Thursday => "quinta",
        DayOfWeek.Friday => "sexta",
        DayOfWeek.Saturday => "sábado",
        _ => "domingo",
    };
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

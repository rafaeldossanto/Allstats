using System.Globalization;

namespace Allstats.App.Formatting;

/// <summary>pt-BR text for numbers, money, tokens and relative times. Pure functions: no state, no clock.</summary>
public static class PtBr
{
    /// <summary>What a hidden value looks like on screen.</summary>
    public const string Mask = "••••";

    /// <summary>What a missing value looks like on screen.</summary>
    public const string Missing = "—";

    private static readonly string[] CompactUnits = ["", " mil", " mi", " bi", " tri"];

    /// <summary>The pt-BR culture.</summary>
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Brazilian reais: <c>R$ 1.234,56</c> (negative: <c>-R$ 1.234,56</c>).</summary>
    public static string Money(decimal value) => Money(value, "BRL");

    /// <summary>Money in the given ISO currency (<c>BRL</c> → <c>R$</c>, <c>USD</c> → <c>US$</c>, anything else after the number).</summary>
    public static string Money(decimal value, string? currency)
    {
        decimal rounded = decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        string number = Math.Abs(rounded).ToString("#,##0.00", Culture);
        string sign = rounded < 0 ? "-" : string.Empty;
        return currency?.ToUpperInvariant() switch
        {
            null or "" or "BRL" => $"{sign}R$ {number}",
            "USD" => $"{sign}US$ {number}",
            "EUR" => $"{sign}€ {number}",
            var other => $"{sign}{number} {other}",
        };
    }

    /// <summary>A short amount for chart axes: <c>R$ 1,2 mi</c>, <c>R$ 350 mil</c>.</summary>
    public static string MoneyCompact(double value) => (value < 0 ? "-R$ " : "R$ ") + Compact(Math.Abs(value));

    /// <summary>A count with the unit folded in: <c>950</c>, <c>1,5 mil</c>, <c>350 mil</c>, <c>1,2 mi</c>, <c>3 bi</c>.</summary>
    public static string Compact(double value)
    {
        double abs = Math.Abs(value);
        string sign = value < 0 ? "-" : string.Empty;
        if (abs < 1000)
        {
            return sign + Math.Round(abs, MidpointRounding.AwayFromZero).ToString("0", Culture);
        }

        int unit = 0;
        double scaled = abs;
        while (scaled >= 1000 && unit < CompactUnits.Length - 1)
        {
            scaled /= 1000;
            unit++;
        }

        double rounded = Math.Round(scaled, 1, MidpointRounding.AwayFromZero);
        if (rounded >= 1000 && unit < CompactUnits.Length - 1)
        {
            rounded = Math.Round(rounded / 1000, 1, MidpointRounding.AwayFromZero);
            unit++;
        }

        return sign + rounded.ToString("0.#", Culture) + CompactUnits[unit];
    }

    /// <summary>Tokens, folded: <c>1,2 mi</c>, <c>350 mil</c>.</summary>
    public static string Tokens(long tokens) => Compact(tokens);

    /// <summary>A whole number with thousands separators: <c>8.432</c>.</summary>
    public static string Integer(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("N0", Culture);

    /// <summary>A number with up to <paramref name="decimals"/> decimals: <c>72,4</c>.</summary>
    public static string Decimal(double value, int decimals = 1) => value.ToString("N" + decimals, Culture);

    /// <summary>A percent: <c>73%</c> (one decimal only when it matters).</summary>
    public static string Percent(double value) =>
        Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", Culture) + "%";

    /// <summary>A signed percent change: <c>+12%</c>, <c>-5%</c>.</summary>
    public static string SignedPercent(double value)
    {
        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return (rounded > 0 ? "+" : string.Empty) + rounded.ToString("0", Culture) + "%";
    }

    /// <summary>A duration given in minutes: <c>7 h 32 min</c>, <c>45 min</c>, <c>8 h</c>.</summary>
    public static string Hours(double minutes)
    {
        int total = (int)Math.Round(minutes, MidpointRounding.AwayFromZero);
        if (total < 60)
        {
            return $"{total} min";
        }

        int h = total / 60;
        int m = total % 60;
        return m == 0 ? $"{h} h" : $"{h} h {m:00} min";
    }

    /// <summary>How long ago: <c>agora</c>, <c>há 5 min</c>, <c>há 2 h</c>, <c>há 3 dias</c>.</summary>
    public static string Ago(DateTimeOffset moment, DateTimeOffset now)
    {
        TimeSpan elapsed = now - moment;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "agora";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"há {(int)elapsed.TotalMinutes} min";
        }

        if (elapsed < TimeSpan.FromDays(1))
        {
            return $"há {(int)elapsed.TotalHours} h";
        }

        int days = (int)elapsed.TotalDays;
        return days == 1 ? "há 1 dia" : $"há {days} dias";
    }

    /// <summary>The time left: <c>agora</c>, <c>em 40 min</c>, <c>em 2 h 10 min</c>, <c>em 3 dias</c>.</summary>
    public static string In(DateTimeOffset moment, DateTimeOffset now)
    {
        TimeSpan left = moment - now;
        if (left <= TimeSpan.Zero)
        {
            return "agora";
        }

        if (left < TimeSpan.FromHours(1))
        {
            return $"em {Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} min";
        }

        if (left < TimeSpan.FromDays(1))
        {
            int h = (int)left.TotalHours;
            int m = left.Minutes;
            return m == 0 ? $"em {h} h" : $"em {h} h {m:00} min";
        }

        int days = (int)left.TotalDays;
        return days == 1 ? "em 1 dia" : $"em {days} dias";
    }

    /// <summary>The wall clock of a moment in the given zone: <c>14:30</c> today, <c>05/12 14:30</c> otherwise.</summary>
    public static string ClockTime(DateTimeOffset moment, DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTime local = TimeZoneInfo.ConvertTime(moment, zone).DateTime;
        DateTime today = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        return local.Date == today.Date
            ? local.ToString("HH:mm", Culture)
            : local.ToString("dd/MM HH:mm", Culture);
    }

    /// <summary>A <c>yyyy-MM-dd</c> day as <c>dd/MM</c>.</summary>
    public static string ShortDay(string day) =>
        DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date.ToString("dd/MM", Culture)
            : day;
}

namespace Allstats.Sources.Finance.Pluggy;

/// <summary>
/// How a Pluggy timestamp becomes a calendar date (the Wallet's <c>PluggyMapper.toLocalDate</c>). Pluggy sends dates as UTC
/// timestamps. A timestamp at exactly 00:00 UTC is a plain calendar date and keeps its UTC day; anything else is a real
/// moment and is read in Brazil's time zone, so a purchase at 22:00 in São Paulo (01:00 UTC the next day) stays on the day
/// it happened.
/// </summary>
internal static class PluggyDates
{
    private static readonly Lazy<TimeZoneInfo> Brazil = new(FindBrazil);

    /// <summary>The calendar date of a Pluggy timestamp, or <c>null</c> when there is none.</summary>
    public static DateOnly? ToLocalDate(DateTimeOffset? instant)
    {
        if (instant is null)
        {
            return null;
        }

        DateTimeOffset utc = instant.Value.ToUniversalTime();
        if (utc.TimeOfDay == TimeSpan.Zero)
        {
            return DateOnly.FromDateTime(utc.DateTime);
        }

        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, Brazil.Value).DateTime);
    }

    private static TimeZoneInfo FindBrazil()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time");
        }
    }
}

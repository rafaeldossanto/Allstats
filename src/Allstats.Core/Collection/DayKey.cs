using System.Globalization;

namespace Allstats.Core.Collection;

/// <summary>
/// The "day" used everywhere in the database: the PC's local calendar date as text <c>yyyy-MM-dd</c>
/// (it sorts correctly as a string). Instants themselves are always UTC.
/// </summary>
public static class DayKey
{
    private const string Format = "yyyy-MM-dd";

    /// <summary>Today's local day according to <paramref name="time"/>.</summary>
    public static string Today(TimeProvider time) => Of(time.GetUtcNow(), time);

    /// <summary>The local day of an instant, using <see cref="TimeProvider.LocalTimeZone"/>.</summary>
    public static string Of(DateTimeOffset instant, TimeProvider time) =>
        ToText(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, time.LocalTimeZone).DateTime));

    /// <summary>Formats a date as <c>yyyy-MM-dd</c>.</summary>
    public static string ToText(DateOnly date) => date.ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>Parses <c>yyyy-MM-dd</c>.</summary>
    public static DateOnly Parse(string day) => DateOnly.ParseExact(day, Format, CultureInfo.InvariantCulture);

    /// <summary>Moves a day by a number of days (negative goes back).</summary>
    public static string AddDays(string day, int days) => ToText(Parse(day).AddDays(days));

    /// <summary>The days from <paramref name="from"/> to <paramref name="to"/>, both included, in ascending order.</summary>
    public static IReadOnlyList<string> Range(string from, string to)
    {
        DateOnly end = Parse(to);
        var days = new List<string>();
        for (DateOnly day = Parse(from); day <= end; day = day.AddDays(1))
        {
            days.Add(ToText(day));
        }

        return days;
    }
}

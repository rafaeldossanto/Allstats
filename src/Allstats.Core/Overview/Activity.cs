using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

/// <summary>Reads the daily activity calendar (AI tokens and money spent per day). Reads only MongoDB.</summary>
public interface IActivityQuery
{
    /// <summary>Builds the calendar of the last <see cref="ActivityCalendar.Weeks"/> weeks, up to today (local day).</summary>
    Task<ActivityOverview> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>One value per day, for the GitHub-style calendar.</summary>
/// <param name="FromDay">First day shown: a Sunday, <see cref="ActivityCalendar.Weeks"/> weeks back.</param>
/// <param name="ToDay">Today (local day).</param>
/// <param name="Tokens">AI tokens of every provider, one point per day from <paramref name="FromDay"/> to <paramref name="ToDay"/>, zero where nothing was recorded.</param>
/// <param name="Spending">Money spent (same rules as the finance overview), one point per day, zero where nothing was spent.</param>
public sealed record ActivityOverview(
    string FromDay,
    string ToDay,
    IReadOnlyList<DailyPoint<long>> Tokens,
    IReadOnlyList<DailyPoint<decimal>> Spending);

/// <summary>Pure helpers of the activity calendar: its range and the intensity of each day.</summary>
public static class ActivityCalendar
{
    /// <summary>How many weeks (columns) the calendar shows, as on GitHub.</summary>
    public const int Weeks = 53;

    /// <summary>The number of intensity levels above zero.</summary>
    public const int Levels = 4;

    /// <summary>The first day of the calendar: the Sunday that starts the oldest of the <see cref="Weeks"/> columns.</summary>
    public static string FirstDay(string today)
    {
        DateOnly date = DayKey.Parse(today);
        DateOnly weekStart = date.AddDays(-(int)date.DayOfWeek);
        return DayKey.ToText(weekStart.AddDays(-7 * (Weeks - 1)));
    }

    /// <summary>
    /// The intensity of each value, 0 to <see cref="Levels"/>: 0 for nothing, otherwise its quartile among the days that have
    /// something (like GitHub), so one very large day does not turn every other day pale.
    /// </summary>
    public static IReadOnlyList<int> Intensity(IReadOnlyList<decimal> values)
    {
        decimal[] positive = values.Where(v => v > 0).Order().ToArray();
        if (positive.Length == 0)
        {
            return values.Select(_ => 0).ToList();
        }

        decimal[] cuts = Enumerable.Range(1, Levels - 1).Select(q => positive[(positive.Length - 1) * q / Levels]).ToArray();
        return values.Select(v =>
        {
            if (v <= 0)
            {
                return 0;
            }

            int level = 1;
            foreach (decimal cut in cuts)
            {
                if (v > cut)
                {
                    level++;
                }
            }

            return level;
        }).ToList();
    }
}

using Allstats.Core.Collection;

namespace Allstats.Core.Overview;

/// <summary>What a dated item of the agenda is about.</summary>
public enum AgendaKind
{
    /// <summary>A credit card bill is due.</summary>
    Bill,

    /// <summary>An AI provider's weekly limit starts again.</summary>
    AiWeeklyReset,

    /// <summary>An AI subscription's cycle ends (and renews).</summary>
    AiCycleEnd,

    /// <summary>A site's certificate expires.</summary>
    Certificate,
}

/// <summary>One dated thing coming up in the next days.</summary>
/// <param name="Day">The local day it happens, <c>yyyy-MM-dd</c>.</param>
/// <param name="At">The instant, when it is known to the minute (AI resets); <c>null</c> for whole days.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Subject">Who it is about: the card (institution and name), the AI provider id or the site name. No amounts.</param>
/// <param name="Amount">The bill total, for bills only. The screen masks it while values are hidden.</param>
public sealed record AgendaItem(string Day, DateTimeOffset? At, AgendaKind Kind, string Subject, decimal? Amount = null);

/// <summary>
/// The "next days" list of the overview: bills due, AI limits and cycles that renew and certificates that expire, taken from
/// the overviews already read. Pure: same overviews and clock, same list.
/// </summary>
public static class AgendaRules
{
    /// <summary>How far ahead the agenda looks, in days.</summary>
    public const int HorizonDays = 30;

    /// <summary>The most items it shows.</summary>
    public const int MaxItems = 6;

    /// <summary>
    /// The items from today up to <paramref name="horizonDays"/> days ahead (the screen's <see cref="HorizonDays"/> by default),
    /// soonest first, at most <paramref name="maxItems"/> (the screen's <see cref="MaxItems"/> by default).
    /// </summary>
    public static IReadOnlyList<AgendaItem> Build(
        FinanceOverview? finance,
        AiOverview? ai,
        SitesOverview? sites,
        TimeProvider time,
        int horizonDays = HorizonDays,
        int maxItems = MaxItems)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfNegative(horizonDays);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
        DateTimeOffset now = time.GetUtcNow();
        string today = DayKey.Today(time);
        string last = DayKey.AddDays(today, horizonDays);
        bool InRange(string day) => string.CompareOrdinal(day, today) >= 0 && string.CompareOrdinal(day, last) <= 0;

        var items = new List<AgendaItem>();
        foreach (UpcomingBill bill in finance?.UpcomingBills ?? [])
        {
            if (InRange(bill.DueDate))
            {
                string subject = string.Join(" · ", new[] { bill.Institution, bill.AccountName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                items.Add(new AgendaItem(bill.DueDate, null, AgendaKind.Bill, subject.Length == 0 ? "Cartão" : subject, bill.Total));
            }
        }

        foreach (AiProviderOverview provider in ai?.Providers ?? [])
        {
            if (provider.WeeklyResetsAt is { } reset && reset >= now && InRange(DayKey.Of(reset, time)))
            {
                items.Add(new AgendaItem(DayKey.Of(reset, time), reset, AgendaKind.AiWeeklyReset, provider.Provider));
            }

            if (provider.CycleEnd is { } end && end >= now && InRange(DayKey.Of(end, time)))
            {
                items.Add(new AgendaItem(DayKey.Of(end, time), end, AgendaKind.AiCycleEnd, provider.Provider));
            }
        }

        foreach (SiteOverview site in sites?.Sites ?? [])
        {
            if (site.CertificateDaysLeft is { } days and >= 0 && days <= horizonDays)
            {
                items.Add(new AgendaItem(DayKey.AddDays(today, days), null, AgendaKind.Certificate, site.Name));
            }
        }

        return items
            .OrderBy(i => i.Day, StringComparer.Ordinal)
            .ThenBy(i => i.At ?? DateTimeOffset.MaxValue)
            .ThenBy(i => i.Kind)
            .Take(maxItems)
            .ToList();
    }
}

/// <summary>The highlights of the activity calendar for one metric.</summary>
/// <param name="Days">Days in the calendar up to today.</param>
/// <param name="ActiveDays">Days with something.</param>
/// <param name="CurrentStreak">Days in a row with something, ending today (or yesterday, when today has nothing yet).</param>
/// <param name="LongestStreak">The longest run of days in a row with something.</param>
/// <param name="BestDay">The day with the most, or <c>null</c> without any.</param>
/// <param name="BestValue">Its value.</param>
/// <param name="Last30">The sum of the last 30 days, today included.</param>
/// <param name="Previous30">The sum of the 30 days before those.</param>
/// <param name="AveragePerActiveDay">The average over the days with something.</param>
/// <param name="StrongestWeekday">The weekday with the largest sum, or <c>null</c> without any.</param>
public sealed record ActivityHighlights(
    int Days,
    int ActiveDays,
    int CurrentStreak,
    int LongestStreak,
    string? BestDay,
    decimal BestValue,
    decimal Last30,
    decimal Previous30,
    decimal AveragePerActiveDay,
    DayOfWeek? StrongestWeekday)
{
    /// <summary>Whether there is anything to tell.</summary>
    public bool HasActivity => ActiveDays > 0;

    /// <summary>
    /// Reads the highlights from one value per day, oldest first, ending today (as <see cref="ActivityOverview"/> gives them).
    /// </summary>
    public static ActivityHighlights From(IReadOnlyList<string> days, IReadOnlyList<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(values);
        int count = Math.Min(days.Count, values.Count);
        int active = 0, longest = 0, run = 0;
        string? bestDay = null;
        decimal best = 0, total = 0;
        var perWeekday = new decimal[7];
        for (int i = 0; i < count; i++)
        {
            decimal v = values[i];
            if (v > 0)
            {
                active++;
                total += v;
                run++;
                longest = Math.Max(longest, run);
                perWeekday[(int)DayKey.Parse(days[i]).DayOfWeek] += v;
                if (v > best)
                {
                    best = v;
                    bestDay = days[i];
                }
            }
            else
            {
                run = 0;
            }
        }

        int current = 0;
        int end = count - 1;
        if (end >= 0 && values[end] <= 0)
        {
            end--; // today may simply not have started
        }

        for (int i = end; i >= 0 && values[i] > 0; i--)
        {
            current++;
        }

        decimal last30 = 0, previous30 = 0;
        for (int i = 0; i < count; i++)
        {
            int age = count - 1 - i;
            if (age < 30)
            {
                last30 += values[i];
            }
            else if (age < 60)
            {
                previous30 += values[i];
            }
        }

        DayOfWeek? strongest = null;
        if (active > 0)
        {
            int top = 0;
            for (int d = 1; d < 7; d++)
            {
                if (perWeekday[d] > perWeekday[top])
                {
                    top = d;
                }
            }

            strongest = (DayOfWeek)top;
        }

        return new ActivityHighlights(count, active, current, longest, bestDay, best, last30, previous30, active == 0 ? 0 : total / active, strongest);
    }
}

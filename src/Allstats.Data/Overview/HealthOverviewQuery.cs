using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Overview;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Data.Overview;

/// <summary>
/// <see cref="IHealthOverviewQuery"/> over <c>health_daily</c>. The value is today's, or the latest of the last 90 days;
/// the 7- and 30-day averages cover the days <b>before</b> today so today can be compared with them.
/// </summary>
public sealed class HealthOverviewQuery : IHealthOverviewQuery
{
    private const int LookbackDays = 90;
    private const int SeriesDays = 30;
    private const int SleepLookbackDays = 7;

    private static readonly (HealthMetric Metric, Func<HealthDailyDocument, double?> Read)[] Metrics =
    [
        (HealthMetric.Steps, d => d.Steps),
        (HealthMetric.ActiveZoneMinutes, d => d.ActiveZoneMinutes),
        (HealthMetric.RestingHeartRate, d => d.RestingHeartRate),
        (HealthMetric.HeartRateVariability, d => d.HeartRateVariabilityMs),
        (HealthMetric.Spo2, d => d.Spo2Percent),
        (HealthMetric.SleepMinutes, d => d.SleepMinutes),
        (HealthMetric.Weight, d => d.WeightKg),
        (HealthMetric.Distance, d => d.DistanceKm),
    ];

    private readonly IHealthDailyRepository _daily;
    private readonly IStravaActivityRepository _activities;
    private readonly IStravaAthleteRepository _athlete;
    private readonly ISyncRunStore _runs;
    private readonly TimeProvider _time;

    /// <summary>Creates the query.</summary>
    public HealthOverviewQuery(
        IHealthDailyRepository daily, IStravaActivityRepository activities, IStravaAthleteRepository athlete, ISyncRunStore runs, TimeProvider time)
    {
        _daily = daily;
        _activities = activities;
        _athlete = athlete;
        _runs = runs;
        _time = time;
    }

    /// <inheritdoc />
    public async Task<HealthOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        string today = DayKey.Today(_time);
        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceIds.Health, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<HealthDailyDocument> documents = await _daily
            .GetRangeAsync(DayKey.AddDays(today, -(LookbackDays - 1)), today, cancellationToken).ConfigureAwait(false);
        Dictionary<string, HealthDailyDocument> byDay = documents.ToDictionary(d => d.Day, StringComparer.Ordinal);
        IReadOnlyList<string> seriesDays = DayKey.Range(DayKey.AddDays(today, -(SeriesDays - 1)), today);
        string yesterday = DayKey.AddDays(today, -1);

        var metrics = new List<HealthMetricOverview>();
        foreach ((HealthMetric metric, Func<HealthDailyDocument, double?> read) in Metrics)
        {
            (string Day, double Value)[] present = documents
                .Select(d => (d.Day, Value: read(d)))
                .Where(p => p.Value.HasValue)
                .Select(p => (p.Day, p.Value!.Value))
                .ToArray();
            (string Day, double Value)? latest = present.Length == 0 ? null : present[^1];

            metrics.Add(new HealthMetricOverview(
                metric,
                latest?.Value,
                latest?.Day,
                Average(present, DayKey.AddDays(today, -7), yesterday),
                Average(present, DayKey.AddDays(today, -30), yesterday),
                seriesDays.Select(d => new DailyPoint<double?>(d, byDay.TryGetValue(d, out HealthDailyDocument? doc) ? read(doc) : null)).ToList()));
        }

        string sleepFrom = DayKey.AddDays(today, -(SleepLookbackDays - 1));
        HealthDailyDocument? night = documents.LastOrDefault(d => d.SleepMinutes.HasValue && string.CompareOrdinal(d.Day, sleepFrom) >= 0);
        SleepSummary? sleep = night is null ? null : ToSleep(night);
        IReadOnlyList<DailyPoint<int?>> week = DayKey.Range(DayKey.AddDays(today, -(SleepRules.WeekNights - 1)), today)
            .Select(d => new DailyPoint<int?>(d, byDay.TryGetValue(d, out HealthDailyDocument? doc) ? doc.SleepMinutes : null))
            .ToList();

        List<SleepSummary> nights = week
            .Where(p => p.Value.HasValue)
            .Select(p => ToSleep(byDay[p.Day]))
            .ToList();

        TrainingOverview? training = await GetTrainingAsync(today, cancellationToken).ConfigureAwait(false);
        return new HealthOverview(lastSuccess, metrics, sleep) { SleepWeek = week, SleepNights = nights, Training = training };
    }

    private static SleepSummary ToSleep(HealthDailyDocument night) => new(night.Day, night.SleepMinutes!.Value)
    {
        Start = night.SleepStart,
        End = night.SleepEnd,
        InBedMinutes = night.SleepInBedMinutes,
        DeepMinutes = night.SleepDeepMinutes,
        LightMinutes = night.SleepLightMinutes,
        RemMinutes = night.SleepRemMinutes,
        AwakeMinutes = night.SleepAwakeMinutes,
        MinutesToFallAsleep = night.SleepToFallAsleepMinutes,
    };

    /// <summary>The workouts block, or <c>null</c> when Strava never gave anything.</summary>
    private async Task<TrainingOverview?> GetTrainingAsync(string today, CancellationToken cancellationToken)
    {
        int count = await _activities.CountAsync(cancellationToken).ConfigureAwait(false);
        StravaAthleteData? athlete = await _athlete.GetAsync(cancellationToken).ConfigureAwait(false);
        if (count == 0 && athlete is null)
        {
            return null;
        }

        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceIds.Strava, cancellationToken).ConfigureAwait(false);
        string yearStart = today[..4] + "-01-01";
        string weeksStart = DayKey.AddDays(TrainingRules.WeekStart(today), -7 * (TrainingRules.WeeksShown - 1));
        string from = string.CompareOrdinal(yearStart, weeksStart) < 0 ? yearStart : weeksStart;

        IReadOnlyList<TrainingActivity> recentRange = await _activities.GetFromDayAsync(from, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<TrainingActivity> recent = recentRange.Count >= TrainingRules.RecentShown
            ? recentRange.Take(TrainingRules.RecentShown).ToList()
            : await _activities.GetLatestAsync(TrainingRules.RecentShown, cancellationToken).ConfigureAwait(false);

        List<TrainingTotal> year = recentRange
            .Where(a => string.CompareOrdinal(a.Day, yearStart) >= 0)
            .GroupBy(a => TrainingRules.Group(a.SportType), StringComparer.Ordinal)
            .Select(g => new TrainingTotal(
                g.Key,
                g.Count(),
                g.Sum(a => a.DistanceMeters ?? 0),
                g.Sum(a => a.MovingSeconds ?? 0),
                g.Sum(a => a.ElevationGainMeters ?? 0)))
            .OrderByDescending(t => t.MovingSeconds)
            .ToList();

        IReadOnlyList<TrainingRecord> records = TrainingRules.Records(await _activities.GetRunBestEffortsAsync(cancellationToken).ConfigureAwait(false));
        TrainingStreak streak = TrainingRules.Streak(await _activities.GetDaySportsAsync(cancellationToken).ConfigureAwait(false), today);

        return new TrainingOverview(
            lastSuccess,
            recent,
            TrainingRules.Weeks(recentRange, today),
            year,
            records,
            athlete is null ? [] : ReadGear(athlete.AthleteJson))
        {
            ActivityCount = count,
            Streak = streak,
        };
    }

    /// <summary>The shoes and bikes of the athlete's profile, active ones first, then by distance.</summary>
    internal static IReadOnlyList<TrainingGear> ReadGear(string athleteJson)
    {
        var gear = new List<TrainingGear>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(athleteJson);
            foreach ((string property, bool isShoe) in new[] { ("shoes", true), ("bikes", false) })
            {
                if (!document.RootElement.TryGetProperty(property, out JsonElement list) || list.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement item in list.EnumerateArray())
                {
                    string? name = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                    double distance = item.TryGetProperty("distance", out JsonElement d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
                    bool retired = item.TryGetProperty("retired", out JsonElement r) && r.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        gear.Add(new TrainingGear(name, distance, isShoe, retired));
                    }
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return gear.OrderBy(g => g.Retired).ThenByDescending(g => g.DistanceMeters).ToList();
    }

    private static double? Average((string Day, double Value)[] values, string fromDay, string toDay)
    {
        double[] window = values
            .Where(v => string.CompareOrdinal(v.Day, fromDay) >= 0 && string.CompareOrdinal(v.Day, toDay) <= 0)
            .Select(v => v.Value).ToArray();
        return window.Length == 0 ? null : window.Average();
    }
}

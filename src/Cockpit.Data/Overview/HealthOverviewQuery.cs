using Cockpit.Core.Collection;
using Cockpit.Core.Overview;
using Cockpit.Data.Documents;
using Cockpit.Data.Repositories;

namespace Cockpit.Data.Overview;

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
    private readonly ISyncRunStore _runs;
    private readonly TimeProvider _time;

    /// <summary>Creates the query.</summary>
    public HealthOverviewQuery(IHealthDailyRepository daily, ISyncRunStore runs, TimeProvider time)
    {
        _daily = daily;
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
        SleepSummary? sleep = night is null ? null : new SleepSummary(night.Day, night.SleepMinutes!.Value)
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
        IReadOnlyList<DailyPoint<int?>> week = DayKey.Range(DayKey.AddDays(today, -(SleepRules.WeekNights - 1)), today)
            .Select(d => new DailyPoint<int?>(d, byDay.TryGetValue(d, out HealthDailyDocument? doc) ? doc.SleepMinutes : null))
            .ToList();

        return new HealthOverview(lastSuccess, metrics, sleep) { SleepWeek = week };
    }

    private static double? Average((string Day, double Value)[] values, string fromDay, string toDay)
    {
        double[] window = values
            .Where(v => string.CompareOrdinal(v.Day, fromDay) >= 0 && string.CompareOrdinal(v.Day, toDay) <= 0)
            .Select(v => v.Value).ToArray();
        return window.Length == 0 ? null : window.Average();
    }
}

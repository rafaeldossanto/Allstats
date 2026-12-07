using System.Text.Json;
using Allstats.Core.Collection;
using Allstats.Core.Config;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;
using Allstats.Sources.Health.Api;
using Allstats.Sources.Health.Auth;

namespace Allstats.Sources.Health;

/// <summary>
/// Reads everything the Google Health API gives under the Allstats's three read-only scopes, every two hours (the list is
/// <see cref="HealthCatalog"/>):
/// <list type="bullet">
/// <item><c>dailyRollUp</c> of every type that has one, into <c>health_rollups_daily</c> (steps, distance, calories, heart rate,
/// weight, body fat…).</item>
/// <item><c>rollUp</c> in 5-minute windows of the minute- and second-level streams, into <c>health_intraday</c> (heart rate as
/// minimum, average and maximum; steps, distance, floors, calories, zones…).</item>
/// <item><c>dataPoints:reconcile</c> of the point types, kept whole and encrypted in <c>health_points</c> (sleep with its stages,
/// workouts, daily summaries such as resting heart rate and HRV, measurements such as weight and SpO2 minute by minute).</item>
/// <item>From those, the eight metrics of the Saúde screen into <c>health_daily</c>, as before.</item>
/// </list>
/// The first run (no earlier success) reads 90 days; later runs read from the last success, never fewer than 7 days, so late
/// syncs of the watch are picked up. Each read covers whole local days and replaces them. A metric a day has no value for keeps
/// whatever is already stored in <c>health_daily</c>; a day with no data is not written.
/// <para>
/// No token and a first run means "not configured"; a token that Google refused (or none after a login existed) means
/// "sign in again" (<see cref="CollectorErrorKind.Unauthorized"/>) and the dashboard keeps working with the stored data.
/// A 429 or a network failure keeps what was read so far, then ends the run with that error.
/// </para>
/// </summary>
internal sealed class HealthCollector : ICollector
{
    /// <summary>Days read on the first run (the API's range limit for most roll-ups).</summary>
    public const int FirstRunDays = 90;

    /// <summary>The fewest days re-read on a later run.</summary>
    public const int MinimumRefreshDays = 7;

    private readonly GoogleHealthClient _client;
    private readonly GoogleAccessTokenProvider _tokens;
    private readonly IHealthDailyRepository _daily;
    private readonly IHealthRollupRepository _rollups;
    private readonly IHealthIntradayRepository _intraday;
    private readonly IHealthPointRepository _points;
    private readonly ISyncRunStore _runs;

    /// <summary>Creates the collector.</summary>
    public HealthCollector(
        GoogleHealthClient client,
        GoogleAccessTokenProvider tokens,
        IHealthDailyRepository daily,
        IHealthRollupRepository rollups,
        IHealthIntradayRepository intraday,
        IHealthPointRepository points,
        ISyncRunStore runs)
    {
        _client = client;
        _tokens = tokens;
        _daily = daily;
        _rollups = rollups;
        _intraday = intraday;
        _points = points;
        _runs = runs;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.Health;

    /// <inheritdoc />
    public TimeSpan DefaultInterval { get; } = SourceDefaults.Interval(SourceIds.Health);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceId, cancellationToken).ConfigureAwait(false);
        try
        {
            _tokens.ReadClient();
        }
        catch (OAuthException ex)
        {
            throw new CollectorException(CollectorErrorKind.NotConfigured, ex.Message);
        }

        if (!_tokens.HasRefreshToken)
        {
            throw lastSuccess is null
                ? new CollectorException(CollectorErrorKind.NotConfigured, "Entre com a conta do Google nas Configurações para ler a saúde.")
                : new CollectorException(CollectorErrorKind.Unauthorized, GoogleOAuthClient.SignInAgainMessage);
        }

        DateOnly today = DayKey.Parse(context.Today);
        int days = DaysToRead(lastSuccess, today, context.Time);
        DateOnly from = today.AddDays(1 - days);

        var read = new RunResults();
        var unavailable = new List<string>();
        CollectorException? stopped = null;

        // One step per read. The metrics of the Saúde screen come first, so a stop half-way still updates the screen. A refused
        // screen metric is skipped and named in the final message; any other refused type is skipped quietly. A stop-everything
        // error (login gone, 429, network) ends the loop but keeps what was already read.
        foreach (Step step in Steps(from, today, context))
        {
            try
            {
                await step.Read(read, cancellationToken).ConfigureAwait(false);
            }
            catch (MetricUnavailableException)
            {
                if (step.ScreenLabel is not null)
                {
                    unavailable.Add(step.ScreenLabel);
                }
            }
            catch (CollectorException ex) when (ex.Kind is CollectorErrorKind.RateLimited or CollectorErrorKind.Network
                || (ex.Kind == CollectorErrorKind.ProviderError && read.Any))
            {
                stopped = ex;
                break;
            }
        }

        int written = await WriteDailyAsync(read, from, context, cancellationToken).ConfigureAwait(false);
        written += await _rollups.UpsertAsync(read.Rollups.Values, cancellationToken).ConfigureAwait(false);
        written += await _intraday.UpsertAsync(
            read.Windows.Select(w => new HealthIntradayDocument { DataType = w.Key.DataType, Day = w.Key.Day, Windows = w.Value.OrderBy(x => x.Start).ToList() }).ToList(),
            cancellationToken).ConfigureAwait(false);
        written += await _points.UpsertAsync(
            read.Points.Select(p => new HealthPointsData(p.Key.DataType, p.Key.Day, p.Value)).ToList(),
            cancellationToken).ConfigureAwait(false);

        if (stopped is not null)
        {
            throw stopped;
        }

        if (unavailable.Count > 0)
        {
            throw new CollectorException(
                CollectorErrorKind.ProviderError,
                "O Google recusou a leitura de: " + string.Join(", ", unavailable) + ". Confira as permissões concedidas no login.");
        }

        return written;
    }

    /// <summary>The reads of one run, in order: the screen metrics first, then everything else in the catalog.</summary>
    private IEnumerable<Step> Steps(DateOnly from, DateOnly today, CollectionContext context)
    {
        IEnumerable<Step> daily = HealthCatalog.Rollups.Select(type => new Step(
            type.ScreenLabel, (read, ct) => ReadDailyRollupsAsync(type, from, today, read, ct)));
        IEnumerable<Step> points = HealthCatalog.Points.Select(type => new Step(
            type.ScreenLabel, (read, ct) => ReadPointsAsync(type, from, today, context.Time, read, ct)));
        IEnumerable<Step> intraday = HealthCatalog.Rollups.Where(t => t.Intraday).Select(type => new Step(
            null, (read, ct) => ReadIntradayAsync(type, from, context, read, ct)));

        List<Step> all = [.. daily, .. points, .. intraday];
        return all.Where(s => s.ScreenLabel is not null).Concat(all.Where(s => s.ScreenLabel is null));
    }

    /// <summary><c>dailyRollUp</c> in chunks of the type's range limit; one document per day that has a value.</summary>
    private async Task ReadDailyRollupsAsync(HealthRollupType type, DateOnly from, DateOnly today, RunResults read, CancellationToken cancellationToken)
    {
        var json = new List<JsonElement>();
        for (DateOnly start = from; start <= today; start = start.AddDays(type.MaxDays))
        {
            DateOnly end = Min(start.AddDays(type.MaxDays - 1), today);
            json.AddRange(await _client.DailyRollUpAsync(type.DataType, start, end, cancellationToken).ConfigureAwait(false));
        }

        read.DailyJson[type.DataType] = json;
        foreach (JsonElement rollup in json)
        {
            if (HealthMapper.TryRollupDay(rollup, out string day) && HealthMapper.TryValue(rollup, out JsonElement value))
            {
                read.Rollups[(type.DataType, day)] = new HealthRollupDocument { DataType = type.DataType, Day = day, Values = HealthBson.FromJson(value) };
            }
        }
    }

    /// <summary>
    /// <c>rollUp</c> in 5-minute windows from local midnight of the first day up to now, in chunks of the type's range limit that end
    /// at local midnights (cut short when a 25-hour day would pass the limit). Windows are grouped by the local day they start on.
    /// </summary>
    private async Task ReadIntradayAsync(HealthRollupType type, DateOnly from, CollectionContext context, RunResults read, CancellationToken cancellationToken)
    {
        TimeZoneInfo zone = context.Time.LocalTimeZone;
        DateTimeOffset now = context.Time.GetUtcNow();
        TimeSpan limit = TimeSpan.FromDays(type.MaxDays);
        var windows = new Dictionary<string, List<HealthIntradayWindow>>(StringComparer.Ordinal);
        DateOnly chunkEnd = from;
        for (DateTimeOffset start = LocalMidnight(from, zone); start < now;)
        {
            chunkEnd = chunkEnd.AddDays(type.MaxDays);
            DateTimeOffset end = LocalMidnight(chunkEnd, zone);
            end = end - start > limit ? start + limit : end; // a day with 25 hours would pass the limit
            end = end < now ? end : now;
            IReadOnlyList<JsonElement> json = await _client
                .RollUpAsync(type.DataType, start, end, TimeSpan.FromSeconds(HealthCatalog.IntradayWindowSeconds), cancellationToken)
                .ConfigureAwait(false);
            foreach (JsonElement rollup in json)
            {
                if (HealthMapper.TryWindow(rollup, out DateTimeOffset windowStart, out DateTimeOffset windowEnd)
                    && HealthMapper.TryValue(rollup, out JsonElement value))
                {
                    string local = DayKey.Of(windowStart, context.Time);
                    if (!windows.TryGetValue(local, out List<HealthIntradayWindow>? list))
                    {
                        windows[local] = list = [];
                    }

                    list.Add(new HealthIntradayWindow { Start = windowStart.ToUniversalTime(), End = windowEnd.ToUniversalTime(), Values = HealthBson.FromJson(value) });
                }
            }

            start = end;
        }

        foreach ((string day, List<HealthIntradayWindow> list) in windows)
        {
            read.Windows[(type.DataType, day)] = list;
        }
    }

    /// <summary>
    /// <c>dataPoints:reconcile</c> (one merged stream, no double counting) filtered by the type's civil field over whole days. Points are
    /// grouped by that same civil day. When the page limit cut the read short, the last day may be incomplete and is not kept.
    /// </summary>
    private async Task ReadPointsAsync(HealthPointType type, DateOnly from, DateOnly today, TimeProvider time, RunResults read, CancellationToken cancellationToken)
    {
        PointList list = await _client
            .ListAsync(type.DataType, DateFilter(type.FilterField, from, today), type.PageSize, reconcile: true, cancellationToken)
            .ConfigureAwait(false);

        read.PointJson[type.DataType] = list.Points;
        var byDay = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (JsonElement point in list.Points)
        {
            if (HealthMapper.TryPointDay(point, type.Kind, time, out string day))
            {
                if (!byDay.TryGetValue(day, out List<string>? group))
                {
                    byDay[day] = group = [];
                }

                group.Add(point.GetRawText());
            }
        }

        if (!list.Complete && byDay.Count > 0)
        {
            byDay.Remove(byDay.Keys.Max(StringComparer.Ordinal)!);
        }

        foreach ((string day, List<string> group) in byDay)
        {
            read.Points[(type.DataType, day)] = group;
        }
    }

    /// <summary>Maps the screen metrics into <c>health_daily</c>, merged with what is stored. Returns the number of days written.</summary>
    private async Task<int> WriteDailyAsync(RunResults read, DateOnly from, CollectionContext context, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, HealthDailyDocument>(StringComparer.Ordinal);
        void Apply(Dictionary<string, double> metric, Func<HealthDailyDocument, double, HealthDailyDocument> apply)
        {
            foreach ((string day, double value) in metric)
            {
                values[day] = apply(values.GetValueOrDefault(day) ?? new HealthDailyDocument { Day = day }, value);
            }
        }

        IEnumerable<JsonElement> Daily(string type) => read.DailyJson.GetValueOrDefault(type) ?? [];
        IEnumerable<JsonElement> Points(string type) => read.PointJson.GetValueOrDefault(type) ?? [];

        Apply(HealthMapper.Steps(Daily(HealthMapper.DataTypes.Steps)), (d, v) => d with { Steps = (int)Math.Round(v) });
        Apply(HealthMapper.DistanceKm(Daily(HealthMapper.DataTypes.Distance)), (d, v) => d with { DistanceKm = v });
        Apply(HealthMapper.ActiveZoneMinutes(Daily(HealthMapper.DataTypes.ActiveZoneMinutes)), (d, v) => d with { ActiveZoneMinutes = (int)Math.Round(v) });
        Apply(HealthMapper.WeightKg(Daily(HealthMapper.DataTypes.Weight)), (d, v) => d with { WeightKg = v });
        Apply(HealthMapper.RestingHeartRate(Points(HealthMapper.DataTypes.RestingHeartRate)), (d, v) => d with { RestingHeartRate = (int)Math.Round(v) });
        Apply(HealthMapper.HeartRateVariability(Points(HealthMapper.DataTypes.HeartRateVariability)), (d, v) => d with { HeartRateVariabilityMs = v });
        Apply(HealthMapper.Spo2(Points(HealthMapper.DataTypes.OxygenSaturation)), (d, v) => d with { Spo2Percent = v });
        Apply(HealthMapper.SleepMinutes(Points(HealthMapper.DataTypes.Sleep), context.Time), (d, v) => d with { SleepMinutes = (int)Math.Round(v) });
        foreach ((string day, HealthMapper.SleepDetail sleep) in HealthMapper.MainSleep(Points(HealthMapper.DataTypes.Sleep), context.Time))
        {
            values[day] = (values.GetValueOrDefault(day) ?? new HealthDailyDocument { Day = day }) with
            {
                SleepStart = sleep.Start,
                SleepEnd = sleep.End,
                SleepInBedMinutes = sleep.InBedMinutes,
                SleepDeepMinutes = sleep.DeepMinutes,
                SleepLightMinutes = sleep.LightMinutes,
                SleepRemMinutes = sleep.RemMinutes,
                SleepAwakeMinutes = sleep.AwakeMinutes,
                SleepToFallAsleepMinutes = sleep.MinutesToFallAsleep,
            };
        }

        if (values.Count == 0)
        {
            return 0;
        }

        IReadOnlyList<HealthDailyDocument> existing = await _daily.GetRangeAsync(DayKey.ToText(from), context.Today, cancellationToken).ConfigureAwait(false);
        Dictionary<string, HealthDailyDocument> stored = existing.ToDictionary(d => d.Day, StringComparer.Ordinal);
        List<HealthDailyDocument> merged = values.Values
            .OrderBy(d => d.Day, StringComparer.Ordinal)
            .Select(d => stored.TryGetValue(d.Day, out HealthDailyDocument? old) ? Merge(old, d) : d)
            .ToList();
        return await _daily.UpsertAsync(merged, cancellationToken).ConfigureAwait(false);
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    /// <summary>The UTC instant of local midnight (or the first valid time after it, on a day that skips midnight).</summary>
    private static DateTimeOffset LocalMidnight(DateOnly day, TimeZoneInfo zone)
    {
        DateTime local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static int DaysToRead(DateTimeOffset? lastSuccess, DateOnly today, TimeProvider time)
    {
        if (lastSuccess is null)
        {
            return FirstRunDays;
        }

        DateOnly last = DayKey.Parse(DayKey.Of(lastSuccess.Value, time));
        int sinceLast = today.DayNumber - last.DayNumber + 2;
        return Math.Clamp(sinceLast, MinimumRefreshDays, FirstRunDays);
    }

    /// <summary><c>field &gt;= "from" AND field &lt; "day after to"</c> (the filter language has only these comparisons and AND).</summary>
    private static string DateFilter(string field, DateOnly from, DateOnly toInclusive) =>
        $"{field} >= \"{DayKey.ToText(from)}\" AND {field} < \"{DayKey.ToText(toInclusive.AddDays(1))}\"";

    /// <summary>The fresh values win; a metric the fresh read did not have keeps the stored one.</summary>
    private static HealthDailyDocument Merge(HealthDailyDocument old, HealthDailyDocument fresh) => fresh with
    {
        Steps = fresh.Steps ?? old.Steps,
        ActiveZoneMinutes = fresh.ActiveZoneMinutes ?? old.ActiveZoneMinutes,
        RestingHeartRate = fresh.RestingHeartRate ?? old.RestingHeartRate,
        HeartRateVariabilityMs = fresh.HeartRateVariabilityMs ?? old.HeartRateVariabilityMs,
        Spo2Percent = fresh.Spo2Percent ?? old.Spo2Percent,
        SleepMinutes = fresh.SleepMinutes ?? old.SleepMinutes,
        SleepStart = fresh.SleepStart ?? old.SleepStart,
        SleepEnd = fresh.SleepEnd ?? old.SleepEnd,
        SleepInBedMinutes = fresh.SleepInBedMinutes ?? old.SleepInBedMinutes,
        SleepDeepMinutes = fresh.SleepDeepMinutes ?? old.SleepDeepMinutes,
        SleepLightMinutes = fresh.SleepLightMinutes ?? old.SleepLightMinutes,
        SleepRemMinutes = fresh.SleepRemMinutes ?? old.SleepRemMinutes,
        SleepAwakeMinutes = fresh.SleepAwakeMinutes ?? old.SleepAwakeMinutes,
        SleepToFallAsleepMinutes = fresh.SleepToFallAsleepMinutes ?? old.SleepToFallAsleepMinutes,
        WeightKg = fresh.WeightKg ?? old.WeightKg,
        DistanceKm = fresh.DistanceKm ?? old.DistanceKm,
    };

    /// <summary>One read of the run. <see cref="ScreenLabel"/> names a metric of the Saúde screen in error messages.</summary>
    private sealed record Step(string? ScreenLabel, Func<RunResults, CancellationToken, Task> Read);

    /// <summary>What the run has read so far, keyed by (data type, local day).</summary>
    private sealed class RunResults
    {
        public Dictionary<string, IReadOnlyList<JsonElement>> DailyJson { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, IReadOnlyList<JsonElement>> PointJson { get; } = new(StringComparer.Ordinal);

        public Dictionary<(string DataType, string Day), HealthRollupDocument> Rollups { get; } = [];

        public Dictionary<(string DataType, string Day), List<HealthIntradayWindow>> Windows { get; } = [];

        public Dictionary<(string DataType, string Day), List<string>> Points { get; } = [];

        /// <summary>Whether any read returned something.</summary>
        public bool Any => Rollups.Count > 0 || Windows.Count > 0 || Points.Count > 0;
    }
}

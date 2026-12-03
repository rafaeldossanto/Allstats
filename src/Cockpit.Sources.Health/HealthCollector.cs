using Cockpit.Core.Collection;
using Cockpit.Core.Config;
using Cockpit.Data.Documents;
using Cockpit.Data.Repositories;
using Cockpit.Sources.Health.Api;
using Cockpit.Sources.Health.Auth;

namespace Cockpit.Sources.Health;

/// <summary>
/// Reads the health metrics from the Google Health API every two hours and keeps them in <c>health_daily</c>.
/// <list type="bullet">
/// <item><c>dailyRollUp</c> (one-day windows): steps, distance, active zone minutes and weight.</item>
/// <item>The <c>dataPoints</c> list with a date filter: resting heart rate, heart rate variability and SpO2 (their daily types
/// have no roll-up in the docs) and sleep (<c>:reconcile</c>, minutes asleep summed per local day of waking up).</item>
/// </list>
/// The first run (no earlier success) reads 90 days; later runs read from the last success, never fewer than 7 days, so late
/// syncs of the watch are picked up. The day is the local civil date the API reports. A metric a day has no value for keeps
/// whatever is already stored; a day with no metric at all is not written.
/// <para>
/// No token and a first run means "not configured"; a token that Google refused (or none after a login existed) means
/// "sign in again" (<see cref="CollectorErrorKind.Unauthorized"/>) and the dashboard keeps working with the stored data.
/// A 429 or a network failure keeps what was read so far, then ends the run with that error.
/// </para>
/// </summary>
internal sealed class HealthCollector : ICollector
{
    /// <summary>Days read on the first run (the API's range limit for these types).</summary>
    public const int FirstRunDays = 90;

    /// <summary>The fewest days re-read on a later run.</summary>
    public const int MinimumRefreshDays = 7;

    private readonly GoogleHealthClient _client;
    private readonly GoogleAccessTokenProvider _tokens;
    private readonly IHealthDailyRepository _daily;
    private readonly ISyncRunStore _runs;

    /// <summary>Creates the collector.</summary>
    public HealthCollector(GoogleHealthClient client, GoogleAccessTokenProvider tokens, IHealthDailyRepository daily, ISyncRunStore runs)
    {
        _client = client;
        _tokens = tokens;
        _daily = daily;
        _runs = runs;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.Health;

    /// <inheritdoc />
    public TimeSpan DefaultInterval { get; } = TimeSpan.FromHours(2);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset? lastSuccess = await _runs.GetLastSuccessAsync(SourceId, cancellationToken).ConfigureAwait(false);
        try
        {
            _tokens.ReadClient();
        }
        catch (GoogleAuthException ex)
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

        var values = new Dictionary<string, HealthDailyDocument>(StringComparer.Ordinal);
        var unavailable = new List<string>();
        CollectorException? stopped = null;

        // One step per metric. A refused metric is skipped (and named in the final message); a stop-everything error
        // (login gone, 429, network) ends the loop but keeps what was already read.
        (string Name, Func<Task<Dictionary<string, double>>> Read, Func<HealthDailyDocument, double, HealthDailyDocument> Apply)[] steps =
        [
            ("passos", async () => HealthMapper.Steps(await _client.DailyRollUpAsync(HealthMapper.DataTypes.Steps, from, today, cancellationToken)), (d, v) => d with { Steps = (int)Math.Round(v) }),
            ("distância", async () => HealthMapper.DistanceKm(await _client.DailyRollUpAsync(HealthMapper.DataTypes.Distance, from, today, cancellationToken)), (d, v) => d with { DistanceKm = v }),
            ("minutos em zona ativa", async () => HealthMapper.ActiveZoneMinutes(await _client.DailyRollUpAsync(HealthMapper.DataTypes.ActiveZoneMinutes, from, today, cancellationToken)), (d, v) => d with { ActiveZoneMinutes = (int)Math.Round(v) }),
            ("peso", async () => HealthMapper.WeightKg(await _client.DailyRollUpAsync(HealthMapper.DataTypes.Weight, from, today, cancellationToken)), (d, v) => d with { WeightKg = v }),
            ("FC de repouso", async () => HealthMapper.RestingHeartRate(await _client.ListAsync(HealthMapper.DataTypes.RestingHeartRate, DateFilter("daily_resting_heart_rate.date", from, today), 100, reconcile: false, cancellationToken)), (d, v) => d with { RestingHeartRate = (int)Math.Round(v) }),
            ("VFC", async () => HealthMapper.HeartRateVariability(await _client.ListAsync(HealthMapper.DataTypes.HeartRateVariability, DateFilter("daily_heart_rate_variability.date", from, today), 100, reconcile: false, cancellationToken)), (d, v) => d with { HeartRateVariabilityMs = v }),
            ("SpO2", async () => HealthMapper.Spo2(await _client.ListAsync(HealthMapper.DataTypes.OxygenSaturation, DateFilter("daily_oxygen_saturation.date", from, today), 100, reconcile: false, cancellationToken)), (d, v) => d with { Spo2Percent = v }),
            ("sono", async () => HealthMapper.SleepMinutes(await _client.ListAsync(HealthMapper.DataTypes.Sleep, DateFilter("sleep.interval.civil_end_time", from, today), 25, reconcile: true, cancellationToken), context.Time), (d, v) => d with { SleepMinutes = (int)Math.Round(v) }),
        ];

        foreach ((string name, Func<Task<Dictionary<string, double>>> read, Func<HealthDailyDocument, double, HealthDailyDocument> apply) in steps)
        {
            try
            {
                foreach ((string day, double value) in await read().ConfigureAwait(false))
                {
                    values[day] = apply(values.GetValueOrDefault(day) ?? new HealthDailyDocument { Day = day }, value);
                }
            }
            catch (MetricUnavailableException)
            {
                unavailable.Add(name);
            }
            catch (CollectorException ex) when (ex.Kind is CollectorErrorKind.RateLimited or CollectorErrorKind.Network
                || (ex.Kind == CollectorErrorKind.ProviderError && values.Count > 0))
            {
                stopped = ex;
                break;
            }
        }

        int written = 0;
        if (values.Count > 0)
        {
            IReadOnlyList<HealthDailyDocument> existing = await _daily.GetRangeAsync(DayKey.ToText(from), context.Today, cancellationToken).ConfigureAwait(false);
            Dictionary<string, HealthDailyDocument> stored = existing.ToDictionary(d => d.Day, StringComparer.Ordinal);
            List<HealthDailyDocument> merged = values.Values
                .OrderBy(d => d.Day, StringComparer.Ordinal)
                .Select(d => stored.TryGetValue(d.Day, out HealthDailyDocument? old) ? Merge(old, d) : d)
                .ToList();
            written = await _daily.UpsertAsync(merged, cancellationToken).ConfigureAwait(false);
        }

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
        WeightKg = fresh.WeightKg ?? old.WeightKg,
        DistanceKm = fresh.DistanceKm ?? old.DistanceKm,
    };
}

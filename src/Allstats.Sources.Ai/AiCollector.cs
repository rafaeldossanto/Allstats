using Allstats.Core.Collection;
using Allstats.Data.Documents;
using Allstats.Data.Repositories;

namespace Allstats.Sources.Ai;

/// <summary>
/// Collects AI usage: the account limits, the tokens of the 5-hour and weekly windows and of the billing cycle, the
/// subscription, and the tokens per day. It writes <c>ai_status</c> (one document per provider) and <c>ai_daily</c>
/// (one per provider and day). The first run after the app starts also writes the 30 days before today, and every
/// later run rewrites yesterday and today; all of it is upserts, so repeating is harmless.
/// </summary>
public sealed class AiCollector : ICollector
{
    /// <summary>How many days before today the first run writes.</summary>
    public const int BackfillDays = 30;

    private readonly IAiUsageSource _source;
    private readonly AiDataImporter _importer;
    private readonly IAiDailyRepository _daily;
    private readonly IAiStatusRepository _status;
    private bool _backfilled;

    /// <summary>Creates the collector.</summary>
    public AiCollector(IAiUsageSource source, AiDataImporter importer, IAiDailyRepository daily, IAiStatusRepository status)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(importer);
        ArgumentNullException.ThrowIfNull(daily);
        ArgumentNullException.ThrowIfNull(status);
        _source = source;
        _importer = importer;
        _daily = daily;
        _status = status;
    }

    /// <inheritdoc />
    public string SourceId => SourceIds.Ai;

    /// <inheritdoc />
    public TimeSpan DefaultInterval => SourceDefaults.Interval(SourceIds.Ai);

    /// <inheritdoc />
    public async Task<int> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        await _importer.EnsureImportedAsync(cancellationToken).ConfigureAwait(false);

        AiUsageSnapshot snapshot;
        try
        {
            snapshot = await _source.ReadAsync(new AiUsageRequest(context.Time, _backfilled ? 1 : BackfillDays), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or CollectorException))
        {
            throw new CollectorException(CollectorErrorKind.ProviderError, "Não foi possível ler o uso de IA.");
        }

        DateTimeOffset now = context.Time.GetUtcNow();
        int written = await WriteAsync(snapshot, now, cancellationToken).ConfigureAwait(false);
        if (snapshot.Providers.Count > 0)
        {
            _backfilled = true;
        }

        if (snapshot.FailedProviders.Count > 0)
        {
            throw new CollectorException(
                CollectorErrorKind.ProviderError,
                "Não foi possível ler: " + string.Join(", ", snapshot.FailedProviders) + ".");
        }

        return written;
    }

    private async Task<int> WriteAsync(AiUsageSnapshot snapshot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (snapshot.Providers.Count == 0)
        {
            return 0; // No AI installed: nothing to write, and not an error.
        }

        List<AiStatusDocument> statuses = snapshot.Providers.Select(p => ToStatus(p, now)).ToList();
        List<AiDailyDocument> days = snapshot.Providers.SelectMany(ToDays).ToList();
        try
        {
            int written = await _status.UpsertAsync(statuses, cancellationToken).ConfigureAwait(false);
            written += await _daily.UpsertAsync(days, cancellationToken).ConfigureAwait(false);
            return written;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or CollectorException))
        {
            throw new CollectorException(CollectorErrorKind.Unexpected, "Não foi possível gravar o uso de IA.");
        }
    }

    private static AiStatusDocument ToStatus(AiProviderUsage usage, DateTimeOffset now) => new()
    {
        Provider = usage.ProviderId,
        FiveHourPercent = usage.FiveHour?.PercentUsed,
        FiveHourResetsAt = usage.FiveHour?.ResetsAt,
        WeeklyPercent = usage.Weekly?.PercentUsed,
        WeeklyResetsAt = usage.Weekly?.ResetsAt,
        FiveHourTokens = usage.FiveHourTokens,
        WeekTokens = usage.WeekTokens,
        CycleTokens = usage.Subscription?.CycleTokens,
        SubscriptionName = usage.Subscription?.Plan,
        SubscriptionPrice = usage.Subscription?.Price,
        Currency = usage.Subscription?.Currency,
        CycleStart = usage.Subscription?.CycleStart,
        CycleEnd = usage.Subscription?.CycleEnd,
        CostPerMillionTokens = usage.Subscription?.CostPerMillionTokens,
        UpdatedAt = now,
    };

    private static IEnumerable<AiDailyDocument> ToDays(AiProviderUsage usage) =>
        usage.Days.Select(day => new AiDailyDocument
        {
            Provider = usage.ProviderId,
            Day = day.Day,
            InputTokens = day.Tokens.Input,
            OutputTokens = day.Tokens.Output,
            CacheReadTokens = day.Tokens.CacheRead,
            CacheWriteTokens = day.Tokens.CacheWrite,
            TotalTokens = day.Tokens.Total,
        });
}

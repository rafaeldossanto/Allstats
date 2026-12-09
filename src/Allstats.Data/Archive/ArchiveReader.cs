using System.Runtime.CompilerServices;
using Allstats.Data.Documents;
using MongoDB.Driver;

namespace Allstats.Data.Archive;

/// <summary>A capped list: the items and whether more matched than were returned.</summary>
/// <typeparam name="T">The item.</typeparam>
/// <param name="Items">The items, at most the requested limit.</param>
/// <param name="Truncated">Whether more items matched.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, bool Truncated);

/// <summary>
/// Read-only queries over the stored documents, for readers that present the archive as it is (the MCP server).
/// Encrypted fields come back still encrypted, so the caller decides how to handle a value that does not decrypt.
/// Nothing here writes, creates indexes or touches <c>meta</c>.
/// </summary>
public sealed class ArchiveReader
{
    private readonly AllstatsDatabase _database;

    /// <summary>Creates the reader.</summary>
    public ArchiveReader(AllstatsDatabase database)
    {
        _database = database;
    }

    /// <summary>Transactions from <paramref name="fromDay"/> to <paramref name="toDay"/>, newest first, optionally of one account.</summary>
    public Task<Page<FinanceTransactionDocument>> TransactionsAsync(string fromDay, string toDay, string? accountId, int limit, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<FinanceTransactionDocument> f = Builders<FinanceTransactionDocument>.Filter;
        FilterDefinition<FinanceTransactionDocument> filter = f.And(f.Gte(x => x.Date, fromDay), f.Lte(x => x.Date, toDay));
        if (accountId is not null)
        {
            filter = f.And(filter, f.Eq(x => x.AccountId, accountId));
        }

        return PageAsync(
            _database.Collection<FinanceTransactionDocument>(CollectionNames.FinanceTransactions)
                .Find(filter).SortByDescending(x => x.Date).ThenBy(x => x.ProviderId),
            limit,
            cancellationToken);
    }

    /// <summary>Availability checks since <paramref name="since"/>, newest first, optionally of one site.</summary>
    public Task<Page<SiteCheckDocument>> SiteChecksAsync(DateTimeOffset since, string? site, int limit, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<SiteCheckDocument> f = Builders<SiteCheckDocument>.Filter;
        FilterDefinition<SiteCheckDocument> filter = f.Gte(x => x.At, since);
        if (site is not null)
        {
            filter = f.And(filter, f.Eq(x => x.Site, site));
        }

        return PageAsync(
            _database.Collection<SiteCheckDocument>(CollectionNames.SitesChecks).Find(filter).SortByDescending(x => x.At),
            limit,
            cancellationToken);
    }

    /// <summary>
    /// Strava activities whose local day is in the range, newest first, without the raw JSON (<see
    /// cref="StravaActivityDocument.SummaryCipher"/> empty, <see cref="StravaActivityDocument.DetailCipher"/> <c>null</c>):
    /// lists and totals never use it, and a long range would load every activity's detail. <see cref="StravaActivityAsync"/>
    /// reads one activity whole.
    /// </summary>
    public Task<Page<StravaActivityDocument>> StravaActivitiesAsync(string fromDay, string toDay, int limit, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<StravaActivityDocument> f = Builders<StravaActivityDocument>.Filter;
        return PageAsync(
            _database.Collection<StravaActivityDocument>(CollectionNames.StravaActivities)
                .Find(f.And(f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
                .Project<StravaActivityDocument>(Builders<StravaActivityDocument>.Projection.Exclude(x => x.SummaryCipher).Exclude(x => x.DetailCipher))
                .SortByDescending(x => x.Start),
            limit,
            cancellationToken);
    }

    /// <summary>One Strava activity, or <c>null</c>.</summary>
    public async Task<StravaActivityDocument?> StravaActivityAsync(long activityId, CancellationToken cancellationToken = default) =>
        await _database.Collection<StravaActivityDocument>(CollectionNames.StravaActivities)
            .Find(Builders<StravaActivityDocument>.Filter.Eq(x => x.ActivityId, activityId))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The streams of one Strava activity, or <c>null</c>.</summary>
    public async Task<StravaStreamsDocument?> StravaStreamsAsync(long activityId, CancellationToken cancellationToken = default) =>
        await _database.Collection<StravaStreamsDocument>(CollectionNames.StravaStreams)
            .Find(Builders<StravaStreamsDocument>.Filter.Eq(x => x.ActivityId, activityId))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The Strava athlete document, or <c>null</c>.</summary>
    public async Task<StravaAthleteDocument?> StravaAthleteAsync(CancellationToken cancellationToken = default) =>
        await _database.Collection<StravaAthleteDocument>(CollectionNames.StravaAthlete)
            .Find(Builders<StravaAthleteDocument>.Filter.Eq(x => x.Key, StravaAthleteDocument.SingleKey))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The raw points of one Google Health data type, day by day, oldest first, at most <paramref name="limit"/> days. The
    /// days come one at a time from the database: one day of a dense type can take megabytes, so the caller stops reading
    /// as soon as it has enough.
    /// </summary>
    public async IAsyncEnumerable<HealthPointsDocument> HealthPointsAsync(
        string dataType,
        string fromDay,
        string toDay,
        int limit,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        FilterDefinitionBuilder<HealthPointsDocument> f = Builders<HealthPointsDocument>.Filter;
        using IAsyncCursor<HealthPointsDocument> cursor = await _database.Collection<HealthPointsDocument>(CollectionNames.HealthPoints)
            .Find(f.And(f.Eq(x => x.DataType, dataType), f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)), new FindOptions { BatchSize = 1 })
            .SortBy(x => x.Day)
            .Limit(limit)
            .ToCursorAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await cursor.MoveNextAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (HealthPointsDocument document in cursor.Current)
            {
                yield return document;
            }
        }
    }

    /// <summary>The Google Health data types stored in each archive collection.</summary>
    public async Task<HealthTypes> HealthTypesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> rollups = await DistinctTypesAsync<HealthRollupDocument>(CollectionNames.HealthRollupsDaily, x => x.DataType, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> intraday = await DistinctTypesAsync<HealthIntradayDocument>(CollectionNames.HealthIntraday, x => x.DataType, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> points = await DistinctTypesAsync<HealthPointsDocument>(CollectionNames.HealthPoints, x => x.DataType, cancellationToken).ConfigureAwait(false);
        return new HealthTypes(rollups, intraday, points);
    }

    /// <summary>The newest day stored in each area, or <c>null</c> where the area is empty.</summary>
    public async Task<NewestDays> NewestDaysAsync(CancellationToken cancellationToken = default) => new(
        await NewestAsync<FinanceDailyDocument>(CollectionNames.FinanceDaily, x => x.Day, cancellationToken).ConfigureAwait(false),
        await NewestAsync<FinanceTransactionDocument>(CollectionNames.FinanceTransactions, x => x.Date, cancellationToken).ConfigureAwait(false),
        await NewestAsync<AiDailyDocument>(CollectionNames.AiDaily, x => x.Day, cancellationToken).ConfigureAwait(false),
        await NewestAsync<SitesDailyDocument>(CollectionNames.SitesDaily, x => x.Day, cancellationToken).ConfigureAwait(false),
        await NewestAsync<HealthDailyDocument>(CollectionNames.HealthDaily, x => x.Day, cancellationToken).ConfigureAwait(false),
        await NewestAsync<StravaActivityDocument>(CollectionNames.StravaActivities, x => x.Day, cancellationToken).ConfigureAwait(false));

    private static async Task<Page<T>> PageAsync<T>(IFindFluent<T, T> find, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        List<T> items = await find.Limit(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        bool truncated = items.Count > limit;
        if (truncated)
        {
            items.RemoveAt(items.Count - 1);
        }

        return new Page<T>(items, truncated);
    }

    private async Task<IReadOnlyList<string>> DistinctTypesAsync<T>(string collection, System.Linq.Expressions.Expression<Func<T, string>> field, CancellationToken cancellationToken)
    {
        IAsyncCursor<string> cursor = await _database.Collection<T>(collection)
            .DistinctAsync(field, FilterDefinition<T>.Empty, cancellationToken: cancellationToken).ConfigureAwait(false);
        List<string> types = await cursor.ToListAsync(cancellationToken).ConfigureAwait(false);
        types.Sort(StringComparer.Ordinal);
        return types;
    }

    private async Task<string?> NewestAsync<T>(string collection, System.Linq.Expressions.Expression<Func<T, object>> day, CancellationToken cancellationToken)
    {
        T? newest = await _database.Collection<T>(collection).Find(FilterDefinition<T>.Empty)
            .Sort(Builders<T>.Sort.Descending(day)).Limit(1)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return newest is null ? null : day.Compile()(newest) as string;
    }
}

/// <summary>The Google Health data types present in each archive collection.</summary>
/// <param name="Rollups">Types in <c>health_rollups_daily</c>.</param>
/// <param name="Intraday">Types in <c>health_intraday</c>.</param>
/// <param name="Points">Types in <c>health_points</c>.</param>
public sealed record HealthTypes(IReadOnlyList<string> Rollups, IReadOnlyList<string> Intraday, IReadOnlyList<string> Points);

/// <summary>The newest stored day per area (<c>yyyy-MM-dd</c>), or <c>null</c> where nothing is stored.</summary>
/// <param name="FinanceDaily">Newest balance snapshot.</param>
/// <param name="FinanceTransactions">Newest transaction.</param>
/// <param name="AiDaily">Newest AI usage day.</param>
/// <param name="SitesDaily">Newest site analytics day.</param>
/// <param name="HealthDaily">Newest health day.</param>
/// <param name="StravaActivities">Newest Strava activity day.</param>
public sealed record NewestDays(string? FinanceDaily, string? FinanceTransactions, string? AiDaily, string? SitesDaily, string? HealthDaily, string? StravaActivities);

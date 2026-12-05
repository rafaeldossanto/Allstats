using Allstats.Data.Documents;
using MongoDB.Driver;

namespace Allstats.Data.Repositories;

/// <summary>Daily AI token usage (<c>ai_daily</c>).</summary>
public interface IAiDailyRepository
{
    /// <summary>Upserts by (<c>provider</c>, <c>day</c>). Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<AiDailyDocument> days, CancellationToken cancellationToken = default);

    /// <summary>Documents from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), all providers, ascending by day.</summary>
    Task<IReadOnlyList<AiDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAiDailyRepository" />
public sealed class AiDailyRepository : RepositoryBase<AiDailyDocument>, IAiDailyRepository
{
    /// <summary>Creates the repository.</summary>
    public AiDailyRepository(AllstatsDatabase database)
        : base(database, CollectionNames.AiDaily)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<AiDailyDocument> days, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(
            days,
            d => Builders<AiDailyDocument>.Filter.And(
                Builders<AiDailyDocument>.Filter.Eq(x => x.Provider, d.Provider),
                Builders<AiDailyDocument>.Filter.Eq(x => x.Day, d.Day)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<AiDailyDocument> f = Builders<AiDailyDocument>.Filter;
        return await Collection.Find(f.And(f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Latest AI limits and subscription per provider (<c>ai_status</c>).</summary>
public interface IAiStatusRepository
{
    /// <summary>Upserts by <c>provider</c>. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<AiStatusDocument> statuses, CancellationToken cancellationToken = default);

    /// <summary>All providers' status.</summary>
    Task<IReadOnlyList<AiStatusDocument>> GetAllAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAiStatusRepository" />
public sealed class AiStatusRepository : RepositoryBase<AiStatusDocument>, IAiStatusRepository
{
    /// <summary>Creates the repository.</summary>
    public AiStatusRepository(AllstatsDatabase database)
        : base(database, CollectionNames.AiStatus)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<AiStatusDocument> statuses, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(statuses, d => Builders<AiStatusDocument>.Filter.Eq(x => x.Provider, d.Provider), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiStatusDocument>> GetAllAsync(CancellationToken cancellationToken = default) =>
        await Collection.Find(FilterDefinition<AiStatusDocument>.Empty).ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Daily site analytics (<c>sites_daily</c>).</summary>
public interface ISitesDailyRepository
{
    /// <summary>Upserts by (<c>site</c>, <c>day</c>). Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<SitesDailyDocument> days, CancellationToken cancellationToken = default);

    /// <summary>Documents from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), all sites, ascending by day.</summary>
    Task<IReadOnlyList<SitesDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISitesDailyRepository" />
public sealed class SitesDailyRepository : RepositoryBase<SitesDailyDocument>, ISitesDailyRepository
{
    /// <summary>Creates the repository.</summary>
    public SitesDailyRepository(AllstatsDatabase database)
        : base(database, CollectionNames.SitesDaily)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<SitesDailyDocument> days, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(
            days,
            d => Builders<SitesDailyDocument>.Filter.And(
                Builders<SitesDailyDocument>.Filter.Eq(x => x.Site, d.Site),
                Builders<SitesDailyDocument>.Filter.Eq(x => x.Day, d.Day)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SitesDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<SitesDailyDocument> f = Builders<SitesDailyDocument>.Filter;
        return await Collection.Find(f.And(f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Site availability checks (<c>sites_checks</c>, TTL 30 days).</summary>
public interface ISitesCheckRepository
{
    /// <summary>Upserts by (<c>site</c>, <c>at</c>). Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<SiteCheckDocument> checks, CancellationToken cancellationToken = default);

    /// <summary>Checks of all sites at or after <paramref name="since"/>, oldest first.</summary>
    Task<IReadOnlyList<SiteCheckDocument>> GetSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>The newest check of a site, or <c>null</c>.</summary>
    Task<SiteCheckDocument?> GetLatestAsync(string site, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISitesCheckRepository" />
public sealed class SitesCheckRepository : RepositoryBase<SiteCheckDocument>, ISitesCheckRepository
{
    /// <summary>Creates the repository.</summary>
    public SitesCheckRepository(AllstatsDatabase database)
        : base(database, CollectionNames.SitesChecks)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<SiteCheckDocument> checks, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(
            checks,
            d => Builders<SiteCheckDocument>.Filter.And(
                Builders<SiteCheckDocument>.Filter.Eq(x => x.Site, d.Site),
                Builders<SiteCheckDocument>.Filter.Eq(x => x.At, d.At)),
            cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SiteCheckDocument>> GetSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default) =>
        await Collection.Find(Builders<SiteCheckDocument>.Filter.Gte(x => x.At, since))
            .SortBy(x => x.At).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<SiteCheckDocument?> GetLatestAsync(string site, CancellationToken cancellationToken = default) =>
        await Collection.Find(Builders<SiteCheckDocument>.Filter.Eq(x => x.Site, site))
            .SortByDescending(x => x.At).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Daily health metrics (<c>health_daily</c>).</summary>
public interface IHealthDailyRepository
{
    /// <summary>Upserts by <c>day</c>. Returns the number submitted.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<HealthDailyDocument> days, CancellationToken cancellationToken = default);

    /// <summary>Documents from <paramref name="fromDay"/> to <paramref name="toDay"/> (both included), ascending.</summary>
    Task<IReadOnlyList<HealthDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IHealthDailyRepository" />
public sealed class HealthDailyRepository : RepositoryBase<HealthDailyDocument>, IHealthDailyRepository
{
    /// <summary>Creates the repository.</summary>
    public HealthDailyRepository(AllstatsDatabase database)
        : base(database, CollectionNames.HealthDaily)
    {
    }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyCollection<HealthDailyDocument> days, CancellationToken cancellationToken = default) =>
        UpsertManyAsync(days, d => Builders<HealthDailyDocument>.Filter.Eq(x => x.Day, d.Day), cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<HealthDailyDocument>> GetRangeAsync(string fromDay, string toDay, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<HealthDailyDocument> f = Builders<HealthDailyDocument>.Filter;
        return await Collection.Find(f.And(f.Gte(x => x.Day, fromDay), f.Lte(x => x.Day, toDay)))
            .SortBy(x => x.Day).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}

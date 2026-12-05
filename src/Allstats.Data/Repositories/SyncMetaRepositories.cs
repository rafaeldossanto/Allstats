using Allstats.Core.Collection;
using Allstats.Core.Security;
using Allstats.Data.Documents;
using MongoDB.Driver;

namespace Allstats.Data.Repositories;

/// <summary><see cref="ISyncRunStore"/> over <c>sync_runs</c> (TTL 90 days).</summary>
public sealed class SyncRunRepository : RepositoryBase<SyncRunDocument>, ISyncRunStore
{
    /// <summary>Creates the repository.</summary>
    public SyncRunRepository(AllstatsDatabase database)
        : base(database, CollectionNames.SyncRuns)
    {
    }

    /// <inheritdoc />
    public Task RecordAsync(SyncRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        var document = new SyncRunDocument
        {
            Source = run.Source,
            StartedAt = run.StartedAt,
            FinishedAt = run.FinishedAt,
            Status = run.Status,
            ErrorKind = run.ErrorKind,
            Message = run.Message,
            ItemsWritten = run.ItemsWritten,
        };
        return UpsertManyAsync(
            [document],
            d => Builders<SyncRunDocument>.Filter.And(
                Builders<SyncRunDocument>.Filter.Eq(x => x.Source, d.Source),
                Builders<SyncRunDocument>.Filter.Eq(x => x.StartedAt, d.StartedAt)),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DateTimeOffset?> GetLastSuccessAsync(string source, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<SyncRunDocument> f = Builders<SyncRunDocument>.Filter;
        SyncRunDocument? last = await Collection
            .Find(f.And(f.Eq(x => x.Source, source), f.Eq(x => x.Status, SyncRunStatus.Ok)))
            .SortByDescending(x => x.StartedAt)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return last?.FinishedAt;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SyncRun>> GetRecentAsync(string source, int count, CancellationToken cancellationToken = default)
    {
        List<SyncRunDocument> documents = await Collection
            .Find(Builders<SyncRunDocument>.Filter.Eq(x => x.Source, source))
            .SortByDescending(x => x.StartedAt)
            .Limit(Math.Max(1, count))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents
            .Select(d => new SyncRun(d.Source, d.StartedAt, d.FinishedAt, d.Status, d.ErrorKind, d.Message, d.ItemsWritten))
            .ToList();
    }

    /// <summary>Deletes every run. Used only by the demonstration seeder, on the demonstration database.</summary>
    internal Task DeleteAllAsync(CancellationToken cancellationToken) =>
        Collection.DeleteManyAsync(FilterDefinition<SyncRunDocument>.Empty, cancellationToken);
}

/// <summary><see cref="IDataKeyMarkStore"/> over <c>meta</c>.</summary>
public sealed class MetaRepository : RepositoryBase<MetaDocument>, IDataKeyMarkStore
{
    private const string DataKeyId = "dataKey";

    private readonly TimeProvider _time;

    /// <summary>Creates the repository.</summary>
    public MetaRepository(AllstatsDatabase database, TimeProvider time)
        : base(database, CollectionNames.Meta)
    {
        _time = time;
    }

    /// <inheritdoc />
    public async Task<string?> GetFingerprintAsync(CancellationToken cancellationToken = default)
    {
        MetaDocument? mark = await Collection.Find(Builders<MetaDocument>.Filter.Eq(x => x.Id, DataKeyId))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return mark?.Fingerprint;
    }

    /// <inheritdoc />
    public async Task<string> SetFingerprintIfAbsentAsync(string fingerprint, CancellationToken cancellationToken = default)
    {
        try
        {
            await Collection.InsertOneAsync(
                new MetaDocument { Id = DataKeyId, Fingerprint = fingerprint, CreatedAt = _time.GetUtcNow() },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return fingerprint;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // Someone else marked it first: that mark is the truth.
            return await GetFingerprintAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The data key mark disappeared while it was being created.");
        }
    }
}

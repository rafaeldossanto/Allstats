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
            Holder = run.Holder,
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
            .Select(d => new SyncRun(d.Source, d.StartedAt, d.FinishedAt, d.Status, d.ErrorKind, d.Message, d.ItemsWritten, d.Holder))
            .ToList();
    }

    /// <summary>Deletes every run. Used only by the demonstration seeder, on the demonstration database.</summary>
    internal Task DeleteAllAsync(CancellationToken cancellationToken) =>
        Collection.DeleteManyAsync(FilterDefinition<SyncRunDocument>.Empty, cancellationToken);
}

/// <summary><see cref="ICollectorLeaseStore"/> over <c>collector_leases</c> (one document per source).</summary>
public sealed class CollectorLeaseRepository : RepositoryBase<CollectorLeaseDocument>, ICollectorLeaseStore
{
    /// <summary>Creates the repository.</summary>
    public CollectorLeaseRepository(AllstatsDatabase database)
        : base(database, CollectionNames.CollectorLeases)
    {
    }

    /// <inheritdoc />
    public async Task<bool> TryAcquireAsync(string source, string holder, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(holder);
        FilterDefinitionBuilder<CollectorLeaseDocument> f = Builders<CollectorLeaseDocument>.Filter;
        FilterDefinition<CollectorLeaseDocument> free = f.And(
            f.Eq(x => x.Source, source),
            f.Or(f.Eq(x => x.Holder, holder), f.Lte(x => x.ExpiresAt, now)));
        UpdateDefinition<CollectorLeaseDocument> take = Builders<CollectorLeaseDocument>.Update
            .Set(x => x.Holder, holder)
            .Set(x => x.ExpiresAt, expiresAt);
        try
        {
            // Upsert: no document yet means nobody ever held it. A document held by someone else does not match the filter,
            // so the upsert tries to insert a second document with the same _id and fails with a duplicate key.
            CollectorLeaseDocument? after = await Collection.FindOneAndUpdateAsync(
                free,
                take,
                new FindOneAndUpdateOptions<CollectorLeaseDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After },
                cancellationToken).ConfigureAwait(false);
            return after is not null && string.Equals(after.Holder, holder, StringComparison.Ordinal);
        }
        catch (MongoCommandException ex) when (ex.Code == DuplicateKeyCode)
        {
            return false;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public Task ReleaseAsync(string source, string holder, CancellationToken cancellationToken = default)
    {
        FilterDefinitionBuilder<CollectorLeaseDocument> f = Builders<CollectorLeaseDocument>.Filter;
        return Collection.DeleteOneAsync(f.And(f.Eq(x => x.Source, source), f.Eq(x => x.Holder, holder)), cancellationToken);
    }

    private const int DuplicateKeyCode = 11000;
}

/// <summary>
/// <see cref="ISignOutRequestStore"/> over <c>sign_out_requests</c> (TTL 30 days), always in the owner's database
/// (<see cref="AllstatsDatabase.OwnerDatabase"/>): in demonstration mode the worker still has to see the request.
/// </summary>
public sealed class SignOutRequestRepository : ISignOutRequestStore
{
    private readonly AllstatsDatabase _database;

    /// <summary>Creates the repository.</summary>
    public SignOutRequestRepository(AllstatsDatabase database)
    {
        _database = database;
    }

    private IMongoCollection<SignOutRequestDocument> Collection =>
        _database.OwnerDatabase.GetCollection<SignOutRequestDocument>(CollectionNames.SignOutRequests);

    /// <inheritdoc />
    public async Task<string> RequestAsync(string source, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        var document = new SignOutRequestDocument
        {
            Id = Guid.NewGuid().ToString("N"),
            Source = source,
            RequestedAt = at,
            Outcome = SignOutOutcome.Pending,
        };
        await Collection.InsertOneAsync(document, cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.Id;
    }

    /// <inheritdoc />
    public async Task<SignOutRequest?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        SignOutRequestDocument? document = await Collection.Find(Builders<SignOutRequestDocument>.Filter.Eq(x => x.Id, id))
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return document is null ? null : ToRequest(document);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SignOutRequest>> PendingAsync(int limit, CancellationToken cancellationToken = default)
    {
        List<SignOutRequestDocument> documents = await Collection
            .Find(Builders<SignOutRequestDocument>.Filter.Eq(x => x.Outcome, SignOutOutcome.Pending))
            .SortBy(x => x.RequestedAt)
            .Limit(Math.Max(1, limit))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return documents.Select(ToRequest).ToList();
    }

    /// <inheritdoc />
    public Task CompleteAsync(string id, SignOutOutcome outcome, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        if (outcome == SignOutOutcome.Pending)
        {
            throw new ArgumentException("A request is completed with an outcome, not Pending.", nameof(outcome));
        }

        FilterDefinitionBuilder<SignOutRequestDocument> f = Builders<SignOutRequestDocument>.Filter;
        return Collection.UpdateOneAsync(
            f.And(f.Eq(x => x.Id, id), f.Eq(x => x.Outcome, SignOutOutcome.Pending)),
            Builders<SignOutRequestDocument>.Update.Set(x => x.Outcome, outcome).Set(x => x.CompletedAt, at),
            cancellationToken: cancellationToken);
    }

    private static SignOutRequest ToRequest(SignOutRequestDocument d) => new(d.Id, d.Source, d.RequestedAt, d.Outcome, d.CompletedAt);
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

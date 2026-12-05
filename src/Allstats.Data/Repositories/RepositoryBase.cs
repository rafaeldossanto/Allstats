using MongoDB.Driver;

namespace Allstats.Data.Repositories;

/// <summary>Shared plumbing of the repositories: collection access and batched upsert by unique key.</summary>
/// <typeparam name="TDocument">The stored document.</typeparam>
public abstract class RepositoryBase<TDocument>
{
    private readonly AllstatsDatabase _database;
    private readonly string _collectionName;

    /// <summary>Creates the base.</summary>
    protected RepositoryBase(AllstatsDatabase database, string collectionName)
    {
        _database = database;
        _collectionName = collectionName;
    }

    /// <summary>The collection of the current database.</summary>
    protected IMongoCollection<TDocument> Collection => _database.Collection<TDocument>(_collectionName);

    /// <summary>
    /// Upserts all documents in one unordered bulk write, matching each by <paramref name="keyFilter"/>.
    /// Returns how many documents were submitted (an empty batch writes nothing).
    /// </summary>
    protected async Task<int> UpsertManyAsync(
        IReadOnlyCollection<TDocument> documents,
        Func<TDocument, FilterDefinition<TDocument>> keyFilter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        if (documents.Count == 0)
        {
            return 0;
        }

        IEnumerable<ReplaceOneModel<TDocument>> models = documents.Select(
            d => new ReplaceOneModel<TDocument>(keyFilter(d), d) { IsUpsert = true });
        await Collection.BulkWriteAsync(models, new BulkWriteOptions { IsOrdered = false }, cancellationToken).ConfigureAwait(false);
        return documents.Count;
    }
}

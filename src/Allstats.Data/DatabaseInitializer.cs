using Allstats.Core.Security;

namespace Allstats.Data;

/// <summary>
/// Startup of the data layer. Call <see cref="InitializeAsync"/> once when the app starts, and again after a change of
/// database (for example when demonstration mode is toggled).
/// </summary>
public sealed class DatabaseInitializer
{
    private readonly AllstatsDatabase _database;
    private readonly DataKeyManager _dataKey;

    /// <summary>Creates the initializer.</summary>
    public DatabaseInitializer(AllstatsDatabase database, DataKeyManager dataKey)
    {
        _database = database;
        _dataKey = dataKey;
    }

    /// <summary>
    /// Creates the indexes and loads the data key (generating it only for a database that has no key mark).
    /// Idempotent. After it succeeds, repositories can encrypt and decrypt.
    /// </summary>
    /// <exception cref="DataKeyException">The vault key is missing or does not match this database.</exception>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _database.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
        await _dataKey.InitializeAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Startup of a process that writes to a database the app already created (the server worker): creates the indexes and
    /// loads the data key, which must exist and match the database's mark. It never generates a key or writes a mark.
    /// </summary>
    /// <exception cref="DataKeyException">The database has no mark, or the key is missing or different.</exception>
    public async Task InitializeExistingAsync(CancellationToken cancellationToken = default)
    {
        await _dataKey.InitializeReadOnlyAsync(cancellationToken).ConfigureAwait(false);
        await _database.EnsureIndexesAsync(cancellationToken).ConfigureAwait(false);
    }
}

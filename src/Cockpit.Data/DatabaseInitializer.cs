using Cockpit.Core.Security;

namespace Cockpit.Data;

/// <summary>
/// Startup of the data layer. Call <see cref="InitializeAsync"/> once when the app starts, and again after a change of
/// database (for example when demonstration mode is toggled).
/// </summary>
public sealed class DatabaseInitializer
{
    private readonly CockpitDatabase _database;
    private readonly DataKeyManager _dataKey;

    /// <summary>Creates the initializer.</summary>
    public DatabaseInitializer(CockpitDatabase database, DataKeyManager dataKey)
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
}

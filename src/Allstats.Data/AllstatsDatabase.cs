using Allstats.Core.Config;
using Allstats.Data.Documents;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Allstats.Data;

/// <summary>
/// The MongoDB connection of the app: the connection string comes from the vault (<see cref="SecretKey.MongoConnectionString"/>)
/// and the database name from settings (<see cref="AllstatsSettings.EffectiveDatabaseName"/>, so demonstration mode switches
/// to <c>allstats_demo</c>). The client is created lazily and rebuilt if the connection string changes; the database is
/// resolved on every access, so a settings change takes effect without restarting.
/// Call <see cref="DatabaseInitializer.InitializeAsync"/> once at startup (and after changing the database).
/// </summary>
public sealed class AllstatsDatabase
{
    private static readonly TimeSpan ServerSelectionTimeout = TimeSpan.FromSeconds(5);

    private readonly ISecretStore _secrets;
    private readonly ISettingsStore _settings;
    private readonly object _gate = new();
    private string? _clientConnection;
    private MongoClient? _client;

    /// <summary>Creates the database accessor. Nothing connects until the first use.</summary>
    public AllstatsDatabase(ISecretStore secrets, ISettingsStore settings)
    {
        MongoSetup.Register();
        _secrets = secrets;
        _settings = settings;
    }

    /// <summary>The current database.</summary>
    /// <exception cref="AllstatsConfigurationException">The connection string is not configured.</exception>
    public IMongoDatabase Database => Client.GetDatabase(_settings.Current.EffectiveDatabaseName);

    /// <summary>A typed collection of the current database.</summary>
    public IMongoCollection<T> Collection<T>(string name) => Database.GetCollection<T>(name);

    /// <summary>
    /// The owner's database (<see cref="AllstatsSettings.DatabaseName"/>), even in demonstration mode. Only what the server
    /// worker must see goes here, the sign-out requests: the worker never reads the demonstration copy.
    /// </summary>
    /// <exception cref="AllstatsConfigurationException">The connection string is not configured.</exception>
    public IMongoDatabase OwnerDatabase => Client.GetDatabase(_settings.Current.DatabaseName);

    private MongoClient Client
    {
        get
        {
            SecretValue connection = _secrets.Get(SecretKey.MongoConnectionString)
                ?? throw new AllstatsConfigurationException(
                    $"The MongoDB connection string is not configured (secret {SecretKey.MongoConnectionString}, environment variable {SecretCatalog.EnvironmentVariable(SecretKey.MongoConnectionString)}).");
            string text = connection.Reveal();
            lock (_gate)
            {
                if (_client is null || !string.Equals(_clientConnection, text, StringComparison.Ordinal))
                {
                    MongoClientSettings settings = MongoClientSettings.FromConnectionString(text);
                    settings.ServerSelectionTimeout = ServerSelectionTimeout;
                    _client = new MongoClient(settings);
                    _clientConnection = text;
                }

                return _client;
            }
        }
    }

    /// <summary>Whether the server answers a ping within the selection timeout. Never throws.</summary>
    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await Database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is MongoException or AllstatsConfigurationException or FormatException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates every index (unique keys, query indexes and the TTL indexes of <c>sites_checks</c> and <c>sync_runs</c>).
    /// Idempotent: running it again changes nothing.
    /// </summary>
    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        await CreateAsync<FinanceAccountDocument>(CollectionNames.FinanceAccounts, cancellationToken,
            Unique("providerId", Keys<FinanceAccountDocument>().Ascending(d => d.ProviderId)),
            Plain("itemId", Keys<FinanceAccountDocument>().Ascending(d => d.ItemId))).ConfigureAwait(false);

        await CreateAsync<FinanceTransactionDocument>(CollectionNames.FinanceTransactions, cancellationToken,
            Unique("providerId", Keys<FinanceTransactionDocument>().Ascending(d => d.ProviderId)),
            Plain("date", Keys<FinanceTransactionDocument>().Descending(d => d.Date)),
            Plain("accountId_date", Keys<FinanceTransactionDocument>().Ascending(d => d.AccountId).Descending(d => d.Date))).ConfigureAwait(false);

        await CreateAsync<FinanceBillDocument>(CollectionNames.FinanceBills, cancellationToken,
            Unique("providerId", Keys<FinanceBillDocument>().Ascending(d => d.ProviderId)),
            Plain("dueDate", Keys<FinanceBillDocument>().Ascending(d => d.DueDate))).ConfigureAwait(false);

        await CreateAsync<FinanceInvestmentDocument>(CollectionNames.FinanceInvestments, cancellationToken,
            Unique("providerId", Keys<FinanceInvestmentDocument>().Ascending(d => d.ProviderId))).ConfigureAwait(false);

        await CreateAsync<FinanceDailyDocument>(CollectionNames.FinanceDaily, cancellationToken,
            Unique("day", Keys<FinanceDailyDocument>().Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<AiDailyDocument>(CollectionNames.AiDaily, cancellationToken,
            Unique("provider_day", Keys<AiDailyDocument>().Ascending(d => d.Provider).Ascending(d => d.Day)),
            Plain("day", Keys<AiDailyDocument>().Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<AiStatusDocument>(CollectionNames.AiStatus, cancellationToken,
            Unique("provider", Keys<AiStatusDocument>().Ascending(d => d.Provider))).ConfigureAwait(false);

        await CreateAsync<SitesDailyDocument>(CollectionNames.SitesDaily, cancellationToken,
            Unique("site_day", Keys<SitesDailyDocument>().Ascending(d => d.Site).Ascending(d => d.Day)),
            Plain("day", Keys<SitesDailyDocument>().Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<SiteCheckDocument>(CollectionNames.SitesChecks, cancellationToken,
            Unique("site_at", Keys<SiteCheckDocument>().Ascending(d => d.Site).Descending(d => d.At)),
            new CreateIndexModel<SiteCheckDocument>(
                Keys<SiteCheckDocument>().Ascending(d => d.At),
                new CreateIndexOptions { Name = "at_ttl", ExpireAfter = SitesChecksRetention })).ConfigureAwait(false);

        await CreateAsync<HealthDailyDocument>(CollectionNames.HealthDaily, cancellationToken,
            Unique("day", Keys<HealthDailyDocument>().Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<HealthRollupDocument>(CollectionNames.HealthRollupsDaily, cancellationToken,
            Unique("dataType_day", Keys<HealthRollupDocument>().Ascending(d => d.DataType).Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<HealthIntradayDocument>(CollectionNames.HealthIntraday, cancellationToken,
            Unique("dataType_day", Keys<HealthIntradayDocument>().Ascending(d => d.DataType).Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<HealthPointsDocument>(CollectionNames.HealthPoints, cancellationToken,
            Unique("dataType_day", Keys<HealthPointsDocument>().Ascending(d => d.DataType).Ascending(d => d.Day))).ConfigureAwait(false);

        await CreateAsync<StravaActivityDocument>(CollectionNames.StravaActivities, cancellationToken,
            Unique("activityId", Keys<StravaActivityDocument>().Ascending(d => d.ActivityId)),
            Plain("day", Keys<StravaActivityDocument>().Descending(d => d.Day)),
            Plain("start", Keys<StravaActivityDocument>().Descending(d => d.Start))).ConfigureAwait(false);

        await CreateAsync<StravaStreamsDocument>(CollectionNames.StravaStreams, cancellationToken,
            Unique("activityId", Keys<StravaStreamsDocument>().Ascending(d => d.ActivityId))).ConfigureAwait(false);

        await CreateAsync<StravaAthleteDocument>(CollectionNames.StravaAthlete, cancellationToken,
            Unique("key", Keys<StravaAthleteDocument>().Ascending(d => d.Key))).ConfigureAwait(false);

        await CreateAsync<SyncRunDocument>(CollectionNames.SyncRuns, cancellationToken,
            Unique("source_startedAt", Keys<SyncRunDocument>().Ascending(d => d.Source).Descending(d => d.StartedAt)),
            new CreateIndexModel<SyncRunDocument>(
                Keys<SyncRunDocument>().Ascending(d => d.StartedAt),
                new CreateIndexOptions { Name = "startedAt_ttl", ExpireAfter = SyncRunsRetention })).ConfigureAwait(false);

        await CreateAsync<SignOutRequestDocument>(CollectionNames.SignOutRequests, cancellationToken,
            Plain("outcome_requestedAt", Keys<SignOutRequestDocument>().Ascending(d => d.Outcome).Ascending(d => d.RequestedAt)),
            new CreateIndexModel<SignOutRequestDocument>(
                Keys<SignOutRequestDocument>().Ascending(d => d.RequestedAt),
                new CreateIndexOptions { Name = "requestedAt_ttl", ExpireAfter = SignOutRequestsRetention })).ConfigureAwait(false);
    }

    /// <summary>How long <c>sites_checks</c> documents live.</summary>
    public static TimeSpan SitesChecksRetention { get; } = TimeSpan.FromDays(30);

    /// <summary>How long <c>sync_runs</c> documents live.</summary>
    public static TimeSpan SyncRunsRetention { get; } = TimeSpan.FromDays(90);

    /// <summary>How long <c>sign_out_requests</c> documents live.</summary>
    public static TimeSpan SignOutRequestsRetention { get; } = TimeSpan.FromDays(30);

    private static IndexKeysDefinitionBuilder<T> Keys<T>() => Builders<T>.IndexKeys;

    private static CreateIndexModel<T> Unique<T>(string name, IndexKeysDefinition<T> keys) =>
        new(keys, new CreateIndexOptions { Name = name, Unique = true });

    private static CreateIndexModel<T> Plain<T>(string name, IndexKeysDefinition<T> keys) =>
        new(keys, new CreateIndexOptions { Name = name });

    private Task CreateAsync<T>(string collection, CancellationToken cancellationToken, params CreateIndexModel<T>[] indexes) =>
        Collection<T>(collection).Indexes.CreateManyAsync(indexes, cancellationToken);
}

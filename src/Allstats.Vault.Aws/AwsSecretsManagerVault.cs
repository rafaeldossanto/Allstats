using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Allstats.Core.Config;

namespace Allstats.Vault.Aws;

/// <summary>
/// <see cref="ISecretVault"/> over AWS Secrets Manager, for the server. One secret per key, named
/// <c>&lt;prefix&gt;&lt;SecretKey&gt;</c> (for example <c>allstats/StravaRefreshToken</c>), holding the plain text value.
/// <list type="bullet">
/// <item>Reads are cached in memory for <see cref="CacheDuration"/>, a missing secret too, so the database accessor (which
/// asks for the connection string on every use) does not call AWS each time.</item>
/// <item><see cref="Write"/> stores a new version (<c>PutSecretValue</c>) and creates the secret the first time. The Google
/// and Strava refresh tokens are written this way when they rotate.</item>
/// <item><see cref="Delete"/> does not delete the secret (a deleted name is blocked for days): it stores a tombstone that reads
/// as missing.</item>
/// <item>Errors never carry a value, a name with the account id or an AWS message: they become a
/// <see cref="AllstatsConfigurationException"/> naming only the key.</item>
/// <item>The worker's vault (<see cref="CreateForWorker"/>) is scoped to what the instance role allows
/// (<c>deploy/aws/allstats.yaml</c>): it reads only <see cref="WorkerKeys"/> (any other name is missing, without a call to
/// AWS) and writes only <see cref="WorkerWritableKeys"/>.</item>
/// </list>
/// The ISecretVault contract is synchronous; the calls block on the SDK's async methods, which is safe in the worker (no
/// synchronization context).
/// </summary>
public sealed class AwsSecretsManagerVault : ISecretVault
{
    /// <summary>The stored value that means "deleted".</summary>
    public const string Tombstone = "__allstats_deleted__";

    /// <summary>How long a read stays cached.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The secrets the worker reads from AWS: the sources' credentials. The instance role may read these and nothing else, so
    /// the data key and the MongoDB connection string always come from the environment.
    /// </summary>
    public static IReadOnlyList<SecretKey> WorkerKeys { get; } =
    [
        SecretKey.PluggyClientId,
        SecretKey.PluggyClientSecret,
        SecretKey.CloudflareApiToken,
        SecretKey.GoogleClientId,
        SecretKey.GoogleClientSecret,
        SecretKey.GoogleRefreshToken,
        SecretKey.StravaClientId,
        SecretKey.StravaClientSecret,
        SecretKey.StravaRefreshToken,
    ];

    /// <summary>The secrets the worker writes: the refresh tokens, which rotate or are revoked. The role may update only these.</summary>
    public static IReadOnlyList<SecretKey> WorkerWritableKeys { get; } = [SecretKey.GoogleRefreshToken, SecretKey.StravaRefreshToken];

    private readonly IAmazonSecretsManager _client;
    private readonly string _prefix;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, (string? Value, DateTimeOffset ReadAt)> _cache = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly HashSet<string>? _readable;
    private readonly HashSet<string>? _writable;

    /// <summary>Creates the vault over a client (tests pass a fake).</summary>
    /// <param name="client">The Secrets Manager client.</param>
    /// <param name="prefix">Prefix of the secret names.</param>
    /// <param name="time">The clock of the read cache.</param>
    /// <param name="readable">When given, the only keys read from AWS; any other reads as missing.</param>
    /// <param name="writable">When given, the only keys written or deleted; any other is refused.</param>
    public AwsSecretsManagerVault(
        IAmazonSecretsManager client,
        string prefix,
        TimeProvider time,
        IEnumerable<SecretKey>? readable = null,
        IEnumerable<SecretKey>? writable = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentNullException.ThrowIfNull(time);
        _client = client;
        _prefix = prefix;
        _time = time;
        _readable = readable?.Select(SecretCatalog.VaultName).ToHashSet(StringComparer.Ordinal);
        _writable = writable?.Select(SecretCatalog.VaultName).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Creates the vault with the standard AWS credential and region chain and no scope: the owner's PC uses it to seed the
    /// secrets with the owner's own AWS profile.
    /// </summary>
    public static AwsSecretsManagerVault Create(VaultConfig config, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new AwsSecretsManagerVault(new AmazonSecretsManagerClient(), config.AwsPrefix, time);
    }

    /// <summary>
    /// Creates the worker's vault: the standard AWS credential chain (the instance role), scoped to
    /// <see cref="WorkerKeys"/> and <see cref="WorkerWritableKeys"/>, which is what the role allows.
    /// </summary>
    public static AwsSecretsManagerVault CreateForWorker(VaultConfig config, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new AwsSecretsManagerVault(new AmazonSecretsManagerClient(), config.AwsPrefix, time, WorkerKeys, WorkerWritableKeys);
    }

    /// <inheritdoc />
    public string? Read(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (_readable is not null && !_readable.Contains(name))
        {
            return null;
        }

        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_cache.TryGetValue(name, out (string? Value, DateTimeOffset ReadAt) cached) && now - cached.ReadAt < CacheDuration)
            {
                return cached.Value;
            }
        }

        string? value;
        try
        {
            GetSecretValueResponse response = _client
                .GetSecretValueAsync(new GetSecretValueRequest { SecretId = _prefix + name })
                .GetAwaiter().GetResult();
            value = response.SecretString is { Length: > 0 } text && text != Tombstone ? text : null;
        }
        catch (ResourceNotFoundException)
        {
            value = null;
        }
        catch (AmazonServiceException)
        {
            throw new AllstatsConfigurationException($"Could not read the secret {name} from AWS Secrets Manager.");
        }
        catch (AmazonClientException)
        {
            throw new AllstatsConfigurationException($"Could not reach AWS Secrets Manager to read the secret {name}.");
        }

        Remember(name, value, now);
        return value;
    }

    /// <inheritdoc />
    public void Write(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(value);
        EnsureWritable(name);
        Store(name, value);
        Remember(name, value == Tombstone ? null : value, _time.GetUtcNow());
    }

    /// <inheritdoc />
    public void Delete(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        EnsureWritable(name);
        try
        {
            _client.PutSecretValueAsync(new PutSecretValueRequest { SecretId = _prefix + name, SecretString = Tombstone })
                .GetAwaiter().GetResult();
        }
        catch (ResourceNotFoundException)
        {
            // Nothing stored: nothing to delete.
        }
        catch (AmazonServiceException)
        {
            throw new AllstatsConfigurationException($"Could not delete the secret {name} in AWS Secrets Manager.");
        }
        catch (AmazonClientException)
        {
            throw new AllstatsConfigurationException($"Could not reach AWS Secrets Manager to delete the secret {name}.");
        }

        Remember(name, null, _time.GetUtcNow());
    }

    private void EnsureWritable(string name)
    {
        if (_writable is not null && !_writable.Contains(name))
        {
            throw new AllstatsConfigurationException($"The server does not change the secret {name} in AWS Secrets Manager.");
        }
    }

    private void Store(string name, string value)
    {
        string id = _prefix + name;
        try
        {
            try
            {
                _client.PutSecretValueAsync(new PutSecretValueRequest { SecretId = id, SecretString = value }).GetAwaiter().GetResult();
            }
            catch (ResourceNotFoundException)
            {
                _client.CreateSecretAsync(new CreateSecretRequest { Name = id, SecretString = value }).GetAwaiter().GetResult();
            }
        }
        catch (AmazonServiceException)
        {
            throw new AllstatsConfigurationException($"Could not write the secret {name} to AWS Secrets Manager.");
        }
        catch (AmazonClientException)
        {
            throw new AllstatsConfigurationException($"Could not reach AWS Secrets Manager to write the secret {name}.");
        }
    }

    private void Remember(string name, string? value, DateTimeOffset at)
    {
        lock (_gate)
        {
            _cache[name] = (value, at);
        }
    }
}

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

    private readonly IAmazonSecretsManager _client;
    private readonly string _prefix;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, (string? Value, DateTimeOffset ReadAt)> _cache = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Creates the vault over a client (tests pass a fake).</summary>
    public AwsSecretsManagerVault(IAmazonSecretsManager client, string prefix, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentNullException.ThrowIfNull(time);
        _client = client;
        _prefix = prefix;
        _time = time;
    }

    /// <summary>Creates the vault with the standard AWS credential and region chain (the server's IAM role, or a local profile).</summary>
    public static AwsSecretsManagerVault Create(VaultConfig config, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new AwsSecretsManagerVault(new AmazonSecretsManagerClient(), config.AwsPrefix, time);
    }

    /// <inheritdoc />
    public string? Read(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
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
        Store(name, value);
        Remember(name, value == Tombstone ? null : value, _time.GetUtcNow());
    }

    /// <inheritdoc />
    public void Delete(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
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

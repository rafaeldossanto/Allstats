namespace Allstats.Core.Config;

/// <summary>Which credential vault a process uses.</summary>
public enum VaultKind
{
    /// <summary>The platform default: the Windows Credential Manager on Windows, none elsewhere (environment only).</summary>
    Default,

    /// <summary>AWS Secrets Manager (<c>Allstats.Vault.Aws</c>), for the server.</summary>
    Aws,
}

/// <summary>
/// Vault selection, read from the environment: <c>ALLSTATS_VAULT=aws</c> picks AWS Secrets Manager, with one secret per
/// key named <c>&lt;prefix&gt;&lt;SecretKey&gt;</c> (prefix <c>allstats/</c> unless <c>ALLSTATS_VAULT_AWS_PREFIX</c> says
/// otherwise). Region and credentials come from the standard AWS chain (the server's IAM role), never from here.
/// </summary>
/// <param name="Kind">The vault.</param>
/// <param name="AwsPrefix">The secret name prefix in AWS Secrets Manager.</param>
public sealed record VaultConfig(VaultKind Kind, string AwsPrefix)
{
    /// <summary>Variable that selects the vault (<c>aws</c>; unset for the default).</summary>
    public const string KindVariable = "ALLSTATS_VAULT";

    /// <summary>Variable that replaces <see cref="DefaultAwsPrefix"/>.</summary>
    public const string AwsPrefixVariable = "ALLSTATS_VAULT_AWS_PREFIX";

    /// <summary>The default secret name prefix (a name, not a secret).</summary>
    public const string DefaultAwsPrefix = "allstats/";

    /// <summary>Reads the selection.</summary>
    /// <exception cref="AllstatsConfigurationException">An unknown vault or an invalid prefix.</exception>
    public static VaultConfig FromEnvironment(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        VaultKind kind = environment.Get(KindVariable)?.Trim().ToLowerInvariant() switch
        {
            null or "" or "default" => VaultKind.Default,
            "aws" => VaultKind.Aws,
            _ => throw new AllstatsConfigurationException($"{KindVariable} must be 'aws' or unset."),
        };

        string prefix = environment.Get(AwsPrefixVariable)?.Trim() ?? DefaultAwsPrefix;
        if (prefix.Length is 0 or > 256 || prefix.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '+' or '=' or '.' or '@' or '-')))
        {
            throw new AllstatsConfigurationException($"{AwsPrefixVariable} may hold only letters, digits and / _ + = . @ -.");
        }

        return new VaultConfig(kind, prefix);
    }
}

/// <summary>
/// Configuration of the server worker. The settings file holds the site list and the Pluggy Item IDs: it is mounted from
/// outside the repository and never committed.
/// </summary>
/// <param name="SettingsPath">Full path of the <c>settings.json</c> the worker reads (read only).</param>
public sealed record WorkerConfig(string SettingsPath)
{
    /// <summary>Variable with the path of the settings file.</summary>
    public const string SettingsPathVariable = "ALLSTATS_SETTINGS_PATH";

    /// <summary>Reads the configuration.</summary>
    /// <exception cref="AllstatsConfigurationException">The path is not set or the file does not exist.</exception>
    public static WorkerConfig FromEnvironment(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string path = environment.Get(SettingsPathVariable)
            ?? throw new AllstatsConfigurationException($"{SettingsPathVariable} is not set: point it at the settings file.");
        if (!File.Exists(path))
        {
            throw new AllstatsConfigurationException($"The file named by {SettingsPathVariable} does not exist.");
        }

        return new WorkerConfig(Path.GetFullPath(path));
    }
}

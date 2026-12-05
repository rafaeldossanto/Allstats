namespace Allstats.Core.Config;

/// <summary>The catalog of secrets Allstats knows. Values live in the credential vault or the environment.</summary>
public enum SecretKey
{
    /// <summary>MongoDB connection string. Environment alternative: <c>ALLSTATS_MONGO_URI</c>.</summary>
    MongoConnectionString,

    /// <summary>Pluggy client id. Environment alternative: <c>PLUGGY_CLIENT_ID</c>.</summary>
    PluggyClientId,

    /// <summary>Pluggy client secret. Environment alternative: <c>PLUGGY_CLIENT_SECRET</c>.</summary>
    PluggyClientSecret,

    /// <summary>Cloudflare read-only API token. Environment alternative: <c>ALLSTATS_CLOUDFLARE_API_TOKEN</c>.</summary>
    CloudflareApiToken,

    /// <summary>Google OAuth client id. Environment alternative: <c>ALLSTATS_GOOGLE_CLIENT_ID</c>.</summary>
    GoogleClientId,

    /// <summary>Google OAuth client secret. Environment alternative: <c>ALLSTATS_GOOGLE_CLIENT_SECRET</c>.</summary>
    GoogleClientSecret,

    /// <summary>Google OAuth refresh token. Vault only, no environment alternative.</summary>
    GoogleRefreshToken,

    /// <summary>Strava API application client id. Environment alternative: <c>ALLSTATS_STRAVA_CLIENT_ID</c>.</summary>
    StravaClientId,

    /// <summary>Strava API application client secret. Environment alternative: <c>ALLSTATS_STRAVA_CLIENT_SECRET</c>.</summary>
    StravaClientSecret,

    /// <summary>Strava OAuth refresh token (it rotates; the newest one is kept). Vault only, no environment alternative.</summary>
    StravaRefreshToken,

    /// <summary>
    /// Base64 of the 32-byte field-encryption key. Environment alternative: <c>ALLSTATS_DATA_KEY</c>, for servers without a
    /// credential vault (the MCP server); on the PC it stays in the vault.
    /// </summary>
    DataKey,
}

/// <summary>Static facts about each <see cref="SecretKey"/>.</summary>
public static class SecretCatalog
{
    /// <summary>Prefix of the Credential Manager target: the full target is <c>Allstats:&lt;key&gt;</c>.</summary>
    public const string VaultTargetPrefix = "Allstats:";

    /// <summary>Every secret in the catalog.</summary>
    public static IReadOnlyList<SecretKey> All { get; } = Enum.GetValues<SecretKey>();

    /// <summary>The environment variable that can supply the secret, or <c>null</c> when it is vault-only.</summary>
    public static string? EnvironmentVariable(SecretKey key) => key switch
    {
        SecretKey.MongoConnectionString => "ALLSTATS_MONGO_URI",
        SecretKey.PluggyClientId => "PLUGGY_CLIENT_ID",
        SecretKey.PluggyClientSecret => "PLUGGY_CLIENT_SECRET",
        SecretKey.CloudflareApiToken => "ALLSTATS_CLOUDFLARE_API_TOKEN",
        SecretKey.GoogleClientId => "ALLSTATS_GOOGLE_CLIENT_ID",
        SecretKey.GoogleClientSecret => "ALLSTATS_GOOGLE_CLIENT_SECRET",
        SecretKey.GoogleRefreshToken => null,
        SecretKey.StravaClientId => "ALLSTATS_STRAVA_CLIENT_ID",
        SecretKey.StravaClientSecret => "ALLSTATS_STRAVA_CLIENT_SECRET",
        SecretKey.StravaRefreshToken => null,
        SecretKey.DataKey => "ALLSTATS_DATA_KEY",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };

    /// <summary>
    /// <b>Test-only</b> environment variable that replaces <see cref="VaultTargetPrefix"/>, so a verification run of the
    /// app uses throwaway credential entries (for example <c>Allstats-Smoke-&lt;guid&gt;:</c>) and never touches the real ones.
    /// </summary>
    public const string VaultPrefixVariable = "ALLSTATS_VAULT_PREFIX";

    /// <summary>The credential target prefix to use: <see cref="VaultPrefixVariable"/> when set, otherwise <see cref="VaultTargetPrefix"/>.</summary>
    public static string ResolveVaultPrefix(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.Get(VaultPrefixVariable) ?? VaultTargetPrefix;
    }

    /// <summary>The name under which the vault stores the secret (the vault adds its own prefix).</summary>
    public static string VaultName(SecretKey key) => key.ToString();
}

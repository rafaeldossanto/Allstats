using System.Globalization;

namespace Allstats.Core.Config;

/// <summary>
/// Configuration of the read-only MCP server (<c>Allstats.Mcp</c>), read from the environment. It holds no secret: the bearer
/// token itself is never configured, only the hex SHA-256 of it.
/// </summary>
public sealed record McpServerConfig
{
    /// <summary>Hex SHA-256 of the bearer token clients must send. Required.</summary>
    public const string TokenHashVariable = "ALLSTATS_MCP_TOKEN_SHA256";

    /// <summary><c>true</c> to take the client IP from <c>X-Forwarded-For</c> (only behind a trusted load balancer).</summary>
    public const string TrustProxyVariable = "ALLSTATS_MCP_TRUST_PROXY";

    /// <summary>Requests allowed per client IP per minute. Optional, default <see cref="DefaultRequestsPerMinute"/>.</summary>
    public const string RequestsPerMinuteVariable = "ALLSTATS_MCP_REQUESTS_PER_MINUTE";

    /// <summary>The default rate limit.</summary>
    public const int DefaultRequestsPerMinute = 120;

    private const int HashBytes = 32;

    /// <summary>The SHA-256 of the bearer token (32 bytes).</summary>
    public required byte[] TokenHash { get; init; }

    /// <summary>Whether <c>X-Forwarded-For</c> is trusted.</summary>
    public bool TrustProxy { get; init; }

    /// <summary>Requests allowed per client IP per minute.</summary>
    public int RequestsPerMinute { get; init; } = DefaultRequestsPerMinute;

    /// <summary>Reads the configuration.</summary>
    /// <exception cref="AllstatsConfigurationException">A variable is missing or invalid. The message never contains the value.</exception>
    public static McpServerConfig FromEnvironment(IEnvironmentVariables environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        string hashText = environment.Get(TokenHashVariable)
            ?? throw new AllstatsConfigurationException($"{TokenHashVariable} is not set: the MCP server refuses to start without a token.");
        byte[] hash;
        try
        {
            hash = Convert.FromHexString(hashText.Trim());
        }
        catch (FormatException)
        {
            throw new AllstatsConfigurationException($"{TokenHashVariable} must be the hex SHA-256 of the token (64 hex characters).");
        }

        if (hash.Length != HashBytes)
        {
            throw new AllstatsConfigurationException($"{TokenHashVariable} must be the hex SHA-256 of the token (64 hex characters).");
        }

        bool trustProxy = string.Equals(environment.Get(TrustProxyVariable), "true", StringComparison.OrdinalIgnoreCase);

        int perMinute = DefaultRequestsPerMinute;
        string? perMinuteText = environment.Get(RequestsPerMinuteVariable);
        if (perMinuteText is not null
            && (!int.TryParse(perMinuteText, NumberStyles.None, CultureInfo.InvariantCulture, out perMinute) || perMinute is < 1 or > 10_000))
        {
            throw new AllstatsConfigurationException($"{RequestsPerMinuteVariable} must be a whole number from 1 to 10000.");
        }

        return new McpServerConfig { TokenHash = hash, TrustProxy = trustProxy, RequestsPerMinute = perMinute };
    }
}

using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Allstats.Core.Config;

/// <summary>
/// Configuration of the read-only MCP server (<c>Allstats.Mcp</c>), read from the environment. It holds no secret: the bearer
/// token itself is never configured, only the hex SHA-256 of it.
/// </summary>
public sealed record McpServerConfig
{
    /// <summary>Hex SHA-256 of the bearer token clients must send. Required.</summary>
    public const string TokenHashVariable = "ALLSTATS_MCP_TOKEN_SHA256";

    /// <summary>
    /// <c>true</c> to take the client IP from <c>X-Forwarded-For</c>, behind a proxy: only on connections from
    /// <see cref="TrustedProxiesVariable"/>.
    /// </summary>
    public const string TrustProxyVariable = "ALLSTATS_MCP_TRUST_PROXY";

    /// <summary>
    /// The proxies whose <c>X-Forwarded-For</c> counts: IP addresses or CIDR ranges, separated by commas. Required when
    /// <see cref="TrustProxyVariable"/> is <c>true</c>; a connection from any other address keeps its own address.
    /// </summary>
    public const string TrustedProxiesVariable = "ALLSTATS_MCP_TRUSTED_PROXIES";

    /// <summary>Requests allowed per client IP per minute. Optional, default <see cref="DefaultRequestsPerMinute"/>.</summary>
    public const string RequestsPerMinuteVariable = "ALLSTATS_MCP_REQUESTS_PER_MINUTE";

    /// <summary>The default rate limit.</summary>
    public const int DefaultRequestsPerMinute = 120;

    private const int HashBytes = 32;

    /// <summary>The SHA-256 of the bearer token (32 bytes).</summary>
    public required byte[] TokenHash { get; init; }

    /// <summary>Whether <c>X-Forwarded-For</c> is trusted, from <see cref="TrustedProxies"/> only.</summary>
    public bool TrustProxy { get; init; }

    /// <summary>The proxies trusted for <c>X-Forwarded-For</c>; empty unless <see cref="TrustProxy"/>.</summary>
    public IReadOnlyList<IPNetwork> TrustedProxies { get; init; } = [];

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
        IReadOnlyList<IPNetwork> proxies = trustProxy ? ReadProxies(environment.Get(TrustedProxiesVariable)) : [];

        int perMinute = DefaultRequestsPerMinute;
        string? perMinuteText = environment.Get(RequestsPerMinuteVariable);
        if (perMinuteText is not null
            && (!int.TryParse(perMinuteText, NumberStyles.None, CultureInfo.InvariantCulture, out perMinute) || perMinute is < 1 or > 10_000))
        {
            throw new AllstatsConfigurationException($"{RequestsPerMinuteVariable} must be a whole number from 1 to 10000.");
        }

        return new McpServerConfig { TokenHash = hash, TrustProxy = trustProxy, TrustedProxies = proxies, RequestsPerMinute = perMinute };
    }

    // A single address becomes a one-address network. Loose forms that IPAddress also accepts ("10" for 0.0.0.10) are refused.
    private static List<IPNetwork> ReadProxies(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new AllstatsConfigurationException(
                $"{TrustProxyVariable} is true, so {TrustedProxiesVariable} must name the proxy: its IP address or a CIDR range.");
        }

        var networks = new List<IPNetwork>();
        foreach (string entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // .NET accepts a range with host bits set and masks them: the written address must be the range's own.
            int slash = entry.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0 && IPNetwork.TryParse(entry, out IPNetwork network)
                && IPAddress.TryParse(entry[..slash], out IPAddress? written) && written.Equals(network.BaseAddress))
            {
                networks.Add(network);
            }
            // A range with host bits set (10.0.0.5/29) is refused, never read as the bare address before the slash.
            else if (!entry.Contains('/', StringComparison.Ordinal)
                && (entry.Count(c => c == '.') == 3 || entry.Contains(':', StringComparison.Ordinal))
                && IPAddress.TryParse(entry, out IPAddress? address))
            {
                networks.Add(new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : 32));
            }
            else
            {
                throw new AllstatsConfigurationException($"{TrustedProxiesVariable} must list IP addresses or CIDR ranges, separated by commas.");
            }
        }

        return networks.Count > 0
            ? networks
            : throw new AllstatsConfigurationException(
                $"{TrustProxyVariable} is true, so {TrustedProxiesVariable} must name the proxy: its IP address or a CIDR range.");
    }
}

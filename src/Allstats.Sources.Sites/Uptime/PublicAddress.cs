using System.Net;
using System.Net.Sockets;

namespace Allstats.Sources.Sites.Uptime;

/// <summary>
/// Whether an address is on the public internet. The probe connects only to these, so a site that resolves, or redirects, to
/// the machine itself, the local network, the cloud metadata service or the Tailscale range is never reached: on the server
/// the worker shares the host's network.
/// </summary>
internal static class PublicAddress
{
    // IPv4 ranges that are not public (RFC 6890 and its updates): this network, private, shared address space (carrier NAT,
    // Tailscale), loopback, link-local (the instance metadata), protocol assignments, documentation, 6to4 relay,
    // benchmarking, multicast and reserved (with the broadcast address).
    private static readonly IPNetwork[] BlockedV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"), IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("224.0.0.0/4"), IPNetwork.Parse("240.0.0.0/4"),
    ];

    // IPv6: only global unicast (2000::/3) is public, without protocol assignments (Teredo among them), documentation and
    // 6to4. An IPv4 address carried in IPv6 (mapped, or NAT64's well-known prefix) is judged as IPv4.
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");

    private static readonly IPNetwork[] BlockedV6 =
    [
        IPNetwork.Parse("2001::/23"), IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("2002::/16"), IPNetwork.Parse("3fff::/20"),
    ];

    /// <summary>Whether the probe may connect to <paramref name="address"/>.</summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublic(address.MapToIPv4());
        }

        switch (address.AddressFamily)
        {
            case AddressFamily.InterNetwork:
                return !BlockedV4.Any(network => network.Contains(address));
            case AddressFamily.InterNetworkV6:
                if (Nat64.Contains(address))
                {
                    byte[] bytes = address.GetAddressBytes();
                    return IsPublic(new IPAddress(bytes.AsSpan(12, 4)));
                }

                return GlobalV6.Contains(address) && !BlockedV6.Any(network => network.Contains(address));
            default:
                return false;
        }
    }
}

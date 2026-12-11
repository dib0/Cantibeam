using System.Net;

namespace Cantibeam.Portal.Services.Security;

/// <summary>
/// Tells public internet addresses from private, local and reserved ones, so the portal does not connect to its
/// own network on behalf of a user (server-side request forgery).
/// </summary>
public static class NetworkAddresses
{
    /// <summary>
    /// True for an address on the public internet. False for loopback, private networks (RFC 1918, unique local
    /// IPv6), link-local addresses (which include cloud metadata services), shared address space, multicast and
    /// other reserved ranges.
    /// </summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        var b = address.GetAddressBytes();
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return !(b[0] is 0 or 10 or 127 or >= 224
                     || (b[0] == 100 && (b[1] & 0xC0) == 64)      // 100.64.0.0/10, shared address space
                     || (b[0] == 169 && b[1] == 254)              // link-local, cloud metadata
                     || (b[0] == 172 && (b[1] & 0xF0) == 16)      // 172.16.0.0/12
                     || (b[0] == 192 && b[1] == 168)              // 192.168.0.0/16
                     || (b[0] == 192 && b[1] == 0 && b[2] == 0)   // 192.0.0.0/24, protocol assignments
                     || (b[0] == 198 && (b[1] & 0xFE) == 18));    // 198.18.0.0/15, benchmarking
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return !(address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                     || (b[0] & 0xFE) == 0xFC                     // fc00::/7, unique local
                     || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)); // 64:ff9b::/96 and /48, NAT64 to any IPv4 address
        }

        return false;
    }
}

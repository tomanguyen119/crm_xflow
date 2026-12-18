using System.Net;
using System.Net.Sockets;

namespace XFlow.Crm.Core.Security;

/// <summary>
/// Single SSRF policy for every outbound connection to a user-configurable host (workflow webhooks, messaging providers,
/// website sync callbacks, discovery website analysis, SMTP). An address is "public" only if it is globally routable unicast.
/// IPv6 forms that embed an IPv4 address (IPv4-mapped, NAT64 well-known prefix, 6to4) are judged by the embedded IPv4 address;
/// deprecated or tunnelling forms whose real destination cannot be checked (IPv4-compatible, Teredo, local-use NAT64) are refused.
/// </summary>
public static class NetworkAddressPolicy
{
    public static bool IsPublic(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(ip.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsPublicV6(ip.GetAddressBytes()),
            _ => false
        };
    }

    private static bool IsPublicV4(ReadOnlySpan<byte> b)
    {
        if (b.Length != 4) return false;
        return !(b[0] == 0                                          // 0.0.0.0/8 "this network"
                 || b[0] == 10                                      // 10.0.0.0/8 private
                 || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)      // 100.64.0.0/10 carrier-grade NAT
                 || b[0] == 127                                     // loopback
                 || (b[0] == 169 && b[1] == 254)                    // link-local (cloud metadata)
                 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)       // 172.16.0.0/12 private
                 || (b[0] == 192 && b[1] == 0 && b[2] == 0)         // 192.0.0.0/24 IETF protocol assignments
                 || (b[0] == 192 && b[1] == 0 && b[2] == 2)         // 192.0.2.0/24 TEST-NET-1
                 || (b[0] == 192 && b[1] == 88 && b[2] == 99)       // 192.88.99.0/24 6to4 relay anycast
                 || (b[0] == 192 && b[1] == 168)                    // 192.168.0.0/16 private
                 || (b[0] == 198 && (b[1] == 18 || b[1] == 19))     // 198.18.0.0/15 benchmarking
                 || (b[0] == 198 && b[1] == 51 && b[2] == 100)      // 198.51.100.0/24 TEST-NET-2
                 || (b[0] == 203 && b[1] == 0 && b[2] == 113)       // 203.0.113.0/24 TEST-NET-3
                 || b[0] >= 224);                                   // multicast, reserved, broadcast
    }

    private static bool IsPublicV6(byte[] b)
    {
        if (b.Length != 16) return false;
        // ::/96 – unspecified, loopback and deprecated IPv4-compatible addresses (::a.b.c.d)
        if (AllZero(b, 0, 12)) return false;
        // ::ffff:0:0/96 – IPv4-mapped: the socket really talks to the embedded IPv4 address
        if (AllZero(b, 0, 10) && b[10] == 0xFF && b[11] == 0xFF) return IsPublicV4(b.AsSpan(12, 4));
        // 64:ff9b::/96 – NAT64 well-known prefix: translated to the embedded IPv4 address
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && AllZero(b, 4, 8)) return IsPublicV4(b.AsSpan(12, 4));
        // 2002::/16 – 6to4: tunnelled to the IPv4 address in bytes 2..5
        if (b[0] == 0x20 && b[1] == 0x02) return IsPublicV4(b.AsSpan(2, 4));
        // only 2000::/3 is global unicast; everything else (64:ff9b:1::/48 local NAT64, 100::/64 discard, ULA fc00::/7,
        // link-local fe80::/10, site-local fec0::/10, multicast ff00::/8, SIIT ::ffff:0:0:0/96 ...) is not public
        if ((b[0] & 0xE0) != 0x20) return false;
        // 2001::/23 – IETF protocol assignments: Teredo 2001::/32, benchmarking 2001:2::/48, ORCHID 2001:10::/28, 2001:20::/28 ...
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] <= 0x01) return false;
        // 2001:db8::/32 and 3fff::/20 – documentation
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false;
        if (b[0] == 0x3F && b[1] == 0xFF && (b[2] & 0xF0) == 0x00) return false;
        return true;
    }

    private static bool AllZero(byte[] b, int start, int count)
    {
        for (var i = start; i < start + count; i++)
            if (b[i] != 0) return false;
        return true;
    }

    /// <summary>Host names that are never public whatever DNS answers (resolver-specific or reserved suffixes).</summary>
    public static bool IsReservedHostName(string host)
    {
        var h = host.TrimEnd('.');
        return h.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
               || h.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
               || h.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
               || h.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase);
    }
}

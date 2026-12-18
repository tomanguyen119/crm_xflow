using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace XFlow.Crm.Core.Security;

/// <summary>What an outbound connection is for. Only these purposes may reach an allowlisted private address.</summary>
public static class NetworkPurposes
{
    public const string IntegrationCallback = "INTEGRATION_CALLBACK", Ai = "AI", Webhook = "WEBHOOK", Messaging = "MESSAGING", Smtp = "SMTP",
        /// <summary>Lead discovery crawls the public web only: never allowlistable.</summary>
        Discovery = "DISCOVERY";

    /// <summary>Purposes an administrator may open to private addresses with Network:PrivateAllowlist.</summary>
    public static readonly string[] Allowlistable = { IntegrationCallback, Ai, Webhook, Messaging, Smtp };
}

/// <summary>An IPv4 or IPv6 network in CIDR notation (host bits are cleared).</summary>
public sealed class IpNetwork
{
    public IPAddress Network { get; }
    public int PrefixLength { get; }
    private readonly byte[] _bytes;

    public IpNetwork(IPAddress address, int prefixLength)
    {
        var max = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefixLength < 0 || prefixLength > max) throw new ArgumentOutOfRangeException(nameof(prefixLength));
        _bytes = address.GetAddressBytes();
        for (var bit = prefixLength; bit < max; bit++) _bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        Network = new IPAddress(_bytes);
        PrefixLength = prefixLength;
    }

    public static bool TryParse(string text, out IpNetwork? network)
    {
        network = null;
        var parts = text.Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)) return false;
        if (ip.IsIPv4MappedToIPv6 && parts.Length == 1) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0) return false;
        var max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = max;
        if (parts.Length == 2 && (!int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out prefix) || prefix > max))
            return false;
        network = new IpNetwork(ip, prefix);
        return true;
    }

    public bool Contains(IPAddress ip)
    {
        if (ip.AddressFamily != Network.AddressFamily) return false;
        var b = ip.GetAddressBytes();
        for (var bit = 0; bit < PrefixLength; bit++)
        {
            var mask = (byte)(0x80 >> (bit % 8));
            if ((b[bit / 8] & mask) != (_bytes[bit / 8] & mask)) return false;
        }
        return true;
    }

    /// <summary>Two networks overlap when one contains the other's network address.</summary>
    public bool Overlaps(IpNetwork other) => Contains(other.Network) || other.Contains(Network);

    public override string ToString() => $"{Network}/{PrefixLength}";
}

/// <summary>One validated allowlist entry: an exact host name or a network, for a set of purposes (empty set = every allowlistable purpose).</summary>
public sealed record PrivateAllowlistEntry(string Target, string? Host, IpNetwork? Network, IReadOnlySet<string> Purposes)
{
    public bool Allows(string purpose) => NetworkPurposes.Allowlistable.Contains(purpose) && (Purposes.Count == 0 || Purposes.Contains(purpose));
    public override string ToString() => $"{Target} → {(Purposes.Count == 0 ? "ALL (" + string.Join(",", NetworkPurposes.Allowlistable) + ")" : string.Join(",", Purposes))}";
}

/// <summary>
/// On-premise exception to the SSRF policy (<see cref="NetworkAddressPolicy"/>): a non-public address is allowed for an outbound
/// connection only when the resolved address lies in an allowlisted network, or the host name requested is exactly an allowlisted
/// host, AND the entry covers the connection's purpose. Loopback, link-local, unspecified, multicast and cloud metadata addresses
/// (169.254.169.254, fd00:ec2::254, also when embedded in IPv6 transition forms) are never allowed, whatever is listed.
/// Configuration: <c>Network:PrivateAllowlist</c>; default empty = public addresses only.
/// </summary>
public sealed partial class PrivateNetworkAllowlist
{
    public static readonly PrivateNetworkAllowlist Empty = new(Array.Empty<PrivateAllowlistEntry>());

    public IReadOnlyList<PrivateAllowlistEntry> Entries { get; }
    private PrivateNetworkAllowlist(IReadOnlyList<PrivateAllowlistEntry> entries) => Entries = entries;

    private static readonly IpNetwork[] NeverAllowedV4 =
    {
        Net("0.0.0.0/8"), Net("127.0.0.0/8"), Net("169.254.0.0/16"), Net("224.0.0.0/4"), Net("240.0.0.0/4"),
    };
    private static readonly IpNetwork[] NeverAllowedV6 =
    {
        Net("::/128"), Net("::1/128"), Net("fe80::/10"), Net("ff00::/8"), Net("fd00:ec2::254/128"),
    };

    /// <summary>IPv6 forms that embed an IPv4 address: list the IPv4 network itself instead (validation only).</summary>
    private static readonly IpNetwork[] TransitionV6 = { Net("::/96"), Net("::ffff:0:0/96"), Net("64:ff9b::/96"), Net("2002::/16") };

    private static IpNetwork Net(string cidr) => IpNetwork.TryParse(cidr, out var n) ? n! : throw new InvalidOperationException(cidr);

    [GeneratedRegex(@"^(?=.{1,253}$)(?!-)[A-Za-z0-9-]{1,63}(?<!-)(\.(?!-)[A-Za-z0-9-]{1,63}(?<!-))*$", RegexOptions.CultureInvariant)]
    private static partial Regex HostNameRegex();

    /// <summary>IPv4 address a v6 address really reaches (IPv4-mapped, IPv4-compatible, NAT64 64:ff9b::/96, 6to4 2002::/16), else null.</summary>
    private static IPAddress? EmbeddedV4(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return null;
        if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        bool Zero(int from, int count) { for (var i = from; i < from + count; i++) if (b[i] != 0) return false; return true; }
        if (Zero(0, 12) && !Zero(12, 4) && !(Zero(12, 3) && b[15] == 1)) return new IPAddress(b[12..16]);
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && Zero(4, 8)) return new IPAddress(b[12..16]);
        if (b[0] == 0x20 && b[1] == 0x02) return new IPAddress(b[2..6]);
        return null;
    }

    /// <summary>Loopback, link-local, metadata, unspecified, multicast/reserved: never reachable, allowlisted or not.</summary>
    public static bool IsNeverAllowed(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (ip.AddressFamily == AddressFamily.InterNetwork) return NeverAllowedV4.Any(n => n.Contains(ip));
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return true;
        var v4 = EmbeddedV4(ip);
        if (v4 is not null && NeverAllowedV4.Any(n => n.Contains(v4))) return true;
        return NeverAllowedV6.Any(n => n.Contains(ip));
    }

    private static string NormalizeHost(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>True when an exact host entry covering <paramref name="purpose"/> names <paramref name="host"/>.</summary>
    public bool HasHost(string host, string purpose)
    {
        if (Entries.Count == 0 || string.IsNullOrWhiteSpace(host)) return false;
        var h = NormalizeHost(host);
        return Entries.Any(e => e.Host == h && e.Allows(purpose));
    }

    /// <summary>
    /// May a connection for <paramref name="purpose"/> to <paramref name="requestedHost"/> use the (non-public) <paramref name="address"/>?
    /// </summary>
    public bool IsAllowed(string requestedHost, IPAddress address, string purpose)
    {
        if (Entries.Count == 0 || IsNeverAllowed(address)) return false;
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var host = string.IsNullOrWhiteSpace(requestedHost) ? "" : NormalizeHost(requestedHost);
        return Entries.Any(e => e.Allows(purpose) && ((e.Network is not null && e.Network.Contains(ip)) || (e.Host is not null && e.Host == host)));
    }

    /// <summary>Parses and validates the configured entries. Errors name the entry index (Network:PrivateAllowlist:{i}).</summary>
    public static (PrivateNetworkAllowlist? Allowlist, IReadOnlyList<string> Errors) Create(IEnumerable<(string? Target, IEnumerable<string>? Purposes)> raw)
    {
        var errors = new List<string>();
        var entries = new List<PrivateAllowlistEntry>();
        var i = -1;
        foreach (var (targetRaw, purposesRaw) in raw)
        {
            i++;
            var at = $"Network:PrivateAllowlist:{i}";
            var target = targetRaw?.Trim() ?? "";
            var purposes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in purposesRaw ?? Array.Empty<string>())
            {
                var code = (p ?? "").Trim().ToUpperInvariant();
                if (code == NetworkPurposes.Discovery)
                    errors.Add($"{at}:purposes: DISCOVERY cannot be allowlisted – lead discovery only crawls the public web.");
                else if (!NetworkPurposes.Allowlistable.Contains(code))
                    errors.Add($"{at}:purposes: unknown purpose '{p}' (allowed: {string.Join(", ", NetworkPurposes.Allowlistable)}).");
                else purposes.Add(code);
            }
            if (target.Length == 0) { errors.Add($"{at}:target is required (a host name such as erp.company.local or a CIDR such as 10.0.5.0/24)."); continue; }
            if (target.Contains('/') || IPAddress.TryParse(target, out _))
            {
                if (!IpNetwork.TryParse(target, out var net))
                { errors.Add($"{at}:target '{target}' is not a valid IP address or CIDR network."); continue; }
                var blocked = (net!.Network.AddressFamily == AddressFamily.InterNetwork ? NeverAllowedV4 : NeverAllowedV6.Concat(TransitionV6))
                    .FirstOrDefault(b => b.Overlaps(net));
                if (blocked is not null)
                {
                    errors.Add($"{at}:target '{target}' covers loopback, link-local, metadata or other never-allowed addresses ({blocked}); list a narrower private network.");
                    continue;
                }
                entries.Add(new PrivateAllowlistEntry(target, null, net, purposes));
            }
            else
            {
                var host = NormalizeHost(target);
                if (host.Contains('*') || !HostNameRegex().IsMatch(host))
                    errors.Add($"{at}:target '{target}' must be an exact host name (no scheme, port, path or wildcard) or a CIDR network.");
                else if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
                    errors.Add($"{at}:target '{target}' is loopback and can never be allowlisted.");
                else entries.Add(new PrivateAllowlistEntry(target, host, null, purposes));
            }
        }
        return errors.Count > 0 ? (null, errors) : (new PrivateNetworkAllowlist(entries), errors);
    }
}

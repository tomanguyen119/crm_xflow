using System.Net;
using System.Net.Sockets;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Infrastructure.Foundation;

/// <summary>
/// Connect-time SSRF guard shared by every outbound client whose destination an administrator can configure
/// (workflow webhooks, Zalo/SMS providers, website sync callbacks, AI base URLs, website analysis, SMTP).
/// The host is resolved at connect time and the connection goes to an address that was checked, so DNS rebinding between a
/// validation and the request cannot reach an internal address. Policy: <see cref="NetworkAddressPolicy"/> (public addresses),
/// plus, for on-premise installs, the purpose-scoped <see cref="PrivateNetworkAllowlist"/> (Network:PrivateAllowlist).
/// </summary>
public static class PublicNetworkGuard
{
    /// <summary>DNS lookup used by the guard (replaceable in tests).</summary>
    public delegate Task<IPAddress[]> Resolver(string host, CancellationToken ct);

    private static Task<IPAddress[]> DnsResolve(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);

    /// <summary>Resolves the host and returns its addresses, or null when the host is reserved, does not resolve, or any of its
    /// addresses is not public (a host mixing public and internal records is refused as a whole).</summary>
    public static Task<IPAddress[]?> ResolvePublicAsync(string host, CancellationToken ct) =>
        ResolveAllowedAsync(host, NetworkPurposes.Discovery, PrivateNetworkAllowlist.Empty, ct);

    /// <summary>
    /// Resolves the host for a connection made for <paramref name="purpose"/>. Every address must be public or allowed by the
    /// allowlist for that purpose (resolved address inside a listed network, or the requested host name listed exactly); otherwise
    /// null. Reserved names (localhost, *.local, *.internal, ...) are only resolved when listed exactly as a host entry.
    /// </summary>
    public static async Task<IPAddress[]?> ResolveAllowedAsync(string host, string purpose, PrivateNetworkAllowlist allowlist, CancellationToken ct,
        Resolver? resolver = null)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        if (NetworkAddressPolicy.IsReservedHostName(host) && !allowlist.HasHost(host, purpose)) return null;
        var addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : await (resolver ?? DnsResolve)(host, ct);
        if (addresses.Length == 0) return null;
        return addresses.All(a => NetworkAddressPolicy.IsPublic(a) || allowlist.IsAllowed(host, a, purpose)) ? addresses : null;
    }

    /// <summary>Opens a TCP connection to one of the (checked) addresses.</summary>
    public static async Task<Socket> ConnectAsync(IPAddress[] addresses, int port, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), ct);
                return socket;
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary><see cref="SocketsHttpHandler.ConnectCallback"/> that only connects to public addresses.</summary>
    public static ValueTask<Stream> ConnectPublicOnlyAsync(SocketsHttpConnectionContext ctx, CancellationToken ct) =>
        ConnectAllowedAsync(ctx, PrivateNetworkAllowlist.Empty, NetworkPurposes.Discovery, ct);

    private static async ValueTask<Stream> ConnectAllowedAsync(SocketsHttpConnectionContext ctx, PrivateNetworkAllowlist allowlist, string purpose,
        CancellationToken ct)
    {
        var addresses = await ResolveAllowedAsync(ctx.DnsEndPoint.Host, purpose, allowlist, ct)
                        ?? throw new HttpRequestException(allowlist.Entries.Count == 0
                            ? $"Connection to non-public host '{ctx.DnsEndPoint.Host}' is blocked."
                            : $"Connection to non-public host '{ctx.DnsEndPoint.Host}' is blocked (not in Network:PrivateAllowlist for {purpose}).");
        var socket = await ConnectAsync(addresses, ctx.DnsEndPoint.Port, ct);
        return new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>Primary handler for a guarded named HttpClient: no proxy (the guard must see the real destination), no redirects
    /// (a redirect could leave the checked host), connect-time public-address check.</summary>
    public static SocketsHttpHandler CreateHandler() => CreateHandler(PrivateNetworkAllowlist.Empty, NetworkPurposes.Discovery);

    /// <summary>Same as <see cref="CreateHandler()"/>, but private addresses allowlisted for <paramref name="purpose"/> are reachable.</summary>
    public static SocketsHttpHandler CreateHandler(PrivateNetworkAllowlist allowlist, string purpose) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = (ctx, ct) => ConnectAllowedAsync(ctx, allowlist, purpose, ct),
    };

    /// <summary>Handler for a named client resolved from DI (allowlist from Network:PrivateAllowlist, empty when not registered).</summary>
    public static SocketsHttpHandler CreateHandler(IServiceProvider sp, string purpose) =>
        CreateHandler((PrivateNetworkAllowlist?)sp.GetService(typeof(PrivateNetworkAllowlist)) ?? PrivateNetworkAllowlist.Empty, purpose);
}

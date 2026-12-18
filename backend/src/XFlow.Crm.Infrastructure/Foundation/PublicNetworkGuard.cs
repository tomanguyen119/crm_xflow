using System.Net;
using System.Net.Sockets;
using XFlow.Crm.Core.Security;

namespace XFlow.Crm.Infrastructure.Foundation;

/// <summary>
/// Connect-time SSRF guard shared by every outbound client whose destination an administrator can configure
/// (workflow webhooks, Zalo/SMS providers, website sync callbacks, website analysis, SMTP).
/// The host is resolved at connect time and the connection goes to an address that was checked, so DNS rebinding between a
/// validation and the request cannot reach an internal address. Policy: <see cref="NetworkAddressPolicy"/>.
/// </summary>
public static class PublicNetworkGuard
{
    /// <summary>Resolves the host and returns its addresses, or null when the host is reserved, does not resolve, or any of its
    /// addresses is not public (a host mixing public and internal records is refused as a whole).</summary>
    public static async Task<IPAddress[]?> ResolvePublicAsync(string host, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host) || NetworkAddressPolicy.IsReservedHostName(host)) return null;
        var addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(host, ct);
        return addresses.Length == 0 || addresses.Any(a => !NetworkAddressPolicy.IsPublic(a)) ? null : addresses;
    }

    /// <summary>Opens a TCP connection to one of the (public) addresses.</summary>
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
    public static async ValueTask<Stream> ConnectPublicOnlyAsync(SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var addresses = await ResolvePublicAsync(ctx.DnsEndPoint.Host, ct)
                        ?? throw new HttpRequestException($"Connection to non-public host '{ctx.DnsEndPoint.Host}' is blocked.");
        var socket = await ConnectAsync(addresses, ctx.DnsEndPoint.Port, ct);
        return new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>Primary handler for a guarded named HttpClient: no proxy (the guard must see the real destination), no redirects
    /// (a redirect could leave the checked host), connect-time public-address check.</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = ConnectPublicOnlyAsync,
    };
}

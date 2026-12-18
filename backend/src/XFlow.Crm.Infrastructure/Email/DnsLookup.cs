using DnsClient;
using DnsClient.Protocol;
using Microsoft.Extensions.Logging;

namespace XFlow.Crm.Infrastructure.Email;

/// <summary>Result of one DNS query: the record values found, or an error (server failure / timeout) distinct from "no record".</summary>
public sealed record DnsAnswer(IReadOnlyList<string> Values, string? Error = null)
{
    public static DnsAnswer None => new(Array.Empty<string>());
}

/// <summary>Live DNS lookups used to verify sending-domain records (SPF / DKIM / DMARC / CNAME).</summary>
public interface IDnsLookup
{
    /// <summary>TXT records at the name; each value is the record's strings concatenated (as receivers evaluate SPF/DKIM).</summary>
    Task<DnsAnswer> TxtAsync(string name, CancellationToken ct);
    /// <summary>CNAME target(s) at the name, lower-case without the trailing dot.</summary>
    Task<DnsAnswer> CnameAsync(string name, CancellationToken ct);
}

/// <summary>
/// <see cref="IDnsLookup"/> over DnsClient.NET. Uses the name servers in Email:DnsServers (comma separated IPs) when set, otherwise the
/// host's resolvers. Caching is disabled so a "Check now" after fixing a record sees the new value (subject to the resolver's own TTL).
/// </summary>
public sealed class DnsClientLookup : IDnsLookup
{
    private readonly LookupClient _client;
    private readonly ILogger<DnsClientLookup> _log;

    public DnsClientLookup(EmailPlatformOptions options, ILogger<DnsClientLookup> log)
    {
        _log = log;
        var servers = (options.DnsServers ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => System.Net.IPAddress.TryParse(s, out var ip) ? new NameServer(ip) : null).OfType<NameServer>().ToArray();
        var opts = servers.Length > 0 ? new LookupClientOptions(servers) : new LookupClientOptions();
        opts.UseCache = false;
        opts.Timeout = TimeSpan.FromSeconds(5);
        opts.Retries = 2;
        opts.ThrowDnsErrors = false;
        opts.UseTcpFallback = true;
        _client = new LookupClient(opts);
    }

    public Task<DnsAnswer> TxtAsync(string name, CancellationToken ct) =>
        QueryAsync(name, QueryType.TXT, r => r is TxtRecord t ? string.Concat(t.Text) : null, ct);

    public Task<DnsAnswer> CnameAsync(string name, CancellationToken ct) =>
        QueryAsync(name, QueryType.CNAME, r => r is CNameRecord c ? c.CanonicalName.Value.TrimEnd('.').ToLowerInvariant() : null, ct);

    private async Task<DnsAnswer> QueryAsync(string name, QueryType type, Func<DnsResourceRecord, string?> map, CancellationToken ct)
    {
        try
        {
            var r = await _client.QueryAsync(name, type, QueryClass.IN, ct);
            if (r.HasError && r.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain)
                return new DnsAnswer(Array.Empty<string>(), $"DNS {r.Header.ResponseCode}");
            return new DnsAnswer(r.Answers.Select(map).OfType<string>().ToList());
        }
        catch (DnsResponseException ex)
        {
            _log.LogWarning(ex, "DNS {Type} lookup of {Name} failed", type, name);
            return new DnsAnswer(Array.Empty<string>(), "DNS lookup failed: " + ex.Code);
        }
    }
}

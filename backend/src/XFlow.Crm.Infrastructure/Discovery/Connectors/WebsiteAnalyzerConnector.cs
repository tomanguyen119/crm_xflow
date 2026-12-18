using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>Blocks requests to private / loopback / link-local networks (SSRF protection for website analysis).</summary>
public interface IDiscoveryNetworkGuard
{
    /// <summary>Throws <see cref="DiscoverySourceException"/> when the host resolves to a non-public address.</summary>
    Task EnsurePublicHostAsync(string host, CancellationToken ct);
}

public sealed class DnsNetworkGuard : IDiscoveryNetworkGuard
{
    public async Task EnsurePublicHostAsync(string host, CancellationToken ct)
    {
        if (await PublicNetworkGuard.ResolvePublicAsync(host, ct) is null)
            throw new DiscoverySourceException(DiscoverySourceCodes.WebsiteAnalyzer, $"Host '{host}' does not resolve to a public address.");
    }

    /// <summary>Shared SSRF address policy (<see cref="NetworkAddressPolicy"/>).</summary>
    public static bool IsPublic(IPAddress ip) => NetworkAddressPolicy.IsPublic(ip);

    /// <summary>Socket connect callback that re-checks the resolved address at connect time (defeats DNS rebinding).</summary>
    public static ValueTask<Stream> ConnectPublicOnlyAsync(SocketsHttpConnectionContext ctx, CancellationToken ct) =>
        PublicNetworkGuard.ConnectPublicOnlyAsync(ctx, ct);
}

/// <summary>
/// Enrichment connector: fetches the PUBLIC homepage of a company found by a licensed source (robots.txt honoured,
/// 10 s timeout, 1 MB cap, User-Agent "xFlowCRM-Discovery/1.0"), and extracts title, meta description, e-mails / phones
/// visibly published on that page (with the page URL) and keyword signals. No login, no form submission, no CAPTCHA
/// handling, no crawling beyond the homepage.
/// </summary>
public sealed class WebsiteAnalyzerConnector : IDiscoveryEnrichmentConnector, ITestableDiscoveryConnector
{
    public const string HttpClientName = "discovery-web";
    public const string UserAgent = "xFlowCRM-Discovery/1.0";
    public const string RobotsToken = "xFlowCRM-Discovery";

    private static readonly HashSet<string> NonCompanyHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "facebook.com", "m.facebook.com", "fb.com", "zalo.me", "instagram.com", "linkedin.com", "youtube.com", "tiktok.com",
        "google.com", "sites.google.com", "business.site", "maps.google.com", "goo.gl", "linktr.ee", "shopee.vn", "lazada.vn"
    };

    private readonly IHttpClientFactory _http;
    private readonly IDiscoveryNetworkGuard _guard;
    private readonly ILogger<WebsiteAnalyzerConnector> _log;

    public WebsiteAnalyzerConnector(IHttpClientFactory http, IDiscoveryNetworkGuard guard, ILogger<WebsiteAnalyzerConnector> log)
    {
        _http = http; _guard = guard; _log = log;
    }

    public string SourceCode => DiscoverySourceCodes.WebsiteAnalyzer;
    public string Role => DiscoverySourceRoles.Enrichment;
    public string? CheckConfiguration(DiscoverySourceSettings settings) => null; // public pages only; no credentials needed

    /// <summary>True when the website is a social profile / marketplace page rather than the company's own domain.</summary>
    public static bool IsCompanyDomain(string? website)
    {
        var domain = ContactNormalizer.ExtractDomain(website);
        return domain is not null && !NonCompanyHosts.Contains(domain) && !NonCompanyHosts.Any(h => domain.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<CompanyEnrichment> EnrichAsync(DiscoveredCompany company, DiscoverySourceSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(company.Website)) return CompanyEnrichment.NotVerified("Nguồn dữ liệu không có website");
        var raw = company.Website.Trim();
        if (!raw.Contains("://")) raw = "https://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return CompanyEnrichment.NotVerified("Địa chỉ website không hợp lệ");
        if (!IsCompanyDomain(uri.ToString()))
            return CompanyEnrichment.NotVerified("Website là trang mạng xã hội/sàn TMĐT, không phân tích");
        if (!uri.IsDefaultPort) return CompanyEnrichment.NotVerified("Website dùng cổng không chuẩn, không phân tích");

        var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.GetInt("timeoutSeconds", 10), 1, 30));
        var maxBytes = Math.Clamp(settings.GetInt("maxBytes", 1_048_576), 16_384, 1_048_576);
        var homepage = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");

        try
        {
            await _guard.EnsurePublicHostAsync(homepage.Host, ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var client = _http.CreateClient(HttpClientName);

            var robots = await FetchRobotsAsync(client, homepage, maxBytes, cts.Token);
            if (robots.Disallowed || !RobotsTxtPolicy.IsAllowed(robots.Text, RobotsToken, "/"))
                return CompanyEnrichment.NotVerified("robots.txt không cho phép truy cập trang chủ");

            using var req = new HttpRequestMessage(HttpMethod.Get, homepage);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!res.IsSuccessStatusCode) return CompanyEnrichment.NotVerified($"Website trả về HTTP {(int)res.StatusCode}");
            var mediaType = res.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && mediaType is not ("text/html" or "application/xhtml+xml"))
                return CompanyEnrichment.NotVerified($"Nội dung không phải HTML ({mediaType})");

            var html = await ReadLimitedAsync(res.Content, maxBytes, cts.Token);
            var finalUrl = res.RequestMessage?.RequestUri?.ToString() ?? homepage.ToString();
            return WebsiteContentAnalyzer.Analyze(html, finalUrl);
        }
        catch (DiscoverySourceException ex) { return CompanyEnrichment.NotVerified(ex.Message); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return CompanyEnrichment.NotVerified($"Hết thời gian chờ ({timeout.TotalSeconds:0}s)");
        }
        catch (HttpRequestException ex)
        {
            _log.LogInformation("Website analysis of {Host} failed: {Message}", homepage.Host, ex.Message);
            return CompanyEnrichment.NotVerified("Không truy cập được website");
        }
    }

    /// <summary>Test: analyses the homepage of the given website (robots.txt and SSRF rules apply).</summary>
    public async Task<ConnectorTestResult> TestAsync(DiscoverySourceSettings settings, string? input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input)) throw XFlow.Crm.Core.Common.ValidationException.For("input", "Enter a website address to analyse.");
        var e = await EnrichAsync(new DiscoveredCompany { ExternalId = "test", Name = input.Trim(), Website = input.Trim() }, settings, ct);
        return new ConnectorTestResult(e.Verified, e.Verified ? $"Đã phân tích: {e.Title ?? e.FinalUrl}" : e.Note ?? "Không phân tích được website", null, 0,
            e.Verified ? new[] { new DiscoveredCompany { ExternalId = e.FinalUrl ?? input.Trim(), Name = e.Title ?? input.Trim(), Website = e.FinalUrl,
                Email = e.Emails.FirstOrDefault()?.Value, Phone = e.Phones.FirstOrDefault()?.Value, TaxCode = e.TaxCode?.Value } } : Array.Empty<DiscoveredCompany>());
    }

    private static async Task<(bool Disallowed, string? Text)> FetchRobotsAsync(HttpClient client, Uri homepage, int maxBytes, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(homepage, "/robots.txt"));
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.IsSuccessStatusCode) return (false, await ReadLimitedAsync(res.Content, Math.Min(maxBytes, 512_000), ct));
        // RFC 9309: 4xx = no restrictions; 5xx = server unreachable -> assume complete disallow
        return ((int)res.StatusCode >= 500, null);
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[maxBytes];
        var total = 0;
        int read;
        while (total < maxBytes && (read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), ct)) > 0) total += read;
        var charset = content.Headers.ContentType?.CharSet?.Trim('"');
        Encoding enc;
        try { enc = string.IsNullOrEmpty(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset); }
        catch (ArgumentException) { enc = Encoding.UTF8; }
        return enc.GetString(buffer, 0, total);
    }
}

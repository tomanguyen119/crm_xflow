using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Discovery;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>
/// Generic connector for a licensed JSON API / data feed (recruitment platforms, industry associations, specialised forums, partner
/// directories that give API access under contract). One instance per source code (RECRUITMENT_FEED, ASSOCIATION_FEED, FORUM_FEED,
/// PARTNER_FEED). Configuration (discovery.Sources.ConfigJson):
/// <list type="bullet">
/// <item><c>url</c> – https URL template; placeholders {query} {keyword} {province} {needs} {businessType} {page} {pageSize} {offset} {cursor}
/// are URL-encoded. <c>method</c> GET (default) or POST with <c>bodyTemplate</c> (JSON; the same placeholders are JSON-escaped).</item>
/// <item>Authentication: secret <c>apiKey</c> sent in <c>authHeader</c> (default Authorization) with <c>authPrefix</c> (default Bearer for
/// Authorization, none otherwise).</item>
/// <item>Mapping: <c>itemsPath</c> (dot path of the list), <c>fieldName</c>, <c>fieldTaxCode</c>, <c>fieldAddress</c>, <c>fieldProvince</c>,
/// <c>fieldPhone</c>, <c>fieldEmail</c>, <c>fieldWebsite</c>, <c>fieldIndustry</c>, <c>fieldEmployees</c>, <c>fieldStatus</c>, <c>fieldUrl</c>,
/// <c>fieldId</c> (defaults: name, taxCode, address, ...).</item>
/// <item>Pagination: <c>paginationMode</c> PAGE ({page}, <c>firstPage</c>), OFFSET ({offset}) or CURSOR ({cursor}, <c>nextCursorPath</c>);
/// <c>pageSize</c>, <c>maxPagesPerQuery</c>.</item>
/// </list>
/// Only fields present in the provider's response are stored (contact data only when the feed publishes it). The connector never logs in
/// to a website, scrapes HTML, solves CAPTCHAs or works around provider limits; quotas and rate limits are enforced by the source settings.
/// </summary>
public sealed class JsonFeedConnector : IDiscoverySearchConnector, ITestableDiscoveryConnector
{
    public const string HttpClientName = "discovery-feed";
    public const string ModePage = "PAGE", ModeOffset = "OFFSET", ModeCursor = "CURSOR";

    private readonly IHttpClientFactory _http;
    private readonly ILogger<JsonFeedConnector> _log;

    public JsonFeedConnector(string sourceCode, IHttpClientFactory http, ILogger<JsonFeedConnector> log)
    {
        SourceCode = sourceCode; _http = http; _log = log;
    }

    public string SourceCode { get; }
    public string Role => DiscoverySourceRoles.Search;

    private static string Mode(DiscoverySourceSettings s) => (s.Get("paginationMode") ?? ModePage).Trim().ToUpperInvariant();
    private static string Method(DiscoverySourceSettings s) => (s.Get("method") ?? "GET").Trim().ToUpperInvariant();

    public string? CheckConfiguration(DiscoverySourceSettings settings)
    {
        var url = settings.Get("url");
        if (url is null) return "Feed URL (config 'url') is not configured.";
        var probe = ConnectorHttp.Fill(url, Placeholders(new DiscoverySearchQuery("x", "x", "x", "", null), "1", 10, "0", ""));
        if (ConnectorHttp.CheckBaseUrl(probe, "Feed URL") is { } issue) return issue;
        if (Method(settings) is not ("GET" or "POST")) return "Config 'method' must be GET or POST.";
        if (Method(settings) == "POST" && settings.Get("bodyTemplate") is null) return "A POST feed needs 'bodyTemplate' (JSON request body).";
        if (Mode(settings) is not (ModePage or ModeOffset or ModeCursor)) return "Config 'paginationMode' must be PAGE, OFFSET or CURSOR.";
        if (Mode(settings) == ModeCursor && settings.Get("nextCursorPath") is null) return "CURSOR pagination needs 'nextCursorPath' (JSON path of the next cursor).";
        if (settings.Get("authHeader") is not null && settings.Secret("apiKey") is null) return "The feed requires an API key (secret 'apiKey') for the configured auth header.";
        return null;
    }

    private static Dictionary<string, string?> Placeholders(DiscoverySearchQuery q, string page, int size, string offset, string cursor) => new()
    {
        ["query"] = q.TextQuery, ["keyword"] = q.Keyword ?? q.TextQuery, ["province"] = q.Province,
        ["needs"] = q.Needs is { Count: > 0 } n ? string.Join(",", n) : null,
        ["businessType"] = q.BusinessTypes is { Count: > 0 } bt ? string.Join(",", bt) : null,
        ["page"] = page, ["pageSize"] = size.ToString(CultureInfo.InvariantCulture), ["offset"] = offset, ["cursor"] = cursor,
    };

    public async Task<DiscoverySearchPage> SearchAsync(DiscoverySearchQuery query, int pageSize, DiscoverySourceSettings settings, CancellationToken ct)
    {
        if (CheckConfiguration(settings) is { } issue) throw new DiscoverySourceException(SourceCode, issue);
        var mode = Mode(settings);
        var size = Math.Clamp(Math.Min(pageSize, settings.GetInt("pageSize", 20)), 1, 200);
        var maxPages = Math.Clamp(settings.GetInt("maxPagesPerQuery", 3), 1, 100);
        var firstPage = settings.GetInt("firstPage", 1);
        // token: PAGE -> page number, OFFSET -> offset, CURSOR -> "<pagesRead>|<cursor>"
        int pageNo; string page = "", offset = "0", cursor = "";
        switch (mode)
        {
            case ModeOffset:
                var off = int.TryParse(query.PageToken, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
                offset = off.ToString(CultureInfo.InvariantCulture); pageNo = off / size; page = (firstPage + pageNo).ToString(CultureInfo.InvariantCulture);
                break;
            case ModeCursor:
                var parts = (query.PageToken ?? "").Split('|', 2);
                pageNo = parts.Length == 2 && int.TryParse(parts[0], out var pr) ? pr : 0; cursor = parts.Length == 2 ? parts[1] : "";
                page = (firstPage + pageNo).ToString(CultureInfo.InvariantCulture);
                break;
            default:
                var pn = int.TryParse(query.PageToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : firstPage;
                pageNo = pn - firstPage; page = pn.ToString(CultureInfo.InvariantCulture);
                break;
        }

        var values = Placeholders(query, page, size, offset, cursor);
        var url = ConnectorHttp.Fill(settings.Get("url")!, values);
        using var req = new HttpRequestMessage(Method(settings) == "POST" ? HttpMethod.Post : HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (settings.Secret("apiKey") is { } key)
        {
            var header = settings.Get("authHeader") ?? "Authorization";
            var prefix = settings.Get("authPrefix") ?? (header.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ? "Bearer" : null);
            req.Headers.TryAddWithoutValidation(header, string.IsNullOrWhiteSpace(prefix) ? key : $"{prefix.Trim()} {key}");
        }
        if (Method(settings) == "POST")
            req.Content = new StringContent(FillJson(settings.Get("bodyTemplate")!, values), Encoding.UTF8, "application/json");

        var label = $"Feed {SourceCode}";
        var (status, body) = await ConnectorHttp.SendAsync(_http.CreateClient(HttpClientName), req, SourceCode, label, ct);
        if (status is < 200 or > 299) throw ConnectorHttp.HttpError(SourceCode, label, status, body);

        var list = new List<DiscoveredCompany>();
        string? nextCursor = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (ConnectorHttp.Path(doc.RootElement, settings.Get("itemsPath")) is not { ValueKind: JsonValueKind.Array } items)
                throw new DiscoverySourceException(SourceCode, $"{label}: no list at itemsPath '{settings.Get("itemsPath")}' in the response.", httpStatus: status);
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && BusinessRegistryConnector.MapGeneric(item, settings) is { } c)
                    list.Add(c with { ExternalId = Cut(SourceCode.ToLowerInvariant() + ":" + c.ExternalId, 300) });
            if (mode == ModeCursor) nextCursor = ConnectorHttp.Str(doc.RootElement, settings.Get("nextCursorPath"));
        }
        catch (JsonException) { throw new DiscoverySourceException(SourceCode, $"{label} returned a response that is not JSON.", httpStatus: status); }

        string? next = null;
        if (pageNo + 1 < maxPages)
            next = mode switch
            {
                ModeCursor => nextCursor is null ? null : $"{pageNo + 1}|{nextCursor}",
                ModeOffset => list.Count >= size ? (int.Parse(offset, CultureInfo.InvariantCulture) + size).ToString(CultureInfo.InvariantCulture) : null,
                _ => list.Count >= size ? (int.Parse(page, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture) : null,
            };
        _log.LogDebug("Feed {Source}: {Count} companies for '{Query}' (page {Page})", SourceCode, list.Count, query.TextQuery, pageNo + 1);
        return new DiscoverySearchPage(list, next, 1);
    }

    public async Task<ConnectorTestResult> TestAsync(DiscoverySourceSettings settings, string? input, CancellationToken ct)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text)) throw XFlow.Crm.Core.Common.ValidationException.For("input", "Enter a search text to test the feed.");
        var page = await SearchAsync(new DiscoverySearchQuery(text, text, null, "", null), 5, settings, ct);
        return new ConnectorTestResult(true, $"Kết nối thành công: {page.Companies.Count} doanh nghiệp.", 200, page.BillableRequests, page.Companies);
    }

    /// <summary>Replaces {name} placeholders in a JSON template with JSON-escaped string content (the template provides the quotes).</summary>
    public static string FillJson(string template, IReadOnlyDictionary<string, string?> values)
    {
        var s = template;
        foreach (var (k, v) in values)
        {
            var encoded = JsonSerializer.Serialize(v ?? "");
            s = s.Replace("{" + k + "}", encoded[1..^1], StringComparison.OrdinalIgnoreCase);
        }
        return s;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

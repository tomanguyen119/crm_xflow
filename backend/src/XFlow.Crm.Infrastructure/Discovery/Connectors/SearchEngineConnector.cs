using System.Globalization;
using System.Text.Json;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>
/// Finds company websites with a licensed web search API, for "industry keyword + province" queries. Each result whose domain is a
/// company's own site (not social networks, marketplaces or domains listed in <c>excludeDomains</c>) becomes a candidate
/// (<c>ExternalId</c> = domain, <c>Website</c> = homepage, <c>SourceUrl</c> = the result URL, name = page title). The runner then
/// analyses the public homepage (WEBSITE_ANALYZER) to verify the site and collect published contacts.
/// Providers (config <c>provider</c>):
/// <list type="bullet">
/// <item><b>GOOGLE_CSE</b> – Google Programmable Search Engine, Custom Search JSON API:
/// <c>GET https://www.googleapis.com/customsearch/v1?key&amp;cx&amp;q&amp;num&amp;start&amp;gl&amp;hl</c> (secret apiKey, config searchEngineId = cx; ≤ 10 per page, ≤ 100 results per query).</item>
/// <item><b>BING</b> – Bing Web Search API v7: <c>GET https://api.bing.microsoft.com/v7.0/search?q&amp;count&amp;offset&amp;mkt</c>, header Ocp-Apim-Subscription-Key.</item>
/// <item><b>BRAVE</b> – Brave Search API: <c>GET https://api.search.brave.com/res/v1/web/search?q&amp;count&amp;offset&amp;country&amp;search_lang</c>, header X-Subscription-Token.</item>
/// </list>
/// The optional config <c>endpoint</c> overrides the provider URL (e.g. an API gateway). One HTTP call = one billable request.
/// </summary>
public sealed class SearchEngineConnector : IDiscoverySearchConnector, ITestableDiscoveryConnector
{
    public const string HttpClientName = "discovery-search";
    public const string GoogleCse = "GOOGLE_CSE", Bing = "BING", Brave = "BRAVE";
    public static readonly IReadOnlyDictionary<string, string> DefaultEndpoints = new Dictionary<string, string>
    {
        [GoogleCse] = "https://www.googleapis.com/customsearch/v1",
        [Bing] = "https://api.bing.microsoft.com/v7.0/search",
        [Brave] = "https://api.search.brave.com/res/v1/web/search",
    };

    private readonly IHttpClientFactory _http;

    public SearchEngineConnector(IHttpClientFactory http) => _http = http;

    public string SourceCode => DiscoverySourceCodes.SearchEngine;
    public string Role => DiscoverySourceRoles.Search;

    private static string Provider(DiscoverySourceSettings s) => (s.Get("provider") ?? GoogleCse).Trim().ToUpperInvariant();

    private static string Label(string provider) => provider switch
    {
        GoogleCse => "Google Custom Search API", Bing => "Bing Web Search API", Brave => "Brave Search API", _ => "Search API",
    };

    public string? CheckConfiguration(DiscoverySourceSettings settings)
    {
        var provider = Provider(settings);
        if (!DefaultEndpoints.ContainsKey(provider)) return $"Unknown search provider '{provider}' (use GOOGLE_CSE, BING or BRAVE).";
        if (settings.Secret("apiKey") is null) return $"{Label(provider)} key (secret 'apiKey') is not configured.";
        if (provider == GoogleCse && settings.Get("searchEngineId") is null) return "Google Programmable Search Engine ID (config 'searchEngineId', the 'cx' value) is not configured.";
        if (settings.Get("endpoint") is { } ep && ConnectorHttp.CheckBaseUrl(ep, "Search API endpoint") is { } issue) return issue;
        return null;
    }

    /// <summary>Campaign software needs as an OR group of quoted phrases (max 3), understood by Google, Bing and Brave.</summary>
    public static string? NeedsClause(IReadOnlyList<string>? needs)
    {
        var list = (needs ?? Array.Empty<string>()).Select(n => n.Replace("\"", "").Trim()).Where(n => n.Length > 0).Take(3).ToList();
        return list.Count == 0 ? null : list.Count == 1 ? $"\"{list[0]}\"" : "(" + string.Join(" OR ", list.Select(n => $"\"{n}\"")) + ")";
    }

    public async Task<DiscoverySearchPage> SearchAsync(DiscoverySearchQuery query, int pageSize, DiscoverySourceSettings settings, CancellationToken ct)
    {
        if (CheckConfiguration(settings) is { } issue) throw new DiscoverySourceException(SourceCode, issue);
        var provider = Provider(settings);
        var key = settings.Secret("apiKey")!;
        var endpoint = (settings.Get("endpoint") ?? DefaultEndpoints[provider]).Trim();
        var maxPerPage = provider == Brave ? 20 : provider == Bing ? 50 : 10;
        var size = Math.Clamp(Math.Min(pageSize, settings.GetInt("pageSize", 10)), 1, maxPerPage);
        var pageIndex = int.TryParse(query.PageToken, NumberStyles.None, CultureInfo.InvariantCulture, out var pi) ? pi : 0;
        var maxPages = Math.Clamp(settings.GetInt("maxPagesPerQuery", 3), 1, provider == Brave ? 10 : 10);
        var q = string.Join(' ', new[] { settings.Get("querySuffix") is { } pre ? pre.Trim() : null, query.TextQuery, NeedsClause(query.Needs) }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        var lang = settings.Get("language") ?? "vi";
        var country = settings.Get("country") ?? "VN";

        var p = new List<KeyValuePair<string, string>> { new("q", q) };
        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        switch (provider)
        {
            case GoogleCse:
                p.Add(new("key", key)); p.Add(new("cx", settings.Get("searchEngineId")!)); p.Add(new("num", size.ToString(CultureInfo.InvariantCulture)));
                p.Add(new("start", (1 + pageIndex * size).ToString(CultureInfo.InvariantCulture))); p.Add(new("gl", country.ToLowerInvariant())); p.Add(new("hl", lang));
                break;
            case Bing:
                p.Add(new("count", size.ToString(CultureInfo.InvariantCulture))); p.Add(new("offset", (pageIndex * size).ToString(CultureInfo.InvariantCulture)));
                p.Add(new("mkt", $"{lang}-{country.ToUpperInvariant()}")); p.Add(new("responseFilter", "Webpages"));
                req.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key);
                break;
            default:
                p.Add(new("count", size.ToString(CultureInfo.InvariantCulture))); p.Add(new("offset", pageIndex.ToString(CultureInfo.InvariantCulture)));
                p.Add(new("country", country.ToUpperInvariant())); p.Add(new("search_lang", lang));
                req.Headers.TryAddWithoutValidation("X-Subscription-Token", key);
                break;
        }
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.RequestUri = new Uri(endpoint + (endpoint.Contains('?') ? "&" : "?") + string.Join('&', p.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")));

        var (status, body) = await ConnectorHttp.SendAsync(_http.CreateClient(HttpClientName), req, SourceCode, Label(provider), ct);
        if (status is < 200 or > 299) throw ConnectorHttp.HttpError(SourceCode, Label(provider), status, body);
        var (results, more) = Parse(provider, body);
        var excluded = (settings.Get("excludeDomains") ?? "").Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToLowerInvariant().TrimStart('.')).ToHashSet();
        var companies = ToCompanies(results, excluded);
        var next = more && results.Count > 0 && pageIndex + 1 < maxPages ? (pageIndex + 1).ToString(CultureInfo.InvariantCulture) : null;
        return new DiscoverySearchPage(companies, next, 1);
    }

    public async Task<ConnectorTestResult> TestAsync(DiscoverySourceSettings settings, string? input, CancellationToken ct)
    {
        var text = string.IsNullOrWhiteSpace(input) ? "công ty xây dựng Hà Nội" : input.Trim();
        var page = await SearchAsync(new DiscoverySearchQuery(text, text, null, "", null), 5, settings, ct);
        return new ConnectorTestResult(true, $"Kết nối thành công: {page.Companies.Count} website doanh nghiệp cho \"{text}\".", 200, page.BillableRequests, page.Companies);
    }

    public sealed record WebResult(string Title, string Url, string? Snippet, string Raw);

    /// <summary>Parses a provider response into web results and whether more pages exist (public for tests).</summary>
    public static (IReadOnlyList<WebResult> Results, bool More) Parse(string provider, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<WebResult>();
        bool more;
        switch (provider)
        {
            case GoogleCse:
                if (ConnectorHttp.Path(root, "items") is { ValueKind: JsonValueKind.Array } items)
                    foreach (var i in items.EnumerateArray())
                        Add(i, "title", "link", "snippet");
                more = ConnectorHttp.Path(root, "queries.nextPage") is { ValueKind: JsonValueKind.Array } np && np.GetArrayLength() > 0;
                break;
            case Bing:
                if (ConnectorHttp.Path(root, "webPages.value") is { ValueKind: JsonValueKind.Array } values)
                    foreach (var i in values.EnumerateArray())
                        Add(i, "name", "url", "snippet");
                more = list.Count > 0 && (ConnectorHttp.Int(root, "webPages.totalEstimatedMatches") ?? 0) > list.Count;
                break;
            default:
                if (ConnectorHttp.Path(root, "web.results") is { ValueKind: JsonValueKind.Array } results)
                    foreach (var i in results.EnumerateArray())
                        Add(i, "title", "url", "description");
                more = ConnectorHttp.Path(root, "query.more_results_available") is { ValueKind: JsonValueKind.True };
                break;
        }
        return (list, more);

        void Add(JsonElement i, string title, string url, string snippet)
        {
            var u = ConnectorHttp.Str(i, url);
            if (u is null) return;
            list.Add(new WebResult(ConnectorHttp.Str(i, title) ?? "", u, ConnectorHttp.Str(i, snippet), i.GetRawText()));
        }
    }

    /// <summary>One candidate per company domain; social networks, marketplaces and excluded domains are dropped.</summary>
    public static IReadOnlyList<DiscoveredCompany> ToCompanies(IEnumerable<WebResult> results, IReadOnlySet<string> excludedDomains)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<DiscoveredCompany>();
        foreach (var r in results)
        {
            if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
            var domain = ContactNormalizer.ExtractDomain(r.Url);
            if (domain is null || !WebsiteAnalyzerConnector.IsCompanyDomain(r.Url)) continue;
            if (excludedDomains.Any(d => domain == d || domain.EndsWith("." + d, StringComparison.OrdinalIgnoreCase))) continue;
            if (!seen.Add(domain)) continue;
            list.Add(new DiscoveredCompany
            {
                ExternalId = domain,
                Name = CompanyNameFromTitle(r.Title, domain),
                Website = uri.GetLeftPart(UriPartial.Authority) + "/",
                SourceUrl = r.Url.Length <= 1000 ? r.Url : null,
                RawJson = r.Raw,
            });
        }
        return list;
    }

    /// <summary>Page titles look like "Công ty ABC | Thi công nhà xưởng" — the segment naming the company is kept (else the first one).</summary>
    public static string CompanyNameFromTitle(string? title, string domain)
    {
        if (string.IsNullOrWhiteSpace(title)) return domain;
        var parts = title.Split(new[] { " | ", " - ", " – ", " — ", " :: ", " » " }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 1).ToList();
        if (parts.Count == 0) return domain;
        var company = parts.FirstOrDefault(p =>
        {
            var n = ContactNormalizer.RemoveDiacritics(p).ToLowerInvariant();
            return n.Contains("cong ty") || n.Contains("tnhh") || n.Contains("co phan") || n.Contains("jsc") || n.Contains("co., ltd") || n.Contains("company") || n.Contains("tap doan");
        });
        var name = company ?? parts[0];
        return name.Length <= 300 ? name : name[..300];
    }
}

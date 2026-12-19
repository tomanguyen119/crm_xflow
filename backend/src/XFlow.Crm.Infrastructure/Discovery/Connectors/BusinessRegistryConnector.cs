using System.Text.Json;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>
/// Vietnamese enterprise information by tax code (mã số thuế) or name through a licensed HTTP API. Two provider modes:
/// <list type="bullet">
/// <item><b>VIETQR</b> – VietQR business lookup <c>GET {baseUrl}/business/{taxCode}</c> (default base URL https://api.vietqr.io/v2;
/// headers <c>x-client-id</c> / <c>x-api-key</c> sent when the secrets clientId / apiKey are set). Response
/// <c>{ code: "00", desc, data: { id, name, internationalName, shortName, address } }</c>. Tax-code lookup only (no search by name).</item>
/// <item><b>GENERIC</b> – any paid VN business-data API returning JSON: <c>lookupPath</c> / <c>searchPath</c> URL templates
/// ({taxCode}, {query}, {keyword}, {province}, {page}, {pageSize}), the API key header (<c>apiKeyHeader</c>, <c>apiKeyPrefix</c>)
/// and JSON paths of the result list (<c>itemsPath</c>), the single item (<c>itemPath</c>) and each field (<c>field*</c>).</item>
/// </list>
/// Only fields returned by the provider are stored. No scraping of web pages: the connector only calls the configured API.
/// </summary>
public sealed class BusinessRegistryConnector : IDiscoverySearchConnector, IBusinessRegistryConnector, ITestableDiscoveryConnector
{
    public const string HttpClientName = "discovery-registry";
    public const string ProviderVietQr = "VIETQR", ProviderGeneric = "GENERIC";
    public const string DefaultVietQrBaseUrl = "https://api.vietqr.io/v2";

    private readonly IHttpClientFactory _http;
    private readonly ILogger<BusinessRegistryConnector> _log;

    public BusinessRegistryConnector(IHttpClientFactory http, ILogger<BusinessRegistryConnector> log) { _http = http; _log = log; }

    public string SourceCode => DiscoverySourceCodes.BusinessRegistry;
    public string Role => DiscoverySourceRoles.Search;

    private static string Provider(DiscoverySourceSettings s) => (s.Get("provider") ?? ProviderVietQr).Trim().ToUpperInvariant();
    private static string BaseUrl(DiscoverySourceSettings s) => (s.Get("baseUrl") ?? (Provider(s) == ProviderVietQr ? DefaultVietQrBaseUrl : "")).Trim();

    public string? CheckConfiguration(DiscoverySourceSettings settings)
    {
        var provider = Provider(settings);
        if (provider is not (ProviderVietQr or ProviderGeneric)) return $"Unknown business registry provider '{provider}' (use VIETQR or GENERIC).";
        if (ConnectorHttp.CheckBaseUrl(BaseUrl(settings), "Business registry API base URL") is { } issue) return issue;
        if (provider == ProviderGeneric)
        {
            if (settings.Secret("apiKey") is null) return "Business registry API key (secret 'apiKey') is not configured.";
            if (settings.Get("lookupPath") is null && settings.Get("searchPath") is null)
                return "Configure 'lookupPath' (tax code lookup) and/or 'searchPath' (search by name/keyword) of the provider API.";
        }
        return null;
    }

    public string? CheckSearchConfiguration(DiscoverySourceSettings settings)
    {
        if (CheckConfiguration(settings) is { } issue) return issue;
        return Provider(settings) == ProviderGeneric && settings.Get("searchPath") is not null
            ? null
            : "The configured business registry provider only supports tax-code lookup; set provider GENERIC with a 'searchPath' to use it as a campaign search source.";
    }

    private HttpRequestMessage Request(DiscoverySourceSettings s, string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (Provider(s) == ProviderVietQr)
        {
            if (s.Secret("clientId") is { } cid) req.Headers.TryAddWithoutValidation("x-client-id", cid);
            if (s.Secret("apiKey") is { } key) req.Headers.TryAddWithoutValidation("x-api-key", key);
        }
        else if (s.Secret("apiKey") is { } key)
        {
            var header = s.Get("apiKeyHeader") ?? "Authorization";
            var prefix = s.Get("apiKeyPrefix") ?? (header.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ? "Bearer" : null);
            req.Headers.TryAddWithoutValidation(header, string.IsNullOrWhiteSpace(prefix) ? key : $"{prefix.Trim()} {key}");
        }
        return req;
    }

    /// <summary>Lookup with the provider's own message (used by test connection).</summary>
    private async Task<(DiscoveredCompany? Company, string? ProviderMessage, int Status)> LookupCoreAsync(string taxCode, DiscoverySourceSettings settings, CancellationToken ct)
    {
        if (CheckConfiguration(settings) is { } issue) throw new DiscoverySourceException(SourceCode, issue);
        var provider = Provider(settings);
        string url;
        if (provider == ProviderVietQr) url = ConnectorHttp.Combine(BaseUrl(settings), "business/" + Uri.EscapeDataString(taxCode));
        else
        {
            var path = settings.Get("lookupPath") ?? throw new DiscoverySourceException(SourceCode, "The provider has no 'lookupPath' configured (tax code lookup is not available).");
            url = ConnectorHttp.Combine(BaseUrl(settings), ConnectorHttp.Fill(path, new Dictionary<string, string?> { ["taxCode"] = taxCode }));
        }

        using var req = Request(settings, url);
        var (status, body) = await ConnectorHttp.SendAsync(_http.CreateClient(HttpClientName), req, SourceCode, "Business registry API", ct);
        if (status == 404) return (null, ConnectorHttp.ErrorMessage(body) ?? "not found", status);
        if (status is < 200 or > 299) throw ConnectorHttp.HttpError(SourceCode, "Business registry API", status, body);

        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException) { throw new DiscoverySourceException(SourceCode, "Business registry API returned a response that is not JSON.", httpStatus: status); }
        using (doc)
        {
            if (provider == ProviderVietQr)
            {
                var code = ConnectorHttp.Str(doc.RootElement, "code");
                var desc = ConnectorHttp.Str(doc.RootElement, "desc");
                if (code != "00" || ConnectorHttp.Path(doc.RootElement, "data") is not { ValueKind: JsonValueKind.Object } data)
                    return (null, desc ?? $"code {code}", status);
                return (ParseVietQr(data, taxCode), desc, status);
            }
            var item = ConnectorHttp.Path(doc.RootElement, settings.Get("itemPath"));
            if (item is not { ValueKind: JsonValueKind.Object } obj) return (null, "not found", status);
            return (MapGeneric(obj, settings), null, status);
        }
    }

    public async Task<DiscoveredCompany?> LookupByTaxCodeAsync(string taxCode, DiscoverySourceSettings settings, CancellationToken ct)
    {
        var normalized = ContactNormalizer.NormalizeTaxCode(taxCode) ?? throw new DiscoverySourceException(SourceCode, $"'{taxCode}' is not a valid tax code.");
        var (company, message, _) = await LookupCoreAsync(normalized, settings, ct);
        if (company is null) _log.LogInformation("Business registry has no enterprise with tax code {TaxCode}: {Message}", normalized, message);
        return company;
    }

    public async Task<DiscoverySearchPage> SearchAsync(DiscoverySearchQuery query, int pageSize, DiscoverySourceSettings settings, CancellationToken ct)
    {
        if (CheckSearchConfiguration(settings) is { } issue) throw new DiscoverySourceException(SourceCode, issue);
        var size = Math.Clamp(Math.Min(pageSize, settings.GetInt("pageSize", 20)), 1, 100);
        var firstPage = settings.GetInt("firstPage", 1);
        var page = int.TryParse(query.PageToken, out var p) ? p : firstPage;
        var url = ConnectorHttp.Combine(BaseUrl(settings), ConnectorHttp.Fill(settings.Get("searchPath")!, new Dictionary<string, string?>
        {
            ["query"] = query.TextQuery, ["keyword"] = query.Keyword ?? query.TextQuery, ["province"] = query.Province, ["page"] = page.ToString(),
            ["pageSize"] = size.ToString(), ["needs"] = query.Needs is { Count: > 0 } n ? string.Join(",", n) : null,
            ["businessType"] = query.BusinessTypes is { Count: > 0 } bt ? string.Join(",", bt) : null,
        }));
        using var req = Request(settings, url);
        var (status, body) = await ConnectorHttp.SendAsync(_http.CreateClient(HttpClientName), req, SourceCode, "Business registry API", ct);
        if (status is < 200 or > 299) throw ConnectorHttp.HttpError(SourceCode, "Business registry API", status, body);
        var list = new List<DiscoveredCompany>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (ConnectorHttp.Path(doc.RootElement, settings.Get("itemsPath")) is { ValueKind: JsonValueKind.Array } items)
                foreach (var item in items.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && MapGeneric(item, settings) is { } c) list.Add(c);
        }
        catch (JsonException) { throw new DiscoverySourceException(SourceCode, "Business registry API returned a response that is not JSON.", httpStatus: status); }
        var maxPages = settings.GetInt("maxPagesPerQuery", 5);
        var next = list.Count >= size && page - firstPage + 1 < maxPages ? (page + 1).ToString() : null;
        return new DiscoverySearchPage(list, next, 1);
    }

    public async Task<ConnectorTestResult> TestAsync(DiscoverySourceSettings settings, string? input, CancellationToken ct)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text)) throw XFlow.Crm.Core.Common.ValidationException.For("input", "Enter a tax code (or a company name when the provider supports search) to test the connection.");
        if (ContactNormalizer.NormalizeTaxCode(text) is { } tax)
        {
            var (company, message, status) = await LookupCoreAsync(tax, settings, ct);
            return company is null
                ? new ConnectorTestResult(true, $"Kết nối thành công; không tìm thấy doanh nghiệp có MST {tax} ({message}).", status, 1, Array.Empty<DiscoveredCompany>())
                : new ConnectorTestResult(true, $"Kết nối thành công: {company.Name}", status, 1, new[] { company });
        }
        var page = await SearchAsync(new DiscoverySearchQuery(text, text, null, "", null), 5, settings, ct);
        return new ConnectorTestResult(true, $"Kết nối thành công: {page.Companies.Count} doanh nghiệp.", 200, page.BillableRequests, page.Companies);
    }

    public static DiscoveredCompany ParseVietQr(JsonElement data, string taxCode)
    {
        var id = ConnectorHttp.Str(data, "id") ?? taxCode;
        return new DiscoveredCompany
        {
            ExternalId = "tax:" + id,
            Name = ConnectorHttp.Str(data, "name") ?? ConnectorHttp.Str(data, "internationalName") ?? id,
            TaxCode = ContactNormalizer.NormalizeTaxCode(id) ?? taxCode,
            Address = ConnectorHttp.Str(data, "address"),
            RawJson = data.GetRawText(),
        };
    }

    public static DiscoveredCompany? MapGeneric(JsonElement item, DiscoverySourceSettings s)
    {
        string? F(string key, string fallback) => ConnectorHttp.Str(item, s.Get(key) ?? fallback);
        var name = F("fieldName", "name");
        if (string.IsNullOrWhiteSpace(name)) return null;
        var tax = ContactNormalizer.NormalizeTaxCode(F("fieldTaxCode", "taxCode"));
        var id = F("fieldId", s.Get("fieldTaxCode") ?? "taxCode");
        var externalId = tax is not null ? "tax:" + tax : id is not null ? "id:" + id : "name:" + (ContactNormalizer.NormalizeCompanyName(name) ?? name);
        var url = F("fieldUrl", "url");
        return new DiscoveredCompany
        {
            ExternalId = externalId.Length <= 300 ? externalId : externalId[..300],
            Name = name,
            TaxCode = tax,
            Address = F("fieldAddress", "address"),
            Province = F("fieldProvince", "province"),
            Phone = F("fieldPhone", "phone"),
            Email = ContactNormalizer.NormalizeEmail(F("fieldEmail", "email")),
            Website = F("fieldWebsite", "website"),
            Industry = F("fieldIndustry", "industry"),
            EmployeeCount = ConnectorHttp.Int(item, s.Get("fieldEmployees") ?? "employeeCount"),
            BusinessStatus = F("fieldStatus", "status") is { } st ? (st.Length <= 40 ? st : st[..40]) : null,
            SourceUrl = url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? url : null,
            RawJson = item.GetRawText(),
        };
    }
}

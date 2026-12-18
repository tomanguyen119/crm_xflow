using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Discovery;

namespace XFlow.Crm.Infrastructure.Discovery.Connectors;

/// <summary>
/// Google Places API (New) Text Search: POST https://places.googleapis.com/v1/places:searchText with X-Goog-Api-Key and
/// X-Goog-FieldMask. Each HTTP call is one billable request. Only fields returned by Google are stored; the place's
/// Google Maps URL is kept as the source URL. Usage is subject to the Google Maps Platform Terms of Service.
/// </summary>
public sealed class GooglePlacesConnector : IDiscoverySearchConnector, ITestableDiscoveryConnector
{
    public const string HttpClientName = "discovery-places";
    public const string Endpoint = "https://places.googleapis.com/v1/places:searchText";
    public const string FieldMask =
        "places.id,places.displayName,places.formattedAddress,places.addressComponents,places.nationalPhoneNumber," +
        "places.internationalPhoneNumber,places.websiteUri,places.types,places.primaryType,places.primaryTypeDisplayName," +
        "places.businessStatus,places.googleMapsUri,nextPageToken";

    private readonly IHttpClientFactory _http;
    private readonly ILogger<GooglePlacesConnector> _log;

    public GooglePlacesConnector(IHttpClientFactory http, ILogger<GooglePlacesConnector> log) { _http = http; _log = log; }

    public string SourceCode => DiscoverySourceCodes.GooglePlaces;
    public string Role => DiscoverySourceRoles.Search;

    public string? CheckConfiguration(DiscoverySourceSettings settings) =>
        settings.Secret("apiKey") is null ? "Google Places API key (secret 'apiKey') is not configured." : null;

    public async Task<DiscoverySearchPage> SearchAsync(DiscoverySearchQuery query, int pageSize, DiscoverySourceSettings settings, CancellationToken ct)
    {
        var apiKey = settings.Secret("apiKey") ?? throw new DiscoverySourceException(SourceCode, "Google Places API key is not configured.");
        var body = new Dictionary<string, object?>
        {
            ["textQuery"] = query.TextQuery,
            ["languageCode"] = settings.Get("languageCode") ?? "vi",
            ["regionCode"] = settings.Get("regionCode") ?? "VN",
            ["pageSize"] = Math.Clamp(Math.Min(pageSize, settings.GetInt("pageSize", 20)), 1, 20),
        };
        if (!string.IsNullOrEmpty(query.PageToken)) body["pageToken"] = query.PageToken;

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(body) };
        req.Headers.Add("X-Goog-Api-Key", apiKey);
        req.Headers.Add("X-Goog-FieldMask", FieldMask);

        HttpResponseMessage res;
        try
        {
            res = await _http.CreateClient(HttpClientName).SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new DiscoverySourceException(SourceCode, $"Google Places API is unreachable: {ex.Message}", ex);
        }

        using (res)
        {
            var json = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                var message = TryReadError(json) ?? res.ReasonPhrase ?? "request failed";
                _log.LogWarning("Google Places search failed {Status}: {Message}", (int)res.StatusCode, message);
                throw new DiscoverySourceException(SourceCode, $"Google Places API error {(int)res.StatusCode}: {message}", httpStatus: (int)res.StatusCode);
            }
            return Parse(json);
        }
    }

    /// <summary>Test connection: one real Text Search request (page size 3) with the given text.</summary>
    public async Task<ConnectorTestResult> TestAsync(DiscoverySourceSettings settings, string? input, CancellationToken ct)
    {
        var text = string.IsNullOrWhiteSpace(input) ? "công ty xây dựng Hà Nội" : input.Trim();
        var page = await SearchAsync(new DiscoverySearchQuery(text, text, null, "", null), 3, settings, ct);
        return new ConnectorTestResult(true, $"Kết nối thành công: {page.Companies.Count} địa điểm cho \"{text}\".", 200, page.BillableRequests, page.Companies);
    }

    /// <summary>Parses a searchText response (public for tests and for re-processing stored raw JSON).</summary>
    public static DiscoverySearchPage Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<DiscoveredCompany>();
        if (root.TryGetProperty("places", out var places) && places.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in places.EnumerateArray())
            {
                var id = Str(p, "id");
                var name = p.TryGetProperty("displayName", out var dn) ? Str(dn, "text") : null;
                if (id is null || string.IsNullOrWhiteSpace(name)) continue;

                string? province = null;
                if (p.TryGetProperty("addressComponents", out var comps) && comps.ValueKind == JsonValueKind.Array)
                    foreach (var c in comps.EnumerateArray())
                        if (c.TryGetProperty("types", out var t) && t.EnumerateArray().Any(x => x.GetString() == "administrative_area_level_1"))
                        { province = Str(c, "longText"); break; }

                var types = p.TryGetProperty("types", out var ty) && ty.ValueKind == JsonValueKind.Array
                    ? ty.EnumerateArray().Select(x => x.GetString()).Where(x => x is not null).Cast<string>().ToList()
                    : new List<string>();
                var primary = Str(p, "primaryType");
                if (primary is not null && !types.Contains(primary)) types.Insert(0, primary);
                else if (primary is not null) { types.Remove(primary); types.Insert(0, primary); }

                list.Add(new DiscoveredCompany
                {
                    ExternalId = id,
                    Name = name.Trim(),
                    Address = Str(p, "formattedAddress"),
                    Province = province,
                    Phone = Str(p, "nationalPhoneNumber") ?? Str(p, "internationalPhoneNumber"),
                    Website = Str(p, "websiteUri"),
                    Types = types,
                    PrimaryTypeLabel = p.TryGetProperty("primaryTypeDisplayName", out var pt) ? Str(pt, "text") : null,
                    BusinessStatus = Str(p, "businessStatus"),
                    SourceUrl = Str(p, "googleMapsUri"),
                    RawJson = p.GetRawText(),
                });
            }
        }
        var next = root.TryGetProperty("nextPageToken", out var npt) && npt.ValueKind == JsonValueKind.String ? npt.GetString() : null;
        return new DiscoverySearchPage(list, string.IsNullOrEmpty(next) ? null : next, 1);
    }

    private static string? Str(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim() : null;

    private static string? TryReadError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("error", out var err) ? Str(err, "message") : null;
        }
        catch (JsonException) { return null; }
    }
}

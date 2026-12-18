using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

public sealed class ZnsTemplateDto
{
    public long Id { get; set; }
    public string ZaloTemplateId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Quality { get; set; }
    public string? Tag { get; set; }
    public decimal? Price { get; set; }
    public string? PreviewUrl { get; set; }
    public string? ParamsJson { get; set; }
    public bool IsAvailable { get; set; }
    public DateTime SyncedAt { get; set; }
    public int MappedCount { get; set; }
    public IReadOnlyList<ZnsParam> Params => ZnsParams.Parse(ParamsJson);
}

public sealed record ZnsSyncResult(int Total, int Created, int Updated, int Unavailable);

public sealed class ZnsMappingInput
{
    /// <summary>CRM template code (MessageTemplates.Code, channel ZALO).</summary>
    public string? Code { get; set; }
    public string? Name { get; set; }
    public string? Language { get; set; }
    /// <summary>ZNS parameter → value template, e.g. {"customer_name":"{{contactName}}"}.</summary>
    public Dictionary<string, string?>? Params { get; set; }
}

/// <summary>
/// ZNS templates: sync from Zalo (template list + detail APIs), map their parameters to CRM template variables (creates / updates the
/// ZALO MessageTemplate whose body is the parameter JSON) and validate the data of each send against the approved template.
/// </summary>
public sealed class ZnsTemplateService
{
    public const string HttpClientName = "zalo-template";
    private static readonly Regex PlaceholderOnly = new(@"\{\{\s*[a-zA-Z0-9_.]+\s*\}\}", RegexOptions.Compiled);
    private readonly IDbConnectionFactory _db;
    private readonly IProviderSettingsStore _settings;
    private readonly IZaloAccessTokenSource _tokens;
    private readonly IHttpClientFactory _http;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly MessagingAdminService _templates;
    private readonly ILogger<ZnsTemplateService> _log;

    public ZnsTemplateService(IDbConnectionFactory db, IProviderSettingsStore settings, IZaloAccessTokenSource tokens, IHttpClientFactory http, IAuditWriter audit,
        IClock clock, MessagingAdminService templates, ILogger<ZnsTemplateService> log)
    { _db = db; _settings = settings; _tokens = tokens; _http = http; _audit = audit; _clock = clock; _templates = templates; _log = log; }

    private const string Select = @"SELECT z.Id, z.ZaloTemplateId, z.Name, z.Status, z.Quality, z.Tag, z.Price, z.PreviewUrl, z.ParamsJson, z.IsAvailable, z.SyncedAt,
    (SELECT COUNT(*) FROM mkt.MessageTemplates t WHERE t.Channel='ZALO' AND t.IsDeleted=0 AND t.ProviderTemplateId = z.ZaloTemplateId) AS MappedCount
FROM mkt.ZnsTemplates z";

    public async Task<PagedResult<ZnsTemplateDto>> ListAsync(PageRequest page, string? status, CancellationToken ct)
    {
        var where = "(@status IS NULL OR z.Status=@status) AND (@search IS NULL OR z.Name LIKE @like OR z.ZaloTemplateId LIKE @like)";
        var p = new { status, search = page.Search, like = $"%{page.Search}%", page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM mkt.ZnsTemplates z WHERE {where}", p, cancellationToken: ct));
        var items = await conn.QueryAsync<ZnsTemplateDto>(new CommandDefinition(
            $"{Select} WHERE {where} ORDER BY z.IsAvailable DESC, z.Name OFFSET @Offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<ZnsTemplateDto>(items.ToList(), total, page.SafePage, page.SafePageSize);
    }

    public async Task<ZnsTemplateDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ZnsTemplateDto>(new CommandDefinition($"{Select} WHERE z.Id=@id", new { id }, cancellationToken: ct))
               ?? throw new NotFoundException("ZnsTemplate", id);
    }

    public async Task<IReadOnlyList<TemplateItem>> MappingsAsync(long id, CancellationToken ct)
    {
        var z = await GetAsync(id, ct);
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<TemplateItem>(new CommandDefinition(@"SELECT Id, Code, Channel, Purpose, Language, Name, Subject, Body, ProviderTemplateId, ProductLine,
    IsActive, CreatedAt, UpdatedAt FROM mkt.MessageTemplates WHERE Channel='ZALO' AND IsDeleted=0 AND ProviderTemplateId=@tid ORDER BY Code, Language",
            new { tid = z.ZaloTemplateId }, cancellationToken: ct))).ToList();
    }

    /// <summary>Pulls every template of the OA (paged list), then the detail (parameters, quality, price) of each one.</summary>
    public async Task<ZnsSyncResult> SyncAsync(CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        var token = await TokenOrThrowAsync(ct);
        var baseUrl = s["templateApiUrl"]!.TrimEnd('/');
        var ids = new List<string>();
        for (var offset = 0; offset < 5000; offset += 100)
        {
            var root = await GetAsync($"{baseUrl}/all?offset={offset}&limit=100", token, ct);
            var data = root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array ? d : default;
            if (data.ValueKind != JsonValueKind.Array) break;
            var n = 0;
            foreach (var t in data.EnumerateArray())
            {
                n++;
                if (t.TryGetProperty("templateId", out var tid)) ids.Add(tid.ValueKind == JsonValueKind.String ? tid.GetString()! : tid.GetRawText());
            }
            var total = root.TryGetProperty("metadata", out var m) && m.TryGetProperty("total", out var tot) && tot.TryGetInt32(out var tv) ? tv : (int?)null;
            if (n < 100 || (total is not null && offset + n >= total)) break;
        }
        var now = _clock.UtcNow;
        int created = 0, updated = 0;
        await using var conn = await _db.OpenAsync(ct);
        foreach (var id in ids.Distinct())
        {
            var root = await GetAsync($"{baseUrl}/info/v2?template_id={Uri.EscapeDataString(id)}", token, ct);
            if (!root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object) continue;
            string? Str(string n) => d.TryGetProperty(n, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : v.GetRawText()) : null;
            var paramsJson = d.TryGetProperty("listParams", out var lp) && lp.ValueKind == JsonValueKind.Array
                ? JsonSerializer.Serialize(ZnsParams.FromElement(lp), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                : null;
            var price = decimal.TryParse(Str("price"), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var pr) ? pr : (decimal?)null;
            var isNew = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
MERGE mkt.ZnsTemplates WITH (HOLDLOCK) AS t USING (SELECT @id AS ZaloTemplateId) AS s ON t.ZaloTemplateId = s.ZaloTemplateId
WHEN MATCHED THEN UPDATE SET Name=@name, Status=@status, Quality=@quality, Tag=@tag, Price=@price, PreviewUrl=@preview, ParamsJson=@paramsJson, IsAvailable=1, SyncedAt=@now
WHEN NOT MATCHED THEN INSERT (ZaloTemplateId, Name, Status, Quality, Tag, Price, PreviewUrl, ParamsJson, IsAvailable, SyncedAt)
    VALUES (@id, @name, @status, @quality, @tag, @price, @preview, @paramsJson, 1, @now)
OUTPUT CASE WHEN $action = 'INSERT' THEN 1 ELSE 0 END;",
                new
                {
                    id, name = Cut(Str("templateName") ?? id, 300), status = Cut(Str("status") ?? "UNKNOWN", 30), quality = Cut(Str("templateQuality"), 20),
                    tag = Cut(Str("templateTag"), 30), price, preview = Cut(Str("previewUrl"), 1000), paramsJson, now
                }, cancellationToken: ct));
            if (isNew == 1) created++; else updated++;
        }
        var seen = ids.Distinct().ToList();
        var unavailable = await conn.ExecuteAsync(new CommandDefinition(seen.Count == 0
            ? "UPDATE mkt.ZnsTemplates SET IsAvailable=0 WHERE IsAvailable=1"
            : "UPDATE mkt.ZnsTemplates SET IsAvailable=0 WHERE IsAvailable=1 AND ZaloTemplateId NOT IN @seen", new { seen }, cancellationToken: ct));
        var result = new ZnsSyncResult(ids.Distinct().Count(), created, updated, unavailable);
        await _audit.WriteAsync(conn, null, "zalo.zns_templates_synced", "SETTINGS", null, null, result, ct);
        _log.LogInformation("ZNS templates synced: {@Result}", result);
        return result;
    }

    /// <summary>Creates or updates the CRM ZALO template (code + language) that sends this ZNS template with the given parameter mapping.</summary>
    public async Task<TemplateItem> SaveMappingAsync(long id, ZnsMappingInput input, CancellationToken ct)
    {
        var z = await GetAsync(id, ct);
        var spec = z.Params;
        var errors = new Dictionary<string, string[]>();
        var values = (input.Params ?? new()).Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value!.Trim());
        foreach (var k in values.Keys.Where(k => spec.All(p => p.Name != k))) errors[$"params.{k}"] = new[] { "Not a parameter of this ZNS template" };
        foreach (var p in spec.Where(p => p.Require && !p.AcceptNull && !values.ContainsKey(p.Name))) errors[$"params.{p.Name}"] = new[] { "Required parameter is not mapped" };
        foreach (var (k, v) in values)
        {
            var spc = spec.FirstOrDefault(p => p.Name == k);
            // literal values are checked against the template's length limits now; placeholders are checked at send time
            if (spc?.MaxLength is { } max && max > 0 && !PlaceholderOnly.IsMatch(v) && v.Length > max) errors[$"params.{k}"] = new[] { $"At most {max} characters" };
        }
        if (z.Status != "ENABLE") errors["status"] = new[] { $"The ZNS template is {z.Status}; only approved (ENABLE) templates can be used" };
        if (errors.Count > 0) throw new ValidationException("The parameter mapping is invalid", errors);

        var body = JsonSerializer.Serialize(values, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var tpl = new TemplateInput
        {
            Code = input.Code, Channel = Channels.Zalo, Purpose = MessagePurposes.Transactional, Language = input.Language ?? "vi",
            Name = string.IsNullOrWhiteSpace(input.Name) ? z.Name : input.Name, Body = body, ProviderTemplateId = z.ZaloTemplateId, IsActive = true,
        };
        long? existing;
        await using (var conn = await _db.OpenAsync(ct))
            existing = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                "SELECT Id FROM mkt.MessageTemplates WHERE Code=@code AND Channel='ZALO' AND Language=@lang AND IsDeleted=0",
                new { code = input.Code?.Trim().ToUpperInvariant(), lang = (input.Language ?? "vi").Trim().ToLowerInvariant() }, cancellationToken: ct));
        return existing is { } eid ? await _templates.UpdateTemplateAsync(eid, tpl, ct) : await _templates.CreateTemplateAsync(tpl, ct);
    }

    private async Task<string> TokenOrThrowAsync(CancellationToken ct)
    {
        try { return await _tokens.GetAccessTokenAsync(ct); }
        catch (ProviderNotConfiguredException ex) { throw new BusinessRuleException("zalo_not_connected", ex.Message); }
    }

    private async Task<JsonElement> GetAsync(string url, string token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("access_token", token);
        HttpResponseMessage res;
        try { res = await _http.CreateClient(HttpClientName).SendAsync(req, ct); }
        catch (HttpRequestException ex)
        {
            _log.LogWarning(ex, "Zalo template API unreachable");
            throw new BusinessRuleException("zalo_api_error", "Could not reach the Zalo template API.");
        }
        using (res)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                _log.LogWarning("Zalo template API HTTP {Status}: {Body}", (int)res.StatusCode, Cut(body, 500));
                throw new BusinessRuleException("zalo_api_error", $"Zalo template API returned HTTP {(int)res.StatusCode}.");
            }
            JsonElement root;
            try { using var doc = JsonDocument.Parse(body); root = doc.RootElement.Clone(); }
            catch (JsonException) { throw new BusinessRuleException("zalo_api_error", "Zalo template API returned an unexpected response."); }
            var error = root.TryGetProperty("error", out var e) && e.TryGetInt32(out var code) ? code : 0;
            if (error != 0)
            {
                var msg = root.TryGetProperty("message", out var m) ? m.ToString() : "";
                _log.LogWarning("Zalo template API error {Error}: {Message}", error, msg);
                throw new BusinessRuleException("zalo_api_error", $"Zalo template API error {error}: {Cut(msg, 200)}");
            }
            return root;
        }
    }

    private static string? Cut(string? s, int n) => s is null ? null : s.Length > n ? s[..n] : s;
}

/// <summary>Send-time validation of ZNS data against the synced template (separate from <see cref="ZnsTemplateService"/>, which depends on the providers).</summary>
public sealed class ZnsTemplateValidator
{
    private readonly IDbConnectionFactory _db;
    public ZnsTemplateValidator(IDbConnectionFactory db) => _db = db;

    /// <summary>Send-time check of a ZNS message: template synced → must be ENABLE and the data must match its parameters.</summary>
    public async Task ValidateForSendAsync(string templateId, IReadOnlyDictionary<string, string> data, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(string Status, string? ParamsJson, bool IsAvailable)?>(new CommandDefinition(
            "SELECT Status, ParamsJson, IsAvailable FROM mkt.ZnsTemplates WHERE ZaloTemplateId=@templateId", new { templateId }, cancellationToken: ct));
        if (row is null) return; // not synced yet: Zalo validates
        if (!row.Value.IsAvailable || row.Value.Status != "ENABLE")
            throw new ProviderRejectedException($"ZNS template {templateId} is not usable ({(row.Value.IsAvailable ? row.Value.Status : "no longer on Zalo")})");
        var errors = ZnsParams.Validate(ZnsParams.Parse(row.Value.ParamsJson), data);
        if (errors.Count > 0) throw new ProviderRejectedException("ZNS parameters invalid: " + string.Join("; ", errors));
    }

}

using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>
/// discovery_lookup: searches companies found by AI Lead Discovery (discovery.Results) by name, tax code, industry, province or region.
/// Only stored facts are returned (source, registry verification, website analysis, fit score); offered to users holding discovery.view.
/// </summary>
public sealed class DiscoveryLookupTool : AgentToolBase
{
    private readonly IDbConnectionFactory _db;
    public DiscoveryLookupTool(IDbConnectionFactory db) => _db = db;

    public override string Name => "discovery_lookup";
    public override string Description =>
        "Search companies found by AI Lead Discovery campaigns (licensed sources, business register, public websites) by company name, tax code, " +
        "industry, province or region (no filter: the best-fitting results). registryVerifiedOnly=true returns only companies whose tax code was confirmed in the business register. " +
        "Returns the stored facts with their source and fit score; contact data is only what a source published.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "query":{"type":"string","description":"Company name or tax code (part of it)"},
      "taxCode":{"type":"string"},
      "industry":{"type":"string"},
      "province":{"type":"string"},
      "region":{"type":"string","enum":["NORTH","CENTRAL","SOUTH"]},
      "status":{"type":"string","enum":["NEW","APPROVED","REJECTED","IMPORTED","DUPLICATE","FAILED"]},
      "registryVerifiedOnly":{"type":"boolean"},
      "minScore":{"type":"integer","minimum":0,"maximum":100},
      "limit":{"type":"integer","minimum":1,"maximum":50}
     },"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { AiPermissions.Use, DiscoveryPermissions.View };

    private sealed class Row
    {
        public long Id { get; set; } public string CompanyName { get; set; } = ""; public string? TaxCode { get; set; } public string? Province { get; set; }
        public string? Address { get; set; } public string? Website { get; set; } public string? IndustryGuess { get; set; } public string? BusinessType { get; set; }
        public bool? RegistryVerified { get; set; } public string? RegistryName { get; set; } public bool WebsiteVerified { get; set; }
        public int FitScore { get; set; } public string FitGrade { get; set; } = ""; public string Status { get; set; } = ""; public string SourceCode { get; set; } = "";
        public string? SourceUrl { get; set; } public string CampaignCode { get; set; } = ""; public long? LeadId { get; set; } public string? LeadCode { get; set; }
        public string? AiResearchStatus { get; set; } public string? AiResearchJson { get; set; } public DateTime CollectedAt { get; set; }
    }

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var query = a.String("query", 200);
        var taxCode = a.String("taxCode", 20) is { } t ? ContactNormalizer.NormalizeTaxCode(t) ?? throw new ToolArgumentException("taxCode is not a valid tax code.") : null;
        var industry = a.String("industry", 150);
        var province = a.String("province", 100);
        var region = a.Code("region", DiscoveryRegions.All);
        var status = a.Code("status", new[] { "NEW", "APPROVED", "REJECTED", "IMPORTED", "DUPLICATE", "FAILED" });
        var verifiedOnly = a.Bool("registryVerifiedOnly") ?? false;
        var minScore = a.Int("minScore", 0, 100);
        var limit = Limit(a);
        var where = new List<string> { "1 = 1" };     // without filters: the best-fitting results first
        var p = new DynamicParameters();
        if (query is not null) { where.Add("(r.CompanyName LIKE @q OR r.RegistryName LIKE @q OR r.TaxCode LIKE @q)"); p.Add("q", "%" + Escape(query) + "%"); }
        if (taxCode is not null) { where.Add("r.TaxCode = @taxCode"); p.Add("taxCode", taxCode); }
        if (industry is not null) { where.Add("r.IndustryGuess LIKE @industry"); p.Add("industry", "%" + Escape(industry) + "%"); }
        if (province is not null) { where.Add("r.Province LIKE @province"); p.Add("province", "%" + Escape(province) + "%"); }
        if (region is not null)
        {
            var provinces = DiscoveryRegions.ProvinceNames(region);
            where.Add("r.Province IN @regionProvinces"); p.Add("regionProvinces", provinces);
        }
        if (status is not null) { where.Add("r.Status = @status"); p.Add("status", status); }
        if (verifiedOnly) where.Add("r.RegistryVerified = 1");
        if (minScore is not null) { where.Add("r.FitScore >= @minScore"); p.Add("minScore", minScore); }
        p.Add("limit", limit);

        await using var conn = await _db.OpenAsync(ct);
        var rows = (await conn.QueryAsync<Row>(new CommandDefinition($@"
SELECT TOP (@limit) r.Id, r.CompanyName, r.TaxCode, r.Province, r.Address, r.Website, r.IndustryGuess, r.BusinessType, r.RegistryVerified, r.RegistryName,
       r.WebsiteVerified, r.FitScore, r.FitGrade, r.Status, r.SourceCode, r.SourceUrl, dc.Code AS CampaignCode, r.LeadId, l.Code AS LeadCode,
       r.AiResearchStatus, r.AiResearchJson, r.CollectedAt
FROM discovery.Results r JOIN discovery.Campaigns dc ON dc.Id = r.CampaignId LEFT JOIN crm.Leads l ON l.Id = r.LeadId
WHERE {string.Join(" AND ", where)}
ORDER BY r.FitScore DESC, r.Id DESC", p, cancellationToken: ct))).ToList();

        var data = rows.Select(r => new
        {
            resultId = r.Id, r.CompanyName, r.TaxCode, r.Province, region = DiscoveryRegions.RegionOf(r.Province), r.Address, r.Website,
            industry = r.IndustryGuess, businessType = r.BusinessType, registryVerified = r.RegistryVerified, r.RegistryName, r.WebsiteVerified,
            r.FitScore, r.FitGrade, r.Status, source = r.SourceCode, r.SourceUrl, campaign = r.CampaignCode, r.LeadId, r.LeadCode,
            aiResearch = r.AiResearchStatus == "DONE" && r.AiResearchJson is not null ? Discovery.DiscoveryAiResearcher.Summary(r.AiResearchJson) : null,
            r.CollectedAt
        }).ToList();
        var records = rows.Select(r => new RecordRef("DISCOVERY_RESULT", r.Id, r.TaxCode, r.CompanyName))
            .Concat(rows.Where(r => r.LeadId is not null).Select(r => new RecordRef("LEAD", r.LeadId!.Value, r.LeadCode, r.CompanyName))).ToList();
        return new AgentToolResult(new { count = data.Count, results = data }, $"{data.Count} discovery results", records);
    }

    private static string Escape(string s) => s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
}

/// <summary>Payload of a DISCOVERY_CAMPAIGN_DRAFT proposal: the campaign criteria a user confirms; the campaign is created as DRAFT.</summary>
public sealed record DiscoveryCampaignDraftPayload(string Name, string ProductLine, IReadOnlyList<string> Keywords, IReadOnlyList<string> Industries,
    IReadOnlyList<string> Provinces, IReadOnlyList<string> Regions, IReadOnlyList<string> BusinessTypes, IReadOnlyList<string> SoftwareNeeds,
    IReadOnlyList<string> TargetWebsites, IReadOnlyList<string> SourceCodes, int TargetCount, int DailyLimit, bool AiResearch);

/// <summary>
/// propose_discovery_campaign: PROPOSES a DRAFT AI Lead Discovery campaign. After a user with discovery.manage confirms, the campaign is created
/// as DRAFT (not started); sources, schedule and running it stay manual.
/// </summary>
public sealed class ProposeDiscoveryCampaignTool : ProposalToolBase
{
    private readonly IDbConnectionFactory _db;
    public ProposeDiscoveryCampaignTool(AgentActionService actions, IDbConnectionFactory db) : base(actions) => _db = db;

    public override string Name => "propose_discovery_campaign";
    public override string Description =>
        "PROPOSE a DRAFT AI Lead Discovery campaign to find new prospect companies (keywords / industries, provinces or regions NORTH/CENTRAL/SOUTH, " +
        "legal forms, software needs, target company websites). Nothing runs: after a user with discovery.manage confirms, the campaign exists as DRAFT " +
        "and a human reviews and starts it. Source codes must be active discovery sources; omit them to use every active search source.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "name":{"type":"string"},
      "productLine":{"type":"string","enum":["XFLOW","HRONLINE","CONBASE","LANDCORE","CUSTOM","SERVICE"]},
      "keywords":{"type":"array","items":{"type":"string"},"maxItems":20},
      "industries":{"type":"array","items":{"type":"string"},"maxItems":20},
      "provinces":{"type":"array","items":{"type":"string"},"maxItems":34},
      "regions":{"type":"array","items":{"type":"string","enum":["NORTH","CENTRAL","SOUTH"]}},
      "businessTypes":{"type":"array","items":{"type":"string","enum":["TNHH","CO_PHAN","TU_NHAN","HOP_DANH","HTX","HO_KINH_DOANH"]}},
      "softwareNeeds":{"type":"array","items":{"type":"string"},"maxItems":20},
      "targetWebsites":{"type":"array","items":{"type":"string"},"maxItems":50},
      "sourceCodes":{"type":"array","items":{"type":"string"}},
      "targetCount":{"type":"integer","minimum":1,"maximum":10000},
      "dailyLimit":{"type":"integer","minimum":1,"maximum":5000},
      "aiResearch":{"type":"boolean"},
    """ + ReasonProp + """
     },"required":["name","productLine","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { AiPermissions.Use, DiscoveryPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var name = a.RequiredString("name", 200);
        var productLine = a.RequiredCode("productLine", ProductLines.All);
        var keywords = Strings(a, "keywords", 20, 100);
        var industries = Strings(a, "industries", 20, 150);
        var provinces = Strings(a, "provinces", 34, 100);
        var regions = Strings(a, "regions", 3, 10).Select(x => x.ToUpperInvariant()).ToList();
        if (regions.FirstOrDefault(r => !DiscoveryRegions.All.Contains(r)) is { } badRegion) throw new ToolArgumentException($"Unknown region '{badRegion}'.");
        var types = Strings(a, "businessTypes", 6, 20).Select(x => x.ToUpperInvariant()).ToList();
        if (types.FirstOrDefault(x => !BusinessTypes.All.Contains(x)) is { } badType) throw new ToolArgumentException($"Unknown business type '{badType}'.");
        var needs = Strings(a, "softwareNeeds", 20, 100);
        var websites = Strings(a, "targetWebsites", 50, 300);
        if (keywords.Count == 0 && industries.Count == 0 && websites.Count == 0)
            throw new ToolArgumentException("Give keywords or industries (or targetWebsites) for the search.");
        var targetCount = a.Int("targetCount", 1, 10_000) ?? 200;
        var dailyLimit = a.Int("dailyLimit", 1, 5000) ?? Math.Min(50, targetCount);

        await using var conn = await _db.OpenAsync(ct);
        var active = (await conn.QueryAsync<(string Code, string Role)>(new CommandDefinition(
            "SELECT Code, Role FROM discovery.Sources WHERE IsActive = 1", cancellationToken: ct))).ToList();
        var codes = Strings(a, "sourceCodes", 20, 50).Select(x => x.ToUpperInvariant()).ToList();
        if (codes.Count == 0)
            codes = active.Where(s => s.Role == DiscoverySourceRoles.Search && s.Code != DiscoverySourceCodes.FileImport).Select(s => s.Code).ToList();
        else if (codes.FirstOrDefault(c => !active.Any(s => s.Code == c)) is { } inactive)
            throw new ToolArgumentException($"Discovery source '{inactive}' is not active. Active sources: {string.Join(", ", active.Select(s => s.Code))}.");
        if (codes.Count == 0 && (websites.Count == 0 || keywords.Count + industries.Count > 0))
            throw new ToolArgumentException("No discovery search source is active; an administrator must configure one (Lead Discovery > Sources), " +
                "or propose a campaign with only targetWebsites.");

        var payload = new DiscoveryCampaignDraftPayload(name, productLine, keywords, industries, provinces, regions, types, needs, websites, codes,
            targetCount, dailyLimit, a.Bool("aiResearch") ?? false);
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.DiscoveryCampaignDraft, "DISCOVERY_CAMPAIGN", 0, null,
            $"Chiến dịch tìm khách hàng nháp: {name}", a.RequiredString("reason", 1000), payload), ctx, ct);
    }

    private static List<string> Strings(ToolArgs a, string name, int maxItems, int maxLength)
    {
        if (!a.Raw.TryGetProperty(name, out var v) || v.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) return new List<string>();
        if (v.ValueKind != System.Text.Json.JsonValueKind.Array) throw new ToolArgumentException($"'{name}' must be an array of strings.");
        var list = new List<string>();
        foreach (var e in v.EnumerateArray())
        {
            if (e.ValueKind != System.Text.Json.JsonValueKind.String) throw new ToolArgumentException($"'{name}' must contain strings only.");
            var s = e.GetString()!.Trim();
            if (s.Length == 0) continue;
            if (s.Length > maxLength) throw new ToolArgumentException($"Items of '{name}' must be at most {maxLength} characters.");
            if (!list.Contains(s, StringComparer.OrdinalIgnoreCase)) list.Add(s);
        }
        if (list.Count > maxItems) throw new ToolArgumentException($"'{name}' may contain at most {maxItems} items.");
        return list;
    }
}

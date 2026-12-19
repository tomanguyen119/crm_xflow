using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Infrastructure.Discovery;

/// <summary>One line of a company check (also written to crm.LeadEnrichmentLogs).</summary>
public sealed record CompanyCheckLine(string Step, string Outcome, string? Field, string? OldValue, string? NewValue, string Detail);

public sealed record CompanyCheckResult(long LeadId, IReadOnlyList<CompanyCheckLine> Lines, IReadOnlyList<string> FieldsFilled, int? Score);

/// <summary>Outcomes of a company check step (enrichment log OldValue column).</summary>
public static class CompanyCheckOutcomes
{
    public const string Verified = "VERIFIED", NotFound = "NOT_FOUND", Analysed = "ANALYSED", NotVerified = "NOT_VERIFIED", Skipped = "SKIPPED", Error = "ERROR";
}

/// <summary>
/// Steps 3–4 of the inbound lead pipeline ("Kiểm tra doanh nghiệp", "Tìm kiếm thông tin bổ sung"), run after the intake transaction:
/// <list type="number">
/// <item>the lead's website (or corporate e-mail domain) is analysed by WEBSITE_ANALYZER: title, industry / need signals, a tax code
/// published on the page;</item>
/// <item>the tax code (from the form or published on the website) is checked in the business register (BUSINESS_REGISTRY); without a tax
/// code, a register that supports search looks the company name up (exact normalised name match only).</item>
/// </list>
/// Empty lead fields (address, company name, industry, tax code) are filled only from these sources; every outcome – including
/// "skipped: not configured", quota and provider errors – is written to the enrichment log. Source quotas and rate limits apply
/// (<see cref="IDiscoverySourceUsage"/>). Nothing is invented: a source that is not configured is reported, never simulated.
/// </summary>
public sealed class LeadCompanyCheckService
{
    private readonly IDbConnectionFactory _db;
    private readonly IDiscoverySourceService _sources;
    private readonly IEnumerable<IDiscoveryConnector> _connectors;
    private readonly IDiscoverySourceUsage _usage;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly IClock _clock;
    private readonly LeadEngagementRescoreHandler _rescore;
    private readonly ILogger<LeadCompanyCheckService> _log;

    public LeadCompanyCheckService(IDbConnectionFactory db, IDiscoverySourceService sources, IEnumerable<IDiscoveryConnector> connectors, IDiscoverySourceUsage usage,
        IAuditWriter audit, ICurrentUser user, IClock clock, LeadEngagementRescoreHandler rescore, ILogger<LeadCompanyCheckService> log)
    {
        _db = db; _sources = sources; _connectors = connectors; _usage = usage; _audit = audit; _user = user; _clock = clock; _rescore = rescore; _log = log;
    }

    private sealed class LeadRow
    {
        public long Id { get; set; } public string Code { get; set; } = ""; public string Status { get; set; } = ""; public string? CompanyName { get; set; }
        public string? TaxCode { get; set; } public string? Website { get; set; } public string? CompanyDomain { get; set; } public string? Email { get; set; } public string? Industry { get; set; }
        public string? Address { get; set; } public string? Province { get; set; }
    }

    /// <summary>True when an automatic check already ran for the lead (outbox events may be delivered more than once).</summary>
    public async Task<bool> AlreadyCheckedAsync(long leadId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM crm.LeadEnrichmentLogs WHERE LeadId = @leadId AND Step IN (@a, @b)",
            new { leadId, a = LeadEngineSteps.RegistryCheck, b = LeadEngineSteps.WebsiteAnalysis }, cancellationToken: ct)) > 0;
    }

    public async Task<CompanyCheckResult> CheckAsync(long leadId, string trigger, CancellationToken ct)
    {
        LeadRow lead;
        await using (var conn = await _db.OpenAsync(ct))
            lead = await conn.QuerySingleOrDefaultAsync<LeadRow>(new CommandDefinition(
                "SELECT Id, Code, Status, CompanyName, TaxCode, Website, CompanyDomain, Email, Industry, Address, Province FROM crm.Leads WHERE Id = @leadId AND IsDeleted = 0",
                new { leadId }, cancellationToken: ct)) ?? throw new NotFoundException("Lead", leadId);

        var lines = new List<CompanyCheckLine>();
        var fills = new Dictionary<string, string>(StringComparer.Ordinal);      // column -> value

        // ---- 1. company website
        var domain = WebsiteAnalyzerConnector.IsCompanyDomain(lead.Website) ? ContactNormalizer.ExtractDomain(lead.Website) : lead.CompanyDomain is { } cd && WebsiteAnalyzerConnector.IsCompanyDomain(cd) && !XFlow.Crm.Core.Crm.CrmCodes.IsSharedDomain(cd) ? cd : CorporateEmailDomain(lead.Email);
        string? websiteTaxCode = null;
        var web = _connectors.OfType<IDiscoveryEnrichmentConnector>().FirstOrDefault(x => x.SourceCode == DiscoverySourceCodes.WebsiteAnalyzer);
        var webSettings = web is null ? null : await _sources.GetSettingsAsync(web.SourceCode, ct);
        if (domain is null)
            lines.Add(Skip(LeadEngineSteps.WebsiteAnalysis, "skipped: no company website or corporate e-mail domain on the lead"));
        else if (web is null || webSettings is not { IsActive: true } || web.CheckConfiguration(webSettings) is not null)
            lines.Add(Skip(LeadEngineSteps.WebsiteAnalysis, $"skipped: not configured – nguồn {DiscoverySourceCodes.WebsiteAnalyzer} chưa được kích hoạt"));
        else
        {
            var company = new DiscoveredCompany { ExternalId = "lead:" + lead.Id, Name = lead.CompanyName ?? domain, Website = $"https://{domain}/" };
            try
            {
                var e = await _usage.TrackAsync(new SourceCallContext(web.SourceCode, DiscoverySourceOperations.Enrich, domain), webSettings, 1,
                    () => web.EnrichAsync(company, webSettings, ct), r => (1, r.Verified ? 1 : 0, true, null, r.Verified ? null : r.Note), ct);
                if (!e.Verified)
                    lines.Add(new CompanyCheckLine(LeadEngineSteps.WebsiteAnalysis, CompanyCheckOutcomes.NotVerified, "website", null, domain, $"Website {domain}: {e.Note}"));
                else
                {
                    var facts = new List<string>();
                    if (e.IndustrySignals.Count > 0) facts.Add("ngành: " + string.Join(", ", e.IndustrySignals));
                    if (e.NeedSignals.Count > 0) facts.Add("tín hiệu nhu cầu / sản phẩm: " + string.Join(", ", e.NeedSignals));
                    if (e.TaxCode is not null) facts.Add($"MST công bố trên website: {e.TaxCode.Value}");
                    if (e.Description is not null) facts.Add("mô tả: " + Cut(e.Description, 300));
                    lines.Add(new CompanyCheckLine(LeadEngineSteps.WebsiteAnalysis, CompanyCheckOutcomes.Analysed, "website", null, e.Title ?? domain,
                        $"{e.FinalUrl}: " + (facts.Count == 0 ? "không có tín hiệu ngành / nhu cầu" : string.Join("; ", facts))));
                    websiteTaxCode = e.TaxCode?.Value;
                    if (lead.Industry is null && WebsiteContentAnalyzer.IndustryFromSignals(e.IndustrySignals) is { } ind) fills["Industry"] = ind;
                    if (lead.TaxCode is null && websiteTaxCode is not null) fills["TaxCode"] = websiteTaxCode;
                }
            }
            catch (DiscoveryQuotaException ex) { lines.Add(Skip(LeadEngineSteps.WebsiteAnalysis, "skipped: quota – " + ex.Message)); }
            catch (DiscoverySourceException ex) { lines.Add(new CompanyCheckLine(LeadEngineSteps.WebsiteAnalysis, CompanyCheckOutcomes.Error, null, null, null, ex.Message)); }
        }

        // ---- 2. business register
        var taxCode = ContactNormalizer.NormalizeTaxCode(lead.TaxCode) ?? websiteTaxCode;
        var reg = _connectors.OfType<IBusinessRegistryConnector>().FirstOrDefault();
        var regSettings = reg is null ? null : await _sources.GetSettingsAsync(reg.SourceCode, ct);
        if (reg is null || regSettings is not { IsActive: true } || reg.CheckConfiguration(regSettings) is not null)
            lines.Add(Skip(LeadEngineSteps.RegistryCheck, $"skipped: not configured – nguồn {DiscoverySourceCodes.BusinessRegistry} chưa được cấu hình / kích hoạt"));
        else if (taxCode is not null)
        {
            try
            {
                var found = await _usage.TrackAsync(new SourceCallContext(reg.SourceCode, DiscoverySourceOperations.Lookup, taxCode), regSettings, 1,
                    () => reg.LookupByTaxCodeAsync(taxCode, regSettings, ct), r => (1, r is null ? 0 : 1, true, null, null), ct);
                if (found is null)
                    lines.Add(new CompanyCheckLine(LeadEngineSteps.RegistryCheck, CompanyCheckOutcomes.NotFound, "taxCode", null, taxCode,
                        $"Không tìm thấy MST {taxCode} trong nguồn đăng ký doanh nghiệp"));
                else
                {
                    var sameName = lead.CompanyName is null
                        || ContactNormalizer.NormalizeCompanyName(lead.CompanyName) == ContactNormalizer.NormalizeCompanyName(found.Name);
                    lines.Add(new CompanyCheckLine(LeadEngineSteps.RegistryCheck, CompanyCheckOutcomes.Verified, "registryName", lead.CompanyName, found.Name,
                        $"MST {taxCode} khớp doanh nghiệp đăng ký: {found.Name}" + (found.Address is null ? "" : $"; địa chỉ đăng ký: {found.Address}")
                        + (sameName ? "" : " – tên trên form khác tên đăng ký, cần kiểm tra")));
                    AddRegistryFills(lead, found, fills);
                }
            }
            catch (DiscoveryQuotaException ex) { lines.Add(Skip(LeadEngineSteps.RegistryCheck, "skipped: quota – " + ex.Message)); }
            catch (DiscoverySourceException ex) { lines.Add(new CompanyCheckLine(LeadEngineSteps.RegistryCheck, CompanyCheckOutcomes.Error, "taxCode", null, taxCode, ex.Message)); }
        }
        else if (lead.CompanyName is not null && reg is IDiscoverySearchConnector search && search.CheckSearchConfiguration(regSettings) is null)
        {
            try
            {
                var q = new DiscoverySearchQuery(lead.CompanyName, lead.CompanyName, lead.Province, "", null);
                var page = await _usage.TrackAsync(new SourceCallContext(reg.SourceCode, DiscoverySourceOperations.Lookup, lead.CompanyName), regSettings, 1,
                    () => search.SearchAsync(q, 10, regSettings, ct), p => (p.BillableRequests, p.Companies.Count, true, null, null), ct);
                var wanted = ContactNormalizer.NormalizeCompanyName(lead.CompanyName);
                var match = page.Companies.Where(x => ContactNormalizer.NormalizeCompanyName(x.Name) == wanted).ToList();
                if (match.Count == 1)
                {
                    var found = match[0];
                    lines.Add(new CompanyCheckLine(LeadEngineSteps.RegistryCheck, CompanyCheckOutcomes.Verified, "registryName", lead.CompanyName, found.Name,
                        $"Tên doanh nghiệp khớp đúng 1 doanh nghiệp đăng ký" + (found.TaxCode is null ? "" : $" (MST {found.TaxCode})")
                        + (found.Address is null ? "" : $"; địa chỉ đăng ký: {found.Address}")));
                    AddRegistryFills(lead, found, fills);
                    if (found.TaxCode is not null) fills.TryAdd("TaxCode", found.TaxCode);
                }
                else
                    lines.Add(new CompanyCheckLine(LeadEngineSteps.RegistryCheck, CompanyCheckOutcomes.NotFound, "companyName", null, lead.CompanyName,
                        match.Count == 0 ? "Không có doanh nghiệp đăng ký trùng tên; cần MST để xác minh" : $"{match.Count} doanh nghiệp trùng tên; cần MST để xác minh"));
            }
            catch (DiscoveryQuotaException ex) { lines.Add(Skip(LeadEngineSteps.RegistryCheck, "skipped: quota – " + ex.Message)); }
            catch (DiscoverySourceException ex) { lines.Add(new CompanyCheckLine(LeadEngineSteps.RegistryCheck, CompanyCheckOutcomes.Error, null, null, null, ex.Message)); }
        }
        else
            lines.Add(Skip(LeadEngineSteps.RegistryCheck, "skipped: no tax code (and the configured register cannot search by company name)"));

        // ---- store: fill empty fields, log every line, audit
        var filled = new List<string>();
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            foreach (var (column, value) in fills)
            {
                var n = await conn.ExecuteAsync(new CommandDefinition(
                    $"UPDATE crm.Leads SET {column} = @value, UpdatedAt = @now WHERE Id = @leadId AND {column} IS NULL", new { value, now = _clock.UtcNow, leadId }, tx, cancellationToken: ct));
                if (n == 0) continue;
                filled.Add(column);
                lines.Add(new CompanyCheckLine(column == "Industry" ? LeadEngineSteps.WebsiteAnalysis : LeadEngineSteps.RegistryCheck, "FILLED",
                    char.ToLowerInvariant(column[0]) + column[1..], null, value, "Trường trống được bổ sung từ nguồn đã xác minh"));
            }
            if (filled.Contains("CompanyName"))
                await conn.ExecuteAsync(new CommandDefinition("UPDATE crm.Leads SET NormalizedCompanyName = @n WHERE Id = @leadId",
                    new { n = ContactNormalizer.NormalizeCompanyName(fills["CompanyName"]), leadId }, tx, cancellationToken: ct));
            await LeadEnrichmentLog.WriteAsync(conn, tx, leadId,
                lines.Select(l => new LeadEnrichmentLog.Entry(l.Step, l.Field, l.Outcome, l.NewValue, l.Detail)), _user.UserId, ct);
            await _audit.WriteAsync(conn, tx, "lead.company_checked", "LEAD", leadId, null,
                new { trigger, lines = lines.Select(l => new { l.Step, l.Outcome, l.Field }), filled }, ct);
            await tx.CommitAsync(ct);
        }
        int? score = null;
        if (filled.Count > 0) score = (await _rescore.RescoreAsync(leadId, "company_check", ct))?.New;
        _log.LogInformation("Company check of lead {LeadCode} ({Trigger}): {Lines} log lines, filled {Filled}", lead.Code, trigger, lines.Count, string.Join(",", filled));
        return new CompanyCheckResult(leadId, lines, filled, score);
    }

    private static void AddRegistryFills(LeadRow lead, DiscoveredCompany found, Dictionary<string, string> fills)
    {
        if (lead.Address is null && found.Address is not null) fills["Address"] = Cut(found.Address, 500);
        if (lead.CompanyName is null) fills["CompanyName"] = Cut(found.Name, 300);
        if (lead.Industry is null && found.Industry is not null) fills["Industry"] = Cut(found.Industry, 150);
    }

    /// <summary>Domain of a corporate e-mail address (free mail and shared hosting domains do not identify a company).</summary>
    internal static string? CorporateEmailDomain(string? email)
    {
        var at = email?.LastIndexOf('@') ?? -1;
        if (at < 0) return null;
        var domain = email![(at + 1)..].Trim().ToLowerInvariant();
        return domain.Length == 0 || XFlow.Crm.Core.Crm.CrmCodes.IsSharedDomain(domain) || !WebsiteAnalyzerConnector.IsCompanyDomain(domain) ? null : domain;
    }

    private static CompanyCheckLine Skip(string step, string detail) => new(step, CompanyCheckOutcomes.Skipped, null, null, null, detail);
    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>
/// Runs the company check for new leads from the websites (integration hub) and imports once the intake has committed (outbox event
/// lead.created). Duplicate re-registrations and leads already checked are skipped.
/// </summary>
public sealed class LeadCompanyCheckHandler : IDomainEventHandler
{
    public static readonly string[] Channels = { "WEBSITE", "IMPORT" };
    private readonly LeadCompanyCheckService _svc;
    private readonly ILogger<LeadCompanyCheckHandler> _log;
    public LeadCompanyCheckHandler(LeadCompanyCheckService svc, ILogger<LeadCompanyCheckHandler> log) { _svc = svc; _log = log; }

    public string Name => "leads.company_check";
    public bool CanHandle(string eventType) => eventType == EventTypes.LeadCreated;

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(evt.PayloadJson)) return;
        using (var doc = JsonDocument.Parse(evt.PayloadJson))
        {
            var p = doc.RootElement;
            var channel = p.TryGetProperty("sourceChannel", out var ch) && ch.ValueKind == JsonValueKind.String ? ch.GetString() : null;
            var duplicate = p.TryGetProperty("isDuplicate", out var d) && d.ValueKind == JsonValueKind.True;
            if (channel is null || !Channels.Contains(channel) || duplicate) return;
        }
        if (await _svc.AlreadyCheckedAsync(evt.EntityId, ct)) return;
        try { await _svc.CheckAsync(evt.EntityId, "lead.created", ct); }
        catch (NotFoundException) { _log.LogInformation("Lead {LeadId} no longer exists; company check skipped", evt.EntityId); }
    }
}

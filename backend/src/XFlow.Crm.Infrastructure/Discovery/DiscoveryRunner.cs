using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Infrastructure.Discovery;

public interface IDiscoveryRunner
{
    /// <summary>
    /// Runs one batch of a campaign: walks keyword × province queries (resuming from the stored cursor) on the campaign's search
    /// sources until the daily limit, the target count, the budget or the query list is exhausted. Each found company is enriched
    /// (public homepage), de-duplicated, scored and stored; with requireReview = 0, results scoring ≥ AutoImportMinScore are
    /// imported as leads immediately.
    /// </summary>
    Task<CampaignRunDto> RunCampaignAsync(long campaignId, string triggerType = "MANUAL", CancellationToken ct = default);

    /// <summary>
    /// Adds companies read from an uploaded file (FILE_IMPORT) to a campaign as one run: each row goes through the same pipeline
    /// as searched companies (optional homepage check, registry verification, de-duplication against leads / customers / earlier
    /// results, scoring, auto-import). Does not change the campaign status or search cursor.
    /// </summary>
    Task<CampaignRunDto> ImportCompaniesAsync(long campaignId, string fileName, IReadOnlyList<DiscoveredCompany> companies, bool enrichWebsite, CancellationToken ct = default);
}

public sealed class DiscoveryRunner : IDiscoveryRunner
{
    private readonly IDbConnectionFactory _db;
    private readonly IDiscoverySourceService _sources;
    private readonly IEnumerable<IDiscoveryConnector> _connectors;
    private readonly DiscoveryImporter _importer;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly DiscoveryOptions _opt;
    private readonly ILogger<DiscoveryRunner> _log;
    private readonly ILeadScoringConfigProvider? _scoring;
    private readonly IDiscoverySourceUsage _usage;
    private readonly DiscoveryAiResearcher? _research;

    public DiscoveryRunner(IDbConnectionFactory db, IDiscoverySourceService sources, IEnumerable<IDiscoveryConnector> connectors, DiscoveryImporter importer,
        ICurrentUser user, IAuditWriter audit, IClock clock, IOptions<DiscoveryOptions> opt, ILogger<DiscoveryRunner> log, IDiscoverySourceUsage usage,
        ILeadScoringConfigProvider? scoring = null, DiscoveryAiResearcher? research = null)
    {
        _scoring = scoring; _usage = usage; _research = research;
        _db = db; _sources = sources; _connectors = connectors; _importer = importer; _user = user; _audit = audit; _clock = clock; _opt = opt.Value; _log = log;
    }

    private sealed class RunState
    {
        public int Requests, Found, New, Duplicates, Skipped, Imported;
        public decimal Cost;
    }

    public async Task<CampaignRunDto> RunCampaignAsync(long campaignId, string triggerType = "MANUAL", CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var campaign = await DiscoveryCampaignService.LoadAsync(conn, campaignId, ct);
        if (campaign.Status == CampaignStatuses.Completed)
            throw new BusinessRuleException("campaign_completed", "The campaign is completed. Raise the target or change the search to continue.");

        var now = _clock.UtcNow;
        var locked = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Campaigns SET LockedUntil = @until,
       Status = CASE WHEN Status IN ('DRAFT','PAUSED') THEN 'RUNNING' ELSE Status END,
       StatusReason = CASE WHEN Status IN ('DRAFT','PAUSED') THEN NULL ELSE StatusReason END
WHERE Id = @campaignId AND IsDeleted = 0 AND Status <> 'COMPLETED' AND (LockedUntil IS NULL OR LockedUntil < @now)",
            new { campaignId, now, until = now.AddMinutes(_opt.RunLockMinutes) }, cancellationToken: ct));
        if (locked == 0) throw new ConflictException("This campaign is already running.");

        var runId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO discovery.CampaignRuns (CampaignId, TriggerType, StartedBy) OUTPUT INSERTED.Id VALUES (@campaignId, @triggerType, @u)",
            new { campaignId, triggerType, u = _user.UserId }, cancellationToken: ct));
        _log.LogInformation("Discovery run {RunId} of campaign {Code} started ({Trigger})", runId, campaign.Code, triggerType);

        var state = new RunState();
        string? stopReason = null, message = null;
        var failed = false;
        try
        {
            (stopReason, message) = await ExecuteAsync(conn, campaign, runId, state, ct);
        }
        catch (DiscoverySourceException ex)
        {
            failed = true; stopReason = DiscoveryRunStopReasons.Error; message = ex.Message;
            _log.LogWarning("Discovery run {RunId} failed: {Message}", runId, ex.Message);
        }
        catch (SourceNotConfiguredException ex)
        {
            failed = true; stopReason = DiscoveryRunStopReasons.SourceNotConfigured; message = ex.Message;
            _log.LogWarning("Discovery run {RunId}: {Message}", runId, ex.Message);
        }
        catch (DiscoveryQuotaException ex)
        {
            // not a failure: the campaign stays RUNNING and continues at its next run (next day for the daily quota)
            stopReason = ex.DailyQuota ? DiscoveryRunStopReasons.SourceQuota : DiscoveryRunStopReasons.SourceRateLimited; message = ex.Message;
            _log.LogInformation("Discovery run {RunId} stopped: {Message}", runId, ex.Message);
        }
        catch (OperationCanceledException)
        {
            failed = true; stopReason = DiscoveryRunStopReasons.Error; message = "The run was cancelled.";
            throw;
        }
        catch (Exception ex)
        {
            failed = true; stopReason = DiscoveryRunStopReasons.Error; message = "Unexpected error: " + ex.Message;
            _log.LogError(ex, "Discovery run {RunId} failed", runId);
        }
        finally
        {
            await FinishAsync(conn, campaign, runId, state, failed, stopReason, message);
        }

        var run = await conn.QuerySingleAsync<CampaignRunDto>(new CommandDefinition("SELECT * FROM discovery.CampaignRuns WHERE Id = @runId", new { runId }, cancellationToken: ct));
        if (stopReason == DiscoveryRunStopReasons.SourceNotConfigured && triggerType == "MANUAL")
            throw new BusinessRuleException("source_not_configured", message!);
        return run;
    }

    private sealed class SourceNotConfiguredException : Exception { public SourceNotConfiguredException(string m) : base(m) { } }

    /// <summary>Enrichment / verification connectors available to a run.</summary>
    private sealed class RunTools
    {
        public (IDiscoveryEnrichmentConnector Connector, DiscoverySourceSettings Settings)? Enricher;
        public (IBusinessRegistryConnector Connector, DiscoverySourceSettings Settings)? Registry;
        public long CampaignId;
        public long RunId;
    }

    private async Task<RunTools> LoadToolsAsync(long campaignId, long runId, bool enrichWebsite, CancellationToken ct)
    {
        var tools = new RunTools { CampaignId = campaignId, RunId = runId };
        if (enrichWebsite)
        {
            var web = _connectors.OfType<IDiscoveryEnrichmentConnector>().FirstOrDefault(x => x.SourceCode == DiscoverySourceCodes.WebsiteAnalyzer);
            var ws = web is null ? null : await _sources.GetSettingsAsync(web.SourceCode, ct);
            if (web is not null && ws is { IsActive: true } && web.CheckConfiguration(ws) is null) tools.Enricher = (web, ws);
        }
        var reg = _connectors.OfType<IBusinessRegistryConnector>().FirstOrDefault();
        var rs = reg is null ? null : await _sources.GetSettingsAsync(reg.SourceCode, ct);
        if (reg is not null && rs is { IsActive: true } && reg.CheckConfiguration(rs) is null
            && !string.Equals(rs.Get("verifyTaxCodes"), "false", StringComparison.OrdinalIgnoreCase))
            tools.Registry = (reg, rs);
        return tools;
    }

    public async Task<CampaignRunDto> ImportCompaniesAsync(long campaignId, string fileName, IReadOnlyList<DiscoveredCompany> companies, bool enrichWebsite,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var campaign = await DiscoveryCampaignService.LoadAsync(conn, campaignId, ct);
        var now = _clock.UtcNow;
        var locked = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Campaigns SET LockedUntil = @until
WHERE Id = @campaignId AND IsDeleted = 0 AND (LockedUntil IS NULL OR LockedUntil < @now)",
            new { campaignId, now, until = now.AddMinutes(_opt.RunLockMinutes) }, cancellationToken: ct));
        if (locked == 0) throw new ConflictException("This campaign is running. Try the import again when the run has finished.");

        var runId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO discovery.CampaignRuns (CampaignId, TriggerType, StartedBy) OUTPUT INSERTED.Id VALUES (@campaignId, 'FILE_IMPORT', @u)",
            new { campaignId, u = _user.UserId }, cancellationToken: ct));
        _log.LogInformation("Discovery file import {File} into campaign {Code} started (run {RunId}, {Rows} rows)", fileName, campaign.Code, runId, companies.Count);

        var state = new RunState();
        var failed = false;
        string? message = null;
        try
        {
            var tools = await LoadToolsAsync(campaign.Id, runId, enrichWebsite, ct);
            var fit = campaign.FitContext;
            var q = new DiscoverySearchQuery(fileName, null, null, campaign.ProductLine, null);
            foreach (var company in companies)
            {
                ct.ThrowIfCancellationRequested();
                var outcome = await ProcessCompanyAsync(conn, campaign, runId, DiscoverySourceCodes.FileImport, q, company, tools, fit, ct);
                switch (outcome.Kind)
                {
                    case Outcome.Skipped: state.Skipped++; continue;
                    case Outcome.Duplicate: state.Duplicates++; break;
                    default: state.New++; break;
                }
                state.Found++;
                if (outcome.AutoImportResultId is { } rid)
                {
                    try { await _importer.ApproveAndImportAsync(rid, null, null, automatic: true, ct); state.Imported++; }
                    catch (BusinessRuleException ex) { _log.LogWarning("Auto-import of discovery result {Id} failed: {Message}", rid, ex.Message); }
                }
            }
            message = $"Nhập file {fileName}: {companies.Count} dòng hợp lệ, {state.New} mới, {state.Duplicates} trùng, {state.Skipped} bỏ qua.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failed = true; message = "Unexpected error: " + ex.Message;
            _log.LogError(ex, "Discovery file import run {RunId} failed", runId);
        }
        finally
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.CampaignRuns SET Status = @status, StopReason = @stop, Message = @message, FoundCount = @found, NewCount = @new, DuplicateCount = @dup,
       SkippedCount = @skipped, ImportedCount = @imported, FinishedAt = SYSUTCDATETIME()
WHERE Id = @runId;
UPDATE discovery.Campaigns SET LockedUntil = NULL, TotalFound = TotalFound + @found, TotalDuplicates = TotalDuplicates + @dup WHERE Id = @id;", new
            {
                runId, id = campaign.Id, status = failed ? "FAILED" : "COMPLETED", stop = failed ? DiscoveryRunStopReasons.Error : DiscoveryRunStopReasons.FileImported,
                message = Cut(message, 500), found = state.Found, @new = state.New, dup = state.Duplicates, skipped = state.Skipped, imported = state.Imported
            }));
            await _audit.WriteAsync(conn, null, "discovery.campaign.file_imported", "DISCOVERY_CAMPAIGN", campaign.Id, null,
                new { runId, fileName, rows = companies.Count, failed, state.Found, state.New, state.Duplicates, state.Skipped, state.Imported });
        }
        return await conn.QuerySingleAsync<CampaignRunDto>(new CommandDefinition("SELECT * FROM discovery.CampaignRuns WHERE Id = @runId", new { runId }, cancellationToken: ct));
    }

    private async Task<(string StopReason, string? Message)> ExecuteAsync(IDbConnection conn, CampaignRow c, long runId, RunState state, CancellationToken ct)
    {
        // ---- sources
        var searchSources = new List<(IDiscoverySearchConnector Connector, DiscoverySourceSettings Settings)>();
        foreach (var code in c.SourceCodes)
        {
            var connector = _connectors.OfType<IDiscoverySearchConnector>().FirstOrDefault(x => x.SourceCode == code);
            var settings = await _sources.GetSettingsAsync(code, ct);
            var issue = connector is null ? "no connector is installed"
                : settings is null ? "the source does not exist"
                : !settings.IsActive ? "the source is not active"
                : connector.CheckSearchConfiguration(settings);
            if (issue is not null)
                throw new SourceNotConfiguredException($"Nguồn dữ liệu '{code}' chưa được cấu hình (source not configured): {issue}. Vào Discovery > Sources để nhập API key và kích hoạt.");
            searchSources.Add((connector!, settings!));
        }

        // web search results are only candidate websites: they are always checked on the homepage; target websites need the analyser too
        var tools = await LoadToolsAsync(c.Id, runId, c.EnrichWebsite || c.SourceCodes.Contains(DiscoverySourceCodes.SearchEngine) || c.TargetWebsites.Count > 0, ct);
        if (c.TargetWebsites.Count > 0 && tools.Enricher is null)
            throw new SourceNotConfiguredException($"Nguồn dữ liệu '{DiscoverySourceCodes.WebsiteAnalyzer}' chưa được kích hoạt (source not configured): cần để phân tích các website mục tiêu của chiến dịch.");

        // ---- limits
        var tz = _opt.ResolveTimeZone();
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, tz);
        var dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localNow.Date, DateTimeKind.Unspecified), tz);
        var counts = await conn.QuerySingleAsync<(int Today, int Valid)>(new CommandDefinition(@"
SELECT ISNULL(SUM(CASE WHEN CollectedAt >= @dayStartUtc THEN 1 ELSE 0 END), 0), ISNULL(SUM(CASE WHEN Status <> 'DUPLICATE' THEN 1 ELSE 0 END), 0)
FROM discovery.Results WHERE CampaignId = @id", new { id = c.Id, dayStartUtc }, cancellationToken: ct));
        var remainingToday = c.DailyLimit - counts.Today;
        var remainingTarget = c.TargetCount - counts.Valid;
        var spent = c.CostSpent;

        var queries = BuildQueries(c);
        var combos = queries.SelectMany(q => searchSources.Select(s => (Query: q, Source: s))).ToList();
        var index = c.NextQueryIndex;
        var pageToken = c.NextPageToken;
        var fit = c.FitContext;

        // ---- target websites: each company domain listed in the campaign is analysed directly (once per campaign)
        foreach (var domain in c.TargetWebsites)
        {
            ct.ThrowIfCancellationRequested();
            if (remainingTarget <= 0 || remainingToday <= 0) break;
            var site = new DiscoveredCompany { ExternalId = "site:" + domain, Name = domain, Website = $"https://{domain}/", SourceUrl = $"https://{domain}/" };
            var siteQuery = new DiscoverySearchQuery(domain, null, null, c.ProductLine, null, c.SoftwareNeeds, c.BusinessTypeCodes);
            var outcome = await ProcessCompanyAsync(conn, c, runId, DiscoverySourceCodes.WebsiteAnalyzer, siteQuery, site, tools, fit, ct);
            if (outcome.Kind == Outcome.Skipped) continue;
            state.Found++; remainingToday--;
            if (outcome.Kind == Outcome.Duplicate) state.Duplicates++;
            else { state.New++; remainingTarget--; }
            if (outcome.AutoImportResultId is { } sid)
            {
                try { await _importer.ApproveAndImportAsync(sid, null, null, automatic: true, ct); state.Imported++; }
                catch (BusinessRuleException ex) { _log.LogWarning("Auto-import of discovery result {Id} failed: {Message}", sid, ex.Message); }
            }
            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Campaigns SET TotalFound = TotalFound + 1, TotalDuplicates = TotalDuplicates + @dup WHERE Id = @id;
UPDATE discovery.CampaignRuns SET FoundCount = FoundCount + 1, NewCount = NewCount + @new, DuplicateCount = DuplicateCount + @dup WHERE Id = @runId;",
                new { id = c.Id, runId, dup = outcome.Kind == Outcome.Duplicate ? 1 : 0, @new = outcome.Kind == Outcome.Duplicate ? 0 : 1 }, cancellationToken: ct));
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (remainingTarget <= 0) return (DiscoveryRunStopReasons.TargetReached, $"Đã đạt mục tiêu {c.TargetCount} doanh nghiệp hợp lệ.");
            if (remainingToday <= 0) return (DiscoveryRunStopReasons.DailyLimit, $"Đã đạt giới hạn {c.DailyLimit} doanh nghiệp/ngày.");
            if (index >= combos.Count) return (DiscoveryRunStopReasons.QueriesExhausted, "Đã chạy hết các truy vấn từ khóa × tỉnh/thành.");

            var (q, (connector, settings)) = combos[index];
            var costPerRequest = c.CostPerRequest ?? settings.GetDecimal("costPerRequest") ?? 0m;
            if (c.Budget is not null && spent + costPerRequest > c.Budget)
                return (DiscoveryRunStopReasons.BudgetExhausted, $"Ngân sách {c.Budget:N0} không đủ cho yêu cầu tiếp theo (đã dùng {spent:N0}).");

            var page = await _usage.TrackAsync(new SourceCallContext(connector.SourceCode, DiscoverySourceOperations.Search, q.TextQuery, c.Id, runId), settings, 1,
                () => connector.SearchAsync(q with { PageToken = pageToken }, 20, settings, ct),
                p => (p.BillableRequests, p.Companies.Count, true, null, null), ct);
            var requestCost = costPerRequest * page.BillableRequests;
            spent += requestCost;
            state.Requests += page.BillableRequests;
            state.Cost += requestCost;

            var pageFound = 0; var pageNew = 0; var pageDup = 0; var pageSkipped = 0;
            var processedAll = true;
            foreach (var company in page.Companies)
            {
                if (remainingToday <= 0 || remainingTarget <= 0) { processedAll = false; break; }
                var outcome = await ProcessCompanyAsync(conn, c, runId, connector.SourceCode, q, company, tools, fit, ct);
                switch (outcome.Kind)
                {
                    case Outcome.Skipped: pageSkipped++; continue;
                    case Outcome.Duplicate: pageDup++; break;
                    default: pageNew++; remainingTarget--; break;
                }
                pageFound++;
                remainingToday--;
                if (outcome.AutoImportResultId is { } rid)
                {
                    try
                    {
                        await _importer.ApproveAndImportAsync(rid, null, null, automatic: true, ct);
                        state.Imported++;
                    }
                    catch (BusinessRuleException ex)
                    {
                        _log.LogWarning("Auto-import of discovery result {Id} failed: {Message}", rid, ex.Message);
                    }
                }
            }
            state.Found += pageFound; state.New += pageNew; state.Duplicates += pageDup; state.Skipped += pageSkipped;

            // advance the cursor; a partially processed page is requested again next time (already stored companies are skipped)
            if (processedAll)
            {
                pageToken = page.NextPageToken;
                if (pageToken is null) index++;
            }

            await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Campaigns SET NextQueryIndex = @index, NextPageToken = @pageToken, TotalFound = TotalFound + @found,
       TotalDuplicates = TotalDuplicates + @dup, TotalRequests = TotalRequests + @req, CostSpent = CostSpent + @cost
WHERE Id = @id;
UPDATE discovery.CampaignRuns SET RequestCount = RequestCount + @req, Cost = Cost + @cost, FoundCount = FoundCount + @found,
       NewCount = NewCount + @new, DuplicateCount = DuplicateCount + @dup, SkippedCount = SkippedCount + @skipped
WHERE Id = @runId;", new
            {
                id = c.Id, runId, index, pageToken, found = pageFound, dup = pageDup, @new = pageNew, skipped = pageSkipped,
                req = page.BillableRequests, cost = requestCost
            }, cancellationToken: ct));
        }
    }

    private enum Outcome { New, Duplicate, Skipped }
    private sealed record ProcessResult(Outcome Kind, long? AutoImportResultId = null);

    private async Task<ProcessResult> ProcessCompanyAsync(IDbConnection conn, CampaignRow c, long runId, string sourceCode, DiscoverySearchQuery q,
        DiscoveredCompany company, RunTools tools, CampaignFitContext fit, CancellationToken ct)
    {
        var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM discovery.Results WHERE CampaignId = @id AND SourceCode = @src AND ExternalId = @ext",
            new { id = c.Id, src = sourceCode, ext = company.ExternalId }, cancellationToken: ct));
        if (exists > 0) return new ProcessResult(Outcome.Skipped);
        if (company.EmployeeCount is { } emp && (emp < (c.CompanySizeMin ?? 0) || emp > (c.CompanySizeMax ?? int.MaxValue)))
            return new ProcessResult(Outcome.Skipped);
        // business type (legal form) written in the listed name outside the campaign's types: skipped before any paid lookup
        if (c.BusinessTypeCodes.Count > 0 && BusinessTypes.Detect(company.Name) is { } listedType && !c.BusinessTypeCodes.Contains(listedType))
            return new ProcessResult(Outcome.Skipped);
        // region criterion: a company whose province is known to be outside the campaign's regions is skipped
        if (c.Regions.Count > 0 && c.Provinces.Count == 0
            && (DiscoveryRegions.RegionOf(company.Province) ?? DiscoveryRegions.RegionOfAddress(company.Address)) is { } knownRegion && !c.Regions.Contains(knownRegion))
            return new ProcessResult(Outcome.Skipped);

        CompanyEnrichment? enrichment = null;
        if (tools.Enricher is { } e && WebsiteAnalyzerConnector.IsCompanyDomain(company.Website))
        {
            try
            {
                enrichment = await _usage.TrackAsync(new SourceCallContext(e.Connector.SourceCode, DiscoverySourceOperations.Enrich, company.Website, tools.CampaignId, tools.RunId),
                    e.Settings, 1, () => e.Connector.EnrichAsync(company, e.Settings, ct), r => (1, r.Verified ? 1 : 0, true, null, r.Verified ? null : r.Note), ct);
            }
            catch (DiscoveryQuotaException ex) { enrichment = CompanyEnrichment.NotVerified(ex.Message); }
        }
        else if (tools.Enricher is not null && company.Website is not null)
            enrichment = CompanyEnrichment.NotVerified("Website là trang mạng xã hội/sàn TMĐT, không phân tích");
        // a target website is named by its own page title (as published) instead of the bare domain
        if (company.ExternalId.StartsWith("site:", StringComparison.Ordinal) && enrichment is { Verified: true, Title: { Length: > 0 } siteTitle })
            company = company with { Name = Cut(siteTitle, 300)! };

        // contact data strictly as published: source listing first, then the company's own homepage
        var phone = ContactNormalizer.NormalizePhone(company.Phone);
        string? phoneSourceUrl = phone is null ? null : company.SourceUrl;
        if (phone is null && enrichment?.Phones.FirstOrDefault() is { } p) { phone = p.Value; phoneSourceUrl = p.SourceUrl; }
        var email = ContactNormalizer.NormalizeEmail(company.Email);
        string? emailSourceUrl = email is null ? null : company.SourceUrl;
        if (email is null && enrichment?.Emails.FirstOrDefault() is { } em) { email = em.Value; emailSourceUrl = em.SourceUrl; }
        var taxCode = ContactNormalizer.NormalizeTaxCode(company.TaxCode) ?? enrichment?.TaxCode?.Value;
        var registry = await VerifyRegistryAsync(sourceCode, company, taxCode, tools, ct);
        var businessType = BusinessTypes.Detect(registry.Company?.Name, company.Name);
        if (c.BusinessTypeCodes.Count > 0 && businessType is not null && !c.BusinessTypeCodes.Contains(businessType))
            return new ProcessResult(Outcome.Skipped);
        var matchedNeeds = enrichment is { Verified: true }
            ? SoftwareNeedMatcher.Match(c.SoftwareNeeds, enrichment.Title, enrichment.Description, enrichment.Text)
            : Array.Empty<string>();
        var address = company.Address ?? registry.Company?.Address;
        var domain = WebsiteAnalyzerConnector.IsCompanyDomain(company.Website) ? ContactNormalizer.ExtractDomain(company.Website) : null;
        var province = company.Province ?? q.Province;
        var normalizedName = ContactNormalizer.NormalizeCompanyName(company.Name);

        var eval = DiscoveryFit.Evaluate(fit, company, enrichment, phone, email, company.Website, taxCode, province,
            _scoring is null ? null : await _scoring.GetAsync(ct), businessType, matchedNeeds);
        var dup = await DiscoveryDeduplicator.FindAsync(conn, null,
            new DedupeKeys(sourceCode, company.ExternalId, taxCode, phone, domain, normalizedName, province, DiscoveryFit.NormalizeProvince(province)), ct);

        var signals = enrichment is { Verified: true }
            ? enrichment.IndustrySignals.Select(s => "Ngành: " + s).Concat(enrichment.NeedSignals).ToList()
            : new List<string>();
        var status = dup is null ? DiscoveryResultStatuses.New : DiscoveryResultStatuses.Duplicate;
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO discovery.Results (CampaignId, RunId, SourceCode, ExternalId, CompanyName, NormalizedName, Address, Province, Phone, NormalizedPhone,
    Website, WebsiteDomain, Email, EmailSourceUrl, PhoneSourceUrl, TaxCode, IndustryGuess, IndustrySource, BusinessStatus, WebsiteTitle,
    WebsiteDescription, WebsiteSignalsJson, WebsiteVerified, WebsiteCheckNote, SourceUrl, Confidence, RawJson, FitScore, FitGrade, FitReasonsJson,
    SuggestedPitch, Status, DuplicateEntityType, DuplicateEntityId, DuplicateReason, RegistryVerified, RegistryName, RegistryNote,
    BusinessType, MatchedNeedsJson, WebsiteText)
OUTPUT INSERTED.Id
VALUES (@CampaignId, @RunId, @SourceCode, @ExternalId, @CompanyName, @NormalizedName, @Address, @Province, @Phone, @NormalizedPhone,
    @Website, @WebsiteDomain, @Email, @EmailSourceUrl, @PhoneSourceUrl, @TaxCode, @IndustryGuess, @IndustrySource, @BusinessStatus, @WebsiteTitle,
    @WebsiteDescription, @WebsiteSignalsJson, @WebsiteVerified, @WebsiteCheckNote, @SourceUrl, @Confidence, @RawJson, @FitScore, @FitGrade, @FitReasonsJson,
    @SuggestedPitch, @Status, @DuplicateEntityType, @DuplicateEntityId, @DuplicateReason, @RegistryVerified, @RegistryName, @RegistryNote,
    @BusinessType, @MatchedNeedsJson, @WebsiteText)", new
        {
            CampaignId = c.Id, RunId = runId, SourceCode = sourceCode, company.ExternalId, CompanyName = Cut(company.Name, 300), NormalizedName = Cut(normalizedName, 300),
            Address = Cut(address, 500), Province = Cut(province, 100), Phone = Cut(company.Phone ?? phone, 30), NormalizedPhone = phone,
            Website = Cut(company.Website, 500), WebsiteDomain = Cut(domain, 200), Email = email, EmailSourceUrl = Cut(emailSourceUrl, 1000),
            PhoneSourceUrl = Cut(phoneSourceUrl, 1000), TaxCode = taxCode, IndustryGuess = eval.IndustryGuess, IndustrySource = eval.IndustrySource,
            company.BusinessStatus, WebsiteTitle = enrichment?.Title, WebsiteDescription = enrichment?.Description,
            WebsiteSignalsJson = DiscoveryJson.Serialize(signals), WebsiteVerified = enrichment?.Verified ?? false,
            WebsiteCheckNote = Cut(enrichment?.Note, 500), SourceUrl = Cut(company.SourceUrl, 1000), eval.Confidence, company.RawJson,
            eval.FitScore, eval.FitGrade, FitReasonsJson = JsonSerializer.Serialize(eval.Reasons, JsonOpts), SuggestedPitch = Cut(eval.SuggestedPitch, 2000),
            Status = status, DuplicateEntityType = dup?.EntityType, DuplicateEntityId = dup?.EntityId, DuplicateReason = Cut(dup?.Reason, 300),
            RegistryVerified = registry.Verified, RegistryName = Cut(registry.Company?.Name, 300), RegistryNote = Cut(registry.Note, 500),
            BusinessType = businessType, MatchedNeedsJson = DiscoveryJson.Serialize(matchedNeeds),
            WebsiteText = enrichment is { Verified: true } ? Cut(enrichment.Text, WebsiteContentAnalyzer.MaxTextLength) : null
        }, cancellationToken: ct));

        // optional AI web research of the analysed website (recorded on the result; without AI the rule-based output stays and says so)
        if (c.AiResearch && enrichment is { Verified: true } && _research is not null)
        {
            try { await _research.ResearchAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "AI research of discovery result {Id} failed", id); }
        }

        if (dup is not null) return new ProcessResult(Outcome.Duplicate);
        var autoImport = !c.RequireReview && eval.FitScore >= c.AutoImportMinScore;
        return new ProcessResult(Outcome.New, autoImport ? id : null);
    }

    private sealed record RegistryCheck(bool? Verified, DiscoveredCompany? Company, string? Note);

    /// <summary>
    /// Confirms a known tax code in the business register (BUSINESS_REGISTRY, when active and configured). Verified = true when the
    /// register has the enterprise, false when it does not, null when not checked (no tax code, no registry, quota or provider error).
    /// </summary>
    private async Task<RegistryCheck> VerifyRegistryAsync(string sourceCode, DiscoveredCompany company, string? taxCode, RunTools tools, CancellationToken ct)
    {
        if (sourceCode == DiscoverySourceCodes.BusinessRegistry && company.TaxCode is not null)
            return new RegistryCheck(true, company, "Dữ liệu lấy trực tiếp từ nguồn đăng ký doanh nghiệp");
        if (taxCode is null || tools.Registry is not { } reg) return new RegistryCheck(null, null, null);
        try
        {
            var found = await _usage.TrackAsync(new SourceCallContext(reg.Connector.SourceCode, DiscoverySourceOperations.Lookup, taxCode, tools.CampaignId, tools.RunId),
                reg.Settings, 1, () => reg.Connector.LookupByTaxCodeAsync(taxCode, reg.Settings, ct), r => (1, r is null ? 0 : 1, true, null, null), ct);
            return found is null
                ? new RegistryCheck(false, null, $"Không tìm thấy MST {taxCode} trong nguồn đăng ký doanh nghiệp")
                : new RegistryCheck(true, found, $"MST {taxCode} khớp doanh nghiệp đăng ký: {found.Name}");
        }
        catch (DiscoveryQuotaException ex) { return new RegistryCheck(null, null, ex.Message); }
        catch (DiscoverySourceException ex) { return new RegistryCheck(null, null, "Không kiểm tra được MST: " + ex.Message); }
    }

    private async Task FinishAsync(IDbConnection conn, CampaignRow c, long runId, RunState s, bool failed, string? stopReason, string? message)
    {
        // runs on cancellation too: never pass the request token here
        var now = _clock.UtcNow;
        var newStatus = stopReason switch
        {
            DiscoveryRunStopReasons.TargetReached or DiscoveryRunStopReasons.QueriesExhausted => CampaignStatuses.Completed,
            DiscoveryRunStopReasons.BudgetExhausted or DiscoveryRunStopReasons.SourceNotConfigured => CampaignStatuses.Paused,
            _ => (string?)null,
        };
        var nextRun = newStatus is null ? DiscoverySchedule.NextRun(c.ScheduleType, c.ScheduleCron, c.ScheduleIntervalMinutes, now, _opt.ResolveTimeZone()) : null;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.CampaignRuns SET Status = @runStatus, StopReason = @stopReason, Message = @message, ImportedCount = @imported, FinishedAt = @now
WHERE Id = @runId;
UPDATE discovery.Campaigns SET LockedUntil = NULL, LastRunAt = @now,
       Status = ISNULL(@newStatus, Status),
       StatusReason = CASE WHEN @newStatus IS NOT NULL OR @failed = 1 THEN @message ELSE StatusReason END,
       NextRunAt = CASE WHEN ISNULL(@newStatus, Status) = 'RUNNING' THEN @nextRun ELSE NULL END
WHERE Id = @id;", new
        {
            runId, id = c.Id, now, runStatus = failed ? "FAILED" : "COMPLETED", stopReason, message = Cut(message, 500), imported = s.Imported,
            newStatus, nextRun, failed
        }));
        await _audit.WriteAsync(conn, null, "discovery.campaign.run", "DISCOVERY_CAMPAIGN", c.Id, null,
            new { runId, failed, stopReason, s.Requests, s.Cost, s.Found, s.New, s.Duplicates, s.Imported });
        _log.LogInformation("Discovery run {RunId} finished: {Status} {StopReason} found={Found} new={New} dup={Dup} cost={Cost}",
            runId, failed ? "FAILED" : "COMPLETED", stopReason, s.Found, s.New, s.Duplicates, s.Cost);
    }

    /// <summary>
    /// keyword × province text queries ("công ty xây dựng Hà Nội"); industries are used when no keywords are set; without explicit provinces the
    /// provinces of the selected regions are used. Software needs and business types travel with each query as hints for the connectors.
    /// </summary>
    public static IReadOnlyList<DiscoverySearchQuery> BuildQueries(CampaignRow c)
    {
        var terms = c.Keywords.Count > 0 ? c.Keywords : c.Industries;
        var searchProvinces = c.SearchProvinces;
        var provinces = searchProvinces.Count > 0 ? searchProvinces.Cast<string?>().ToList() : new List<string?> { null };
        var needs = c.SoftwareNeeds;
        var types = c.BusinessTypeCodes;
        return terms.SelectMany(t => provinces.Select(p =>
            new DiscoverySearchQuery(p is null ? t : $"{t} {p}", t, p, c.ProductLine, null, needs.Count > 0 ? needs : null, types.Count > 0 ? types : null))).ToList();
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

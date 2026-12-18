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

    public DiscoveryRunner(IDbConnectionFactory db, IDiscoverySourceService sources, IEnumerable<IDiscoveryConnector> connectors, DiscoveryImporter importer,
        ICurrentUser user, IAuditWriter audit, IClock clock, IOptions<DiscoveryOptions> opt, ILogger<DiscoveryRunner> log,
        ILeadScoringConfigProvider? scoring = null)
    {
        _scoring = scoring;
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
                : connector.CheckConfiguration(settings);
            if (issue is not null)
                throw new SourceNotConfiguredException($"Nguồn dữ liệu '{code}' chưa được cấu hình (source not configured): {issue}. Vào Discovery > Sources để nhập API key và kích hoạt.");
            searchSources.Add((connector!, settings!));
        }

        (IDiscoveryEnrichmentConnector Connector, DiscoverySourceSettings Settings)? enricher = null;
        if (c.EnrichWebsite)
        {
            var web = _connectors.OfType<IDiscoveryEnrichmentConnector>().FirstOrDefault(x => x.SourceCode == DiscoverySourceCodes.WebsiteAnalyzer);
            var ws = web is null ? null : await _sources.GetSettingsAsync(web.SourceCode, ct);
            if (web is not null && ws is { IsActive: true } && web.CheckConfiguration(ws) is null) enricher = (web, ws);
        }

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
        var fit = new CampaignFitContext(c.ProductLine, c.Industries, c.Provinces);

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

            var page = await connector.SearchAsync(q with { PageToken = pageToken }, 20, settings, ct);
            var requestCost = costPerRequest * page.BillableRequests;
            spent += requestCost;
            state.Requests += page.BillableRequests;
            state.Cost += requestCost;

            var pageFound = 0; var pageNew = 0; var pageDup = 0; var pageSkipped = 0;
            var processedAll = true;
            foreach (var company in page.Companies)
            {
                if (remainingToday <= 0 || remainingTarget <= 0) { processedAll = false; break; }
                var outcome = await ProcessCompanyAsync(conn, c, runId, connector.SourceCode, q, company, enricher, fit, ct);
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
        DiscoveredCompany company, (IDiscoveryEnrichmentConnector Connector, DiscoverySourceSettings Settings)? enricher, CampaignFitContext fit, CancellationToken ct)
    {
        var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM discovery.Results WHERE CampaignId = @id AND SourceCode = @src AND ExternalId = @ext",
            new { id = c.Id, src = sourceCode, ext = company.ExternalId }, cancellationToken: ct));
        if (exists > 0) return new ProcessResult(Outcome.Skipped);
        if (company.EmployeeCount is { } emp && (emp < (c.CompanySizeMin ?? 0) || emp > (c.CompanySizeMax ?? int.MaxValue)))
            return new ProcessResult(Outcome.Skipped);

        CompanyEnrichment? enrichment = null;
        if (enricher is { } e && WebsiteAnalyzerConnector.IsCompanyDomain(company.Website))
            enrichment = await e.Connector.EnrichAsync(company, e.Settings, ct);
        else if (enricher is not null && company.Website is not null)
            enrichment = CompanyEnrichment.NotVerified("Website là trang mạng xã hội/sàn TMĐT, không phân tích");

        // contact data strictly as published: source listing first, then the company's own homepage
        var phone = ContactNormalizer.NormalizePhone(company.Phone);
        string? phoneSourceUrl = phone is null ? null : company.SourceUrl;
        if (phone is null && enrichment?.Phones.FirstOrDefault() is { } p) { phone = p.Value; phoneSourceUrl = p.SourceUrl; }
        var email = ContactNormalizer.NormalizeEmail(company.Email);
        string? emailSourceUrl = email is null ? null : company.SourceUrl;
        if (email is null && enrichment?.Emails.FirstOrDefault() is { } em) { email = em.Value; emailSourceUrl = em.SourceUrl; }
        var taxCode = ContactNormalizer.NormalizeTaxCode(company.TaxCode) ?? enrichment?.TaxCode?.Value;
        var domain = WebsiteAnalyzerConnector.IsCompanyDomain(company.Website) ? ContactNormalizer.ExtractDomain(company.Website) : null;
        var province = company.Province ?? q.Province;
        var normalizedName = ContactNormalizer.NormalizeCompanyName(company.Name);

        var eval = DiscoveryFit.Evaluate(fit, company, enrichment, phone, email, company.Website, taxCode, province,
            _scoring is null ? null : await _scoring.GetAsync(ct));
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
    SuggestedPitch, Status, DuplicateEntityType, DuplicateEntityId, DuplicateReason)
OUTPUT INSERTED.Id
VALUES (@CampaignId, @RunId, @SourceCode, @ExternalId, @CompanyName, @NormalizedName, @Address, @Province, @Phone, @NormalizedPhone,
    @Website, @WebsiteDomain, @Email, @EmailSourceUrl, @PhoneSourceUrl, @TaxCode, @IndustryGuess, @IndustrySource, @BusinessStatus, @WebsiteTitle,
    @WebsiteDescription, @WebsiteSignalsJson, @WebsiteVerified, @WebsiteCheckNote, @SourceUrl, @Confidence, @RawJson, @FitScore, @FitGrade, @FitReasonsJson,
    @SuggestedPitch, @Status, @DuplicateEntityType, @DuplicateEntityId, @DuplicateReason)", new
        {
            CampaignId = c.Id, RunId = runId, SourceCode = sourceCode, company.ExternalId, CompanyName = Cut(company.Name, 300), NormalizedName = Cut(normalizedName, 300),
            Address = Cut(company.Address, 500), Province = Cut(province, 100), Phone = Cut(company.Phone ?? phone, 30), NormalizedPhone = phone,
            Website = Cut(company.Website, 500), WebsiteDomain = Cut(domain, 200), Email = email, EmailSourceUrl = Cut(emailSourceUrl, 1000),
            PhoneSourceUrl = Cut(phoneSourceUrl, 1000), TaxCode = taxCode, IndustryGuess = eval.IndustryGuess, IndustrySource = eval.IndustrySource,
            company.BusinessStatus, WebsiteTitle = enrichment?.Title, WebsiteDescription = enrichment?.Description,
            WebsiteSignalsJson = DiscoveryJson.Serialize(signals), WebsiteVerified = enrichment?.Verified ?? false,
            WebsiteCheckNote = Cut(enrichment?.Note, 500), SourceUrl = Cut(company.SourceUrl, 1000), eval.Confidence, company.RawJson,
            eval.FitScore, eval.FitGrade, FitReasonsJson = JsonSerializer.Serialize(eval.Reasons, JsonOpts), SuggestedPitch = Cut(eval.SuggestedPitch, 2000),
            Status = status, DuplicateEntityType = dup?.EntityType, DuplicateEntityId = dup?.EntityId, DuplicateReason = Cut(dup?.Reason, 300)
        }, cancellationToken: ct));

        if (dup is not null) return new ProcessResult(Outcome.Duplicate);
        var autoImport = !c.RequireReview && eval.FitScore >= c.AutoImportMinScore;
        return new ProcessResult(Outcome.New, autoImport ? id : null);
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

    /// <summary>keyword × province text queries ("công ty xây dựng Hà Nội"); industries are used when no keywords are set.</summary>
    public static IReadOnlyList<DiscoverySearchQuery> BuildQueries(CampaignRow c)
    {
        var terms = c.Keywords.Count > 0 ? c.Keywords : c.Industries;
        var provinces = c.Provinces.Count > 0 ? c.Provinces.Cast<string?>().ToList() : new List<string?> { null };
        return terms.SelectMany(t => provinces.Select(p => new DiscoverySearchQuery(p is null ? t : $"{t} {p}", t, p, c.ProductLine, null))).ToList();
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

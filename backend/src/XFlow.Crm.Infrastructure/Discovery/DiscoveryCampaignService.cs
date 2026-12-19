using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Discovery;

public interface IDiscoveryCampaignService
{
    Task<PagedResult<CampaignDto>> ListAsync(PageRequest page, string? status, CancellationToken ct = default);
    Task<CampaignDetailDto> GetAsync(long id, CancellationToken ct = default);
    Task<CampaignDto> CreateAsync(CampaignRequest req, CancellationToken ct = default);
    Task<CampaignDto> UpdateAsync(long id, CampaignRequest req, CancellationToken ct = default);
    Task<CampaignDto> PauseAsync(long id, CancellationToken ct = default);
    Task<CampaignStats> GetStatsAsync(long id, CancellationToken ct = default);
}

public sealed class DiscoveryCampaignService : IDiscoveryCampaignService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IClock _clock;
    private readonly DiscoveryOptions _opt;
    private readonly ILogger<DiscoveryCampaignService> _log;

    public DiscoveryCampaignService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IClock clock,
        IOptions<DiscoveryOptions> opt, ILogger<DiscoveryCampaignService> log)
    {
        _db = db; _user = user; _audit = audit; _events = events; _clock = clock; _opt = opt.Value; _log = log;
    }

    public async Task<PagedResult<CampaignDto>> ListAsync(PageRequest page, string? status, CancellationToken ct = default)
    {
        var sortCol = page.SortBy?.ToLowerInvariant() switch
        {
            "name" => "Name", "status" => "Status", "totalfound" => "TotalFound", "lastrunat" => "LastRunAt", _ => "CreatedAt"
        };
        var where = "IsDeleted = 0 AND (@status IS NULL OR Status = @status) AND (@search IS NULL OR Name LIKE N'%' + @search + N'%' OR Code = @search)";
        await using var conn = await _db.OpenAsync(ct);
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM discovery.Campaigns WHERE {where};
SELECT {CampaignRow.Columns} FROM discovery.Campaigns WHERE {where}
ORDER BY {sortCol} {(page.SortDesc ? "DESC" : "ASC")}, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;",
            new { status, search = string.IsNullOrWhiteSpace(page.Search) ? null : page.Search.Trim(), offset = page.Offset, size = page.SafePageSize },
            cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var rows = (await grid.ReadAsync<CampaignRow>()).Select(CampaignDto.From).ToList();
        return new PagedResult<CampaignDto>(rows, total, page.SafePage, page.SafePageSize);
    }

    public async Task<CampaignDetailDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var row = await LoadAsync(conn, id, ct);
        var stats = await StatsAsync(conn, id, row, ct);
        var runs = (await conn.QueryAsync<CampaignRunDto>(new CommandDefinition(
            "SELECT TOP 20 * FROM discovery.CampaignRuns WHERE CampaignId = @id ORDER BY StartedAt DESC, Id DESC", new { id }, cancellationToken: ct))).ToList();
        return new CampaignDetailDto(CampaignDto.From(row), stats, runs);
    }

    public async Task<CampaignStats> GetStatsAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await StatsAsync(conn, id, await LoadAsync(conn, id, ct), ct);
    }

    public async Task<CampaignDto> CreateAsync(CampaignRequest req, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var v = await ValidateAsync(conn, req, ct);
        await using var tx = conn.BeginTransaction();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO discovery.Campaigns (Name, ProductLine, SourceCodesCsv, EnrichWebsite, IndustriesJson, ProvincesJson, KeywordsJson, CompanySizeMin, CompanySizeMax,
    TargetCount, DailyLimit, Budget, CostPerRequest, ScheduleType, ScheduleCron, ScheduleIntervalMinutes, RequireReview, AutoImportMinScore,
    DefaultOwnerUserId, Status, CreatedBy, RegionsJson, BusinessTypesJson, TargetWebsitesJson, SoftwareNeedsJson, AiResearch)
OUTPUT INSERTED.Id
VALUES (@Name, @ProductLine, @SourceCodesCsv, @EnrichWebsite, @IndustriesJson, @ProvincesJson, @KeywordsJson, @CompanySizeMin, @CompanySizeMax,
    @TargetCount, @DailyLimit, @Budget, @CostPerRequest, @ScheduleType, @ScheduleCron, @ScheduleIntervalMinutes, @RequireReview, @AutoImportMinScore,
    @DefaultOwnerUserId, 'DRAFT', @UserId, @RegionsJson, @BusinessTypesJson, @TargetWebsitesJson, @SoftwareNeedsJson, @AiResearch)", Params(v, req), tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "discovery.campaign.created", "DISCOVERY_CAMPAIGN", id, null, Params(v, req), ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("discovery.campaign_created", "DISCOVERY_CAMPAIGN", id, new { v.Name, v.ProductLine }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Discovery campaign {Id} created by {UserId}", id, _user.UserId);
        return CampaignDto.From(await LoadAsync(conn, id, ct));
    }

    public async Task<CampaignDto> UpdateAsync(long id, CampaignRequest req, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var current = await LoadAsync(conn, id, ct);
        if (string.IsNullOrWhiteSpace(req.RowVersion)) throw ValidationException.For("rowVersion", "rowVersion is required.");
        byte[] rv;
        try { rv = Convert.FromBase64String(req.RowVersion); } catch (FormatException) { throw ValidationException.For("rowVersion", "Invalid rowVersion."); }
        var v = await ValidateAsync(conn, req, ct);

        // a change of the search space restarts the query cursor
        var searchChanged = v.KeywordsJson != current.KeywordsJson || v.ProvincesJson != current.ProvincesJson ||
                            v.IndustriesJson != current.IndustriesJson || v.SourceCodesCsv != current.SourceCodesCsv ||
                            v.RegionsJson != current.RegionsJson || v.SoftwareNeedsJson != current.SoftwareNeedsJson ||
                            v.BusinessTypesJson != current.BusinessTypesJson || v.TargetWebsitesJson != current.TargetWebsitesJson;
        var p = Params(v, req);
        p.Add("Id", id); p.Add("Rv", rv); p.Add("ResetCursor", searchChanged);
        p.Add("NextRunAt", current.Status == CampaignStatuses.Running
            ? DiscoverySchedule.NextRun(v.ScheduleType, v.ScheduleCron, v.ScheduleIntervalMinutes, _clock.UtcNow, _opt.ResolveTimeZone()) : null);

        await using var tx = conn.BeginTransaction();
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Campaigns SET Name = @Name, ProductLine = @ProductLine, SourceCodesCsv = @SourceCodesCsv, EnrichWebsite = @EnrichWebsite,
    IndustriesJson = @IndustriesJson, ProvincesJson = @ProvincesJson, KeywordsJson = @KeywordsJson, CompanySizeMin = @CompanySizeMin,
    CompanySizeMax = @CompanySizeMax, TargetCount = @TargetCount, DailyLimit = @DailyLimit, Budget = @Budget, CostPerRequest = @CostPerRequest,
    ScheduleType = @ScheduleType, ScheduleCron = @ScheduleCron, ScheduleIntervalMinutes = @ScheduleIntervalMinutes, RequireReview = @RequireReview,
    AutoImportMinScore = @AutoImportMinScore, DefaultOwnerUserId = @DefaultOwnerUserId,
    RegionsJson = @RegionsJson, BusinessTypesJson = @BusinessTypesJson, TargetWebsitesJson = @TargetWebsitesJson, SoftwareNeedsJson = @SoftwareNeedsJson,
    AiResearch = @AiResearch,
    NextQueryIndex = CASE WHEN @ResetCursor = 1 THEN 0 ELSE NextQueryIndex END,
    NextPageToken = CASE WHEN @ResetCursor = 1 THEN NULL ELSE NextPageToken END,
    NextRunAt = CASE WHEN Status = 'RUNNING' THEN @NextRunAt ELSE NextRunAt END,
    Status = CASE WHEN Status = 'COMPLETED' AND @ResetCursor = 1 THEN 'PAUSED' ELSE Status END,
    UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @UserId
WHERE Id = @Id AND IsDeleted = 0 AND RowVersion = @Rv", p, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The campaign was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "discovery.campaign.updated", "DISCOVERY_CAMPAIGN", id, CampaignDto.From(current), Params(v, req), ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("discovery.campaign_updated", "DISCOVERY_CAMPAIGN", id), ct);
        await tx.CommitAsync(ct);
        return CampaignDto.From(await LoadAsync(conn, id, ct));
    }

    public async Task<CampaignDto> PauseAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var current = await LoadAsync(conn, id, ct);
        if (current.Status is not (CampaignStatuses.Running or CampaignStatuses.Draft))
            throw new BusinessRuleException("invalid_status", $"A {current.Status} campaign cannot be paused.");
        await using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Campaigns SET Status = 'PAUSED', StatusReason = N'Tạm dừng bởi người dùng', NextRunAt = NULL, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @u
WHERE Id = @id", new { id, u = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "discovery.campaign.paused", "DISCOVERY_CAMPAIGN", id, new { current.Status }, new { Status = CampaignStatuses.Paused }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("discovery.campaign_paused", "DISCOVERY_CAMPAIGN", id), ct);
        await tx.CommitAsync(ct);
        return CampaignDto.From(await LoadAsync(conn, id, ct));
    }

    internal static async Task<CampaignRow> LoadAsync(System.Data.IDbConnection conn, long id, CancellationToken ct, System.Data.IDbTransaction? tx = null) =>
        await conn.QuerySingleOrDefaultAsync<CampaignRow>(new CommandDefinition(
            $"SELECT {CampaignRow.Columns} FROM discovery.Campaigns WHERE Id = @id AND IsDeleted = 0", new { id }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("Discovery campaign", id);

    // ------------------------------------------------------------------ stats
    private static async Task<CampaignStats> StatsAsync(System.Data.IDbConnection conn, long id, CampaignRow c, CancellationToken ct)
    {
        const string valid = "(r.Status <> 'DUPLICATE' AND (r.Phone IS NOT NULL OR r.Website IS NOT NULL OR r.Email IS NOT NULL))";
        const string potential = "(r.Status <> 'DUPLICATE' AND r.FitGrade IN ('WARM','HOT'))";
        string Group(string col) => $@"
SELECT {col} AS [Key], COUNT(*) AS Found, SUM(CASE WHEN {valid} THEN 1 ELSE 0 END) AS Valid,
       SUM(CASE WHEN {potential} THEN 1 ELSE 0 END) AS Potential, SUM(CASE WHEN r.Status = 'IMPORTED' THEN 1 ELSE 0 END) AS Imported
FROM discovery.Results r WHERE r.CampaignId = @id GROUP BY {col} ORDER BY COUNT(*) DESC;";

        using var grid = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) AS Found,
       ISNULL(SUM(CASE WHEN {valid} THEN 1 ELSE 0 END), 0) AS Valid,
       ISNULL(SUM(CASE WHEN r.Status = 'DUPLICATE' THEN 1 ELSE 0 END), 0) AS Duplicates,
       ISNULL(SUM(CASE WHEN r.Status <> 'DUPLICATE' AND r.WebsiteVerified = 1 THEN 1 ELSE 0 END), 0) AS Verified,
       ISNULL(SUM(CASE WHEN r.Status = 'NEW' THEN 1 ELSE 0 END), 0) AS PendingReview,
       ISNULL(SUM(CASE WHEN r.Status IN ('APPROVED','IMPORTED') THEN 1 ELSE 0 END), 0) AS Approved,
       ISNULL(SUM(CASE WHEN r.Status = 'REJECTED' THEN 1 ELSE 0 END), 0) AS Rejected,
       ISNULL(SUM(CASE WHEN r.Status = 'IMPORTED' THEN 1 ELSE 0 END), 0) AS Imported,
       ISNULL(SUM(CASE WHEN {potential} THEN 1 ELSE 0 END), 0) AS Potential,
       ISNULL(CAST(AVG(CAST(CASE WHEN r.Status <> 'DUPLICATE' THEN r.FitScore END AS DECIMAL(9,2))) AS DECIMAL(9,2)), 0) AS AverageFitScore
FROM discovery.Results r WHERE r.CampaignId = @id;

-- conversion: leads attributed to the campaign (crm.Leads.DiscoveryCampaignId, set on import, migration 1110)
SELECT COUNT(DISTINCT l.Id) AS LeadsCreated, COUNT(DISTINCT o.Id) AS OpportunitiesCreated,
       COUNT(DISTINCT CASE WHEN o.Stage = 'WON' THEN o.Id END) AS OpportunitiesWon,
       ISNULL(SUM(CASE WHEN o.Stage = 'WON' THEN o.EstimatedValue END), 0) AS WonValue,
       COUNT(DISTINCT CASE WHEN l.Qualification = 'QUALIFIED' OR l.Status IN ('QUALIFIED','CONVERTED') THEN l.Id END) AS LeadsQualified,
       COUNT(DISTINCT CASE WHEN l.Status = 'CONVERTED' THEN l.Id END) AS LeadsConverted
FROM crm.Leads l
LEFT JOIN crm.Opportunities o ON o.LeadId = l.Id AND o.IsDeleted = 0
WHERE l.DiscoveryCampaignId = @id AND l.IsDeleted = 0;
" + Group("r.SourceCode") + Group("r.IndustryGuess") + Group("r.Province"), new { id }, cancellationToken: ct));

        var s = await grid.ReadSingleAsync<CampaignStats>();
        var conv = await grid.ReadSingleAsync<(int LeadsCreated, int OpportunitiesCreated, int OpportunitiesWon, decimal WonValue, int LeadsQualified, int LeadsConverted)>();
        s.LeadsQualified = conv.LeadsQualified; s.LeadsConverted = conv.LeadsConverted;
        s.LeadsCreated = conv.LeadsCreated; s.OpportunitiesCreated = conv.OpportunitiesCreated; s.OpportunitiesWon = conv.OpportunitiesWon; s.WonValue = conv.WonValue;
        s.BySource = (await grid.ReadAsync<GroupStat>()).ToList();
        s.ByIndustry = (await grid.ReadAsync<GroupStat>()).ToList();
        s.ByProvince = (await grid.ReadAsync<GroupStat>()).ToList();
        s.Requests = c.TotalRequests;
        s.Cost = c.CostSpent;
        return s;
    }

    // ------------------------------------------------------------------ validation
    private sealed record Validated(string Name, string ProductLine, string SourceCodesCsv, string? IndustriesJson, string? ProvincesJson,
        string? KeywordsJson, string ScheduleType, string? ScheduleCron, int? ScheduleIntervalMinutes, int AutoImportMinScore,
        string? RegionsJson = null, string? BusinessTypesJson = null, string? TargetWebsitesJson = null, string? SoftwareNeedsJson = null);

    private DynamicParameters Params(Validated v, CampaignRequest r)
    {
        var p = new DynamicParameters();
        p.AddDynamicParams(new
        {
            v.Name, v.ProductLine, v.SourceCodesCsv, r.EnrichWebsite, v.IndustriesJson, v.ProvincesJson, v.KeywordsJson, r.CompanySizeMin, r.CompanySizeMax,
            r.TargetCount, r.DailyLimit, r.Budget, r.CostPerRequest, v.ScheduleType, v.ScheduleCron, v.ScheduleIntervalMinutes, r.RequireReview,
            v.AutoImportMinScore, r.DefaultOwnerUserId, UserId = _user.UserId,
            v.RegionsJson, v.BusinessTypesJson, v.TargetWebsitesJson, v.SoftwareNeedsJson, r.AiResearch
        });
        return p;
    }

    private static async Task<Validated> ValidateAsync(System.Data.IDbConnection conn, CampaignRequest r, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        void Err(string f, string m) => errors[f] = new[] { m };

        var name = r.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200) Err("name", "Name is required (max 200 characters).");
        var line = r.ProductLine?.Trim().ToUpperInvariant();
        if (line is null || !ProductLines.All.Contains(line)) Err("productLine", "A valid product line is required.");

        List<string> Clean(string[]? items, string field)
        {
            var list = (items ?? Array.Empty<string>()).Select(x => x?.Trim()).Where(x => !string.IsNullOrEmpty(x)).Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count > 50) Err(field, "At most 50 entries.");
            if (list.Any(x => x.Length > 100)) Err(field, "Each entry must be at most 100 characters.");
            return list;
        }
        var industries = Clean(r.Industries, "industries");
        var provinces = Clean(r.Provinces, "provinces");
        var keywords = Clean(r.Keywords, "keywords");
        var needs = Clean(r.SoftwareNeeds, "softwareNeeds");
        var regions = (r.Regions ?? Array.Empty<string>()).Select(x => x?.Trim().ToUpperInvariant()).Where(x => !string.IsNullOrEmpty(x)).Cast<string>().Distinct().ToList();
        if (regions.Any(x => !DiscoveryRegions.All.Contains(x))) Err("regions", $"Regions must be {string.Join(", ", DiscoveryRegions.All)}.");
        var types = (r.BusinessTypes ?? Array.Empty<string>()).Select(x => x?.Trim().ToUpperInvariant()).Where(x => !string.IsNullOrEmpty(x)).Cast<string>().Distinct().ToList();
        if (types.Any(x => !BusinessTypes.All.Contains(x))) Err("businessTypes", $"Business types must be {string.Join(", ", BusinessTypes.All)}.");
        var websites = new List<string>();
        foreach (var raw in (r.TargetWebsites ?? Array.Empty<string>()).Select(x => x?.Trim()).Where(x => !string.IsNullOrEmpty(x)).Cast<string>())
        {
            var domain = raw.Length <= 300 ? XFlow.Crm.Core.Leads.ContactNormalizer.ExtractDomain(raw) : null;
            if (domain is null || !domain.Contains('.') || !Connectors.WebsiteAnalyzerConnector.IsCompanyDomain(domain))
            { Err("targetWebsites", $"'{(raw.Length > 60 ? raw[..60] : raw)}' is not a company website domain (social networks and marketplaces are not analysed)."); break; }
            if (!websites.Contains(domain)) websites.Add(domain);
        }
        if (websites.Count > 200) Err("targetWebsites", "At most 200 websites.");
        var provinceCount = provinces.Count > 0 ? provinces.Count
            : regions.Where(DiscoveryRegions.Provinces.ContainsKey).Sum(x => DiscoveryRegions.Provinces[x].Length);
        if (keywords.Count == 0 && industries.Count == 0 && websites.Count == 0)
            Err("keywords", "At least one keyword or industry (or a target website) is required to build search queries.");
        if (Math.Max(1, keywords.Count == 0 ? industries.Count : keywords.Count) * Math.Max(1, provinceCount) > 2500)
            Err("keywords", "Too many keyword × province combinations (max 2500).");

        var sources = (r.SourceCodes ?? Array.Empty<string>()).Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
        if (sources.Count == 0 && (websites.Count == 0 || keywords.Count + industries.Count > 0))
            Err("sourceCodes", "At least one search source is required (a campaign with only target websites needs none).");
        else
        {
            var known = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT Code FROM discovery.Sources WHERE Role = 'SEARCH' AND Code IN @sources", new { sources }, cancellationToken: ct))).ToHashSet();
            var unknown = sources.Where(s => !known.Contains(s)).ToList();
            if (unknown.Count > 0) Err("sourceCodes", $"Unknown search source(s): {string.Join(", ", unknown)}.");
        }

        if (r.TargetCount is < 1 or > 100_000) Err("targetCount", "targetCount must be between 1 and 100000.");
        if (r.DailyLimit is < 1 or > 10_000) Err("dailyLimit", "dailyLimit must be between 1 and 10000.");
        if (r.Budget is < 0) Err("budget", "budget cannot be negative.");
        if (r.CostPerRequest is < 0) Err("costPerRequest", "costPerRequest cannot be negative.");
        if (r.CompanySizeMin is < 0 || r.CompanySizeMax is < 0) Err("companySizeMin", "Company size cannot be negative.");
        if (r.CompanySizeMin is not null && r.CompanySizeMax is not null && r.CompanySizeMin > r.CompanySizeMax)
            Err("companySizeMin", "companySizeMin must be <= companySizeMax.");
        var minScore = r.AutoImportMinScore ?? 45;
        if (minScore is < 0 or > 100) Err("autoImportMinScore", "autoImportMinScore must be between 0 and 100.");

        var schedule = (r.ScheduleType ?? CampaignScheduleTypes.Manual).Trim().ToUpperInvariant();
        string? cron = null; int? interval = null;
        if (!CampaignScheduleTypes.All.Contains(schedule)) Err("scheduleType", "scheduleType must be MANUAL, INTERVAL or CRON.");
        else if (schedule == CampaignScheduleTypes.Cron)
        {
            cron = r.ScheduleCron?.Trim();
            try { if (DiscoverySchedule.ParseCron(cron) is null) Err("scheduleCron", "scheduleCron is required for CRON schedules."); }
            catch (Cronos.CronFormatException ex) { Err("scheduleCron", $"Invalid cron expression: {ex.Message}"); }
        }
        else if (schedule == CampaignScheduleTypes.Interval)
        {
            interval = r.ScheduleIntervalMinutes;
            if (interval is null or < 15) Err("scheduleIntervalMinutes", "scheduleIntervalMinutes must be at least 15.");
        }

        if (r.DefaultOwnerUserId is not null &&
            await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Users WHERE Id = @id AND IsDeleted = 0 AND IsActive = 1 AND UserType = 'STAFF'",
                new { id = r.DefaultOwnerUserId }, cancellationToken: ct)) == 0)
            Err("defaultOwnerUserId", "Owner must be an active staff user.");

        if (errors.Count > 0) throw new ValidationException("The campaign is invalid.", errors);
        return new Validated(name!, line!, string.Join(',', sources), DiscoveryJson.Serialize(industries), DiscoveryJson.Serialize(provinces),
            DiscoveryJson.Serialize(keywords), schedule, cron, interval, minScore, DiscoveryJson.Serialize(regions), DiscoveryJson.Serialize(types),
            DiscoveryJson.Serialize(websites), DiscoveryJson.Serialize(needs));
    }
}

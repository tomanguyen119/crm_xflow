using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Discovery;

public interface IDiscoveryResultService
{
    Task<PagedResult<ResultDto>> ListAsync(PageRequest page, long? campaignId, string? status, int? minScore, CancellationToken ct = default);
    Task<ResultDto> GetAsync(long id, CancellationToken ct = default);
    Task<ApproveResultResponse> ApproveAsync(long id, long? ownerUserId, CancellationToken ct = default);
    Task<ResultDto> RejectAsync(long id, string? reason, CancellationToken ct = default);
}

/// <summary>Review workflow of discovery results. Approval hands the company to the CRM through <see cref="ILeadIntakeService"/>.</summary>
public sealed class DiscoveryResultService : IDiscoveryResultService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly DiscoveryImporter _importer;

    public DiscoveryResultService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, DiscoveryImporter importer)
    {
        _db = db; _user = user; _audit = audit; _events = events; _importer = importer;
    }

    public async Task<PagedResult<ResultDto>> ListAsync(PageRequest page, long? campaignId, string? status, int? minScore, CancellationToken ct = default)
    {
        if (status is not null && !DiscoveryResultStatuses.All.Contains(status)) throw ValidationException.For("status", "Unknown status.");
        var sort = page.SortBy?.ToLowerInvariant() switch
        {
            "companyname" => "r.CompanyName", "collectedat" => "r.CollectedAt", "confidence" => "r.Confidence", "province" => "r.Province", _ => "r.FitScore"
        };
        const string where = @"(@campaignId IS NULL OR r.CampaignId = @campaignId) AND (@status IS NULL OR r.Status = @status)
AND (@minScore IS NULL OR r.FitScore >= @minScore)
AND (@search IS NULL OR r.CompanyName LIKE N'%' + @search + N'%' OR r.Phone LIKE @search + '%' OR r.WebsiteDomain LIKE N'%' + @search + N'%')";
        var p = new { campaignId, status, minScore, search = string.IsNullOrWhiteSpace(page.Search) ? null : page.Search.Trim(), offset = page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        using var grid = await conn.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM discovery.Results r WHERE {where};
{ResultRow.Select.Replace("{raw}", "NULL")} WHERE {where}
ORDER BY {sort} {(page.SortDesc ? "DESC" : "ASC")}, r.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;", p, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var items = (await grid.ReadAsync<ResultRow>()).Select(ResultDto.From).ToList();
        return new PagedResult<ResultDto>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<ResultDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return ResultDto.From(await LoadAsync(conn, id, ct, includeRaw: true));
    }

    public async Task<ApproveResultResponse> ApproveAsync(long id, long? ownerUserId, CancellationToken ct = default)
    {
        if (ownerUserId is not null)
        {
            await using var c = await _db.OpenAsync(ct);
            if (await c.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT COUNT(*) FROM sec.Users WHERE Id = @ownerUserId AND IsDeleted = 0 AND IsActive = 1 AND UserType = 'STAFF'", new { ownerUserId }, cancellationToken: ct)) == 0)
                throw ValidationException.For("ownerUserId", "Owner must be an active staff user.");
        }
        return await _importer.ApproveAndImportAsync(id, ownerUserId, _user.UserId, automatic: false, ct);
    }

    public async Task<ResultDto> RejectAsync(long id, string? reason, CancellationToken ct = default)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason)) throw ValidationException.For("reason", "A reject reason is required.");
        if (reason.Length > 500) throw ValidationException.For("reason", "Reason is too long (max 500).");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = conn.BeginTransaction();
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Results SET Status = 'REJECTED', RejectReason = @reason, ReviewedBy = @u, ReviewedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
WHERE Id = @id AND Status IN ('NEW','DUPLICATE')", new { id, reason, u = _user.UserId }, tx, cancellationToken: ct));
        if (n == 0)
        {
            var status = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT Status FROM discovery.Results WHERE Id = @id", new { id }, tx, cancellationToken: ct))
                         ?? throw new NotFoundException("Discovery result", id);
            throw new BusinessRuleException("invalid_status", $"A {status} result cannot be rejected.");
        }
        await _audit.WriteAsync(conn, tx, "discovery.result.rejected", "DISCOVERY_RESULT", id, null, new { Status = "REJECTED", reason }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("discovery.result_rejected", "DISCOVERY_RESULT", id, new { reason }), ct);
        await tx.CommitAsync(ct);
        return ResultDto.From(await LoadAsync(conn, id, ct, includeRaw: false));
    }

    internal static async Task<ResultRow> LoadAsync(System.Data.IDbConnection conn, long id, CancellationToken ct, bool includeRaw) =>
        await conn.QuerySingleOrDefaultAsync<ResultRow>(new CommandDefinition(
            ResultRow.Select.Replace("{raw}", includeRaw ? "r.RawJson" : "NULL") + " WHERE r.Id = @id", new { id }, cancellationToken: ct))
        ?? throw new NotFoundException("Discovery result", id);
}

/// <summary>
/// Approves a result and creates the lead through <see cref="ILeadIntakeService"/> (SourceChannel/RequestType DISCOVERY,
/// utm_campaign = campaign code). The NEW → APPROVED transition is an atomic claim, so concurrent approvals cannot create two leads;
/// a failed intake leaves the result APPROVED with ImportError and can be retried.
/// </summary>
public sealed class DiscoveryImporter
{
    private readonly IDbConnectionFactory _db;
    private readonly ILeadIntakeService _intake;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ILogger<DiscoveryImporter> _log;

    public DiscoveryImporter(IDbConnectionFactory db, ILeadIntakeService intake, IAuditWriter audit, IEventPublisher events, ILogger<DiscoveryImporter> log)
    {
        _db = db; _intake = intake; _audit = audit; _events = events; _log = log;
    }

    public async Task<ApproveResultResponse> ApproveAndImportAsync(long id, long? ownerUserId, long? reviewerUserId, bool automatic, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var claimed = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Results SET Status = 'APPROVED', ImportError = NULL, ReviewedBy = @reviewer, ReviewedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
WHERE Id = @id AND (Status = 'NEW' OR (Status = 'APPROVED' AND LeadId IS NULL AND ImportError IS NOT NULL))",
            new { id, reviewer = reviewerUserId }, cancellationToken: ct));
        var r = await DiscoveryResultService.LoadAsync(conn, id, ct, includeRaw: false);
        if (claimed == 0)
            throw new BusinessRuleException("invalid_status", r.Status == DiscoveryResultStatuses.Duplicate
                ? $"This company already exists in the CRM ({r.DuplicateReason}). Reject it or open the existing record."
                : $"A {r.Status} result cannot be approved.");

        var cmd = new LeadIntakeCommand
        {
            CompanyName = r.CompanyName,
            Phone = r.Phone,
            Email = r.Email,
            TaxCode = r.TaxCode,
            Industry = r.IndustryGuess,
            Address = r.Address,
            Province = r.Province,
            Website = r.Website,
            ProductLine = r.ProductLine,
            Needs = BuildNeeds(r),
            RequestType = RequestTypes.Discovery,
            SourceChannel = "DISCOVERY",
            LandingPage = r.SourceUrl,
            UtmSource = "discovery",
            UtmMedium = r.SourceCode.ToLowerInvariant(),
            UtmCampaign = r.CampaignCode,
            MarketingConsent = false,
            RegisteredAt = r.CollectedAt,
            ExternalRef = $"discovery-result:{r.Id}",
            OwnerUserId = ownerUserId,
            DefaultOwnerUserId = r.DefaultOwnerUserId,
        };

        LeadIntakeResult lead;
        try
        {
            lead = await _intake.IntakeAsync(cmd, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Lead intake failed for discovery result {Id}", id);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE discovery.Results SET ImportError = @err, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id",
                new { id, err = Truncate(ex.Message, 1000) }, cancellationToken: ct));
            throw new BusinessRuleException("import_failed", $"The lead could not be created: {ex.Message}");
        }

        await using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Results SET Status = 'IMPORTED', LeadId = @leadId, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id;
UPDATE discovery.Campaigns SET TotalImported = TotalImported + 1 WHERE Id = @campaignId;
UPDATE crm.Leads SET DiscoveryCampaignId = @campaignId WHERE Id = @leadId AND DiscoveryCampaignId IS NULL;",
            new { id, leadId = lead.LeadId, campaignId = r.CampaignId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, automatic ? "discovery.result.auto_imported" : "discovery.result.approved", "DISCOVERY_RESULT", id,
            new { r.Status }, new { Status = "IMPORTED", lead.LeadId, lead.LeadCode, lead.IsDuplicate }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage("discovery.result_imported", "DISCOVERY_RESULT", id,
            new { lead.LeadId, lead.LeadCode, r.CampaignId, automatic }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Discovery result {Id} imported as lead {LeadCode} (automatic={Auto})", id, lead.LeadCode, automatic);
        return new ApproveResultResponse(id, DiscoveryResultStatuses.Imported, lead.LeadId, lead.LeadCode, lead.IsDuplicate, lead.Score, lead.Grade);
    }

    private static string BuildNeeds(ResultRow r)
    {
        var parts = new List<string> { $"Doanh nghiệp tìm thấy qua chiến dịch {r.CampaignCode} (nguồn {r.SourceCode})" };
        if (r.IndustryGuess is not null) parts.Add($"Ngành (ước đoán): {r.IndustryGuess}");
        var signals = DiscoveryJson.List(r.WebsiteSignalsJson);
        if (signals.Count > 0) parts.Add("Tín hiệu website: " + string.Join(", ", signals));
        var needs = DiscoveryJson.List(r.MatchedNeedsJson);
        if (needs.Count > 0) parts.Add("Nhu cầu phần mềm thấy trên website: " + string.Join(", ", needs));
        if (r.AiResearchStatus == "DONE" && r.AiResearchJson is not null && DiscoveryAiResearcher.Summary(r.AiResearchJson) is { } ai)
            parts.Add("Nghiên cứu AI: " + ai);
        if (r.WebsiteDescription is not null) parts.Add("Mô tả website: " + r.WebsiteDescription);
        return Truncate(string.Join(". ", parts), 2000)!;
    }

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

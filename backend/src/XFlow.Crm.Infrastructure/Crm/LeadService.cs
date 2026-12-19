using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Crm;

public class LeadListItemDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string? FullName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? CompanyName { get; set; }
    public string? ProductLine { get; set; }
    public string RequestType { get; set; } = "";
    public string SourceChannel { get; set; } = "";
    public string? SourceWebsite { get; set; }
    public string Status { get; set; } = "";
    public int? Score { get; set; }
    public string? Grade { get; set; }
    /// <summary>QUALIFIED / UNQUALIFIED as computed by LeadScorer (null for leads never scored).</summary>
    public string? Qualification { get; set; }
    public string Priority { get; set; } = "";
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public long? CustomerId { get; set; }
    public long? DuplicateOfLeadId { get; set; }
    public DateTime? LastActivityAt { get; set; }
    public DateTime RegisteredAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class LeadDto : LeadListItemDto
{
    public string? NormalizedPhone { get; set; }
    public string? JobTitle { get; set; }
    public string? TaxCode { get; set; }
    public string? Industry { get; set; }
    public string? CompanySize { get; set; }
    public int? EmployeeCount { get; set; }
    public string? Address { get; set; }
    public string? Province { get; set; }
    public string? Website { get; set; }
    public long? ProductId { get; set; }
    public string? ProductName { get; set; }
    public string? Needs { get; set; }
    public string? Message { get; set; }
    public decimal? Budget { get; set; }
    public bool? HasDecisionMaker { get; set; }
    public long? SourceApplicationId { get; set; }
    public string? LandingPage { get; set; }
    public string? Referrer { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmContent { get; set; }
    public string? UtmTerm { get; set; }
    public bool MarketingConsent { get; set; }
    public DateTime? ConsentAt { get; set; }
    public string? ScoreReasonsJson { get; set; }
    public IReadOnlyList<ScoreReason> ScoreReasons { get; set; } = Array.Empty<ScoreReason>();
    public DateTime? ScoredAt { get; set; }
    public DateTime? AssignedAt { get; set; }
    public string? CustomerName { get; set; }
    public long? ContactId { get; set; }
    public string? DuplicateOfLeadCode { get; set; }
    public long? ConvertedOpportunityId { get; set; }
    public DateTime? ConvertedAt { get; set; }
    public string? UnqualifiedReason { get; set; }
    public string? ExternalRef { get; set; }
    // intake enrichment (migration 1020)
    public string? CompanyDomain { get; set; }
    public long? AssignmentRuleId { get; set; }
    public long? MergedIntoLeadId { get; set; }
    public DateTime? MergedAt { get; set; }
    public IReadOnlyList<string> AllowedNextStatuses { get; set; } = Array.Empty<string>();
    public byte[]? RowVersion { get; set; }
}

public sealed record LeadQuery(string? Status, string? Grade, long? OwnerUserId, string? SourceWebsite, string? ProductLine, string? RequestType,
    DateTime? From, DateTime? To, string? Qualification = null);

public sealed record LeadUpdateInput(string? FullName, string? Phone, string? Email, string? JobTitle, string? CompanyName, string? TaxCode,
    string? Industry, string? CompanySize, int? EmployeeCount, string? Address, string? Province, string? Website, string? ProductLine, long? ProductId,
    string? Needs, string? Message, decimal? Budget, bool? HasDecisionMaker, bool MarketingConsent, string? RowVersion);

public sealed record LeadConvertInput(long? CustomerId, bool CreateOpportunity, string? OpportunityName, decimal? EstimatedValue, long? ProductId);

public sealed record LeadConvertResult(long CustomerId, long ContactId, long? OpportunityId, bool CustomerCreated);

public sealed class LeadService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly IClock _clock;
    private readonly CustomerService _customers;
    private readonly ContactService _contacts;
    private readonly OpportunityService _opportunities;
    private readonly IServiceProvider _services;
    private readonly ILogger<LeadService> _log;

    public LeadService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, IClock clock, CustomerService customers,
        ContactService contacts, OpportunityService opportunities, IServiceProvider services, ILogger<LeadService> log)
    {
        _db = db; _user = user; _audit = audit; _events = events; _clock = clock; _customers = customers; _contacts = contacts;
        _opportunities = opportunities; _services = services; _log = log;
    }

    private const string ListSelect = @"
SELECT l.Id, l.Code, l.FullName, l.Phone, l.Email, l.CompanyName, l.ProductLine, l.RequestType, l.SourceChannel, l.SourceWebsite, l.Status, l.Score,
       l.Grade, l.Qualification, l.Priority, l.OwnerUserId, u.FullName AS OwnerName, l.CustomerId, l.DuplicateOfLeadId, l.LastActivityAt, l.RegisteredAt, l.CreatedAt
FROM crm.Leads l LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId";

    private const string DetailSelect = @"
SELECT l.*, u.FullName AS OwnerName, p.Name AS ProductName, cu.Name AS CustomerName, d.Code AS DuplicateOfLeadCode
FROM crm.Leads l
LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId
LEFT JOIN crm.Products p ON p.Id = l.ProductId
LEFT JOIN crm.Customers cu ON cu.Id = l.CustomerId
LEFT JOIN crm.Leads d ON d.Id = l.DuplicateOfLeadId";

    public async Task<PagedResult<LeadListItemDto>> ListAsync(LeadQuery q, PageRequest page, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        var where = new List<string> { "l.IsDeleted = 0", scope };
        void Eq(string col, string name, object? value) { if (value is null) return; where.Add($"{col} = @{name}"); p.Add(name, value); }
        Eq("l.Status", "status", CrmSql.Upper(q.Status));
        Eq("l.Grade", "grade", CrmSql.Upper(q.Grade));
        var qualification = CrmSql.Upper(q.Qualification);
        if (qualification is not null && !LeadQualifications.All.Contains(qualification))
            throw ValidationException.For("qualification", $"qualification must be one of {string.Join(", ", LeadQualifications.All)}.");
        Eq("l.Qualification", "qualification", qualification);
        Eq("l.OwnerUserId", "owner", q.OwnerUserId);
        Eq("l.SourceWebsite", "sourceWebsite", q.SourceWebsite is null ? null : ContactNormalizer.ExtractDomain(q.SourceWebsite) ?? q.SourceWebsite.Trim().ToLowerInvariant());
        Eq("l.ProductLine", "productLine", CrmSql.Upper(q.ProductLine));
        Eq("l.RequestType", "requestType", CrmSql.Upper(q.RequestType));
        if (q.From is not null) { where.Add("l.CreatedAt >= @from"); p.Add("from", q.From); }
        if (q.To is not null) { where.Add("l.CreatedAt < @to"); p.Add("to", q.To.Value.TimeOfDay == TimeSpan.Zero ? q.To.Value.AddDays(1) : q.To.Value); }
        if (CrmSql.LikePattern(page.Search) is { } like)
        {
            where.Add(@"(l.Code LIKE @like ESCAPE '\' OR l.FullName LIKE @like ESCAPE '\' OR l.Email LIKE @like ESCAPE '\' OR l.Phone LIKE @like ESCAPE '\'
 OR l.CompanyName LIKE @like ESCAPE '\' OR l.TaxCode LIKE @like ESCAPE '\' OR l.NormalizedPhone = @phone)");
            p.Add("like", like); p.Add("phone", ContactNormalizer.NormalizePhone(page.Search));
        }
        var order = CrmSql.OrderBy(page.SortBy, page.SortDesc, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["createdAt"] = "l.CreatedAt", ["score"] = "l.Score", ["fullName"] = "l.FullName", ["status"] = "l.Status", ["code"] = "l.Code",
            ["lastActivityAt"] = "l.LastActivityAt", ["companyName"] = "l.CompanyName", ["registeredAt"] = "l.RegisteredAt",
            ["priority"] = "CASE l.Priority WHEN 'HIGH' THEN 3 WHEN 'MEDIUM' THEN 2 ELSE 1 END"
        }, "l.CreatedAt");
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM crm.Leads l WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<LeadListItemDto>(new CommandDefinition($"{ListSelect} WHERE {w} ORDER BY {order}, l.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<LeadListItemDto>(items, total, page.SafePage, page.SafePageSize);
    }

    private async Task<LeadDto> GetScopedAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        p.Add("id", id);
        var lead = await conn.QuerySingleOrDefaultAsync<LeadDto>(new CommandDefinition($"{DetailSelect} WHERE l.Id = @id AND l.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct))
                   ?? throw new NotFoundException("Lead", id);
        lead.ScoreReasons = ParseReasons(lead.ScoreReasonsJson);
        lead.AllowedNextStatuses = LeadStatusRules.NextStatuses(lead.Status);
        return lead;
    }

    public async Task<LeadDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    internal static IReadOnlyList<ScoreReason> ParseReasons(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<ScoreReason>();
        try { return JsonSerializer.Deserialize<List<ScoreReason>>(json, JsonDefaults.Options) ?? new List<ScoreReason>(); }
        catch (JsonException) { return Array.Empty<ScoreReason>(); }
    }

    public async Task<LeadDto> UpdateAsync(long id, LeadUpdateInput input, CancellationToken ct)
    {
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        if (old.Status == LeadStatuses.Converted) throw new BusinessRuleException("lead_converted", "A converted lead can no longer be edited.");

        var n = LeadIntakeService.Normalize(new LeadIntakeCommand
        {
            FullName = input.FullName, Phone = input.Phone, Email = input.Email, JobTitle = input.JobTitle, CompanyName = input.CompanyName,
            TaxCode = input.TaxCode, Industry = input.Industry, CompanySize = input.CompanySize, EmployeeCount = input.EmployeeCount, Address = input.Address,
            Province = input.Province, Website = input.Website, Budget = input.Budget, RequestType = old.RequestType, SourceChannel = old.SourceChannel,
            SourceWebsite = old.SourceWebsite
        });
        var productLine = CrmSql.Upper(input.ProductLine);
        if (productLine is not null && !ProductLines.All.Contains(productLine)) throw ValidationException.For("productLine", "Unknown product line.");
        var productId = input.ProductId;
        if (productId is not null)
        {
            var line = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT ProductLine FROM crm.Products WHERE Id=@productId AND IsDeleted=0",
                new { productId }, tx, cancellationToken: ct)) ?? throw ValidationException.For("productId", "Unknown product.");
            productLine ??= line;
        }

        var interactions = await CountPriorRegistrationsAsync(conn, tx, id, n.NormalizedPhone, n.NormalizedEmail, n.TaxCode, ct);
        var scoring = _services.GetService<ILeadScoringConfigProvider>() is { } scoringProvider ? await scoringProvider.GetAsync(ct) : null;
        var score = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = productLine, Industry = n.Industry, CompanySize = n.CompanySize, EmployeeCount = n.EmployeeCount, RequestType = old.RequestType,
            CompanyName = n.CompanyName, TaxCode = n.TaxCode, Email = n.NormalizedEmail, Phone = n.NormalizedPhone ?? n.Phone, Website = n.Website,
            Needs = input.Needs, Message = input.Message, Budget = input.Budget, HasDecisionMaker = input.HasDecisionMaker, JobTitle = n.JobTitle,
            InteractionCount = interactions, MarketingConsent = input.MarketingConsent, Engagement = await LeadEngagement.LoadAsync(conn, tx, id, ct)
        }, scoring);
        var now = _clock.UtcNow;
        var rows = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET FullName=@FullName, Phone=@Phone, NormalizedPhone=@NormalizedPhone, Email=@Email, NormalizedEmail=@NormalizedEmail,
  JobTitle=@JobTitle, CompanyName=@CompanyName, NormalizedCompanyName=@NormalizedCompanyName, TaxCode=@TaxCode, Industry=@Industry,
  CompanySize=@CompanySize, EmployeeCount=@EmployeeCount, Address=@Address, Province=@Province, Website=@Website, ProductLine=@productLine,
  ProductId=@productId, Needs=@Needs, Message=@Message, Budget=@Budget, HasDecisionMaker=@HasDecisionMaker, MarketingConsent=@MarketingConsent,
  ConsentAt = CASE WHEN @MarketingConsent = 1 AND MarketingConsent = 0 THEN @now WHEN @MarketingConsent = 0 THEN NULL ELSE ConsentAt END,
  Score=@Score, Grade=@Grade, Qualification=@Qualification, ScoreReasonsJson=@reasons, ScoredAt=@now, Priority=@Priority, UpdatedAt=@now, UpdatedBy=@me,
  CompanyDomain=@companyDomain
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new
            {
                id, rv, n.FullName, n.Phone, n.NormalizedPhone, Email = n.NormalizedEmail, n.NormalizedEmail, n.JobTitle, n.CompanyName, n.NormalizedCompanyName,
                n.TaxCode, n.Industry, n.CompanySize, n.EmployeeCount, n.Address, n.Province, n.Website, productLine, productId,
                Needs = CrmSql.Trim(input.Needs, 2000), Message = CrmSql.Trim(input.Message, 4000), input.Budget, input.HasDecisionMaker, input.MarketingConsent,
                score.Score, score.Grade, score.Qualification, reasons = JsonDefaults.Serialize(score.Reasons), score.Priority, now, me = _user.UserId,
                companyDomain = LeadEnrichment.CompanyDomain(n.EmailDomain, n.WebsiteDomain)
            }, tx, cancellationToken: ct));
        if (rows == 0) throw new ConflictException("The lead was modified by someone else. Reload and try again.");
        await _audit.WriteAsync(conn, tx, "lead.updated", "LEAD", id, Strip(old), new { input = input with { RowVersion = null }, score.Score, score.Grade, score.Qualification }, ct);
        await tx.CommitAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    private static object Strip(LeadDto l) => new
    {
        l.FullName, l.Phone, l.Email, l.JobTitle, l.CompanyName, l.TaxCode, l.Industry, l.CompanySize, l.EmployeeCount, l.Province, l.Website,
        l.ProductLine, l.ProductId, l.Needs, l.Budget, l.Status, l.Score, l.Grade, l.Qualification, l.Priority, l.OwnerUserId
    };

    /// <summary>Number of other (earlier) registrations of the same person / company, used as engagement in scoring.</summary>
    private static Task<int> CountPriorRegistrationsAsync(IDbConnection conn, IDbTransaction tx, long id, string? phone, string? email, string? tax, CancellationToken ct) =>
        phone is null && email is null && tax is null
            ? Task.FromResult(0)
            : conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM crm.Leads WHERE IsDeleted = 0 AND Id < @id
  AND ((@phone IS NOT NULL AND NormalizedPhone = @phone) OR (@email IS NOT NULL AND NormalizedEmail = @email) OR (@tax IS NOT NULL AND TaxCode = @tax))",
                new { id, phone, email, tax }, tx, cancellationToken: ct));

    public async Task<LeadDto> RescoreAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var l = await GetScopedAsync(conn, tx, id, ct);
        var interactions = await CountPriorRegistrationsAsync(conn, tx, id, l.NormalizedPhone, l.Email, l.TaxCode, ct);
        var scoring = _services.GetService<ILeadScoringConfigProvider>() is { } scoringProvider ? await scoringProvider.GetAsync(ct) : null;
        var score = LeadScorer.Score(new LeadScoringInput
        {
            ProductLine = l.ProductLine, Industry = l.Industry, CompanySize = l.CompanySize, EmployeeCount = l.EmployeeCount, RequestType = l.RequestType,
            CompanyName = l.CompanyName, TaxCode = l.TaxCode, Email = l.Email, Phone = l.NormalizedPhone ?? l.Phone, Website = l.Website, Needs = l.Needs,
            Message = l.Message, Budget = l.Budget, HasDecisionMaker = l.HasDecisionMaker, JobTitle = l.JobTitle, InteractionCount = interactions,
            MarketingConsent = l.MarketingConsent, Engagement = await LeadEngagement.LoadAsync(conn, tx, id, ct)
        }, scoring);
        var now = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET Score=@Score, Grade=@Grade, Qualification=@Qualification, ScoreReasonsJson=@reasons, ScoredAt=@now, Priority=@Priority,
  UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, score.Score, score.Grade, score.Qualification, reasons = JsonDefaults.Serialize(score.Reasons), score.Priority, now, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "lead.rescored", "LEAD", id, new { l.Score, l.Grade, l.Qualification, l.Priority }, new { score.Score, score.Grade, score.Qualification, score.Priority }, ct);
        await tx.CommitAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        if (old.Status == LeadStatuses.Converted) throw new BusinessRuleException("lead_converted", "A converted lead cannot be deleted.");
        var now = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET IsDeleted=1, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id;
UPDATE crm.Tasks SET Status='CANCELLED', UpdatedAt=@now, UpdatedBy=@me WHERE EntityType='LEAD' AND EntityId=@id AND Status IN ('OPEN','IN_PROGRESS');",
            new { id, now, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "lead.deleted", "LEAD", id, Strip(old), null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<LeadDto> AssignAsync(long id, long ownerUserId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        if (old.Status == LeadStatuses.Converted) throw new BusinessRuleException("lead_converted", "A converted lead cannot be reassigned.");
        await TaskService.EnsureActiveUserAsync(conn, tx, ownerUserId, ct);
        if (old.OwnerUserId == ownerUserId) { await tx.CommitAsync(ct); return old; }
        var now = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET OwnerUserId=@ownerUserId, AssignedAt=@now, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id;
UPDATE crm.Tasks SET AssigneeUserId=@ownerUserId, UpdatedAt=@now, UpdatedBy=@me
WHERE EntityType='LEAD' AND EntityId=@id AND Status IN ('OPEN','IN_PROGRESS') AND IsDeleted=0;
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, ActivityAt, UserId, CreatedBy)
SELECT 'LEAD', @id, @customerId, 'SYSTEM', N'Phân công cho ' + FullName, @now, @me, @me FROM sec.Users WHERE Id=@ownerUserId;",
            new { id, ownerUserId, now, me = _user.UserId, customerId = old.CustomerId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "lead.assigned", "LEAD", id, new { old.OwnerUserId }, new { OwnerUserId = ownerUserId }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.LeadAssigned, "LEAD", id, new
        {
            id, code = old.Code, fullName = old.FullName, productLine = old.ProductLine, previousOwnerUserId = old.OwnerUserId, ownerUserId,
            priority = old.Priority, score = old.Score, grade = old.Grade
        }), ct);
        if (_services.GetService<INotificationWriter>() is { } notifier)
            await notifier.NotifyAsync(conn, tx, ownerUserId, "LEAD_ASSIGNED", $"Bạn được giao lead {old.Code}: {old.FullName}",
                $"{ProductLines.DisplayName(old.ProductLine)} · điểm {old.Score} ({old.Grade}), ưu tiên {old.Priority}.", $"/leads/{id}", "LEAD", id, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Lead {LeadId} reassigned from {From} to {To} by {UserId}", id, old.OwnerUserId, ownerUserId, _user.UserId);
        return await GetUnscopedAsync(conn, id, ct);
    }

    private static async Task<LeadDto> GetUnscopedAsync(IDbConnection conn, long id, CancellationToken ct)
    {
        var l = await conn.QuerySingleAsync<LeadDto>(new CommandDefinition($"{DetailSelect} WHERE l.Id=@id", new { id }, cancellationToken: ct));
        l.ScoreReasons = ParseReasons(l.ScoreReasonsJson);
        l.AllowedNextStatuses = LeadStatusRules.NextStatuses(l.Status);
        return l;
    }

    public async Task<LeadDto> ChangeStatusAsync(long id, string status, string? reason, CancellationToken ct)
    {
        var to = CrmSql.Upper(status) ?? "";
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await GetScopedAsync(conn, tx, id, ct);
        LeadStatusRules.EnsureTransition(old.Status, to, reason);
        var now = _clock.UtcNow;
        var cleanReason = CrmSql.Trim(reason, 500);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET Status=@to,
  UnqualifiedReason = CASE WHEN @to='UNQUALIFIED' THEN @reason ELSE NULL END,
  DuplicateOfLeadId = CASE WHEN @to='NEW' THEN NULL ELSE DuplicateOfLeadId END,
  LastActivityAt=@now, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id;
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt, UserId, CreatedBy)
VALUES ('LEAD', @id, @customerId, 'SYSTEM', @subject, @reason, @now, @me, @me);",
            new { id, to, reason = cleanReason, now, me = _user.UserId, customerId = old.CustomerId, subject = $"Trạng thái: {old.Status} → {to}" }, tx, cancellationToken: ct));
        if (to == LeadStatuses.Unqualified)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE crm.Tasks SET Status='CANCELLED', UpdatedAt=@now, UpdatedBy=@me WHERE EntityType='LEAD' AND EntityId=@id AND Status IN ('OPEN','IN_PROGRESS')",
                new { id, now, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "lead.status_changed", "LEAD", id, new { old.Status }, new { Status = to, Reason = cleanReason }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.LeadStatusChanged, "LEAD", id, new
        {
            id, code = old.Code, fullName = old.FullName, email = old.Email, productLine = old.ProductLine, fromStatus = old.Status, toStatus = to,
            reason = cleanReason, ownerUserId = old.OwnerUserId
        }), ct);
        await tx.CommitAsync(ct);
        return await GetScopedAsync(conn, null, id, ct);
    }

    /// <summary>Other leads with the same phone / email / tax code (any time), plus the lead it duplicates and leads duplicating it.</summary>
    public async Task<IReadOnlyList<LeadListItemDto>> DuplicatesAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var l = await GetScopedAsync(conn, null, id, ct);
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        p.Add("id", id); p.Add("phone", l.NormalizedPhone); p.Add("email", l.Email); p.Add("tax", l.TaxCode); p.Add("dupOf", l.DuplicateOfLeadId);
        return (await conn.QueryAsync<LeadListItemDto>(new CommandDefinition($@"{ListSelect}
WHERE l.IsDeleted = 0 AND l.Id <> @id AND {scope}
  AND ((@phone IS NOT NULL AND l.NormalizedPhone = @phone) OR (@email IS NOT NULL AND l.NormalizedEmail = @email)
    OR (@tax IS NOT NULL AND l.TaxCode = @tax) OR l.Id = @dupOf OR l.DuplicateOfLeadId = @id)
ORDER BY l.CreatedAt", p, cancellationToken: ct))).ToList();
    }

    /// <summary>
    /// Converts a lead: attaches to the given / matching customer or creates one, finds or creates the contact,
    /// optionally creates an opportunity, marks the lead CONVERTED and publishes lead.converted (+ customer/opportunity.created).
    /// </summary>
    public async Task<LeadConvertResult> ConvertAsync(long id, LeadConvertInput input, CancellationToken ct)
    {
        if (input.EstimatedValue is < 0) throw ValidationException.For("estimatedValue", "Estimated value cannot be negative.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await CrmSql.AcquireAppLockAsync(conn, tx, "crm:customer-create", ct: ct);
        var lead = await GetScopedAsync(conn, tx, id, ct);
        if (lead.Status is LeadStatuses.Converted or LeadStatuses.Duplicate or LeadStatuses.Unqualified)
            throw new BusinessRuleException("lead_not_convertible", $"A lead in status {lead.Status} cannot be converted.");
        var owner = lead.OwnerUserId ?? _user.UserId;

        // ---- customer ----
        long customerId;
        var customerCreated = false;
        if (input.CustomerId is not null)
            customerId = (await _customers.GetScopedAsync(conn, tx, input.CustomerId.Value, ct)).Id;
        else
        {
            var emailDomain = lead.Email?.Split('@').LastOrDefault();
            var match = lead.CustomerId ?? (await CustomerMatcher.FindAsync(conn, tx, lead.TaxCode, lead.NormalizedPhone, lead.Email, emailDomain,
                ContactNormalizer.ExtractDomain(lead.Website), ct)).CustomerId;
            if (match is null)
            {
                var v = CustomerService.Validate(new CustomerInput(lead.CompanyName ?? lead.FullName ?? lead.Code, lead.TaxCode, lead.Industry, lead.CompanySize,
                    lead.EmployeeCount, lead.Website, ContactNormalizer.NormalizePhone(lead.Phone) is null ? null : lead.Phone, lead.Email, lead.Address,
                    lead.Province, "VN", null, "PROSPECT", owner, null, null));
                if (lead.CompanyName is not null)
                {
                    var dup = await CustomerService.FindDuplicateAsync(conn, tx, v.TaxCode, v.NormalizedName, v.Province, v.WebsiteDomain, null, ct);
                    match = dup?.Id;
                }
                if (match is null)
                {
                    customerId = await _customers.InsertAsync(conn, tx, v, ct);
                    customerCreated = true;
                }
                else customerId = match.Value;
            }
            else customerId = match.Value;
        }

        // ---- contact ----
        var contactId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
SELECT TOP 1 Id FROM crm.Contacts WHERE CustomerId=@customerId AND IsDeleted=0
  AND ((@email IS NOT NULL AND NormalizedEmail=@email) OR (@phone IS NOT NULL AND NormalizedPhone=@phone))
ORDER BY CASE WHEN NormalizedEmail=@email THEN 0 ELSE 1 END, Id",
            new { customerId, email = lead.Email, phone = lead.NormalizedPhone }, tx, cancellationToken: ct));
        if (contactId is null)
        {
            var hasDecisionTitle = lead.HasDecisionMaker == true;
            contactId = await _contacts.InsertAsync(conn, tx, customerId, ContactService.Validate(new ContactInput(customerId,
                lead.FullName ?? lead.CompanyName ?? lead.Code, lead.JobTitle, hasDecisionTitle ? "DECISION_MAKER" : "OTHER",
                ContactNormalizer.NormalizePhone(lead.Phone) is null ? null : lead.Phone, lead.Email, false, lead.MarketingConsent,
                lead.MarketingConsent ? $"Lead {lead.Code} ({lead.SourceWebsite ?? lead.SourceChannel})" : null, null, null)), ct);
        }

        // ---- opportunity ----
        long? opportunityId = null;
        if (input.CreateOpportunity)
        {
            var productId = input.ProductId ?? lead.ProductId;
            if (productId is not null)
            {
                var exists = await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM crm.Products WHERE Id=@productId AND IsDeleted=0",
                    new { productId }, tx, cancellationToken: ct));
                if (exists == 0) throw ValidationException.For("productId", "Unknown product.");
            }
            var customerName = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Name FROM crm.Customers WHERE Id=@customerId", new { customerId }, tx, cancellationToken: ct));
            var name = CrmSql.Trim(input.OpportunityName, 300) ?? $"{ProductLines.DisplayName(lead.ProductLine)} - {customerName}";
            opportunityId = await _opportunities.InsertAsync(conn, tx, new OpportunityService.NewOpportunity(name, customerId, contactId, id, productId,
                OpportunityStages.New, input.EstimatedValue ?? lead.Budget ?? 0, "VND", null, null, owner, lead.Needs ?? lead.Message, null), ct);
        }

        var now = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET Status='CONVERTED', CustomerId=@customerId, ContactId=@contactId, ConvertedOpportunityId=@opportunityId, ConvertedAt=@now,
  LastActivityAt=@now, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id;
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, ActivityAt, UserId, CreatedBy)
VALUES ('LEAD', @id, @customerId, 'SYSTEM', @subject, @now, @me, @me);
UPDATE crm.Tasks SET Status='DONE', CompletedAt=@now, UpdatedAt=@now, UpdatedBy=@me
WHERE EntityType='LEAD' AND EntityId=@id AND SourceKey = @sourceKey AND Status IN ('OPEN','IN_PROGRESS');",
            new
            {
                id, customerId, contactId, opportunityId, now, me = _user.UserId, sourceKey = $"lead-intake:{id}",
                subject = $"Chuyển đổi lead thành khách hàng" + (opportunityId is null ? "" : " và cơ hội")
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "lead.converted", "LEAD", id, new { lead.Status }, new { customerId, contactId, opportunityId, customerCreated }, ct);
        await _events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.LeadConverted, "LEAD", id, new
        {
            id, code = lead.Code, fullName = lead.FullName, email = lead.Email, productLine = lead.ProductLine, customerId, contactId, opportunityId,
            customerCreated, ownerUserId = owner
        }), ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Lead {LeadId} converted: customer {CustomerId} (new={Created}) opportunity {OpportunityId}", id, customerId, customerCreated, opportunityId);
        return new LeadConvertResult(customerId, contactId.Value, opportunityId, customerCreated);
    }
}

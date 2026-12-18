using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Marketing;

namespace XFlow.Crm.Infrastructure.Crm;

public sealed class EnrichmentLogDto
{
    public long Id { get; set; }
    public string Step { get; set; } = "";
    public string? Field { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Detail { get; set; }
    public string? RefEntityType { get; set; }
    public long? RefEntityId { get; set; }
    public string? RefLabel { get; set; }
    public DateTime CreatedAt { get; set; }
    public long? CreatedBy { get; set; }
}

/// <summary>Writes the enrichment log of a lead (crm.LeadEnrichmentLogs) from inside the intake / merge transaction.</summary>
internal static class LeadEnrichmentLog
{
    internal sealed record Entry(string Step, string? Field, string? OldValue, string? NewValue, string? Detail, string? RefEntityType = null, long? RefEntityId = null);

    private static string? Clip(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;

    public static Task WriteAsync(IDbConnection c, IDbTransaction tx, long leadId, IEnumerable<Entry> entries, long? userId, CancellationToken ct) =>
        c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.LeadEnrichmentLogs (LeadId, Step, Field, OldValue, NewValue, Detail, RefEntityType, RefEntityId, CreatedBy)
VALUES (@leadId, @Step, @Field, @OldValue, @NewValue, @Detail, @RefEntityType, @RefEntityId, @userId)",
            entries.Select(e => new
            {
                leadId, e.Step, e.Field, OldValue = Clip(e.OldValue, 500), NewValue = Clip(e.NewValue, 500), Detail = Clip(e.Detail, 1000),
                e.RefEntityType, e.RefEntityId, userId
            }), tx, cancellationToken: ct));

    /// <summary>
    /// Records the enrichment of a new lead: normalisation, company domain (free-mail ignored), customer / contact / duplicate matches,
    /// similar leads to review for a merge, and how the owner was chosen. Stores CompanyDomain and AssignmentRuleId on the lead.
    /// </summary>
    public static async Task RecordIntakeAsync(IDbConnection c, IDbTransaction tx, long leadId, LeadIntakeCommand cmd, NormalizedLead n, long? duplicateOfId,
        long? customerId, long? contactId, AssignmentDecision assignment, long? userId, CancellationToken ct)
    {
        var companyDomain = LeadEnrichment.CompanyDomain(n.EmailDomain, n.WebsiteDomain);
        await c.ExecuteAsync(new CommandDefinition("UPDATE crm.Leads SET CompanyDomain=@companyDomain, AssignmentRuleId=@ruleId WHERE Id=@leadId",
            new { companyDomain, ruleId = assignment.RuleId, leadId }, tx, cancellationToken: ct));

        var entries = LeadEnrichment.Describe(CrmSql.Trim(cmd.Phone, 30), n.NormalizedPhone, CrmSql.Trim(cmd.Email, 256), n.NormalizedEmail, n.CompanyName,
                n.NormalizedCompanyName, n.EmailDomain, n.WebsiteDomain)
            .Select(e => new Entry(e.Step, e.Field, e.OldValue, e.NewValue, e.Detail)).ToList();

        if (duplicateOfId is not null)
        {
            var code = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM crm.Leads WHERE Id=@duplicateOfId", new { duplicateOfId }, tx, cancellationToken: ct));
            entries.Add(new(EnrichmentSteps.MatchLead, null, null, code, "Same phone, e-mail or tax code as an existing lead registered recently: marked DUPLICATE.", "LEAD", duplicateOfId));
        }
        if (customerId is not null)
        {
            var name = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Name FROM crm.Customers WHERE Id=@customerId", new { customerId }, tx, cancellationToken: ct));
            entries.Add(new(EnrichmentSteps.MatchCustomer, null, null, name, "Linked to an existing customer (tax code, contact or company domain).", "CUSTOMER", customerId));
        }
        if (contactId is not null)
        {
            var name = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT FullName FROM crm.Contacts WHERE Id=@contactId", new { contactId }, tx, cancellationToken: ct));
            entries.Add(new(EnrichmentSteps.MatchContact, null, null, name, "Same phone or e-mail as an existing contact.", "CONTACT", contactId));
        }
        if (companyDomain is not null || n.NormalizedCompanyName is not null)
        {
            var similar = (await c.QueryAsync<string>(new CommandDefinition(@"
SELECT TOP 5 Code FROM crm.Leads
WHERE Id <> @leadId AND IsDeleted = 0 AND MergedIntoLeadId IS NULL AND (@dup IS NULL OR Id <> @dup) AND Status <> 'DUPLICATE'
  AND ((@domain IS NOT NULL AND CompanyDomain = @domain) OR (@company IS NOT NULL AND NormalizedCompanyName = @company))
ORDER BY Id DESC", new { leadId, dup = duplicateOfId, domain = companyDomain, company = n.NormalizedCompanyName }, tx, cancellationToken: ct))).ToList();
            if (similar.Count > 0)
                entries.Add(new(EnrichmentSteps.SimilarLeads, null, null, string.Join(", ", similar), "Same company (domain or name): review the merge suggestions."));
        }
        string? ownerName = null;
        if (assignment.OwnerUserId is { } owner)
            ownerName = await c.ExecuteScalarAsync<string>(new CommandDefinition("SELECT FullName FROM sec.Users WHERE Id=@owner", new { owner }, tx, cancellationToken: ct));
        entries.Add(new(EnrichmentSteps.Assignment, "owner", assignment.Method, ownerName, assignment.Detail,
            assignment.RuleId is not null ? "RULE" : assignment.OwnerUserId is not null ? "USER" : null, assignment.RuleId ?? assignment.OwnerUserId));
        await WriteAsync(c, tx, leadId, entries, userId, ct);
    }
}

public sealed class MergeCandidateDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string? FullName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? CompanyName { get; set; }
    public string? TaxCode { get; set; }
    public string? Status { get; set; }
    public int? Score { get; set; }
    public string? Grade { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public DateTime CreatedAt { get; set; }
    public IReadOnlyList<string> Reasons { get; set; } = Array.Empty<string>();
    public int Confidence { get; set; }
    public bool Mergeable { get; set; }
    /// <summary>Values of the mergeable fields (camelCase field name → value) for the side-by-side comparison.</summary>
    public IReadOnlyDictionary<string, object?> Fields { get; set; } = new Dictionary<string, object?>();
}

public sealed class LeadMergeInput
{
    public long SourceLeadId { get; set; }
    /// <summary>Fields whose value is taken from the source lead even when the target has one (others are only filled when empty).</summary>
    public List<string>? TakeFromSource { get; set; }
}

public sealed record LeadMergeResult(long TargetLeadId, long SourceLeadId, int ActivitiesMoved, int TasksMoved, int FilesMoved, int OpportunitiesMoved,
    IReadOnlyList<string> FieldsUpdated);

/// <summary>Enrichment log, duplicate / merge suggestions and the merge action of leads.</summary>
public sealed class LeadMergeService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<LeadMergeService> _log;

    public LeadMergeService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<LeadMergeService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    /// <summary>Mergeable lead fields: API name → column. Normalised companion columns follow their field.</summary>
    internal static readonly (string Field, string Column, string[] Companions)[] MergeFields =
    {
        ("fullName", "FullName", Array.Empty<string>()), ("phone", "Phone", new[] { "NormalizedPhone" }), ("email", "Email", new[] { "NormalizedEmail" }),
        ("jobTitle", "JobTitle", Array.Empty<string>()), ("companyName", "CompanyName", new[] { "NormalizedCompanyName" }), ("taxCode", "TaxCode", Array.Empty<string>()),
        ("industry", "Industry", Array.Empty<string>()), ("companySize", "CompanySize", Array.Empty<string>()), ("employeeCount", "EmployeeCount", Array.Empty<string>()),
        ("address", "Address", Array.Empty<string>()), ("province", "Province", Array.Empty<string>()), ("website", "Website", Array.Empty<string>()),
        ("companyDomain", "CompanyDomain", Array.Empty<string>()), ("productLine", "ProductLine", new[] { "ProductId" }), ("needs", "Needs", Array.Empty<string>()),
        ("message", "Message", Array.Empty<string>()), ("budget", "Budget", Array.Empty<string>()), ("customerId", "CustomerId", new[] { "ContactId" }),
    };

    private async Task<IDictionary<string, object?>> LoadScopedAsync(IDbConnection c, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        p.Add("id", id);
        var row = await c.QuerySingleOrDefaultAsync(new CommandDefinition(
            $"SELECT l.*, u.FullName AS OwnerName FROM crm.Leads l LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId WHERE l.Id=@id AND l.IsDeleted=0 AND {scope}",
            p, tx, cancellationToken: ct));
        return row is null ? throw new NotFoundException("Lead", id) : (IDictionary<string, object?>)row;
    }

    private static string? S(IDictionary<string, object?> r, string col) => r.TryGetValue(col, out var v) ? v as string : null;

    private static DuplicateFacts Facts(IDictionary<string, object?> r) =>
        new(S(r, "NormalizedPhone"), S(r, "NormalizedEmail"), S(r, "TaxCode"), S(r, "CompanyDomain"), S(r, "NormalizedCompanyName"));

    public async Task<IReadOnlyList<EnrichmentLogDto>> EnrichmentAsync(long leadId, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await LoadScopedAsync(c, null, leadId, ct);
        return (await c.QueryAsync<EnrichmentLogDto>(new CommandDefinition(@"
SELECT g.*, CASE g.RefEntityType WHEN 'LEAD' THEN rl.Code WHEN 'CUSTOMER' THEN cu.Name WHEN 'CONTACT' THEN ct.FullName WHEN 'USER' THEN u.FullName
       WHEN 'RULE' THEN r.Name END AS RefLabel
FROM crm.LeadEnrichmentLogs g
LEFT JOIN crm.Leads rl ON g.RefEntityType='LEAD' AND rl.Id = g.RefEntityId
LEFT JOIN crm.Customers cu ON g.RefEntityType='CUSTOMER' AND cu.Id = g.RefEntityId
LEFT JOIN crm.Contacts ct ON g.RefEntityType='CONTACT' AND ct.Id = g.RefEntityId
LEFT JOIN sec.Users u ON g.RefEntityType='USER' AND u.Id = g.RefEntityId
LEFT JOIN crm.LeadAssignmentRules r ON g.RefEntityType='RULE' AND r.Id = g.RefEntityId
WHERE g.LeadId=@leadId ORDER BY g.Id", new { leadId }, cancellationToken: ct))).ToList();
    }

    /// <summary>
    /// Other leads (in the caller's data scope) that look like the same person or company: same phone, e-mail, tax code, company domain
    /// or normalised company name. Sorted by confidence; already merged leads are excluded.
    /// </summary>
    public async Task<IReadOnlyList<MergeCandidateDto>> CandidatesAsync(long leadId, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var lead = await LoadScopedAsync(c, null, leadId, ct);
        var f = Facts(lead);
        if (f.NormalizedPhone is null && f.NormalizedEmail is null && f.TaxCode is null && f.CompanyDomain is null && f.NormalizedCompanyName is null)
            return Array.Empty<MergeCandidateDto>();
        var (scope, p) = DataScopeFilter.For(_user, "l.OwnerUserId");
        p.Add("id", leadId); p.Add("phone", f.NormalizedPhone); p.Add("email", f.NormalizedEmail); p.Add("tax", f.TaxCode);
        p.Add("domain", f.CompanyDomain); p.Add("company", f.NormalizedCompanyName);
        var rows = (await c.QueryAsync(new CommandDefinition($@"
SELECT TOP 50 l.*, u.FullName AS OwnerName FROM crm.Leads l LEFT JOIN sec.Users u ON u.Id = l.OwnerUserId
WHERE l.Id <> @id AND l.IsDeleted = 0 AND l.MergedIntoLeadId IS NULL AND {scope}
  AND ((@phone IS NOT NULL AND l.NormalizedPhone = @phone) OR (@email IS NOT NULL AND l.NormalizedEmail = @email) OR (@tax IS NOT NULL AND l.TaxCode = @tax)
    OR (@domain IS NOT NULL AND l.CompanyDomain = @domain) OR (@company IS NOT NULL AND l.NormalizedCompanyName = @company))
ORDER BY l.CreatedAt DESC", p, cancellationToken: ct))).Cast<IDictionary<string, object?>>().ToList();
        var targetMerged = lead["MergedIntoLeadId"] is not null;
        return rows.Select(r =>
        {
            var (reasons, confidence) = DuplicateMatcher.Compare(f, Facts(r));
            return new MergeCandidateDto
            {
                Id = (long)r["Id"]!, Code = (string)r["Code"]!, FullName = S(r, "FullName"), Phone = S(r, "Phone"), Email = S(r, "Email"),
                CompanyName = S(r, "CompanyName"), TaxCode = S(r, "TaxCode"), Status = S(r, "Status"), Score = r["Score"] as int?, Grade = S(r, "Grade"),
                OwnerUserId = r["OwnerUserId"] as long?, OwnerName = S(r, "OwnerName"), CreatedAt = (DateTime)r["CreatedAt"]!,
                Reasons = reasons, Confidence = confidence, Mergeable = !targetMerged && S(r, "Status") != LeadStatuses.Converted,
                Fields = MergeFields.ToDictionary(m => m.Field, m => r[m.Column])
            };
        }).OrderByDescending(x => x.Confidence).ThenByDescending(x => x.CreatedAt).ToList();
    }

    /// <summary>
    /// Merges <paramref name="input"/>.SourceLeadId into <paramref name="targetId"/>: empty target fields are filled from the source (and the listed
    /// fields overwritten), marketing consent is kept when either lead gave it, the source's activities / notes, tasks, files, tags and
    /// opportunities move to the target, leads that duplicated the source now point to the target, the source's open intake call task is
    /// cancelled and its nurture enrollments exit (MERGED). The source stays as a DUPLICATE lead with MergedIntoLeadId for traceability.
    /// </summary>
    public async Task<LeadMergeResult> MergeAsync(long targetId, LeadMergeInput input, CancellationToken ct)
    {
        var sourceId = input.SourceLeadId;
        if (sourceId <= 0) throw ValidationException.For("sourceLeadId", "The lead to merge is required.");
        if (sourceId == targetId) throw new BusinessRuleException("lead_merge_self", "A lead cannot be merged into itself.");
        var take = (input.TakeFromSource ?? new()).Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = take.Where(t => MergeFields.All(m => !m.Field.Equals(t, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0) throw ValidationException.For("takeFromSource", $"Unknown field(s): {string.Join(", ", unknown)}.");

        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await CrmSql.AcquireAppLockAsync(c, tx, "crm:lead-intake", ct: ct); // no intake may attach a duplicate to the source meanwhile
        var target = await LoadScopedAsync(c, tx, targetId, ct);
        var source = await LoadScopedAsync(c, tx, sourceId, ct);
        if (target["MergedIntoLeadId"] is not null || source["MergedIntoLeadId"] is not null)
            throw new BusinessRuleException("lead_already_merged", "One of the leads has already been merged into another lead.");
        if (S(source, "Status") == LeadStatuses.Converted)
            throw new BusinessRuleException("lead_merge_converted", "A converted lead cannot be merged into another lead; merge the other lead into it instead.");

        var sets = new List<string>();
        var prm = new DynamicParameters();
        var updated = new List<string>();
        foreach (var (field, column, companions) in MergeFields)
        {
            var sv = source[column];
            if (sv is null) continue;
            var tv = target[column];
            if (tv is not null && !take.Contains(field)) continue;
            if (Equals(tv, sv)) continue;
            foreach (var col in new[] { column }.Concat(companions))
            {
                sets.Add($"{col} = @{col}");
                prm.Add(col, source[col]);
            }
            updated.Add(field);
        }
        var now = _clock.UtcNow;
        if (source["MarketingConsent"] is true && target["MarketingConsent"] is not true)
        {
            sets.Add("MarketingConsent = 1"); sets.Add("ConsentAt = @consentAt");
            prm.Add("consentAt", source["ConsentAt"] ?? now);
            updated.Add("marketingConsent");
        }
        sets.Add("LastActivityAt = @now"); sets.Add("UpdatedAt = @now"); sets.Add("UpdatedBy = @me");
        prm.Add("now", now); prm.Add("me", _user.UserId); prm.Add("targetId", targetId);
        await c.ExecuteAsync(new CommandDefinition($"UPDATE crm.Leads SET {string.Join(", ", sets)} WHERE Id=@targetId", prm, tx, cancellationToken: ct));

        var ids = new { targetId, sourceId, now, me = _user.UserId, sourceKey = $"lead-intake:{sourceId}" };
        var cancelledTasks = await c.ExecuteAsync(new CommandDefinition(@"UPDATE crm.Tasks SET Status='CANCELLED', UpdatedAt=@now, UpdatedBy=@me
WHERE EntityType='LEAD' AND EntityId=@sourceId AND SourceKey=@sourceKey AND Status IN ('OPEN','IN_PROGRESS')", ids, tx, cancellationToken: ct));
        var activities = await c.ExecuteAsync(new CommandDefinition("UPDATE crm.Activities SET EntityId=@targetId WHERE EntityType='LEAD' AND EntityId=@sourceId", ids, tx, cancellationToken: ct));
        var tasks = await c.ExecuteAsync(new CommandDefinition("UPDATE crm.Tasks SET EntityId=@targetId, UpdatedAt=@now, UpdatedBy=@me WHERE EntityType='LEAD' AND EntityId=@sourceId", ids, tx, cancellationToken: ct));
        var files = await c.ExecuteAsync(new CommandDefinition("UPDATE core.Files SET EntityId=@targetId WHERE EntityType='LEAD' AND EntityId=@sourceId", ids, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO mkt.EntityTags (EntityType, EntityId, Tag, CreatedBy)
SELECT 'LEAD', @targetId, s.Tag, @me FROM mkt.EntityTags s
WHERE s.EntityType='LEAD' AND s.EntityId=@sourceId AND NOT EXISTS (SELECT 1 FROM mkt.EntityTags t WHERE t.EntityType='LEAD' AND t.EntityId=@targetId AND t.Tag=s.Tag);
DELETE FROM mkt.EntityTags WHERE EntityType='LEAD' AND EntityId=@sourceId;", ids, tx, cancellationToken: ct));
        var opps = await c.ExecuteAsync(new CommandDefinition("UPDATE crm.Opportunities SET LeadId=@targetId WHERE LeadId=@sourceId", ids, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition("UPDATE crm.Leads SET DuplicateOfLeadId=@targetId WHERE DuplicateOfLeadId=@sourceId AND Id<>@targetId", ids, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET Status='DUPLICATE', DuplicateOfLeadId=@targetId, MergedIntoLeadId=@targetId, MergedAt=@now, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@sourceId;
UPDATE crm.Leads SET DuplicateOfLeadId=NULL WHERE Id=@targetId AND DuplicateOfLeadId=@sourceId;", ids, tx, cancellationToken: ct));
        await NurtureExits.ExitLeadAsync(c, tx, sourceId, NurtureCodes.ExitMerged, $"Merged into {target["Code"]}", now, _user.UserId, ct);

        var targetCode = (string)target["Code"]!;
        var sourceCode = (string)source["Code"]!;
        await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, Content, ActivityAt, UserId, CreatedBy)
SELECT 'LEAD', @targetId, CustomerId, 'SYSTEM', @subject, @content, @now, @me, @me FROM crm.Leads WHERE Id=@targetId",
            new
            {
                targetId, now, me = _user.UserId, subject = $"Gộp lead {sourceCode} vào lead này",
                content = $"Chuyển {activities} hoạt động/ghi chú, {tasks} nhiệm vụ, {files} tệp, {opps} cơ hội. Cập nhật: {(updated.Count == 0 ? "—" : string.Join(", ", updated))}."
            }, tx, cancellationToken: ct));
        await LeadEnrichmentLog.WriteAsync(c, tx, targetId, new[]
        {
            new LeadEnrichmentLog.Entry(EnrichmentSteps.Merge, null, sourceCode, targetCode, updated.Count == 0 ? "No field changed." : "Fields taken from the merged lead: " + string.Join(", ", updated), "LEAD", sourceId)
        }, _user.UserId, ct);
        await LeadEnrichmentLog.WriteAsync(c, tx, sourceId, new[]
        {
            new LeadEnrichmentLog.Entry(EnrichmentSteps.Merge, null, sourceCode, targetCode, "This lead was merged into another lead.", "LEAD", targetId)
        }, _user.UserId, ct);
        await _audit.WriteAsync(c, tx, "lead.merged", "LEAD", targetId, new { sourceLeadId = sourceId, sourceCode },
            new { fieldsUpdated = updated, activities, tasks, files, opportunities = opps, cancelledIntakeTasks = cancelledTasks }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Lead {SourceId} merged into {TargetId} by {UserId}: {Activities} activities, {Tasks} tasks, {Files} files, {Opps} opportunities",
            sourceId, targetId, _user.UserId, activities, tasks, files, opps);
        return new LeadMergeResult(targetId, sourceId, activities, tasks, files, opps, updated);
    }
}

using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Leads;

namespace XFlow.Crm.Infrastructure.Crm;

public interface ILeadAssignmentService
{
    /// <summary>
    /// Chooses the owner for a new lead: explicit owner → round-robin among skilled sales users (fallback any SALES_STAFF)
    /// → default owner → unassigned (null). Must be called inside the caller's transaction; takes an exclusive applock.
    /// </summary>
    Task<long?> ChooseOwnerAsync(IDbConnection conn, IDbTransaction tx, string? productLine, long? explicitOwnerUserId, long? defaultOwnerUserId, CancellationToken ct = default);

    /// <summary>
    /// Like <see cref="ChooseOwnerAsync"/> but first applies the configured assignment rules (crm.LeadAssignmentRules: product line /
    /// province / source → round robin or least loaded among the rule's active members) and explains the decision for the enrichment log.
    /// </summary>
    Task<AssignmentDecision> ChooseAsync(IDbConnection conn, IDbTransaction tx, AssignmentRequest request, CancellationToken ct = default);
}

public sealed record AssignmentRequest(string? ProductLine, string? Province, string SourceChannel, string? SourceWebsite, long? ExplicitOwnerUserId, long? DefaultOwnerUserId);

/// <summary>Method: EXPLICIT, RULE, ROUND_ROBIN (skill-based default policy), DEFAULT_OWNER or NONE.</summary>
public sealed record AssignmentDecision(long? OwnerUserId, long? RuleId, string Method, string Detail);

public sealed class LeadAssignmentService : ILeadAssignmentService
{
    private readonly ILogger<LeadAssignmentService> _log;
    public LeadAssignmentService(ILogger<LeadAssignmentService> log) => _log = log;

    public async Task<AssignmentDecision> ChooseAsync(IDbConnection conn, IDbTransaction tx, AssignmentRequest r, CancellationToken ct = default)
    {
        if (r.ExplicitOwnerUserId is not null)
        {
            await TaskService.EnsureActiveUserAsync(conn, tx, r.ExplicitOwnerUserId.Value, ct);
            return new AssignmentDecision(r.ExplicitOwnerUserId, null, "EXPLICIT", "Owner given by the caller.");
        }
        await CrmSql.AcquireAppLockAsync(conn, tx, "crm:lead-assignment", ct: ct);
        var byRule = await LeadAssignmentRuleService.ChooseByRulesAsync(conn, tx, new AssignmentFacts(r.ProductLine, r.Province, r.SourceChannel, r.SourceWebsite), ct);
        if (byRule is not null)
        {
            _log.LogInformation("Assignment rule {RuleId} assigned the lead to user {UserId}", byRule.RuleId, byRule.OwnerUserId);
            return byRule;
        }
        var owner = await ChooseOwnerAsync(conn, tx, r.ProductLine, null, null, ct);
        if (owner is not null) return new AssignmentDecision(owner, null, "ROUND_ROBIN", "No assignment rule matched: default round robin by product skill / sales staff load.");
        if (r.DefaultOwnerUserId is not null)
        {
            var active = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE Id=@id AND IsActive=1 AND IsDeleted=0", new { id = r.DefaultOwnerUserId }, tx, cancellationToken: ct));
            if (active > 0) return new AssignmentDecision(r.DefaultOwnerUserId, null, "DEFAULT_OWNER", "Default owner of the source application.");
        }
        return new AssignmentDecision(null, null, "NONE", "No active sales user available: lead left unassigned.");
    }

    public async Task<long?> ChooseOwnerAsync(IDbConnection conn, IDbTransaction tx, string? productLine, long? explicitOwnerUserId, long? defaultOwnerUserId, CancellationToken ct = default)
    {
        if (explicitOwnerUserId is not null)
        {
            await TaskService.EnsureActiveUserAsync(conn, tx, explicitOwnerUserId.Value, ct);
            return explicitOwnerUserId;
        }

        // Serialise round-robin decisions so two simultaneous leads cannot both pick the same "least loaded" user.
        await CrmSql.AcquireAppLockAsync(conn, tx, "crm:lead-assignment", ct: ct);
        var skill = LeadAssignmentPolicy.SkillCodeFor(productLine);
        var candidates = (await conn.QueryAsync<AssignmentCandidate>(new CommandDefinition(@"
SELECT u.Id AS UserId,
       CAST(CASE WHEN @skill IS NOT NULL AND EXISTS (SELECT 1 FROM sec.EmployeeSkills s WHERE s.UserId = u.Id AND s.SkillCode = @skill) THEN 1 ELSE 0 END AS BIT) AS HasProductSkill,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id = ur.RoleId WHERE ur.UserId = u.Id AND r.Code = 'SALES_STAFF') THEN 1 ELSE 0 END AS BIT) AS IsSalesStaff,
       (SELECT COUNT(*) FROM crm.Leads l WHERE l.OwnerUserId = u.Id AND l.IsDeleted = 0 AND l.Status IN ('NEW','CONTACTED','NURTURING','QUALIFIED')) AS OpenLeadCount,
       (SELECT MAX(l.AssignedAt) FROM crm.Leads l WHERE l.OwnerUserId = u.Id) AS LastAssignedAt
FROM sec.Users u
WHERE u.IsActive = 1 AND u.IsDeleted = 0 AND u.UserType = 'STAFF'
  AND EXISTS (SELECT 1 FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id = ur.RoleId WHERE ur.UserId = u.Id AND r.Code IN ('SALES_STAFF','SALES_MANAGER'))",
            new { skill }, tx, cancellationToken: ct))).ToList();

        var owner = LeadAssignmentPolicy.PickOwner(candidates, skill is not null);
        if (owner is not null)
        {
            _log.LogInformation("Round-robin assigned product line {ProductLine} to user {UserId} among {Count} candidates", productLine, owner, candidates.Count);
            return owner;
        }
        if (defaultOwnerUserId is not null)
        {
            var active = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sec.Users WHERE Id=@id AND IsActive=1 AND IsDeleted=0", new { id = defaultOwnerUserId }, tx, cancellationToken: ct));
            if (active > 0) return defaultOwnerUserId;
            _log.LogWarning("Default owner {UserId} is not active; lead left unassigned", defaultOwnerUserId);
        }
        return null;
    }
}

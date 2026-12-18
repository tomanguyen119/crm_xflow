using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Crm;

namespace XFlow.Crm.Infrastructure.Crm;

public interface ILeadAssignmentService
{
    /// <summary>
    /// Chooses the owner for a new lead: explicit owner → round-robin among skilled sales users (fallback any SALES_STAFF)
    /// → default owner → unassigned (null). Must be called inside the caller's transaction; takes an exclusive applock.
    /// </summary>
    Task<long?> ChooseOwnerAsync(IDbConnection conn, IDbTransaction tx, string? productLine, long? explicitOwnerUserId, long? defaultOwnerUserId, CancellationToken ct = default);
}

public sealed class LeadAssignmentService : ILeadAssignmentService
{
    private readonly ILogger<LeadAssignmentService> _log;
    public LeadAssignmentService(ILogger<LeadAssignmentService> log) => _log = log;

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

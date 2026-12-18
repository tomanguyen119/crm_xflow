namespace XFlow.Crm.Core.Crm;

/// <summary>A sales user that may receive new leads, with the facts needed to balance the load.</summary>
public sealed record AssignmentCandidate(long UserId, bool HasProductSkill, bool IsSalesStaff, int OpenLeadCount, DateTime? LastAssignedAt);

/// <summary>
/// Round-robin with load balancing: prefer users having the SALES_{PRODUCTLINE} skill (SALES_STAFF or SALES_MANAGER);
/// when nobody has the skill (or the product line is unknown) fall back to any active SALES_STAFF.
/// Within the pool the user with the fewest open leads wins; ties go to the least recently assigned user (never assigned first),
/// then to the lowest user id so the result is deterministic.
/// </summary>
public static class LeadAssignmentPolicy
{
    public static string? SkillCodeFor(string? productLine) => string.IsNullOrWhiteSpace(productLine) ? null : "SALES_" + productLine.Trim().ToUpperInvariant();

    public static long? PickOwner(IEnumerable<AssignmentCandidate> candidates, bool productLineKnown)
    {
        var list = candidates.ToList();
        var pool = productLineKnown ? list.Where(c => c.HasProductSkill).ToList() : new List<AssignmentCandidate>();
        if (pool.Count == 0) pool = list.Where(c => c.IsSalesStaff).ToList();
        return pool
            .OrderBy(c => c.OpenLeadCount)
            .ThenBy(c => c.LastAssignedAt ?? DateTime.MinValue)
            .ThenBy(c => c.UserId)
            .Select(c => (long?)c.UserId)
            .FirstOrDefault();
    }
}

using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Core.Support;

// Codes below mirror the CHECK constraints of migration 1130_Support_Bugs_Sla_Product.sql.

public static class BugPermissions
{
    /// <summary>See development bugs and the tickets linked to them.</summary>
    public const string View = "bugs.view";
    /// <summary>Create bugs (also from a ticket), edit, assign, move through the workflow, link / unlink tickets.</summary>
    public const string Manage = "bugs.manage";
}

public static class BugStatuses
{
    public const string New = "NEW", Confirmed = "CONFIRMED", InProgress = "IN_PROGRESS", Fixed = "FIXED", Verified = "VERIFIED", Closed = "CLOSED",
        Rejected = "REJECTED", Duplicate = "DUPLICATE";
    public static readonly string[] All = { New, Confirmed, InProgress, Fixed, Verified, Closed, Rejected, Duplicate };
    /// <summary>Statuses in which a bug no longer needs work (no new ticket can be linked to it).</summary>
    public static readonly string[] Terminal = { Closed, Rejected, Duplicate };
    /// <summary>Statuses that tell the linked tickets the defect has been corrected.</summary>
    public static readonly string[] FixDelivered = { Fixed, Verified };
}

/// <summary>
/// Bug workflow: NEW → CONFIRMED → IN_PROGRESS → FIXED → VERIFIED → CLOSED. A bug can be REJECTED (not a defect, reason required) or marked
/// DUPLICATE of another bug while it is not being fixed yet; FIXED requires the fix version; a failed verification sends the bug back to
/// IN_PROGRESS; CLOSED / REJECTED / DUPLICATE bugs can be reopened (CONFIRMED / NEW).
/// </summary>
public static class BugWorkflow
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [BugStatuses.New] = new[] { BugStatuses.Confirmed, BugStatuses.InProgress, BugStatuses.Rejected, BugStatuses.Duplicate },
        [BugStatuses.Confirmed] = new[] { BugStatuses.InProgress, BugStatuses.Rejected, BugStatuses.Duplicate },
        [BugStatuses.InProgress] = new[] { BugStatuses.Fixed, BugStatuses.Confirmed },
        [BugStatuses.Fixed] = new[] { BugStatuses.Verified, BugStatuses.InProgress },
        [BugStatuses.Verified] = new[] { BugStatuses.Closed, BugStatuses.InProgress },
        [BugStatuses.Closed] = new[] { BugStatuses.Confirmed },
        [BugStatuses.Rejected] = new[] { BugStatuses.New },
        [BugStatuses.Duplicate] = new[] { BugStatuses.New },
    };

    public static bool CanTransition(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);
    public static IReadOnlyList<string> Next(string from) => Allowed.TryGetValue(from, out var next) ? next : Array.Empty<string>();

    public static void EnsureTransition(string from, string to)
    {
        if (!CanTransition(from, to)) throw new BusinessRuleException("invalid_status_transition", $"A bug cannot move from {from} to {to}.");
    }

    /// <summary>A note is mandatory when the bug is rejected, a fix fails verification or a finished bug is reopened.</summary>
    public static bool RequiresNote(string from, string to) =>
        to == BugStatuses.Rejected || (to == BugStatuses.InProgress && from is BugStatuses.Fixed or BugStatuses.Verified)
        || (from is BugStatuses.Closed or BugStatuses.Rejected or BugStatuses.Duplicate);

    public static bool IsTerminal(string status) => BugStatuses.Terminal.Contains(status);

    /// <summary>Ticket types that describe development work, not a defect: they become change requests, never bugs.</summary>
    public static readonly string[] NonDefectTicketTypes = { "CHANGE_REQUEST", "FEATURE_REQUEST", "UPGRADE" };
}

/// <summary>Severity / impact / priority levels shared by tickets and bugs (CK_Tickets_Priority, CK_Bugs_Severity).</summary>
public static class TicketLevels
{
    public const string Critical = "CRITICAL", High = "HIGH", Medium = "MEDIUM", Low = "LOW";
    public static readonly string[] All = { Critical, High, Medium, Low };
}

public static class BugEvents
{
    public const string Created = "bug.created", StatusChanged = "bug.status_changed";
}

/// <summary>Ticket types (same list as the sup.Tickets CHECK constraint / SupportService).</summary>
public static class TicketTypeCodes
{
    public static readonly string[] All =
        { "BUG", "BUSINESS_ERROR", "SUPPORT", "HOWTO", "CHANGE_REQUEST", "FEATURE_REQUEST", "INTEGRATION", "UPGRADE", "MAINTENANCE" };
}

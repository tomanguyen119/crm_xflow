using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Projects;

/// <summary>
/// SQL predicates shared by the delivery dashboards and the project / ticket list filters they drill down to, so that a figure on a
/// dashboard and the list behind it always count the same rows. Project predicates use alias <c>p</c> (prj.Projects); ticket ones alias <c>t</c> (sup.Tickets).
/// </summary>
public static class DeliveryFilters
{
    /// <summary>Project being deployed: kickoff to go-live (not pending, on hold, in warranty, completed or cancelled).</summary>
    public const string ProjectActive =
        "p.Status IN ('KICKOFF','SURVEY','BUSINESS_ANALYSIS','SOLUTION_DESIGN','CONFIGURATION','CUSTOM_DEVELOPMENT','INTEGRATION','DATA_MIGRATION','TESTING','TRAINING','UAT','ACCEPTANCE','GO_LIVE')";

    /// <summary>Open task past its due date (Vietnam calendar day), alias <c>t</c> of prj.ProjectTasks.</summary>
    public static readonly string TaskOverdue = $"t.IsDeleted=0 AND t.Status NOT IN ('DONE','CANCELLED') AND t.DueDate < {VietnamTime.SqlToday}";

    /// <summary>Late project: not finished (completed / warranty / cancelled) and past its planned end date or with an overdue task.</summary>
    public static readonly string ProjectLate =
        $"(p.Status NOT IN ('COMPLETED','CANCELLED','WARRANTY') AND (p.PlannedEndDate < {VietnamTime.SqlToday} " +
        $"OR EXISTS (SELECT 1 FROM prj.ProjectTasks t WHERE t.ProjectId=p.Id AND {TaskOverdue})))";

    /// <summary>Completed no later than its planned end date.</summary>
    public const string ProjectCompletedOnTime = "(p.Status='COMPLETED' AND p.ActualEndDate IS NOT NULL AND p.PlannedEndDate IS NOT NULL AND p.ActualEndDate <= p.PlannedEndDate)";

    public const string BucketActive = "ACTIVE", BucketLate = "LATE", BucketCompletedOnTime = "COMPLETED_ON_TIME";
    public static readonly string[] ProjectBuckets = { BucketActive, BucketLate, BucketCompletedOnTime };

    public static string ProjectBucketSql(string bucket) => bucket switch
    {
        BucketActive => ProjectActive,
        BucketLate => ProjectLate,
        BucketCompletedOnTime => ProjectCompletedOnTime,
        _ => throw ValidationException.For("bucket", $"Unknown project bucket '{bucket}'.")
    };

    /// <summary>Approval types that are customer acceptance milestones.</summary>
    public const string AcceptanceApprovalTypes = "('UAT','ACCEPTANCE','HANDOVER')";

    /// <summary>Ticket picked up and being handled (acknowledged to waiting-for-test).</summary>
    public const string TicketProcessing = "t.Status IN ('ACKNOWLEDGED','ANALYZING','WAITING_CUSTOMER','IN_PROGRESS','WAITING_TEST')";

    /// <summary>
    /// Unresolved ticket whose SLA is overdue: a breach was recorded, or a due time has passed while the clock runs
    /// (the clock is paused while WAITING_CUSTOMER).
    /// </summary>
    public const string TicketSlaOverdue =
        "(t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED') AND (t.ResponseBreached=1 OR t.ResolutionBreached=1 " +
        "OR (t.Status<>'WAITING_CUSTOMER' AND ((t.FirstRespondedAt IS NULL AND t.FirstResponseDueAt < SYSUTCDATETIME()) OR t.ResolutionDueAt < SYSUTCDATETIME()))))";

    public const string GroupProcessing = "PROCESSING", GroupSlaOverdue = "SLA_OVERDUE";
    public static readonly string[] TicketGroups = { GroupProcessing, GroupSlaOverdue };

    public static string TicketGroupSql(string group) => group switch
    {
        GroupProcessing => TicketProcessing,
        GroupSlaOverdue => TicketSlaOverdue,
        _ => throw ValidationException.For("statusGroup", $"Unknown ticket group '{group}'.")
    };
}

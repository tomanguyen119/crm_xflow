using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Projects;

public sealed record ProjectListQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Status = null, long? CustomerId = null,
    long? ProjectManagerId = null, string? ProductLine = null, bool? DelayedOnly = null, string? Bucket = null);

public sealed record ProjectListItem(long Id, string Code, string Name, long CustomerId, string CustomerName, long? ContractId, string? ContractCode,
    string? ProductLine, string Status, DateTime? StartDate, DateTime? PlannedEndDate, long? ProjectManagerId, string? ProjectManagerName,
    decimal ProgressPercent, string HealthStatus, int OverdueTasks, int WaitingCustomerTasks);

public sealed record CreateProjectRequest(string Name, long CustomerId, long? ContractId, long? ProductId, string? ProductLine, string? Scope,
    DateTime? StartDate, long? ProjectManagerId, decimal? Budget, string? TemplateCode);

public sealed record UpdateProjectRequest(string Name, string? Scope, DateTime? StartDate, DateTime? PlannedEndDate, long? ProjectManagerId,
    decimal? Budget, string? CustomerSummary, string? HealthStatus, string RowVersion);

public sealed record ProjectStatusRequest(string Status, string? Note);

public sealed record ProjectTaskDto(long Id, long ProjectId, long? PhaseId, string? PhaseCode, long? ParentTaskId, string? WbsCode, int SortOrder,
    string Title, string? Description, string? SkillCode, long? AssigneeUserId, string? AssigneeName, long? ReviewerUserId, long? ApproverUserId,
    string? CollaboratorIdsCsv, DateTime? StartDate, DateTime? DueDate, DateTime? BaselineStartDate, DateTime? BaselineDueDate,
    DateTime? ActualStartDate, DateTime? ActualEndDate, string Priority, string Status, int ProgressPercent, bool IsMilestone,
    bool IsCustomerVisible, bool RequiresCustomerApproval, string? ApprovalType, string? ChecklistJson, string? InternalNote, string RowVersion)
{
    public bool IsOverdue => Status is not ("DONE" or "CANCELLED") && DueDate is not null && DueDate.Value.Date < VietnamTime.Today(DateTime.UtcNow);
}

public sealed record UpsertTaskRequest(string Title, string? Description, long? PhaseId, long? ParentTaskId, string? SkillCode, long? AssigneeUserId,
    long? ReviewerUserId, long? ApproverUserId, string? CollaboratorIdsCsv, DateTime? StartDate, DateTime? DueDate, string? Priority,
    bool IsMilestone, bool IsCustomerVisible, bool RequiresCustomerApproval, string? ApprovalType, string? ChecklistJson, string? InternalNote,
    int? SortOrder, string? RowVersion);

public sealed record TaskProgressRequest(string? Status, int? ProgressPercent, string? ChecklistJson);

public sealed record DependencyRequest(long PredecessorId, long SuccessorId, string? Type, int LagDays);

public sealed record MemberRequest(long UserId, string ProjectRole, int AllocationPercent = 100);

public sealed record CommentRequest(string Body, long? TaskId, long? ParentId, bool IsInternal, long[]? MentionUserIds);

public sealed record ApprovalRequest(string ApprovalType, string Title, string? Content, long? TaskId, long? FileId);

public sealed record ApprovalResponse(bool Approve, string? Note);

/// <summary>Staff review of the latest version of a data submission. ReviewNote is shown to the customer; InternalNote is staff-only.</summary>
public sealed record DataReviewRequest(string Status, string? ReviewNote, string? InternalNote = null);

/// <summary>Customer re-submits a corrected file for a submission that needs correction (new version linked to the previous one).</summary>
public sealed record DataResubmitRequest(long FileId, string? Title, string? Note);

public sealed record GanttBar(long Id, long? ParentId, string? PhaseCode, string Title, DateTime Start, DateTime End, DateTime? BaselineStart,
    DateTime? BaselineEnd, int Progress, string Status, bool IsMilestone, bool IsCritical, int TotalFloatDays, bool IsDelayed, string? AssigneeName);

public sealed record GanttLink(long PredecessorId, long SuccessorId, string Type, int LagDays);

public sealed record GanttData(IReadOnlyList<GanttBar> Bars, IReadOnlyList<GanttLink> Links, DateTime? ProjectStart, DateTime? ProjectEnd,
    DateTime? BaselineEnd, int CriticalTaskCount, int DelayedTaskCount);

public sealed record StaffSuggestion(long UserId, string FullName, string? SkillCode, int SkillLevel, decimal? YearsOfExperience,
    int OpenTasks, int ActiveProjects, double Score, string Reason, int OverdueTasks = 0, int AllocationPercent = 0, int? ProductLineLevel = null,
    bool IsProjectMember = false, string? ProductLine = null);

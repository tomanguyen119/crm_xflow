namespace XFlow.Crm.Core.Projects;

public static class ProjectPermissions
{
    public const string View = "projects.view", Manage = "projects.manage", TasksUpdate = "projects.tasks.update", TemplatesManage = "projects.templates.manage";
    public const string PortalAccess = "portal.access", PortalApprove = "portal.approve", PortalTickets = "portal.tickets";
}

public static class ProjectStatuses
{
    /// <summary>Lifecycle in order (ON_HOLD / CANCELLED are side states).</summary>
    public static readonly string[] Lifecycle =
    {
        "PENDING", "KICKOFF", "SURVEY", "BUSINESS_ANALYSIS", "SOLUTION_DESIGN", "CONFIGURATION", "CUSTOM_DEVELOPMENT", "INTEGRATION",
        "DATA_MIGRATION", "TESTING", "TRAINING", "UAT", "ACCEPTANCE", "GO_LIVE", "WARRANTY", "COMPLETED"
    };
    public static readonly string[] All = Lifecycle.Concat(new[] { "ON_HOLD", "CANCELLED" }).ToArray();
    public static bool IsValid(string s) => All.Contains(s);
}

public static class ProjectTaskStatuses
{
    public const string Todo = "TODO", InProgress = "IN_PROGRESS", WaitingCustomer = "WAITING_CUSTOMER", InReview = "IN_REVIEW", Done = "DONE", Cancelled = "CANCELLED";
    public static readonly string[] All = { Todo, InProgress, WaitingCustomer, InReview, Done, Cancelled };
}

/// <summary>Standard deployment phases used when generating a plan from a checklist template.</summary>
public static class StandardPhases
{
    public static readonly (string Code, string Name)[] All =
    {
        ("KICKOFF", "Khởi động"), ("SURVEY", "Khảo sát"), ("BUSINESS_ANALYSIS", "Phân tích nghiệp vụ"), ("SOLUTION_DESIGN", "Thiết kế giải pháp"),
        ("CONFIGURATION", "Cấu hình"), ("CUSTOM_DEVELOPMENT", "Phát triển tùy chỉnh"), ("INTEGRATION", "Tích hợp"),
        ("DATA_MIGRATION", "Chuyển đổi dữ liệu"), ("TESTING", "Kiểm thử"), ("TRAINING", "Đào tạo"), ("UAT", "UAT"),
        ("ACCEPTANCE", "Nghiệm thu"), ("GO_LIVE", "Go-live"), ("WARRANTY", "Bảo hành")
    };
    public static int Order(string code) { var i = Array.FindIndex(All, p => p.Code == code); return i < 0 ? 99 : i; }
    public static string Name(string code) => All.FirstOrDefault(p => p.Code == code).Name ?? code;
}

public static class ProjectEvents
{
    public const string ProjectCreated = "project.created", ProjectStatusChanged = "project.status_changed", TaskOverdue = "project.task_overdue",
        ApprovalRequested = "project.approval_requested", ApprovalResponded = "project.approval_responded", CustomerCommented = "project.customer_commented",
        DataSubmitted = "project.data_submitted", ProjectAccepted = "project.accepted";
}

/// <summary>Actual cost entries of a deployment project (prj.ProjectCostEntries), compared with the planned budget (prj.Projects.Budget).</summary>
public static class ProjectCostPermissions
{
    public const string View = "projects.costs.view", Manage = "projects.costs.manage";
}

public static class ProjectCostCategories
{
    public const string Labor = "LABOR", Travel = "TRAVEL", License = "LICENSE", Outsourcing = "OUTSOURCING", Hardware = "HARDWARE", Other = "OTHER";
    public static readonly string[] All = { Labor, Travel, License, Outsourcing, Hardware, Other };
}

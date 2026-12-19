using System.Text.Json;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Automation;

public sealed record ConfigField(string Name, string Type, bool Required, string Label, string? Description = null,
    IReadOnlyList<string>? Options = null, object? Default = null);

public sealed record NodeTypeMeta(string Type, string Label, string Category, bool HasElse, IReadOnlyList<ConfigField> ConfigSchema);

public sealed record TriggerEventMeta(string Code, string Label, string EntityType, IReadOnlyList<string> ContextRoots);

public static class EntityTypes
{
    public const string Lead = "LEAD", Customer = "CUSTOMER", Contact = "CONTACT", Opportunity = "OPPORTUNITY", Quotation = "QUOTATION",
        Contract = "CONTRACT", Payment = "PAYMENT", PaymentSchedule = "PAYMENT_SCHEDULE", Task = "TASK", WebsiteEvent = "WEBSITE_EVENT",
        Project = "PROJECT", Ticket = "TICKET", ChangeRequest = "CHANGE_REQUEST", Campaign = "CAMPAIGN", Schedule = "SCHEDULE";
    public static readonly string[] All = { Lead, Customer, Contact, Opportunity, Quotation, Contract, Payment, PaymentSchedule, Task, WebsiteEvent,
        Project, Ticket, ChangeRequest, Campaign, Schedule };
}

/// <summary>Static metadata for the visual workflow builder and the semantic workflow validator.</summary>
public static class AutomationCatalog
{
    public const int MaxCausationDepth = 5;
    public const int MaxStepsPerExecution = 200;
    public const int MaxDelayDays = 365;
    public static readonly string[] Purposes = { "TRANSACTIONAL", "MARKETING" };
    public static readonly string[] Priorities = { "HIGH", "MEDIUM", "LOW" };
    public static readonly string[] TaskTypes = { "GENERAL", "CALL", "EMAIL", "MEETING", "DEMO", "FOLLOWUP", "QUOTE", "CONTRACT", "PAYMENT", "RENEWAL", "SUPPORT" };

    /// <summary>The only fields an update_field node may change (safe, non-financial, non-pipeline fields).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> UpdateFieldWhitelist = new Dictionary<string, string[]>
    {
        ["lead.status"] = new[] { LeadStatuses.New, LeadStatuses.Contacted, LeadStatuses.Nurturing, LeadStatuses.Qualified, LeadStatuses.Unqualified },
        ["lead.priority"] = Priorities,
        ["customer.status"] = new[] { "PROSPECT", "ACTIVE", "INACTIVE", "CHURNED" },
    };

    public static string EntityTypeOf(string eventType) => eventType switch
    {
        _ when eventType.StartsWith("lead.") => EntityTypes.Lead,
        _ when eventType.StartsWith("customer.") => EntityTypes.Customer,
        _ when eventType.StartsWith("contact.") => EntityTypes.Contact,
        _ when eventType.StartsWith("opportunity.") => EntityTypes.Opportunity,
        _ when eventType.StartsWith("quotation.") => EntityTypes.Quotation,
        EventTypes.PaymentOverdue => EntityTypes.PaymentSchedule,
        _ when eventType.StartsWith("payment.") => EntityTypes.Payment,
        _ when eventType.StartsWith("contract.") => EntityTypes.Contract,
        _ when eventType.StartsWith("task.") => EntityTypes.Task,
        _ when eventType.StartsWith("project.") => EntityTypes.Project,
        _ when eventType.StartsWith("ticket.") => EntityTypes.Ticket,
        _ when eventType.StartsWith("change_request.") => EntityTypes.ChangeRequest,
        _ when eventType.StartsWith("campaign.") => EntityTypes.Campaign,
        _ when eventType.StartsWith("renewal.") => EntityTypes.Contract,
        _ when eventType.StartsWith("schedule.") => EntityTypes.Schedule,
        Messaging.ZaloSmsCodes.MessageReplied => EntityTypes.Lead,
        _ => EntityTypes.WebsiteEvent
    };

    public static IReadOnlyList<string> ContextRootsOf(string entityType) => entityType switch
    {
        EntityTypes.Lead => new[] { "lead", "owner", "customer", "event" },
        EntityTypes.Customer => new[] { "customer", "contact", "owner", "event" },
        EntityTypes.Contact => new[] { "contact", "customer", "owner", "event" },
        EntityTypes.Opportunity => new[] { "opportunity", "customer", "contact", "owner", "event" },
        EntityTypes.Quotation => new[] { "quotation", "customer", "contact", "opportunity", "owner", "event" },
        EntityTypes.Contract => new[] { "contract", "customer", "contact", "owner", "event" },
        EntityTypes.Payment => new[] { "payment", "contract", "customer", "contact", "owner", "event" },
        EntityTypes.PaymentSchedule => new[] { "receivable", "contract", "customer", "contact", "owner", "event" },
        EntityTypes.Task => new[] { "task", "owner", "event" },
        EntityTypes.Project => new[] { "project", "customer", "contact", "owner", "event" },
        EntityTypes.Ticket => new[] { "ticket", "customer", "contact", "owner", "event" },
        EntityTypes.ChangeRequest => new[] { "changeRequest", "customer", "contact", "event" },
        EntityTypes.Campaign => new[] { "campaign", "lead", "contact", "customer", "owner", "event" },
        _ => new[] { "event" }
    };

    private static readonly Dictionary<string, string> EventLabels = new()
    {
        [EventTypes.LeadCreated] = "Lead mới được tạo", [EventTypes.LeadStatusChanged] = "Lead đổi trạng thái",
        [EventTypes.LeadAssigned] = "Lead được phân công", [EventTypes.LeadConverted] = "Lead được chuyển đổi",
        [EventTypes.CustomerCreated] = "Khách hàng mới", [EventTypes.OpportunityCreated] = "Cơ hội mới",
        [EventTypes.OpportunityStageChanged] = "Cơ hội đổi giai đoạn", [EventTypes.OpportunityWon] = "Cơ hội thắng",
        [EventTypes.OpportunityLost] = "Cơ hội thua", [EventTypes.OpportunityStale] = "Cơ hội lâu không chăm sóc",
        [EventTypes.QuotationSubmitted] = "Báo giá trình duyệt", [EventTypes.QuotationApproved] = "Báo giá được duyệt",
        [EventTypes.QuotationRejected] = "Báo giá bị từ chối", [EventTypes.QuotationSent] = "Báo giá đã gửi khách",
        [EventTypes.QuotationExpired] = "Báo giá hết hiệu lực", [EventTypes.ContractCreated] = "Hợp đồng mới",
        [EventTypes.ContractSigned] = "Hợp đồng đã ký", [EventTypes.ContractStatusChanged] = "Hợp đồng đổi trạng thái",
        [EventTypes.PaymentRecorded] = "Ghi nhận thanh toán", [EventTypes.PaymentConfirmed] = "Xác nhận thanh toán",
        [EventTypes.PaymentOverdue] = "Công nợ quá hạn", [EventTypes.ContractDeploymentReady] = "Đủ điều kiện triển khai",
        [EventTypes.MaintenanceExpiring] = "Bảo trì sắp hết hạn", [EventTypes.WarrantyExpiring] = "Bảo hành sắp hết hạn",
        [EventTypes.TaskOverdue] = "Công việc quá hạn", [EventTypes.WebsiteEventReceived] = "Sự kiện từ website",
        ["quotation.accepted"] = "Khách chấp nhận báo giá", ["quotation.declined"] = "Khách từ chối báo giá",
        ["quotation.version_created"] = "Tạo phiên bản báo giá mới", ["payment.rejected"] = "Thanh toán bị từ chối",
        ["payment.bank_unmatched"] = "Giao dịch ngân hàng chưa khớp",
        ["payment.refund_requested"] = "Yêu cầu hoàn tiền thanh toán", ["payment.refunded"] = "Thanh toán đã được hoàn tiền",
        ["payment.refund_rejected"] = "Yêu cầu hoàn tiền bị từ chối",
        ["contract.deployment_condition_lost"] = "Hợp đồng mất điều kiện triển khai (sau hoàn tiền)",
        ["contract.deployment_condition_restored"] = "Hợp đồng đủ lại điều kiện triển khai",
        ["quotation.viewed"] = "Khách mở xem báo giá (lần đầu)", ["contract.appendix_approved"] = "Phụ lục hợp đồng được duyệt",
        ["contract.esign_failed"] = "Ký điện tử hợp đồng không thành công", ["contract.payment_proof_submitted"] = "Khách gửi chứng từ thanh toán", ["contract.accepted"] = "Hợp đồng được nghiệm thu (biên bản nghiệm thu)",
        ["project.created"] = "Dự án triển khai mới", ["project.status_changed"] = "Dự án đổi giai đoạn",
        ["project.approval_requested"] = "Gửi khách phê duyệt", ["project.approval_responded"] = "Khách phản hồi phê duyệt",
        ["project.accepted"] = "Khách nghiệm thu dự án", ["project.customer_commented"] = "Khách bình luận dự án",
        ["project.data_submitted"] = "Khách gửi dữ liệu", ["project.task_overdue"] = "Công việc dự án quá hạn", ["project.meeting_scheduled"] = "Lên lịch họp/đào tạo dự án",
        ["project.meeting_completed"] = "Hoàn thành họp/đào tạo dự án (có biên bản)", ["ticket.created"] = "Ticket mới", ["ticket.status_changed"] = "Ticket đổi trạng thái",
        ["ticket.assigned"] = "Ticket được phân công", ["ticket.sla_warning"] = "Ticket sắp vi phạm SLA", ["ticket.sla_breached"] = "Ticket vi phạm SLA",
        ["ticket.sla_escalated"] = "Ticket vi phạm SLA được báo lên quản lý hỗ trợ", ["ticket.agreed_due_overdue"] = "Ticket quá hạn đã thống nhất với khách",
        ["ticket.customer_replied"] = "Khách phản hồi ticket", ["ticket.closed"] = "Ticket đã đóng", ["change_request.created"] = "Yêu cầu thay đổi mới", ["change_request.status_changed"] = "Yêu cầu thay đổi đổi trạng thái",
        ["change_request.billing_changed"] = "Yêu cầu thay đổi đổi tính phí/miễn phí",
        ["customer.health_changed"] = "Sức khỏe khách hàng đổi mức (khỏe mạnh / có rủi ro / nguy cấp)",
        [EventTypes.CampaignSent] = "Đã gửi tin chiến dịch marketing", [EventTypes.CampaignLinkClicked] = "Người nhận nhấp liên kết chiến dịch",
        ["renewal.succeeded"] = "Gia hạn thành công", ["renewal.expired"] = "Dịch vụ hết hạn chưa gia hạn",
        ["contract.service_expiring"] = "Hosting / dịch vụ hỗ trợ sắp hết hạn",
        [Messaging.ZaloSmsCodes.MessageReplied] = "Khách trả lời tin nhắn (Zalo OA)",
        [Messaging.ZaloSmsCodes.AppointmentReminderDue] = "Đến giờ nhắc lịch hẹn cho liên hệ đã đăng ký nhận nhắc",
        [Messaging.ZaloSmsCodes.PaymentReminderDue] = "Đến ngày nhắc thanh toán cho liên hệ đã đăng ký nhận nhắc",
    };

    public static IReadOnlyList<TriggerEventMeta> TriggerEvents { get; } = ExtTriggers.AllTriggerable
        .Select(e => new TriggerEventMeta(e, EventLabels.GetValueOrDefault(e) ?? ExtTriggers.Labels.GetValueOrDefault(e, e), EntityTypeOf(e), ContextRootsOf(EntityTypeOf(e))))
        .ToList();

    private static ConfigField F(string name, string type, bool req, string label, string? desc = null, IReadOnlyList<string>? opts = null, object? def = null)
        => new(name, type, req, label, desc, opts, def);

    private static IReadOnlyList<ConfigField> MessageFields(bool zalo = false) => new[]
    {
        F("to", "path", true, "Người nhận", "Đường dẫn dữ liệu chứa email/số điện thoại, ví dụ lead.email, customer.primaryEmail, lead.phone"),
        F("template", "template", true, "Mã mẫu tin", "Mã mẫu tin (MessageTemplates.Code)"),
        F("purpose", "enum", false, "Mục đích", "MARKETING cần đồng ý nhận tin và chịu giới hạn tần suất", zalo ? new[] { "TRANSACTIONAL" } : Purposes, "TRANSACTIONAL"),
        F("language", "string", false, "Ngôn ngữ", "vi/en hoặc {{đường dẫn}} (ví dụ {{reminderLanguage}}); mặc định vi (tự lùi về vi nếu không có bản dịch)", null, "vi"),
        F("stopOnFailure", "boolean", false, "Dừng khi gửi lỗi", "Mặc định tiếp tục luồng khi tin bị chặn/lỗi", null, false),
    }.Concat(zalo
        ? new[] { F("requireMapping", "boolean", false, "Bắt buộc đã ánh xạ mẫu ZNS",
            "Mặc định true: chỉ kích hoạt được khi mẫu Zalo đã gắn mẫu ZNS được duyệt. false khi luồng có nhánh dự phòng (SMS / email).", null, true) }
        : Array.Empty<ConfigField>()).ToArray();

    /// <summary>A message node's language: vi, en or a {{path}} placeholder resolved at run time.</summary>
    public static bool IsValidLanguage(string lang) => lang is "vi" or "en" || System.Text.RegularExpressions.Regex.IsMatch(lang, @"^\{\{\s*[a-zA-Z0-9_.]+\s*\}\}$");

    public static IReadOnlyList<NodeTypeMeta> NodeTypes { get; } = new[]
    {
        new NodeTypeMeta(Automation.NodeTypes.Condition, "Điều kiện", "logic", true, new[]
        {
            F("field", "path", true, "Trường dữ liệu", "Ví dụ lead.grade, event.payload.daysRemaining"),
            F("op", "enum", true, "Phép so sánh", null, ConditionEvaluator.Ops),
            F("value", "json", false, "Giá trị", "Chuỗi, số hoặc mảng (với op=in)"),
        }),
        new NodeTypeMeta(Automation.NodeTypes.Delay, "Chờ", "logic", false, new[]
        {
            F("minutes", "number", false, "Phút"), F("hours", "number", false, "Giờ"), F("days", "number", false, "Ngày"),
        }),
        new NodeTypeMeta(Automation.NodeTypes.SendEmail, "Gửi email", "message", false, MessageFields()),
        new NodeTypeMeta(Automation.NodeTypes.SendZalo, "Gửi Zalo ZNS", "message", false, MessageFields(zalo: true)),
        new NodeTypeMeta(Automation.NodeTypes.SendSms, "Gửi SMS", "message", false, MessageFields()),
        new NodeTypeMeta(Automation.NodeTypes.CreateTask, "Tạo công việc", "action", false, new[]
        {
            F("title", "text", true, "Tiêu đề", "Hỗ trợ {{placeholder}}"),
            F("description", "text", false, "Mô tả"),
            F("taskType", "enum", false, "Loại công việc", null, TaskTypes, "FOLLOWUP"),
            F("assignee", "path", false, "Người thực hiện", "Đường dẫn tới user id, ví dụ lead.ownerUserId"),
            F("assigneeUserId", "number", false, "Người thực hiện cố định"),
            F("dueInHours", "number", false, "Hạn (giờ)", null, null, 24),
            F("priority", "enum", false, "Ưu tiên", null, Priorities, "MEDIUM"),
            F("priorityFrom", "path", false, "Lấy ưu tiên từ", "Ví dụ lead.priority"),
        }),
        new NodeTypeMeta(Automation.NodeTypes.AssignOwner, "Phân công (xoay vòng)", "action", false, new[]
        {
            F("role", "string", false, "Vai trò", "Mã vai trò, ví dụ SALES_STAFF"),
            F("skill", "string", false, "Kỹ năng", "Mã kỹ năng, ví dụ HRONLINE"),
            F("minLevel", "number", false, "Cấp độ kỹ năng tối thiểu", null, null, 1),
            F("target", "enum", false, "Đối tượng", "Mặc định theo thực thể của sự kiện", new[] { "lead", "opportunity" }),
            F("onlyIfUnassigned", "boolean", false, "Chỉ khi chưa có người phụ trách", null, null, true),
        }),
        new NodeTypeMeta(Automation.NodeTypes.Notify, "Thông báo nội bộ", "action", false, new[]
        {
            F("user", "path", false, "Người nhận", "Đường dẫn tới user id, ví dụ lead.ownerUserId"),
            F("userId", "number", false, "Người nhận cố định"),
            F("role", "string", false, "Gửi cho mọi người có vai trò"),
            F("title", "text", true, "Tiêu đề"), F("body", "text", false, "Nội dung"), F("link", "text", false, "Đường dẫn"),
        }),
        new NodeTypeMeta(Automation.NodeTypes.UpdateField, "Cập nhật trường", "action", false, new[]
        {
            F("field", "enum", true, "Trường", null, UpdateFieldWhitelist.Keys.ToList()),
            F("value", "string", true, "Giá trị"),
        }),
        new NodeTypeMeta(Automation.NodeTypes.Webhook, "Gọi webhook", "integration", false, new[]
        {
            F("url", "string", true, "URL (https)"),
            F("method", "enum", false, "Phương thức", null, new[] { "POST", "PUT" }, "POST"),
            F("timeoutSeconds", "number", false, "Timeout (giây)", null, null, 15),
            F("maxAttempts", "number", false, "Số lần thử", null, null, 3),
        }),
        new NodeTypeMeta(Automation.NodeTypes.AiGenerate, "Sinh nội dung AI", "integration", false, new[]
        {
            F("prompt", "text", true, "Prompt", "Hỗ trợ {{placeholder}}"),
            F("outputKey", "string", true, "Lưu kết quả vào", "Kết quả truy cập qua vars.<outputKey>"),
            F("system", "text", false, "System prompt"),
            F("maxTokens", "number", false, "Số token tối đa", null, null, 1024),
        }),
        new NodeTypeMeta(Automation.NodeTypes.End, "Kết thúc", "logic", false, Array.Empty<ConfigField>()),
    }.Concat(ExtNodeCatalog.NodeTypes).Concat(CampaignNodeCatalog.NodeTypes).ToList();
}

/// <summary>Structural validation (<see cref="WorkflowValidator"/>) plus semantic checks of node configuration.</summary>
public static class WorkflowConfigValidator
{
    public static IReadOnlyList<string> Validate(WorkflowDefinition def, string? triggerEvent = null)
    {
        var errors = new List<string>(WorkflowValidator.Validate(def));
        if (triggerEvent is not null && !ExtTriggers.IsKnown(triggerEvent))
            errors.Add($"Unknown trigger event '{triggerEvent}'");
        foreach (var n in def.Nodes)
        {
            errors.AddRange(ExtNodeCatalog.Validate(n, triggerEvent));
            errors.AddRange(CampaignNodeCatalog.Validate(n, triggerEvent));
            switch (n.Type)
            {
                case NodeTypes.Condition when n.Str("op") is { } op && !ConditionEvaluator.Ops.Contains(op):
                    errors.Add($"Node '{n.Id}': unknown condition op '{op}'"); break;
                case NodeTypes.Condition when n.Str("op") is "in" && !(n.Config.TryGetValue("value", out var v) && v.ValueKind == JsonValueKind.Array):
                    errors.Add($"Node '{n.Id}': op 'in' requires an array value"); break;
                case NodeTypes.Delay:
                    var total = (n.Int("minutes") ?? 0) / 1440.0 + (n.Int("hours") ?? 0) / 24.0 + (n.Int("days") ?? 0);
                    if (total > AutomationCatalog.MaxDelayDays) errors.Add($"Node '{n.Id}': delay may not exceed {AutomationCatalog.MaxDelayDays} days");
                    if ((n.Int("minutes") ?? 0) < 0 || (n.Int("hours") ?? 0) < 0 || (n.Int("days") ?? 0) < 0) errors.Add($"Node '{n.Id}': delay values must be positive");
                    break;
                case NodeTypes.SendEmail or NodeTypes.SendSms or NodeTypes.SendZalo:
                    var purpose = n.Str("purpose") ?? "TRANSACTIONAL";
                    if (!AutomationCatalog.Purposes.Contains(purpose)) errors.Add($"Node '{n.Id}': purpose must be TRANSACTIONAL or MARKETING");
                    if (n.Type == NodeTypes.SendZalo && purpose != "TRANSACTIONAL") errors.Add($"Node '{n.Id}': Zalo ZNS only allows TRANSACTIONAL messages");
                    if (n.Str("language") is { } lang && !AutomationCatalog.IsValidLanguage(lang)) errors.Add($"Node '{n.Id}': language must be vi, en or a {{{{path}}}} placeholder");
                    if (n.Type == NodeTypes.SendZalo && n.Str("requireMapping") is { } rm && rm is not ("true" or "false"))
                        errors.Add($"Node '{n.Id}': requireMapping must be true or false");
                    break;
                case NodeTypes.CreateTask:
                    if (n.Str("priority") is { } p && !AutomationCatalog.Priorities.Contains(p)) errors.Add($"Node '{n.Id}': priority must be HIGH, MEDIUM or LOW");
                    if (n.Str("dueInHours") is not null && (n.Int("dueInHours") is not { } h || h < 0 || h > 24 * 365)) errors.Add($"Node '{n.Id}': dueInHours must be between 0 and 8760");
                    if (n.Str("taskType") is { } tt && tt.Length > 30) errors.Add($"Node '{n.Id}': taskType is too long");
                    break;
                case NodeTypes.AssignOwner:
                    if (n.Str("role") is null && n.Str("skill") is null) errors.Add($"Node '{n.Id}': assign_owner requires role or skill");
                    if (n.Str("target") is { } t && t is not ("lead" or "opportunity")) errors.Add($"Node '{n.Id}': assign_owner target must be lead or opportunity");
                    break;
                case NodeTypes.Notify:
                    if (n.Str("user") is null && n.Str("userId") is null && n.Str("role") is null) errors.Add($"Node '{n.Id}': notify requires user, userId or role");
                    break;
                case NodeTypes.UpdateField when n.Str("field") is { } field:
                    if (!AutomationCatalog.UpdateFieldWhitelist.TryGetValue(field, out var allowed))
                        errors.Add($"Node '{n.Id}': field '{field}' is not allowed (allowed: {string.Join(", ", AutomationCatalog.UpdateFieldWhitelist.Keys)})");
                    else if (n.Str("value") is not { } val || !allowed.Contains(val))
                        errors.Add($"Node '{n.Id}': value for '{field}' must be one of {string.Join(", ", allowed)}");
                    break;
                case NodeTypes.Webhook:
                    if (n.Str("method") is { } m && m is not ("POST" or "PUT")) errors.Add($"Node '{n.Id}': webhook method must be POST or PUT");
                    if (n.Str("timeoutSeconds") is not null && n.Int("timeoutSeconds") is not (>= 1 and <= 60)) errors.Add($"Node '{n.Id}': timeoutSeconds must be 1..60");
                    if (n.Str("maxAttempts") is not null && n.Int("maxAttempts") is not (>= 1 and <= 10)) errors.Add($"Node '{n.Id}': maxAttempts must be 1..10");
                    break;
                case NodeTypes.AiGenerate:
                    if (n.Str("outputKey") is { } k && !System.Text.RegularExpressions.Regex.IsMatch(k, "^[a-zA-Z][a-zA-Z0-9_]{0,49}$"))
                        errors.Add($"Node '{n.Id}': outputKey must be an identifier");
                    if (n.Str("maxTokens") is not null && n.Int("maxTokens") is not (>= 16 and <= 16000)) errors.Add($"Node '{n.Id}': maxTokens must be 16..16000");
                    break;
            }
        }
        return errors.Distinct().ToList();
    }
}

/// <summary>Pure bucket maths used by the scheduler to emit each reminder exactly once.</summary>
public static class ReminderBuckets
{
    /// <summary>Days-before-end thresholds (negative = after end).</summary>
    public static readonly int[] ExpiryThresholds = { 90, 60, 30, 7, 0, -7 };
    public static readonly int[] OverdueThresholds = { 1, 7, 15, 30, 60, 90 };
    /// <summary>Do not start reminding about something that ended longer ago than this.</summary>
    public const int ExpiryLookbackDays = 30;

    /// <summary>Bucket for a configurable reminder cycle (see <c>RenewalReminderPolicy</c>): thresholds in days remaining
    /// (negative = after the end date), descending; null when outside [-lookback, first threshold].</summary>
    public static int? ExpiryBucket(int daysRemaining, IReadOnlyList<int> thresholds, int lookbackDays)
    {
        if (thresholds.Count == 0 || daysRemaining > thresholds.Max() || daysRemaining < -lookbackDays) return null;
        var reached = thresholds.Where(t => daysRemaining <= t).ToList();
        return reached.Count == 0 ? null : reached.Min();
    }

    /// <summary>The tightest threshold already reached, e.g. 45 days remaining → 60; 95 → null; -3 → 0; -10 → -7.</summary>
    public static int? ExpiryBucket(int daysRemaining)
    {
        if (daysRemaining > ExpiryThresholds[0] || daysRemaining < -ExpiryLookbackDays) return null;
        return ExpiryThresholds.Where(t => daysRemaining <= t).Min();
    }

    /// <summary>Highest overdue threshold reached, e.g. 10 days overdue → 7; 0 → null.</summary>
    public static int? OverdueBucket(int daysOverdue) =>
        daysOverdue < OverdueThresholds[0] ? null : OverdueThresholds.Where(t => daysOverdue >= t).Max();

    /// <summary>Index of the staleness period (1 = first full period without activity).</summary>
    public static int? StalePeriod(DateTime lastActivityAt, DateTime now, int staleDays)
    {
        if (staleDays <= 0) return null;
        var days = (int)Math.Floor((now - lastActivityAt).TotalDays);
        return days < staleDays ? null : days / staleDays;
    }
}

/// <summary>
/// Key that <c>MaxRunsPerEntityPerDay</c> is counted by (wf.WorkflowExecutions.RateLimitKey). Normally the event's entity
/// ("LEAD:12"). Campaign events (entity CAMPAIGN) concern one recipient each, so the limit is per person instead of per campaign:
/// payload <c>leadId</c>, else <c>contactId</c>, else <c>recipientId</c>; only when the payload has none of them the campaign is used.
/// </summary>
public static class WorkflowRunLimitKey
{
    public static string For(string entityType, long entityId, string? payloadJson)
    {
        if (entityType == EntityTypes.Campaign && !string.IsNullOrWhiteSpace(payloadJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (Id(doc.RootElement, "leadId") is { } lead) return $"{EntityTypes.Lead}:{lead}";
                    if (Id(doc.RootElement, "contactId") is { } contact) return $"{EntityTypes.Contact}:{contact}";
                    if (Id(doc.RootElement, "recipientId") is { } recipient) return $"CAMPAIGN_RECIPIENT:{recipient}";
                }
            }
            catch (JsonException) { /* malformed payload: fall back to the campaign entity */ }
        }
        return $"{entityType}:{entityId}";
    }

    private static long? Id(JsonElement root, string name)
    {
        foreach (var p in root.EnumerateObject())
        {
            if (!p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            return p.Value.ValueKind switch
            {
                JsonValueKind.Number when p.Value.TryGetInt64(out var n) && n > 0 => n,
                JsonValueKind.String when long.TryParse(p.Value.GetString(), out var s) && s > 0 => s,
                _ => null
            };
        }
        return null;
    }
}

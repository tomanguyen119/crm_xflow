using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Automation;

/// <summary>Record-creating and AI actions (run through the module services as the workflow's approver).</summary>
public static class ExtNodeTypes
{
    public const string CreateQuotation = "create_quotation", CreateProjectTask = "create_project_task", CreateTicket = "create_ticket",
        CreateReminder = "create_reminder", CreateContract = "create_contract", RunAiAgent = "run_ai_agent", CreateProject = "create_project";

    public static readonly string[] All = { CreateQuotation, CreateProjectTask, CreateTicket, CreateReminder, CreateContract, RunAiAgent, CreateProject };
}

/// <summary>Triggers produced by the scheduler for this package (each workflow carries its own trigger settings).</summary>
public static class ExtTriggers
{
    /// <summary>A customer without interaction for the workflow's <c>inactiveDays</c> (once per customer and period).</summary>
    public const string CustomerInactive = "customer.inactive";
    /// <summary>Time-based workflow (daily / weekly / monthly at a Vietnam time). Entity = SCHEDULE, id = the workflow id.</summary>
    public const string Schedule = "schedule.fired";

    public static readonly string[] All = { CustomerInactive, Schedule };

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [CustomerInactive] = "Khách hàng không tương tác N ngày", [Schedule] = "Theo lịch (hằng ngày / tuần / tháng)",
    };

    /// <summary>Every trigger a workflow may use: the shared event catalogue plus the scheduler triggers of this package.</summary>
    public static bool IsKnown(string? trigger) => trigger is not null && (EventTypes.Triggerable.Contains(trigger) || All.Contains(trigger));

    public static IEnumerable<string> AllTriggerable => EventTypes.Triggerable.Concat(All.Where(t => !EventTypes.Triggerable.Contains(t)));
}

/// <summary>Trigger settings stored per workflow (wf.Workflows.TriggerConfigJson) and per version.</summary>
public sealed class TriggerSettings
{
    [JsonPropertyName("inactiveDays")] public int? InactiveDays { get; set; }
    [JsonPropertyName("frequency")] public string? Frequency { get; set; }
    /// <summary>HH:mm, Vietnam time.</summary>
    [JsonPropertyName("time")] public string? Time { get; set; }
    /// <summary>1 = Monday … 7 = Sunday (WEEKLY).</summary>
    [JsonPropertyName("dayOfWeek")] public int? DayOfWeek { get; set; }
    /// <summary>1..31 (MONTHLY; clamped to the last day of shorter months).</summary>
    [JsonPropertyName("dayOfMonth")] public int? DayOfMonth { get; set; }
}

public static class TriggerConfig
{
    public static readonly string[] Frequencies = { "DAILY", "WEEKLY", "MONTHLY" };
    public const int MaxInactiveDays = 3650;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool RequiresSettings(string trigger) => ExtTriggers.All.Contains(trigger);

    public static TriggerSettings? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<TriggerSettings>(json, Json); }
        catch (JsonException) { return null; }
    }

    public static TriggerSettings? Parse(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Object } e ? Parse(e.GetRawText()) : null;

    /// <summary>Keeps only the settings that belong to the trigger (normalised), or null when the trigger has none.</summary>
    public static string? Serialize(string trigger, TriggerSettings? s)
    {
        if (s is null) return null;
        var kept = trigger switch
        {
            ExtTriggers.CustomerInactive => new TriggerSettings { InactiveDays = s.InactiveDays },
            ExtTriggers.Schedule => new TriggerSettings
            {
                Frequency = s.Frequency?.Trim().ToUpperInvariant(), Time = s.Time?.Trim(),
                DayOfWeek = s.Frequency?.Trim().ToUpperInvariant() == "WEEKLY" ? s.DayOfWeek : null,
                DayOfMonth = s.Frequency?.Trim().ToUpperInvariant() == "MONTHLY" ? s.DayOfMonth : null
            },
            _ => null
        };
        return kept is null ? null : JsonSerializer.Serialize(kept, Json);
    }

    public static IReadOnlyList<string> Validate(string trigger, TriggerSettings? s)
    {
        var errors = new List<string>();
        switch (trigger)
        {
            case ExtTriggers.CustomerInactive:
                if (s?.InactiveDays is not (>= 1 and <= MaxInactiveDays)) errors.Add($"triggerConfig.inactiveDays must be between 1 and {MaxInactiveDays}");
                break;
            case ExtTriggers.Schedule:
                var f = s?.Frequency?.Trim().ToUpperInvariant();
                if (f is null || !Frequencies.Contains(f)) errors.Add("triggerConfig.frequency must be DAILY, WEEKLY or MONTHLY");
                if (ParseTime(s?.Time) is null) errors.Add("triggerConfig.time must be HH:mm (Vietnam time)");
                if (f == "WEEKLY" && s?.DayOfWeek is not (>= 1 and <= 7)) errors.Add("triggerConfig.dayOfWeek must be 1 (Monday) .. 7 (Sunday)");
                if (f == "MONTHLY" && s?.DayOfMonth is not (>= 1 and <= 31)) errors.Add("triggerConfig.dayOfMonth must be 1..31");
                break;
        }
        return errors;
    }

    public static TimeSpan? ParseTime(string? hhmm) =>
        hhmm is not null && Regex.IsMatch(hhmm.Trim(), "^([01][0-9]|2[0-3]):[0-5][0-9]$")
            ? TimeSpan.ParseExact(hhmm.Trim(), "hh\\:mm", CultureInfo.InvariantCulture) : null;

    /// <summary>Whether a workflow with this trigger and settings reacts to the event (events of these triggers address one setting / workflow).</summary>
    public static bool Matches(string trigger, string? settingsJson, long workflowId, DomainEventEnvelope evt)
    {
        switch (trigger)
        {
            case ExtTriggers.Schedule:
                return evt.EntityId == workflowId;
            case ExtTriggers.CustomerInactive:
                var days = Parse(settingsJson)?.InactiveDays;
                return days is not null && PayloadInt(evt.PayloadJson, "inactiveDays") == days;
            default:
                return true;
        }
    }

    private static int? PayloadInt(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Occurrences of a schedule trigger. All schedule times are Vietnamese wall-clock times (ICT, no DST).</summary>
public static class ScheduleCalculator
{
    /// <summary>The latest occurrence at or before <paramref name="nowUtc"/> (UTC), or null for invalid settings.</summary>
    public static DateTime? LatestOccurrenceUtc(TriggerSettings s, DateTime nowUtc)
    {
        if (TriggerConfig.Validate(ExtTriggers.Schedule, s).Count > 0) return null;
        var time = TriggerConfig.ParseTime(s.Time)!.Value;
        var localNow = VietnamTime.ToLocal(nowUtc);
        var today = localNow.Date;
        DateTime occ;
        switch (s.Frequency!.Trim().ToUpperInvariant())
        {
            case "DAILY":
                occ = today + time;
                if (occ > localNow) occ = occ.AddDays(-1);
                break;
            case "WEEKLY":
                var iso = ((int)today.DayOfWeek + 6) % 7 + 1; // Monday = 1
                occ = today.AddDays(-((iso - s.DayOfWeek!.Value + 7) % 7)) + time;
                if (occ > localNow) occ = occ.AddDays(-7);
                break;
            default:
                occ = MonthDay(today.Year, today.Month, s.DayOfMonth!.Value) + time;
                if (occ > localNow)
                {
                    var prev = today.AddMonths(-1);
                    occ = MonthDay(prev.Year, prev.Month, s.DayOfMonth!.Value) + time;
                }
                break;
        }
        return ToUtc(occ);
    }

    /// <summary>The first occurrence strictly after <paramref name="nowUtc"/> (UTC).</summary>
    public static DateTime? NextOccurrenceUtc(TriggerSettings s, DateTime nowUtc)
    {
        if (LatestOccurrenceUtc(s, nowUtc) is not { } latestUtc) return null;
        var latest = VietnamTime.ToLocal(latestUtc);
        var time = TriggerConfig.ParseTime(s.Time)!.Value;
        var next = s.Frequency!.Trim().ToUpperInvariant() switch
        {
            "DAILY" => latest.AddDays(1),
            "WEEKLY" => latest.AddDays(7),
            _ => MonthDay(latest.Date.AddMonths(1).Year, latest.Date.AddMonths(1).Month, s.DayOfMonth!.Value) + time
        };
        return ToUtc(next);
    }

    private static DateTime MonthDay(int year, int month, int day) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    private static DateTime ToUtc(DateTime local) => VietnamTime.StartOfDayUtc(local.Date) + local.TimeOfDay;
}

/// <summary>Builder metadata and save-time validation of the extension actions.</summary>
public static class ExtNodeCatalog
{
    public static readonly string[] TicketTypes = { "BUG", "BUSINESS_ERROR", "SUPPORT", "HOWTO", "CHANGE_REQUEST", "FEATURE_REQUEST", "INTEGRATION", "UPGRADE", "MAINTENANCE" };
    /// <summary>Same values as AutomationCatalog.Priorities; kept local because AutomationCatalog's initializer reads this catalog.</summary>
    public static readonly string[] TaskPriorities = { "HIGH", "MEDIUM", "LOW" };
    public static readonly string[] TicketLevels = { "CRITICAL", "HIGH", "MEDIUM", "LOW" };
    public const int MaxInstallments = 12;

    private static ConfigField F(string name, string type, bool req, string label, string? desc = null, IReadOnlyList<string>? opts = null, object? def = null)
        => new(name, type, req, label, desc, opts, def);

    public static IReadOnlyList<NodeTypeMeta> NodeTypes { get; } = new[]
    {
        new NodeTypeMeta(ExtNodeTypes.CreateQuotation, "Tạo báo giá nháp", "action", false, new[]
        {
            F("title", "text", true, "Tiêu đề báo giá", "Hỗ trợ {{placeholder}}"),
            F("opportunity", "path", false, "Cơ hội", "Đường dẫn tới id cơ hội; mặc định opportunity.id", null, "opportunity.id"),
            F("validDays", "number", false, "Hiệu lực (ngày)", null, null, 30),
            F("vatPercent", "number", false, "Thuế VAT (%)", "0 cho bản quyền phần mềm không chịu thuế", null, 10),
            F("unit", "text", false, "Đơn vị tính", "Dùng cho dòng theo giá trị dự kiến khi cơ hội chưa có sản phẩm", null, "Gói"),
            F("notes", "text", false, "Ghi chú"),
            F("skipIfOpenQuotation", "boolean", false, "Bỏ qua nếu cơ hội đã có báo giá đang mở", null, null, true),
        }),
        new NodeTypeMeta(ExtNodeTypes.CreateContract, "Tạo hợp đồng nháp từ báo giá đã chấp nhận", "action", false, new[]
        {
            F("quotation", "path", false, "Báo giá", "Đường dẫn tới id báo giá; mặc định quotation.id", null, "quotation.id"),
            F("title", "text", false, "Tiêu đề hợp đồng", "Mặc định theo tiêu đề báo giá"),
            F("startInDays", "number", false, "Ngày bắt đầu sau (ngày)", null, null, 0),
            F("warrantyMonths", "number", false, "Bảo hành (tháng)"),
            F("maintenanceMonths", "number", false, "Bảo trì (tháng)"),
            F("installments", "string", false, "Tỷ lệ các đợt thanh toán (%)", "Ví dụ 50,50 hoặc 30,40,30; tổng 100", null, "100"),
        }),
        new NodeTypeMeta(ExtNodeTypes.CreateProject, "Tạo dự án triển khai từ hợp đồng", "action", false, new[]
        {
            F("contract", "path", false, "Hợp đồng", "Đường dẫn tới id hợp đồng; mặc định contract.id. Hợp đồng phải đủ điều kiện triển khai (đã ký + đã thu đợt kích hoạt); mỗi hợp đồng chỉ có một dự án", null, "contract.id"),
        }),
        new NodeTypeMeta(ExtNodeTypes.CreateProjectTask, "Tạo công việc dự án", "action", false, new[]
        {
            F("title", "text", true, "Tiêu đề", "Hỗ trợ {{placeholder}}"),
            F("description", "text", false, "Mô tả"),
            F("project", "path", false, "Dự án", "Đường dẫn tới id dự án; mặc định project.id (hoặc ticket.projectId)", null, "project.id"),
            F("assignee", "path", false, "Người thực hiện", "Đường dẫn tới user id, ví dụ project.projectManagerId"),
            F("assigneeUserId", "number", false, "Người thực hiện cố định"),
            F("dueInDays", "number", false, "Hạn (ngày)", null, null, 3),
            F("priority", "enum", false, "Ưu tiên", null, TaskPriorities, "MEDIUM"),
            F("isCustomerVisible", "boolean", false, "Khách hàng nhìn thấy", null, null, false),
        }),
        new NodeTypeMeta(ExtNodeTypes.CreateTicket, "Tạo ticket hỗ trợ", "action", false, new[]
        {
            F("title", "text", true, "Tiêu đề", "Hỗ trợ {{placeholder}}"),
            F("description", "text", true, "Mô tả"),
            F("ticketType", "enum", false, "Loại ticket", null, TicketTypes, "SUPPORT"),
            F("priority", "enum", false, "Ưu tiên", null, TicketLevels, "MEDIUM"),
            F("customer", "path", false, "Khách hàng", "Đường dẫn tới id khách hàng; mặc định customer.id", null, "customer.id"),
            F("project", "path", false, "Dự án", "Ví dụ project.id"),
            F("contract", "path", false, "Hợp đồng", "Ví dụ contract.id"),
        }),
        new NodeTypeMeta(ExtNodeTypes.CreateReminder, "Tạo nhắc lịch", "action", false, new[]
        {
            F("user", "path", false, "Người nhận", "Đường dẫn tới user id, ví dụ owner.id"),
            F("userId", "number", false, "Người nhận cố định"),
            F("title", "text", true, "Tiêu đề", "Hỗ trợ {{placeholder}}"),
            F("body", "text", false, "Nội dung"),
            F("link", "text", false, "Đường dẫn"),
            F("delayMinutes", "number", false, "Sau (phút)"), F("delayHours", "number", false, "Sau (giờ)"), F("delayDays", "number", false, "Sau (ngày)"),
            F("relativeTo", "path", false, "Mốc thời gian", "Đường dẫn tới ngày, ví dụ contract.maintenanceEndDate (thay cho 'Sau')"),
            F("offsetDays", "number", false, "Lệch so với mốc (ngày, âm = trước)", null, null, 0),
            F("atTime", "string", false, "Giờ nhắc (HH:mm, giờ Việt Nam)", "Dùng khi mốc là một ngày", null, "09:00"),
        }),
        new NodeTypeMeta(ExtNodeTypes.RunAiAgent, "Chạy AI Agent", "integration", false, new[]
        {
            F("agentType", "enum", true, "Agent", null, AgentTypes.All),
            F("prompt", "text", true, "Yêu cầu cho agent", "Hỗ trợ {{placeholder}}"),
            F("outputKey", "string", false, "Lưu câu trả lời vào", "Truy cập qua vars.<outputKey>"),
            F("proposeTask", "boolean", false, "Tạo đề xuất công việc (cần người xác nhận)", null, null, false),
            F("taskAssignee", "path", false, "Người được đề xuất giao việc", "Ví dụ owner.id"),
            F("taskDueInDays", "number", false, "Hạn công việc đề xuất (ngày)", null, null, 2),
        }),
    };

    private static bool Between(WorkflowNode n, string key, int min, int max) => n.Str(key) is null || n.Int(key) is { } v && v >= min && v <= max;

    /// <summary>Required-config and range checks of the extension nodes (run on save and activation).</summary>
    public static IEnumerable<string> Validate(WorkflowNode n, string? triggerEvent)
    {
        var id = n.Id;
        switch (n.Type)
        {
            case ExtNodeTypes.CreateQuotation:
                if (n.Str("title") is null) yield return $"Node '{id}': create_quotation requires title";
                if (!Between(n, "validDays", 1, 365)) yield return $"Node '{id}': validDays must be 1..365";
                if (!Between(n, "vatPercent", 0, 100)) yield return $"Node '{id}': vatPercent must be 0..100";
                if (n.Str("unit") is { Length: > 50 }) yield return $"Node '{id}': unit must be at most 50 characters";
                if (n.Str("opportunity") is null && triggerEvent is not null && AutomationCatalog.EntityTypeOf(triggerEvent) is not (EntityTypes.Opportunity or EntityTypes.Quotation))
                    yield return $"Node '{id}': create_quotation needs an opportunity in the context (opportunity trigger) or the 'opportunity' path";
                break;
            case ExtNodeTypes.CreateContract:
                if (!Between(n, "startInDays", 0, 365)) yield return $"Node '{id}': startInDays must be 0..365";
                if (!Between(n, "warrantyMonths", 0, 120)) yield return $"Node '{id}': warrantyMonths must be 0..120";
                if (!Between(n, "maintenanceMonths", 0, 120)) yield return $"Node '{id}': maintenanceMonths must be 0..120";
                if (ParseInstallments(n.Str("installments")) is null) yield return $"Node '{id}': installments must be 1..{MaxInstallments} positive percents adding up to 100 (e.g. 50,50)";
                if (n.Str("quotation") is null && triggerEvent is not null && AutomationCatalog.EntityTypeOf(triggerEvent) != EntityTypes.Quotation)
                    yield return $"Node '{id}': create_contract needs a quotation in the context (quotation trigger) or the 'quotation' path";
                break;
            case ExtNodeTypes.CreateProject:
                if (n.Str("contract") is null && triggerEvent is not null && AutomationCatalog.EntityTypeOf(triggerEvent) is not (EntityTypes.Contract or EntityTypes.Payment or EntityTypes.PaymentSchedule))
                    yield return $"Node '{id}': create_project needs a contract in the context (contract / payment trigger) or the 'contract' path";
                break;
            case ExtNodeTypes.CreateProjectTask:
                if (n.Str("title") is null) yield return $"Node '{id}': create_project_task requires title";
                if (!Between(n, "dueInDays", 0, 365)) yield return $"Node '{id}': dueInDays must be 0..365";
                if (n.Str("priority") is { } p && !TaskPriorities.Contains(p)) yield return $"Node '{id}': priority must be HIGH, MEDIUM or LOW";
                break;
            case ExtNodeTypes.CreateTicket:
                if (n.Str("title") is null || n.Str("description") is null) yield return $"Node '{id}': create_ticket requires title and description";
                if (n.Str("ticketType") is { } tt && !TicketTypes.Contains(tt)) yield return $"Node '{id}': unknown ticketType '{tt}'";
                if (n.Str("priority") is { } tp && !TicketLevels.Contains(tp)) yield return $"Node '{id}': ticket priority must be CRITICAL, HIGH, MEDIUM or LOW";
                if (triggerEvent == "ticket.created") yield return $"Node '{id}': create_ticket cannot run on ticket.created (every new ticket would create another one)";
                break;
            case ExtNodeTypes.CreateReminder:
                if (n.Str("title") is null) yield return $"Node '{id}': create_reminder requires title";
                if (n.Str("user") is null && n.Str("userId") is null) yield return $"Node '{id}': create_reminder requires user or userId";
                var relative = n.Str("relativeTo") is not null;
                var delay = (n.Int("delayMinutes") ?? 0) + (n.Int("delayHours") ?? 0) + (n.Int("delayDays") ?? 0);
                if (!relative && delay <= 0) yield return $"Node '{id}': create_reminder requires a delay (minutes/hours/days > 0) or relativeTo";
                if (!Between(n, "delayMinutes", 0, 525600) || !Between(n, "delayHours", 0, 8760) || !Between(n, "delayDays", 0, AutomationCatalog.MaxDelayDays))
                    yield return $"Node '{id}': reminder delay must be positive and at most {AutomationCatalog.MaxDelayDays} days";
                if (!Between(n, "offsetDays", -AutomationCatalog.MaxDelayDays, AutomationCatalog.MaxDelayDays)) yield return $"Node '{id}': offsetDays must be within ±{AutomationCatalog.MaxDelayDays}";
                if (n.Str("atTime") is { } at && TriggerConfig.ParseTime(at) is null) yield return $"Node '{id}': atTime must be HH:mm";
                break;
            case ExtNodeTypes.RunAiAgent:
                if (n.Str("agentType") is not { } a || !AgentTypes.IsValid(a)) yield return $"Node '{id}': agentType must be one of {string.Join(", ", AgentTypes.All)}";
                if (n.Str("prompt") is null) yield return $"Node '{id}': run_ai_agent requires prompt";
                else if (n.Str("prompt")!.Length > 4000) yield return $"Node '{id}': prompt is too long (max 4000)";
                if (n.Str("outputKey") is { } k && !Regex.IsMatch(k, "^[a-zA-Z][a-zA-Z0-9_]{0,49}$")) yield return $"Node '{id}': outputKey must be an identifier";
                if (!Between(n, "taskDueInDays", 0, 365)) yield return $"Node '{id}': taskDueInDays must be 0..365";
                break;
        }
    }

    /// <summary>"50,50" → [50, 50]; null when not 1..12 positive numbers adding up to 100. Empty → [100].</summary>
    public static IReadOnlyList<decimal>? ParseInstallments(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return new[] { 100m };
        var parts = s.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var list = new List<decimal>();
        foreach (var p in parts)
        {
            if (!decimal.TryParse(p, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v <= 0 || v > 100 || decimal.Round(v, 2) != v) return null;
            list.Add(v);
        }
        return list.Count is >= 1 and <= MaxInstallments && list.Sum() == 100m ? list : null;
    }
}

using System.Globalization;
using System.Text.Json;
using XFlow.Crm.Core.Domain;

namespace XFlow.Crm.Core.Automation;

/// <summary>
/// Campaign builder nodes acting on the recipient of the flow (the lead, else the contact / customer of the execution context):
/// wait for a reply, create / move an opportunity, convert the lead, branch on a lead / tag field.
/// </summary>
public static class CampaignNodeTypes
{
    public const string WaitForReply = "wait_for_reply", UpdateOpportunity = "update_opportunity", ConvertLead = "convert_lead",
        BranchField = "branch_field";

    public static readonly string[] All = { WaitForReply, UpdateOpportunity, ConvertLead, BranchField };

    /// <summary>Nodes with two exits: <c>next</c> (replied / condition true) and <c>else</c> (no reply / condition false).</summary>
    public static readonly string[] WithElse = { WaitForReply, BranchField };
}

/// <summary>Outcomes logged per recipient (wf.CampaignNodeOutcomes) and counted by the per-node statistics.</summary>
public static class CampaignNodeOutcomes
{
    public const string Waiting = "WAITING", Replied = "REPLIED", TimedOut = "TIMED_OUT", NoRecipient = "NO_RECIPIENT",
        True = "TRUE", False = "FALSE",
        Created = "CREATED", Moved = "MOVED", Unchanged = "UNCHANGED", NoCustomer = "NO_CUSTOMER", NoOpportunity = "NO_OPPORTUNITY",
        Converted = "CONVERTED", AlreadyConverted = "ALREADY_CONVERTED", NotConvertible = "NOT_CONVERTIBLE", NoLead = "NO_LEAD",
        TestRun = "TEST_RUN";
}

/// <summary>Builder metadata, save-time validation and the pure branch logic of the campaign nodes.</summary>
public static class CampaignNodeCatalog
{
    public const int MaxWaitDays = 90;
    public static readonly string[] ReplyChannels = { "ANY", "EMAIL", "ZALO", "SMS" };
    public static readonly string[] BranchFields = { "lead.score", "lead.grade", "lead.status", "lead.priority", "tag" };
    public static readonly string[] NumericOps = { "gte", "gt", "lte", "lt", "eq", "neq" };
    public static readonly string[] TextOps = { "eq", "neq", "in" };
    public static readonly string[] TagOps = { "has", "not_has" };
    public static readonly string[] BranchOps = { "gte", "gt", "lte", "lt", "eq", "neq", "in", "has", "not_has" };

    /// <summary>Stages an automated step may move a deal to (closing as WON / LOST needs a person and a reason).</summary>
    public static readonly string[] OpenStages = OpportunityStages.Pipeline.Select(p => p.Code).Where(s => !OpportunityStages.IsClosed(s)).ToArray();

    private static ConfigField F(string name, string type, bool req, string label, string? desc = null, IReadOnlyList<string>? opts = null, object? def = null)
        => new(name, type, req, label, desc, opts, def);

    public static IReadOnlyList<NodeTypeMeta> NodeTypes { get; } = new[]
    {
        new NodeTypeMeta(CampaignNodeTypes.WaitForReply, "Chờ phản hồi", "logic", true, new[]
        {
            F("days", "number", true, "Chờ tối đa (ngày)", $"1..{MaxWaitDays}; hết hạn mà chưa phản hồi thì đi nhánh 'else'", null, 3),
            F("hours", "number", false, "Thêm (giờ)", "0..23"),
            F("channel", "enum", false, "Kênh phản hồi", "ANY = email, Zalo hoặc SMS", ReplyChannels, "ANY"),
        }),
        new NodeTypeMeta(CampaignNodeTypes.BranchField, "Rẽ nhánh theo trường", "logic", true, new[]
        {
            F("field", "enum", true, "Trường", "Điểm lead, xếp hạng, trạng thái, ưu tiên hoặc thẻ của người nhận", BranchFields),
            F("op", "enum", true, "Phép so sánh", "Điểm: gte/gt/lte/lt/eq/neq; trạng thái: eq/neq/in; thẻ: has/not_has", BranchOps),
            F("value", "string", true, "Giá trị", "Số, mã trạng thái, danh sách cách nhau bởi dấu phẩy (in) hoặc tên thẻ"),
        }),
        new NodeTypeMeta(CampaignNodeTypes.UpdateOpportunity, "Cập nhật cơ hội", "action", false, new[]
        {
            F("stage", "enum", true, "Giai đoạn", "Tạo cơ hội ở giai đoạn này hoặc chuyển cơ hội đang mở sang giai đoạn này", OpenStages),
            F("createIfMissing", "boolean", false, "Tạo cơ hội nếu chưa có", null, null, true),
            F("onlyForward", "boolean", false, "Chỉ chuyển tiến (không lùi giai đoạn)", null, null, true),
            F("name", "text", false, "Tên cơ hội mới", "Hỗ trợ {{placeholder}}; mặc định theo khách hàng và chiến dịch"),
            F("estimatedValue", "number", false, "Giá trị dự kiến (cơ hội mới)"),
        }),
        new NodeTypeMeta(CampaignNodeTypes.ConvertLead, "Chuyển đổi lead", "action", false, new[]
        {
            F("createOpportunity", "boolean", false, "Tạo cơ hội khi chuyển đổi", null, null, false),
            F("opportunityName", "text", false, "Tên cơ hội", "Hỗ trợ {{placeholder}}"),
        }),
    };

    /// <summary>Required config and ranges (run on save and on activation).</summary>
    public static IEnumerable<string> Validate(WorkflowNode n, string? triggerEvent)
    {
        var id = n.Id;
        switch (n.Type)
        {
            case CampaignNodeTypes.WaitForReply:
            {
                var days = string.IsNullOrWhiteSpace(n.Str("days")) ? 0 : n.Int("days") ?? -1;
                var hours = string.IsNullOrWhiteSpace(n.Str("hours")) ? 0 : n.Int("hours") ?? -1;
                if (days < 0 || days > MaxWaitDays) yield return $"Node '{id}': wait_for_reply days must be 0..{MaxWaitDays}";
                if (hours is < 0 or > 23) yield return $"Node '{id}': wait_for_reply hours must be 0..23";
                if (days <= 0 && hours <= 0) yield return $"Node '{id}': wait_for_reply requires days or hours > 0";
                if (days == MaxWaitDays && hours > 0) yield return $"Node '{id}': wait_for_reply may not exceed {MaxWaitDays} days";
                if (n.Str("channel") is { Length: > 0 } ch && !ReplyChannels.Contains(ch)) yield return $"Node '{id}': channel must be ANY, EMAIL, ZALO or SMS";
                if (!HasRecipient(triggerEvent)) yield return $"Node '{id}': wait_for_reply needs a person (lead, contact or customer) in the context of trigger '{triggerEvent}'";
                break;
            }
            case CampaignNodeTypes.BranchField:
                foreach (var e in ValidateBranch(id, n.Str("field"), n.Str("op"), n.Str("value"))) yield return e;
                if (!HasRecipient(triggerEvent)) yield return $"Node '{id}': branch_field needs a lead, contact or customer in the context of trigger '{triggerEvent}'";
                break;
            case CampaignNodeTypes.UpdateOpportunity:
                if (n.Str("stage") is not { } st) yield return $"Node '{id}': update_opportunity requires stage";
                else if (!OpenStages.Contains(st)) yield return $"Node '{id}': stage must be an open stage ({string.Join(", ", OpenStages)}); WON / LOST are closed by a person";
                if (n.Str("estimatedValue") is { Length: > 0 } ev && (!decimal.TryParse(ev, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v < 0))
                    yield return $"Node '{id}': estimatedValue must be a number >= 0";
                if (n.Str("name") is { Length: > 300 }) yield return $"Node '{id}': name must be at most 300 characters";
                if (!HasRecipient(triggerEvent)) yield return $"Node '{id}': update_opportunity needs a lead or customer in the context of trigger '{triggerEvent}'";
                break;
            case CampaignNodeTypes.ConvertLead:
                if (n.Str("opportunityName") is { Length: > 300 }) yield return $"Node '{id}': opportunityName must be at most 300 characters";
                if (triggerEvent is not null && AutomationCatalog.EntityTypeOf(triggerEvent) is not (EntityTypes.Lead or EntityTypes.Campaign))
                    yield return $"Node '{id}': convert_lead needs a lead trigger (lead.*) or a campaign trigger (campaign.*)";
                break;
        }
    }

    /// <summary>Triggers whose context holds a person the campaign nodes can act on.</summary>
    public static bool HasRecipient(string? triggerEvent) =>
        triggerEvent is null || AutomationCatalog.EntityTypeOf(triggerEvent) is EntityTypes.Lead or EntityTypes.Campaign or EntityTypes.Customer
            or EntityTypes.Opportunity or EntityTypes.Quotation or EntityTypes.Contract;

    public static IEnumerable<string> ValidateBranch(string id, string? field, string? op, string? value)
    {
        if (field is null || !BranchFields.Contains(field)) { yield return $"Node '{id}': branch_field field must be one of {string.Join(", ", BranchFields)}"; yield break; }
        var ops = OpsFor(field);
        if (op is null || !ops.Contains(op)) yield return $"Node '{id}': op for {field} must be one of {string.Join(", ", ops)}";
        if (string.IsNullOrWhiteSpace(value)) { yield return $"Node '{id}': branch_field requires a value"; yield break; }
        if (value.Length > 500) yield return $"Node '{id}': value must be at most 500 characters";
        if (field == "lead.score" && (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0 || s > 100))
            yield return $"Node '{id}': lead score value must be a whole number 0..100";
        if (field == "lead.grade" && SplitList(value).Any(g => g is not ("HOT" or "WARM" or "COLD")))
            yield return $"Node '{id}': grade must be HOT, WARM or COLD";
        if (field == "lead.status" && SplitList(value).Any(g => !LeadStatuses.All.Contains(g)))
            yield return $"Node '{id}': unknown lead status in '{value}'";
        if (field == "lead.priority" && SplitList(value).Any(g => !AutomationCatalog.Priorities.Contains(g)))
            yield return $"Node '{id}': priority must be HIGH, MEDIUM or LOW";
        if (field == "tag" && value.Trim().Length > 50) yield return $"Node '{id}': tag must be at most 50 characters";
    }

    public static string[] OpsFor(string field) => field switch
    {
        "lead.score" => NumericOps,
        "tag" => TagOps,
        _ => TextOps
    };

    public static IReadOnlyList<string> SplitList(string value) =>
        value.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(s => s.ToUpperInvariant()).ToList();

    /// <summary>
    /// Evaluates a branch on the recipient. <paramref name="actual"/> is the field value (score as a number, codes as strings);
    /// <paramref name="tags"/> are the tags of the recipient (lead / contact / customer). A missing score is never &gt;= / &lt;= anything.
    /// </summary>
    public static bool Evaluate(string field, string op, string value, object? actual, IReadOnlyCollection<string>? tags)
    {
        if (field == "tag")
        {
            var has = tags?.Any(t => string.Equals(t.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase)) == true;
            return op == "has" ? has : !has;
        }
        if (op == "in")
            return actual is not null && SplitList(value).Contains(actual.ToString()!.Trim().ToUpperInvariant());
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(field == "lead.score" && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (object)d : value.Trim()));
        if (actual is null) return op == "neq";
        return ConditionEvaluator.Evaluate(actual, op, doc.RootElement.Clone());
    }

    /// <summary>Wait length of a wait_for_reply node (validated: 1 hour .. 90 days).</summary>
    public static TimeSpan WaitSpan(WorkflowNode n) => TimeSpan.FromDays(Math.Max(0, n.Int("days") ?? 0)) + TimeSpan.FromHours(Math.Max(0, n.Int("hours") ?? 0));
}

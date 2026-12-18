using System.Text.Json;
using System.Text.Json.Serialization;

namespace XFlow.Crm.Core.Automation;

public sealed class WorkflowDefinition
{
    [JsonPropertyName("start")] public string Start { get; set; } = "";
    [JsonPropertyName("nodes")] public List<WorkflowNode> Nodes { get; set; } = new();

    public WorkflowNode? Find(string? id) => id is null ? null : Nodes.FirstOrDefault(n => n.Id == id);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static WorkflowDefinition Parse(string json) =>
        JsonSerializer.Deserialize<WorkflowDefinition>(json, Json) ?? throw new FormatException("Empty workflow definition");
}

public sealed class WorkflowNode
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("config")] public Dictionary<string, JsonElement> Config { get; set; } = new();
    [JsonPropertyName("next")] public string? Next { get; set; }
    [JsonPropertyName("else")] public string? Else { get; set; }
    /// <summary>Optional designer coordinates (kept so the visual builder can restore the layout).</summary>
    [JsonPropertyName("x")] public double? X { get; set; }
    [JsonPropertyName("y")] public double? Y { get; set; }

    public string? Str(string key) => Config.TryGetValue(key, out var v) ? v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    } : null;

    public int? Int(string key) => int.TryParse(Str(key), out var i) ? i : null;
}

public static class NodeTypes
{
    public const string Condition = "condition", Delay = "delay", SendEmail = "send_email", SendZalo = "send_zalo", SendSms = "send_sms",
        CreateTask = "create_task", AssignOwner = "assign_owner", Notify = "notify", UpdateField = "update_field", Webhook = "webhook",
        AiGenerate = "ai_generate", End = "end";

    public static readonly string[] All = new[] { Condition, Delay, SendEmail, SendZalo, SendSms, CreateTask, AssignOwner, Notify, UpdateField, Webhook, AiGenerate, End }
        .Concat(ExtNodeTypes.All).Concat(CampaignNodeTypes.All).ToArray();
}

public static class WorkflowValidator
{
    public const int MaxNodes = 100;

    /// <summary>Validates structure: known node types, unique ids, valid links, required config and no cycles without a delay.</summary>
    public static IReadOnlyList<string> Validate(WorkflowDefinition def)
    {
        var errors = new List<string>();
        if (def.Nodes.Count == 0) { errors.Add("Workflow has no nodes"); return errors; }
        if (def.Nodes.Count > MaxNodes) errors.Add($"Workflow may not have more than {MaxNodes} nodes");
        var ids = new HashSet<string>();
        foreach (var n in def.Nodes)
        {
            if (string.IsNullOrWhiteSpace(n.Id)) errors.Add("Node without id");
            else if (!ids.Add(n.Id)) errors.Add($"Duplicate node id '{n.Id}'");
            if (!NodeTypes.All.Contains(n.Type)) errors.Add($"Node '{n.Id}': unknown type '{n.Type}'");
        }
        if (def.Find(def.Start) is null) errors.Add($"Start node '{def.Start}' not found");
        foreach (var n in def.Nodes)
        {
            if (n.Next is not null && !ids.Contains(n.Next)) errors.Add($"Node '{n.Id}': next '{n.Next}' not found");
            if (n.Else is not null && !ids.Contains(n.Else)) errors.Add($"Node '{n.Id}': else '{n.Else}' not found");
            if (n.Type != NodeTypes.End && n.Next is null) errors.Add($"Node '{n.Id}' must have a next node (use an 'end' node to finish)");
            switch (n.Type)
            {
                case NodeTypes.Condition when n.Str("field") is null || n.Str("op") is null: errors.Add($"Node '{n.Id}': condition requires field and op"); break;
                case NodeTypes.Delay when (n.Int("minutes") ?? 0) <= 0 && (n.Int("hours") ?? 0) <= 0 && (n.Int("days") ?? 0) <= 0: errors.Add($"Node '{n.Id}': delay requires minutes, hours or days > 0"); break;
                case NodeTypes.SendEmail or NodeTypes.SendSms or NodeTypes.SendZalo when n.Str("to") is null || n.Str("template") is null: errors.Add($"Node '{n.Id}': message node requires 'to' and 'template'"); break;
                case NodeTypes.CreateTask when n.Str("title") is null: errors.Add($"Node '{n.Id}': create_task requires title"); break;
                case NodeTypes.Notify when n.Str("title") is null: errors.Add($"Node '{n.Id}': notify requires title"); break;
                case NodeTypes.UpdateField when n.Str("field") is null: errors.Add($"Node '{n.Id}': update_field requires field"); break;
                case NodeTypes.Webhook when !Uri.TryCreate(n.Str("url"), UriKind.Absolute, out var u) || u.Scheme != "https": errors.Add($"Node '{n.Id}': webhook requires an https url"); break;
                case NodeTypes.AiGenerate when n.Str("prompt") is null || n.Str("outputKey") is null: errors.Add($"Node '{n.Id}': ai_generate requires prompt and outputKey"); break;
            }
        }
        if (errors.Count == 0 && HasCycleWithoutDelay(def)) errors.Add("Workflow contains a loop without a delay node (infinite loop protection)");
        return errors;
    }

    private static bool HasCycleWithoutDelay(WorkflowDefinition def)
    {
        var state = new Dictionary<string, int>();
        bool Visit(string id)
        {
            var node = def.Find(id)!;
            if (node.Type == NodeTypes.Delay) return false; // delays break immediate loops
            if (state.TryGetValue(id, out var s)) return s == 1;
            state[id] = 1;
            foreach (var nx in new[] { node.Next, node.Else }.Where(x => x is not null))
                if (Visit(nx!)) return true;
            state[id] = 2;
            return false;
        }
        return def.Nodes.Any(n => Visit(n.Id));
    }
}

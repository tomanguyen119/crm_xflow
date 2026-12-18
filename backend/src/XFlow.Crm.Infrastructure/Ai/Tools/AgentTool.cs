using System.Globalization;
using System.Text.Json;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>Context of one tool execution. Tools always run as the calling user (scoped ICurrentUser of the request).</summary>
public sealed record AgentToolContext(long ConversationId, string AgentType, Guid TurnId, long ToolCallId, string ToolUseId);

/// <summary>Result of a tool: <see cref="Data"/> is serialised to JSON for the model; <see cref="Records"/> are the CRM records it
/// returned (the only records an answer may cite); <see cref="Summary"/> is stored with the tool call for the audit trail.</summary>
public sealed record AgentToolResult(object Data, string Summary, IReadOnlyList<RecordRef> Records, bool IsError = false)
{
    public static AgentToolResult Error(string message) => new(new { error = message }, message, Array.Empty<RecordRef>(), true);
}

/// <summary>
/// A read (or proposal) function the model can call. Implementations call the existing module services so the caller's
/// permissions and data scope apply exactly as in the UI.
/// </summary>
public interface IAgentTool
{
    string Name { get; }
    string Description { get; }
    JsonElement InputSchema { get; }
    /// <summary>Agent types that offer this tool.</summary>
    IReadOnlyCollection<string> Agents { get; }
    /// <summary>All of these permissions are required; without them the tool is not offered and refuses to run.</summary>
    IReadOnlyCollection<string> RequiredPermissions { get; }
    Task<AgentToolResult> ExecuteAsync(ToolArgs args, AgentToolContext ctx, CancellationToken ct);
}

public abstract class AgentToolBase : IAgentTool
{
    protected static readonly string[] AllAgents = AgentTypes.All;
    private JsonElement? _schema;

    public abstract string Name { get; }
    public abstract string Description { get; }
    protected abstract string SchemaJson { get; }
    public JsonElement InputSchema => _schema ??= JsonDocument.Parse(SchemaJson).RootElement.Clone();
    public abstract IReadOnlyCollection<string> Agents { get; }
    public abstract IReadOnlyCollection<string> RequiredPermissions { get; }
    public abstract Task<AgentToolResult> ExecuteAsync(ToolArgs args, AgentToolContext ctx, CancellationToken ct);

    protected static int Limit(ToolArgs a, int def = 20, int max = 50) => a.Int("limit", 1, max) ?? def;
}

/// <summary>Invalid tool arguments; returned to the model as an is_error tool_result so it can correct the call.</summary>
public sealed class ToolArgumentException : Exception
{
    public ToolArgumentException(string message) : base(message) { }
}

/// <summary>Typed, validated access to the model-provided tool input.</summary>
public sealed class ToolArgs
{
    private readonly JsonElement _input;
    public ToolArgs(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) throw new ToolArgumentException("Tool input must be a JSON object.");
        _input = input;
    }

    public JsonElement Raw => _input;

    private JsonElement? Get(string name) =>
        _input.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? v : null;

    public string? String(string name, int maxLength = 500)
    {
        if (Get(name) is not { } v) return null;
        if (v.ValueKind != JsonValueKind.String) throw new ToolArgumentException($"'{name}' must be a string.");
        var s = v.GetString()!.Trim();
        if (s.Length == 0) return null;
        if (s.Length > maxLength) throw new ToolArgumentException($"'{name}' must be at most {maxLength} characters.");
        return s;
    }

    public string RequiredString(string name, int maxLength = 500) =>
        String(name, maxLength) ?? throw new ToolArgumentException($"'{name}' is required.");

    public string? Code(string name, IReadOnlyCollection<string> allowed)
    {
        var s = String(name, 50)?.ToUpperInvariant();
        if (s is null) return null;
        if (!allowed.Contains(s)) throw new ToolArgumentException($"'{name}' must be one of: {string.Join(", ", allowed)}.");
        return s;
    }

    public string RequiredCode(string name, IReadOnlyCollection<string> allowed) =>
        Code(name, allowed) ?? throw new ToolArgumentException($"'{name}' is required ({string.Join(", ", allowed)}).");

    public long? Long(string name)
    {
        if (Get(name) is not { } v) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n > 0) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) && p > 0) return p;
        throw new ToolArgumentException($"'{name}' must be a positive integer id.");
    }

    public long RequiredLong(string name) => Long(name) ?? throw new ToolArgumentException($"'{name}' is required.");

    public int? Int(string name, int min, int max)
    {
        if (Get(name) is not { } v) return null;
        int n;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) n = i;
        else if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)) n = p;
        else throw new ToolArgumentException($"'{name}' must be an integer.");
        if (n < min || n > max) throw new ToolArgumentException($"'{name}' must be between {min} and {max}.");
        return n;
    }

    public bool? Bool(string name)
    {
        if (Get(name) is not { } v) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ToolArgumentException($"'{name}' must be true or false.")
        };
    }

    public DateTime? Date(string name)
    {
        var s = String(name, 40);
        if (s is null) return null;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d))
            return DateTime.SpecifyKind(d, DateTimeKind.Utc);
        throw new ToolArgumentException($"'{name}' must be an ISO date (yyyy-MM-dd) or date-time.");
    }

    public IReadOnlyDictionary<string, string> StringMap(string name, int maxEntries = 30, int maxValueLength = 2000)
    {
        if (Get(name) is not { } v) return new Dictionary<string, string>();
        if (v.ValueKind != JsonValueKind.Object) throw new ToolArgumentException($"'{name}' must be an object of string values.");
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in v.EnumerateObject())
        {
            if (d.Count >= maxEntries) throw new ToolArgumentException($"'{name}' may contain at most {maxEntries} entries.");
            var s = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString() ?? "",
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                _ => throw new ToolArgumentException($"'{name}.{p.Name}' must be a string.")
            };
            if (s.Length > maxValueLength) throw new ToolArgumentException($"'{name}.{p.Name}' is too long.");
            d[p.Name] = s;
        }
        return d;
    }
}

/// <summary>Resolves the tools an agent offers to the current user.</summary>
public sealed class AgentToolRegistry
{
    private readonly IReadOnlyList<IAgentTool> _tools;
    public AgentToolRegistry(IEnumerable<IAgentTool> tools)
    {
        _tools = tools.ToList();
        var dup = _tools.GroupBy(t => t.Name).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) throw new InvalidOperationException($"Duplicate agent tool name '{dup.Key}'");
    }

    public IReadOnlyList<IAgentTool> All => _tools;

    public IReadOnlyList<IAgentTool> For(string agentType, ICurrentUser user) =>
        _tools.Where(t => t.Agents.Contains(agentType) && t.RequiredPermissions.All(user.Has)).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
}

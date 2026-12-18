using System.Text.Json;

namespace XFlow.Crm.Core.Ai;

// Provider-neutral contract for a tool-using chat model. Shapes follow the Anthropic Messages API: message content is a JSON
// array of content blocks (text, tool_use, tool_result, thinking, ...) and is replayed unchanged on later requests.

/// <summary>One conversation message. <see cref="Role"/> is "user" or "assistant"; <see cref="Content"/> is a JSON array of blocks.</summary>
public sealed record AiChatMessage(string Role, JsonElement Content);

/// <summary>A client tool the model may call. <see cref="InputSchema"/> is a JSON Schema object.</summary>
public sealed record AiToolDefinition(string Name, string Description, JsonElement InputSchema);

public sealed record AiChatRequest(string System, IReadOnlyList<AiChatMessage> Messages, IReadOnlyList<AiToolDefinition> Tools, int MaxTokens);

public sealed record AiUsage(int InputTokens, int OutputTokens, int CacheReadTokens = 0, int CacheWriteTokens = 0)
{
    public int Total => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
}

public sealed record AiToolUse(string Id, string Name, JsonElement Input);

public sealed record AiChatResponse(string StopReason, JsonElement Content, AiUsage Usage, string Model, string? RefusalCategory = null)
{
    public IReadOnlyList<AiToolUse> ToolUses => Blocks("tool_use")
        .Select(b => new AiToolUse(b.GetProperty("id").GetString() ?? "", b.GetProperty("name").GetString() ?? "",
            b.TryGetProperty("input", out var i) ? i.Clone() : JsonDocument.Parse("{}").RootElement.Clone()))
        .ToList();

    public string Text => string.Join("\n\n", Blocks("text")
        .Select(b => b.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "")
        .Where(s => s.Length > 0)).Trim();

    private IEnumerable<JsonElement> Blocks(string type) => Content.ValueKind != JsonValueKind.Array
        ? Enumerable.Empty<JsonElement>()
        : Content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("type", out var t) && t.GetString() == type);
}

public interface IAiChatClient
{
    /// <summary>Sends one Messages API request. Throws <see cref="AiProviderException"/> on transport/API errors and
    /// <see cref="Automation.AiNotConfiguredException"/> when no provider is configured.</summary>
    Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken ct = default);

    /// <summary>Whether a provider is configured, checked before a turn starts so that "not configured" is reported before any work.</summary>
    Task<bool> IsConfiguredAsync(CancellationToken ct = default);
}

/// <summary>The model provider failed (HTTP error, timeout, malformed response).</summary>
public sealed class AiProviderException : Exception
{
    public AiProviderException(string message, int? statusCode = null, Exception? inner = null) : base(message, inner) => StatusCode = statusCode;
    public int? StatusCode { get; }
}

/// <summary>Per-million-token prices for one model (configuration; null price = cost unknown).</summary>
public sealed class AiModelPricing
{
    public decimal InputPerMTok { get; set; }
    public decimal OutputPerMTok { get; set; }
    public decimal? CacheReadPerMTok { get; set; }
    public decimal? CacheWritePerMTok { get; set; }

    public decimal Cost(AiUsage u) =>
        Math.Round((u.InputTokens * InputPerMTok + u.OutputTokens * OutputPerMTok
                    + u.CacheReadTokens * (CacheReadPerMTok ?? InputPerMTok) + u.CacheWriteTokens * (CacheWritePerMTok ?? InputPerMTok)) / 1_000_000m, 6);
}

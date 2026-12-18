namespace XFlow.Crm.Core.Automation;

public sealed record AiTextRequest(string Prompt, string? System = null, int MaxTokens = 1024);

public sealed record AiTextResult(string Text, string Model, int? InputTokens, int? OutputTokens);

/// <summary>Thrown when the AI provider is not configured (settings key <c>ai</c>).</summary>
public sealed class AiNotConfiguredException : Exception
{
    public AiNotConfiguredException(string message) : base(message) { }
}

/// <summary>Text generation used by the ai_generate workflow node. Default implementation: Anthropic Messages API.</summary>
public interface IAiTextGenerator
{
    Task<AiTextResult> GenerateAsync(AiTextRequest request, CancellationToken ct = default);
}

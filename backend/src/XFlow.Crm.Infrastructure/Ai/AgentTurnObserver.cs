namespace XFlow.Crm.Infrastructure.Ai;

/// <summary>Progress phases reported while a turn runs (the SSE endpoint sends them as <c>status</c> events).</summary>
public static class TurnPhases
{
    /// <summary>Before each model call.</summary>
    public const string Thinking = "thinking";
    /// <summary>Before each tool runs.</summary>
    public const string Tool = "tool";
    /// <summary>Before the grounding check of a text answer.</summary>
    public const string Verifying = "verifying";
    /// <summary>Before the corrective model call that follows an ungrounded answer (BLOCK mode).</summary>
    public const string Retrying = "retrying";
}

/// <summary>
/// Observer of a running agent turn. Both the JSON and the streaming endpoint run the same turn logic; only the streaming one passes an
/// observer. The final answer text is deliberately not reported token by token: it must pass the grounding gate first.
/// </summary>
public interface IAgentTurnObserver
{
    /// <summary>Every check that can reject the request has passed; work (and model calls) starts now.</summary>
    Task StartedAsync(CancellationToken ct);
    Task StatusAsync(string phase, string? tool, CancellationToken ct);
    Task ToolResultAsync(string tool, bool isError, int recordCount, CancellationToken ct);
}

public sealed class NullTurnObserver : IAgentTurnObserver
{
    public static readonly NullTurnObserver Instance = new();
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StatusAsync(string phase, string? tool, CancellationToken ct) => Task.CompletedTask;
    public Task ToolResultAsync(string tool, bool isError, int recordCount, CancellationToken ct) => Task.CompletedTask;
}

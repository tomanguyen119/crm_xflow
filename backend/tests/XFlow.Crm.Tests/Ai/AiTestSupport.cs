using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Automation;
using XFlow.Crm.Tests.Crm;

namespace XFlow.Crm.Tests.Ai;

/// <summary>
/// A scripted stand-in for the Anthropic Messages API: each call dequeues the next step, which may inspect the request
/// (e.g. to read tool results). Every request is recorded. No network is used.
/// </summary>
public sealed class ScriptedAiChatClient : IAiChatClient
{
    private readonly ConcurrentQueue<Func<AiChatRequest, AiChatResponse>> _steps = new();
    public List<AiChatRequest> Requests { get; } = new();
    public const string Model = "claude-sonnet-5-5";

    /// <summary>What <see cref="IsConfiguredAsync"/> reports (the real client checks the provider settings).</summary>
    public bool Configured { get; set; } = true;

    public void Reset() { _steps.Clear(); lock (Requests) Requests.Clear(); Configured = true; }
    public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(Configured);
    public void Enqueue(Func<AiChatRequest, AiChatResponse> step) => _steps.Enqueue(step);
    public void Enqueue(AiChatResponse response) => _steps.Enqueue(_ => response);

    public Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken ct = default)
    {
        // snapshot: the caller keeps appending to its message list after the call
        var snapshot = request with { Messages = request.Messages.ToList() };
        lock (Requests) Requests.Add(snapshot);
        if (!_steps.TryDequeue(out var step)) throw new InvalidOperationException("The scripted AI client has no response left for this request.");
        return Task.FromResult(step(snapshot));
    }

    // ---- response builders (Anthropic content-block shapes)
    public static AiChatResponse ToolUse(params (string Name, object Input)[] calls) => ToolUseWithUsage(new AiUsage(1200, 80), calls);

    public static AiChatResponse ToolUseWithUsage(AiUsage usage, params (string Name, object Input)[] calls)
    {
        var blocks = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "Let me look that up." } };
        foreach (var (name, input) in calls)
            blocks.Add(new JsonObject
            {
                ["type"] = "tool_use", ["id"] = "toolu_" + Guid.NewGuid().ToString("N")[..20], ["name"] = name,
                ["input"] = JsonSerializer.SerializeToNode(input)
            });
        return new AiChatResponse(StopReasons.ToolUse, Element(blocks), usage, Model);
    }

    public static AiChatResponse Answer(string text, int inputTokens = 1500, int outputTokens = 120) =>
        new(StopReasons.EndTurn, Element(new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } }), new AiUsage(inputTokens, outputTokens), Model);

    public static AiChatResponse Refusal(string category) =>
        new(StopReasons.Refusal, Element(new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "" } }), new AiUsage(900, 3), Model, category);

    private static JsonElement Element(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();

    /// <summary>tool_result blocks of the last user message of a request.</summary>
    public static IReadOnlyList<JsonElement> ToolResults(AiChatRequest r) =>
        r.Messages[^1].Content.EnumerateArray().Where(b => b.GetProperty("type").GetString() == "tool_result").ToList();

    public static string ResultText(JsonElement toolResult) => toolResult.GetProperty("content").GetString() ?? "";
    public static bool IsError(JsonElement toolResult) => toolResult.TryGetProperty("is_error", out var e) && e.GetBoolean();
}

/// <summary>CrmFactory (real DB, notification writer) with the scripted model client instead of Anthropic.</summary>
public class AiFactory : CrmFactory
{
    public ScriptedAiChatClient Ai { get; } = new();
    public StubEmailProvider Email { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAiChatClient>();
            s.AddSingleton<IAiChatClient>(Ai);
            s.RemoveAll<IEmailProvider>();
            s.AddSingleton<IEmailProvider>(Email);
        });
    }

    /// <summary>Runs the outbox dispatcher once, as the background worker would.</summary>
    public async Task<int> DispatchAsync()
    {
        await using var scope = ActorScope.Create(Services, ActorScope.Automation);
        return await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync();
    }
}

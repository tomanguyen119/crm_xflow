using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Ai;

/// <summary>
/// <see cref="IAiChatClient"/> over the Anthropic Messages API with client tools (POST {baseUrl}/v1/messages). Uses the same
/// provider settings as <see cref="AnthropicTextGenerator"/> (core.Settings key <c>ai</c>: encrypted apiKey, model, baseUrl,
/// fallbacks, timeoutSeconds) – there is no second key store. tool_choice stays "auto"; top-level automatic prompt caching is on;
/// the server-side refusal fallback is enabled unless <c>fallbacks</c> is "none". The caller runs the tool loop.
/// </summary>
public sealed class AnthropicChatClient : IAiChatClient
{
    public const string HttpClientName = "anthropic-agents";
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<AnthropicChatClient> _log;

    public AnthropicChatClient(IProviderSettingsStore settings, IHttpClientFactory http, ILogger<AnthropicChatClient> log)
    { _settings = settings; _http = http; _log = log; }

    public async Task<bool> IsConfiguredAsync(CancellationToken ct = default) =>
        ProviderSchemas.Ai.IsConfigured(await _settings.GetAsync(ProviderSchemas.Ai, ct));

    public async Task<AiChatResponse> CompleteAsync(AiChatRequest request, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Ai, ct);
        if (!ProviderSchemas.Ai.IsConfigured(s))
            throw new AiNotConfiguredException("AI provider is not configured: set the Anthropic API key in settings 'ai' (Automation > Providers > AI)");
        var model = s["model"] ?? "claude-sonnet-5-5";
        var useFallback = !string.Equals(s["fallbacks"], "none", StringComparison.OrdinalIgnoreCase);

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = request.MaxTokens,
            ["system"] = request.System,
            ["messages"] = new JsonArray(request.Messages.Select(m => (JsonNode)new JsonObject
            {
                ["role"] = m.Role,
                ["content"] = JsonNode.Parse(m.Content.GetRawText())
            }).ToArray()),
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
        };
        if (request.Tools.Count > 0)
            body["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["input_schema"] = JsonNode.Parse(t.InputSchema.GetRawText())
            }).ToArray());
        if (useFallback) body["fallbacks"] = "default";

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{(s["baseUrl"] ?? "https://api.anthropic.com").TrimEnd('/')}/v1/messages")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-api-key", s["apiKey"]);
        req.Headers.Add("anthropic-version", AnthropicTextGenerator.ApiVersion);
        if (useFallback) req.Headers.Add("anthropic-beta", AnthropicTextGenerator.FallbackBeta);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(int.TryParse(s["timeoutSeconds"], out var to) ? Math.Max(to, 30) : 120));
        HttpResponseMessage res;
        string json;
        try
        {
            res = await _http.CreateClient(HttpClientName).SendAsync(req, cts.Token);
            json = await res.Content.ReadAsStringAsync(cts.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            Foundation.CrmTelemetry.RecordAiError("chat");
            throw new AiProviderException("The AI provider did not answer in time.", null, ex);
        }
        catch (HttpRequestException ex)
        {
            Foundation.CrmTelemetry.RecordAiError("chat");
            throw new AiProviderException("The AI provider could not be reached: " + ex.Message, null, ex);
        }
        using (res)
        {
            if (!res.IsSuccessStatusCode)
            {
                var msg = TryError(json) ?? json[..Math.Min(json.Length, 300)];
                _log.LogWarning("Anthropic API returned {Status}: {Message}", (int)res.StatusCode, msg);
                Foundation.CrmTelemetry.RecordAiError("chat");
                throw new AiProviderException($"Anthropic API {(int)res.StatusCode}: {msg}", (int)res.StatusCode);
            }
        }
        var parsed = Parse(json, model);
        Foundation.CrmTelemetry.RecordAiUsage("chat", parsed.Model, parsed.Usage.InputTokens, parsed.Usage.OutputTokens,
            parsed.Usage.CacheReadTokens, parsed.Usage.CacheWriteTokens);
        return parsed;
    }

    /// <summary>Parses a Messages API response body.</summary>
    public static AiChatResponse Parse(string json, string requestedModel)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var stop = root.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String ? sr.GetString()! : StopReasons.EndTurn;
            var content = root.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array ? c.Clone() : JsonDocument.Parse("[]").RootElement.Clone();
            int U(JsonElement u, string name) => u.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            var usage = root.TryGetProperty("usage", out var us)
                ? new AiUsage(U(us, "input_tokens"), U(us, "output_tokens"), U(us, "cache_read_input_tokens"), U(us, "cache_creation_input_tokens"))
                : new AiUsage(0, 0);
            string? category = null;
            if (root.TryGetProperty("stop_details", out var sd) && sd.ValueKind == JsonValueKind.Object && sd.TryGetProperty("category", out var cat)
                && cat.ValueKind == JsonValueKind.String)
                category = cat.GetString();
            var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : requestedModel;
            return new AiChatResponse(stop, content, usage, model, category);
        }
        catch (JsonException ex)
        {
            throw new AiProviderException("The AI provider returned a malformed response.", null, ex);
        }
    }

    private static string? TryError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}

using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>
/// <see cref="IAiTextGenerator"/> over the Anthropic Messages API (POST {baseUrl}/v1/messages). Settings key <c>ai</c>:
/// apiKey (encrypted), model (default claude-sonnet-5-5), baseUrl, maxTokens, fallbacks ("default" enables the server-side
/// refusal fallback, "none" disables it), timeoutSeconds. Not configured → <see cref="AiNotConfiguredException"/>.
/// </summary>
public sealed class AnthropicTextGenerator : IAiTextGenerator
{
    public const string HttpClientName = "anthropic";
    public const string ApiVersion = "2026-10-21";
    public const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;

    public AnthropicTextGenerator(IProviderSettingsStore settings, IHttpClientFactory http) { _settings = settings; _http = http; }

    public async Task<AiTextResult> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Ai, ct);
        if (!ProviderSchemas.Ai.IsConfigured(s))
            throw new AiNotConfiguredException("AI provider is not configured: set the Anthropic API key in settings 'ai' (Automation > Providers > AI)");
        var model = s["model"] ?? "claude-sonnet-5-5";
        var maxTokens = Math.Min(request.MaxTokens, int.TryParse(s["maxTokens"], out var cap) ? Math.Max(cap, 16) : 16000);
        var useFallback = !string.Equals(s["fallbacks"], "none", StringComparison.OrdinalIgnoreCase);

        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["messages"] = new[] { new { role = "user", content = request.Prompt } },
        };
        if (!string.IsNullOrWhiteSpace(request.System)) body["system"] = request.System;
        if (useFallback) body["fallbacks"] = "default";

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{(s["baseUrl"] ?? "https://api.anthropic.com").TrimEnd('/')}/v1/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-api-key", s["apiKey"]);
        req.Headers.Add("anthropic-version", ApiVersion);
        if (useFallback) req.Headers.Add("anthropic-beta", FallbackBeta);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(int.TryParse(s["timeoutSeconds"], out var to) ? to : 60));
        using var res = await _http.CreateClient(HttpClientName).SendAsync(req, cts.Token);
        var json = await res.Content.ReadAsStringAsync(cts.Token);
        if (!res.IsSuccessStatusCode)
        {
            Foundation.CrmTelemetry.RecordAiError("text");
            var msg = TryError(json) ?? "unexpected response";
            throw new HttpRequestException($"Anthropic API {(int)res.StatusCode}: {msg}", null, res.StatusCode);
        }
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var stop = root.TryGetProperty("stop_reason", out var sr) ? sr.GetString() : null;
        if (stop == "refusal") throw new InvalidOperationException("The AI model declined this request (stop_reason=refusal)");
        var text = new StringBuilder();
        if (root.TryGetProperty("content", out var content))
            foreach (var block in content.EnumerateArray())
                if (block.TryGetProperty("type", out var t) && t.GetString() == "text" && block.TryGetProperty("text", out var tx))
                    text.Append(tx.GetString());
        int? inTok = null, outTok = null;
        if (root.TryGetProperty("usage", out var usage))
        {
            if (usage.TryGetProperty("input_tokens", out var i)) inTok = i.GetInt32();
            if (usage.TryGetProperty("output_tokens", out var o)) outTok = o.GetInt32();
        }
        var servedModel = root.TryGetProperty("model", out var m) ? m.GetString() ?? model : model;
        Foundation.CrmTelemetry.RecordAiUsage("text", servedModel, inTok ?? 0, outTok ?? 0);
        return new AiTextResult(text.ToString().Trim(), servedModel, inTok, outTok);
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

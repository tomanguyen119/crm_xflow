using System.Globalization;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Ai;

/// <summary>Configuration section <c>Ai:Agents</c> (defaults; ai.settings.manage can override them in core.Settings key <c>ai.agents</c>).</summary>
public sealed class AiAgentOptions
{
    /// <summary>Tokens (input + output + cache) one user may consume per UTC day across all agents.</summary>
    public int DailyTokenBudgetPerUser { get; set; } = 200_000;
    /// <summary>Tokens all users together may consume per UTC day (0 = no organisation-wide cap).</summary>
    public int DailyTokenBudgetOrg { get; set; } = 2_000_000;
    /// <summary>BLOCK (default): an answer with figures/citations not backed by tool results gets one corrective retry and is withheld
    /// if still ungrounded. WARN: the answer is shown and the unverified items are only flagged.</summary>
    public string GroundingMode { get; set; } = GroundingModes.Block;
    /// <summary>Maximum model calls per user question (each tool round trip is one call).</summary>
    public int MaxToolIterations { get; set; } = 8;
    /// <summary>max_tokens of each model response.</summary>
    public int MaxTokensPerResponse { get; set; } = 8000;
    /// <summary>Tool results longer than this are truncated before they are sent to the model.</summary>
    public int ToolResultMaxChars { get; set; } = 24_000;
    /// <summary>A conversation is closed for new questions after this many stored messages (history is never trimmed).</summary>
    public int MaxMessagesPerConversation { get; set; } = 400;
    /// <summary>Per-model prices (USD per million tokens) used to record cost. Unknown model → cost not recorded.</summary>
    public Dictionary<string, AiModelPricing> Pricing { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public AiDigestOptions Digest { get; set; } = new();
}

/// <summary><c>Ai:Agents:Digest</c> – the daily management digest (runs only when Workers:Enabled and Enabled are both true).</summary>
public sealed class AiDigestOptions
{
    public bool Enabled { get; set; }
    /// <summary>Hour (UTC) after which the digest for the current day is generated.</summary>
    public int HourUtc { get; set; } = 1;
}

/// <summary>Effective agent policy: configuration defaults overridden by the stored <c>ai.agents</c> settings.</summary>
public sealed record AgentPolicy(int DailyTokenBudgetPerUser, int MaxToolIterations, int MaxTokensPerResponse, bool DigestEnabled, int DailyTokenBudgetOrg,
    string GroundingMode);

public static class GroundingModes
{
    public const string Block = "BLOCK", Warn = "WARN";
    public static readonly string[] All = { Block, Warn };

    public static string? Normalize(string? value)
    {
        var v = value?.Trim().ToUpperInvariant();
        return v is not null && All.Contains(v) ? v : null;
    }
}

public sealed class AgentPolicyStore
{
    public static readonly ProviderSchema Schema = new("AI_AGENTS", "ai.agents", "XFLOW", new ProviderField[]
    {
        new("dailyTokenBudgetPerUser", false, false), new("maxToolIterations", false, false), new("maxTokensPerResponse", false, false),
        new("digestEnabled", false, false), new("dailyTokenBudgetOrg", false, false), new("groundingMode", false, false),
    });

    private readonly IProviderSettingsStore _settings;
    private readonly AiAgentOptions _opt;

    public AgentPolicyStore(IProviderSettingsStore settings, AiAgentOptions opt) { _settings = settings; _opt = opt; }

    public async Task<AgentPolicy> GetAsync(CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(Schema, ct);
        int I(string k, int d) => int.TryParse(s.GetValueOrDefault(k), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : d;
        var digest = bool.TryParse(s.GetValueOrDefault("digestEnabled"), out var de) ? de : _opt.Digest.Enabled;
        return new AgentPolicy(I("dailyTokenBudgetPerUser", _opt.DailyTokenBudgetPerUser), I("maxToolIterations", _opt.MaxToolIterations),
            I("maxTokensPerResponse", _opt.MaxTokensPerResponse), digest, I("dailyTokenBudgetOrg", _opt.DailyTokenBudgetOrg),
            GroundingModes.Normalize(s.GetValueOrDefault("groundingMode")) ?? GroundingModes.Normalize(_opt.GroundingMode) ?? GroundingModes.Block);
    }

    public async Task<AgentPolicy> SaveAsync(AgentPolicyInput input, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.DailyTokenBudgetPerUser is < 1000 or > 100_000_000) errors["dailyTokenBudgetPerUser"] = new[] { "Must be 1,000..100,000,000 tokens." };
        if (input.MaxToolIterations is < 1 or > 25) errors["maxToolIterations"] = new[] { "Must be 1..25." };
        if (input.MaxTokensPerResponse is < 256 or > 64000) errors["maxTokensPerResponse"] = new[] { "Must be 256..64000." };
        if (input.DailyTokenBudgetOrg is { } org && org != 0 && org is < 10_000 or > 1_000_000_000)
            errors["dailyTokenBudgetOrg"] = new[] { "Must be 0 (no organisation cap) or 10,000..1,000,000,000 tokens." };
        var grounding = input.GroundingMode is null ? null : GroundingModes.Normalize(input.GroundingMode);
        if (input.GroundingMode is not null && grounding is null) errors["groundingMode"] = new[] { "Must be BLOCK or WARN." };
        if (errors.Count > 0) throw new ValidationException("Invalid AI agent settings", errors);
        var values = new Dictionary<string, string?>();
        if (input.DailyTokenBudgetPerUser is { } b) values["dailyTokenBudgetPerUser"] = b.ToString(CultureInfo.InvariantCulture);
        if (input.MaxToolIterations is { } m) values["maxToolIterations"] = m.ToString(CultureInfo.InvariantCulture);
        if (input.MaxTokensPerResponse is { } t) values["maxTokensPerResponse"] = t.ToString(CultureInfo.InvariantCulture);
        if (input.DigestEnabled is { } d) values["digestEnabled"] = d ? "true" : "false";
        if (input.DailyTokenBudgetOrg is { } o) values["dailyTokenBudgetOrg"] = o.ToString(CultureInfo.InvariantCulture);
        if (grounding is not null) values["groundingMode"] = grounding;
        if (values.Count > 0) await _settings.SaveAsync(Schema, values, canChangeEndpoints: false, ct); // policy schema has no endpoint fields
        return await GetAsync(ct);
    }

    public AiModelPricing? PricingFor(string? model) =>
        model is not null && _opt.Pricing.TryGetValue(model, out var p) ? p : null;
}

public sealed record AgentPolicyInput(int? DailyTokenBudgetPerUser, int? MaxToolIterations, int? MaxTokensPerResponse, bool? DigestEnabled,
    int? DailyTokenBudgetOrg = null, string? GroundingMode = null);

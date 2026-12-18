using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

public static class EmailAiActions
{
    public const string Generate = "GENERATE", Rewrite = "REWRITE", Shorten = "SHORTEN", Translate = "TRANSLATE";
    public static readonly string[] All = { Generate, Rewrite, Shorten, Translate };
}

public sealed class EmailAiInput
{
    /// <summary>GENERATE / REWRITE / SHORTEN / TRANSLATE.</summary>
    public string? Action { get; set; }
    /// <summary>Language of the current content (vi / en); TRANSLATE produces the other one.</summary>
    public string? Language { get; set; }
    public string? Subject { get; set; }
    /// <summary>Text of the designer's text blocks (or the selected one), in order; formatting **bold**, [label](url) and {{fields}} are preserved.</summary>
    public List<string>? Texts { get; set; }
    /// <summary>GENERATE: what the email is about (audience, offer, call to action).</summary>
    public string? Brief { get; set; }
    public string? ProductLine { get; set; }
    public string? Purpose { get; set; }
    /// <summary>Optional template id (recorded with the usage).</summary>
    public long? TemplateId { get; set; }
}

public sealed record EmailAiResult(string Subject, IReadOnlyList<string> Texts, string Language, string Model, int? InputTokens, int? OutputTokens);

public sealed record EmailAiStatus(bool Configured, string? BlockedReason);

/// <summary>
/// AI help in the email template editor: generate / rewrite / shorten / translate (vi↔en) the subject and text blocks with the configured
/// Anthropic model (<see cref="IAiTextGenerator"/>). Calls are checked against the organisation's daily AI budget and recorded in the AI usage
/// ledger (source EMAIL_TEMPLATE). Merge fields ({{...}}) and links are kept; the answer is validated before it is returned.
/// </summary>
public sealed class EmailAiComposer
{
    public const string LedgerSource = "EMAIL_TEMPLATE";
    private readonly IAiTextGenerator _ai;
    private readonly AiUsageLedger _ledger;
    private readonly IProviderSettingsStore _settings;
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<EmailAiComposer> _log;

    public EmailAiComposer(IAiTextGenerator ai, AiUsageLedger ledger, IProviderSettingsStore settings, IDbConnectionFactory db, IAuditWriter audit,
        ICurrentUser user, ILogger<EmailAiComposer> log)
    { _ai = ai; _ledger = ledger; _settings = settings; _db = db; _audit = audit; _user = user; _log = log; }

    public async Task<EmailAiStatus> StatusAsync(CancellationToken ct)
    {
        var configured = ProviderSchemas.Ai.IsConfigured(await _settings.GetAsync(ProviderSchemas.Ai, ct));
        return new EmailAiStatus(configured, configured ? await _ledger.OrgBudgetBlockReasonAsync(ct) : null);
    }

    public async Task<EmailAiResult> ComposeAsync(EmailAiInput input, CancellationToken ct)
    {
        var action = (input.Action ?? "").Trim().ToUpperInvariant();
        var lang = (input.Language ?? "vi").Trim().ToLowerInvariant();
        var e = new Dictionary<string, string[]>();
        if (!EmailAiActions.All.Contains(action)) e["action"] = new[] { "Action must be GENERATE, REWRITE, SHORTEN or TRANSLATE" };
        if (lang is not ("vi" or "en")) e["language"] = new[] { "Language must be vi or en" };
        var texts = (input.Texts ?? new List<string>()).Select(t => t ?? "").ToList();
        if (texts.Count > 30) e["texts"] = new[] { "At most 30 text blocks" };
        if (texts.Sum(t => t.Length) + (input.Subject?.Length ?? 0) > 20000) e["texts"] = new[] { "Content is too long for AI assistance (max 20,000 characters)" };
        if (action == EmailAiActions.Generate && string.IsNullOrWhiteSpace(input.Brief)) e["brief"] = new[] { "Describe the email to generate" };
        if (input.Brief is { Length: > 2000 }) e["brief"] = new[] { "Brief is too long (max 2000)" };
        if (action is EmailAiActions.Rewrite or EmailAiActions.Shorten or EmailAiActions.Translate && string.IsNullOrWhiteSpace(input.Subject) && texts.All(string.IsNullOrWhiteSpace))
            e["texts"] = new[] { "There is no content to work on" };
        if (input.ProductLine is not null && !ProductLines.All.Contains(input.ProductLine)) e["productLine"] = new[] { "Unknown product line" };
        if (e.Count > 0) throw new ValidationException("AI request is invalid", e);

        var status = await StatusAsync(ct);
        if (!status.Configured) throw new BusinessRuleException("ai_not_configured", "AI is not configured: an administrator must set the Anthropic API key (Providers > AI).");
        if (status.BlockedReason is not null) throw new BusinessRuleException("ai_budget_exceeded", status.BlockedReason);

        var target = action == EmailAiActions.Translate ? (lang == "vi" ? "en" : "vi") : lang;
        var (system, prompt) = BuildPrompt(action, lang, target, input.Subject, texts, input.Brief, input.ProductLine, input.Purpose);
        AiTextResult r;
        try { r = await _ai.GenerateAsync(new AiTextRequest(prompt, system, 4000), ct); }
        catch (AiNotConfiguredException ex) { throw new BusinessRuleException("ai_not_configured", ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "AI email {Action} failed for user {UserId}", action, _user.UserId);
            throw new BusinessRuleException("ai_request_failed", "The AI service did not answer. Try again later (details in the server log).");
        }
        await _ledger.RecordAsync(LedgerSource, r.Model, r.InputTokens, r.OutputTokens, input.TemplateId is null ? null : "MESSAGE_TEMPLATE", input.TemplateId, ct);

        var (subject, outTexts) = ParseAnswer(r.Text, action == EmailAiActions.Generate ? null : texts.Count);
        if (subject is null && outTexts is null)
            throw new BusinessRuleException("ai_invalid_answer", "The AI answer could not be used. Try again or rephrase the brief.");
        // merge fields must survive: the model may not drop or invent placeholders
        var before = Placeholders(string.Join("\n", texts.Append(input.Subject ?? "")));
        var after = Placeholders(string.Join("\n", (outTexts ?? new List<string>()).Append(subject ?? "")));
        var invented = after.Except(before).Where(p => action != EmailAiActions.Generate || !EmailDesigner.MergeFields.Any(f => f.Key == p)).ToList();
        if (invented.Count > 0)
            throw new BusinessRuleException("ai_invalid_answer", $"The AI answer used unknown merge fields ({string.Join(", ", invented)}). Try again.");

        await using (var c = await _db.OpenAsync(ct))
            await _audit.WriteAsync(c, null, "email_template.ai_" + action.ToLowerInvariant(), "MESSAGE_TEMPLATE", input.TemplateId, null,
                new { action, language = lang, target, model = r.Model, r.InputTokens, r.OutputTokens }, ct);
        return new EmailAiResult(subject ?? input.Subject ?? "", outTexts ?? texts, target, r.Model, r.InputTokens, r.OutputTokens);
    }

    public static (string System, string Prompt) BuildPrompt(string action, string lang, string target, string? subject, IReadOnlyList<string> texts,
        string? brief, string? productLine, string? purpose)
    {
        var langName = (string l) => l == "en" ? "English" : "Vietnamese (tiếng Việt, có dấu)";
        var system = "You write B2B emails for xFlow AI, a Vietnamese software company (products: xFlow AI CRM, HrOnline HR software, ConBase construction " +
                     "management, LandCore real-estate management). Write professionally, concise, polite, no exaggerated claims, no invented prices, dates, " +
                     "statistics, customer names or promises. Keep every merge field written as {{name}} exactly as given. Keep markdown **bold** and " +
                     "[label](url) links. Answer ONLY with a JSON object: {\"subject\": string, \"texts\": string[]} and nothing else.";
        var product = productLine is null ? "" : $"Product: {ProductLines.DisplayName(productLine)}.\n";
        var kind = purpose == "MARKETING" ? "a marketing email (the footer with the unsubscribe link is added separately)" : "a service / transactional email";
        var content = JsonSerializer.Serialize(new { subject = subject ?? "", texts });
        var prompt = action switch
        {
            EmailAiActions.Generate =>
                $"Write {kind} in {langName(target)}.\n{product}Brief: {brief}\n" +
                "Return a subject line (max 90 characters) and 2 to 6 paragraphs in \"texts\" (greeting first, one clear call to action, polite closing). " +
                "You may use these merge fields where useful: " + string.Join(", ", EmailDesigner.MergeFields.Where(f => f.Group is "contact" or "customer").Select(f => "{{" + f.Key + "}}")) + ".",
            EmailAiActions.Rewrite =>
                $"Rewrite this email in {langName(target)} to be clearer and more engaging while keeping its meaning and facts. {product}" +
                $"Return the same number of texts ({texts.Count}), in the same order.\nCurrent content (JSON): {content}",
            EmailAiActions.Shorten =>
                $"Shorten this email in {langName(target)} by about 40% while keeping every fact, merge field and link. {product}" +
                $"Return the same number of texts ({texts.Count}), in the same order.\nCurrent content (JSON): {content}",
            _ =>
                $"Translate this email from {langName(lang)} to {langName(target)}. Keep merge fields, links and formatting unchanged. " +
                $"Return the same number of texts ({texts.Count}), in the same order.\nCurrent content (JSON): {content}",
        };
        return (system, prompt);
    }

    /// <summary>Extracts {"subject", "texts"} from the model answer (tolerates prose or code fences around the JSON).</summary>
    public static (string? Subject, List<string>? Texts) ParseAnswer(string answer, int? expectedTexts)
    {
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)]);
            var r = doc.RootElement;
            var subject = r.TryGetProperty("subject", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()?.Trim() : null;
            if (subject is { Length: > 300 }) subject = subject[..300];
            List<string>? texts = null;
            if (r.TryGetProperty("texts", out var t) && t.ValueKind == JsonValueKind.Array)
                texts = t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim()).ToList();
            if (texts is not null && expectedTexts is { } n && texts.Count != n) texts = null;
            if (texts is not null && expectedTexts is null && (texts.Count == 0 || texts.Count > 12)) texts = null;
            return (string.IsNullOrWhiteSpace(subject) ? null : subject, texts);
        }
        catch (JsonException) { return (null, null); }
    }

    private static HashSet<string> Placeholders(string s) =>
        Regex.Matches(s, @"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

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

namespace XFlow.Crm.Infrastructure.Discovery;

public static class AiResearchStatuses
{
    public const string Done = "DONE", NotConfigured = "NOT_CONFIGURED", BudgetExceeded = "BUDGET_EXCEEDED", Failed = "FAILED",
        NoContent = "NO_CONTENT", InvalidAnswer = "INVALID_ANSWER";
}

/// <summary>A fact extracted by the AI, with the analysed page URL where it is stated.</summary>
public sealed record AiResearchFact(string Value, string SourceUrl);

/// <summary>Stored in discovery.Results.AiResearchJson.</summary>
public sealed record AiResearchData(
    IReadOnlyList<AiResearchFact> Products, AiResearchFact? Industry, AiResearchFact? CompanySize, IReadOnlyList<AiResearchFact> Needs,
    string FitLevel, string FitExplanation, string FitSourceUrl, string? Pitch, IReadOnlyList<string> SourceUrls, DateTime CollectedAt);

/// <summary>
/// Optional AI web research of a discovered company: an LLM pass (<see cref="IAiTextGenerator"/>, Anthropic) over the visible text of the
/// homepage the website analyser fetched. It extracts products / services, the industry, the company size only when the text states it,
/// likely software needs, a reasoned fit level (HIGH / MEDIUM / LOW) and a pitch. Every fact must cite the analysed URL: facts citing any
/// other URL are dropped, and contact data (phones, e-mails) is never taken from the model. Calls are checked against the organisation's
/// daily AI budget and recorded in the AI usage ledger (source DISCOVERY_RESEARCH). Without an AI provider the rule-based evaluation is
/// kept and the result says so (status NOT_CONFIGURED); nothing is invented.
/// </summary>
public sealed class DiscoveryAiResearcher
{
    public const string LedgerSource = "DISCOVERY_RESEARCH";
    public static readonly string[] FitLevels = { "HIGH", "MEDIUM", "LOW" };

    private readonly IDbConnectionFactory _db;
    private readonly IAiTextGenerator _ai;
    private readonly AiUsageLedger _ledger;
    private readonly IProviderSettingsStore _settings;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<DiscoveryAiResearcher> _log;

    public DiscoveryAiResearcher(IDbConnectionFactory db, IAiTextGenerator ai, AiUsageLedger ledger, IProviderSettingsStore settings, IAuditWriter audit,
        IClock clock, ILogger<DiscoveryAiResearcher> log)
    { _db = db; _ai = ai; _ledger = ledger; _settings = settings; _audit = audit; _clock = clock; _log = log; }

    /// <summary>(status, note) when the AI cannot be used now, otherwise null.</summary>
    public async Task<(string Status, string Note)?> UnavailableAsync(CancellationToken ct)
    {
        if (!ProviderSchemas.Ai.IsConfigured(await _settings.GetAsync(ProviderSchemas.Ai, ct)))
            return (AiResearchStatuses.NotConfigured, "AI chưa được cấu hình (Providers > AI): giữ kết quả phân tích theo quy tắc, không có nghiên cứu AI.");
        if (await _ledger.OrgBudgetBlockReasonAsync(ct) is { } reason) return (AiResearchStatuses.BudgetExceeded, reason);
        return null;
    }

    private sealed class Row
    {
        public long Id { get; set; } public string CompanyName { get; set; } = ""; public string? Website { get; set; } public string? WebsiteText { get; set; }
        public string? WebsiteTitle { get; set; } public string? WebsiteDescription { get; set; } public string? WebsiteCheckNote { get; set; }
        public bool WebsiteVerified { get; set; } public string ProductLine { get; set; } = ""; public string? SoftwareNeedsJson { get; set; }
    }

    /// <summary>Researches one stored result and saves the outcome (status, JSON, note). Returns the status.</summary>
    public async Task<string> ResearchAsync(long resultId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var r = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(@"
SELECT r.Id, r.CompanyName, r.Website, r.WebsiteText, r.WebsiteTitle, r.WebsiteDescription, r.WebsiteCheckNote, r.WebsiteVerified, c.ProductLine,
       c.SoftwareNeedsJson
FROM discovery.Results r JOIN discovery.Campaigns c ON c.Id = r.CampaignId WHERE r.Id = @resultId", new { resultId }, cancellationToken: ct))
            ?? throw new NotFoundException("Discovery result", resultId);

        string status; string? note = null; string? json = null; string? model = null;
        var page = PageUrl(r.Website);
        if (!r.WebsiteVerified || string.IsNullOrWhiteSpace(r.WebsiteText) || page is null)
        {
            status = AiResearchStatuses.NoContent;
            note = "Không có nội dung website đã phân tích để nghiên cứu" + (r.WebsiteCheckNote is null ? "" : $" ({r.WebsiteCheckNote})");
        }
        else if (await UnavailableAsync(ct) is { } blocked) (status, note) = blocked;
        else
        {
            var (system, prompt) = BuildPrompt(r.CompanyName, r.ProductLine, DiscoveryJson.List(r.SoftwareNeedsJson), page, r.WebsiteTitle, r.WebsiteDescription, r.WebsiteText!);
            try
            {
                var answer = await _ai.GenerateAsync(new AiTextRequest(prompt, system, 1500), ct);
                model = answer.Model;
                await _ledger.RecordAsync(LedgerSource, answer.Model, answer.InputTokens, answer.OutputTokens, "DISCOVERY_RESULT", resultId, ct);
                var data = Parse(answer.Text, page, _clock.UtcNow);
                if (data is null) { status = AiResearchStatuses.InvalidAnswer; note = "Câu trả lời của AI không đúng định dạng hoặc không trích dẫn trang đã phân tích; giữ kết quả theo quy tắc."; }
                else { status = AiResearchStatuses.Done; json = JsonSerializer.Serialize(data, JsonOpts); }
            }
            catch (AiNotConfiguredException ex) { status = AiResearchStatuses.NotConfigured; note = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _log.LogWarning(ex, "AI research of discovery result {Id} failed", resultId);
                status = AiResearchStatuses.Failed; note = "Dịch vụ AI không phản hồi; giữ kết quả theo quy tắc (chi tiết trong nhật ký máy chủ).";
            }
        }

        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Results SET AiResearchStatus = @status, AiResearchJson = @json, AiResearchNote = @note, AiResearchModel = @model, AiResearchedAt = @now,
       UpdatedAt = SYSUTCDATETIME()
WHERE Id = @resultId", new { resultId, status, json, note = Cut(note, 500), model = Cut(model, 100), now = _clock.UtcNow }, cancellationToken: ct));
        await _audit.WriteAsync(conn, null, "discovery.result.ai_research", "DISCOVERY_RESULT", resultId, null, new { status, model, note }, ct);
        return status;
    }

    private static string? PageUrl(string? website)
    {
        if (string.IsNullOrWhiteSpace(website)) return null;
        var raw = website.Trim();
        if (!raw.Contains("://")) raw = "https://" + raw;
        return Uri.TryCreate(raw, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.GetLeftPart(UriPartial.Authority) + "/" : null;
    }

    public static (string System, string Prompt) BuildPrompt(string companyName, string productLine, IReadOnlyList<string> campaignNeeds, string pageUrl,
        string? title, string? description, string text)
    {
        const string system =
            "You research Vietnamese companies for the sales team of xFlow AI (products: xFlow AI automation / CRM, HrOnline HR & payroll, ConBase " +
            "construction ERP, LandCore real-estate sales management, custom software and implementation services). Use ONLY the website text given. " +
            "Do not guess: when the text does not state something, use null or an empty list. State the company size only when the text gives a figure " +
            "(employees, branches, projects). Never output phone numbers, e-mail addresses or names of people. Every fact must cite the page URL given. " +
            "Answer ONLY with a JSON object, no prose.";
        var needs = campaignNeeds.Count == 0 ? "(none)" : string.Join(", ", campaignNeeds);
        var prompt =
            $"Company: {companyName}\nPage URL: {pageUrl}\nTarget product: {ProductLines.DisplayName(productLine)} ({productLine})\nCampaign software needs: {needs}\n" +
            $"Page title: {title}\nMeta description: {description}\nVisible page text:\n\"\"\"\n{text}\n\"\"\"\n\n" +
            "Return JSON: {\"products\":[{\"value\":string,\"sourceUrl\":string}], \"industry\":{\"value\":string,\"sourceUrl\":string}|null, " +
            "\"companySize\":{\"value\":string,\"sourceUrl\":string}|null, \"needs\":[{\"value\":string,\"sourceUrl\":string}], " +
            "\"fit\":{\"level\":\"HIGH\"|\"MEDIUM\"|\"LOW\",\"explanation\":string,\"sourceUrl\":string}, \"pitch\":string}. " +
            "products = products / services the company sells (max 8). needs = software needs the text suggests (max 6). fit.explanation (Vietnamese, " +
            "max 3 sentences) explains why the target product fits or not, based on the facts. pitch (Vietnamese, max 4 sentences) is an opening message " +
            "that mentions only facts from the text.";
        return (system, prompt);
    }

    /// <summary>Validates the model answer: JSON shape, fit level, and that every fact cites the analysed page (others are dropped).</summary>
    public static AiResearchData? Parse(string answer, string pageUrl, DateTime now)
    {
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)]);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            bool Allowed(string? url) => url is not null && SameSite(url, pageUrl);
            AiResearchFact? Fact(JsonElement e) =>
                e.ValueKind == JsonValueKind.Object && Str(e, "value") is { } v && Str(e, "sourceUrl") is { } u && Allowed(u) ? new AiResearchFact(Clean(v, 200), u) : null;
            List<AiResearchFact> Facts(string name, int max) =>
                root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(Fact).Where(f => f is not null && f.Value.Length > 0).Cast<AiResearchFact>().Take(max).ToList()
                    : new List<AiResearchFact>();
            if (!root.TryGetProperty("fit", out var fit) || fit.ValueKind != JsonValueKind.Object) return null;
            var level = Str(fit, "level")?.ToUpperInvariant();
            var explanation = Str(fit, "explanation");
            var fitUrl = Str(fit, "sourceUrl");
            if (level is null || !FitLevels.Contains(level) || string.IsNullOrWhiteSpace(explanation) || !Allowed(fitUrl)) return null;
            var industry = root.TryGetProperty("industry", out var ind) ? Fact(ind) : null;
            var size = root.TryGetProperty("companySize", out var sz) ? Fact(sz) : null;
            var pitch = Str(root, "pitch");
            return new AiResearchData(Facts("products", 8), industry, size, Facts("needs", 6), level, Clean(explanation, 1000), fitUrl!,
                pitch is null ? null : Clean(pitch, 1500), new[] { pageUrl }, now);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>One-line summary used in the lead's needs text when the result is imported.</summary>
    public static string? Summary(string json)
    {
        try
        {
            var d = JsonSerializer.Deserialize<AiResearchData>(json, JsonOpts);
            if (d is null) return null;
            var products = d.Products.Count == 0 ? "" : $"sản phẩm/dịch vụ: {string.Join(", ", d.Products.Select(p => p.Value))}; ";
            return $"{products}mức phù hợp {d.FitLevel}: {d.FitExplanation} (nguồn {d.FitSourceUrl})";
        }
        catch (JsonException) { return null; }
    }

    private static bool SameSite(string url, string pageUrl) =>
        Uri.TryCreate(url, UriKind.Absolute, out var a) && Uri.TryCreate(pageUrl, UriKind.Absolute, out var b) && a.Scheme is "http" or "https"
        && HostCore(a.Host) == HostCore(b.Host);

    private static string HostCore(string host) => (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host).ToLowerInvariant();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim() : null;

    /// <summary>Removes contact data the model might have copied (e-mails, phone numbers) and trims to the length limit.</summary>
    private static string Clean(string s, int max)
    {
        s = EmailPattern.Replace(s, "[đã ẩn]");
        s = PhonePattern.Replace(s, "[đã ẩn]");
        s = s.Trim();
        return s.Length <= max ? s : s[..max];
    }

    private static readonly Regex EmailPattern = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex PhonePattern = new(@"(?<!\d)(?:\+?84|0)(?:[\s.\-]?\d){8,10}(?!\d)", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

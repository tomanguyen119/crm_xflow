using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Ai;

public static class KnowledgeSourceTypes
{
    public const string KbArticles = "KB_ARTICLES", ProjectDocuments = "PROJECT_DOCUMENTS", Url = "URL";
    public static readonly string[] All = { KbArticles, ProjectDocuments, Url };
}

public sealed class KnowledgeSourceDto
{
    public long Id { get; set; }
    public string SourceType { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? ProductLine { get; set; }
    public string? KbTag { get; set; }
    public bool PublishedOnly { get; set; }
    public string? DocType { get; set; }
    public string? Url { get; set; }
    public string? Keywords { get; set; }
    public string? AgentTypes { get; set; }
    public bool IsEnabled { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string RowVersion { get; set; } = "";
    public IReadOnlyList<string> AgentTypeList => string.IsNullOrEmpty(AgentTypes) ? Array.Empty<string>() : AgentTypes.Split(',');
}

public sealed record KnowledgeSourceInput(string? SourceType, string? Name, string? Description, string? ProductLine, string? KbTag, bool PublishedOnly,
    string? DocType, string? Url, string? Keywords, IReadOnlyList<string>? AgentTypes, bool IsEnabled, string? RowVersion);

/// <summary>Result of a grounding search over the enabled knowledge sources.</summary>
public sealed record KnowledgeSearchResult(int SourceCount, IReadOnlyList<object> Articles, IReadOnlyList<object> Documents, IReadOnlyList<object> Links,
    IReadOnlyList<RecordRef> Records);

/// <summary>
/// Registry of AI knowledge sources (ai.KnowledgeSources) and the grounding search used by the search_kb agent tool:
/// only enabled sources allowed for the agent are searched; project documents are limited to projects the asking user can
/// access (ProjectService.StaffAccessFilter) and are never returned to customer users.
/// </summary>
public sealed partial class KnowledgeSourceService
{
    public static readonly string[] DocTypes = { "CONTRACT", "APPENDIX", "SURVEY", "BRD", "DESIGN", "MEETING_MINUTES", "TRAINING_MINUTES", "SAMPLE_DATA",
        "IMPORT_FILE", "USER_GUIDE", "ACCEPTANCE", "HANDOVER", "OTHER" };
    private const int MaxPerKind = 15;

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<KnowledgeSourceService> _log;

    public KnowledgeSourceService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<KnowledgeSourceService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    private const string Select = @"SELECT Id, SourceType, Name, Description, ProductLine, KbTag, PublishedOnly, DocType, Url, Keywords, AgentTypes, IsEnabled,
    CreatedAt, UpdatedAt, CONVERT(VARCHAR(50), CAST(RowVersion AS VARBINARY(8)), 2) AS RowVersion FROM ai.KnowledgeSources WHERE IsDeleted = 0";

    private void RequireManage()
    {
        if (!_user.Has(AiPermissions.SettingsManage)) throw new ForbiddenException();
    }

    public async Task<IReadOnlyList<KnowledgeSourceDto>> ListAsync(CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        return (await c.QueryAsync<KnowledgeSourceDto>(new CommandDefinition(Select + " ORDER BY SourceType, Name", cancellationToken: ct))).Select(ToBase64).ToList();
    }

    public async Task<KnowledgeSourceDto> GetAsync(long id, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        return await LoadAsync(c, id, ct);
    }

    private static async Task<KnowledgeSourceDto> LoadAsync(System.Data.IDbConnection c, long id, CancellationToken ct) =>
        ToBase64(await c.QuerySingleOrDefaultAsync<KnowledgeSourceDto>(new CommandDefinition(Select + " AND Id = @id", new { id }, cancellationToken: ct))
            ?? throw new NotFoundException("KnowledgeSource", id));

    private static KnowledgeSourceDto ToBase64(KnowledgeSourceDto d)
    {
        d.RowVersion = Convert.ToBase64String(Convert.FromHexString(d.RowVersion));
        return d;
    }

    public async Task<KnowledgeSourceDto> CreateAsync(KnowledgeSourceInput input, CancellationToken ct = default)
    {
        RequireManage();
        var v = Validate(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.KnowledgeSources (SourceType, Name, Description, ProductLine, KbTag, PublishedOnly, DocType, Url, Keywords, AgentTypes, IsEnabled, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@SourceType, @Name, @Description, @ProductLine, @KbTag, @PublishedOnly, @DocType, @Url, @Keywords, @AgentTypes, @IsEnabled, @now, @uid)",
            new { v.SourceType, v.Name, v.Description, v.ProductLine, v.KbTag, v.PublishedOnly, v.DocType, v.Url, v.Keywords, v.AgentTypes, v.IsEnabled, now = _clock.UtcNow, uid = _user.UserId },
            tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "ai.knowledge_source.created", "AI_KNOWLEDGE_SOURCE", id, null, v, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("AI knowledge source {Id} ({Type}) created by {User}", id, v.SourceType, _user.UserId);
        return await LoadAsync(c, id, ct);
    }

    public async Task<KnowledgeSourceDto> UpdateAsync(long id, KnowledgeSourceInput input, CancellationToken ct = default)
    {
        RequireManage();
        var v = Validate(input);
        var rv = ParseRowVersion(input.RowVersion);
        await using var c = await _db.OpenAsync(ct);
        var before = await LoadAsync(c, id, ct);
        if (before.SourceType != v.SourceType) throw ValidationException.For("sourceType", "The source type cannot be changed; create a new source instead.");
        await using var tx = await c.BeginTransactionAsync(ct);
        var n = await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.KnowledgeSources SET Name=@Name, Description=@Description, ProductLine=@ProductLine, KbTag=@KbTag, PublishedOnly=@PublishedOnly, DocType=@DocType,
    Url=@Url, Keywords=@Keywords, AgentTypes=@AgentTypes, IsEnabled=@IsEnabled, UpdatedAt=@now, UpdatedBy=@uid
WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rv",
            new { id, rv, v.Name, v.Description, v.ProductLine, v.KbTag, v.PublishedOnly, v.DocType, v.Url, v.Keywords, v.AgentTypes, v.IsEnabled, now = _clock.UtcNow, uid = _user.UserId },
            tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The knowledge source was changed by someone else; reload and try again.");
        await _audit.WriteAsync(c, tx, before.IsEnabled != v.IsEnabled && SameExceptEnabled(before, v)
            ? (v.IsEnabled ? "ai.knowledge_source.enabled" : "ai.knowledge_source.disabled") : "ai.knowledge_source.updated",
            "AI_KNOWLEDGE_SOURCE", id, before, v, ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(c, id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        RequireManage();
        await using var c = await _db.OpenAsync(ct);
        var before = await LoadAsync(c, id, ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE ai.KnowledgeSources SET IsDeleted=1, IsEnabled=0, UpdatedAt=@now, UpdatedBy=@uid WHERE Id=@id",
            new { id, now = _clock.UtcNow, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "ai.knowledge_source.deleted", "AI_KNOWLEDGE_SOURCE", id, before, null, ct);
        await tx.CommitAsync(ct);
    }

    private static bool SameExceptEnabled(KnowledgeSourceDto b, Valid v) =>
        b.Name == v.Name && b.Description == v.Description && b.ProductLine == v.ProductLine && b.KbTag == v.KbTag && b.PublishedOnly == v.PublishedOnly
        && b.DocType == v.DocType && b.Url == v.Url && b.Keywords == v.Keywords && b.AgentTypes == v.AgentTypes;

    private static byte[] ParseRowVersion(string? rv)
    {
        if (string.IsNullOrWhiteSpace(rv)) throw ValidationException.For("rowVersion", "rowVersion is required.");
        try { return Convert.FromBase64String(rv); } catch (FormatException) { throw ValidationException.For("rowVersion", "Invalid rowVersion."); }
    }

    private static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    [GeneratedRegex(@"^https?://[^\s/:@]+(:\d{1,5})?(/[^\s]*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    /// <summary>A normalised, validated input (AgentTypes as CSV, fields that do not apply to the type cleared).</summary>
    private sealed record Valid(string SourceType, string Name, string? Description, string? ProductLine, string? KbTag, bool PublishedOnly, string? DocType,
        string? Url, string? Keywords, string? AgentTypes, bool IsEnabled);

    private static Valid Validate(KnowledgeSourceInput i)
    {
        var errors = new Dictionary<string, string[]>();
        void Err(string f, string m) => errors[f] = new[] { m };
        var type = i.SourceType?.Trim().ToUpperInvariant() ?? "";
        if (!KnowledgeSourceTypes.All.Contains(type)) Err("sourceType", "sourceType must be KB_ARTICLES, PROJECT_DOCUMENTS or URL.");
        var name = Clean(i.Name, 201);
        if (name is null || name.Length > 200) Err("name", "Name is required (max 200 characters).");
        if (i.Description is { Length: > 1000 }) Err("description", "Description: max 1000 characters.");
        if (i.Keywords is { Length: > 1000 }) Err("keywords", "Keywords: max 1000 characters.");
        var line = Clean(i.ProductLine, 20)?.ToUpperInvariant();
        if (line is not null && !ProductLines.All.Contains(line)) Err("productLine", "Unknown product line.");
        var agents = (i.AgentTypes ?? Array.Empty<string>()).Select(a => a?.Trim().ToUpperInvariant() ?? "").Where(a => a.Length > 0).Distinct().ToList();
        if (agents.Any(a => !AgentTypes.IsValid(a))) Err("agentTypes", "Unknown agent type.");
        string? tag = null, doc = null, url = null;
        switch (type)
        {
            case KnowledgeSourceTypes.KbArticles:
                tag = Clean(i.KbTag, 101);
                if (tag is { Length: > 100 }) Err("kbTag", "Category tag: max 100 characters.");
                break;
            case KnowledgeSourceTypes.ProjectDocuments:
                doc = Clean(i.DocType, 30)?.ToUpperInvariant();
                if (doc is null || !DocTypes.Contains(doc)) Err("docType", "A project document type is required.");
                break;
            case KnowledgeSourceTypes.Url:
                url = Clean(i.Url, 1001);
                if (url is null || url.Length > 1000 || !UrlRegex().IsMatch(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.IsLoopback
                    || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                    Err("url", "A public http(s) URL is required (max 1000 characters).");
                if (line is not null) Err("productLine", "URL sources are not filtered by product line; describe them with keywords.");
                if (string.IsNullOrWhiteSpace(i.Keywords) && string.IsNullOrWhiteSpace(i.Description))
                    Err("keywords", "Describe what the page answers (keywords or description) so search_kb can match it.");
                break;
        }
        if (errors.Count > 0) throw new ValidationException("The knowledge source is invalid.", errors);
        return new Valid(type, name!, Clean(i.Description, 1000), type == KnowledgeSourceTypes.Url ? null : line, tag,
            type == KnowledgeSourceTypes.KbArticles && i.PublishedOnly, doc, url, Clean(i.Keywords, 1000), agents.Count == 0 ? null : string.Join(',', agents), i.IsEnabled);
    }

    // ---------------------------------------------------------------------------------------------------------- grounding

    private sealed class EnabledSource
    {
        public long Id { get; set; }
        public string SourceType { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public string? ProductLine { get; set; }
        public string? KbTag { get; set; }
        public bool PublishedOnly { get; set; }
        public string? DocType { get; set; }
        public string? Url { get; set; }
        public string? Keywords { get; set; }
    }

    /// <summary>
    /// search_kb: searches every enabled source allowed for <paramref name="agentType"/>. KB articles need tickets.view or kb.manage,
    /// project documents need projects.view and project access; customer users never get project documents or unpublished articles.
    /// </summary>
    public async Task<KnowledgeSearchResult> SearchAsync(string query, string? productLine, string agentType, CancellationToken ct = default)
    {
        var q = query.Trim();
        var like = $"%{q.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]")}%";
        await using var c = await _db.OpenAsync(ct);
        var sources = (await c.QueryAsync<EnabledSource>(new CommandDefinition(@"
SELECT Id, SourceType, Name, Description, ProductLine, KbTag, PublishedOnly, DocType, Url, Keywords FROM ai.KnowledgeSources
WHERE IsDeleted=0 AND IsEnabled=1 AND (AgentTypes IS NULL OR ',' + AgentTypes + ',' LIKE '%,' + @agentType + ',%')
  AND (@productLine IS NULL OR ProductLine IS NULL OR ProductLine=@productLine)", new { agentType, productLine }, cancellationToken: ct))).ToList();

        var isCustomer = _user.CustomerId is not null;
        var articles = new List<object>();
        var documents = new List<object>();
        var links = new List<object>();
        var records = new List<RecordRef>();

        var kb = sources.Where(s => s.SourceType == KnowledgeSourceTypes.KbArticles).ToList();
        if (kb.Count > 0 && (_user.Has(SupportPermissions.TicketsView) || _user.Has(SupportPermissions.KbManage) || (isCustomer && _user.Has(ProjectPermissions.PortalAccess))))
        {
            // one OR-group per source: (product line of the source) AND (tag of the source) AND (published when required)
            var p = new DynamicParameters(new { like, productLine, cust = isCustomer ? 1 : 0 });
            var groups = new List<string>();
            for (var i = 0; i < kb.Count; i++)
            {
                var s = kb[i];
                var g = new List<string> { "1=1" };
                if (s.ProductLine is not null) { g.Add($"(a.ProductLine=@pl{i} OR a.ProductLine IS NULL)"); p.Add($"pl{i}", s.ProductLine); }
                if (s.KbTag is not null) { g.Add($"(',' + REPLACE(ISNULL(a.Tags,''), ' ', '') + ',' LIKE @tag{i})"); p.Add($"tag{i}", $"%,{s.KbTag.Replace(" ", "")},%"); }
                if (s.PublishedOnly) g.Add("a.Status='PUBLISHED'");
                groups.Add("(" + string.Join(" AND ", g) + ")");
            }
            var rows = (await c.QueryAsync(new CommandDefinition($@"
SELECT TOP ({MaxPerKind}) a.Id, a.Title, LEFT(a.Body, 300) AS Excerpt, a.ProductLine, a.Tags, a.IsPublic, a.Status, a.UpdatedAt
FROM sup.KnowledgeArticles a
WHERE a.IsDeleted=0 AND ({string.Join(" OR ", groups)})
  AND (@cust=0 OR (a.IsPublic=1 AND a.Status='PUBLISHED'))
  AND (a.Title LIKE @like OR a.Tags LIKE @like OR a.Body LIKE @like)
  AND (@productLine IS NULL OR a.ProductLine=@productLine OR a.ProductLine IS NULL)
ORDER BY CASE WHEN a.Title LIKE @like THEN 0 ELSE 1 END, a.ViewCount DESC", p, cancellationToken: ct))).ToList();
            foreach (var r in rows)
            {
                articles.Add(r);
                records.Add(new RecordRef("KB_ARTICLE", (long)r.Id, null, (string)r.Title));
            }
        }

        var docSources = sources.Where(s => s.SourceType == KnowledgeSourceTypes.ProjectDocuments).ToList();
        if (docSources.Count > 0 && !isCustomer && _user.Has(ProjectPermissions.View))
        {
            var (access, ap) = ProjectService.StaffAccessFilter(_user, "p");
            ap.AddDynamicParams(new { like, productLine, docTypes = docSources.Select(s => s.DocType).Distinct().ToArray() });
            var lineFilter = string.Join(" OR ", docSources.Select((s, i) =>
            {
                ap.Add($"dt{i}", s.DocType);
                if (s.ProductLine is null) return $"(d.DocType=@dt{i})";
                ap.Add($"dpl{i}", s.ProductLine);
                return $"(d.DocType=@dt{i} AND p.ProductLine=@dpl{i})";
            }));
            var rows = (await c.QueryAsync(new CommandDefinition($@"
SELECT TOP ({MaxPerKind}) d.RootFileId AS DocumentId, d.FileId, d.DocType, COALESCE(d.Title, f.FileName) AS Title, f.FileName, f.VersionNo,
       p.Id AS ProjectId, p.Code AS ProjectCode, p.Name AS ProjectName, p.ProductLine, f.CreatedAt AS UploadedAt
FROM prj.ProjectDocuments d
JOIN core.Files f ON f.Id = d.FileId AND f.IsDeleted = 0 AND f.ScanStatus <> 'INFECTED'
JOIN prj.Projects p ON p.Id = d.ProjectId AND p.IsDeleted = 0
WHERE d.DocType IN @docTypes AND ({lineFilter}) AND {access}
  AND NOT EXISTS (SELECT 1 FROM prj.ProjectDocuments n JOIN core.Files nf ON nf.Id = n.FileId AND nf.IsDeleted = 0
                  WHERE n.RootFileId = d.RootFileId AND nf.VersionNo > f.VersionNo)
  AND (d.Title LIKE @like OR f.FileName LIKE @like OR p.Name LIKE @like)
  AND (@productLine IS NULL OR p.ProductLine = @productLine OR p.ProductLine IS NULL)
ORDER BY f.CreatedAt DESC", ap, cancellationToken: ct))).ToList();
            foreach (var r in rows)
            {
                documents.Add(r);
                records.Add(new RecordRef("PROJECT_DOCUMENT", (long)r.DocumentId, (string?)r.ProjectCode, (string)r.Title));
                records.Add(new RecordRef("PROJECT", (long)r.ProjectId, (string?)r.ProjectCode, (string)r.ProjectName));
            }
        }

        // approved pages: matched on name, description and keywords (the agent gets the URL to cite, never fetched content)
        var terms = q.Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length >= 2).Select(t => t.ToLowerInvariant()).ToList();
        foreach (var s in sources.Where(s => s.SourceType == KnowledgeSourceTypes.Url && (!isCustomer)))
        {
            var hay = $"{s.Name} {s.Description} {s.Keywords}".ToLowerInvariant();
            if (hay.Contains(q.ToLowerInvariant()) || (terms.Count > 0 && terms.Count(hay.Contains) * 2 >= terms.Count))
            {
                links.Add(new { sourceId = s.Id, title = s.Name, url = s.Url, description = s.Description });
                records.Add(new RecordRef("KNOWLEDGE_URL", s.Id, null, s.Name));
            }
        }

        return new KnowledgeSearchResult(sources.Count, articles, documents, links.Take(MaxPerKind).ToList(), records.DistinctBy(r => (r.EntityType, r.Id)).ToList());
    }
}

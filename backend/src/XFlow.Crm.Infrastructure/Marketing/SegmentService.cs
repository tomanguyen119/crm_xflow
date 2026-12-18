using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Marketing;

public sealed class SegmentInput
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? EntityType { get; set; }
    public string? Match { get; set; }
    public List<SegmentRule>? Rules { get; set; }
    public string? RowVersion { get; set; }
}

public sealed class SegmentPreviewInput
{
    public string? EntityType { get; set; }
    public string? Match { get; set; }
    public List<SegmentRule>? Rules { get; set; }
    /// <summary>Optional EMAIL/SMS/ZALO: also report how many matched people are eligible for a marketing message on that channel.</summary>
    public string? Channel { get; set; }
    public int? SampleSize { get; set; }
}

public sealed record SegmentItem(long Id, string Name, string? Description, string EntityType, int? LastCount, DateTime? LastCountedAt,
    long? OwnerUserId, string? OwnerName, int CampaignCount, DateTime CreatedAt, DateTime? UpdatedAt);

public sealed record SegmentDetail(long Id, string Name, string? Description, string EntityType, string Match, IReadOnlyList<SegmentRule> Rules,
    int? LastCount, DateTime? LastCountedAt, long? OwnerUserId, DateTime CreatedAt, DateTime? UpdatedAt, string? RowVersion);

public sealed record SegmentPreview(int Count, IReadOnlyList<AudienceRow> Sample, string? Channel, int? Eligible, IReadOnlyList<ReasonCount>? Excluded,
    bool EligibilityTruncated);

public sealed class TagInput
{
    public string? EntityType { get; set; }
    public List<long>? EntityIds { get; set; }
    public List<string>? Tags { get; set; }
}

/// <summary>Saved rule-based audiences (mkt.Segments), their preview and the entity tags segment rules can filter on.</summary>
public sealed class SegmentService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly MarketingOptions _opt;
    private readonly ILogger<SegmentService> _log;

    public SegmentService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, MarketingOptions opt, ILogger<SegmentService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _opt = opt; _log = log; }

    public object Meta() => new
    {
        entityTypes = SegmentEntities.All,
        matches = SegmentRuleCompiler.Matches,
        fields = SegmentRuleCompiler.Fields.Select(f => new
        {
            f.Field, f.Label, kind = f.Kind.ToString(), f.Ops, f.Entities, f.Options, f.Min, f.Max
        }),
        exclusionReasons = AudienceExclusions.All,
        limits = new { SegmentRuleCompiler.MaxRules, SegmentRuleCompiler.MaxListItems, SegmentRuleCompiler.MaxTextLength, maxAudience = _opt.MaxAudience }
    };

    // ------------------------------------------------------------------ queries
    public async Task<PagedResult<SegmentItem>> ListAsync(PageRequest page, string? entityType, CancellationToken ct)
    {
        var p = new DynamicParameters();
        var where = new List<string> { "s.IsDeleted = 0" };
        if (!string.IsNullOrWhiteSpace(page.Search)) { where.Add("(s.Name LIKE @q OR s.Description LIKE @q)"); p.Add("q", $"%{page.Search.Trim()}%"); }
        if (!string.IsNullOrWhiteSpace(entityType)) { where.Add("s.EntityType = @et"); p.Add("et", entityType.Trim().ToUpperInvariant()); }
        p.Add("offset", page.Offset); p.Add("take", page.SafePageSize);
        var w = string.Join(" AND ", where);
        var order = page.SortBy?.ToLowerInvariant() switch
        {
            "name" => "s.Name", "lastcount" => "s.LastCount", "updatedat" => "COALESCE(s.UpdatedAt, s.CreatedAt)", _ => "s.CreatedAt"
        } + (page.SortDesc ? " DESC" : " ASC");
        await using var c = await _db.OpenAsync(ct);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition($@"
SELECT COUNT(*) FROM mkt.Segments s WHERE {w};
SELECT s.Id, s.Name, s.Description, s.EntityType, s.LastCount, s.LastCountedAt, s.OwnerUserId, u.FullName AS OwnerName,
       (SELECT COUNT(*) FROM mkt.Campaigns cp WHERE cp.SegmentId = s.Id AND cp.IsDeleted = 0) AS CampaignCount, s.CreatedAt, s.UpdatedAt
FROM mkt.Segments s LEFT JOIN sec.Users u ON u.Id = s.OwnerUserId
WHERE {w} ORDER BY {order}, s.Id DESC OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY;", p, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<int>();
        var items = (await grid.ReadAsync<SegmentItem>()).ToList();
        return new PagedResult<SegmentItem>(items, total, page.SafePage, page.SafePageSize);
    }

    public async Task<SegmentDetail> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        return await LoadAsync(c, null, id, ct);
    }

    internal static async Task<SegmentDetail> LoadAsync(SqlConnection c, SqlTransaction? tx, long id, CancellationToken ct)
    {
        var r = await c.QuerySingleOrDefaultAsync<(long Id, string Name, string? Description, string EntityType, string DefinitionJson, int? LastCount,
            DateTime? LastCountedAt, long? OwnerUserId, DateTime CreatedAt, DateTime? UpdatedAt, byte[] RowVersion)>(new CommandDefinition(@"
SELECT Id, Name, Description, EntityType, DefinitionJson, LastCount, LastCountedAt, OwnerUserId, CreatedAt, UpdatedAt, RowVersion
FROM mkt.Segments WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct));
        if (r.Id == 0) throw new NotFoundException("Segment", id);
        var def = SegmentRuleCompiler.Parse(r.DefinitionJson);
        return new SegmentDetail(r.Id, r.Name, r.Description, r.EntityType, def.Match ?? "ALL", def.Rules ?? Array.Empty<SegmentRule>(), r.LastCount,
            r.LastCountedAt, r.OwnerUserId, r.CreatedAt, r.UpdatedAt, RowVersions.ToBase64(r.RowVersion));
    }

    // ------------------------------------------------------------------ preview
    public async Task<SegmentPreview> PreviewAsync(SegmentPreviewInput input, CancellationToken ct)
    {
        var def = new SegmentDefinition(input.EntityType, input.Match, input.Rules);
        await using var c = await _db.OpenAsync(ct);
        return await PreviewAsync(c, def, input.Channel, input.SampleSize, ct);
    }

    public async Task<SegmentPreview> PreviewSavedAsync(long id, string? channel, int? sampleSize, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var seg = await LoadAsync(c, null, id, ct);
        var preview = await PreviewAsync(c, new SegmentDefinition(seg.EntityType, seg.Match, seg.Rules), channel, sampleSize, ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.Segments SET LastCount=@n, LastCountedAt=@now WHERE Id=@id",
            new { n = preview.Count, now = _clock.UtcNow, id }, cancellationToken: ct));
        return preview;
    }

    private async Task<SegmentPreview> PreviewAsync(SqlConnection c, SegmentDefinition def, string? channel, int? sampleSize, CancellationToken ct)
    {
        var compiled = SegmentRuleCompiler.Compile(def, VietnamTime.Today(_clock));
        string? ch = null;
        if (!string.IsNullOrWhiteSpace(channel))
        {
            ch = channel.Trim().ToUpperInvariant();
            if (!Channels.Sendable.Contains(ch)) throw ValidationException.For("channel", "channel must be EMAIL, SMS or ZALO");
        }
        var take = Math.Clamp(sampleSize ?? 20, 1, 100);
        var count = await AudienceQuery.CountAsync(c, null, compiled, ct);
        var sample = await AudienceQuery.SampleAsync(c, compiled, take, ct);
        if (ch is null) return new SegmentPreview(count, sample, null, null, null, false);
        var rows = await AudienceQuery.AllAsync(c, null, compiled, _opt.MaxAudience, ct);
        var truncated = rows.Count > _opt.MaxAudience;
        var eval = await AudienceQuery.EvaluateAsync(c, null, truncated ? rows.Take(_opt.MaxAudience).ToList() : rows, ch, ct);
        return new SegmentPreview(count, sample, ch, eval.Eligible.Count, ReasonCount.From(eval.Excluded), truncated);
    }

    // ------------------------------------------------------------------ commands
    public async Task<long> CreateAsync(SegmentInput input, CancellationToken ct)
    {
        var (name, description, entity, defJson) = Validate(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await EnsureUniqueNameAsync(c, tx, name, null, ct);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO mkt.Segments (Name, Description, EntityType, DefinitionJson, OwnerUserId, CreatedBy)
OUTPUT INSERTED.Id VALUES (@name, @description, @entity, @defJson, @uid, @uid)",
            new { name, description, entity, defJson, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "segment.created", "SEGMENT", id, null, new { name, entity, definition = defJson }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Segment {SegmentId} '{Name}' created by {UserId}", id, name, _user.UserId);
        return id;
    }

    public async Task UpdateAsync(long id, SegmentInput input, CancellationToken ct)
    {
        var rv = RowVersions.Parse(input.RowVersion);
        var (name, description, entity, defJson) = Validate(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var before = await LoadAsync(c, tx, id, ct);
        await EnsureUniqueNameAsync(c, tx, name, id, ct);
        var n = await c.ExecuteAsync(new CommandDefinition(@"
UPDATE mkt.Segments SET Name=@name, Description=@description, EntityType=@entity, DefinitionJson=@defJson, LastCount=NULL, LastCountedAt=NULL,
    UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHERE Id=@id AND IsDeleted=0 AND RowVersion=@rv", new { id, name, description, entity, defJson, uid = _user.UserId, rv }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The segment was changed by someone else. Reload and try again.");
        await _audit.WriteAsync(c, tx, "segment.updated", "SEGMENT", id,
            new { before.Name, before.EntityType, before.Match, before.Rules }, new { name, entity, definition = defJson }, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var before = await LoadAsync(c, tx, id, ct);
        var active = await c.ExecuteScalarAsync<int>(new CommandDefinition(@"SELECT COUNT(*) FROM mkt.Campaigns
WHERE SegmentId=@id AND IsDeleted=0 AND Status IN ('DRAFT','SCHEDULED','SENDING','PAUSED')", new { id }, tx, cancellationToken: ct));
        if (active > 0) throw new BusinessRuleException("segment_in_use", $"The segment is used by {active} campaign(s) that are not finished.");
        await c.ExecuteAsync(new CommandDefinition("UPDATE mkt.Segments SET IsDeleted=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid WHERE Id=@id",
            new { id, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "segment.deleted", "SEGMENT", id, new { before.Name }, null, ct);
        await tx.CommitAsync(ct);
    }

    private (string Name, string? Description, string Entity, string DefinitionJson) Validate(SegmentInput input)
    {
        var errors = new Dictionary<string, string[]>();
        var name = input.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) errors["name"] = new[] { "Name is required (max 200 characters)" };
        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description is { Length: > 1000 }) errors["description"] = new[] { "Description is too long (max 1000)" };
        if (errors.Count > 0) throw new ValidationException("Segment is invalid", errors);
        // compile once to validate every rule (throws ValidationException with per-rule errors)
        var def = new SegmentDefinition(input.EntityType, input.Match, input.Rules);
        var compiled = SegmentRuleCompiler.Compile(def, VietnamTime.Today(_clock));
        var stored = new SegmentDefinition(compiled.EntityType, string.IsNullOrWhiteSpace(input.Match) ? "ALL" : input.Match.Trim().ToUpperInvariant(),
            (input.Rules ?? new List<SegmentRule>()).Select(r => new SegmentRule(r.Field!.Trim(), r.Op!.Trim().ToLowerInvariant(), r.Value)).ToList());
        return (name!, description, compiled.EntityType, JsonSerializer.Serialize(stored, Json));
    }

    private static async Task EnsureUniqueNameAsync(SqlConnection c, SqlTransaction tx, string name, long? id, CancellationToken ct)
    {
        var exists = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM mkt.Segments WITH (UPDLOCK, HOLDLOCK) WHERE Name=@name AND IsDeleted=0 AND (@id IS NULL OR Id<>@id)", new { name, id }, tx, cancellationToken: ct));
        if (exists > 0) throw new ConflictException($"A segment named '{name}' already exists.");
    }

    // ------------------------------------------------------------------ tags
    public async Task<IReadOnlyList<object>> ListTagsAsync(string? entityType, string? search, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var rows = await c.QueryAsync(new CommandDefinition(@"
SELECT TOP 500 Tag, EntityType, COUNT(*) AS Count FROM mkt.EntityTags
WHERE (@et IS NULL OR EntityType=@et) AND (@q IS NULL OR Tag LIKE @q)
GROUP BY Tag, EntityType ORDER BY Tag, EntityType",
            new { et = string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim().ToUpperInvariant(),
                  q = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%" }, cancellationToken: ct));
        return rows.Cast<object>().ToList();
    }

    public async Task<IReadOnlyList<string>> GetEntityTagsAsync(string entityType, long entityId, CancellationToken ct)
    {
        var et = ValidateEntity(entityType);
        await using var c = await _db.OpenAsync(ct);
        return (await c.QueryAsync<string>(new CommandDefinition("SELECT Tag FROM mkt.EntityTags WHERE EntityType=@et AND EntityId=@entityId ORDER BY Tag",
            new { et, entityId }, cancellationToken: ct))).ToList();
    }

    /// <summary>Adds tags to entities (idempotent). Returns the number of new tag rows.</summary>
    public async Task<int> AddTagsAsync(TagInput input, CancellationToken ct)
    {
        var (et, ids, tags) = ValidateTags(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await EnsureEntitiesExistAsync(c, tx, et, ids, ct);
        var added = 0;
        foreach (var id in ids)
            foreach (var tag in tags)
                added += await c.ExecuteAsync(new CommandDefinition(@"
INSERT INTO mkt.EntityTags (EntityType, EntityId, Tag, CreatedBy)
SELECT @et, @id, @tag, @uid WHERE NOT EXISTS (SELECT 1 FROM mkt.EntityTags WITH (UPDLOCK, HOLDLOCK) WHERE EntityType=@et AND EntityId=@id AND Tag=@tag)",
                    new { et, id, tag, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "tags.added", et, ids.Count == 1 ? ids[0] : null, null, new { entityIds = ids, tags }, ct);
        await tx.CommitAsync(ct);
        return added;
    }

    public async Task<int> RemoveTagsAsync(TagInput input, CancellationToken ct)
    {
        var (et, ids, tags) = ValidateTags(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var removed = await c.ExecuteAsync(new CommandDefinition("DELETE FROM mkt.EntityTags WHERE EntityType=@et AND EntityId IN @ids AND Tag IN @tags",
            new { et, ids, tags }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "tags.removed", et, ids.Count == 1 ? ids[0] : null, new { entityIds = ids, tags }, null, ct);
        await tx.CommitAsync(ct);
        return removed;
    }

    private static string ValidateEntity(string? entityType)
    {
        var et = entityType?.Trim().ToUpperInvariant();
        return et is not null && SegmentEntities.All.Contains(et) ? et : throw ValidationException.For("entityType", "entityType must be LEAD, CONTACT or CUSTOMER");
    }

    private static (string, List<long>, List<string>) ValidateTags(TagInput input)
    {
        var et = ValidateEntity(input.EntityType);
        var errors = new Dictionary<string, string[]>();
        var ids = (input.EntityIds ?? new List<long>()).Where(i => i > 0).Distinct().ToList();
        if (ids.Count is 0 or > 1000) errors["entityIds"] = new[] { "1-1000 entity ids are required" };
        var tags = new List<string>();
        foreach (var t in input.Tags ?? new List<string>())
        {
            var n = SegmentRuleCompiler.NormalizeTag(t);
            if (n is null) { errors["tags"] = new[] { $"Invalid tag '{t}': 1-50 letters, digits, space, '-', '_' or '.'" }; break; }
            if (!tags.Contains(n)) tags.Add(n);
        }
        if (tags.Count is 0 or > 20 && !errors.ContainsKey("tags")) errors["tags"] = new[] { "1-20 tags are required" };
        if (errors.Count > 0) throw new ValidationException("Tag request is invalid", errors);
        return (et, ids, tags);
    }

    private static async Task EnsureEntitiesExistAsync(SqlConnection c, SqlTransaction tx, string et, List<long> ids, CancellationToken ct)
    {
        var table = et switch { SegmentEntities.Lead => "crm.Leads", SegmentEntities.Contact => "crm.Contacts", _ => "crm.Customers" };
        var found = await c.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {table} WHERE Id IN @ids AND IsDeleted=0",
            new { ids }, tx, cancellationToken: ct));
        if (found != ids.Count) throw new NotFoundException(et, string.Join(",", ids.Take(10)));
    }
}

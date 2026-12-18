using System.Data;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Crm;

public sealed class AssignmentRuleInput
{
    public string? Name { get; set; }
    public int? Priority { get; set; }
    public bool IsActive { get; set; } = true;
    public List<string>? ProductLines { get; set; }
    public List<string>? Provinces { get; set; }
    public List<string>? SourceChannels { get; set; }
    public List<string>? SourceWebsites { get; set; }
    public string? Method { get; set; }
    public List<long>? MemberUserIds { get; set; }
    public string? RowVersion { get; set; }
}

public sealed class AssignmentRuleMember
{
    public long UserId { get; set; }
    public string? FullName { get; set; }
    public bool IsActive { get; set; }
}

public sealed class AssignmentRuleDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public int Priority { get; set; }
    public bool IsActive { get; set; }
    public IReadOnlyList<string> ProductLines { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> Provinces { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> SourceChannels { get; set; } = Array.Empty<string>();
    public IReadOnlyList<string> SourceWebsites { get; set; } = Array.Empty<string>();
    public string Method { get; set; } = "";
    public long? LastAssignedUserId { get; set; }
    public int AssignedCount { get; set; }
    public DateTime? LastAssignedAt { get; set; }
    public IReadOnlyList<AssignmentRuleMember> Members { get; set; } = Array.Empty<AssignmentRuleMember>();
    public string? RowVersion { get; set; }
}

/// <summary>
/// Configurable lead auto-assignment rules. A new lead takes the first active rule (Priority ascending) whose conditions all match
/// (product line, province, source channel, source website; empty = any) and that still has an active member; the owner is chosen
/// among the members by round robin or by the lowest open-lead load. Without a matching rule the default skill-based round robin applies.
/// </summary>
public sealed class LeadAssignmentRuleService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ILogger<LeadAssignmentRuleService> _log;

    public LeadAssignmentRuleService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, ILogger<LeadAssignmentRuleService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _log = log; }

    private sealed class RuleRow
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public int Priority { get; set; }
        public bool IsActive { get; set; }
        public string? ProductLines { get; set; }
        public string? Provinces { get; set; }
        public string? SourceChannels { get; set; }
        public string? SourceWebsites { get; set; }
        public string Method { get; set; } = "";
        public long? LastAssignedUserId { get; set; }
        public int AssignedCount { get; set; }
        public DateTime? LastAssignedAt { get; set; }
        public byte[]? RowVersion { get; set; }
    }

    private sealed class MemberRow
    {
        public long RuleId { get; set; }
        public long UserId { get; set; }
        public string? FullName { get; set; }
        public bool IsActive { get; set; }
    }

    private const string MemberSql = @"
SELECT m.RuleId, m.UserId, u.FullName, CAST(CASE WHEN u.IsActive = 1 AND u.IsDeleted = 0 THEN 1 ELSE 0 END AS BIT) AS IsActive
FROM crm.LeadAssignmentRuleMembers m JOIN sec.Users u ON u.Id = m.UserId";

    private static AssignmentRuleSpec ToSpec(RuleRow r) => new(r.Id, r.Name, r.Priority, AssignmentRuleMatcher.SplitList(r.ProductLines),
        AssignmentRuleMatcher.SplitList(r.Provinces), AssignmentRuleMatcher.SplitList(r.SourceChannels), AssignmentRuleMatcher.SplitList(r.SourceWebsites),
        r.Method, r.LastAssignedUserId);

    private static AssignmentRuleDto ToDto(RuleRow r, IEnumerable<MemberRow> members) => new()
    {
        Id = r.Id, Name = r.Name, Priority = r.Priority, IsActive = r.IsActive, ProductLines = AssignmentRuleMatcher.SplitList(r.ProductLines),
        Provinces = AssignmentRuleMatcher.SplitList(r.Provinces), SourceChannels = AssignmentRuleMatcher.SplitList(r.SourceChannels),
        SourceWebsites = AssignmentRuleMatcher.SplitList(r.SourceWebsites), Method = r.Method, LastAssignedUserId = r.LastAssignedUserId,
        AssignedCount = r.AssignedCount, LastAssignedAt = r.LastAssignedAt,
        Members = members.Where(m => m.RuleId == r.Id).Select(m => new AssignmentRuleMember { UserId = m.UserId, FullName = m.FullName, IsActive = m.IsActive }).ToList(),
        RowVersion = r.RowVersion is null ? null : Convert.ToBase64String(r.RowVersion)
    };

    public async Task<IReadOnlyList<AssignmentRuleDto>> ListAsync(CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        var rules = (await c.QueryAsync<RuleRow>(new CommandDefinition(
            "SELECT * FROM crm.LeadAssignmentRules WHERE IsDeleted = 0 ORDER BY Priority, Id", cancellationToken: ct))).ToList();
        var members = (await c.QueryAsync<MemberRow>(new CommandDefinition(MemberSql + " ORDER BY u.FullName", cancellationToken: ct))).ToList();
        return rules.Select(r => ToDto(r, members)).ToList();
    }

    public async Task<AssignmentRuleDto> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        return await GetAsync(c, null, id, ct);
    }

    private static async Task<AssignmentRuleDto> GetAsync(IDbConnection c, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var r = await c.QuerySingleOrDefaultAsync<RuleRow>(new CommandDefinition(
            "SELECT * FROM crm.LeadAssignmentRules WHERE Id=@id AND IsDeleted=0", new { id }, tx, cancellationToken: ct)) ?? throw new NotFoundException("LeadAssignmentRule", id);
        var members = await c.QueryAsync<MemberRow>(new CommandDefinition(MemberSql + " WHERE m.RuleId=@id ORDER BY u.FullName", new { id }, tx, cancellationToken: ct));
        return ToDto(r, members);
    }

    private sealed record Clean(string Name, int Priority, bool IsActive, string? ProductLines, string? Provinces, string? SourceChannels,
        string? SourceWebsites, string Method, IReadOnlyList<long> Members);

    private static Clean Validate(AssignmentRuleInput i)
    {
        var e = new Dictionary<string, string[]>();
        var name = CrmSql.Trim(i.Name, 200);
        if (name is null) e["name"] = new[] { "The rule name is required." };
        var priority = i.Priority ?? 100;
        if (priority is < 0 or > 10000) e["priority"] = new[] { "Priority must be between 0 and 10000." };
        var method = CrmSql.Upper(i.Method) ?? AssignmentMethods.RoundRobin;
        if (!AssignmentMethods.All.Contains(method)) e["method"] = new[] { $"Method must be one of {string.Join(", ", AssignmentMethods.All)}." };
        var lines = (i.ProductLines ?? new()).Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
        if (lines.Any(l => !ProductLines.All.Contains(l))) e["productLines"] = new[] { "Unknown product line." };
        var channels = (i.SourceChannels ?? new()).Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
        if (channels.Any(x => !CrmCodes.SourceChannels.Contains(x))) e["sourceChannels"] = new[] { "Unknown source channel." };
        var websites = new List<string>();
        foreach (var w in (i.SourceWebsites ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var d = ContactNormalizer.ExtractDomain(w);
            if (d is null) { e["sourceWebsites"] = new[] { $"'{w}' is not a valid website domain." }; break; }
            if (!websites.Contains(d)) websites.Add(d);
        }
        var provinces = (i.Provinces ?? new()).Select(x => x.Trim()).Where(x => x.Length > 0 && !x.Contains(',') && !x.Contains(';'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if ((i.Provinces ?? new()).Any(x => x.Contains(',') || x.Contains(';') || x.Trim().Length > 100)) e["provinces"] = new[] { "A province name cannot contain ',' or ';' and is at most 100 characters." };
        var members = (i.MemberUserIds ?? new()).Distinct().ToList();
        if (members.Count == 0) e["memberUserIds"] = new[] { "Select at least one sales user for the rule." };
        if (members.Count > 100) e["memberUserIds"] = new[] { "At most 100 users per rule." };
        if (e.Count > 0) throw new ValidationException("The assignment rule is invalid.", e);
        static string? Csv(IReadOnlyCollection<string> l) => l.Count == 0 ? null : string.Join(",", l);
        var provincesCsv = Csv(provinces);
        if (provincesCsv is { Length: > 1000 }) throw ValidationException.For("provinces", "Too many provinces.");
        return new Clean(name!, priority, i.IsActive, Csv(lines), provincesCsv, Csv(channels), Csv(websites), method, members);
    }

    private static async Task EnsureMembersAsync(IDbConnection c, IDbTransaction tx, IReadOnlyList<long> ids, CancellationToken ct)
    {
        var ok = (await c.QueryAsync<long>(new CommandDefinition(
            "SELECT Id FROM sec.Users WHERE Id IN @ids AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'", new { ids }, tx, cancellationToken: ct))).ToHashSet();
        var bad = ids.Where(x => !ok.Contains(x)).ToList();
        if (bad.Count > 0) throw ValidationException.For("memberUserIds", $"Users {string.Join(", ", bad)} are not active staff users.");
    }

    private static async Task SaveMembersAsync(IDbConnection c, IDbTransaction tx, long id, IReadOnlyList<long> members, CancellationToken ct)
    {
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM crm.LeadAssignmentRuleMembers WHERE RuleId=@id", new { id }, tx, cancellationToken: ct));
        await c.ExecuteAsync(new CommandDefinition("INSERT INTO crm.LeadAssignmentRuleMembers (RuleId, UserId) VALUES (@id, @u)",
            members.Select(u => new { id, u }), tx, cancellationToken: ct));
    }

    public async Task<AssignmentRuleDto> CreateAsync(AssignmentRuleInput input, CancellationToken ct)
    {
        var v = Validate(input);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await EnsureMembersAsync(c, tx, v.Members, ct);
        var id = await c.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO crm.LeadAssignmentRules (Name, Priority, IsActive, ProductLines, Provinces, SourceChannels, SourceWebsites, Method, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@Name, @Priority, @IsActive, @ProductLines, @Provinces, @SourceChannels, @SourceWebsites, @Method, @now, @me)",
            new { v.Name, v.Priority, v.IsActive, v.ProductLines, v.Provinces, v.SourceChannels, v.SourceWebsites, v.Method, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await SaveMembersAsync(c, tx, id, v.Members, ct);
        await _audit.WriteAsync(c, tx, "lead_assignment_rule.created", "LEAD_ASSIGNMENT_RULE", id, null, v, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Lead assignment rule {RuleId} '{Name}' created by {UserId}", id, v.Name, _user.UserId);
        return await GetAsync(c, null, id, ct);
    }

    public async Task<AssignmentRuleDto> UpdateAsync(long id, AssignmentRuleInput input, CancellationToken ct)
    {
        var v = Validate(input);
        var rv = CrmSql.ParseRowVersion(input.RowVersion);
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var old = await GetAsync(c, tx, id, ct);
        await EnsureMembersAsync(c, tx, v.Members, ct);
        var n = await c.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.LeadAssignmentRules SET Name=@Name, Priority=@Priority, IsActive=@IsActive, ProductLines=@ProductLines, Provinces=@Provinces,
  SourceChannels=@SourceChannels, SourceWebsites=@SourceWebsites, Method=@Method, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND RowVersion=@rv AND IsDeleted=0",
            new { id, rv, v.Name, v.Priority, v.IsActive, v.ProductLines, v.Provinces, v.SourceChannels, v.SourceWebsites, v.Method, now = _clock.UtcNow, me = _user.UserId },
            tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The rule was modified by someone else. Reload and try again.");
        await SaveMembersAsync(c, tx, id, v.Members, ct);
        await _audit.WriteAsync(c, tx, "lead_assignment_rule.updated", "LEAD_ASSIGNMENT_RULE", id, old, v, ct);
        await tx.CommitAsync(ct);
        return await GetAsync(c, null, id, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var old = await GetAsync(c, tx, id, ct);
        await c.ExecuteAsync(new CommandDefinition("UPDATE crm.LeadAssignmentRules SET IsDeleted=1, IsActive=0, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, now = _clock.UtcNow, me = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(c, tx, "lead_assignment_rule.deleted", "LEAD_ASSIGNMENT_RULE", id, new { old.Name, old.Priority }, null, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Which rule and owner a lead with these facts would get now (preview in the rules UI; changes nothing).</summary>
    public async Task<object> TestAsync(AssignmentFacts facts, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var d = await ChooseByRulesAsync(c, tx, facts with
        {
            ProductLine = CrmSql.Upper(facts.ProductLine), SourceChannel = CrmSql.Upper(facts.SourceChannel) ?? "MANUAL",
            SourceWebsite = facts.SourceWebsite is null ? null : ContactNormalizer.ExtractDomain(facts.SourceWebsite)
        }, ct);
        await tx.RollbackAsync(ct); // a preview must not advance the round-robin pointer
        var name = d?.OwnerUserId is { } uid
            ? await c.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT FullName FROM sec.Users WHERE Id=@uid", new { uid }, cancellationToken: ct)) : null;
        return new { matched = d is not null, ruleId = d?.RuleId, ownerUserId = d?.OwnerUserId, ownerName = name, detail = d?.Detail };
    }

    /// <summary>Applies the rules inside the intake transaction (the caller holds the crm:lead-assignment applock). Null = no rule applies.</summary>
    internal static async Task<AssignmentDecision?> ChooseByRulesAsync(IDbConnection c, IDbTransaction tx, AssignmentFacts facts, CancellationToken ct)
    {
        var rules = (await c.QueryAsync<RuleRow>(new CommandDefinition(
            "SELECT * FROM crm.LeadAssignmentRules WITH (UPDLOCK) WHERE IsDeleted=0 AND IsActive=1", transaction: tx, cancellationToken: ct))).ToList();
        if (rules.Count == 0) return null;
        foreach (var spec in AssignmentRuleMatcher.Matching(rules.Select(ToSpec), facts))
        {
            var members = (await c.QueryAsync<MemberLoad>(new CommandDefinition(@"
SELECT u.Id AS UserId,
       (SELECT COUNT(*) FROM crm.Leads l WHERE l.OwnerUserId = u.Id AND l.IsDeleted = 0 AND l.Status IN ('NEW','CONTACTED','NURTURING','QUALIFIED')) AS OpenLeadCount,
       (SELECT MAX(l.AssignedAt) FROM crm.Leads l WHERE l.OwnerUserId = u.Id) AS LastAssignedAt
FROM crm.LeadAssignmentRuleMembers m JOIN sec.Users u ON u.Id = m.UserId
WHERE m.RuleId=@id AND u.IsActive=1 AND u.IsDeleted=0", new { id = spec.Id }, tx, cancellationToken: ct))).ToList();
            var owner = spec.Method == AssignmentMethods.LeastLoaded
                ? AssignmentRuleMatcher.PickLeastLoaded(members)
                : AssignmentRuleMatcher.PickRoundRobin(members.Select(m => m.UserId).ToList(), spec.LastAssignedUserId);
            if (owner is null) continue; // every member inactive: try the next matching rule
            await c.ExecuteAsync(new CommandDefinition(@"UPDATE crm.LeadAssignmentRules
SET LastAssignedUserId=@owner, AssignedCount=AssignedCount+1, LastAssignedAt=SYSUTCDATETIME() WHERE Id=@id", new { owner, id = spec.Id }, tx, cancellationToken: ct));
            var method = spec.Method == AssignmentMethods.LeastLoaded ? "least loaded" : "round robin";
            return new AssignmentDecision(owner, spec.Id, "RULE", $"Rule '{spec.Name}' ({method} among {members.Count} member(s)).");
        }
        return null;
    }
}

using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Leads;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Workspace;

/// <summary>Active lead-scoring configuration from core.Settings (key leads.scoring), cached briefly; built-in defaults when none saved.</summary>
public sealed class LeadScoringConfigProvider : ILeadScoringConfigProvider
{
    private const string CacheKey = "workspace:lead-scoring";
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private readonly IMemoryCache _cache;
    private readonly IDbConnectionFactory _db;

    public LeadScoringConfigProvider(IMemoryCache cache, IDbConnectionFactory db) { _cache = cache; _db = db; }

    public async Task<LeadScoringConfig> GetAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue(CacheKey, out LeadScoringConfig? cfg) && cfg is not null) return cfg;
        await using var conn = await _db.OpenAsync(ct);
        var (stored, _, _) = await WorkspaceSettingsStore.GetAsync<LeadScoringConfig?>(conn, null, LeadScoringConfig.SettingsKey, null, ct);
        cfg = stored is not null && stored.Validate().Count == 0 ? stored.Normalized() : LeadScoringConfig.Default;
        _cache.Set(CacheKey, cfg, Ttl);
        return cfg;
    }

    public void Invalidate() => _cache.Remove(CacheKey);
}

public sealed record LeadScoringSettingsDto(LeadScoringConfig Config, LeadScoringConfig Defaults, bool IsDefault, DateTime? UpdatedAt, long? UpdatedBy);
public sealed record LeadRescoreResult(int Scanned, int Changed, IReadOnlyDictionary<string, int> GradeCounts);
public sealed record LeadScorePreviewRequest(LeadScoringConfig Config, LeadScoringInput Input);

/// <summary>Administration of the lead-scoring rules (settings.manage) and bulk re-scoring of open leads with the active rules.</summary>
public sealed class LeadScoringSettingsService
{
    private const int BatchSize = 200;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly LeadScoringConfigProvider _provider;
    private readonly ILogger<LeadScoringSettingsService> _log;

    public LeadScoringSettingsService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IClock clock, LeadScoringConfigProvider provider,
        ILogger<LeadScoringSettingsService> log)
    { _db = db; _user = user; _audit = audit; _clock = clock; _provider = provider; _log = log; }

    public async Task<LeadScoringSettingsDto> GetAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var (stored, at, by) = await WorkspaceSettingsStore.GetAsync<LeadScoringConfig?>(conn, null, LeadScoringConfig.SettingsKey, null, ct);
        var active = stored is not null && stored.Validate().Count == 0 ? stored.Normalized() : LeadScoringConfig.Default;
        return new LeadScoringSettingsDto(active, LeadScoringConfig.Default, stored is null, at, by);
    }

    private static LeadScoringConfig Check(LeadScoringConfig? input)
    {
        if (input is null) throw ValidationException.For("config", "The scoring configuration is required.");
        var errors = input.Validate();
        if (errors.Count > 0) throw new ValidationException("The scoring configuration is invalid.", errors);
        return input.Normalized();
    }

    public async Task<LeadScoringSettingsDto> SaveAsync(LeadScoringConfig input, CancellationToken ct)
    {
        var cfg = Check(input);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (old, _, _) = await WorkspaceSettingsStore.GetAsync<LeadScoringConfig?>(conn, tx, LeadScoringConfig.SettingsKey, null, ct);
        await WorkspaceSettingsStore.SaveAsync(conn, tx, LeadScoringConfig.SettingsKey, cfg, _user.UserId, _clock.UtcNow, ct);
        await _audit.WriteAsync(conn, tx, "settings.lead_scoring_updated", "SETTINGS", null, old ?? LeadScoringConfig.Default, cfg, ct);
        await tx.CommitAsync(ct);
        _provider.Invalidate();
        _log.LogInformation("Lead scoring rules updated by {UserId}", _user.UserId);
        return await GetAsync(ct);
    }

    /// <summary>Back to the built-in rules (the stored row is removed).</summary>
    public async Task<LeadScoringSettingsDto> ResetAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SettingsConcurrency.CheckAsync(conn, tx, LeadScoringConfig.SettingsKey, ct);
        var (old, _, _) = await WorkspaceSettingsStore.GetAsync<LeadScoringConfig?>(conn, tx, LeadScoringConfig.SettingsKey, null, ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM core.Settings WHERE [Key]=@k", new { k = LeadScoringConfig.SettingsKey }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "settings.lead_scoring_reset", "SETTINGS", null, old, LeadScoringConfig.Default, ct);
        await tx.CommitAsync(ct);
        _provider.Invalidate();
        return await GetAsync(ct);
    }

    /// <summary>Scores sample facts with an unsaved configuration (what-if in the settings screen). Nothing is stored.</summary>
    public LeadScoreResult Preview(LeadScorePreviewRequest r)
    {
        if (r?.Input is null) throw ValidationException.For("input", "Sample lead facts are required.");
        return LeadScorer.Score(r.Input, Check(r.Config));
    }

    private sealed class LeadRow
    {
        public long Id { get; set; }
        public string? ProductLine { get; set; }
        public string? Industry { get; set; }
        public string? CompanySize { get; set; }
        public int? EmployeeCount { get; set; }
        public string RequestType { get; set; } = RequestTypes.Manual;
        public string? CompanyName { get; set; }
        public string? TaxCode { get; set; }
        public string? Email { get; set; }
        public string? NormalizedEmail { get; set; }
        public string? Phone { get; set; }
        public string? NormalizedPhone { get; set; }
        public string? Website { get; set; }
        public string? Needs { get; set; }
        public string? Message { get; set; }
        public decimal? Budget { get; set; }
        public bool? HasDecisionMaker { get; set; }
        public string? JobTitle { get; set; }
        public bool MarketingConsent { get; set; }
        public int? Score { get; set; }
        public string? Grade { get; set; }
        public string? Qualification { get; set; }
        public string? Priority { get; set; }
        public int Prior { get; set; }
    }

    /// <summary>
    /// Re-scores every lead that is not converted / deleted with the active rules (same facts as the per-lead re-score, including earlier
    /// registrations as engagement). Runs in batches of 200, one transaction per batch; one summary audit entry.
    /// </summary>
    public async Task<LeadRescoreResult> RescoreAllAsync(CancellationToken ct)
    {
        var cfg = await _provider.GetAsync(ct);
        var scanned = 0; var changed = 0; long lastId = 0;
        var grades = new Dictionary<string, int> { ["HOT"] = 0, ["WARM"] = 0, ["COLD"] = 0 };
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        while (true)
        {
            var rows = (await conn.QueryAsync<LeadRow>(new CommandDefinition(@"
SELECT TOP (@take) l.Id, l.ProductLine, l.Industry, l.CompanySize, l.EmployeeCount, l.RequestType, l.CompanyName, l.TaxCode, l.Email, l.NormalizedEmail,
       l.Phone, l.NormalizedPhone, l.Website, l.Needs, l.Message, l.Budget, l.HasDecisionMaker, l.JobTitle, l.MarketingConsent,
       l.Score, l.Grade, l.Qualification, l.Priority,
       (SELECT COUNT(*) FROM crm.Leads o WHERE o.IsDeleted = 0 AND o.Id < l.Id
          AND ((l.NormalizedPhone IS NOT NULL AND o.NormalizedPhone = l.NormalizedPhone) OR (l.Email IS NOT NULL AND o.NormalizedEmail = l.Email)
               OR (l.TaxCode IS NOT NULL AND o.TaxCode = l.TaxCode))) AS Prior
FROM crm.Leads l WHERE l.IsDeleted = 0 AND l.Status <> @converted AND l.Id > @lastId ORDER BY l.Id",
                new { take = BatchSize, lastId, converted = LeadStatuses.Converted }, cancellationToken: ct))).ToList();
            if (rows.Count == 0) break;
            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var l in rows)
            {
                var s = LeadScorer.Score(new LeadScoringInput
                {
                    ProductLine = l.ProductLine, Industry = l.Industry, CompanySize = l.CompanySize, EmployeeCount = l.EmployeeCount, RequestType = l.RequestType,
                    CompanyName = l.CompanyName, TaxCode = l.TaxCode, Email = l.Email, Phone = l.NormalizedPhone ?? l.Phone, Website = l.Website, Needs = l.Needs,
                    Message = l.Message, Budget = l.Budget, HasDecisionMaker = l.HasDecisionMaker, JobTitle = l.JobTitle, InteractionCount = l.Prior,
                    MarketingConsent = l.MarketingConsent, Engagement = await XFlow.Crm.Infrastructure.Crm.LeadEngagement.LoadAsync(conn, tx, l.Id, ct)
                }, cfg);
                grades[s.Grade]++;
                if (s.Score != l.Score || s.Grade != l.Grade || s.Qualification != l.Qualification || s.Priority != l.Priority) changed++;
                await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Leads SET Score=@Score, Grade=@Grade, Qualification=@Qualification, ScoreReasonsJson=@reasons, ScoredAt=@now, Priority=@Priority
WHERE Id=@Id AND IsDeleted=0",
                    new { l.Id, s.Score, s.Grade, s.Qualification, reasons = JsonDefaults.Serialize(s.Reasons), s.Priority, now }, tx, cancellationToken: ct));
            }
            await tx.CommitAsync(ct);
            scanned += rows.Count;
            lastId = rows[^1].Id;
        }
        await _audit.WriteAsync(conn, null, "leads.rescored_all", "SETTINGS", null, null, new { scanned, changed, grades }, ct);
        _log.LogInformation("Bulk lead re-score by {UserId}: {Scanned} scanned, {Changed} changed", _user.UserId, scanned, changed);
        return new LeadRescoreResult(scanned, changed, grades);
    }
}

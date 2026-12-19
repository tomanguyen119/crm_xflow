using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.CustomerSuccess;

public sealed class CustomerHealthDto
{
    public long CustomerId { get; set; }
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerStatus { get; set; } = "";
    public long? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public int Score { get; set; }
    public string Band { get; set; } = "";
    public int? PreviousScore { get; set; }
    public string? PreviousBand { get; set; }
    public DateTime? BandChangedAt { get; set; }
    public decimal OverdueAmount { get; set; }
    public int MaxOverdueDays { get; set; }
    public int OpenTickets { get; set; }
    public int SlaBreachedTickets { get; set; }
    public decimal? CsatAverage { get; set; }
    public int CsatResponses { get; set; }
    public int LateProjects { get; set; }
    public int DaysSinceLastContact { get; set; }
    public int ExpiringServices { get; set; }
    public DateTime ComputedAt { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string FactorsJson { get; set; } = "[]";
    /// <summary>All factors, the largest penalty first (penalty 0 = not contributing).</summary>
    public IReadOnlyList<HealthFactor> Factors =>
        JsonSerializer.Deserialize<List<HealthFactor>>(FactorsJson, JsonDefaults.Options) ?? new List<HealthFactor>();
    public List<HealthHistoryPoint>? History { get; set; }
}

public sealed record HealthHistoryPoint(int Score, string Band, DateTime ComputedAt);

public sealed record HealthListQuery(string? Band, long? OwnerUserId, bool? RiskOnly);

public sealed record HealthScanResult(int Customers, int BandChanges, int InstalledProductStatusChanges);

/// <summary>
/// Customer health score: real metrics (receivables, tickets/SLA/CSAT, projects, activities, contract services) → <see cref="HealthScorer"/>
/// with the configurable <see cref="HealthSettings"/> → snapshot cs.CustomerHealth (+ history). A band change writes an audit row, publishes
/// customer.health_changed and, when the band worsens, notifies the customer owner. Recomputed by <see cref="CustomerHealthWorker"/>,
/// after contract / project changes (<see cref="InstalledBaseSyncHandler"/>) and on demand.
/// </summary>
public sealed class CustomerHealthService
{
    private const int BatchSize = 300;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly INotificationWriter _notify;
    private readonly IClock _clock;
    private readonly ILogger<CustomerHealthService> _log;

    public CustomerHealthService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, INotificationWriter notify,
        IClock clock, ILogger<CustomerHealthService> log)
    { _db = db; _user = user; _audit = audit; _events = events; _notify = notify; _clock = clock; _log = log; }

    internal const string SnapshotSelect = @"
SELECT h.CustomerId, cu.Code AS CustomerCode, cu.Name AS CustomerName, cu.Status AS CustomerStatus, cu.OwnerUserId, u.FullName AS OwnerName,
       h.Score, h.Band, h.PreviousScore, h.PreviousBand, h.BandChangedAt, h.OverdueAmount, h.MaxOverdueDays, h.OpenTickets, h.SlaBreachedTickets,
       h.CsatAverage, h.CsatResponses, h.LateProjects, h.DaysSinceLastContact, h.ExpiringServices, h.ComputedAt, h.FactorsJson
FROM cs.CustomerHealth h
JOIN crm.Customers cu ON cu.Id = h.CustomerId
LEFT JOIN sec.Users u ON u.Id = cu.OwnerUserId";

    /// <summary>Customers that are scored: ACTIVE, or holding a signed contract.</summary>
    private const string ScoredCustomers = @"cu.IsDeleted = 0 AND (cu.Status = 'ACTIVE' OR EXISTS (SELECT 1 FROM sales.Contracts sc
  WHERE sc.CustomerId = cu.Id AND sc.IsDeleted = 0 AND sc.Status IN ('SIGNED','IN_PROGRESS','COMPLETED')))";

    // ------------------------------------------------------------------ settings
    public async Task<HealthSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        await SettingsConcurrency.TrackAsync(conn, null, HealthSettings.SettingsKey, ct);
        return await LoadSettingsAsync(conn, null, ct);
    }

    internal static async Task<HealthSettings> LoadSettingsAsync(IDbConnection conn, IDbTransaction? tx, CancellationToken ct)
    {
        var json = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WHERE [Key] = @k", new { k = HealthSettings.SettingsKey }, tx, cancellationToken: ct));
        if (string.IsNullOrWhiteSpace(json)) return new HealthSettings();
        try { return JsonSerializer.Deserialize<HealthSettings>(json, JsonDefaults.Options) ?? new HealthSettings(); }
        catch (JsonException) { return new HealthSettings(); }
    }

    public async Task<HealthSettings> SaveSettingsAsync(HealthSettings input, CancellationToken ct = default)
    {
        input.Validate();
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SettingsConcurrency.CheckAsync(conn, tx, HealthSettings.SettingsKey, ct);
        var before = await LoadSettingsAsync(conn, tx, ct);
        var json = JsonSerializer.Serialize(input, JsonDefaults.Options);
        await conn.ExecuteAsync(new CommandDefinition(@"
MERGE core.Settings AS t USING (SELECT @k AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET ValueJson = @json, IsSecret = 0, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @uid
WHEN NOT MATCHED THEN INSERT ([Key], ValueJson, IsSecret, UpdatedBy) VALUES (@k, @json, 0, @uid);",
            new { k = HealthSettings.SettingsKey, json, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "SETTINGS_UPDATED", "SETTINGS", null, new { key = HealthSettings.SettingsKey, before }, new { key = HealthSettings.SettingsKey, after = input }, ct);
        await SettingsConcurrency.TrackAsync(conn, tx, HealthSettings.SettingsKey, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Customer health settings updated by {UserId}", _user.UserId);
        return input;
    }

    // ------------------------------------------------------------------ queries
    /// <summary>Snapshot of a customer the caller may see (customer owner data scope); computed now when none exists yet.</summary>
    public async Task<CustomerHealthDto> GetAsync(long customerId, CancellationToken ct = default)
    {
        await EnsureVisibleAsync(customerId, ct);
        var dto = await LoadSnapshotAsync(customerId, ct);
        if (dto is null)
        {
            await RecomputeSystemAsync(customerId, ct);
            dto = await LoadSnapshotAsync(customerId, ct) ?? throw new NotFoundException("CustomerHealth", customerId);
        }
        await using var conn = await _db.OpenAsync(ct);
        dto.History = (await conn.QueryAsync<HealthHistoryPoint>(new CommandDefinition(@"
SELECT TOP 30 Score, Band, ComputedAt FROM cs.CustomerHealthHistory WHERE CustomerId = @customerId ORDER BY ComputedAt DESC, Id DESC",
            new { customerId }, cancellationToken: ct))).Reverse().ToList();
        return dto;
    }

    private async Task<CustomerHealthDto?> LoadSnapshotAsync(long customerId, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<CustomerHealthDto>(new CommandDefinition(
            $"{SnapshotSelect} WHERE h.CustomerId = @customerId", new { customerId }, cancellationToken: ct));
    }

    /// <summary>Churn-risk list (default: AT_RISK and CRITICAL), lowest score first, data scope of the customer owner.</summary>
    public async Task<PagedResult<CustomerHealthDto>> ListAsync(HealthListQuery q, PageRequest page, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        var where = new List<string> { "cu.IsDeleted = 0", scope };
        var band = CrmSql.Upper(q.Band);
        if (band is not null)
        {
            if (!HealthBands.All.Contains(band)) throw ValidationException.For("band", $"band must be one of: {string.Join(", ", HealthBands.All)}.");
            where.Add("h.Band = @band"); p.Add("band", band);
        }
        else if (q.RiskOnly != false) where.Add("h.Band IN ('AT_RISK','CRITICAL')");
        if (q.OwnerUserId is not null) { where.Add("cu.OwnerUserId = @owner"); p.Add("owner", q.OwnerUserId); }
        if (CrmSql.LikePattern(page.Search) is { } like) { where.Add(@"(cu.Name LIKE @like ESCAPE '\' OR cu.Code LIKE @like ESCAPE '\')"); p.Add("like", like); }
        var order = page.SortBy is null ? "h.Score ASC" : CrmSql.OrderBy(page.SortBy, page.SortDesc,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["score"] = "h.Score", ["customerName"] = "cu.Name", ["overdueAmount"] = "h.OverdueAmount", ["computedAt"] = "h.ComputedAt",
                ["daysSinceLastContact"] = "h.DaysSinceLastContact"
            }, "h.Score");
        var w = string.Join(" AND ", where);
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM cs.CustomerHealth h JOIN crm.Customers cu ON cu.Id = h.CustomerId WHERE {w}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<CustomerHealthDto>(new CommandDefinition(
            $"{SnapshotSelect} WHERE {w} ORDER BY {order}, h.CustomerId OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<CustomerHealthDto>(items, total, page.SafePage, page.SafePageSize);
    }

    /// <summary>Counts per band in the caller's scope (page header tiles).</summary>
    public async Task<IReadOnlyDictionary<string, int>> SummaryAsync(CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<(string Band, int Count)>(new CommandDefinition($@"
SELECT h.Band, COUNT(*) FROM cs.CustomerHealth h JOIN crm.Customers cu ON cu.Id = h.CustomerId
WHERE cu.IsDeleted = 0 AND {scope} GROUP BY h.Band", p, cancellationToken: ct));
        var d = HealthBands.All.ToDictionary(b => b, _ => 0);
        foreach (var (b, n) in rows) d[b] = n;
        return d;
    }

    internal async Task EnsureVisibleAsync(long customerId, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "cu.OwnerUserId");
        p.Add("id", customerId);
        await using var conn = await _db.OpenAsync(ct);
        var ok = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(
            $"SELECT 1 FROM crm.Customers cu WHERE cu.Id = @id AND cu.IsDeleted = 0 AND {scope}", p, cancellationToken: ct));
        if (ok is null) throw new NotFoundException("Customer", customerId);
    }

    // ------------------------------------------------------------------ computation
    /// <summary>On-demand recomputation by a user (customer must be in the caller's scope).</summary>
    public async Task<CustomerHealthDto> RecomputeAsync(long customerId, CancellationToken ct = default)
    {
        await EnsureVisibleAsync(customerId, ct);
        await RecomputeSystemAsync(customerId, ct);
        _log.LogInformation("Customer {CustomerId} health recomputed on demand by {UserId}", customerId, _user.UserId);
        return await GetAsync(customerId, ct);
    }

    /// <summary>Recomputes one customer without a scope check (handlers / worker). Returns true when the band changed.</summary>
    public async Task<bool> RecomputeSystemAsync(long customerId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var settings = await LoadSettingsAsync(conn, null, ct);
        var today = VietnamTime.Today(_clock);
        var metrics = await LoadMetricsAsync(conn, new[] { customerId }, settings, today, ct);
        if (!metrics.TryGetValue(customerId, out var m)) return false;
        return await PersistAsync(conn, customerId, m, HealthScorer.Score(m, settings), ct);
    }

    /// <summary>Full scan (worker / "recompute all"): refreshes installed-product statuses then scores every scored customer in batches.</summary>
    public async Task<HealthScanResult> ScanAllAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var today = VietnamTime.Today(_clock);
        var statusChanges = await InstalledBase.RefreshStatusesAsync(conn, today, ct);
        var settings = await LoadSettingsAsync(conn, null, ct);
        var ids = (await conn.QueryAsync<long>(new CommandDefinition(
            $"SELECT cu.Id FROM crm.Customers cu WHERE {ScoredCustomers} ORDER BY cu.Id", cancellationToken: ct))).ToList();
        int changes = 0;
        foreach (var batch in ids.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var metrics = await LoadMetricsAsync(conn, batch, settings, today, ct);
            foreach (var (id, m) in metrics)
                if (await PersistAsync(conn, id, m, HealthScorer.Score(m, settings), ct)) changes++;
        }
        _log.LogInformation("Customer health scan: {Customers} customers, {Changes} band change(s), {Statuses} installed product status change(s)",
            ids.Count, changes, statusChanges);
        return new HealthScanResult(ids.Count, changes, statusChanges);
    }

    private sealed class MetricsRow
    {
        public long CustomerId { get; set; }
        public DateTime CreatedAt { get; set; }
        public decimal OverdueAmount { get; set; }
        public int OverdueInstallments { get; set; }
        public DateTime? OldestOverdueDue { get; set; }
        public int OpenTickets { get; set; }
        public int SlaBreachedTickets { get; set; }
        public decimal? CsatAverage { get; set; }
        public int CsatResponses { get; set; }
        public int LateProjects { get; set; }
        public int AmberProjects { get; set; }
        public DateTime? LastContactAt { get; set; }
        public int ExpiringServices { get; set; }
        public DateTime? NextServiceExpiry { get; set; }
        public decimal? LowestUsagePercent { get; set; }
    }

    /// <summary>Per-contract service coverage end (maintenance follows warranty); counted as expiring when it falls in the window and no
    /// other payable contract of the customer covers a later date (renewed).</summary>
    private const string ServiceEndSql = "COALESCE(sc.MaintenanceEndDate, sc.WarrantyEndDate)";

    internal static async Task<Dictionary<long, HealthMetrics>> LoadMetricsAsync(IDbConnection conn, IReadOnlyCollection<long> customerIds, HealthSettings s,
        DateTime today, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var expiring = $@"FROM sales.Contracts sc WHERE sc.CustomerId = cu.Id AND sc.IsDeleted = 0 AND sc.Status IN ('SIGNED','IN_PROGRESS','COMPLETED')
  AND {ServiceEndSql} BETWEEN @today AND @expiryTo
  AND NOT EXISTS (SELECT 1 FROM sales.Contracts s2 WHERE s2.CustomerId = cu.Id AND s2.IsDeleted = 0 AND s2.Id <> sc.Id
                  AND s2.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND COALESCE(s2.MaintenanceEndDate, s2.WarrantyEndDate) > {ServiceEndSql})";
        var openProject = "p.CustomerId = cu.Id AND p.IsDeleted = 0";
        var rows = await conn.QueryAsync<MetricsRow>(new CommandDefinition($@"
SELECT cu.Id AS CustomerId, cu.CreatedAt,
  (SELECT COALESCE(SUM(r.RemainingAmount), 0) FROM sales.vReceivables r WHERE r.CustomerId = cu.Id AND r.IsOverdue = 1) AS OverdueAmount,
  (SELECT COUNT(*) FROM sales.vReceivables r WHERE r.CustomerId = cu.Id AND r.IsOverdue = 1) AS OverdueInstallments,
  (SELECT MIN(r.DueDate) FROM sales.vReceivables r WHERE r.CustomerId = cu.Id AND r.IsOverdue = 1) AS OldestOverdueDue,
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.CustomerId = cu.Id AND t.IsDeleted = 0 AND t.Status NOT IN ('RESOLVED','WAITING_CONFIRMATION','CLOSED')) AS OpenTickets,
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.CustomerId = cu.Id AND t.IsDeleted = 0
     AND ({DeliveryFilters.TicketSlaOverdue} OR ((t.ResponseBreached = 1 OR t.ResolutionBreached = 1) AND t.CreatedAt >= @slaSince))) AS SlaBreachedTickets,
  (SELECT CAST(AVG(CAST(t.SatisfactionScore AS DECIMAL(6,2))) AS DECIMAL(4,2)) FROM sup.Tickets t WHERE t.CustomerId = cu.Id AND t.IsDeleted = 0
     AND t.SatisfactionScore IS NOT NULL AND COALESCE(t.ClosedAt, t.ResolvedAt, t.UpdatedAt, t.CreatedAt) >= @csatSince) AS CsatAverage,
  (SELECT COUNT(*) FROM sup.Tickets t WHERE t.CustomerId = cu.Id AND t.IsDeleted = 0
     AND t.SatisfactionScore IS NOT NULL AND COALESCE(t.ClosedAt, t.ResolvedAt, t.UpdatedAt, t.CreatedAt) >= @csatSince) AS CsatResponses,
  (SELECT COUNT(*) FROM prj.Projects p WHERE {openProject}
     AND ({DeliveryFilters.ProjectLate} OR (p.HealthStatus = 'RED' AND p.Status NOT IN ('COMPLETED','CANCELLED')))) AS LateProjects,
  (SELECT COUNT(*) FROM prj.Projects p WHERE {openProject} AND p.HealthStatus = 'AMBER' AND p.Status NOT IN ('COMPLETED','CANCELLED','WARRANTY')
     AND NOT {DeliveryFilters.ProjectLate}) AS AmberProjects,
  (SELECT MAX(a.ActivityAt) FROM crm.Activities a WHERE a.CustomerId = cu.Id AND a.IsDeleted = 0 AND a.ActivityAt <= @now) AS LastContactAt,
  (SELECT COUNT(*) {expiring}) AS ExpiringServices,
  (SELECT MIN({ServiceEndSql}) {expiring}) AS NextServiceExpiry,
  (SELECT CAST(MIN(cp.ActiveUsers * 100.0 / cp.Quantity) AS DECIMAL(9,2)) FROM cs.CustomerProducts cp
     WHERE cp.CustomerId = cu.Id AND cp.Status = 'ACTIVE' AND cp.ItemType = 'LICENSE' AND cp.Quantity > 0
       AND cp.ActiveUsers IS NOT NULL AND cp.ActiveUsersUpdatedAt >= @usageSince) AS LowestUsagePercent
FROM crm.Customers cu WHERE cu.Id IN @ids",
            new
            {
                ids = customerIds, today = today.Date, expiryTo = today.Date.AddDays(s.ExpiringWithinDays), now,
                slaSince = now.AddDays(-s.SlaLookbackDays), csatSince = now.AddDays(-s.CsatLookbackDays),
                usageSince = now.AddDays(-s.UsageLookbackDays)
            }, cancellationToken: ct, commandTimeout: 120));
        return rows.ToDictionary(r => r.CustomerId, r =>
        {
            var lastDay = VietnamTime.Today(r.LastContactAt ?? r.CreatedAt);
            return new HealthMetrics
            {
                OverdueAmount = r.OverdueAmount, OverdueInstallments = r.OverdueInstallments,
                MaxOverdueDays = r.OldestOverdueDue is { } due ? Math.Max(0, (today.Date - due.Date).Days) : 0,
                OpenTickets = r.OpenTickets, SlaBreachedTickets = r.SlaBreachedTickets, CsatAverage = r.CsatAverage, CsatResponses = r.CsatResponses,
                LateProjects = r.LateProjects, AmberProjects = r.AmberProjects,
                DaysSinceLastContact = Math.Max(0, (today.Date - lastDay.Date).Days), LastContactAt = r.LastContactAt,
                ExpiringServices = r.ExpiringServices, NextServiceExpiry = r.NextServiceExpiry, LowestUsagePercent = r.LowestUsagePercent,
            };
        });
    }

    private sealed class Existing { public int Score { get; set; } public string Band { get; set; } = ""; }

    /// <summary>Upserts the snapshot (own transaction); on a band change: history, audit, customer.health_changed, owner notification.</summary>
    private async Task<bool> PersistAsync(SqlConnection conn, long customerId, HealthMetrics m, HealthResult r, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await conn.QuerySingleOrDefaultAsync<Existing>(new CommandDefinition(
            "SELECT Score, Band FROM cs.CustomerHealth WITH (UPDLOCK, HOLDLOCK) WHERE CustomerId = @customerId", new { customerId }, tx, cancellationToken: ct));
        var factorsJson = JsonSerializer.Serialize(r.Factors, JsonDefaults.Options);
        // a customer scored for the first time is compared with HEALTHY, so only a first snapshot at risk is announced
        var previousBand = old?.Band ?? HealthBands.Healthy;
        var bandChanged = previousBand != r.Band;
        await conn.ExecuteAsync(new CommandDefinition(@"
MERGE cs.CustomerHealth AS t USING (SELECT @customerId AS CustomerId) AS s ON t.CustomerId = s.CustomerId
WHEN MATCHED THEN UPDATE SET PreviousScore = t.Score, PreviousBand = t.Band, Score = @Score, Band = @Band,
    BandChangedAt = CASE WHEN t.Band <> @Band THEN SYSUTCDATETIME() ELSE t.BandChangedAt END, FactorsJson = @factorsJson,
    OverdueAmount = @OverdueAmount, MaxOverdueDays = @MaxOverdueDays, OpenTickets = @OpenTickets, SlaBreachedTickets = @SlaBreachedTickets,
    CsatAverage = @CsatAverage, CsatResponses = @CsatResponses, LateProjects = @lateProjects, DaysSinceLastContact = @DaysSinceLastContact,
    ExpiringServices = @ExpiringServices, ComputedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT (CustomerId, Score, Band, BandChangedAt, FactorsJson, OverdueAmount, MaxOverdueDays, OpenTickets, SlaBreachedTickets,
    CsatAverage, CsatResponses, LateProjects, DaysSinceLastContact, ExpiringServices, ComputedAt)
  VALUES (@customerId, @Score, @Band, CASE WHEN @Band <> 'HEALTHY' THEN SYSUTCDATETIME() END, @factorsJson, @OverdueAmount, @MaxOverdueDays, @OpenTickets,
    @SlaBreachedTickets, @CsatAverage, @CsatResponses, @lateProjects, @DaysSinceLastContact, @ExpiringServices, SYSUTCDATETIME());",
            new
            {
                customerId, r.Score, r.Band, factorsJson, m.OverdueAmount, m.MaxOverdueDays, m.OpenTickets, m.SlaBreachedTickets, m.CsatAverage,
                m.CsatResponses, lateProjects = m.LateProjects + m.AmberProjects, m.DaysSinceLastContact, m.ExpiringServices
            }, tx, cancellationToken: ct));
        if (old is null || old.Score != r.Score || old.Band != r.Band)
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO cs.CustomerHealthHistory (CustomerId, Score, Band, ComputedAt) VALUES (@customerId, @Score, @Band, SYSUTCDATETIME())",
                new { customerId, r.Score, r.Band }, tx, cancellationToken: ct));
        if (bandChanged)
        {
            var c = await conn.QuerySingleAsync<(string Code, string Name, long? OwnerUserId, string? Email)>(new CommandDefinition(
                "SELECT Code, Name, OwnerUserId, Email FROM crm.Customers WHERE Id = @customerId", new { customerId }, tx, cancellationToken: ct));
            var contributing = r.Factors.Where(f => f.Penalty > 0).Select(f => new { code = f.Code, penalty = f.Penalty, weight = f.Weight, value = f.Value }).ToList();
            await _audit.WriteAsync(conn, tx, "CUSTOMER_HEALTH_CHANGED", "CUSTOMER", customerId,
                new { band = previousBand, score = old?.Score }, new { band = r.Band, score = r.Score, factors = contributing }, ct);
            var worsened = HealthBands.Severity(r.Band) > HealthBands.Severity(previousBand);
            await _events.PublishAsync(conn, tx, new DomainEventMessage(CustomerSuccessEvents.HealthChanged, "CUSTOMER", customerId, new
            {
                customer = new { id = customerId, code = c.Code, name = c.Name, ownerUserId = c.OwnerUserId, email = c.Email },
                customerId, fromBand = previousBand, toBand = r.Band, score = r.Score, previousScore = old?.Score, worsened,
                daysSinceLastContact = m.DaysSinceLastContact, overdueAmount = m.OverdueAmount, factors = contributing
            }), ct);
            if (worsened && c.OwnerUserId is { } owner)
                await _notify.NotifyAsync(conn, tx, owner, "CUSTOMER_HEALTH_CHANGED",
                    $"Khách hàng {c.Name} chuyển sang mức {BandLabel(r.Band)} (điểm {r.Score}/100)",
                    "Các yếu tố: " + string.Join(", ", contributing.Select(f => FactorLabel(f.code))), $"/customers/{customerId}", "CUSTOMER", customerId, ct);
        }
        await tx.CommitAsync(ct);
        if (bandChanged) _log.LogInformation("Customer {CustomerId} health {From} -> {To} (score {Score})", customerId, previousBand, r.Band, r.Score);
        return bandChanged;
    }

    private static string BandLabel(string band) => band switch
    {
        HealthBands.Critical => "nguy cấp", HealthBands.AtRisk => "có rủi ro", _ => "khỏe mạnh"
    };

    private static string FactorLabel(string code) => code switch
    {
        HealthFactorCodes.OverdueDebt => "công nợ quá hạn",
        HealthFactorCodes.SlaBreaches => "ticket vi phạm SLA",
        HealthFactorCodes.OpenTickets => "ticket đang mở",
        HealthFactorCodes.LowCsat => "CSAT thấp",
        HealthFactorCodes.LateProjects => "dự án trễ",
        HealthFactorCodes.Inactivity => "lâu không liên hệ",
        HealthFactorCodes.ExpiringServices => "dịch vụ sắp hết hạn",
        _ => code
    };
}

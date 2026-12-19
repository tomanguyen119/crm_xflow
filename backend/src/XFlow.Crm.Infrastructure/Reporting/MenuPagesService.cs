using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Sales;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Infrastructure.Reporting;

#pragma warning disable CS8618 // Dapper-materialised DTOs
public sealed class ProductModuleListItem
{
    public long Id { get; set; }
    public long ProductId { get; set; }
    public string ProductCode { get; set; }
    public string ProductName { get; set; }
    public string? ProductLine { get; set; }
    public bool ProductIsActive { get; set; }
    public string Code { get; set; }
    public string Name { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    /// <summary>Signed contracts (SIGNED / IN_PROGRESS / COMPLETED) with a line of this module.</summary>
    public int ContractCount { get; set; }
}

public sealed class AppendixListItem
{
    public long Id { get; set; }
    public long ContractId { get; set; }
    public string ContractCode { get; set; }
    public string ContractTitle { get; set; }
    public long CustomerId { get; set; }
    public string CustomerName { get; set; }
    public string AppendixNumber { get; set; }
    public string Title { get; set; }
    public DateTime EffectiveDate { get; set; }
    public string Status { get; set; }
    public decimal ValueDelta { get; set; }
    public string Currency { get; set; }
    public string? OwnerName { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class WebhookSubscriptionListItem
{
    public long Id { get; set; }
    public long ApplicationId { get; set; }
    public string ApplicationCode { get; set; }
    public string ApplicationName { get; set; }
    public bool ApplicationIsActive { get; set; }
    public string Name { get; set; }
    public string Url { get; set; }
    public string EventTypesCsv { get; set; }
    public IReadOnlyList<string> EventTypes => EventTypesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public bool IsActive { get; set; }
    public DateTime? LastDeliveryAt { get; set; }
    public string? LastDeliveryStatus { get; set; }
    public int PendingCount { get; set; }
    public int FailedCount { get; set; }
    public int SentLast7Days { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class WorkflowLimitRow
{
    public long Id { get; set; }
    public string Code { get; set; }
    public string Name { get; set; }
    public string Status { get; set; }
    public string TriggerEvent { get; set; }
    public int MaxRunsPerEntityPerDay { get; set; }
    public int RunsLast24h { get; set; }
    public int SkippedByLimitLast24h { get; set; }
    public int SkippedByDepthLast24h { get; set; }
}
#pragma warning restore CS8618

public sealed record ModuleListQuery(long? ProductId, string? ProductLine, bool? IsActive);
public sealed record AppendixListQuery(string? Status, long? ContractId, long? CustomerId, DateTime? From, DateTime? To);

/// <summary>Payment configuration overview: what is configured (never the secrets), the endpoints a bank connector / e-sign provider calls,
/// and the bank-transaction queue. Payment due reminders are the editable part (core.Settings workspace.reminders).</summary>
public sealed record PaymentSettingsOverview(
    bool BankWebhookConfigured, string BankWebhookPath, string TimestampHeader, string SignatureHeader,
    bool ESignConfigured, string? ESignProvider, bool ESignCallbackConfigured, string ESignCallbackPath,
    decimal QuotationAutoApproveBelow, bool SellerDetailsComplete, IReadOnlyList<string> MissingSellerFields,
    int UnmatchedBankTransactions, int PaymentsPendingConfirmation, int PaymentProofsPending,
    ReminderSettings Reminders, DateTime? RemindersUpdatedAt);

/// <summary>Automation engine limits (code constants and Automation:* configuration) and per-workflow run limits with their effect over the last 24 hours.</summary>
public sealed record AutomationSettingsOverview(
    int MaxCausationDepth, int MaxStepsPerExecution, int MaxDelayDays, int DefaultMaxRunsPerEntityPerDay,
    int StaleOpportunityDays, int DispatchIntervalSeconds, int ScanIntervalMinutes, int TaskOverdueLookbackDays, bool WorkersEnabled,
    int? IntegrationLogRetentionDays, int? MessageLogRetentionDays, bool AutoPurgeEnabled, IReadOnlyList<WorkflowLimitRow> Workflows);

/// <summary>
/// Read models behind the menu entries that had no list page of their own: module catalogue (all products), contract appendices
/// (all contracts, contract-owner data scope), webhook subscriptions (all applications), payment and automation settings overviews.
/// Read-only; changes go through the owning module's endpoints (audited there).
/// </summary>
public sealed class MenuPagesService
{
    /// <summary>Default of wf.Workflows.MaxRunsPerEntityPerDay (migration 0005).</summary>
    public const int DefaultMaxRunsPerEntityPerDay = 5;

    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly SalesOptions _sales;
    private readonly AutomationOptions _automation;
    private readonly IContractESignService _esign;
    private readonly IConfiguration _config;
    private readonly ILogger<MenuPagesService> _log;

    public MenuPagesService(IDbConnectionFactory db, ICurrentUser user, SalesOptions sales, AutomationOptions automation, IContractESignService esign,
        IConfiguration config, ILogger<MenuPagesService> log)
    { _db = db; _user = user; _sales = sales; _automation = automation; _esign = esign; _config = config; _log = log; }

    private void StaffOnly()
    {
        if (_user.CustomerId is not null || _user.DataScope == DataScope.Customer) throw new ForbiddenException();
    }

    private static string? Search(string? s) => string.IsNullOrWhiteSpace(s) ? null : $"%{s.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]")}%";

    // ------------------------------------------------------------------ module catalogue
    public async Task<PagedResult<ProductModuleListItem>> ListModulesAsync(ModuleListQuery q, PageRequest page, CancellationToken ct = default)
    {
        StaffOnly();
        var line = string.IsNullOrWhiteSpace(q.ProductLine) ? null : q.ProductLine.Trim().ToUpperInvariant();
        if (line is not null && !ProductLines.All.Contains(line)) throw ValidationException.For("productLine", $"Unknown product line '{line}'.");
        const string where = @"m.IsDeleted = 0 AND p.IsDeleted = 0 AND (@productId IS NULL OR m.ProductId = @productId) AND (@line IS NULL OR p.ProductLine = @line)
  AND (@active IS NULL OR m.IsActive = @active)
  AND (@search IS NULL OR m.Code LIKE @search OR m.Name LIKE @search OR p.Name LIKE @search OR p.Code LIKE @search)";
        var order = page.SortBy?.ToLowerInvariant() switch
        {
            "name" => "m.Name", "code" => "m.Code", "contracts" => "ContractCount",
            _ => "p.Name, m.Name"
        } + (page.SortBy is null ? "" : page.SortDesc ? " DESC" : " ASC");
        var args = new { q.ProductId, line, active = q.IsActive, search = Search(page.Search), offset = page.Offset, size = page.SafePageSize };
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT COUNT(*) FROM crm.ProductModules m JOIN crm.Products p ON p.Id = m.ProductId WHERE {where}", args, cancellationToken: ct));
        var items = (await conn.QueryAsync<ProductModuleListItem>(new CommandDefinition($@"
SELECT m.Id, m.ProductId, p.Code AS ProductCode, p.Name AS ProductName, p.ProductLine, p.IsActive AS ProductIsActive, m.Code, m.Name, m.Description, m.IsActive,
       (SELECT COUNT(DISTINCT ci.ContractId) FROM sales.ContractItems ci JOIN sales.Contracts c ON c.Id = ci.ContractId
        WHERE ci.ModuleId = m.Id AND c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED')) AS ContractCount
FROM crm.ProductModules m JOIN crm.Products p ON p.Id = m.ProductId
WHERE {where}
ORDER BY {order}, m.Id OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", args, cancellationToken: ct))).ToList();
        return new PagedResult<ProductModuleListItem>(items, total, page.SafePage, page.SafePageSize);
    }

    // ------------------------------------------------------------------ contract appendices
    public async Task<PagedResult<AppendixListItem>> ListAppendicesAsync(AppendixListQuery q, PageRequest page, CancellationToken ct = default)
    {
        StaffOnly();
        var status = string.IsNullOrWhiteSpace(q.Status) ? null : q.Status.Trim().ToUpperInvariant();
        if (status is not null && !AppendixStatuses.All.Contains(status)) throw ValidationException.For("status", $"Unknown status '{status}'.");
        if (q.From is not null && q.To is not null && q.To.Value.Date < q.From.Value.Date) throw ValidationException.For("to", "'to' must be on or after 'from'.");
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.AddDynamicParams(new
        {
            status, q.ContractId, q.CustomerId, from = q.From?.Date, toExcl = q.To?.Date.AddDays(1), search = Search(page.Search),
            offset = page.Offset, size = page.SafePageSize
        });
        var where = $@"a.IsDeleted = 0 AND c.IsDeleted = 0 AND {scope} AND (@status IS NULL OR a.Status = @status)
  AND (@ContractId IS NULL OR a.ContractId = @ContractId) AND (@CustomerId IS NULL OR c.CustomerId = @CustomerId)
  AND (@from IS NULL OR a.EffectiveDate >= @from) AND (@toExcl IS NULL OR a.EffectiveDate < @toExcl)
  AND (@search IS NULL OR a.AppendixNumber LIKE @search OR a.Title LIKE @search OR c.Code LIKE @search OR cu.Name LIKE @search)";
        const string from = "sales.ContractAppendices a JOIN sales.Contracts c ON c.Id = a.ContractId JOIN crm.Customers cu ON cu.Id = c.CustomerId";
        var order = page.SortBy?.ToLowerInvariant() switch
        {
            "effectivedate" => "a.EffectiveDate", "valuedelta" => "a.ValueDelta", "status" => "a.Status", "contract" => "c.Code",
            _ => "a.CreatedAt"
        } + (page.SortDesc ? " DESC" : " ASC");
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM {from} WHERE {where}", p, cancellationToken: ct));
        var items = (await conn.QueryAsync<AppendixListItem>(new CommandDefinition($@"
SELECT a.Id, a.ContractId, c.Code AS ContractCode, c.Title AS ContractTitle, c.CustomerId, cu.Name AS CustomerName, a.AppendixNumber, a.Title,
       CAST(a.EffectiveDate AS DATETIME2) AS EffectiveDate, a.Status, a.ValueDelta, c.Currency, u.FullName AS OwnerName, a.SubmittedAt, a.DecidedAt, a.CreatedAt
FROM {from} LEFT JOIN sec.Users u ON u.Id = c.OwnerUserId
WHERE {where}
ORDER BY {order}, a.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct))).ToList();
        return new PagedResult<AppendixListItem>(items, total, page.SafePage, page.SafePageSize);
    }

    // ------------------------------------------------------------------ webhook subscriptions
    public async Task<IReadOnlyList<WebhookSubscriptionListItem>> ListWebhookSubscriptionsAsync(long? applicationId, bool? isActive, string? search, CancellationToken ct = default)
    {
        StaffOnly();
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<WebhookSubscriptionListItem>(new CommandDefinition(@"
SELECT s.Id, s.ApplicationId, a.Code AS ApplicationCode, a.Name AS ApplicationName, a.IsActive AS ApplicationIsActive, s.Name, s.Url, s.EventTypesCsv, s.IsActive,
       s.LastDeliveryAt, s.CreatedAt,
       (SELECT TOP 1 x.Status FROM intg.IntegrationSyncLogs x WHERE x.SubscriptionId = s.Id ORDER BY x.CreatedAt DESC, x.Id DESC) AS LastDeliveryStatus,
       (SELECT COUNT(*) FROM intg.IntegrationSyncLogs x WHERE x.SubscriptionId = s.Id AND x.Status = 'PENDING') AS PendingCount,
       (SELECT COUNT(*) FROM intg.IntegrationSyncLogs x WHERE x.SubscriptionId = s.Id AND x.Status IN ('FAILED','DEAD')) AS FailedCount,
       (SELECT COUNT(*) FROM intg.IntegrationSyncLogs x WHERE x.SubscriptionId = s.Id AND x.Status = 'SENT' AND x.SentAt >= DATEADD(DAY, -7, SYSUTCDATETIME())) AS SentLast7Days
FROM intg.WebhookSubscriptions s JOIN intg.IntegrationApplications a ON a.Id = s.ApplicationId
WHERE (@applicationId IS NULL OR s.ApplicationId = @applicationId) AND (@isActive IS NULL OR s.IsActive = @isActive)
  AND (@search IS NULL OR s.Name LIKE @search OR s.Url LIKE @search OR a.Code LIKE @search OR a.Name LIKE @search OR s.EventTypesCsv LIKE @search)
ORDER BY a.Code, s.Name, s.Id", new { applicationId, isActive, search = Search(search) }, cancellationToken: ct))).ToList();
    }

    // ------------------------------------------------------------------ payment settings
    public async Task<PaymentSettingsOverview> GetPaymentSettingsAsync(CancellationToken ct = default)
    {
        StaffOnly();
        var esign = _esign.GetSetup();
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(_sales.CompanyName)) missing.Add("companyName");
        if (string.IsNullOrWhiteSpace(_sales.CompanyAddress)) missing.Add("companyAddress");
        if (string.IsNullOrWhiteSpace(_sales.CompanyTaxCode)) missing.Add("companyTaxCode");
        await using var conn = await _db.OpenAsync(ct);
        var counts = await conn.QuerySingleAsync<(int Unmatched, int Pending, int Proofs)>(new CommandDefinition(@"
SELECT (SELECT COUNT(*) FROM sales.BankTransactions WHERE Status = 'UNMATCHED'),
       (SELECT COUNT(*) FROM sales.Payments WHERE IsDeleted = 0 AND Status = 'PENDING_CONFIRMATION'),
       (SELECT COUNT(*) FROM sales.PaymentProofs WHERE Status = 'SUBMITTED')", cancellationToken: ct));
        var (reminders, at, _) = await WorkspaceSettingsStore.GetAsync(conn, null, ReminderSettings.Key, new ReminderSettings(), ct);
        _log.LogDebug("Payment settings overview read by user {UserId}", _user.UserId);
        return new PaymentSettingsOverview(
            !string.IsNullOrWhiteSpace(_sales.BankWebhookSecret), "/api/integration/v1/payments/bank-webhook", "X-Timestamp", "X-Signature",
            esign.Configured, esign.Provider, esign.CallbackConfigured, esign.CallbackPath,
            _sales.QuotationAutoApproveBelow, missing.Count == 0, missing, counts.Unmatched, counts.Pending, counts.Proofs, reminders, at);
    }

    // ------------------------------------------------------------------ automation settings
    public async Task<AutomationSettingsOverview> GetAutomationSettingsAsync(CancellationToken ct = default)
    {
        StaffOnly();
        await using var conn = await _db.OpenAsync(ct);
        var workflows = (await conn.QueryAsync<WorkflowLimitRow>(new CommandDefinition(@"
SELECT w.Id, w.Code, w.Name, w.Status, w.TriggerEvent, w.MaxRunsPerEntityPerDay,
       ISNULL(x.Runs, 0) AS RunsLast24h, ISNULL(x.ByLimit, 0) AS SkippedByLimitLast24h, ISNULL(x.ByDepth, 0) AS SkippedByDepthLast24h
FROM wf.Workflows w
OUTER APPLY (SELECT SUM(CASE WHEN e.Status <> 'CANCELLED' THEN 1 ELSE 0 END) AS Runs,
                    SUM(CASE WHEN e.Status = 'CANCELLED' AND e.Error LIKE 'Skipped: MaxRunsPerEntityPerDay%' THEN 1 ELSE 0 END) AS ByLimit,
                    SUM(CASE WHEN e.Status = 'CANCELLED' AND e.Error LIKE 'Skipped: causation depth%' THEN 1 ELSE 0 END) AS ByDepth
             FROM wf.WorkflowExecutions e WHERE e.WorkflowId = w.Id AND e.IsTestRun = 0 AND e.StartedAt >= DATEADD(HOUR, -24, SYSUTCDATETIME())) x
WHERE w.IsDeleted = 0 AND w.Status IN ('ACTIVE','PAUSED')
ORDER BY CASE w.Status WHEN 'ACTIVE' THEN 0 ELSE 1 END, w.Name, w.Id", cancellationToken: ct))).ToList();
        var (retention, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, RetentionSettings.Key, new RetentionSettings(), ct);
        return new AutomationSettingsOverview(AutomationCatalog.MaxCausationDepth, AutomationCatalog.MaxStepsPerExecution, AutomationCatalog.MaxDelayDays,
            DefaultMaxRunsPerEntityPerDay, _automation.StaleOpportunityDays, _automation.DispatchIntervalSeconds, _automation.ScanIntervalMinutes,
            _automation.TaskOverdueLookbackDays, _config.GetValue("Workers:Enabled", true),
            retention.IntegrationLogDays, retention.MessageLogDays, retention.AutoPurgeEnabled, workflows);
    }
}

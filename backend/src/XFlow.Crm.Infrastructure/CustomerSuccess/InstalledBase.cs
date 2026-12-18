using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.CustomerSuccess;

/// <summary>
/// Installed base (cs.CustomerProducts): what a customer owns, derived from the LICENSE / UPGRADE lines (with a product) of really
/// signed contracts. Rows are re-derived from the contract on every contract status change; cancelling a contract removes them,
/// liquidation or the end of a subscription term marks them EXPIRED.
/// </summary>
public static class InstalledBase
{
    /// <summary>Contract statuses whose licence lines are owned by the customer.</summary>
    public const string OwnedContractStatuses = "('SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED')";
    public const string OwnedItemTypes = "('LICENSE','UPGRADE')";

    /// <summary>Status of a row (alias cp) from its contract (alias c) as of the Vietnamese day @today.</summary>
    public const string StatusSql =
        "CASE WHEN c.Status = 'LIQUIDATED' THEN 'EXPIRED' WHEN cp.LicenseType = 'SUBSCRIPTION' AND cp.EndDate < @today THEN 'EXPIRED' ELSE 'ACTIVE' END";

    /// <summary>Re-derives the installed-base rows of one contract (caller's transaction). Returns the number of rows inserted/updated/deleted.</summary>
    public static async Task<int> SyncContractAsync(IDbConnection conn, IDbTransaction tx, long contractId, long? userId, DateTime today, CancellationToken ct)
    {
        var actions = (await conn.QueryAsync<string>(new CommandDefinition($@"
WITH t AS (SELECT * FROM cs.CustomerProducts WHERE ContractId = @contractId)
MERGE t
USING (
    SELECT c.CustomerId, i.ProductId, i.ModuleId, c.Id AS ContractId, i.Id AS ContractItemId, p.ProductLine, p.LicenseModel, i.ItemType, i.Quantity, i.Unit,
           c.StartDate, c.EndDate,
           (SELECT MIN(pr.ActualEndDate) FROM prj.Projects pr WHERE pr.ContractId = c.Id AND pr.IsDeleted = 0 AND pr.Status = 'COMPLETED') AS CompletedDate,
           CASE WHEN c.Status = 'LIQUIDATED' THEN 'EXPIRED' WHEN p.LicenseModel = 'SUBSCRIPTION' AND c.EndDate < @today THEN 'EXPIRED' ELSE 'ACTIVE' END AS Status
    FROM sales.ContractItems i
    JOIN sales.Contracts c ON c.Id = i.ContractId AND c.IsDeleted = 0 AND c.Status IN {OwnedContractStatuses}
    JOIN crm.Products p ON p.Id = i.ProductId
    WHERE i.ContractId = @contractId AND i.ItemType IN {OwnedItemTypes}
) AS s ON t.ContractItemId = s.ContractItemId
WHEN MATCHED AND (t.Status <> s.Status OR t.Quantity <> s.Quantity OR t.Unit <> s.Unit OR t.ProductId <> s.ProductId
                  OR ISNULL(t.ModuleId, 0) <> ISNULL(s.ModuleId, 0) OR ISNULL(t.StartDate, '19000101') <> ISNULL(s.StartDate, '19000101')
                  OR ISNULL(t.EndDate, '19000101') <> ISNULL(s.EndDate, '19000101') OR (t.GoLiveDate IS NULL AND s.CompletedDate IS NOT NULL)
                  OR t.CustomerId <> s.CustomerId OR t.LicenseType <> s.LicenseModel OR t.ProductLine <> s.ProductLine) THEN
    UPDATE SET CustomerId = s.CustomerId, ProductId = s.ProductId, ModuleId = s.ModuleId, ProductLine = s.ProductLine, LicenseType = s.LicenseModel,
               ItemType = s.ItemType, Quantity = s.Quantity, Unit = s.Unit, StartDate = s.StartDate, EndDate = s.EndDate,
               GoLiveDate = COALESCE(t.GoLiveDate, s.CompletedDate), Status = s.Status, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @userId
WHEN NOT MATCHED BY TARGET THEN
    INSERT (CustomerId, ProductId, ModuleId, ContractId, ContractItemId, ProductLine, LicenseType, ItemType, Quantity, Unit, StartDate, EndDate,
            GoLiveDate, Status, CreatedBy)
    VALUES (s.CustomerId, s.ProductId, s.ModuleId, s.ContractId, s.ContractItemId, s.ProductLine, s.LicenseModel, s.ItemType, s.Quantity, s.Unit,
            s.StartDate, s.EndDate, s.CompletedDate, s.Status, @userId)
WHEN NOT MATCHED BY SOURCE THEN DELETE
OUTPUT $action;", new { contractId, userId, today = today.Date }, tx, cancellationToken: ct))).ToList();
        return actions.Count;
    }

    /// <summary>Records the go-live day of the contract's installed products when its project reaches GO_LIVE / WARRANTY / COMPLETED.</summary>
    public static Task<int> MarkGoLiveAsync(IDbConnection conn, IDbTransaction tx, long projectId, DateTime goLiveDay, long? userId, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(@"
UPDATE cp SET GoLiveDate = COALESCE(pr.ActualEndDate, @day), UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @userId
FROM cs.CustomerProducts cp JOIN prj.Projects pr ON pr.ContractId = cp.ContractId
WHERE pr.Id = @projectId AND pr.IsDeleted = 0 AND cp.GoLiveDate IS NULL", new { projectId, day = goLiveDay.Date, userId }, tx, cancellationToken: ct));

    /// <summary>Date-driven status refresh (subscription terms ending): run by the customer success worker. Returns rows changed.</summary>
    public static Task<int> RefreshStatusesAsync(IDbConnection conn, DateTime today, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition($@"
UPDATE cp SET Status = {StatusSql}, UpdatedAt = SYSUTCDATETIME()
FROM cs.CustomerProducts cp JOIN sales.Contracts c ON c.Id = cp.ContractId
WHERE cp.Status <> {StatusSql}", new { today = today.Date }, cancellationToken: ct));
}

/// <summary>
/// Outbox handler: keeps the installed base in step with contracts (contract.status_changed: signed, in progress, completed, liquidated,
/// cancelled…) and records the go-live day from the deployment project (project.status_changed to GO_LIVE / WARRANTY / COMPLETED).
/// Then refreshes the customer's health snapshot (debt, services and products may have changed). Idempotent.
/// </summary>
public sealed class InstalledBaseSyncHandler : IDomainEventHandler
{
    private static readonly string[] GoLiveStatuses = { "GO_LIVE", "WARRANTY", "COMPLETED" };
    private readonly IDbConnectionFactory _db;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly CustomerHealthService _health;
    private readonly ILogger<InstalledBaseSyncHandler> _log;

    public InstalledBaseSyncHandler(IDbConnectionFactory db, IAuditWriter audit, ICurrentUser user, CustomerHealthService health, ILogger<InstalledBaseSyncHandler> log)
    { _db = db; _audit = audit; _user = user; _health = health; _log = log; }

    public string Name => "customer_success.installed_base";
    public bool CanHandle(string eventType) => eventType is EventTypes.ContractStatusChanged or ProjectEvents.ProjectStatusChanged;

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        long? customerId;
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            if (evt.EventType == EventTypes.ContractStatusChanged)
            {
                customerId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT CustomerId FROM sales.Contracts WHERE Id = @id", new { id = evt.EntityId }, tx, cancellationToken: ct));
                var changed = await InstalledBase.SyncContractAsync(conn, tx, evt.EntityId, _user.UserId, VietnamTime.Today(DateTime.UtcNow), ct);
                if (changed > 0)
                {
                    await _audit.WriteAsync(conn, tx, "INSTALLED_BASE_SYNCED", "CONTRACT", evt.EntityId, null, new { changedRows = changed, eventId = evt.Id }, ct);
                    _log.LogInformation("Installed base of contract {ContractId}: {Count} row(s) changed", evt.EntityId, changed);
                }
            }
            else
            {
                if (!GoLiveStatuses.Contains(ProjectTarget(evt.PayloadJson))) { await tx.CommitAsync(ct); return; }
                customerId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT CustomerId FROM prj.Projects WHERE Id = @id", new { id = evt.EntityId }, tx, cancellationToken: ct));
                var n = await InstalledBase.MarkGoLiveAsync(conn, tx, evt.EntityId, VietnamTime.Today(evt.OccurredAt), _user.UserId, ct);
                if (n > 0)
                {
                    await _audit.WriteAsync(conn, tx, "INSTALLED_BASE_GO_LIVE", "PROJECT", evt.EntityId, null, new { rows = n, eventId = evt.Id }, ct);
                    _log.LogInformation("Go-live recorded on {Count} installed product(s) of project {ProjectId}", n, evt.EntityId);
                }
            }
            await tx.CommitAsync(ct);
        }
        if (customerId is not null) await _health.RecomputeSystemAsync(customerId.Value, ct);
    }

    private static string? ProjectTarget(string? payloadJson)
    {
        if (string.IsNullOrEmpty(payloadJson)) return null;
        try
        {
            using var d = JsonDocument.Parse(payloadJson);
            return d.RootElement.TryGetProperty("to", out var to) && to.ValueKind == JsonValueKind.String ? to.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}

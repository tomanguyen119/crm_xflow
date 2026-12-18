using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Infrastructure.Renewals;

public sealed record RenewalScanResult(int MaintenanceExpiring, int WarrantyExpiring, int ServiceExpiring, int CasesOpened, int Expired);

public interface IRenewalScanner
{
    /// <summary>Generates contract terms, opens renewal cases, publishes the expiry reminders of the configured cycle and
    /// renewal.expired, as of the Vietnamese calendar day <paramref name="today"/>. Every effect happens at most once.</summary>
    Task<RenewalScanResult> RunAsync(SqlConnection conn, DateTime today, CancellationToken ct);
}

/// <summary>
/// Time-based part of renewal management, called by the automation ScheduledScanner. Reminders: licence maintenance →
/// contract.maintenance_expiring, warranty → contract.warranty_expiring, hosting / support → contract.service_expiring; one event
/// per term, end date and reminder bucket (wf.ScheduledEventMarks). The reminder days come from the renewals.reminders setting.
/// </summary>
public sealed class RenewalScanner : IRenewalScanner
{
    private readonly RenewalEngine _engine;
    private readonly IEventPublisher _events;
    private readonly ILogger<RenewalScanner> _log;

    public RenewalScanner(RenewalEngine engine, IEventPublisher events, ILogger<RenewalScanner> log) { _engine = engine; _events = events; _log = log; }

    public async Task<RenewalScanResult> RunAsync(SqlConnection conn, DateTime today, CancellationToken ct)
    {
        await RenewalEngine.SyncContractTermsAsync(conn, null, null, ct);
        var policy = await RenewalSettingsService.LoadPolicyAsync(conn, null, ct, _log);
        // A licence maintenance generated from the contract and renewed by a signed RENEWAL contract outside a renewal case
        // (legacy renewal quotation) is not expiring: the renewal contract carries its own term and reminders.
        var terms = (await conn.QueryAsync<TermRow>(new CommandDefinition(RenewalEngine.TermSelect + @"
WHERE t.Status = 'ACTIVE' AND c.IsDeleted = 0 AND c.Status IN " + RenewalEngine.ActiveContractStatuses + @"
  AND t.EndDate BETWEEN @from AND @to
  AND NOT (t.TermType = 'LICENSE_MAINTENANCE' AND t.Source = 'CONTRACT' AND EXISTS (
      SELECT 1 FROM sales.Contracts r WHERE r.ParentContractId = c.Id AND r.ContractType = 'RENEWAL' AND r.IsDeleted = 0
        AND r.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND NOT EXISTS (SELECT 1 FROM sales.RenewalCases x WHERE x.RenewalContractId = r.Id)))
ORDER BY t.EndDate, t.Id",
            new { from = today.AddDays(-policy.LookbackDays), to = today.AddDays(policy.WindowDays) }, cancellationToken: ct))).ToList();

        int maint = 0, warranty = 0, service = 0, opened = 0, expired = 0;
        foreach (var t in terms)
        {
            try
            {
                var days = (t.EndDate.Date - today).Days;
                await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
                var covered = t.TermType == ServiceTermTypes.Warranty && await RenewalEngine.WarrantyCoveredAsync(conn, tx, t, ct);
                long? caseId = null;
                string? caseStatus = null;
                if (!covered && days <= policy.WindowDays)
                {
                    var (id, created) = await _engine.EnsureCaseAsync(conn, tx, t, $"Tự động mở khi còn {days} ngày đến hạn", ct);
                    caseId = id;
                    if (created) opened++;
                    caseStatus = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Status FROM sales.RenewalCases WHERE Id=@id", new { id }, tx, cancellationToken: ct));
                }

                if (policy.Bucket(days) is { } bucket && caseStatus != RenewalStatuses.Lost && caseStatus != RenewalStatuses.Won)
                {
                    var (eventType, kind) = t.TermType switch
                    {
                        ServiceTermTypes.LicenseMaintenance => (EventTypes.MaintenanceExpiring, "MAINTENANCE"),
                        ServiceTermTypes.Warranty => (EventTypes.WarrantyExpiring, "WARRANTY"),
                        _ => (RenewalEvents.ServiceExpiring, t.TermType)
                    };
                    // terms generated from the contract keep the former per-contract marks (no duplicate after the upgrade)
                    var perContract = t.Source == ServiceTermSources.Contract && eventType != RenewalEvents.ServiceExpiring;
                    if (await EmitInTxAsync(conn, tx, eventType, perContract ? EntityTypes.Contract : RenewalEntityTypes.ServiceTerm, perContract ? t.ContractId : t.Id,
                            $"{t.EndDate:yyyyMMdd}:{bucket}", t.ContractId,
                            new
                            {
                                daysRemaining = days, bucket, endDate = t.EndDate.ToString("yyyy-MM-dd"), kind, termId = t.Id, termType = t.TermType,
                                termName = t.Name, renewalCaseId = caseId
                            }, ct))
                    {
                        if (eventType == EventTypes.MaintenanceExpiring) maint++;
                        else if (eventType == EventTypes.WarrantyExpiring) warranty++;
                        else service++;
                    }
                }

                if (days < 0 && caseId is { } cid && caseStatus != RenewalStatuses.Won
                    && await MarkAsync(conn, tx, RenewalEvents.Expired, RenewalEntityTypes.ServiceTerm, t.Id, $"{t.EndDate:yyyyMMdd}", ct))
                {
                    await _engine.ExpireAsync(conn, tx, cid, t, -days, ct);
                    expired++;
                }
                await tx.CommitAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // one broken term must not stop the reminders of all others
                _log.LogError(ex, "Renewal scan failed for service term {TermId}", t.Id);
            }
        }
        return new RenewalScanResult(maint, warranty, service, opened, expired);
    }

    private static async Task<bool> MarkAsync(SqlConnection conn, SqlTransaction tx, string eventType, string entityType, long entityId, string bucket, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM wf.ScheduledEventMarks WITH (UPDLOCK, HOLDLOCK) WHERE EventType=@eventType AND EntityType=@entityType AND EntityId=@entityId AND Bucket=@bucket)
    INSERT INTO wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket) OUTPUT INSERTED.Id VALUES (@eventType, @entityType, @entityId, @bucket);",
            new { eventType, entityType, entityId, bucket }, tx, cancellationToken: ct)) is not null;

    private async Task<bool> EmitInTxAsync(SqlConnection conn, SqlTransaction tx, string eventType, string markEntityType, long markEntityId, string bucket,
        long contractId, object payload, CancellationToken ct)
    {
        var markId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM wf.ScheduledEventMarks WITH (UPDLOCK, HOLDLOCK) WHERE EventType=@eventType AND EntityType=@markEntityType AND EntityId=@markEntityId AND Bucket=@bucket)
    INSERT INTO wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket) OUTPUT INSERTED.Id VALUES (@eventType, @markEntityType, @markEntityId, @bucket);",
            new { eventType, markEntityType, markEntityId, bucket }, tx, cancellationToken: ct));
        if (markId is null) return false;
        var eventId = await _events.PublishAsync(conn, tx, new DomainEventMessage(eventType, EntityTypes.Contract, contractId, payload,
            CorrelationId: $"scheduler:{eventType}:{markEntityId}:{bucket}"), ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE wf.ScheduledEventMarks SET DomainEventId=@eventId WHERE Id=@markId",
            new { eventId, markId }, tx, cancellationToken: ct));
        return true;
    }
}

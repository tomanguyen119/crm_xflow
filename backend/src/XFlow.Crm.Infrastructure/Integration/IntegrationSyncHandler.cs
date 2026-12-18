using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>
/// Outbound two-way sync: turns CRM domain events into callback deliveries (intg.IntegrationSyncLogs) for the website
/// the lead came from. Delivery itself is done by <see cref="SyncDeliveryService"/>. Idempotent via UX_SyncLogs_Dedupe.
/// </summary>
public sealed partial class IntegrationSyncHandler : IDomainEventHandler
{
    public const string HandlerName = "integration-sync";
    private readonly IDbConnectionFactory _db;
    private readonly ILogger<IntegrationSyncHandler> _log;

    public IntegrationSyncHandler(IDbConnectionFactory db, ILogger<IntegrationSyncHandler> log) { _db = db; _log = log; }

    public string Name => HandlerName;

    public bool CanHandle(string eventType) => SyncStatusMapper.DefaultSyncEvents.Contains(eventType) || OutboundEvents.IsSubscribable(eventType);

    private sealed class LeadTarget
    {
        public long LeadId { get; set; }
        public string LeadCode { get; set; } = "";
        public string? ExternalRef { get; set; }
        public string LeadStatus { get; set; } = "";
        public string? ProductLine { get; set; }
        public long ApplicationId { get; set; }
        public bool SyncEnabled { get; set; }
        public string? CallbackUrl { get; set; }
        public string? SyncEventsCsv { get; set; }
        public bool IsActive { get; set; }
        public string? OpportunityStage { get; set; }
    }

    private const string LeadColumns = @"l.Id AS LeadId, l.Code AS LeadCode, l.ExternalRef, l.Status AS LeadStatus, l.ProductLine,
    a.Id AS ApplicationId, a.SyncEnabled, a.CallbackUrl, a.SyncEventsCsv, a.IsActive";

    // Most recent website lead of a customer (fallback when the document is not linked to a lead directly)
    private const string CustomerLeadFallback = @"(SELECT TOP 1 x.Id FROM crm.Leads x WHERE x.CustomerId = {0} AND x.SourceApplicationId IS NOT NULL
    AND x.IsDeleted = 0 ORDER BY CASE WHEN x.Status = 'DUPLICATE' THEN 1 ELSE 0 END, x.Id DESC)";

    private static string ResolveSql(string eventType)
    {
        var prefix = eventType.Split('.')[0];
        return prefix switch
        {
            "lead" => $@"SELECT {LeadColumns}, NULL AS OpportunityStage FROM crm.Leads l
JOIN intg.IntegrationApplications a ON a.Id = l.SourceApplicationId WHERE l.Id = @id",
            "opportunity" => $@"SELECT {LeadColumns}, o.Stage AS OpportunityStage FROM crm.Opportunities o
JOIN crm.Leads l ON l.Id = COALESCE(o.LeadId, {string.Format(CustomerLeadFallback, "o.CustomerId")})
JOIN intg.IntegrationApplications a ON a.Id = l.SourceApplicationId WHERE o.Id = @id",
            "contract" => $@"SELECT {LeadColumns}, NULL AS OpportunityStage FROM sales.Contracts c
LEFT JOIN crm.Opportunities o ON o.Id = c.OpportunityId
JOIN crm.Leads l ON l.Id = COALESCE(o.LeadId, {string.Format(CustomerLeadFallback, "c.CustomerId")})
JOIN intg.IntegrationApplications a ON a.Id = l.SourceApplicationId WHERE c.Id = @id",
            "payment" => $@"SELECT {LeadColumns}, NULL AS OpportunityStage FROM sales.Payments p
JOIN sales.Contracts c ON c.Id = p.ContractId
LEFT JOIN crm.Opportunities o ON o.Id = c.OpportunityId
JOIN crm.Leads l ON l.Id = COALESCE(o.LeadId, {string.Format(CustomerLeadFallback, "c.CustomerId")})
JOIN intg.IntegrationApplications a ON a.Id = l.SourceApplicationId WHERE p.Id = @id",
            _ => ""
        };
    }

    /// <summary>Reads a status value from the event payload (newStatus/status/toStatus or newStage/stage/toStage).</summary>
    internal static string? PayloadValue(string? json, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (names.Contains(prop.Name, StringComparer.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                    return prop.Value.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        if (!CanHandle(evt.EventType)) return;
        await using var conn = await _db.OpenAsync(ct);
        if (SyncStatusMapper.DefaultSyncEvents.Contains(evt.EventType)) await LegacyCallbackAsync(conn, evt, ct);
        if (OutboundEvents.IsSubscribable(evt.EventType)) await SubscriptionsAsync(conn, evt, ct);
    }

    /// <summary>The application's own callback URL (SyncEnabled + SyncEvents): lead-centred status sync for the website the lead came from.</summary>
    private async Task LegacyCallbackAsync(Microsoft.Data.SqlClient.SqlConnection conn, DomainEventEnvelope evt, CancellationToken ct)
    {
        var sql = ResolveSql(evt.EventType);
        if (sql.Length == 0) return;
        var target = await conn.QuerySingleOrDefaultAsync<LeadTarget>(new CommandDefinition(sql, new { id = evt.EntityId }, cancellationToken: ct));
        if (target is null) return; // not linked to a website lead
        if (!target.IsActive || !target.SyncEnabled || string.IsNullOrWhiteSpace(target.CallbackUrl)) return;
        if (!SyncStatusMapper.ParseEventsCsv(target.SyncEventsCsv).Contains(evt.EventType)) return;

        var status = SyncStatusMapper.FixedStatusFor(evt.EventType) ?? evt.EventType switch
        {
            EventTypes.LeadStatusChanged => SyncStatusMapper.FromLeadStatus(PayloadValue(evt.PayloadJson, "newStatus", "status", "toStatus") ?? target.LeadStatus),
            EventTypes.OpportunityStageChanged => SyncStatusMapper.FromOpportunityStage(PayloadValue(evt.PayloadJson, "newStage", "stage", "toStage") ?? target.OpportunityStage),
            _ => null
        };
        if (status is null) return;

        var payload = new
        {
            eventId = $"crm-evt-{evt.Id}",
            @event = evt.EventType,
            occurredAt = DateTime.SpecifyKind(evt.OccurredAt, DateTimeKind.Utc),
            externalRef = target.ExternalRef,
            leadCode = target.LeadCode,
            productLine = target.ProductLine,
            status,
            statusLabel = SyncStatusMapper.Labels[status],
        };
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        var hash = RequestSigning.Sha256Hex(json);

        // Loop guard: never echo a change back to the application that caused it.
        var loop = evt.OriginApplicationId == target.ApplicationId;
        var inserted = await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO intg.IntegrationSyncLogs (ApplicationId, EventType, EntityType, EntityId, ExternalRef, PayloadJson, PayloadHash,
    OriginApplicationId, DomainEventId, Status, LastError)
SELECT @app, @eventType, @entityType, @entityId, @externalRef, @json, @hash, @origin, @eventId, @status, @reason
WHERE NOT EXISTS (SELECT 1 FROM intg.IntegrationSyncLogs WITH (UPDLOCK, HOLDLOCK)
                  WHERE ApplicationId = @app AND SubscriptionId IS NULL AND RedeliveryOfId IS NULL AND EventType = @eventType
                    AND EntityId = @entityId AND PayloadHash = @hash)",
            new
            {
                app = target.ApplicationId, eventType = evt.EventType, entityType = evt.EntityType, entityId = evt.EntityId,
                externalRef = target.ExternalRef, json, hash, origin = evt.OriginApplicationId, eventId = evt.Id,
                status = loop ? SyncStatuses.Skipped : SyncStatuses.Pending,
                reason = loop ? "Loop guard: the change originated from this application." : null
            }, cancellationToken: ct));
        if (inserted > 0)
            _log.LogInformation("Sync {EventType} #{EventId} for lead {LeadCode} → app {AppId}: {Status}",
                evt.EventType, evt.Id, target.LeadCode, target.ApplicationId, loop ? "SKIPPED (loop guard)" : status);
    }
}

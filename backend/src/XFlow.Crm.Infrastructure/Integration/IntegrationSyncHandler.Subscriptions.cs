using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>
/// Webhook subscriptions (intg.WebhookSubscriptions): every active subscription of an application related to the entity that
/// selected the event type gets a signed delivery. Related applications: the website the lead came from, or for customer-level
/// entities (contract, payment, project) every website the customer registered through, or the application a trial / licence
/// belongs to. Payloads carry only the sync-safe status vocabulary, never amounts, owners or internal notes.
/// </summary>
public sealed partial class IntegrationSyncHandler
{
    private sealed class EntityContext
    {
        public long? LeadId { get; set; }
        public long? CustomerId { get; set; }
        public long? DirectApplicationId { get; set; }
        public string? ExternalRef { get; set; }
        public string? LeadCode { get; set; }
        public string? CustomerCode { get; set; }
        public string? ProductLine { get; set; }
        public string? CurrentStatus { get; set; }
        public string? Code { get; set; }
        public string? ProductCode { get; set; }
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string? TrialPlan { get; set; }
        public string? InstanceRef { get; set; }
        public string? ActivatedDomain { get; set; }
        public string? KeyLast4 { get; set; }
        public DateTime? ActivatedAt { get; set; }
    }

    private sealed class SubscriptionTarget
    {
        public long Id { get; set; }
        public long ApplicationId { get; set; }
        public string ApplicationCode { get; set; } = "";
        public string EventTypesCsv { get; set; } = "";
    }

    private sealed class AppLead { public string? ExternalRef { get; set; } public string Code { get; set; } = ""; }

    private static string ContextSql(string prefix) => prefix switch
    {
        "lead" => @"SELECT l.Id AS LeadId, l.CustomerId, l.SourceApplicationId AS DirectApplicationId, l.ExternalRef, l.Code AS LeadCode,
    cu.Code AS CustomerCode, l.ProductLine, l.Status AS CurrentStatus, l.Code
FROM crm.Leads l LEFT JOIN crm.Customers cu ON cu.Id = l.CustomerId WHERE l.Id = @id",
        "opportunity" => @"SELECT o.LeadId, o.CustomerId, l.SourceApplicationId AS DirectApplicationId, l.ExternalRef, l.Code AS LeadCode,
    cu.Code AS CustomerCode, COALESCE(l.ProductLine, pr.ProductLine) AS ProductLine, o.Stage AS CurrentStatus, o.Code
FROM crm.Opportunities o LEFT JOIN crm.Leads l ON l.Id = o.LeadId LEFT JOIN crm.Customers cu ON cu.Id = o.CustomerId
LEFT JOIN crm.Products pr ON pr.Id = o.ProductId WHERE o.Id = @id",
        "contract" => @"SELECT NULL AS LeadId, c.CustomerId, NULL AS DirectApplicationId, cu.Code AS CustomerCode, c.Status AS CurrentStatus, c.Code
FROM sales.Contracts c JOIN crm.Customers cu ON cu.Id = c.CustomerId WHERE c.Id = @id",
        "payment" => @"SELECT NULL AS LeadId, c.CustomerId, NULL AS DirectApplicationId, cu.Code AS CustomerCode, p.Status AS CurrentStatus, c.Code
FROM sales.Payments p JOIN sales.Contracts c ON c.Id = p.ContractId JOIN crm.Customers cu ON cu.Id = c.CustomerId WHERE p.Id = @id",
        "project" => @"SELECT NULL AS LeadId, p.CustomerId, NULL AS DirectApplicationId, cu.Code AS CustomerCode, p.ProductLine, p.Status AS CurrentStatus, p.Code
FROM prj.Projects p JOIN crm.Customers cu ON cu.Id = p.CustomerId WHERE p.Id = @id",
        "trial" => @"SELECT t.LeadId, t.CustomerId, t.ApplicationId AS DirectApplicationId, t.ExternalRef, l.Code AS LeadCode, cu.Code AS CustomerCode,
    t.ProductLine, t.Status AS CurrentStatus, t.Code, pr.Code AS ProductCode, t.StartDate, t.EndDate, t.TrialPlan, t.InstanceRef
FROM crm.ProductTrials t LEFT JOIN crm.Leads l ON l.Id = t.LeadId LEFT JOIN crm.Customers cu ON cu.Id = t.CustomerId
LEFT JOIN crm.Products pr ON pr.Id = t.ProductId WHERE t.Id = @id",
        "account" => @"SELECT NULL AS LeadId, u.CustomerId, NULL AS DirectApplicationId, cu.Code AS CustomerCode,
    CASE WHEN u.IsDeleted = 1 THEN 'DELETED' WHEN u.IsActive = 1 THEN 'ACTIVE' ELSE 'DISABLED' END AS CurrentStatus, CONCAT('PA-', u.Id) AS Code
FROM sec.Users u JOIN crm.Customers cu ON cu.Id = u.CustomerId WHERE u.Id = @id AND u.UserType = 'CUSTOMER'",
        "license" => @"SELECT NULL AS LeadId, a.CustomerId, a.ApplicationId AS DirectApplicationId, cu.Code AS CustomerCode, pr.ProductLine,
    a.Status AS CurrentStatus, a.Code, pr.Code AS ProductCode, a.ExpiresAt AS EndDate, a.InstanceId AS InstanceRef, a.ActivatedDomain,
    a.KeyLast4, a.ActivatedAt
FROM sales.LicenseActivations a JOIN crm.Customers cu ON cu.Id = a.CustomerId JOIN crm.Products pr ON pr.Id = a.ProductId WHERE a.Id = @id",
        _ => ""
    };

    private static (string? Status, string? Label) StatusFor(DomainEventEnvelope evt, EntityContext ctx)
    {
        string? status = SyncStatusMapper.FixedStatusFor(evt.EventType) ?? evt.EventType switch
        {
            EventTypes.LeadStatusChanged => SyncStatusMapper.FromLeadStatus(PayloadValue(evt.PayloadJson, "newStatus", "status", "toStatus") ?? ctx.CurrentStatus),
            EventTypes.OpportunityStageChanged => SyncStatusMapper.FromOpportunityStage(PayloadValue(evt.PayloadJson, "newStage", "stage", "toStage") ?? ctx.CurrentStatus),
            OutboundEvents.ProjectStatusChanged => ProjectSyncStatus.From(PayloadValue(evt.PayloadJson, "to", "newStatus", "status") ?? ctx.CurrentStatus),
            OutboundEvents.TrialStatusChanged => TrialStatuses.SyncStatus(PayloadValue(evt.PayloadJson, "to") ?? ctx.CurrentStatus ?? "",
                PayloadValue(evt.PayloadJson, "change") == "extended"),
            OutboundEvents.LicenseStatusChanged => LicenseStatuses.SyncStatus(PayloadValue(evt.PayloadJson, "to") ?? ctx.CurrentStatus ?? ""),
            OutboundEvents.CustomerAccountProvisioned => "account_provisioned",
            OutboundEvents.CustomerAccountStatusChanged => "account_" + (PayloadValue(evt.PayloadJson, "to") ?? ctx.CurrentStatus ?? "").ToLowerInvariant(),
            _ => null
        };
        if (status is null) return (null, null);
        var label = SyncStatusMapper.Labels.TryGetValue(status, out var l) ? l
            : ProjectSyncStatus.Labels.TryGetValue(status, out l) ? l
            : TrialStatuses.SyncLabels.TryGetValue(status, out l) ? l
            : LicenseStatuses.SyncLabels.TryGetValue(status, out l) ? l
            : AccountSyncStatus.Labels.TryGetValue(status, out l) ? l : null;
        return label is null ? (null, null) : (status, label);
    }

    private static object? DataFor(string prefix, EntityContext c) => prefix switch
    {
        "contract" or "payment" => new { contractCode = c.Code },
        "project" => new { projectCode = c.Code },
        "account" => new { accountRef = c.Code, accountStatus = c.CurrentStatus },
        "trial" => new
        {
            trialCode = c.Code, productCode = c.ProductCode, plan = c.TrialPlan, instanceRef = c.InstanceRef,
            startDate = c.StartDate?.ToString("yyyy-MM-dd"), endDate = c.EndDate?.ToString("yyyy-MM-dd")
        },
        "license" => new
        {
            licenseCode = c.Code, productCode = c.ProductCode, keyLast4 = c.KeyLast4, activatedDomain = c.ActivatedDomain, instanceId = c.InstanceRef,
            activatedAt = c.ActivatedAt is { } a ? DateTime.SpecifyKind(a, DateTimeKind.Utc) : (DateTime?)null, expiresAt = c.EndDate?.ToString("yyyy-MM-dd")
        },
        _ => null
    };

    private async Task SubscriptionsAsync(SqlConnection conn, DomainEventEnvelope evt, CancellationToken ct)
    {
        var prefix = OutboundEvents.IsAccountEvent(evt.EventType) ? "account" : evt.EventType.Split('.')[0];
        var sql = ContextSql(prefix);
        if (sql.Length == 0) return;
        var ctx = await conn.QuerySingleOrDefaultAsync<EntityContext>(new CommandDefinition(sql, new { id = evt.EntityId }, cancellationToken: ct));
        if (ctx is null) return;
        var (status, label) = StatusFor(evt, ctx);
        if (status is null) return;

        // Related applications
        var apps = new HashSet<long>();
        if (ctx.DirectApplicationId is { } direct) apps.Add(direct);
        if (apps.Count == 0 && ctx.CustomerId is { } customerId)
            foreach (var a in await conn.QueryAsync<long>(new CommandDefinition(@"
SELECT SourceApplicationId FROM crm.Leads WHERE CustomerId = @customerId AND SourceApplicationId IS NOT NULL AND IsDeleted = 0
UNION SELECT ApplicationId FROM crm.ProductTrials WHERE CustomerId = @customerId AND ApplicationId IS NOT NULL
UNION SELECT ApplicationId FROM sales.LicenseActivations WHERE CustomerId = @customerId AND ApplicationId IS NOT NULL",
                new { customerId }, cancellationToken: ct)))
                apps.Add(a);
        if (apps.Count == 0) return;

        var subs = (await conn.QueryAsync<SubscriptionTarget>(new CommandDefinition(@"
SELECT s.Id, s.ApplicationId, a.Code AS ApplicationCode, s.EventTypesCsv
FROM intg.WebhookSubscriptions s JOIN intg.IntegrationApplications a ON a.Id = s.ApplicationId
WHERE s.ApplicationId IN @apps AND s.IsActive = 1 AND a.IsActive = 1", new { apps = apps.ToArray() }, cancellationToken: ct)))
            .Where(s => IntegrationScopes.Parse(s.EventTypesCsv).Contains(evt.EventType)).ToList();
        var data = DataFor(prefix, ctx);

        foreach (var sub in subs)
        {
            // externalRef / leadCode as known by THIS website (customer-level entities: its most recent lead of the customer)
            string? externalRef = ctx.ExternalRef, leadCode = ctx.LeadCode;
            if (ctx.DirectApplicationId != sub.ApplicationId && ctx.CustomerId is { } cid && prefix is not "lead")
            {
                var own = await conn.QueryFirstOrDefaultAsync<AppLead>(new CommandDefinition(@"
SELECT TOP 1 ExternalRef, Code FROM crm.Leads WHERE CustomerId = @cid AND SourceApplicationId = @app AND IsDeleted = 0
ORDER BY CASE WHEN Status = 'DUPLICATE' THEN 1 ELSE 0 END, Id DESC", new { cid, app = sub.ApplicationId }, cancellationToken: ct));
                externalRef = own?.ExternalRef ?? (prefix is "trial" ? ctx.ExternalRef : null);
                leadCode = own?.Code ?? leadCode;
            }
            var payload = new
            {
                eventId = $"crm-evt-{evt.Id}",
                @event = evt.EventType,
                occurredAt = DateTime.SpecifyKind(evt.OccurredAt, DateTimeKind.Utc),
                application = sub.ApplicationCode,
                externalRef,
                leadCode,
                customerCode = ctx.CustomerCode,
                productLine = ctx.ProductLine,
                status,
                statusLabel = label,
                data,
            };
            var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
            var hash = RequestSigning.Sha256Hex(json);
            var loop = evt.OriginApplicationId == sub.ApplicationId;
            var inserted = await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO intg.IntegrationSyncLogs (ApplicationId, SubscriptionId, EventType, EntityType, EntityId, ExternalRef, PayloadJson, PayloadHash,
    OriginApplicationId, DomainEventId, Status, LastError)
SELECT @app, @sub, @eventType, @entityType, @entityId, @externalRef, @json, @hash, @origin, @eventId, @status, @reason
WHERE NOT EXISTS (SELECT 1 FROM intg.IntegrationSyncLogs WITH (UPDLOCK, HOLDLOCK)
                  WHERE ApplicationId = @app AND SubscriptionId = @sub AND RedeliveryOfId IS NULL AND EventType = @eventType
                    AND EntityId = @entityId AND PayloadHash = @hash)",
                new
                {
                    app = sub.ApplicationId, sub = sub.Id, eventType = evt.EventType, entityType = evt.EntityType, entityId = evt.EntityId,
                    externalRef, json, hash, origin = evt.OriginApplicationId, eventId = evt.Id,
                    status = loop ? SyncStatuses.Skipped : SyncStatuses.Pending,
                    reason = loop ? "Loop guard: the change originated from this application." : null
                }, cancellationToken: ct));
            if (inserted > 0)
                _log.LogInformation("Webhook {EventType} #{EventId} → subscription {SubscriptionId} (app {App}): {Status}",
                    evt.EventType, evt.Id, sub.Id, sub.ApplicationCode, loop ? "SKIPPED (loop guard)" : status);
        }
    }
}

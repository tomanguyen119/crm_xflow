using System.Data;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;

namespace XFlow.Crm.Infrastructure.Sales;

/// <summary>Side effects of sales documents on CRM records (opportunity stage, customer status), in the caller's transaction.</summary>
public static class SalesCrmSync
{
    private sealed record OppRow(long Id, string Code, string Name, string Stage, long CustomerId, long? OwnerUserId, decimal EstimatedValue);

    /// <summary>Moves the opportunity forward to <paramref name="targetStage"/> when it is at an earlier open stage. Returns true when moved.</summary>
    public static async Task<bool> AdvanceOpportunityAsync(IDbConnection conn, IDbTransaction tx, IEventPublisher events, IAuditWriter audit,
        long opportunityId, string targetStage, string note, long? userId, string? winLossReason, CancellationToken ct)
    {
        var opp = await conn.QuerySingleOrDefaultAsync<OppRow>(new CommandDefinition(@"
SELECT Id, Code, Name, Stage, CustomerId, OwnerUserId, EstimatedValue FROM crm.Opportunities WITH (UPDLOCK, ROWLOCK)
WHERE Id=@opportunityId AND IsDeleted=0", new { opportunityId }, tx, cancellationToken: ct));
        if (opp is null || !OpportunityStageRules.ShouldAdvance(opp.Stage, targetStage)) return false;

        var isWon = targetStage == OpportunityStages.Won;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE crm.Opportunities SET Stage=@targetStage, Probability=@prob,
  ClosedAt = CASE WHEN @isWon = 1 THEN SYSUTCDATETIME() ELSE ClosedAt END,
  WinLossReason = CASE WHEN @isWon = 1 AND @winLossReason IS NOT NULL THEN @winLossReason ELSE WinLossReason END,
  UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId
WHERE Id=@opportunityId",
            new { opportunityId, targetStage, prob = OpportunityStages.DefaultProbability(targetStage), isWon, winLossReason, userId }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO crm.OpportunityStageHistory (OpportunityId, FromStage, ToStage, Note, ChangedBy) VALUES (@opportunityId, @from, @targetStage, @note, @userId)",
            new { opportunityId, from = opp.Stage, targetStage, note, userId }, tx, cancellationToken: ct));
        await audit.WriteAsync(conn, tx, "OPPORTUNITY_STAGE_CHANGED", SalesEntityTypes.Opportunity, opportunityId,
            new { stage = opp.Stage }, new { stage = targetStage, note }, ct);

        var payload = new
        {
            opportunity = new { id = opp.Id, code = opp.Code, name = opp.Name, stage = targetStage, customerId = opp.CustomerId, ownerUserId = opp.OwnerUserId, estimatedValue = opp.EstimatedValue },
            fromStage = opp.Stage, toStage = targetStage, note
        };
        await events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.OpportunityStageChanged, SalesEntityTypes.Opportunity, opportunityId, payload), ct);
        if (isWon)
            await events.PublishAsync(conn, tx, new DomainEventMessage(EventTypes.OpportunityWon, SalesEntityTypes.Opportunity, opportunityId, payload), ct);
        return true;
    }

    /// <summary>Marks the customer ACTIVE (a signed contract makes a prospect a customer). Returns true when changed.</summary>
    public static async Task<bool> ActivateCustomerAsync(IDbConnection conn, IDbTransaction tx, IAuditWriter audit, long customerId, long? userId, CancellationToken ct)
    {
        var status = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT Status FROM crm.Customers WITH (UPDLOCK, ROWLOCK) WHERE Id=@customerId", new { customerId }, tx, cancellationToken: ct));
        if (status is null || status == "ACTIVE") return false;
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE crm.Customers SET Status='ACTIVE', UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@userId WHERE Id=@customerId",
            new { customerId, userId }, tx, cancellationToken: ct));
        await audit.WriteAsync(conn, tx, "CUSTOMER_ACTIVATED", SalesEntityTypes.Customer, customerId, new { status }, new { status = "ACTIVE" }, ct);
        return true;
    }

    public sealed record PartyInfo(long CustomerId, string CustomerCode, string CustomerName, string? CustomerEmail, string? CustomerPhone,
        string? CustomerAddress, string? CustomerTaxCode, long? CustomerOwnerUserId);

    /// <summary>Customer party of sales documents; the address is the default BILLING address when one exists, else the head office (crm.Customers.Address).</summary>
    public static async Task<PartyInfo> LoadCustomerAsync(IDbConnection conn, IDbTransaction? tx, long customerId, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<PartyInfo>(new CommandDefinition($@"
SELECT c.Id AS CustomerId, c.Code AS CustomerCode, c.Name AS CustomerName,
       COALESCE(c.Email, (SELECT TOP 1 ct.Email FROM crm.Contacts ct WHERE ct.CustomerId=c.Id AND ct.IsDeleted=0 AND ct.Email IS NOT NULL ORDER BY ct.IsPrimary DESC, ct.Id)) AS CustomerEmail,
       c.Phone AS CustomerPhone,
       COALESCE((SELECT TOP 1 {Crm.CustomerAddressService.FormatSql("a")} FROM crm.CustomerAddresses a
                 WHERE a.CustomerId=c.Id AND a.IsDeleted=0 AND a.IsDefault=1 AND a.AddressType='BILLING'), c.Address) AS CustomerAddress,
       c.TaxCode AS CustomerTaxCode, c.OwnerUserId AS CustomerOwnerUserId
FROM crm.Customers c WHERE c.Id=@customerId AND c.IsDeleted=0", new { customerId }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("Customer", customerId);
}

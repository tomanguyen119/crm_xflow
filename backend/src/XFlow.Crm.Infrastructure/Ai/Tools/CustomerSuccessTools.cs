using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.CustomerSuccess;
using XFlow.Crm.Infrastructure.CustomerSuccess;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>customer_health → CustomerHealthService.GetAsync (read-only; customer owner data scope of the caller).</summary>
public sealed class CustomerHealthTool : AgentToolBase
{
    private readonly CustomerHealthService _health;
    public CustomerHealthTool(CustomerHealthService health) => _health = health;
    public override string Name => "customer_health";
    public override string Description =>
        "Customer health score (0-100) and band (HEALTHY / AT_RISK / CRITICAL) with every scoring factor: weight, points deducted and the observed " +
        "value (overdue debt amount, SLA-breached and open tickets, average CSAT, late projects, days since last contact, services expiring soon), " +
        "plus the score history. Use it to explain churn / non-renewal risk and suggest actions.";
    protected override string SchemaJson => """{"type":"object","properties":{"customerId":{"type":"integer"}},"required":["customerId"],"additionalProperties":false}""";
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Support, AgentTypes.Management };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { CustomerSuccessPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var h = await _health.GetAsync(a.RequiredLong("customerId"), ct);
        return new AgentToolResult(new
        {
            customer = new { id = h.CustomerId, code = h.CustomerCode, name = h.CustomerName, status = h.CustomerStatus, h.OwnerName },
            h.Score, h.Band, h.PreviousScore, h.PreviousBand, h.BandChangedAt, h.ComputedAt,
            factors = h.Factors.Select(f => new { f.Code, f.Weight, pointsDeducted = f.Penalty, f.Value }),
            metrics = new
            {
                h.OverdueAmount, h.MaxOverdueDays, h.OpenTickets, h.SlaBreachedTickets, h.CsatAverage, h.CsatResponses, lateOrAmberProjects = h.LateProjects,
                h.DaysSinceLastContact, h.ExpiringServices
            },
            history = h.History?.Select(x => new { x.Score, x.Band, x.ComputedAt })
        }, $"health of customer {h.CustomerCode}: {h.Score} {h.Band}", new[] { Refs.Customer(h.CustomerId, h.CustomerCode, h.CustomerName) });
    }
}

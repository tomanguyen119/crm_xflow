using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Renewals;

/// <summary>
/// Outbox consumer of renewal outcomes (idempotent):
/// quotation.accepted of a renewal case's quotation (any version) → case WON, term extended, renewal.succeeded;
/// quotation.declined → customer response DECLINED logged on the case (closing it as LOST stays a sales decision);
/// contract.signed → a renewal contract made from the case's quotation wins the case (if not already won) and is linked to it;
/// every other signed contract gets its service terms generated from its warranty / maintenance dates.
/// </summary>
public sealed class RenewalOutcomeHandler : IDomainEventHandler
{
    private readonly IDbConnectionFactory _db;
    private readonly RenewalEngine _engine;
    private readonly ILogger<RenewalOutcomeHandler> _log;

    public RenewalOutcomeHandler(IDbConnectionFactory db, RenewalEngine engine, ILogger<RenewalOutcomeHandler> log) { _db = db; _engine = engine; _log = log; }

    public string Name => "renewals.outcome";

    public bool CanHandle(string eventType) =>
        eventType is SalesEvents.QuotationAccepted or SalesEvents.QuotationDeclined or EventTypes.ContractSigned;

    private const string CaseOfQuotation = @"
SELECT TOP 1 rc.Id FROM sales.RenewalCases rc
JOIN sales.Quotations q0 ON q0.Id = rc.QuotationId
JOIN sales.Quotations q1 ON q1.QuotationGroupId = q0.QuotationGroupId
WHERE q1.Id = @quotationId ORDER BY rc.Id DESC";

    public async Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        switch (evt.EventType)
        {
            case SalesEvents.QuotationAccepted:
            {
                var caseId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(CaseOfQuotation, new { quotationId = evt.EntityId }, tx, cancellationToken: ct));
                if (caseId is null) break;
                var code = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM sales.Quotations WHERE Id=@id", new { id = evt.EntityId }, tx, cancellationToken: ct));
                await _engine.WinAsync(conn, tx, caseId.Value, evt.EntityId, null, $"Khách hàng chấp nhận báo giá gia hạn {code}", ct);
                break;
            }
            case SalesEvents.QuotationDeclined:
            {
                var caseId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(CaseOfQuotation, new { quotationId = evt.EntityId }, tx, cancellationToken: ct));
                if (caseId is null) break;
                var updated = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.RenewalCases SET LastResponse='DECLINED', UpdatedAt=SYSUTCDATETIME() WHERE Id=@caseId AND Status IN ('OPEN','CONTACTED','QUOTED')",
                    new { caseId }, tx, cancellationToken: ct));
                if (updated > 0)
                {
                    var code = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM sales.Quotations WHERE Id=@id", new { id = evt.EntityId }, tx, cancellationToken: ct));
                    await _engine.LogAsync(conn, tx, caseId.Value, RenewalLogTypes.Response, $"Khách hàng từ chối báo giá {code}",
                        response: RenewalResponses.Declined, quotationId: evt.EntityId, ct: ct);
                }
                break;
            }
            case EventTypes.ContractSigned:
            {
                var quotationId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
                    "SELECT QuotationId FROM sales.Contracts WHERE Id=@id", new { id = evt.EntityId }, tx, cancellationToken: ct));
                var caseId = quotationId is null ? null
                    : await conn.ExecuteScalarAsync<long?>(new CommandDefinition(CaseOfQuotation, new { quotationId }, tx, cancellationToken: ct));
                if (caseId is not null)
                {
                    var code = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Code FROM sales.Contracts WHERE Id=@id", new { id = evt.EntityId }, tx, cancellationToken: ct));
                    await _engine.WinAsync(conn, tx, caseId.Value, quotationId, evt.EntityId, $"Ký hợp đồng gia hạn {code}", ct);
                }
                var terms = await RenewalEngine.SyncContractTermsAsync(conn, tx, evt.EntityId, ct);
                if (terms > 0) _log.LogInformation("{Count} service term(s) generated for signed contract {ContractId}", terms, evt.EntityId);
                break;
            }
        }
        await tx.CommitAsync(ct);
    }
}

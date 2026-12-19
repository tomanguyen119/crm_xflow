using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Automation;

/// <summary>
/// Claims pending outbox events (READPAST/UPDLOCK + lease), calls every matching <see cref="IDomainEventHandler"/> in its own
/// DI scope as the AUTOMATION actor, and marks events PROCESSED, or re-queues them with exponential backoff (max 5 attempts,
/// then FAILED). Handlers that already succeeded for an event are not called again on retry (wf.DomainEventHandlerRuns).
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
    public const int MaxAttempts = 5;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private readonly IDbConnectionFactory _db;
    private readonly IServiceProvider _root;
    private readonly IClock _clock;
    private readonly ILogger<EventDispatcher> _log;

    public EventDispatcher(IDbConnectionFactory db, IServiceProvider root, IClock clock, ILogger<EventDispatcher> log)
    { _db = db; _root = root; _clock = clock; _log = log; }

    public static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(30 * Math.Pow(2, Math.Max(0, attempts - 1))); // 30s, 1m, 2m, 4m

    public async Task<int> DispatchPendingAsync(int batchSize = 100, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        List<DomainEventEnvelope> events;
        await using (var conn = await _db.OpenAsync(ct))
        {
            events = (await conn.QueryAsync<DomainEventEnvelope>(new CommandDefinition(@"
SET TRANSACTION ISOLATION LEVEL READ COMMITTED; -- pooled connections keep the last isolation level; READPAST needs READ COMMITTED
WITH batch AS (
    SELECT TOP (@batchSize) * FROM wf.DomainEvents WITH (READPAST, UPDLOCK, ROWLOCK)
    WHERE (Status='PENDING' AND (LockedUntil IS NULL OR LockedUntil <= @now)) OR (Status='PROCESSING' AND LockedUntil <= @now)
    ORDER BY Id)
UPDATE batch SET Status='PROCESSING', LockedUntil=@lease, Attempts=Attempts+1
OUTPUT INSERTED.Id, INSERTED.EventType, INSERTED.EntityType, INSERTED.EntityId, INSERTED.PayloadJson, INSERTED.ActorUserId,
       INSERTED.OriginApplicationId, INSERTED.CorrelationId, INSERTED.CausationDepth, INSERTED.OccurredAt",
                new { batchSize, now, lease = now.Add(Lease) }, cancellationToken: ct))).OrderBy(e => e.Id).ToList();
        }

        foreach (var evt in events) await DispatchOneAsync(evt, ct);
        return events.Count;
    }

    private async Task DispatchOneAsync(DomainEventEnvelope evt, CancellationToken ct)
    {
        using var activity = CrmTelemetry.ActivitySource.StartActivity("outbox.dispatch " + evt.EventType);
        activity?.SetTag("crm.event.id", evt.Id);
        activity?.SetTag("crm.event.type", evt.EventType);
        string? error = null;
        HashSet<string> done;
        await using (var conn = await _db.OpenAsync(ct))
            done = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT HandlerName FROM wf.DomainEventHandlerRuns WHERE DomainEventId=@Id", new { evt.Id }, cancellationToken: ct))).ToHashSet();

        // enumerate handler names/types once from a throwaway scope, then run each in its own scope
        List<(string Name, Type Type)> handlers;
        await using (var probe = ActorScope.Create(_root, ActorScope.Automation))
            handlers = probe.ServiceProvider.GetServices<IDomainEventHandler>().Where(h => h.CanHandle(evt.EventType))
                .Select(h => (h.Name, h.GetType())).ToList();

        foreach (var (name, type) in handlers)
        {
            if (done.Contains(name)) continue;
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Automation);
                var handler = scope.ServiceProvider.GetServices<IDomainEventHandler>().First(h => h.GetType() == type && h.Name == name);
                await handler.HandleAsync(evt, ct);
                await using var conn = await _db.OpenAsync(ct);
                await conn.ExecuteAsync(new CommandDefinition(@"IF NOT EXISTS (SELECT 1 FROM wf.DomainEventHandlerRuns WHERE DomainEventId=@Id AND HandlerName=@name)
INSERT INTO wf.DomainEventHandlerRuns (DomainEventId, HandlerName) VALUES (@Id, @name)", new { evt.Id, name }, cancellationToken: ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _log.LogError(ex, "Handler {Handler} failed for event {EventId} ({EventType})", name, evt.Id, evt.EventType);
                error = $"{name}: {ex.Message}";
            }
        }

        await using var c = await _db.OpenAsync(CancellationToken.None);
        if (error is null)
        {
            await c.ExecuteAsync(new CommandDefinition(@"UPDATE wf.DomainEvents SET Status='PROCESSED', ProcessedAt=@now, LockedUntil=NULL, LastError=NULL
WHERE Id=@Id", new { evt.Id, now = _clock.UtcNow }));
            CrmTelemetry.OutboxEvents.Add(1, new KeyValuePair<string, object?>("result", "processed"), new KeyValuePair<string, object?>("event_type", evt.EventType));
            return;
        }
        var attempts = await c.ExecuteScalarAsync<int>("SELECT Attempts FROM wf.DomainEvents WHERE Id=@Id", new { evt.Id });
        var failed = attempts >= MaxAttempts;
        CrmTelemetry.OutboxEvents.Add(1, new KeyValuePair<string, object?>("result", failed ? "failed" : "retry"), new KeyValuePair<string, object?>("event_type", evt.EventType));
        activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, error.Length > 200 ? error[..200] : error);
        await c.ExecuteAsync(new CommandDefinition(@"UPDATE wf.DomainEvents SET Status=@status, LockedUntil=@until, LastError=@error WHERE Id=@Id",
            new
            {
                evt.Id, status = failed ? "FAILED" : "PENDING", until = failed ? (DateTime?)null : _clock.UtcNow.Add(Backoff(attempts)),
                error = error.Length > 2000 ? error[..2000] : error
            }));
    }
}

/// <summary>Built-in handler: starts workflow executions for ACTIVE workflows triggered by the event type.</summary>
public sealed class AutomationEventHandler : IDomainEventHandler
{
    private readonly IWorkflowEngine _engine;
    public AutomationEventHandler(IWorkflowEngine engine) => _engine = engine;
    public string Name => "automation.workflows";
    public bool CanHandle(string eventType) => true; // any event type may be a workflow trigger (looked up in wf.Workflows)
    public Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct) => _engine.StartForEventAsync(evt, ct);
}

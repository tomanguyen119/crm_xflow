using System.Data;

namespace XFlow.Crm.Core.Contracts;

// Cross-module contracts. Each module implements its own interfaces; other modules depend only on these.

/// <summary>Writes domain events to the transactional outbox (wf.DomainEvents). Automation and sync workers consume them.</summary>
public interface IEventPublisher
{
    Task<long> PublishAsync(IDbConnection conn, IDbTransaction? tx, DomainEventMessage evt, CancellationToken ct = default);
}

public sealed record DomainEventMessage(
    string EventType, string EntityType, long EntityId, object? Payload = null,
    long? ActorUserId = null, long? OriginApplicationId = null, string? CorrelationId = null, int CausationDepth = 0);

/// <summary>Appends audit trail rows (core.AuditLogs).</summary>
public interface IAuditWriter
{
    Task WriteAsync(IDbConnection conn, IDbTransaction? tx, string action, string entityType, long? entityId,
        object? oldValues = null, object? newValues = null, CancellationToken ct = default);
}

/// <summary>Encrypts secrets stored in the database (API HMAC secrets, provider passwords, 2FA secrets).</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedValue);
}

// ---------------- Lead intake (implemented by CRM module, used by Integration hub & discovery) -------------
public sealed record LeadIntakeCommand
{
    public string? FullName { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? JobTitle { get; init; }
    public string? CompanyName { get; init; }
    public string? TaxCode { get; init; }
    public string? Industry { get; init; }
    public string? CompanySize { get; init; }
    public int? EmployeeCount { get; init; }
    public string? Address { get; init; }
    public string? Province { get; init; }
    public string? Website { get; init; }
    public string? ProductLine { get; init; }
    public string? ProductCode { get; init; }
    public string? Needs { get; init; }
    public string? Message { get; init; }
    public decimal? Budget { get; init; }
    public string RequestType { get; init; } = "MANUAL";
    public string SourceChannel { get; init; } = "MANUAL";
    public long? SourceApplicationId { get; init; }
    public string? SourceWebsite { get; init; }
    public string? LandingPage { get; init; }
    public string? Referrer { get; init; }
    public string? UtmSource { get; init; }
    public string? UtmMedium { get; init; }
    public string? UtmCampaign { get; init; }
    public string? UtmContent { get; init; }
    public string? UtmTerm { get; init; }
    public bool MarketingConsent { get; init; }
    public DateTime? RegisteredAt { get; init; }
    public string? ExternalRef { get; init; }
    public long? OwnerUserId { get; init; }          // explicit owner; otherwise auto-assigned
    public long? DefaultOwnerUserId { get; init; }   // fallback owner (e.g. integration app default)
}

public sealed record LeadIntakeResult(long LeadId, string LeadCode, bool IsDuplicate, long? DuplicateOfLeadId, long? CustomerId,
    int Score, string Grade, long? OwnerUserId, long? TaskId);

public interface ILeadIntakeService
{
    /// <summary>Normalise, de-duplicate, score, assign, create follow-up task and publish lead.created. Runs in one transaction.</summary>
    Task<LeadIntakeResult> IntakeAsync(LeadIntakeCommand cmd, CancellationToken ct = default);
}

// ---------------- Tasks & notifications (CRM module) -------------
public sealed record CreateTaskCommand(string Title, string? Description, string TaskType, string? EntityType, long? EntityId,
    long? AssigneeUserId, DateTime? DueAt, string Priority = "MEDIUM", string? SourceKey = null);

public interface ITaskWriter
{
    /// <summary>Creates a task; when SourceKey already exists returns the existing task id (idempotent).</summary>
    Task<long> CreateAsync(IDbConnection conn, IDbTransaction? tx, CreateTaskCommand cmd, CancellationToken ct = default);
}

public interface INotificationWriter
{
    Task<long> NotifyAsync(IDbConnection conn, IDbTransaction? tx, long userId, string type, string title, string? body = null,
        string? link = null, string? entityType = null, long? entityId = null, CancellationToken ct = default);
}

// ---------------- Public holidays (Identity) → SLA deadlines (Delivery/Support) -------------
/// <summary>One change of the holiday calendar (a calendar version, core.HolidayChanges). Dates are Vietnamese calendar days.</summary>
public sealed record HolidayCalendarChange(long ChangeId, DateOnly? AddedDate, DateOnly? RemovedDate, IReadOnlyCollection<DateOnly> HolidaysAfter);

/// <summary>Result of applying a holiday change to open SLA deadlines. Deferred = too many tickets: queued as sla.recalculation_requested.</summary>
public sealed record SlaRecalculationOutcome(int TicketsRecalculated, bool Deferred);

/// <summary>Recomputes open SLA deadlines after a holiday change, inside the transaction that changed the holiday.</summary>
public interface ISlaHolidayRecalculator
{
    Task<SlaRecalculationOutcome> OnHolidayChangedAsync(IDbConnection conn, IDbTransaction tx, HolidayCalendarChange change, CancellationToken ct = default);
}

/// <summary>
/// Tells project managers when a new public holiday falls inside open tasks of their active projects. Task dates are commitments
/// made by people, so they are never moved automatically; the manager decides whether to re-plan.
/// </summary>
public interface IProjectHolidayNotifier
{
    /// <summary>Returns the number of projects whose manager was notified.</summary>
    Task<int> OnHolidayAddedAsync(IDbConnection conn, IDbTransaction tx, DateOnly date, string holidayName, CancellationToken ct = default);
}

// ---------------- Messaging (Automation/Messaging module) -------------
// SubjectOverride (EMAIL only): replaces the template subject, rendered with the same placeholders (used by campaign A/B subjects).
public sealed record OutboundMessage(string Channel, string Purpose, string Recipient, string TemplateCode, string Language,
    IReadOnlyDictionary<string, object?> Context, string? EntityType = null, long? EntityId = null,
    long? WorkflowExecutionId = null, string? DedupeKey = null, string? SubjectOverride = null);

public sealed record SendResult(long DeliveryLogId, string Status, string? BlockReason, string? Error);

public interface IMessageService
{
    /// <summary>Checks consent / unsubscribe / frequency cap, renders the template, sends via the configured provider and logs delivery.</summary>
    Task<SendResult> SendAsync(OutboundMessage message, CancellationToken ct = default);
}

// ---------------- Domain event consumption (dispatcher owned by Automation module) -------------
public sealed record DomainEventEnvelope(long Id, string EventType, string EntityType, long EntityId, string? PayloadJson,
    long? ActorUserId, long? OriginApplicationId, string? CorrelationId, int CausationDepth, DateTime OccurredAt);

/// <summary>
/// Consumer of outbox events. The Automation module's dispatcher claims pending wf.DomainEvents and calls every
/// handler whose CanHandle returns true. Handlers MUST be idempotent (an event can be delivered more than once).
/// Register with services.AddScoped&lt;IDomainEventHandler, MyHandler&gt;().
/// </summary>
public interface IDomainEventHandler
{
    string Name { get; }
    bool CanHandle(string eventType);
    Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct);
}

/// <summary>Processes pending outbox events once (used by the background worker and by tests, where workers are disabled).</summary>
public interface IEventDispatcher
{
    Task<int> DispatchPendingAsync(int batchSize = 100, CancellationToken ct = default);
}

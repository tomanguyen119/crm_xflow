using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Ai.Tools;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Core.Marketing;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Marketing;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Sales;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Ai;

public sealed class AgentActionDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long ConversationId { get; set; }
    public string AgentType { get; set; } = "";
    public string ActionType { get; set; } = "";
    public string Status { get; set; } = "";
    public string EntityType { get; set; } = "";
    public long EntityId { get; set; }
    public string? EntityCode { get; set; }
    public string Title { get; set; } = "";
    public string? Reason { get; set; }
    public JsonElement Payload { get; set; }
    public long ProposedBy { get; set; }
    public string? ProposedByName { get; set; }
    public long? DecidedBy { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    public DateTime? ExecutedAt { get; set; }
    public JsonElement? Result { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public IReadOnlyList<string> RequiredPermissions { get; set; } = Array.Empty<string>();
    /// <summary>True when the current user holds every permission needed to confirm (data scope is still checked on confirmation).</summary>
    public bool CanConfirm { get; set; }
}

/// <summary>Filters of the AI action list; AgentType = SALES/MARKETING/PROJECT/SUPPORT/MANAGEMENT (the agent that proposed the action).</summary>
public sealed record AgentActionQuery(string? Status, long? ConversationId, string? ActionType, bool? MineOnly, string? AgentType = null);

/// <summary>A proposal built by an action tool. Payload is stored as JSON and shown to the human who decides.</summary>
public sealed record ProposalDraft(string ActionType, string EntityType, long EntityId, string? EntityCode, string Title, string? Reason, object Payload);

// ----- payloads (stored in ai.AgentActions.PayloadJson) -----
public sealed record CreateTaskPayload(string Title, string? Description, string TaskType, string Priority, DateTime? DueAt, long? AssigneeUserId,
    string? AssigneeName, string? EntityType, long? EntityId);
public sealed record SendMessagePayload(string Channel, string TemplateCode, string Language, string Purpose, string RecipientEntityType, long RecipientEntityId,
    string Recipient, IReadOnlyDictionary<string, string> Variables, string? PreviewSubject, string PreviewBody);
public sealed record UpdateLeadStatusPayload(long LeadId, string FromStatus, string Status, string? Reason);
public sealed record AssignOwnerPayload(long LeadId, long? FromOwnerUserId, long OwnerUserId, string? OwnerName);
public sealed record CreateActivityPayload(string EntityType, long EntityId, string ActivityType, string Subject, string? Content, string? Outcome, DateTime? ActivityAt);
public sealed record QuotationNotesPayload(long QuotationId, string? CurrentNotes, string Notes, string RowVersion);
/// <summary>A line of a quotation draft. <see cref="PreviewUnitPrice"/> is the active price-list price when proposed (shown to the human);
/// on confirmation the quotation service prices the line again from the price list valid on that day.</summary>
public sealed record QuotationDraftLine(long ProductId, string? ProductName, long? ModuleId, string? ModuleName, string ItemType, decimal Quantity,
    string? Unit, decimal PreviewUnitPrice, decimal VatPercent, string? Description, string? Phase);
public sealed record QuotationDraftPayload(long CustomerId, string? CustomerName, long? OpportunityId, long? ContactId, string QuotationType, string Title,
    string Currency, DateTime? ValidUntil, string? Notes, IReadOnlyList<QuotationDraftLine> Items, decimal PreviewSubTotal);
public sealed record CampaignDraftPayload(string Name, string? Objective, string Channel, long TemplateId, string TemplateCode, string Language,
    long SegmentId, string SegmentName, decimal? Budget, string Currency);
public sealed record TemplateDraftPayload(string Code, string Channel, string Purpose, string Language, string Name, string? Subject, string Body,
    string? ProductLine);
public sealed record TicketReplyPayload(long TicketId, string? TicketCode, string Body, bool IsInternal);
public sealed record TicketAssignPayload(long TicketId, string? TicketCode, long? FromAssigneeUserId, string? FromAssigneeName, long AssigneeUserId, string AssigneeName);
/// <summary>New classification of a ticket; From* is the classification when proposed (a later manual change makes the proposal stale).</summary>
public sealed record TicketClassifyPayload(long TicketId, string? TicketCode, string FromTicketType, string FromPriority, string FromImpact,
    string TicketType, string Priority, string Impact);
/// <summary>Minutes drafted for a project meeting; CurrentMinutes is what the meeting held when proposed (shown to the human).</summary>
public sealed record MeetingMinutesPayload(long ProjectId, string? ProjectCode, long MeetingId, string MeetingTitle, string MeetingStatus,
    string? CurrentMinutes, string Minutes);

/// <summary>
/// Human-in-the-loop actions proposed by agents. Proposals change nothing; a user holding ai.actions.confirm AND the permission of the
/// underlying operation confirms, and the existing module service executes it as that user (data scope applies again). Sending a
/// message is never done in the request: confirmation publishes <see cref="AiEvents.ActionConfirmed"/> and the outbox worker sends it.
/// </summary>
public sealed class AgentActionService
{
    private const int MaxOpenProposalsPerConversation = 25;
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ITaskWriter _taskWriter;
    private readonly LeadService _leads;
    private readonly ContactService _contacts;
    private readonly CustomerService _customers;
    private readonly OpportunityService _opportunities;
    private readonly ActivityService _activities;
    private readonly IQuotationService _quotations;
    private readonly ProjectService _projects;
    private readonly SupportService _support;
    private readonly CampaignService _campaigns;
    private readonly MessagingAdminService _messaging;
    private readonly ProjectMeetingService _meetings;
    private readonly IClock _clock;
    private readonly ILogger<AgentActionService> _log;
    private readonly XFlow.Crm.Infrastructure.Discovery.IDiscoveryCampaignService? _discovery;

    public AgentActionService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, ITaskWriter taskWriter,
        LeadService leads, ContactService contacts, CustomerService customers, OpportunityService opportunities, ActivityService activities,
        IQuotationService quotations, ProjectService projects, SupportService support, CampaignService campaigns, MessagingAdminService messaging,
        ProjectMeetingService meetings, IClock clock, ILogger<AgentActionService> log,
        XFlow.Crm.Infrastructure.Discovery.IDiscoveryCampaignService? discovery = null)
    {
        _campaigns = campaigns; _messaging = messaging; _meetings = meetings; _discovery = discovery;
        _db = db; _user = user; _audit = audit; _events = events; _taskWriter = taskWriter; _leads = leads; _contacts = contacts; _customers = customers;
        _opportunities = opportunities; _activities = activities; _quotations = quotations; _projects = projects; _support = support; _clock = clock; _log = log;
    }

    public static IReadOnlyList<string> PermissionsFor(string actionType) => actionType switch
    {
        AgentActionTypes.CreateTask => new[] { AiPermissions.ActionsConfirm, Permissions.TasksManage },
        AgentActionTypes.SendMessage => new[] { AiPermissions.ActionsConfirm, Permissions.ActivitiesManage },
        AgentActionTypes.UpdateLeadStatus => new[] { AiPermissions.ActionsConfirm, Permissions.LeadsUpdate },
        AgentActionTypes.AssignOwner => new[] { AiPermissions.ActionsConfirm, Permissions.LeadsAssign },
        AgentActionTypes.CreateActivity => new[] { AiPermissions.ActionsConfirm, Permissions.ActivitiesManage },
        AgentActionTypes.QuotationNotes => new[] { AiPermissions.ActionsConfirm, Permissions.QuotationsUpdate },
        AgentActionTypes.QuotationDraft => new[] { AiPermissions.ActionsConfirm, Permissions.QuotationsCreate },
        AgentActionTypes.CampaignDraft => new[] { AiPermissions.ActionsConfirm, MarketingPermissions.CampaignsManage },
        AgentActionTypes.TemplateDraft => new[] { AiPermissions.ActionsConfirm, Permissions.MessagingManage },
        AgentActionTypes.TicketReply => new[] { AiPermissions.ActionsConfirm, SupportPermissions.TicketsManage },
        AgentActionTypes.TicketAssign => new[] { AiPermissions.ActionsConfirm, SupportPermissions.TicketsAssign },
        AgentActionTypes.TicketClassify => new[] { AiPermissions.ActionsConfirm, SupportPermissions.TicketsManage },
        // writing minutes also requires being the PM or projects.manage (checked by ProjectMeetingService)
        AgentActionTypes.MeetingMinutes => new[] { AiPermissions.ActionsConfirm, ProjectPermissions.View },
        AgentActionTypes.DiscoveryCampaignDraft => new[] { AiPermissions.ActionsConfirm, XFlow.Crm.Core.Discovery.DiscoveryPermissions.Manage },
        _ => throw new ArgumentOutOfRangeException(nameof(actionType), actionType, "Unknown action type")
    };

    // ------------------------------------------------------------------ record visibility (as the current user)
    /// <summary>Loads the record through its module service so the caller's permissions and data scope apply. Returns (code, label).</summary>
    public async Task<(string? Code, string? Label)> EnsureVisibleAsync(string entityType, long id, CancellationToken ct)
    {
        void Need(string perm) { if (!_user.Has(perm)) throw new ForbiddenException($"You need '{perm}' to use {entityType} records."); }
        switch (entityType)
        {
            case "LEAD": Need(Permissions.LeadsView); var l = await _leads.GetAsync(id, ct); return (l.Code, l.FullName ?? l.CompanyName);
            case "CUSTOMER": Need(Permissions.CustomersView); var c = await _customers.GetAsync(id, ct); return (c.Code, c.Name);
            case "CONTACT": Need(Permissions.CustomersView); var ct0 = await _contacts.GetAsync(id, ct); return (null, ct0.FullName);
            case "OPPORTUNITY": Need(Permissions.OpportunitiesView); var o = await _opportunities.GetAsync(id, ct); return (o.Code, o.Name);
            case "QUOTATION": Need(Permissions.QuotationsView); var q = await _quotations.GetAsync(id, ct); return (q.Code, q.Title);
            case "PROJECT":
                Need(ProjectPermissions.View);
                dynamic p = await _projects.GetAsync(id, ct);
                var pd = (IDictionary<string, object?>)p.project;
                return (pd["Code"]?.ToString(), pd["Name"]?.ToString());
            case "TICKET":
                Need(SupportPermissions.TicketsView);
                dynamic t = await _support.GetAsync(id, ct);
                var td = (IDictionary<string, object?>)t.ticket;
                return (td["Code"]?.ToString(), td["Title"]?.ToString());
            default: throw ValidationException.For("entityType", $"Unsupported entity type '{entityType}'.");
        }
    }

    // ------------------------------------------------------------------ propose
    public async Task<AgentActionDto> ProposeAsync(ProposalDraft d, AgentToolContext ctx, CancellationToken ct)
    {
        if (!AgentActionTypes.All.Contains(d.ActionType)) throw ValidationException.For("actionType", "Unknown action type.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM ai.AgentActions WITH (UPDLOCK, HOLDLOCK) WHERE ConversationId=@c AND Status='PROPOSED'", new { c = ctx.ConversationId }, tx, cancellationToken: ct));
        if (open >= MaxOpenProposalsPerConversation)
            throw new BusinessRuleException("ai_too_many_proposals", $"This conversation already has {open} pending proposals; confirm or reject them first.");
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO ai.AgentActions (ConversationId, ToolCallId, AgentType, ActionType, EntityType, EntityId, EntityCode, Title, Reason, PayloadJson, ProposedBy, CreatedBy)
OUTPUT INSERTED.Id VALUES (@ConversationId, @ToolCallId, @AgentType, @ActionType, @EntityType, @EntityId, @EntityCode, @Title, @Reason, @PayloadJson, @me, @me)",
            new
            {
                ctx.ConversationId, ToolCallId = ctx.ToolCallId > 0 ? ctx.ToolCallId : (long?)null, ctx.AgentType, d.ActionType, d.EntityType, d.EntityId, d.EntityCode, // ToolCallId 0: proposed by a workflow, not a tool call
                Title = Trim(d.Title, 300)!, Reason = Trim(d.Reason, 1000), PayloadJson = JsonDefaults.Serialize(d.Payload), me = _user.UserId
            }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "ai.action.proposed", AiEvents.EntityType, id, null,
            new { d.ActionType, d.EntityType, d.EntityId, ctx.ConversationId, ctx.AgentType }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("AI action {ActionId} ({Type}) proposed in conversation {ConversationId} for user {UserId}", id, d.ActionType, ctx.ConversationId, _user.UserId);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ queries
    private (string Sql, DynamicParameters P) Visibility(string alias = "a")
    {
        var p = new DynamicParameters();
        p.Add("__me", _user.UserId ?? -1);
        if (!_user.Has(AiPermissions.ActionsConfirm)) return ($"{alias}.ProposedBy = @__me", p);
        var (scope, sp) = DataScopeFilter.For(_user, $"{alias}.ProposedBy");
        p.AddDynamicParams(sp);
        return ($"({alias}.ProposedBy = @__me OR {scope})", p);
    }

    private const string Select = @"
SELECT a.Id, a.Code, a.ConversationId, a.AgentType, a.ActionType, a.Status, a.EntityType, a.EntityId, a.EntityCode, a.Title, a.Reason, a.PayloadJson,
       a.ProposedBy, pu.FullName AS ProposedByName, a.DecidedBy, du.FullName AS DecidedByName, a.DecidedAt, a.DecisionNote, a.ExecutedAt, a.ResultJson,
       a.Error, a.CreatedAt
FROM ai.AgentActions a JOIN sec.Users pu ON pu.Id = a.ProposedBy LEFT JOIN sec.Users du ON du.Id = a.DecidedBy";

    private sealed record Row(long Id, string Code, long ConversationId, string AgentType, string ActionType, string Status, string EntityType, long EntityId,
        string? EntityCode, string Title, string? Reason, string PayloadJson, long ProposedBy, string? ProposedByName, long? DecidedBy, string? DecidedByName,
        DateTime? DecidedAt, string? DecisionNote, DateTime? ExecutedAt, string? ResultJson, string? Error, DateTime CreatedAt);

    private AgentActionDto Map(Row r)
    {
        var perms = PermissionsFor(r.ActionType);
        return new AgentActionDto
        {
            Id = r.Id, Code = r.Code, ConversationId = r.ConversationId, AgentType = r.AgentType, ActionType = r.ActionType, Status = r.Status,
            EntityType = r.EntityType, EntityId = r.EntityId, EntityCode = r.EntityCode, Title = r.Title, Reason = r.Reason,
            Payload = JsonDocument.Parse(r.PayloadJson).RootElement.Clone(), ProposedBy = r.ProposedBy, ProposedByName = r.ProposedByName,
            DecidedBy = r.DecidedBy, DecidedByName = r.DecidedByName, DecidedAt = r.DecidedAt, DecisionNote = r.DecisionNote, ExecutedAt = r.ExecutedAt,
            Result = r.ResultJson is null ? null : JsonDocument.Parse(r.ResultJson).RootElement.Clone(), Error = r.Error, CreatedAt = r.CreatedAt,
            RequiredPermissions = perms, CanConfirm = r.Status == AgentActionStatuses.Proposed && perms.All(_user.Has)
        };
    }

    public async Task<PagedResult<AgentActionDto>> ListAsync(AgentActionQuery q, PageRequest page, CancellationToken ct)
    {
        var (vis, p) = Visibility();
        var where = new List<string> { vis };
        if (!string.IsNullOrWhiteSpace(q.Status)) { where.Add("a.Status = @status"); p.Add("status", q.Status.Trim().ToUpperInvariant()); }
        if (!string.IsNullOrWhiteSpace(q.ActionType)) { where.Add("a.ActionType = @type"); p.Add("type", q.ActionType.Trim().ToUpperInvariant()); }
        if (q.ConversationId is not null) { where.Add("a.ConversationId = @conv"); p.Add("conv", q.ConversationId); }
        if (!string.IsNullOrWhiteSpace(q.AgentType))
        {
            var agent = q.AgentType.Trim().ToUpperInvariant();
            if (!AgentTypes.IsValid(agent)) throw ValidationException.For("agentType", $"agentType must be one of {string.Join(", ", AgentTypes.All)}");
            where.Add("a.AgentType = @agent"); p.Add("agent", agent);
        }
        if (q.MineOnly == true) where.Add("a.ProposedBy = @__me");
        p.Add("offset", page.Offset); p.Add("size", page.SafePageSize);
        var w = string.Join(" AND ", where);
        await using var conn = await _db.OpenAsync(ct);
        var total = await conn.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT COUNT(*) FROM ai.AgentActions a WHERE {w}", p, cancellationToken: ct));
        var rows = await conn.QueryAsync<Row>(new CommandDefinition($"{Select} WHERE {w} ORDER BY a.Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY", p, cancellationToken: ct));
        return new PagedResult<AgentActionDto>(rows.Select(Map).ToList(), total, page.SafePage, page.SafePageSize);
    }

    public async Task<AgentActionDto> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        return Map(await LoadVisibleAsync(conn, null, id, ct));
    }

    private async Task<Row> LoadVisibleAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (vis, p) = Visibility();
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition($"{Select} WHERE a.Id = @id AND {vis}", p, tx, cancellationToken: ct))
               ?? throw new NotFoundException("AI action", id);
    }

    // ------------------------------------------------------------------ reject
    public async Task<AgentActionDto> RejectAsync(long id, string? note, CancellationToken ct)
    {
        if (!_user.Has(AiPermissions.ActionsConfirm)) throw new ForbiddenException("Rejecting an AI action requires ai.actions.confirm.");
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var row = await LoadVisibleAsync(conn, tx, id, ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.AgentActions SET Status='REJECTED', DecidedBy=@me, DecidedAt=@now, DecisionNote=@note, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND Status='PROPOSED'", new { id, me = _user.UserId, now = _clock.UtcNow, note = Trim(note, 1000) }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException($"The action is already {row.Status}.");
        await _audit.WriteAsync(conn, tx, "ai.action.rejected", AiEvents.EntityType, id, new { row.Status }, new { Status = AgentActionStatuses.Rejected, note }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("AI action {ActionId} rejected by {UserId}", id, _user.UserId);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ confirm + execute
    public async Task<AgentActionDto> ConfirmAsync(long id, string? note, CancellationToken ct)
    {
        Row row;
        await using (var conn0 = await _db.OpenAsync(ct)) row = await LoadVisibleAsync(conn0, null, id, ct);
        var missing = PermissionsFor(row.ActionType).Where(p => !_user.Has(p)).ToList();
        if (missing.Count > 0) throw new ForbiddenException($"Confirming this action requires: {string.Join(", ", missing)}.");
        if (row.Status != AgentActionStatuses.Proposed) throw new ConflictException($"The action is already {row.Status}.");

        if (row.ActionType == AgentActionTypes.SendMessage) return await ConfirmMessageAsync(row, note, ct);
        if (row.ActionType == AgentActionTypes.CreateTask) return await ConfirmTaskAsync(row, note, ct);

        await ClaimAsync(row, note, null, ct);
        try
        {
            object result = row.ActionType switch
            {
                AgentActionTypes.UpdateLeadStatus => await ExecLeadStatusAsync(Payload<UpdateLeadStatusPayload>(row), ct),
                AgentActionTypes.AssignOwner => await ExecAssignAsync(Payload<AssignOwnerPayload>(row), ct),
                AgentActionTypes.CreateActivity => await ExecActivityAsync(Payload<CreateActivityPayload>(row), ct),
                AgentActionTypes.QuotationNotes => await ExecQuotationNotesAsync(Payload<QuotationNotesPayload>(row), ct),
                AgentActionTypes.QuotationDraft => await ExecQuotationDraftAsync(Payload<QuotationDraftPayload>(row), row.Id, ct),
                AgentActionTypes.CampaignDraft => await ExecCampaignDraftAsync(Payload<CampaignDraftPayload>(row), ct),
                AgentActionTypes.TemplateDraft => await ExecTemplateDraftAsync(Payload<TemplateDraftPayload>(row), ct),
                AgentActionTypes.TicketReply => await ExecTicketReplyAsync(Payload<TicketReplyPayload>(row), ct),
                AgentActionTypes.TicketAssign => await ExecTicketAssignAsync(Payload<TicketAssignPayload>(row), ct),
                AgentActionTypes.TicketClassify => await ExecTicketClassifyAsync(Payload<TicketClassifyPayload>(row), ct),
                AgentActionTypes.MeetingMinutes => await ExecMeetingMinutesAsync(Payload<MeetingMinutesPayload>(row), row.Id, ct),
                AgentActionTypes.DiscoveryCampaignDraft => await ExecDiscoveryCampaignDraftAsync(Payload<DiscoveryCampaignDraftPayload>(row), ct),
                _ => throw new InvalidOperationException($"No executor for {row.ActionType}")
            };
            await CompleteAsync(id, result, ct);
        }
        catch (AppException ex)
        {
            await FailAsync(id, ex.Message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "AI action {ActionId} failed", id);
            await FailAsync(id, "The operation failed unexpectedly; see the server log.", ct);
        }
        return await GetAsync(id, ct);
    }

    private static T Payload<T>(Row r) => JsonSerializer.Deserialize<T>(r.PayloadJson, JsonDefaults.Options)
                                          ?? throw new InvalidOperationException($"Invalid payload of AI action {r.Id}");

    private async Task ClaimAsync(Row row, string? note, Func<IDbConnection, IDbTransaction, Task>? inTransaction, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.AgentActions SET Status='CONFIRMED', DecidedBy=@me, DecidedAt=@now, DecisionNote=@note, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND Status='PROPOSED'", new { id = row.Id, me = _user.UserId, now = _clock.UtcNow, note = Trim(note, 1000) }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The action was decided by someone else.");
        await _audit.WriteAsync(conn, tx, "ai.action.confirmed", AiEvents.EntityType, row.Id, new { Status = AgentActionStatuses.Proposed },
            new { Status = AgentActionStatuses.Confirmed, row.ActionType, row.EntityType, row.EntityId, note }, ct);
        if (inTransaction is not null) await inTransaction(conn, tx);
        await tx.CommitAsync(ct);
    }

    private async Task CompleteAsync(long id, object result, CancellationToken ct, IDbConnection? conn = null, IDbTransaction? tx = null)
    {
        async Task Run(IDbConnection c, IDbTransaction t)
        {
            await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.AgentActions SET Status='EXECUTED', ExecutedAt=@now, ResultJson=@result, Error=NULL, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
                new { id, now = _clock.UtcNow, result = JsonDefaults.Serialize(result), me = _user.UserId }, t, cancellationToken: ct));
            await _audit.WriteAsync(c, t, "ai.action.executed", AiEvents.EntityType, id, null, new { Status = AgentActionStatuses.Executed, result }, ct);
        }
        if (conn is not null && tx is not null) { await Run(conn, tx); return; }
        await using var c2 = await _db.OpenAsync(ct);
        await using var t2 = await c2.BeginTransactionAsync(ct);
        await Run(c2, t2);
        await t2.CommitAsync(ct);
        _log.LogInformation("AI action {ActionId} executed", id);
    }

    private async Task FailAsync(long id, string error, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(CancellationToken.None);
        await using var t = await c.BeginTransactionAsync(CancellationToken.None);
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.AgentActions SET Status='FAILED', Error=@error, UpdatedAt=@now, UpdatedBy=@me WHERE Id=@id",
            new { id, error = Trim(error, 1000), now = _clock.UtcNow, me = _user.UserId }, t));
        await _audit.WriteAsync(c, t, "ai.action.failed", AiEvents.EntityType, id, null, new { Status = AgentActionStatuses.Failed, error });
        await t.CommitAsync(CancellationToken.None);
        _log.LogWarning("AI action {ActionId} failed: {Error}", id, error);
    }

    private async Task<object> ExecLeadStatusAsync(UpdateLeadStatusPayload p, CancellationToken ct)
    {
        var lead = await _leads.ChangeStatusAsync(p.LeadId, p.Status, p.Reason, ct);
        return new { leadId = lead.Id, lead.Code, lead.Status };
    }

    private async Task<object> ExecAssignAsync(AssignOwnerPayload p, CancellationToken ct)
    {
        var lead = await _leads.AssignAsync(p.LeadId, p.OwnerUserId, ct);
        return new { leadId = lead.Id, lead.Code, lead.OwnerUserId, lead.OwnerName };
    }

    private async Task<object> ExecActivityAsync(CreateActivityPayload p, CancellationToken ct)
    {
        var a = await _activities.CreateAsync(new ActivityInput(p.EntityType, p.EntityId, p.ActivityType, p.Subject, p.Content, p.Outcome, p.ActivityAt, null), ct);
        return new { activityId = a.Id, a.EntityType, a.EntityId, a.ActivityType, a.Subject };
    }

    private async Task<object> ExecQuotationNotesAsync(QuotationNotesPayload p, CancellationToken ct)
    {
        var q = await _quotations.GetAsync(p.QuotationId, ct);
        // only the notes change: every other field and every line is sent back exactly as stored (no repricing)
        var items = (q.Items ?? new List<SalesItemDto>()).OrderBy(i => i.LineNumber).Select(i => new QuotationItemRequest(i.ProductId, i.ModuleId, i.ItemType,
            i.Description, i.Phase, i.Quantity, i.Unit, i.UnitPrice, i.DiscountPercent, i.VatPercent)).ToList();
        var updated = await _quotations.UpdateAsync(q.Id, new QuotationRequest(q.CustomerId, q.ContactId, q.OpportunityId, q.QuotationType, q.Title, q.Currency,
            q.IssueDate, q.ValidUntil, q.HeaderDiscountPercent, q.PaymentTerms, p.Notes, q.OwnerUserId, items, p.RowVersion), ct);
        if (updated.TotalAmount != q.TotalAmount)
            _log.LogWarning("Quotation {QuotationId} total changed from {Before} to {After} after a notes-only update", q.Id, q.TotalAmount, updated.TotalAmount);
        return new { quotationId = updated.Id, updated.Code, updated.Status, notes = updated.Notes };
    }

    private async Task<object> ExecQuotationDraftAsync(QuotationDraftPayload p, long actionId, CancellationToken ct)
    {
        // unit prices are not taken from the proposal: the quotation service prices every line from the price list valid today
        var items = p.Items.Select(i => new QuotationItemRequest(i.ProductId, i.ModuleId, i.ItemType, i.Description, i.Phase, i.Quantity, null, null, 0m,
            i.VatPercent)).ToList();
        var notes = string.IsNullOrWhiteSpace(p.Notes) ? $"Soạn từ đề xuất AI ai-action:{actionId}" : p.Notes;
        var q = await _quotations.CreateAsync(new QuotationRequest(p.CustomerId, p.ContactId, p.OpportunityId, p.QuotationType, p.Title, p.Currency, null,
            p.ValidUntil, null, null, notes, null, items, null), ct);
        return new { quotationId = q.Id, q.Code, q.Status, q.TotalAmount, q.Currency };
    }

    private async Task<object> ExecCampaignDraftAsync(CampaignDraftPayload p, CancellationToken ct)
    {
        var id = await _campaigns.CreateAsync(new CampaignInput
        {
            Name = p.Name, Objective = p.Objective, Channel = p.Channel, TemplateId = p.TemplateId, Language = p.Language, SegmentId = p.SegmentId,
            Budget = p.Budget, Currency = p.Currency, OwnerUserId = _user.UserId
        }, ct);
        return new { campaignId = id, status = CampaignStatuses.Draft };
    }

    private async Task<object> ExecDiscoveryCampaignDraftAsync(DiscoveryCampaignDraftPayload p, CancellationToken ct)
    {
        var svc = _discovery ?? throw new InvalidOperationException("AI Lead Discovery is not registered");
        var c = await svc.CreateAsync(new XFlow.Crm.Infrastructure.Discovery.CampaignRequest
        {
            Name = p.Name, ProductLine = p.ProductLine, SourceCodes = p.SourceCodes.ToArray(), Keywords = p.Keywords.ToArray(), Industries = p.Industries.ToArray(),
            Provinces = p.Provinces.ToArray(), Regions = p.Regions.ToArray(), BusinessTypes = p.BusinessTypes.ToArray(), SoftwareNeeds = p.SoftwareNeeds.ToArray(),
            TargetWebsites = p.TargetWebsites.ToArray(), TargetCount = p.TargetCount, DailyLimit = p.DailyLimit, AiResearch = p.AiResearch,
            ScheduleType = XFlow.Crm.Core.Discovery.CampaignScheduleTypes.Manual, RequireReview = true, EnrichWebsite = true
        }, ct);
        return new { discoveryCampaignId = c.Id, c.Code, c.Status };
    }

    private async Task<object> ExecTemplateDraftAsync(TemplateDraftPayload p, CancellationToken ct)
    {
        var t = await _messaging.CreateTemplateAsync(new TemplateInput
        {
            Code = p.Code, Channel = p.Channel, Purpose = p.Purpose, Language = p.Language, Name = p.Name, Subject = p.Subject, Body = p.Body,
            ProductLine = p.ProductLine, IsActive = false // a draft: someone with messaging.manage reviews and activates it
        }, ct);
        return new { templateId = t.Id, t.Code, t.Channel, t.Language, isActive = false };
    }

    private async Task<object> ExecTicketReplyAsync(TicketReplyPayload p, CancellationToken ct)
    {
        var commentId = await _support.AddCommentAsync(p.TicketId, new TicketCommentRequest(p.Body, p.IsInternal), ct);
        return new { ticketId = p.TicketId, commentId, p.IsInternal };
    }

    private async Task<object> ExecTicketAssignAsync(TicketAssignPayload p, CancellationToken ct)
    {
        await _support.AssignAsync(p.TicketId, p.AssigneeUserId, ct);
        return new { ticketId = p.TicketId, assigneeUserId = p.AssigneeUserId, p.AssigneeName };
    }

    /// <summary>Applies the classification through SupportService.UpdateAsync (tickets.manage, SLA recalculated) keeping every other field.</summary>
    private async Task<object> ExecTicketClassifyAsync(TicketClassifyPayload p, CancellationToken ct)
    {
        dynamic r = await _support.GetAsync(p.TicketId, ct);
        var t = (IDictionary<string, object?>)r.ticket;
        string? S(string k) => t[k]?.ToString();
        if (S("TicketType") != p.FromTicketType || S("Priority") != p.FromPriority || S("Impact") != p.FromImpact)
            throw new ConflictException($"Ticket {p.TicketCode} was reclassified after this proposal; ask the agent again.");
        if (S("Status") == TicketStatuses.Closed)
            throw new BusinessRuleException("ticket_closed", $"Ticket {p.TicketCode} is closed.");
        await _support.UpdateAsync(p.TicketId, new UpdateTicketRequest(S("Title")!, S("Description") ?? "", p.TicketType, p.Impact, p.Priority,
            t["ProductId"] as long?, S("SoftwareVersion"), t["ContractId"] as long?, t["ProjectId"] as long?, S("rowVersion")!), ct);
        return new { ticketId = p.TicketId, p.TicketType, p.Priority, p.Impact };
    }

    private async Task<object> ExecMeetingMinutesAsync(MeetingMinutesPayload p, long actionId, CancellationToken ct)
    {
        await _meetings.SaveMinutesAsync(p.ProjectId, p.MeetingId, p.Minutes, $"ai-action:{actionId}", ct);
        return new { projectId = p.ProjectId, meetingId = p.MeetingId, minutesLength = p.Minutes.Length };
    }

    private async Task<AgentActionDto> ConfirmTaskAsync(Row row, string? note, CancellationToken ct)
    {
        var p = Payload<CreateTaskPayload>(row);
        try
        {
            if (p.EntityType is not null && p.EntityId is not null) await EnsureVisibleAsync(p.EntityType, p.EntityId.Value, ct);
            await ClaimAsync(row, note, async (conn, tx) =>
            {
                var assignee = p.AssigneeUserId ?? _user.UserId;
                if (assignee is not null) await TaskService.EnsureActiveUserAsync(conn, tx, assignee.Value, ct);
                var taskId = await _taskWriter.CreateAsync(conn, tx, new CreateTaskCommand(p.Title, p.Description, p.TaskType, p.EntityType, p.EntityId,
                    assignee, p.DueAt, p.Priority, $"ai-action:{row.Id}"), ct);
                await CompleteAsync(row.Id, new { taskId, assigneeUserId = assignee }, ct, conn, tx);
            }, ct);
        }
        catch (ConflictException) { throw; }
        catch (AppException ex) when (ex is ForbiddenException or NotFoundException or ValidationException or BusinessRuleException)
        {
            await MarkFailedIfProposedAsync(row, note, ex.Message, ct);
        }
        return await GetAsync(row.Id, ct);
    }

    /// <summary>Records a confirmation that could not be executed (validation/scope failure before execution started).</summary>
    private async Task MarkFailedIfProposedAsync(Row row, string? note, string error, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.AgentActions SET Status='FAILED', DecidedBy=@me, DecidedAt=@now, DecisionNote=@note, Error=@error, UpdatedAt=@now, UpdatedBy=@me
WHERE Id=@id AND Status='PROPOSED'", new { id = row.Id, me = _user.UserId, now = _clock.UtcNow, note = Trim(note, 1000), error = Trim(error, 1000) }, tx, cancellationToken: ct));
        if (n == 0) throw new ConflictException("The action was decided by someone else.");
        await _audit.WriteAsync(conn, tx, "ai.action.failed", AiEvents.EntityType, row.Id, null, new { Status = AgentActionStatuses.Failed, error }, ct);
        await tx.CommitAsync(ct);
        _log.LogWarning("AI action {ActionId} could not be executed: {Error}", row.Id, error);
    }

    private async Task<AgentActionDto> ConfirmMessageAsync(Row row, string? note, CancellationToken ct)
    {
        var p = Payload<SendMessagePayload>(row);
        try
        {
            // the confirming user must be able to see the recipient record; the recipient address is re-read now
            var recipient = await ResolveRecipientAsync(p.RecipientEntityType, p.RecipientEntityId, p.Channel, ct);
            if (!string.Equals(recipient.Address, p.Recipient, StringComparison.OrdinalIgnoreCase))
                throw new BusinessRuleException("ai_recipient_changed", "The recipient's contact data changed after the draft was proposed; ask the agent for a new draft.");
            await ClaimAsync(row, note, async (conn, tx) =>
                await _events.PublishAsync(conn, tx, new DomainEventMessage(AiEvents.ActionConfirmed, AiEvents.EntityType, row.Id,
                    new { actionId = row.Id, actionType = row.ActionType, confirmedBy = _user.UserId })), ct);
            _log.LogInformation("AI message action {ActionId} confirmed by {UserId}; queued for the outbox worker", row.Id, _user.UserId);
        }
        catch (ConflictException) { throw; }
        catch (AppException ex) when (ex is ForbiddenException or NotFoundException or ValidationException or BusinessRuleException)
        {
            await MarkFailedIfProposedAsync(row, note, ex.Message, ct);
        }
        return await GetAsync(row.Id, ct);
    }

    public sealed record RecipientInfo(string Address, string? FullName, string? CompanyName, string? Code, bool MarketingConsent);

    /// <summary>Reads the recipient record through its service (caller's scope) and returns the address for the channel.</summary>
    public async Task<RecipientInfo> ResolveRecipientAsync(string entityType, long id, string channel, CancellationToken ct)
    {
        string? email, phone, name, company, code;
        bool consent;
        if (entityType == "LEAD")
        {
            if (!_user.Has(Permissions.LeadsView)) throw new ForbiddenException("You need 'leads.view' to message a lead.");
            var l = await _leads.GetAsync(id, ct);
            (email, phone, name, company, code, consent) = (l.Email, l.Phone, l.FullName, l.CompanyName, l.Code, l.MarketingConsent);
        }
        else if (entityType == "CONTACT")
        {
            if (!_user.Has(Permissions.CustomersView)) throw new ForbiddenException("You need 'customers.view' to message a contact.");
            var c = await _contacts.GetAsync(id, ct);
            (email, phone, name, company, code, consent) = (c.Email, c.Phone, c.FullName, c.CustomerName, null, c.MarketingConsent);
        }
        else throw ValidationException.For("recipientEntityType", "Messages can only be drafted to a LEAD or a CONTACT.");
        var raw = channel == Channels.Email ? email : phone;
        var address = RecipientNormalizer.Normalize(channel, raw)
                      ?? throw new BusinessRuleException("ai_no_recipient", $"The {entityType.ToLowerInvariant()} has no valid {(channel == Channels.Email ? "email address" : "mobile number")}.");
        return new RecipientInfo(address, name, company, code, consent);
    }

    /// <summary>Called by the outbox handler (background scope): sends a confirmed message through IMessageService.</summary>
    public async Task ExecuteConfirmedMessageAsync(long id, IMessageService messages, CancellationToken ct)
    {
        Row? row;
        await using (var conn = await _db.OpenAsync(ct))
            row = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition($"{Select} WHERE a.Id = @id", new { id }, cancellationToken: ct));
        if (row is null || row.ActionType != AgentActionTypes.SendMessage || row.Status != AgentActionStatuses.Confirmed) return; // idempotent
        var p = Payload<SendMessagePayload>(row);
        var ctx = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in p.Variables) ctx[kv.Key] = kv.Value;
        await AddRecipientContextAsync(ctx, p, ct);
        try
        {
            var r = await messages.SendAsync(new OutboundMessage(p.Channel, p.Purpose, p.Recipient, p.TemplateCode, p.Language, ctx,
                p.RecipientEntityType, p.RecipientEntityId, null, $"ai-action:{id}"), ct);
            var result = new { deliveryLogId = r.DeliveryLogId, status = r.Status, blockReason = r.BlockReason, error = r.Error };
            if (r.Status is DeliveryStatuses.Sent or DeliveryStatuses.Queued or DeliveryStatuses.Delivered) await CompleteAsync(id, result, ct);
            else await FailWithResultAsync(id, result, $"Message {r.Status}{(r.BlockReason is null ? "" : $" ({r.BlockReason})")}{(r.Error is null ? "" : $": {r.Error}")}", ct);
        }
        catch (AppException ex)
        {
            await FailAsync(id, ex.Message, ct);
        }
    }

    private async Task AddRecipientContextAsync(Dictionary<string, object?> ctx, SendMessagePayload p, CancellationToken ct)
    {
        // facts of the recipient always come from the CRM record (never from the model's variables)
        await using var conn = await _db.OpenAsync(ct);
        if (p.RecipientEntityType == "LEAD")
        {
            var l = await conn.QuerySingleOrDefaultAsync<(string? FullName, string? CompanyName, string Code, bool MarketingConsent)>(new CommandDefinition(
                "SELECT FullName, CompanyName, Code, MarketingConsent FROM crm.Leads WHERE Id=@id", new { id = p.RecipientEntityId }, cancellationToken: ct));
            ctx["fullName"] = l.FullName; ctx["companyName"] = l.CompanyName; ctx["leadCode"] = l.Code; ctx["marketingConsent"] = l.MarketingConsent;
        }
        else
        {
            var c = await conn.QuerySingleOrDefaultAsync<(string FullName, string? CustomerName, bool MarketingConsent)>(new CommandDefinition(
                "SELECT c.FullName, cu.Name AS CustomerName, c.MarketingConsent FROM crm.Contacts c LEFT JOIN crm.Customers cu ON cu.Id=c.CustomerId WHERE c.Id=@id",
                new { id = p.RecipientEntityId }, cancellationToken: ct));
            ctx["fullName"] = c.FullName; ctx["companyName"] = c.CustomerName; ctx["customerName"] = c.CustomerName; ctx["marketingConsent"] = c.MarketingConsent;
        }
    }

    private async Task FailWithResultAsync(long id, object result, string error, CancellationToken ct)
    {
        await using var c = await _db.OpenAsync(ct);
        await using var t = await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(@"
UPDATE ai.AgentActions SET Status='FAILED', ResultJson=@result, Error=@error, ExecutedAt=@now, UpdatedAt=@now WHERE Id=@id",
            new { id, result = JsonDefaults.Serialize(result), error = Trim(error, 1000), now = _clock.UtcNow }, t, cancellationToken: ct));
        await _audit.WriteAsync(c, t, "ai.action.failed", AiEvents.EntityType, id, null, new { Status = AgentActionStatuses.Failed, error, result }, ct);
        await t.CommitAsync(ct);
        _log.LogWarning("AI message action {ActionId} not delivered: {Error}", id, error);
    }

    internal static string? Trim(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
}

/// <summary>Outbox consumer: performs the send of confirmed SEND_MESSAGE actions (never inside the confirming request).</summary>
public sealed class AgentActionMessageHandler : IDomainEventHandler
{
    private readonly AgentActionService _actions;
    private readonly IMessageService _messages;
    public AgentActionMessageHandler(AgentActionService actions, IMessageService messages) { _actions = actions; _messages = messages; }
    public string Name => "ai-action-message";
    public bool CanHandle(string eventType) => eventType == AiEvents.ActionConfirmed;
    public Task HandleAsync(DomainEventEnvelope evt, CancellationToken ct) => _actions.ExecuteConfirmedMessageAsync(evt.EntityId, _messages, ct);
}

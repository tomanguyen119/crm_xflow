using Dapper;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Crm;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Infrastructure.Sales;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>Base of the propose_* tools: every proposal is stored as PROPOSED and changes nothing until a human confirms it.</summary>
public abstract class ProposalToolBase : AgentToolBase
{
    protected readonly AgentActionService Actions;
    protected ProposalToolBase(AgentActionService actions) => Actions = actions;
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { AiPermissions.Use };

    protected async Task<AgentToolResult> ProposeAsync(ProposalDraft d, AgentToolContext ctx, CancellationToken ct)
    {
        var a = await Actions.ProposeAsync(d, ctx, ct);
        return new AgentToolResult(new
        {
            actionId = a.Id, code = a.Code, status = a.Status, actionType = a.ActionType, title = a.Title,
            note = "Stored as a PROPOSAL only. Nothing has been changed or sent. A user with the required permission must confirm it in the AI Agent Center.",
            requiredPermissions = a.RequiredPermissions
        }, $"proposed {a.ActionType} {a.Code}", a.EntityId > 0
            ? new[] { new RecordRef("AI_ACTION", a.Id, a.Code, a.Title), new RecordRef(a.EntityType, a.EntityId, a.EntityCode, null) }
            : new[] { new RecordRef("AI_ACTION", a.Id, a.Code, a.Title) });
    }

    protected const string ReasonProp = "\"reason\":{\"type\":\"string\",\"description\":\"Why this action is proposed, citing the records/facts used\"}";
}

public sealed class ProposeCreateTaskTool : ProposalToolBase
{
    private readonly IDbConnectionFactory _db;
    public ProposeCreateTaskTool(AgentActionService actions, IDbConnectionFactory db) : base(actions) => _db = db;
    public override string Name => "propose_create_task";
    public override string Description =>
        "PROPOSE a follow-up task (call, email, meeting, ...) optionally linked to a LEAD, CUSTOMER, CONTACT, OPPORTUNITY, QUOTATION or CONTRACT. " +
        "The task is created only after a user confirms. Default assignee: the user who confirms.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "title":{"type":"string"},"description":{"type":"string"},
      "taskType":{"type":"string","enum":["CALL","EMAIL","MEETING","DEMO","FOLLOWUP","DOCUMENT","GENERAL"]},
      "priority":{"type":"string","enum":["HIGH","MEDIUM","LOW"]},
      "dueAt":{"type":"string","description":"ISO date-time (UTC)"},
      "assigneeUserId":{"type":"integer"},
      "entityType":{"type":"string","enum":["LEAD","CUSTOMER","CONTACT","OPPORTUNITY","QUOTATION","CONTRACT"]},
      "entityId":{"type":"integer"},
    """ + ReasonProp + """
     },"required":["title","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => AllAgents;

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var title = a.RequiredString("title", 300);
        var entityType = a.Code("entityType", new[] { "LEAD", "CUSTOMER", "CONTACT", "OPPORTUNITY", "QUOTATION", "CONTRACT" });
        var entityId = a.Long("entityId");
        if ((entityType is null) != (entityId is null)) throw new ToolArgumentException("entityType and entityId must be given together.");
        string? code = null;
        if (entityType is not null && entityType != "CONTRACT") (code, _) = await Actions.EnsureVisibleAsync(entityType, entityId!.Value, ct);
        var assignee = a.Long("assigneeUserId");
        string? assigneeName = null;
        if (assignee is not null)
        {
            await using var c = await _db.OpenAsync(ct);
            assigneeName = await c.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT FullName FROM sec.Users WHERE Id=@assignee AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'", new { assignee }, cancellationToken: ct))
                ?? throw new ToolArgumentException($"User {assignee} is not an active staff user.");
        }
        var due = a.Date("dueAt");
        if (due is not null && due < DateTime.UtcNow.AddDays(-1)) throw new ToolArgumentException("dueAt must not be in the past.");
        var payload = new CreateTaskPayload(title, a.String("description", 4000), a.String("taskType", 30)?.ToUpperInvariant() ?? "FOLLOWUP",
            a.Code("priority", CrmCodes.Priorities) ?? "MEDIUM", due, assignee, assigneeName, entityType, entityId);
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.CreateTask, entityType ?? "TASK", entityId ?? 0, code, $"Tạo công việc: {title}",
            a.RequiredString("reason", 1000), payload), ctx, ct);
    }
}

public sealed class ProposeLeadStatusTool : ProposalToolBase
{
    private readonly LeadService _leads;
    public ProposeLeadStatusTool(AgentActionService actions, LeadService leads) : base(actions) => _leads = leads;
    public override string Name => "propose_update_lead_status";
    public override string Description =>
        "PROPOSE changing a lead's status (allowed transitions are listed by get_lead; UNQUALIFIED needs a reason). Applied only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"leadId":{"type":"integer"},
      "status":{"type":"string","enum":["NEW","CONTACTED","NURTURING","QUALIFIED","UNQUALIFIED"]},
    """ + ReasonProp + """
     },"required":["leadId","status","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var lead = await _leads.GetAsync(a.RequiredLong("leadId"), ct);
        var status = a.RequiredCode("status", new[] { "NEW", "CONTACTED", "NURTURING", "QUALIFIED", "UNQUALIFIED" });
        var reason = a.RequiredString("reason", 1000);
        if (!lead.AllowedNextStatuses.Contains(status))
            throw new ToolArgumentException($"Lead {lead.Code} is {lead.Status}; allowed next statuses: {string.Join(", ", lead.AllowedNextStatuses)}.");
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.UpdateLeadStatus, "LEAD", lead.Id, lead.Code,
            $"Lead {lead.Code}: {lead.Status} → {status}", reason, new UpdateLeadStatusPayload(lead.Id, lead.Status, status, reason)), ctx, ct);
    }
}

public sealed class ProposeAssignOwnerTool : ProposalToolBase
{
    private readonly LeadService _leads;
    private readonly IDbConnectionFactory _db;
    public ProposeAssignOwnerTool(AgentActionService actions, LeadService leads, IDbConnectionFactory db) : base(actions) { _leads = leads; _db = db; }
    public override string Name => "propose_assign_owner";
    public override string Description => "PROPOSE assigning a lead to another active staff user (e.g. based on suggest_staff or workload). Applied only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"leadId":{"type":"integer"},"ownerUserId":{"type":"integer"},
    """ + ReasonProp + """
     },"required":["leadId","ownerUserId","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing, AgentTypes.Management };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var lead = await _leads.GetAsync(a.RequiredLong("leadId"), ct);
        var owner = a.RequiredLong("ownerUserId");
        if (lead.Status == LeadStatuses.Converted) throw new ToolArgumentException("A converted lead cannot be reassigned.");
        if (lead.OwnerUserId == owner) throw new ToolArgumentException("The lead is already owned by this user.");
        await using var c = await _db.OpenAsync(ct);
        var name = await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT FullName FROM sec.Users WHERE Id=@owner AND IsActive=1 AND IsDeleted=0 AND UserType='STAFF'", new { owner }, cancellationToken: ct))
            ?? throw new ToolArgumentException($"User {owner} is not an active staff user.");
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.AssignOwner, "LEAD", lead.Id, lead.Code, $"Giao lead {lead.Code} cho {name}",
            a.RequiredString("reason", 1000), new AssignOwnerPayload(lead.Id, lead.OwnerUserId, owner, name)), ctx, ct);
    }
}

public sealed class ProposeActivityTool : ProposalToolBase
{
    public ProposeActivityTool(AgentActionService actions) : base(actions) { }
    public override string Name => "propose_follow_up_activity";
    public override string Description =>
        "PROPOSE logging an activity (note, call summary, follow-up plan) on a LEAD, CUSTOMER, CONTACT, OPPORTUNITY or QUOTATION. Written only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "entityType":{"type":"string","enum":["LEAD","CUSTOMER","CONTACT","OPPORTUNITY","QUOTATION"]},"entityId":{"type":"integer"},
      "activityType":{"type":"string","enum":["CALL","EMAIL","MEETING","DEMO","CONSULT","DOCUMENT","QUOTE","FOLLOWUP","NOTE","SMS","ZALO"]},
      "subject":{"type":"string"},"content":{"type":"string"},"outcome":{"type":"string"},"activityAt":{"type":"string"},
    """ + ReasonProp + """
     },"required":["entityType","entityId","activityType","subject","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => AllAgents;

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var type = a.RequiredCode("entityType", new[] { "LEAD", "CUSTOMER", "CONTACT", "OPPORTUNITY", "QUOTATION" });
        var id = a.RequiredLong("entityId");
        var activityType = a.RequiredCode("activityType", CrmCodes.ActivityTypes.Where(t => t != "SYSTEM").ToArray());
        var subject = a.RequiredString("subject", 300);
        var (code, _) = await Actions.EnsureVisibleAsync(type, id, ct);
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.CreateActivity, type, id, code, $"Ghi nhận {activityType}: {subject}", a.RequiredString("reason", 1000),
            new CreateActivityPayload(type, id, activityType, subject, a.String("content", 4000), a.String("outcome", 1000), a.Date("activityAt"))), ctx, ct);
    }
}

public sealed class ProposeMessageTool : ProposalToolBase
{
    private readonly IDbConnectionFactory _db;
    public ProposeMessageTool(AgentActionService actions, IDbConnectionFactory db) : base(actions) => _db = db;
    public override string Name => "propose_send_message";
    public override string Description =>
        "Draft an EMAIL or ZALO message to a LEAD or CONTACT from an active template (see list_message_templates) and the template variables. " +
        "Returns a rendered preview. NOTHING is sent: a user must confirm, then consent, unsubscribe and frequency rules are applied when sending. " +
        "Recipient name, company and marketing consent are always taken from the CRM record.";
    protected override string SchemaJson => """
    {"type":"object","properties":{
      "channel":{"type":"string","enum":["EMAIL","ZALO"]},"templateCode":{"type":"string"},"language":{"type":"string","enum":["vi","en"]},
      "recipientEntityType":{"type":"string","enum":["LEAD","CONTACT"]},"recipientEntityId":{"type":"integer"},
      "variables":{"type":"object","additionalProperties":{"type":"string"},"description":"Values for the template placeholders"},
    """ + ReasonProp + """
     },"required":["channel","templateCode","recipientEntityType","recipientEntityId","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales, AgentTypes.Marketing, AgentTypes.Support };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var channel = a.RequiredCode("channel", new[] { Channels.Email, Channels.Zalo });
        var code = a.RequiredString("templateCode", 100);
        var lang = a.String("language", 5) ?? "vi";
        var type = a.RequiredCode("recipientEntityType", new[] { "LEAD", "CONTACT" });
        var id = a.RequiredLong("recipientEntityId");
        var vars = a.StringMap("variables");
        await using var c = await _db.OpenAsync(ct);
        var template = await c.QuerySingleOrDefaultAsync<MessageTemplateRow>(new CommandDefinition(@"
SELECT Id, Code, Channel, Purpose, Language, Name, Subject, Body, ProviderTemplateId, IsActive FROM mkt.MessageTemplates
WHERE Code=@code AND Channel=@channel AND Language=@lang AND IsActive=1 AND IsDeleted=0", new { code, channel, lang }, cancellationToken: ct))
            ?? throw new ToolArgumentException($"No active {channel} template '{code}' ({lang}). Use list_message_templates.");
        if (channel == Channels.Zalo && (template.Purpose != MessagePurposes.Transactional || string.IsNullOrWhiteSpace(template.ProviderTemplateId)))
            throw new ToolArgumentException("Zalo messages need a TRANSACTIONAL template with an approved provider template id.");
        var r = await Actions.ResolveRecipientAsync(type, id, channel, ct);
        if (template.Purpose == MessagePurposes.Marketing && !r.MarketingConsent)
            throw new ToolArgumentException($"The {type.ToLowerInvariant()} has not given marketing consent; a MARKETING template cannot be used.");
        var ctxVars = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in vars) ctxVars[kv.Key] = kv.Value;
        ctxVars["fullName"] = r.FullName; ctxVars["companyName"] = r.CompanyName; ctxVars["customerName"] = r.CompanyName; ctxVars["marketingConsent"] = r.MarketingConsent;
        if (r.Code is not null) ctxVars["leadCode"] = r.Code;
        RenderedMessage preview;
        try { preview = MessageRenderer.Render(template, ctxVars); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException) { throw new ToolArgumentException("Template render failed: " + ex.Message); }
        var payload = new SendMessagePayload(channel, code, lang, template.Purpose, type, id, r.Address, vars, preview.Subject,
            preview.Body.Length > 20_000 ? preview.Body[..20_000] : preview.Body);
        var result = await ProposeAsync(new ProposalDraft(AgentActionTypes.SendMessage, type, id, r.Code, $"Gửi {channel} '{template.Name}' tới {r.FullName ?? r.Address}",
            a.RequiredString("reason", 1000), payload), ctx, ct);
        return result with { Data = new { proposal = result.Data, preview = new { preview.Subject, body = payload.PreviewBody, recipient = r.Address } } };
    }
}

public sealed class ProposeQuotationNotesTool : ProposalToolBase
{
    private readonly IQuotationService _quotations;
    public ProposeQuotationNotesTool(AgentActionService actions, IQuotationService quotations) : base(actions) => _quotations = quotations;
    public override string Name => "propose_quotation_notes";
    public override string Description =>
        "PROPOSE new notes text for a DRAFT or REJECTED quotation (no price, quantity, discount or item change is possible). Applied only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"quotationId":{"type":"integer"},"notes":{"type":"string"},
    """ + ReasonProp + """
     },"required":["quotationId","notes","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Sales };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var q = await _quotations.GetAsync(a.RequiredLong("quotationId"), ct);
        if (q.Status is not ("DRAFT" or "REJECTED"))
            throw new ToolArgumentException($"Quotation {q.Code} is {q.Status}; only DRAFT or REJECTED quotations can be edited.");
        var notes = a.RequiredString("notes", 4000);
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.QuotationNotes, "QUOTATION", q.Id, q.Code, $"Cập nhật ghi chú báo giá {q.Code}",
            a.RequiredString("reason", 1000), new QuotationNotesPayload(q.Id, q.Notes, notes, q.RowVersion!)), ctx, ct);
    }
}

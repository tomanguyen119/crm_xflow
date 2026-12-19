using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Projects;
using XFlow.Crm.Core.Support;
using XFlow.Crm.Infrastructure.Projects;
using XFlow.Crm.Infrastructure.Support;

namespace XFlow.Crm.Infrastructure.Ai.Tools;

/// <summary>
/// propose_ticket_classification: a new type / priority / impact for a ticket (e.g. a "support" request that is really a defect, or an
/// under-prioritised outage). Applied through SupportService (tickets.manage, SLA recalculated) only after a human confirms.
/// </summary>
public sealed class ProposeTicketClassificationTool : ProposalToolBase
{
    private readonly SupportService _support;
    public ProposeTicketClassificationTool(AgentActionService actions, SupportService support) : base(actions) => _support = support;
    public override string Name => "propose_ticket_classification";
    public override string Description =>
        "PROPOSE re-classifying a support TICKET: ticketType (" + string.Join(", ", TicketTypeCodes.All) + "), priority and impact (" +
        string.Join(", ", TicketLevels.All) + "). Omitted fields keep their current value. Justify it from the ticket content, its SLA data and similar " +
        "tickets. The SLA deadlines are recalculated when applied. Applied only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"ticketId":{"type":"integer"},"ticketType":{"type":"string"},"priority":{"type":"string"},"impact":{"type":"string"},
    """ + ReasonProp + """
     },"required":["ticketId","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Support };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var id = a.RequiredLong("ticketId");
        dynamic r = await _support.GetAsync(id, ct);
        var t = (IDictionary<string, object?>)r.ticket;
        var code = t["Code"]?.ToString();
        if (Equals(t["Status"], TicketStatuses.Closed)) throw new ToolArgumentException($"Ticket {code} is CLOSED; it cannot be re-classified.");
        string fromType = t["TicketType"]!.ToString()!, fromPriority = t["Priority"]!.ToString()!, fromImpact = t["Impact"]!.ToString()!;
        var type = a.Code("ticketType", TicketTypeCodes.All) ?? fromType;
        var priority = a.Code("priority", TicketLevels.All) ?? fromPriority;
        var impact = a.Code("impact", TicketLevels.All) ?? fromImpact;
        if (type == fromType && priority == fromPriority && impact == fromImpact)
            throw new ToolArgumentException($"Ticket {code} already has this classification ({fromType} / {fromPriority} / {fromImpact}).");
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.TicketClassify, "TICKET", id, code,
            $"Phân loại lại ticket {code}: {type} / {priority} / {impact}", a.RequiredString("reason", 1000),
            new TicketClassifyPayload(id, code, fromType, fromPriority, fromImpact, type, priority, impact)), ctx, ct);
    }
}

/// <summary>
/// propose_meeting_minutes: minutes drafted for a SCHEDULED or DONE project meeting from its agenda and the discussion the user gives
/// (never invented). Written through ProjectMeetingService (project manager or projects.manage) only after a human confirms.
/// </summary>
public sealed class ProposeMeetingMinutesTool : ProposalToolBase
{
    private const int MaxMinutes = 50_000;
    private readonly ProjectMeetingService _meetings;
    public ProposeMeetingMinutesTool(AgentActionService actions, ProjectMeetingService meetings) : base(actions) => _meetings = meetings;
    public override string Name => "propose_meeting_minutes";
    public override string Description =>
        "PROPOSE the minutes text of a project meeting (SCHEDULED or DONE; read it first with project_meetings). Write them only from the meeting's " +
        "agenda, its existing minutes and the discussion notes the user provided: attendees, decisions, action items with owners and due dates. " +
        "Do not invent decisions. Replaces the meeting's minutes text (status unchanged) only after confirmation.";
    protected override string SchemaJson => """
    {"type":"object","properties":{"projectId":{"type":"integer"},"meetingId":{"type":"integer"},"minutes":{"type":"string"},
    """ + ReasonProp + """
     },"required":["projectId","meetingId","minutes","reason"],"additionalProperties":false}
    """;
    public override IReadOnlyCollection<string> Agents => new[] { AgentTypes.Project };
    public override IReadOnlyCollection<string> RequiredPermissions => new[] { AiPermissions.Use, ProjectPermissions.View };

    public override async Task<AgentToolResult> ExecuteAsync(ToolArgs a, AgentToolContext ctx, CancellationToken ct)
    {
        var projectId = a.RequiredLong("projectId");
        var m = await _meetings.GetAsync(projectId, a.RequiredLong("meetingId"), ct);
        if (m.Status is not (ProjectMeetingStatuses.Scheduled or ProjectMeetingStatuses.Done))
            throw new ToolArgumentException($"Meeting '{m.Title}' is {m.Status}; minutes can only be written for SCHEDULED or DONE meetings.");
        var minutes = a.RequiredString("minutes", MaxMinutes);
        return await ProposeAsync(new ProposalDraft(AgentActionTypes.MeetingMinutes, "PROJECT", projectId, null, $"Biên bản họp: {m.Title}",
            a.RequiredString("reason", 1000), new MeetingMinutesPayload(projectId, null, m.Id, m.Title, m.Status, m.Minutes, minutes)), ctx, ct);
    }
}

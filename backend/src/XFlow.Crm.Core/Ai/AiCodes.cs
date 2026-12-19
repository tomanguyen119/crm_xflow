namespace XFlow.Crm.Core.Ai;

public static class AiPermissions
{
    public const string Use = "ai.use", ActionsConfirm = "ai.actions.confirm", SettingsManage = "ai.settings.manage";
    public const string AgentSales = "ai.agents.sales", AgentMarketing = "ai.agents.marketing", AgentProject = "ai.agents.project",
        AgentSupport = "ai.agents.support", AgentManagement = "ai.agents.management";
}

public static class AgentTypes
{
    public const string Sales = "SALES", Marketing = "MARKETING", Project = "PROJECT", Support = "SUPPORT", Management = "MANAGEMENT";
    public static readonly string[] All = { Sales, Marketing, Project, Support, Management };

    public static bool IsValid(string? t) => t is not null && All.Contains(t);

    /// <summary>The permission that unlocks an agent (in addition to ai.use).</summary>
    public static string Permission(string agentType) => agentType switch
    {
        Sales => AiPermissions.AgentSales,
        Marketing => AiPermissions.AgentMarketing,
        Project => AiPermissions.AgentProject,
        Support => AiPermissions.AgentSupport,
        Management => AiPermissions.AgentManagement,
        _ => throw new ArgumentOutOfRangeException(nameof(agentType), agentType, "Unknown agent type")
    };
}

public static class AgentActionTypes
{
    public const string CreateTask = "CREATE_TASK", SendMessage = "SEND_MESSAGE", UpdateLeadStatus = "UPDATE_LEAD_STATUS",
        AssignOwner = "ASSIGN_OWNER", CreateActivity = "CREATE_ACTIVITY", QuotationNotes = "QUOTATION_NOTES";
    /// <summary>Drafts added by migration 1070: a DRAFT quotation priced from the active price list, a DRAFT campaign, an inactive
    /// message template, a reply on a support ticket and a ticket assignment. Each is executed only after a human confirms.</summary>
    public const string QuotationDraft = "QUOTATION_DRAFT", CampaignDraft = "CAMPAIGN_DRAFT", TemplateDraft = "TEMPLATE_DRAFT",
        TicketReply = "TICKET_REPLY", TicketAssign = "TICKET_ASSIGN";
    /// <summary>Added by migration 1110: a DRAFT AI Lead Discovery campaign (created, not started, after confirmation).</summary>
    public const string DiscoveryCampaignDraft = "DISCOVERY_CAMPAIGN_DRAFT";
    /// <summary>Migration 1133: a ticket's type / priority / impact (Support agent) and meeting minutes drafted for a project meeting (Project agent).</summary>
    public const string TicketClassify = "TICKET_CLASSIFY", MeetingMinutes = "MEETING_MINUTES";
    public static readonly string[] All = { CreateTask, SendMessage, UpdateLeadStatus, AssignOwner, CreateActivity, QuotationNotes,
        QuotationDraft, CampaignDraft, TemplateDraft, TicketReply, TicketAssign, DiscoveryCampaignDraft, TicketClassify, MeetingMinutes };
}

public static class AgentActionStatuses
{
    public const string Proposed = "PROPOSED", Confirmed = "CONFIRMED", Executed = "EXECUTED", Failed = "FAILED", Rejected = "REJECTED";
}

public static class AgentOutcomes
{
    public const string Completed = "COMPLETED", Refused = "REFUSED", MaxIterations = "MAX_ITERATIONS", BudgetExceeded = "BUDGET_EXCEEDED",
        MaxTokens = "MAX_TOKENS", Error = "ERROR", Withheld = "WITHHELD", Cancelled = "CANCELLED";
}

/// <summary>Messages API stop reasons the agent loop handles.</summary>
public static class StopReasons
{
    public const string EndTurn = "end_turn", ToolUse = "tool_use", MaxTokens = "max_tokens", StopSequence = "stop_sequence",
        Refusal = "refusal", PauseTurn = "pause_turn";
}

public static class AiEvents
{
    /// <summary>Published when a human confirms a proposed action whose side effect (sending a message) runs in the outbox worker.</summary>
    public const string ActionConfirmed = "ai.action_confirmed";
    public const string EntityType = "AI_ACTION";
}

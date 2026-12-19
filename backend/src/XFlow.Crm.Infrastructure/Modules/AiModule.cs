using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XFlow.Crm.Core.Ai;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Infrastructure.Ai.Tools;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Projects;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>AI Agent Center: tool-using agents over live CRM data, human-confirmed actions, daily management digest.</summary>
public static class AiModule
{
    public static IServiceCollection AddAiModule(this IServiceCollection services, IConfiguration configuration)
    {
        var opt = configuration.GetSection("Ai:Agents").Get<AiAgentOptions>() ?? new AiAgentOptions();
        services.AddSingleton(opt);

        services.TryAddScoped<IAiChatClient, AnthropicChatClient>();
        services.AddHttpClient(AnthropicChatClient.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(10))
            .ConfigurePrimaryHttpMessageHandler(sp => PublicNetworkGuard.CreateHandler(sp, NetworkPurposes.Ai)); // baseUrl is configurable: SSRF guard

        services.AddScoped<AgentPolicyStore>();
        services.AddScoped<AiUsageLedger>();
        services.AddScoped<AgentActionService>();
        services.AddScoped<AgentConversationService>();
        services.AddScoped<ManagementDigestService>();
        services.AddScoped<KnowledgeSourceService>();
        services.AddScoped<IDomainEventHandler, AgentActionMessageHandler>();

        // tools (each runs as the calling user through the module services)
        services.AddScoped<IAgentTool, SearchLeadsTool>();
        services.AddScoped<IAgentTool, GetLeadTool>();
        services.AddScoped<IAgentTool, StaleOpportunitiesTool>();
        services.AddScoped<IAgentTool, GetOpportunityTool>();
        services.AddScoped<IAgentTool, QuotationStatusTool>();
        services.AddScoped<IAgentTool, GetCustomerTool>();
        services.AddScoped<IAgentTool, ListTasksTool>();
        services.AddScoped<IAgentTool, NextActionContextTool>();
        services.AddScoped<IAgentTool, LeadSourceStatsTool>();
        services.AddScoped<IAgentTool, MessageDeliveryStatsTool>();
        services.AddScoped<IAgentTool, LeadSegmentStatsTool>();
        services.AddScoped<IAgentTool, ListMessageTemplatesTool>();
        services.AddScoped<IAgentTool, ExecutiveKpisTool>();
        services.AddScoped<IAgentTool, SalesPerformanceTool>();
        services.AddScoped<IAgentTool, RunReportTool>();
        services.AddScoped<IAgentTool, ListProjectsTool>();
        services.AddScoped<IAgentTool, ProjectHealthTool>();
        services.AddScoped<IAgentTool>(sp => ProjectScheduleTool.Delayed(sp.GetRequiredService<ProjectService>()));
        services.AddScoped<IAgentTool>(sp => ProjectScheduleTool.Critical(sp.GetRequiredService<ProjectService>()));
        services.AddScoped<IAgentTool, SuggestStaffTool>();
        services.AddScoped<IAgentTool, TicketsAtSlaRiskTool>();
        services.AddScoped<IAgentTool, GetTicketTool>();
        services.AddScoped<IAgentTool, SimilarResolvedTicketsTool>();
        services.AddScoped<IAgentTool, SearchKbTool>();
        services.AddScoped<IAgentTool, ProposeCreateTaskTool>();
        services.AddScoped<IAgentTool, ProposeLeadStatusTool>();
        services.AddScoped<IAgentTool, ProposeAssignOwnerTool>();
        services.AddScoped<IAgentTool, ProposeActivityTool>();
        services.AddScoped<IAgentTool, ProposeMessageTool>();
        services.AddScoped<IAgentTool, ProposeQuotationNotesTool>();
        // tool gaps of the spec's agent capabilities (forecast, risk, renewal, marketing, support) and draft proposals
        services.AddScoped<IAgentTool, OpportunityWinForecastTool>();
        services.AddScoped<IAgentTool, PipelineForecastTool>();
        services.AddScoped<IAgentTool, RenewalPipelineTool>();
        services.AddScoped<IAgentTool, CustomersAtRiskTool>();
        services.AddScoped<IAgentTool, ProductRecommendationsTool>();
        services.AddScoped<IAgentTool, CampaignPerformanceTool>();
        services.AddScoped<IAgentTool, MarketingSegmentsTool>();
        services.AddScoped<IAgentTool, ProjectRiskTool>();
        services.AddScoped<IAgentTool, ProjectMeetingsTool>();
        services.AddScoped<IAgentTool, RecurringIssuesTool>();
        services.AddScoped<IAgentTool, SuggestTicketAssigneeTool>();
        services.AddScoped<IAgentTool, ProposeTicketReplyTool>();
        services.AddScoped<IAgentTool, ProposeAssignTicketTool>();
        services.AddScoped<IAgentTool, ProposeQuotationDraftTool>();
        services.AddScoped<IAgentTool, ProposeCampaignDraftTool>();
        services.AddScoped<IAgentTool, ProposeTemplateDraftTool>();
        services.AddScoped<IAgentTool, ProposeTicketClassificationTool>();
        services.AddScoped<IAgentTool, ProposeMeetingMinutesTool>();
        services.AddScoped<AgentToolRegistry>();

        services.AddActorOverride();
        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<ManagementDigestWorker>();
        return services;
    }
}

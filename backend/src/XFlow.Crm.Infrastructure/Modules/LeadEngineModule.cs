using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Ai.Tools;
using XFlow.Crm.Infrastructure.Crm;
using XFlow.Crm.Infrastructure.Discovery;
using XFlow.Crm.Infrastructure.Discovery.Connectors;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>
/// DI registration of the lead engine additions (migration 1110): company check of inbound leads, engagement re-scoring, AI web research
/// of discovery results, licensed JSON feed connectors and the discovery agent tools.
/// </summary>
public static class LeadEngineModule
{
    public static IServiceCollection AddLeadEngineModule(this IServiceCollection services, IConfiguration configuration)
    {
        // inbound lead steps 3-4 (business register + company website) and engagement re-scoring, both after commit (outbox)
        services.AddScoped<LeadEngagementRescoreHandler>();
        services.AddScoped<IDomainEventHandler>(sp => sp.GetRequiredService<LeadEngagementRescoreHandler>());
        services.AddScoped<LeadCompanyCheckService>();
        services.AddScoped<IDomainEventHandler, LeadCompanyCheckHandler>();

        // optional AI research of analysed websites (IAiTextGenerator + AI usage ledger / budget)
        services.AddScoped<DiscoveryAiResearcher>();

        // licensed JSON feeds (recruitment, association, forum, partner): same connector, one discovery.Sources row each
        foreach (var code in DiscoverySourceCodes.Feeds)
            services.AddSingleton<IDiscoveryConnector>(sp => new JsonFeedConnector(code, sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<JsonFeedConnector>>()));
        // feed URLs may carry a key as query parameter: no request URL logging for this client; like the website analyser, the feed
        // client only connects to public addresses (an admin-configured URL must not reach internal services)
        services.AddHttpClient(JsonFeedConnector.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20)).RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var opt = sp.GetRequiredService<IOptions<DiscoveryOptions>>().Value;
                var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = opt.WebsiteUseProxy, PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
                if (!opt.WebsiteUseProxy) handler.ConnectCallback = DnsNetworkGuard.ConnectPublicOnlyAsync;
                return handler;
            });

        // AI agent tools (Sales / Marketing)
        services.AddScoped<IAgentTool, DiscoveryLookupTool>();
        services.AddScoped<IAgentTool, ProposeDiscoveryCampaignTool>();
        return services;
    }
}

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Discovery;
using XFlow.Crm.Infrastructure.Discovery.Connectors;
using XFlow.Crm.Infrastructure.Reporting;

namespace XFlow.Crm.Infrastructure.Modules;

/// <summary>DI registration for the Reporting module (dashboards, reports) and the AI Lead Discovery engine.
/// Owned by the Reporting module team; other modules must not edit this file.</summary>
public static class ReportingModule
{
    public static IServiceCollection AddReportingModule(this IServiceCollection services, IConfiguration configuration)
    {
        // ---- dashboards & reports
        services.AddScoped<IReportingService, ReportingService>();
        services.AddScoped<IAnalyticsReportService, AnalyticsReportService>();
        services.AddScoped<XFlow.Crm.Infrastructure.Projects.ProjectCostService>();   // project budget vs actual cost (project report)
        services.AddScoped<MenuPagesService>();   // module catalogue, appendix list, webhook overview, payment / automation settings overviews

        // ---- lead discovery
        services.Configure<DiscoveryOptions>(configuration.GetSection("Discovery"));
        services.AddScoped<IDiscoverySourceService, DiscoverySourceService>();
        services.AddScoped<IDiscoveryCampaignService, DiscoveryCampaignService>();
        services.AddScoped<IDiscoveryResultService, DiscoveryResultService>();
        services.AddScoped<DiscoveryImporter>();
        services.AddScoped<IDiscoveryRunner, DiscoveryRunner>();
        services.AddSingleton<IDiscoveryNetworkGuard, DnsNetworkGuard>();
        services.AddScoped<IDiscoverySourceUsage, DiscoverySourceUsage>();          // quotas, rate limits, request log (1010)
        services.AddScoped<IDiscoveryFileImportService, DiscoveryFileImportService>();

        // connectors (add new directory / partner-data connectors here + a discovery.Sources row)
        services.AddSingleton<IDiscoveryConnector, GooglePlacesConnector>();
        services.AddSingleton<IDiscoveryConnector, WebsiteAnalyzerConnector>();
        services.AddSingleton<IDiscoveryConnector, BusinessRegistryConnector>();
        services.AddSingleton<IDiscoveryConnector, SearchEngineConnector>();
        services.AddSingleton<IDiscoveryConnector, FileImportConnector>();

        services.AddHttpClient(GooglePlacesConnector.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(BusinessRegistryConnector.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
        // Google Custom Search takes the key as a query parameter: no request URL logging for this client
        services.AddHttpClient(SearchEngineConnector.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20)).RemoveAllLoggers();
        services.AddHttpClient(WebsiteAnalyzerConnector.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var opt = sp.GetRequiredService<IOptions<DiscoveryOptions>>().Value;
                var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = true,
                    MaxAutomaticRedirections = 3,
                    AutomaticDecompression = DecompressionMethods.All,
                    UseProxy = opt.WebsiteUseProxy,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                };
                if (!opt.WebsiteUseProxy) handler.ConnectCallback = DnsNetworkGuard.ConnectPublicOnlyAsync;
                return handler;
            });

        if (configuration.GetValue("Workers:Enabled", true))
            services.AddHostedService<DiscoveryWorker>();
        return services;
    }
}

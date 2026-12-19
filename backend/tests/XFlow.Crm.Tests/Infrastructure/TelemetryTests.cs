using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using XFlow.Crm.Api.Infrastructure;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Tests.Crm;

namespace XFlow.Crm.Tests.Infrastructure;

/// <summary>API host with the Prometheus scrape endpoint enabled and protected by a scrape token.</summary>
public sealed class TelemetryApiFactory : CrmFactory
{
    public const string Token = "scrape-token-0123456789-abcdefghij";
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Telemetry:Prometheus:Enabled"] = "true",
        ["Telemetry:Prometheus:ScrapeToken"] = Token,
    };
}

public class TelemetryTests : IClassFixture<TelemetryApiFactory>
{
    private readonly TelemetryApiFactory _f;
    public TelemetryTests(TelemetryApiFactory f) => _f = f;

    [Fact]
    public async Task Metrics_endpoint_exposes_http_and_custom_crm_meters_with_scrape_token()
    {
        // real traffic: a lead created through the API publishes outbox events, the dispatcher processes them
        var (_, rep) = await _f.LoginAsAsync("SALES_STAFF");
        await rep.PostJson("/api/v1/leads", new { fullName = "Telemetry Lead", phone = "09" + Random.Shared.Next(10000000, 99999999), companyName = "Telemetry Co" }, 201);
        await using (var scope = ActorScope.Create(_f.Services, ActorScope.Automation))
            (await scope.ServiceProvider.GetRequiredService<IEventDispatcher>().DispatchPendingAsync()).Should().BeGreaterThan(0);

        var scraper = _f.CreateClient();
        scraper.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TelemetryApiFactory.Token);
        var res = await scraper.GetAsync("/metrics");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await res.Content.ReadAsStringAsync();
        text.Should().Contain("crm_outbox_events_total{").And.Contain("result=\"processed\"");
        text.Should().Contain("http_server_request_duration_seconds");
    }

    [Fact]
    public async Task Metrics_endpoint_requires_the_scrape_token()
    {
        (await _f.CreateClient().GetAsync("/metrics")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var wrong = _f.CreateClient();
        wrong.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token-0123456789-abcdefghijk");
        (await wrong.GetAsync("/metrics")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        // a staff JWT is not a scrape token either
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.GetAsync("/metrics")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void Without_configuration_no_meter_provider_is_registered()
    {
        var services = new ServiceCollection();
        services.AddCrmTelemetry(new ConfigurationBuilder().Build());
        services.BuildServiceProvider().GetService<MeterProvider>().Should().BeNull();
    }

    [Fact]
    public void Prometheus_without_port_or_token_is_rejected_at_startup()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Telemetry:Prometheus:Enabled"] = "true" }).Build();
        var act = () => new ServiceCollection().AddCrmTelemetry(cfg);
        act.Should().Throw<InvalidOperationException>().WithMessage("*Port*ScrapeToken*");
    }
}

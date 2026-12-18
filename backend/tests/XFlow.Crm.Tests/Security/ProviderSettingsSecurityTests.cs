using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Ai;
using XFlow.Crm.Infrastructure.Foundation;
using XFlow.Crm.Infrastructure.Integration;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Tests.Automation;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Security;

/// <summary>Provider settings: endpoint changes clear secrets and need settings.manage; outbound clients only reach public hosts.</summary>
public class ProviderSettingsSecurityTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public ProviderSettingsSecurityTests(CrmApiFactory f) => _f = f;

    private static async Task<JsonElement> ProviderAsync(HttpClient c, string channel)
    {
        var list = JsonDocument.Parse(await (await c.GetAsync("/api/v1/messaging/providers")).Content.ReadAsStringAsync()).RootElement;
        return list.EnumerateArray().Single(p => p.GetProperty("channel").GetString() == channel).Clone();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient c, string channel, Dictionary<string, string?> values) =>
        c.PutAsJsonAsync($"/api/v1/messaging/providers/{channel}", values);

    [Fact]
    public async Task Changing_an_endpoint_clears_secrets_unless_they_are_reentered()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await PutAsync(admin, "sms", new() { ["apiKey"] = "K1", ["secretKey"] = "S1", ["brandname"] = "XFLOW" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ProviderAsync(admin, "sms")).GetProperty("configured").GetBoolean().Should().BeTrue();

        // same (default) URL sent again: not an endpoint change, secrets kept
        (await PutAsync(admin, "sms", new() { ["apiUrl"] = "https://rest.esms.vn/MainService.svc/json/SendMultipleMessage_V4_post_json/" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ProviderAsync(admin, "sms")).GetProperty("configured").GetBoolean().Should().BeTrue();

        // new URL, secrets not re-entered: both secrets cleared
        (await PutAsync(admin, "sms", new() { ["apiUrl"] = "https://sms.other-vendor.example/send", ["apiKey"] = ProviderSchemas.Mask }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var sms = await ProviderAsync(admin, "sms");
        sms.GetProperty("configured").GetBoolean().Should().BeFalse();
        sms.GetProperty("settings").GetProperty("apiKey").ValueKind.Should().Be(JsonValueKind.Null);
        sms.GetProperty("settings").GetProperty("secretKey").ValueKind.Should().Be(JsonValueKind.Null);
        await using (var c = await _f.OpenAsync())
            (await c.ExecuteScalarAsync<string>("SELECT TOP 1 NewValues FROM core.AuditLogs WHERE Action='provider.endpoint_changed' ORDER BY Id DESC"))
                .Should().Contain("sms.other-vendor.example").And.Contain("secretKey");

        // new URL together with new secrets: kept
        (await PutAsync(admin, "sms", new() { ["apiUrl"] = "https://sms.third.example/send", ["apiKey"] = "K2", ["secretKey"] = "S2" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ProviderAsync(admin, "sms")).GetProperty("configured").GetBoolean().Should().BeTrue();
        await using var scope = _f.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IProviderSettingsStore>().GetAsync(ProviderSchemas.Sms);
        stored["apiKey"].Should().Be("K2");
        stored["secretKey"].Should().Be("S2");
    }

    [Fact]
    public async Task Smtp_host_or_port_change_clears_the_password()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await PutAsync(admin, "email", new() { ["host"] = "smtp.provider.example", ["port"] = "587", ["username"] = "u", ["password"] = "SMTP-PASS", ["fromEmail"] = "noreply@xflow.vn" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutAsync(admin, "email", new() { ["port"] = "2525" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ProviderAsync(admin, "email")).GetProperty("settings").GetProperty("password").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Messaging_manage_without_settings_manage_cannot_change_endpoints_but_can_edit_the_rest()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await PutAsync(admin, "zalo", new() { ["accessToken"] = "TOKEN-1" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");

        var res = await PutAsync(mm, "zalo", new() { ["apiUrl"] = "https://attacker.example/collect", ["accessToken"] = "NEW" });
        res.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await res.Content.ReadAsStringAsync()).Should().Contain("endpoint_change_forbidden");
        (await PutAsync(mm, "email", new() { ["host"] = "10.0.0.5" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await PutAsync(mm, "zalo", new() { ["oaName"] = "xFlow OA", ["accessToken"] = "TOKEN-2" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutAsync(mm, "zalo", new() { ["apiUrl"] = "https://business.openapi.zalo.me/message/template" })).StatusCode.Should().Be(HttpStatusCode.OK,
            "re-sending the current endpoint is not a change");
        await using var scope = _f.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IProviderSettingsStore>().GetAsync(ProviderSchemas.Zalo);
        stored["accessToken"].Should().Be("TOKEN-2");
        stored["apiUrl"].Should().Be("https://business.openapi.zalo.me/message/template");
    }

    [Theory]
    [InlineData(ZaloZnsProvider.HttpClientName)] [InlineData(EsmsSmsProvider.HttpClientName)] [InlineData(SyncDeliveryService.HttpClientName)]
    [InlineData(WorkflowEngine.WebhookHttpClient)] [InlineData(AnthropicTextGenerator.HttpClientName)] [InlineData(AnthropicChatClient.HttpClientName)]
    public async Task Outbound_provider_clients_refuse_internal_addresses(string clientName)
    {
        var client = _f.Services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        foreach (var url in new[] { "http://127.0.0.1:9/", "http://169.254.169.254/latest/meta-data/", "http://[::ffff:127.0.0.1]:9/", "http://localhost:9/" })
        {
            var act = () => client.GetAsync(url);
            (await act.Should().ThrowAsync<HttpRequestException>(url)).Which.Message.Should().Contain("non-public", url);
        }
    }

    [Fact]
    public async Task Smtp_refuses_private_hosts_unless_allowed_by_configuration()
    {
        using var server = new FakeSmtpServer();
        var admin = (await _f.LoginAsAsync("ADMIN")).Client;
        (await PutAsync(admin, "email", new() { ["host"] = "127.0.0.1", ["port"] = server.Port.ToString(), ["security"] = "NONE", ["username"] = "", ["fromEmail"] = "noreply@xflow.vn" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await using var scope = _f.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IProviderSettingsStore>();
        var mail = new EmailEnvelope("kh@example.com", null, "s", "<p>b</p>", new Dictionary<string, string>());

        var guarded = new SmtpEmailProvider(store, new MessagingOptions(), NullLogger<SmtpEmailProvider>.Instance);
        await guarded.Invoking(p => p.SendAsync(mail)).Should().ThrowAsync<ProviderNotConfiguredException>().WithMessage("*public address*");
        server.Messages.Should().BeEmpty();

        var onPrem = new SmtpEmailProvider(store, new MessagingOptions { AllowPrivateSmtpHosts = true }, NullLogger<SmtpEmailProvider>.Instance);
        (await onPrem.SendAsync(mail)).Provider.Should().Be("SMTP");
    }

    [Fact]
    public async Task Guarded_handler_blocks_before_any_connection()
    {
        using var client = new HttpClient(PublicNetworkGuard.CreateHandler());
        var act = () => client.GetAsync("http://10.255.255.1:81/");
        await act.Should().ThrowAsync<HttpRequestException>().WithMessage("*non-public*");
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Web;
using Dapper;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Automation;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Automation;

public class MessagingAutomationApiFactory : CrmApiFactory
{
    public ProviderStubHandler Http { get; } = new();
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Messaging:PublicBaseUrl"] = "https://crm.test.local" };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            foreach (var name in new[] { ZaloZnsProvider.HttpClientName, EsmsSmsProvider.HttpClientName, SpeedSmsProvider.HttpClientName })
                s.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => Http);
        });
    }

    public AsyncServiceScope Scope() => ActorScope.Create(Services, ActorScope.Automation);
}

/// <summary>
/// Messaging in the shared automation engine: second SMS provider (SpeedSMS) behind the router with delivery reports, Zalo notice workflows
/// (opt-in gated, activation needs a mapped ZNS template), renewal reminders by email + SMS / Zalo, service-notice opt-in.
/// </summary>
[Collection("ZaloSms")]
public class MessagingAutomationTests : IClassFixture<MessagingAutomationApiFactory>
{
    private readonly MessagingAutomationApiFactory _f;
    public MessagingAutomationTests(MessagingAutomationApiFactory f) => _f = f;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private void Responder(Func<string, HttpResponseMessage>? speedSms = null) => _f.Http.Responder = (req, body) =>
    {
        if (req.RequestUri!.Host == "api.speedsms.vn")
            return speedSms?.Invoke(body) ?? ProviderStubHandler.Json(new { status = "success", code = "00", data = new { tranId = 987654, totalSMS = 1, totalPrice = 350, invalidPhone = Array.Empty<string>() } });
        if (req.RequestUri.Host == "rest.esms.vn") return ProviderStubHandler.Json(new { CodeResult = "100", SMSID = "esms-" + Guid.NewGuid().ToString("N")[..8] });
        if (req.RequestUri.AbsolutePath.EndsWith("/message/template"))
            return ProviderStubHandler.Json(new { error = 0, message = "Success", data = new { msg_id = "zmsg-" + Guid.NewGuid().ToString("N")[..8] } });
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    };

    private void Clear() { while (_f.Http.Requests.TryDequeue(out _)) { } }

    private async Task DispatchAsync()
    {
        await using var scope = _f.Scope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
        for (var i = 0; i < 10 && await dispatcher.DispatchPendingAsync() > 0; i++) { }
    }

    private static async Task PutOkAsync(HttpClient c, string url, object body)
    {
        var r = await c.PutAsJsonAsync(url, body);
        r.StatusCode.Should().Be(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    }

    /// <summary>Customer with a primary contact (email + mobile); optionally opted in to service / payment notices.</summary>
    private async Task<(long CustomerId, long ContactId, long ContractId)> CustomerAsync(HttpClient admin, string phone, string? channel, bool service = true, bool payment = false)
    {
        long customerId, contactId, contractId;
        var owner = await _f.CreateUserAsync($"owner-{Guid.NewGuid():N}@x.vn", roles: new[] { "SALES_STAFF" });
        await using (var c = await _f.OpenAsync())
        {
            var email = $"kh-{Guid.NewGuid():N}@kh.vn";
            customerId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId, Status) OUTPUT INSERTED.Id VALUES (N'Công ty Gia Hạn', N'CONG TY GIA HAN', @owner, 'ACTIVE')", new { owner });
            contactId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Contacts (CustomerId, FullName, Email, NormalizedEmail, Phone, NormalizedPhone, IsPrimary)
OUTPUT INSERTED.Id VALUES (@customerId, N'Lê Văn Hạn', @email, @email, @phone, @phone, 1)", new { customerId, email, phone });
            contractId = await TestData.ContractAsync(c, customerId, owner, null);
        }
        if (channel is not null)
            await PutOkAsync(admin, $"/api/v1/contacts/{contactId}/reminder-preferences", new { appointmentReminders = false, paymentReminders = payment, serviceNotices = service, channel });
        return (customerId, contactId, contractId);
    }

    [Fact]
    public async Task SpeedSms_adapter_routes_sends_and_applies_delivery_reports()
    {
        await Gate.WaitAsync();
        try
        {
            Responder();
            var admin = await AdminAsync();
            var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
            (await sales.GetAsync("/api/v1/messaging/sms/providers")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await sales.PutAsJsonAsync("/api/v1/messaging/sms/providers/active", new { provider = "SPEEDSMS" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            var state = await (await admin.GetAsync("/api/v1/messaging/sms/providers")).Content.ReadFromJsonAsync<JsonElement>();
            state.GetProperty("active").GetString().Should().Be("ESMS");
            state.GetProperty("providers").EnumerateArray().Select(p => p.GetProperty("code").GetString()).Should().Equal("ESMS", "SPEEDSMS");
            var notConfigured = await admin.PutAsJsonAsync("/api/v1/messaging/sms/providers/active", new { provider = "SPEEDSMS" });
            notConfigured.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await notConfigured.Content.ReadAsStringAsync()).Should().Contain("sms_provider_not_configured");
            (await admin.PutAsJsonAsync("/api/v1/messaging/sms/providers/active", new { provider = "VIETTEL" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // SpeedSMS card on the generic provider settings screen
            var providers = await (await admin.GetAsync("/api/v1/messaging/providers")).Content.ReadFromJsonAsync<JsonElement>();
            providers.EnumerateArray().Should().Contain(p => p.GetProperty("channel").GetString() == "sms_speedsms");
            await PutOkAsync(admin, "/api/v1/messaging/providers/sms_speedsms", new Dictionary<string, string?> { ["accessToken"] = "speed-token-1", ["sender"] = "XFLOW", ["smsType"] = "3" });
            (await admin.PutAsJsonAsync("/api/v1/messaging/providers/sms_speedsms", new Dictionary<string, string?> { ["smsType"] = "abc" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // provider test sends through SpeedSMS itself and logs channel SMS
            Clear();
            var test = await (await admin.PostAsJsonAsync("/api/v1/messaging/providers/sms_speedsms/test", new { recipient = "0912345001" })).Content.ReadFromJsonAsync<JsonElement>();
            test.GetProperty("status").GetString().Should().Be("SENT", test.ToString());
            test.GetProperty("provider").GetString().Should().Be("SPEEDSMS");
            var req = _f.Http.Requests.Single(r => r.Uri.Host == "api.speedsms.vn");
            req.Headers["Authorization"].Should().Be("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("speed-token-1:x")));
            var sent = JsonDocument.Parse(req.Body).RootElement;
            sent.GetProperty("to")[0].GetString().Should().Be("84912345001");
            sent.GetProperty("sms_type").GetInt32().Should().Be(3);
            sent.GetProperty("sender").GetString().Should().Be("XFLOW");

            // activate SpeedSMS: every SMS (workflows, OTP, reminders) now goes through it
            var active = await admin.PutAsJsonAsync("/api/v1/messaging/sms/providers/active", new { provider = "speedsms" });
            active.StatusCode.Should().Be(HttpStatusCode.OK, await active.Content.ReadAsStringAsync());
            var routing = await active.Content.ReadFromJsonAsync<JsonElement>();
            routing.GetProperty("active").GetString().Should().Be("SPEEDSMS");
            var callback = new Uri(routing.GetProperty("speedSmsCallbackUrl").GetString()!);
            callback.AbsolutePath.Should().Be("/api/public/messaging/speedsms/callback");
            Clear();
            SendResult result;
            await using (var scope = _f.Scope())
                result = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("SMS", "TRANSACTIONAL", "0912345002",
                    ZaloSmsCodes.PaymentTemplate, "vi", new Dictionary<string, object?> { ["contractCode"] = "HD9", ["installmentName"] = "Dot 1", ["amount"] = "1.000", ["dueDate"] = "01/02/2027" }));
            result.Status.Should().Be("SENT", result.Error);
            _f.Http.Requests.Should().ContainSingle(r => r.Uri.Host == "api.speedsms.vn").And.NotContain(r => r.Uri.Host == "rest.esms.vn");
            await using (var c = await _f.OpenAsync())
            {
                var log = await c.QuerySingleAsync<(string Provider, string ProviderMessageId, decimal Cost)>(
                    "SELECT Provider, ProviderMessageId, Cost FROM mkt.MessageDeliveryLogs WHERE Id=@id", new { id = result.DeliveryLogId });
                log.Provider.Should().Be("SPEEDSMS"); log.ProviderMessageId.Should().Be("987654"); log.Cost.Should().Be(350);
                (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='messaging.sms_provider_changed'")).Should().BeGreaterThan(0);
            }

            // delivery report: token required, matched by transaction id + phone, duplicates ignored
            var client = _f.CreateClient();
            var report = new { type = "report", tranId = 987654, phone = "84912345002", status = 0 };
            (await client.PostAsJsonAsync("/api/public/messaging/speedsms/callback?t=forged", report)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            var ok = await client.PostAsJsonAsync(callback.PathAndQuery, report);
            ok.StatusCode.Should().Be(HttpStatusCode.OK);
            (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("APPLIED");
            (await (await client.PostAsJsonAsync(callback.PathAndQuery, report)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("DUPLICATE");
            (await (await client.PostAsJsonAsync(callback.PathAndQuery, new { type = "report", tranId = 1, phone = "84912345002", status = 0 }))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("UNMATCHED");
            await using (var c = await _f.OpenAsync())
                (await c.ExecuteScalarAsync<string>("SELECT Status FROM mkt.MessageDeliveryLogs WHERE Id=@id", new { id = result.DeliveryLogId })).Should().Be("DELIVERED");

            // a provider error is a definitive failure (logged, no exception to the caller)
            Responder(_ => ProviderStubHandler.Json(new { status = "error", code = "007", message = "IP locked" }));
            await using (var scope = _f.Scope())
                result = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("SMS", "TRANSACTIONAL", "0912345003",
                    ZaloSmsCodes.PaymentTemplate, "vi", new Dictionary<string, object?> { ["contractCode"] = "HD9" }));
            result.Status.Should().Be("FAILED");
            result.Error.Should().Contain("SpeedSMS error 007");
            Responder();
        }
        finally
        {
            await using (var c = await _f.OpenAsync()) await c.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='messaging.sms.routing'");
            Gate.Release();
        }
    }

    private async Task<HttpClient> AdminAsync()
    {
        var admin = (await _f.LoginAsAsync("ADMIN")).Client;
        await PutOkAsync(admin, "/api/v1/messaging/providers/sms", new Dictionary<string, string?> { ["apiKey"] = "k", ["secretKey"] = "s", ["brandname"] = "XFLOW", ["dailyLimit"] = "1000" });
        await PutOkAsync(admin, "/api/v1/messaging/providers/zalo", new Dictionary<string, string?> { ["accessToken"] = "zalo-manual-token" });
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='messaging.smsBudget'");
        return admin;
    }

    [Fact]
    public async Task Zalo_notice_workflow_needs_a_mapped_template_and_only_messages_opted_in_contacts()
    {
        await Gate.WaitAsync();
        try
        {
            Responder();
            var admin = await AdminAsync();
            var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
            (await sales.GetAsync("/api/v1/messaging/zalo/notice-workflows")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var list = await (await admin.GetAsync("/api/v1/messaging/zalo/notice-workflows")).Content.ReadFromJsonAsync<JsonElement>();
            var codes = list.EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList();
            codes.Should().Contain(new[] { "ZALO_NOTICE_CONTRACT_SIGNED", "ZALO_NOTICE_PROJECT_MILESTONE", "ZALO_NOTICE_TICKET_CREATED", "ZALO_NOTICE_TICKET_RESOLVED",
                "PAYMENT_CONFIRMED_FLOW", "CUSTOMER_PAYMENT_REMINDER_FLOW", "WARRANTY_RENEWAL_REMINDER", "SERVICE_RENEWAL_REMINDER", "CONTRACT_MAINTENANCE_RENEWAL" });
            var signed = list.EnumerateArray().Single(w => w.GetProperty("code").GetString() == "ZALO_NOTICE_CONTRACT_SIGNED");
            signed.GetProperty("status").GetString().Should().Be("PAUSED");
            signed.GetProperty("ready").GetBoolean().Should().BeFalse();
            var tpl = signed.GetProperty("templates")[0];
            tpl.GetProperty("templateCode").GetString().Should().Be("ZNS_CONTRACT_SIGNED");
            tpl.GetProperty("mapped").GetBoolean().Should().BeFalse();
            tpl.GetProperty("requireMapping").GetBoolean().Should().BeTrue();
            tpl.GetProperty("optInKind").GetString().Should().Be("service");
            list.EnumerateArray().Single(w => w.GetProperty("code").GetString() == "PAYMENT_CONFIRMED_FLOW")
                .GetProperty("templates")[0].GetProperty("requireMapping").GetBoolean().Should().BeFalse();

            // activation is refused until the ZNS template is mapped to an approved template
            var id = signed.GetProperty("workflowId").GetInt64();
            var refused = await admin.PostAsync($"/api/v1/workflows/{id}/activate", null);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("ZNS_CONTRACT_SIGNED").And.Contain("not mapped");
            await using (var c = await _f.OpenAsync())
            {
                await c.ExecuteAsync(@"INSERT INTO mkt.ZnsTemplates (ZaloTemplateId, Name, Status, ParamsJson, SyncedAt) VALUES ('300777', N'HĐ đã ký', 'PENDING_REVIEW',
    '[{""name"":""customer_name"",""require"":true,""type"":""STRING"",""maxLength"":100},{""name"":""contract_code"",""require"":true,""type"":""STRING"",""maxLength"":30},{""name"":""contract_title"",""require"":false,""type"":""STRING"",""maxLength"":100}]', SYSUTCDATETIME());
UPDATE mkt.MessageTemplates SET ProviderTemplateId='300777' WHERE Code='ZNS_CONTRACT_SIGNED' AND Channel='ZALO'");
                (await admin.PostAsync($"/api/v1/workflows/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "the ZNS template is not approved yet");
                await c.ExecuteAsync("UPDATE mkt.ZnsTemplates SET Status='ENABLE' WHERE ZaloTemplateId='300777'");
                await TestData.OnlyActiveAsync(c, "ZALO_NOTICE_CONTRACT_SIGNED");
                await c.ExecuteAsync("UPDATE wf.Workflows SET Status='PAUSED' WHERE Code='ZALO_NOTICE_CONTRACT_SIGNED'");
            }
            var activated = await admin.PostAsync($"/api/v1/workflows/{id}/activate", null);
            activated.StatusCode.Should().Be(HttpStatusCode.OK, await activated.Content.ReadAsStringAsync());
            var after = await (await admin.GetAsync("/api/v1/messaging/zalo/notice-workflows")).Content.ReadFromJsonAsync<JsonElement>();
            after.EnumerateArray().Single(w => w.GetProperty("code").GetString() == "ZALO_NOTICE_CONTRACT_SIGNED").GetProperty("ready").GetBoolean().Should().BeTrue();

            // contract signed: ZNS to the opted-in contact (Zalo channel); a customer without opt-in / with SMS-only gets nothing
            var optedIn = await CustomerAsync(admin, "0933000111", "ZALO");
            var smsOnly = await CustomerAsync(admin, "0933000222", "SMS");
            var none = await CustomerAsync(admin, "0933000333", null);
            Clear();
            await using (var c = await _f.OpenAsync())
                foreach (var k in new[] { optedIn.ContractId, smsOnly.ContractId, none.ContractId })
                    await TestData.EventAsync(c, "contract.signed", "CONTRACT", k, "{}");
            await DispatchAsync();
            var zns = _f.Http.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/message/template")).Select(r => JsonDocument.Parse(r.Body).RootElement).ToList();
            zns.Should().ContainSingle();
            zns[0].GetProperty("phone").GetString().Should().Be("84933000111");
            zns[0].GetProperty("template_id").GetString().Should().Be("300777");
            zns[0].GetProperty("template_data").GetProperty("customer_name").GetString().Should().Be("Công ty Gia Hạn");
            _f.Http.Requests.Should().NotContain(r => r.Uri.Host == "rest.esms.vn");
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Renewal_workflows_send_email_and_sms_or_zalo_to_opted_in_contacts()
    {
        await Gate.WaitAsync();
        try
        {
            Responder();
            var admin = await AdminAsync();
            await using (var c = await _f.OpenAsync())
            {
                await TestData.OnlyActiveAsync(c, "SERVICE_RENEWAL_REMINDER", "WARRANTY_RENEWAL_REMINDER", "CONTRACT_MAINTENANCE_RENEWAL");
                await c.ExecuteAsync("UPDATE mkt.MessageTemplates SET ProviderTemplateId=NULL WHERE Code='RENEWAL_REMINDER' AND Channel='ZALO'");
            }
            var sms = await CustomerAsync(admin, "0944000111", "SMS");
            var zaloThenSms = await CustomerAsync(admin, "0944000222", "ZALO_THEN_SMS");
            var none = await CustomerAsync(admin, "0944000333", null);
            var paymentOnly = await CustomerAsync(admin, "0944000444", "SMS", service: false, payment: true);
            Clear();
            await using (var c = await _f.OpenAsync())
            {
                foreach (var k in new[] { sms.ContractId, zaloThenSms.ContractId, none.ContractId, paymentOnly.ContractId })
                    await TestData.EventAsync(c, "contract.service_expiring", "CONTRACT", k,
                        """{"daysRemaining":30,"bucket":30,"endDate":"2027-01-31","kind":"HOSTING","termId":1,"termType":"HOSTING","termName":"Hosting"}""");
                await TestData.EventAsync(c, "contract.warranty_expiring", "CONTRACT", sms.ContractId,
                    """{"daysRemaining":-7,"bucket":-7,"endDate":"2026-12-12","kind":"WARRANTY","termId":2,"termType":"WARRANTY","termName":"Bảo hành"}""");
            }
            await DispatchAsync();

            await using (var c = await _f.OpenAsync())
            {
                var logs = (await c.QueryAsync<(string Channel, string Recipient, string TemplateCode, string Status, string? BlockReason, string Body)>(@"
SELECT l.Channel, l.Recipient, l.TemplateCode, l.Status, l.BlockReason, l.Body FROM mkt.MessageDeliveryLogs l
JOIN wf.WorkflowExecutions e ON e.Id = l.WorkflowExecutionId JOIN wf.Workflows w ON w.Id = e.WorkflowId
WHERE w.Code IN ('SERVICE_RENEWAL_REMINDER','WARRANTY_RENEWAL_REMINDER') AND e.EntityId IN @ids",
                    new { ids = new[] { sms.ContractId, zaloThenSms.ContractId, none.ContractId, paymentOnly.ContractId } })).ToList();
                logs.Count(l => l.Channel == "EMAIL" && l.TemplateCode == "SERVICE_EXPIRING").Should().Be(4, "every customer gets the email notice");
                logs.Should().Contain(l => l.Channel == "EMAIL" && l.TemplateCode == "SERVICE_EXPIRED", "warranty already ended");
                var smsLogs = logs.Where(l => l.Channel == "SMS").ToList();
                smsLogs.Select(l => l.Recipient).Should().BeEquivalentTo(new[] { "84944000111", "84944000111", "84944000222" },
                    "SMS only for contacts opted in to service notices (the Zalo-first contact falls back to SMS while ZNS is unmapped)");
                smsLogs.Should().OnlyContain(l => l.Status == "SENT" && l.TemplateCode == "RENEWAL_REMINDER");
                smsLogs.Should().Contain(l => l.Body.Contains("Hosting") && l.Body.Contains("31/01/2027"));
                logs.Should().ContainSingle(l => l.Channel == "ZALO").Which.BlockReason.Should().Be("ZALO_TEMPLATE_REQUIRED");
            }
            _f.Http.Requests.Count(r => r.Uri.Host == "rest.esms.vn").Should().Be(3);
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Service_notice_opt_in_is_saved_validated_and_audited()
    {
        await Gate.WaitAsync();
        try
        {
            var admin = await AdminAsync();
            var (_, contactId, _) = await CustomerAsync(admin, "0955000111", null);
            await PutOkAsync(admin, $"/api/v1/contacts/{contactId}/reminder-preferences", new { appointmentReminders = false, paymentReminders = false, serviceNotices = true, channel = "ZALO" });
            var prefs = await (await admin.GetAsync($"/api/v1/contacts/{contactId}/reminder-preferences")).Content.ReadFromJsonAsync<JsonElement>();
            prefs.GetProperty("serviceNotices").GetBoolean().Should().BeTrue();
            prefs.GetProperty("optInAt").ValueKind.Should().NotBe(JsonValueKind.Null, "a service-notice opt-in is an opt-in");
            long noPhone;
            await using (var c = await _f.OpenAsync())
            {
                noPhone = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Contacts (CustomerId, FullName) OUTPUT INSERTED.Id SELECT CustomerId, N'Không SĐT' FROM crm.Contacts WHERE Id=@contactId", new { contactId });
                (await c.ExecuteScalarAsync<string>("SELECT TOP 1 NewValues FROM core.AuditLogs WHERE Action='contact.reminder_preferences_updated' AND EntityId=@contactId ORDER BY Id DESC", new { contactId }))
                    .Should().Contain("\"serviceNotices\":true");
            }
            var bad = await admin.PutAsJsonAsync($"/api/v1/contacts/{noPhone}/reminder-preferences", new { serviceNotices = true, channel = "SMS" });
            bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await bad.Content.ReadAsStringAsync()).Should().Contain("reminder_phone_missing");

            // the execution context exposes the opt-in for workflow conditions
            await using (var c = await _f.OpenAsync())
            {
                var customerId = await c.ExecuteScalarAsync<long>("SELECT CustomerId FROM crm.Contacts WHERE Id=@contactId", new { contactId });
                var optIn = await EntityContextLoader.LoadOptInAsync(c, customerId, default);
                var service = (Dictionary<string, object?>)optIn["service"]!;
                service["phone"].Should().Be("84955000111");
                service["zalo"].Should().Be(true);
                service["sms"].Should().Be(false);
                optIn["payment"].Should().BeNull();
            }
        }
        finally { Gate.Release(); }
    }
}

public class MessagingAutomationUnitTests
{
    [Theory]
    [InlineData("vi", true)]
    [InlineData("en", true)]
    [InlineData("{{reminderLanguage}}", true)]
    [InlineData("fr", false)]
    [InlineData("{{a b}}", false)]
    public void Message_node_language_is_vi_en_or_a_placeholder(string lang, bool ok) => AutomationCatalog.IsValidLanguage(lang).Should().Be(ok);

    [Fact]
    public void Zalo_node_requireMapping_must_be_boolean()
    {
        var def = WorkflowDefinition.Parse("""
            {"start":"z","nodes":[{"id":"z","type":"send_zalo","config":{"to":"optIn.service.phone","template":"X","requireMapping":"maybe","language":"{{reminderLanguage}}"},"next":"end"},{"id":"end","type":"end"}]}
            """);
        WorkflowConfigValidator.Validate(def).Should().ContainSingle(e => e.Contains("requireMapping"));
    }

    [Fact]
    public void Status_labels_are_customer_facing() =>
        EntityContextLoader.StatusLabel("GO_LIVE").Should().Be("Vận hành chính thức");
}

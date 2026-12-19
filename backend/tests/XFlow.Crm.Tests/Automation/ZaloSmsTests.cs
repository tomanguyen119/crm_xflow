using System.Collections.Concurrent;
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
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Infrastructure.Messaging.ZaloSms;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Automation;

/// <summary>Stub for the Zalo / eSMS HTTP APIs: answers through <see cref="Responder"/> and records every request.</summary>
public sealed class ProviderStubHandler : HttpMessageHandler
{
    public ConcurrentQueue<(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string Body)> Requests { get; } = new();
    public Func<HttpRequestMessage, string, HttpResponseMessage>? Responder { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Enqueue((request.Method, request.RequestUri!, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)), body));
        return Responder?.Invoke(request, body) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    /// <summary>JSON with the property names exactly as written (providers use PascalCase / snake_case).</summary>
    public static HttpResponseMessage Json(object o) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };
}

public class ZaloSmsApiFactory : CrmApiFactory
{
    public ProviderStubHandler Http { get; } = new();
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Messaging:PublicBaseUrl"] = "https://crm.test.local" };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(s =>
        {
            foreach (var name in new[] { ZaloZnsProvider.HttpClientName, EsmsSmsProvider.HttpClientName, ZaloOaService.HttpClientName, ZnsTemplateService.HttpClientName })
                s.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => Http);
        });
    }

    public AsyncServiceScope Scope() => ActorScope.Create(Services, ActorScope.Automation);
}

[Collection("ZaloSms")]
public class ZaloSmsTests : IClassFixture<ZaloSmsApiFactory>
{
    private const string AppSecret = "zalo-app-secret-0001", OaSecret = "oa-secret-key-0001", AppId = "1234567890";
    private readonly ZaloSmsApiFactory _f;
    public ZaloSmsTests(ZaloSmsApiFactory f) => _f = f;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Default stub: Zalo OAuth, ZNS send, template APIs and eSMS answer like the real services.</summary>
    private void DefaultResponder(string accessToken = "AT-1", string refreshToken = "RT-1")
    {
        _f.Http.Responder = (req, body) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/v4/oa/access_token"))
                return ProviderStubHandler.Json(new { access_token = accessToken, refresh_token = refreshToken, expires_in = "90000" });
            if (path.EndsWith("/message/template"))
                return ProviderStubHandler.Json(new { error = 0, message = "Success", data = new { msg_id = "zmsg-" + Guid.NewGuid().ToString("N")[..8] } });
            if (path.EndsWith("/template/all"))
                return ProviderStubHandler.Json(new { error = 0, data = new[] { new { templateId = 200001, templateName = "Nhắc thanh toán", status = "ENABLE" } }, metadata = new { total = 1 } });
            if (path.EndsWith("/template/info/v2"))
                return ProviderStubHandler.Json(new
                {
                    error = 0, data = new
                    {
                        templateId = 200001, templateName = "Nhắc thanh toán", status = "ENABLE", templateQuality = "HIGH", templateTag = "TRANSACTION", price = "300",
                        previewUrl = "https://account.zalo.cloud/znspreview/abc",
                        listParams = new object[]
                        {
                            new { name = "customer_name", require = true, type = "NAME", maxLength = 30, minLength = 0, acceptNull = false },
                            new { name = "contract_code", require = true, type = "ID", maxLength = 20, minLength = 0, acceptNull = false },
                            new { name = "note", require = false, type = "PERSONAL", maxLength = 50, minLength = 0, acceptNull = true },
                        }
                    }
                });
            if (req.RequestUri.Host == "rest.esms.vn") return ProviderStubHandler.Json(new { CodeResult = "100", SMSID = "esms-" + Guid.NewGuid().ToString("N")[..8] });
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
    }

    private async Task<HttpClient> AdminAsync() => (await _f.LoginAsAsync("ADMIN")).Client;

    private async Task ConfigureZaloAsync(HttpClient admin) =>
        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/zalo", new Dictionary<string, string?> { ["appId"] = AppId, ["appSecret"] = AppSecret, ["oaSecretKey"] = OaSecret }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

    private async Task ConfigureSmsAsync(HttpClient admin) =>
        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/sms", new Dictionary<string, string?>
        {
            ["apiKey"] = "esms-key", ["secretKey"] = "esms-secret", ["brandname"] = "XFLOW", ["dailyLimit"] = "1000", ["marketingBrandname"] = "XFLOW_QC",
        })).StatusCode.Should().Be(HttpStatusCode.OK);

    private async Task<string> ConnectAsync(HttpClient admin)
    {
        await ConfigureZaloAsync(admin);
        var start = await (await admin.PostAsJsonAsync("/api/v1/messaging/zalo/connect", new { redirectUri = "https://crm.test.local/messaging/zalo/callback" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var url = new Uri(start.GetProperty("url").GetString()!);
        var q = HttpUtility.ParseQueryString(url.Query);
        var res = await admin.PostAsJsonAsync("/api/v1/messaging/zalo/oauth-callback", new { code = "CODE-1", state = q["state"], oaId = "oa-777" });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return q["state"]!;
    }

    [Fact]
    public async Task Oauth_connect_uses_pkce_stores_encrypted_tokens_and_state_is_single_use()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder("AT-PKCE", "RT-PKCE");
            var admin = await AdminAsync();
            await ConfigureZaloAsync(admin);
            var res = await admin.PostAsJsonAsync("/api/v1/messaging/zalo/connect", new { redirectUri = "https://crm.test.local/messaging/zalo/callback" });
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            var url = new Uri((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!);
            url.AbsolutePath.Should().Be("/v4/oa/permission");
            var q = HttpUtility.ParseQueryString(url.Query);
            q["app_id"].Should().Be(AppId);
            var challenge = q["code_challenge"]!;

            // another manager cannot complete this user's authorisation
            var (_, other) = await _f.LoginAsAsync("MARKETING_MANAGER");
            (await other.PostAsJsonAsync("/api/v1/messaging/zalo/oauth-callback", new { code = "X", state = q["state"] })).StatusCode
                .Should().Be(HttpStatusCode.UnprocessableEntity);
            // the state was consumed by the failed attempt: start again
            res = await admin.PostAsJsonAsync("/api/v1/messaging/zalo/connect", new { redirectUri = "https://crm.test.local/messaging/zalo/callback" });
            q = HttpUtility.ParseQueryString(new Uri((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!).Query);
            challenge = q["code_challenge"]!;
            while (_f.Http.Requests.TryDequeue(out _)) { }

            var done = await admin.PostAsJsonAsync("/api/v1/messaging/zalo/oauth-callback", new { code = "CODE-1", state = q["state"], oaId = "oa-777" });
            done.StatusCode.Should().Be(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
            var status = await done.Content.ReadFromJsonAsync<JsonElement>();
            status.GetProperty("status").GetString().Should().Be("CONNECTED");
            status.GetProperty("oaId").GetString().Should().Be("oa-777");

            var token = _f.Http.Requests.Single(r => r.Uri.AbsolutePath.EndsWith("/access_token"));
            token.Headers["secret_key"].Should().Be(AppSecret);
            var form = HttpUtility.ParseQueryString(token.Body);
            form["grant_type"].Should().Be("authorization_code");
            Pkce.Challenge(form["code_verifier"]!).Should().Be(challenge, "the verifier sent must match the challenge of the authorise URL");

            await using (var c = await _f.OpenAsync())
            {
                var enc = await c.QuerySingleAsync<(string At, string Rt)>("SELECT AccessTokenEnc, RefreshTokenEnc FROM mkt.ZaloOaConnections WHERE Id=1");
                enc.At.Should().NotContain("AT-PKCE"); enc.Rt.Should().NotContain("RT-PKCE");
            }
            (await admin.PostAsJsonAsync("/api/v1/messaging/zalo/oauth-callback", new { code = "CODE-2", state = q["state"] })).StatusCode
                .Should().Be(HttpStatusCode.UnprocessableEntity, "a state is single use");
            (await admin.PostAsJsonAsync("/api/v1/messaging/zalo/connect", new { redirectUri = "ftp://x" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
            (await sales.GetAsync("/api/v1/messaging/zalo/status")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Token_is_refreshed_before_expiry_and_failures_alert_managers_once()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder("AT-OLD", "RT-OLD");
            var admin = await AdminAsync();
            await ConnectAsync(admin);
            await using (var c = await _f.OpenAsync())
                await c.ExecuteAsync("UPDATE mkt.ZaloOaConnections SET AccessTokenExpiresAt = DATEADD(MINUTE, 30, SYSUTCDATETIME()) WHERE Id=1");
            DefaultResponder("AT-NEW", "RT-NEW");
            while (_f.Http.Requests.TryDequeue(out _)) { }
            await using (var scope = _f.Scope())
                (await scope.ServiceProvider.GetRequiredService<ZaloOaService>().RunScheduledRefreshAsync(default)).Should().BeTrue();
            var refresh = HttpUtility.ParseQueryString(_f.Http.Requests.Single(r => r.Uri.AbsolutePath.EndsWith("/access_token")).Body);
            refresh["grant_type"].Should().Be("refresh_token");
            refresh["refresh_token"].Should().Be("RT-OLD");
            await using (var scope = _f.Scope())
                (await scope.ServiceProvider.GetRequiredService<IZaloAccessTokenSource>().GetAccessTokenAsync()).Should().Be("AT-NEW");
            await using (var scope = _f.Scope())
                (await scope.ServiceProvider.GetRequiredService<ZaloOaService>().RunScheduledRefreshAsync(default)).Should().BeNull("not due yet");

            // refresh rejected by Zalo
            await using (var c = await _f.OpenAsync())
                await c.ExecuteAsync("UPDATE mkt.ZaloOaConnections SET AccessTokenExpiresAt = DATEADD(MINUTE, 30, SYSUTCDATETIME()) WHERE Id=1; DELETE FROM core.Notifications WHERE Type='MESSAGING_ALERT'");
            _f.Http.Responder = (_, _) => ProviderStubHandler.Json(new { error = -14014, error_name = "invalid_refresh_token", error_description = "Refresh token is invalid" });
            for (var i = 0; i < 2; i++)
                await using (var scope = _f.Scope())
                    (await scope.ServiceProvider.GetRequiredService<ZaloOaService>().RunScheduledRefreshAsync(default)).Should().BeFalse();
            var status = await (await admin.GetAsync("/api/v1/messaging/zalo/status")).Content.ReadFromJsonAsync<JsonElement>();
            status.GetProperty("status").GetString().Should().Be("REFRESH_FAILED");
            status.GetProperty("lastRefreshError").GetString().Should().Contain("invalid_refresh_token");
            status.GetProperty("consecutiveFailures").GetInt32().Should().Be(2);
            await using (var c = await _f.OpenAsync())
            {
                var alerts = await c.QueryAsync<long>("SELECT UserId FROM core.Notifications WHERE Type='MESSAGING_ALERT'");
                alerts.Should().NotBeEmpty().And.OnlyHaveUniqueItems("managers are alerted once per failure, not on every retry");
            }
            (await admin.PostAsync("/api/v1/messaging/zalo/refresh", null)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Zns_templates_sync_map_and_validate_parameters_at_send()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder("AT-ZNS", "RT-ZNS");
            var admin = await AdminAsync();
            await ConnectAsync(admin);
            var sync = await admin.PostAsync("/api/v1/messaging/zalo/templates/sync", null);
            sync.StatusCode.Should().Be(HttpStatusCode.OK, await sync.Content.ReadAsStringAsync());
            var list = await (await admin.GetAsync("/api/v1/messaging/zalo/templates")).Content.ReadFromJsonAsync<JsonElement>();
            var t = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("zaloTemplateId").GetString() == "200001");
            t.GetProperty("quality").GetString().Should().Be("HIGH");
            t.GetProperty("params").GetArrayLength().Should().Be(3);
            var id = t.GetProperty("id").GetInt64();

            var bad = await admin.PostAsJsonAsync($"/api/v1/messaging/zalo/templates/{id}/mappings", new { code = "ZNS_PAY", @params = new Dictionary<string, string> { ["customer_name"] = "{{contactName}}", ["unknown"] = "x" } });
            bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await bad.Content.ReadAsStringAsync()).Should().Contain("contract_code").And.Contain("unknown");
            var ok = await admin.PostAsJsonAsync($"/api/v1/messaging/zalo/templates/{id}/mappings",
                new { code = "ZNS_PAY", @params = new Dictionary<string, string> { ["customer_name"] = "{{contactName}}", ["contract_code"] = "{{contractCode}}" } });
            ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
            (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("providerTemplateId").GetString().Should().Be("200001");

            while (_f.Http.Requests.TryDequeue(out _)) { }
            await using var scope = _f.Scope();
            var msg = scope.ServiceProvider.GetRequiredService<IMessageService>();
            var missing = await msg.SendAsync(new OutboundMessage("ZALO", "TRANSACTIONAL", "0912000111", "ZNS_PAY", "vi",
                new Dictionary<string, object?> { ["contactName"] = "Anh Bình" }));
            missing.Status.Should().Be("FAILED");
            missing.Error.Should().Contain("contract_code");
            var tooLong = await msg.SendAsync(new OutboundMessage("ZALO", "TRANSACTIONAL", "0912000111", "ZNS_PAY", "vi",
                new Dictionary<string, object?> { ["contactName"] = new string('x', 40), ["contractCode"] = "HD1" }));
            tooLong.Status.Should().Be("FAILED");
            _f.Http.Requests.Should().NotContain(r => r.Uri.AbsolutePath.EndsWith("/message/template"), "invalid data is never sent to Zalo");
            var sent = await msg.SendAsync(new OutboundMessage("ZALO", "TRANSACTIONAL", "0912000111", "ZNS_PAY", "vi",
                new Dictionary<string, object?> { ["contactName"] = "Anh Bình", ["contractCode"] = "HD000123" }));
            sent.Status.Should().Be("SENT", sent.Error);
            var zns = _f.Http.Requests.Single(r => r.Uri.AbsolutePath.EndsWith("/message/template"));
            zns.Headers["access_token"].Should().Be("AT-ZNS");
            zns.Body.Should().Contain("HD000123").And.Contain("84912000111");
        }
        finally { Gate.Release(); }
    }

    private static string Sign(string body, string ts) => "mac=" + ZaloWebhookSignature.Compute(AppId, body, ts, OaSecret);

    private async Task<HttpResponseMessage> WebhookAsync(object payload, bool sign = true)
    {
        var body = JsonSerializer.Serialize(payload);
        var ts = JsonDocument.Parse(body).RootElement.GetProperty("timestamp").GetString()!;
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/public/messaging/zalo/webhook") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-ZEvent-Signature", sign ? Sign(body, ts) : "mac=deadbeef");
        return await _f.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Zalo_webhook_marks_delivery_and_records_replies_on_the_lead()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder();
            var admin = await AdminAsync();
            await ConfigureZaloAsync(admin);
            (await admin.PutAsJsonAsync("/api/v1/messaging/providers/zalo", new Dictionary<string, string?> { ["accessToken"] = "MANUAL-TOKEN" })).EnsureSuccessStatusCode();
            await using var c = await _f.OpenAsync();
            await c.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='ZNS_HELLO')
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Body, ProviderTemplateId) VALUES ('ZNS_HELLO','ZALO','TRANSACTIONAL','vi',N'Chào','{""name"":""{{name}}""}','999001')");
            var leadId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone, Status) OUTPUT INSERTED.Id VALUES (N'Lê Hoa', '0987650001', '0987650001', 'NEW')");
            SendResult sent;
            await using (var scope = _f.Scope())
                sent = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("ZALO", "TRANSACTIONAL", "0987650001", "ZNS_HELLO", "vi",
                    new Dictionary<string, object?> { ["name"] = "Hoa" }, "LEAD", leadId));
            sent.Status.Should().Be("SENT", sent.Error);
            var msgId = await c.ExecuteScalarAsync<string>("SELECT ProviderMessageId FROM mkt.MessageDeliveryLogs WHERE Id=@id", new { id = sent.DeliveryLogId });
            var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();

            var delivered = new { app_id = AppId, event_name = "user_received_message", sender = new { id = "oa-777" }, recipient = new { id = "zuser-1" },
                message = new { msg_id = msgId, tracking_id = $"xflow-{sent.DeliveryLogId}", delivery_time = ts }, timestamp = ts };
            (await WebhookAsync(delivered, sign: false)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await WebhookAsync(delivered)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await c.ExecuteScalarAsync<string>("SELECT Status FROM mkt.MessageDeliveryLogs WHERE Id=@id", new { id = sent.DeliveryLogId })).Should().Be("DELIVERED");
            (await (await WebhookAsync(delivered)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("DUPLICATE");

            var reply = new { app_id = AppId, event_name = "user_send_text", sender = new { id = "zuser-1" }, recipient = new { id = "oa-777" },
                message = new { msg_id = "in-1", text = "Tôi muốn đặt lịch demo" }, timestamp = (long.Parse(ts) + 1000).ToString() };
            var r = await WebhookAsync(reply);
            (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("INBOUND");
            var inbound = await c.QuerySingleAsync<(string EntityType, long EntityId, long ActivityId)>(
                "SELECT EntityType, EntityId, ActivityId FROM mkt.InboundMessages WHERE ProviderMessageId='in-1'");
            inbound.EntityType.Should().Be("LEAD"); inbound.EntityId.Should().Be(leadId);
            (await c.ExecuteScalarAsync<string>("SELECT ActivityType FROM crm.Activities WHERE Id=@id AND EntityType='LEAD' AND EntityId=@leadId",
                new { id = inbound.ActivityId, leadId })).Should().Be("ZALO");
            var evt = await c.QuerySingleAsync<(string EntityType, string Payload)>(
                "SELECT EntityType, PayloadJson FROM wf.DomainEvents WHERE EventType='message.replied' AND EntityId=@leadId", new { leadId });
            evt.EntityType.Should().Be("LEAD");
            evt.Payload.Should().Contain("đặt lịch demo");

            var unknown = new { app_id = AppId, event_name = "user_send_text", sender = new { id = "zuser-unknown" }, message = new { msg_id = "in-2", text = "hello" }, timestamp = ts };
            (await (await WebhookAsync(unknown)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("INBOUND");
            var page = await (await admin.GetAsync("/api/v1/messaging/zalo/inbound?matched=false")).Content.ReadFromJsonAsync<JsonElement>();
            page.GetProperty("items").EnumerateArray().Should().Contain(x => x.GetProperty("text").GetString() == "hello");
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Esms_delivery_report_with_signed_callback_updates_status_and_cost()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder();
            var admin = await AdminAsync();
            await ConfigureSmsAsync(admin);
            while (_f.Http.Requests.TryDequeue(out _)) { }
            SendResult sent;
            await using (var scope = _f.Scope())
                sent = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("SMS", "TRANSACTIONAL", "0912333444",
                    "CUSTOMER_PAYMENT_REMINDER", "vi", new Dictionary<string, object?> { ["contractCode"] = "HD1", ["installmentName"] = "Dot 1", ["amount"] = "1.000", ["dueDate"] = "01/01/2027" }));
            sent.Status.Should().Be("SENT", sent.Error);
            var payload = JsonDocument.Parse(_f.Http.Requests.Single(r => r.Uri.Host == "rest.esms.vn").Body).RootElement;
            payload.GetProperty("Brandname").GetString().Should().Be("XFLOW");
            var callback = new Uri(payload.GetProperty("CallbackUrl").GetString()!);
            callback.AbsolutePath.Should().Be("/api/public/messaging/esms/callback");
            var token = HttpUtility.ParseQueryString(callback.Query)["t"];

            var client = _f.CreateClient();
            var report = new { SMSID = "x", SendStatus = 5, SendSuccess = 1, SendFailed = 0, TotalPrice = 770, RequestId = $"xflow-{sent.DeliveryLogId}" };
            (await client.PostAsJsonAsync("/api/public/messaging/esms/callback?t=forged", report)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await client.PostAsJsonAsync($"/api/public/messaging/esms/callback?t={token}", report)).StatusCode.Should().Be(HttpStatusCode.OK);
            await using var c = await _f.OpenAsync();
            var log = await c.QuerySingleAsync<(string Status, decimal Cost)>("SELECT Status, Cost FROM mkt.MessageDeliveryLogs WHERE Id=@id", new { id = sent.DeliveryLogId });
            log.Status.Should().Be("DELIVERED"); log.Cost.Should().Be(770);
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Sms_budget_blocks_marketing_allows_transactional_and_reports_spend()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder();
            var admin = await AdminAsync();
            await ConfigureSmsAsync(admin);
            await using var c = await _f.OpenAsync();
            await c.ExecuteAsync("UPDATE mkt.MessageDeliveryLogs SET Cost = NULL WHERE Channel='SMS'");
            (await admin.PutAsJsonAsync("/api/v1/messaging/sms/budget", new { monthlyBudget = -1 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await admin.PutAsJsonAsync("/api/v1/messaging/sms/budget", new { monthlyBudget = 1000, costPerSegment = 600, alertPercent = 80 })).EnsureSuccessStatusCode();
            await c.ExecuteAsync(@"IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='SMS_PROMO')
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Body) VALUES ('SMS_PROMO','SMS','MARKETING','vi',N'KM','Uu dai thang nay')");
            await c.ExecuteAsync("INSERT INTO crm.Leads (FullName, Phone, NormalizedPhone, MarketingConsent) VALUES (N'A', '0911000001', '0911000001', 1), (N'B', '0911000002', '0911000002', 1)");
            await using var scope = _f.Scope();
            var msg = scope.ServiceProvider.GetRequiredService<IMessageService>();
            (await msg.SendAsync(new OutboundMessage("SMS", "MARKETING", "0911000001", "SMS_PROMO", "vi", new Dictionary<string, object?>()))).Status.Should().Be("SENT");
            var blocked = await msg.SendAsync(new OutboundMessage("SMS", "MARKETING", "0911000002", "SMS_PROMO", "vi", new Dictionary<string, object?>()));
            blocked.Status.Should().Be("BLOCKED"); blocked.BlockReason.Should().Be("SMS_BUDGET");
            var tx = await msg.SendAsync(new OutboundMessage("SMS", "TRANSACTIONAL", "0911000002", "CUSTOMER_PAYMENT_REMINDER", "vi",
                new Dictionary<string, object?> { ["contractCode"] = "HD2", ["installmentName"] = "Dot 1", ["amount"] = "5", ["dueDate"] = "02/01/2027" }));
            tx.Status.Should().Be("SENT", "transactional messages are never blocked by the budget");
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM core.AuditLogs WHERE Action='sms.over_budget_transactional'")).Should().BeGreaterThan(0);

            var dash = await (await admin.GetAsync("/api/v1/messaging/sms/dashboard")).Content.ReadFromJsonAsync<JsonElement>();
            dash.GetProperty("spent").GetDecimal().Should().Be(1200);
            dash.GetProperty("blockedByBudget").GetInt32().Should().BeGreaterThan(0);
            dash.GetProperty("brandname").GetString().Should().Be("XFLOW");
            (await admin.GetAsync("/api/v1/messaging/sms/dashboard?month=2026-13")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
            (await sales.GetAsync("/api/v1/messaging/sms/dashboard")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await admin.PutAsJsonAsync("/api/v1/messaging/sms/budget", new { alertPercent = 80 })).EnsureSuccessStatusCode();
        }
        finally { Gate.Release(); }
    }

    private async Task DispatchAsync()
    {
        await using var scope = _f.Scope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
        for (var i = 0; i < 10 && await dispatcher.DispatchPendingAsync() > 0; i++) { }
    }

    private async Task<(long CustomerId, long ContactId, HttpClient Portal, long PortalUserId)> PortalCustomerAsync(string? contactPhone = null)
    {
        var email = $"kh-{Guid.NewGuid():N}@kh.vn";
        long customerId, contactId;
        await using (var c = await _f.OpenAsync())
        {
            var owner = await _f.CreateUserAsync($"owner-{Guid.NewGuid():N}@x.vn", roles: new[] { "SALES_STAFF" });
            customerId = await c.ExecuteScalarAsync<long>("INSERT INTO crm.Customers (Name, NormalizedName, OwnerUserId, Status) OUTPUT INSERTED.Id VALUES (N'Công ty Z', N'CONG TY Z', @owner, 'ACTIVE')", new { owner });
            contactId = await c.ExecuteScalarAsync<long>(@"INSERT INTO crm.Contacts (CustomerId, FullName, Email, NormalizedEmail, Phone, NormalizedPhone, IsPrimary)
OUTPUT INSERTED.Id VALUES (@customerId, N'Trần Bình', @email, @email, @contactPhone, @contactPhone, 1)", new { customerId, email, contactPhone });
        }
        var uid = await _f.CreateUserAsync(email, roles: new[] { "CUSTOMER_USER" }, userType: "CUSTOMER", customerId: customerId);
        return (customerId, contactId, await _f.ClientForAsync(uid), uid);
    }

    [Fact]
    public async Task Portal_phone_otp_is_rate_limited_hashed_and_enables_reminder_opt_in()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder();
            var admin = await AdminAsync();
            await ConfigureSmsAsync(admin);
            await using (var c0 = await _f.OpenAsync()) await c0.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='messaging.smsBudget'");
            var (_, contactId, portal, uid) = await PortalCustomerAsync();
            (await portal.PutAsJsonAsync("/api/v1/portal/phone/reminders", new { appointmentReminders = true, paymentReminders = true, channel = "SMS" }))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a verified phone is required first");
            (await portal.PostAsJsonAsync("/api/v1/portal/phone/otp", new { phone = "12345" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            while (_f.Http.Requests.TryDequeue(out _)) { }
            var otp = await portal.PostAsJsonAsync("/api/v1/portal/phone/otp", new { phone = "0905 111 222" });
            otp.StatusCode.Should().Be(HttpStatusCode.OK, await otp.Content.ReadAsStringAsync());
            (await otp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("maskedPhone").GetString().Should().Be("090****222");
            var content = JsonDocument.Parse(_f.Http.Requests.Single(r => r.Uri.Host == "rest.esms.vn").Body).RootElement.GetProperty("Content").GetString()!;
            var code = System.Text.RegularExpressions.Regex.Match(content, @"\d{6}").Value;
            code.Should().HaveLength(6);
            await using (var c = await _f.OpenAsync())
            {
                (await c.ExecuteScalarAsync<string>("SELECT TOP 1 Body FROM mkt.MessageDeliveryLogs WHERE TemplateCode='OTP_VERIFY' ORDER BY Id DESC")).Should().NotContain(code).And.Contain("******");
                (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.OtpChallenges WHERE UserId=@uid", new { uid })).Should().Be(1);
            }
            var again = await portal.PostAsJsonAsync("/api/v1/portal/phone/otp", new { phone = "0905111222" });
            again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await again.Content.ReadAsStringAsync()).Should().Contain("otp_rate_limited");

            var wrong = await portal.PostAsJsonAsync("/api/v1/portal/phone/verify", new { code = code == "000000" ? "111111" : "000000" });
            (await wrong.Content.ReadAsStringAsync()).Should().Contain("otp_invalid");
            (await portal.PostAsJsonAsync("/api/v1/portal/phone/verify", new { code })).StatusCode.Should().Be(HttpStatusCode.OK);
            (await portal.PostAsJsonAsync("/api/v1/portal/phone/verify", new { code })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a code is single use");

            var saved = await portal.PutAsJsonAsync("/api/v1/portal/phone/reminders", new { appointmentReminders = true, paymentReminders = true, channel = "SMS" });
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
            var state = await saved.Content.ReadFromJsonAsync<JsonElement>();
            state.GetProperty("verifiedPhone").GetString().Should().Be("0905111222");
            state.GetProperty("preferences").GetProperty("paymentReminders").GetBoolean().Should().BeTrue();

            // staff see the opt-in; a sales user outside the customer's data scope does not
            var prefs = await (await admin.GetAsync($"/api/v1/contacts/{contactId}/reminder-preferences")).Content.ReadFromJsonAsync<JsonElement>();
            prefs.GetProperty("source").GetString().Should().Be("PORTAL");
            prefs.GetProperty("phone").GetString().Should().Be("84905111222");
            var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
            (await sales.GetAsync($"/api/v1/contacts/{contactId}/reminder-preferences")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await sales.GetAsync("/api/v1/portal/phone")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally { Gate.Release(); }
    }

    [Fact]
    public async Task Customer_reminders_send_once_to_opted_in_contacts()
    {
        await Gate.WaitAsync();
        try
        {
            DefaultResponder();
            var admin = await AdminAsync();
            await ConfigureSmsAsync(admin);
            await using (var c0 = await _f.OpenAsync()) await c0.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='messaging.smsBudget'");
            var (customerId, contactId, _, _) = await PortalCustomerAsync("0977000555");
            var (_, other, _, _) = await PortalCustomerAsync("0977000666"); // customer without opt-in

            (await admin.PutAsJsonAsync($"/api/v1/contacts/{contactId}/reminder-preferences", new { appointmentReminders = true, paymentReminders = true, channel = "BAD" }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await admin.PutAsJsonAsync($"/api/v1/contacts/{contactId}/reminder-preferences", new { appointmentReminders = true, paymentReminders = true, channel = "SMS" }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
            (await admin.PutAsJsonAsync("/api/v1/messaging/customer-reminders", new { enabled = true, appointmentHoursBefore = new[] { 24 }, paymentDueDays = new[] { 3, 0 }, language = "vi" }))
                .EnsureSuccessStatusCode();

            await using (var c = await _f.OpenAsync())
            {
                var today = XFlow.Crm.Core.Common.VietnamTime.Today(DateTime.UtcNow);
                foreach (var cust in new[] { customerId, other })
                {
                    var contract = await TestData.ContractAsync(c, cust, null, null);
                    await TestData.ScheduleAsync(c, contract, 2_500_000m, today.AddDays(2));
                }
                await c.ExecuteAsync(@"INSERT INTO crm.Activities (EntityType, EntityId, CustomerId, ActivityType, Subject, ActivityAt, Status, Location)
VALUES ('CONTACT', @contactId, @customerId, 'APPOINTMENT', N'Tư vấn triển khai', DATEADD(HOUR, 20, SYSUTCDATETIME()), 'PLANNED', N'Văn phòng KH')", new { contactId, customerId });
            }
            while (_f.Http.Requests.TryDequeue(out _)) { }
            var run = await (await admin.PostAsync("/api/v1/messaging/customer-reminders/run", null)).Content.ReadFromJsonAsync<JsonElement>();
            run.GetProperty("appointmentMessages").GetInt32().Should().Be(1);
            run.GetProperty("paymentMessages").GetInt32().Should().Be(1);
            // the scanner only publishes events; the seeded system workflows of the automation engine send the messages
            _f.Http.Requests.Should().NotContain(r => r.Uri.Host == "rest.esms.vn");
            await DispatchAsync();
            var sms = _f.Http.Requests.Where(r => r.Uri.Host == "rest.esms.vn").Select(r => JsonDocument.Parse(r.Body).RootElement).ToList();
            sms.Should().HaveCount(2).And.OnlyContain(p => p.GetProperty("Phone").GetString() == "0977000555");
            sms.Should().Contain(p => p.GetProperty("Content").GetString()!.Contains("2.500.000"));
            sms.Should().Contain(p => p.GetProperty("Content").GetString()!.Contains("Văn phòng KH"));

            var second = await (await admin.PostAsync("/api/v1/messaging/customer-reminders/run", null)).Content.ReadFromJsonAsync<JsonElement>();
            second.GetProperty("appointmentMessages").GetInt32().Should().Be(0);
            second.GetProperty("paymentMessages").GetInt32().Should().Be(0);
            await DispatchAsync();
            _f.Http.Requests.Count(r => r.Uri.Host == "rest.esms.vn").Should().Be(2, "each reminder is sent once");
            await using (var c = await _f.OpenAsync())
                (await c.ExecuteScalarAsync<int>(@"SELECT COUNT(*) FROM mkt.MessageDeliveryLogs l JOIN wf.WorkflowExecutions e ON e.Id = l.WorkflowExecutionId
JOIN wf.Workflows w ON w.Id = e.WorkflowId WHERE w.Code IN ('CUSTOMER_APPOINTMENT_REMINDER_FLOW','CUSTOMER_PAYMENT_REMINDER_FLOW') AND l.Recipient='84977000555'"))
                    .Should().Be(2, "the messages are logged against the workflow executions");
            var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
            (await sales.PostAsync("/api/v1/messaging/customer-reminders/run", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally { Gate.Release(); }
    }
}

public class ZaloSmsUnitTests
{
    [Fact]
    public void Pkce_challenge_is_rfc7636_s256()
    {
        // RFC 7636 appendix B
        Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk").Should().Be("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
        Pkce.CreateVerifier().Should().HaveLength(43);
    }

    [Fact]
    public void Webhook_signature_verifies_mac_prefix_and_rejects_tampering()
    {
        var mac = ZaloWebhookSignature.Compute("app", "{\"a\":1}", "123", "secret");
        ZaloWebhookSignature.Verify("mac=" + mac, "app", "{\"a\":1}", "123", "secret").Should().BeTrue();
        ZaloWebhookSignature.Verify(mac.ToUpperInvariant(), "app", "{\"a\":1}", "123", "secret").Should().BeTrue();
        ZaloWebhookSignature.Verify("mac=" + mac, "app", "{\"a\":2}", "123", "secret").Should().BeFalse();
        ZaloWebhookSignature.Verify(null, "app", "{}", "123", "secret").Should().BeFalse();
    }

    [Theory]
    [InlineData("", 1)] [InlineData("abc", 1)] [InlineData(160, 1)] [InlineData(161, 2)] [InlineData(306, 2)] [InlineData(307, 3)]
    public void Sms_segments_gsm(object text, int expected) =>
        SmsSegments.Count(text is int n ? new string('a', n) : (string)text).Should().Be(expected);

    [Fact]
    public void Sms_segments_unicode() { SmsSegments.Count(new string('ă', 70)).Should().Be(1); SmsSegments.Count(new string('ă', 71)).Should().Be(2); }

    [Fact]
    public void Budget_policy_blocks_marketing_only()
    {
        SmsBudgetPolicy.Evaluate("MARKETING", 900, 1, 200, 1000, null).Block.Should().BeTrue();
        var t = SmsBudgetPolicy.Evaluate("TRANSACTIONAL", 900, 1, 200, 1000, null);
        t.Block.Should().BeFalse(); t.OverBudget.Should().BeTrue();
        SmsBudgetPolicy.Evaluate("MARKETING", 0, 10, 0, null, 10).Reason.Should().Be("COUNT");
        SmsBudgetPolicy.Evaluate("MARKETING", 0, 9, 0, null, 10).OverBudget.Should().BeFalse();
    }

    [Fact]
    public void Otp_hash_is_bound_to_purpose_and_phone()
    {
        var key = new byte[32];
        var h = OtpCodes.Hash(key, "P", "84900000000", "123456");
        OtpCodes.Matches(key, "P", "84900000000", "123456", h).Should().BeTrue();
        OtpCodes.Matches(key, "P", "84900000001", "123456", h).Should().BeFalse();
        OtpCodes.Matches(key, "X", "84900000000", "123456", h).Should().BeFalse();
        OtpCodes.Generate().Should().MatchRegex("^[0-9]{6}$");
    }

    [Fact]
    public void Zns_params_validation()
    {
        var spec = new[] { new ZnsParam("a", true, null, 5, null, false), new ZnsParam("b", false, null, null, null, true) };
        ZnsParams.Validate(spec, new Dictionary<string, string> { ["a"] = "x" }).Should().BeEmpty();
        ZnsParams.Validate(spec, new Dictionary<string, string> { ["b"] = "x" }).Should().ContainSingle(e => e.Contains("'a' is required"));
        ZnsParams.Validate(spec, new Dictionary<string, string> { ["a"] = "123456", ["c"] = "1" }).Should().HaveCount(2);
    }

    [Fact]
    public void Otp_phone_mask() => OtpService.Mask("84905111222").Should().Be("090****222");
}

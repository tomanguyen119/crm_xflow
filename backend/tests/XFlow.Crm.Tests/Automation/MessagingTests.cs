using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Messaging;
using XFlow.Crm.Tests.Infrastructure;

namespace XFlow.Crm.Tests.Automation;

public class MessagingTests : IClassFixture<AutomationApiFactory>
{
    private readonly AutomationApiFactory _f;
    public MessagingTests(AutomationApiFactory f) => _f = f;

    private async Task<string> MarketingTemplateAsync()
    {
        var (_, admin) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var code = "NEWS_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var res = await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel = "EMAIL", purpose = "MARKETING", language = "vi", name = "Bản tin",
            subject = "Bản tin {{productName}}", body = "<p>Chào {{fullName}}</p><p><a href=\"{{unsubscribeUrl}}\">Hủy đăng ký</a></p>"
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return code;
    }

    /// <summary>Consent is read from the lead holding the address (not from the message context): record it there.</summary>
    private async Task SetConsentAsync(string email, bool consent)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(@"
IF EXISTS (SELECT 1 FROM crm.Leads WHERE NormalizedEmail=@email) UPDATE crm.Leads SET MarketingConsent=@consent WHERE NormalizedEmail=@email
ELSE INSERT INTO crm.Leads (FullName, Email, NormalizedEmail, MarketingConsent) VALUES (N'Phạm Minh', @email, @email, @consent)",
            new { email = email.ToLowerInvariant(), consent });
    }

    private async Task<SendResult> SendAsync(string template, string to, bool consent, string purpose = "MARKETING", string? dedupe = null)
    {
        if (purpose == "MARKETING") await SetConsentAsync(to, consent);
        await using var scope = _f.AutomationScope();
        var svc = scope.ServiceProvider.GetRequiredService<IMessageService>();
        return await svc.SendAsync(new OutboundMessage("EMAIL", purpose, to, template, "vi",
            new Dictionary<string, object?> { ["fullName"] = "Phạm Minh", ["productName"] = "xFlow AI", ["marketingConsent"] = consent,
                ["customerName"] = "Công ty B", ["paymentCode"] = "PT000001", ["contractCode"] = "HD000001", ["amount"] = 5000000m, ["currency"] = "VND" },
            DedupeKey: dedupe));
    }

    [Fact]
    public async Task Marketing_requires_consent_and_respects_weekly_frequency_cap()
    {
        var template = await MarketingTemplateAsync();
        var to = $"mk-{Guid.NewGuid():N}@kh.vn";
        var blocked = await SendAsync(template, to, consent: false);
        blocked.Status.Should().Be("BLOCKED");
        blocked.BlockReason.Should().Be(BlockReasons.NoConsent);
        _f.Email.Sent.Should().NotContain(m => m.To == to);

        for (var i = 0; i < 3; i++) (await SendAsync(template, to, consent: true)).Status.Should().Be("SENT");
        var capped = await SendAsync(template, to, consent: true);
        capped.BlockReason.Should().Be(BlockReasons.FrequencyCap);
        _f.Email.Sent.Count(m => m.To == to).Should().Be(3);
        // transactional messages are not subject to marketing caps
        (await SendAsync("PAYMENT_CONFIRMED", to, consent: false, purpose: "TRANSACTIONAL")).Status.Should().Be("SENT");
    }

    [Fact]
    public async Task Unsubscribe_link_blocks_marketing_but_not_service_messages()
    {
        var template = await MarketingTemplateAsync();
        var to = $"unsub-{Guid.NewGuid():N}@kh.vn";
        (await SendAsync(template, to, consent: true)).Status.Should().Be("SENT");
        var mail = _f.Email.Sent.Single(m => m.To == to);
        mail.Headers["List-Unsubscribe-Post"].Should().Be("List-Unsubscribe=One-Click");
        var url = mail.Headers["List-Unsubscribe"].Trim('<', '>');
        url.Should().StartWith("https://crm.test.local/api/public/unsubscribe?token=");
        mail.HtmlBody.Should().Contain("unsubscribe?token=");
        var token = HttpUtility.ParseQueryString(new Uri(url).Query)["token"]!;

        var anon = _f.CreateClient();
        (await anon.GetAsync("/api/public/unsubscribe?token=" + Uri.EscapeDataString(token + "x"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var page = await anon.PostAsync("/api/public/unsubscribe?token=" + Uri.EscapeDataString(token), null);
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).Should().Contain("Đã hủy đăng ký");

        var after = await SendAsync(template, to, consent: true);
        after.Status.Should().Be("BLOCKED");
        after.BlockReason.Should().Be(BlockReasons.Unsubscribed);
        (await SendAsync("PAYMENT_CONFIRMED", to, consent: false, purpose: "TRANSACTIONAL")).Status.Should().Be("SENT");

        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var list = await mm.GetFromJsonAsync<JsonElement>($"/api/v1/unsubscribes?search={Uri.EscapeDataString(to)}");
        var id = list.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetInt64();
        (await mm.DeleteAsync($"/api/v1/unsubscribes/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(template, to, consent: true)).Status.Should().Be("SENT");
    }

    [Fact]
    public async Task Invalid_recipient_fails_and_dedupe_key_is_idempotent()
    {
        var bad = await SendAsync("PAYMENT_CONFIRMED", "not-an-email", consent: false, purpose: "TRANSACTIONAL");
        bad.Status.Should().Be("FAILED");
        bad.Error.Should().Contain("recipient");

        var to = $"dd-{Guid.NewGuid():N}@kh.vn";
        var key = "test:" + Guid.NewGuid();
        var first = await SendAsync("PAYMENT_CONFIRMED", to, false, "TRANSACTIONAL", key);
        var second = await SendAsync("PAYMENT_CONFIRMED", to, false, "TRANSACTIONAL", key);
        second.DeliveryLogId.Should().Be(first.DeliveryLogId);
        _f.Email.Sent.Count(m => m.To == to).Should().Be(1);
        var body = _f.Email.Sent.Single(m => m.To == to).HtmlBody;
        body.Should().Contain("5.000.000 VND").And.Contain("HD000001");
    }

    [Fact]
    public async Task Template_crud_preview_and_validation()
    {
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var bad = await mm.PostAsJsonAsync("/api/v1/message-templates", new { code = "ZNS_BAD", channel = "ZALO", purpose = "MARKETING", name = "x", body = "not json" });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await bad.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errors").TryGetProperty("providerTemplateId", out _).Should().BeTrue();

        var code = "ZNS_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var created = await mm.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel = "ZALO", name = "Xác nhận thanh toán ZNS", providerTemplateId = "245678",
            body = """{"customer_name":"{{customerName}}","amount":"{{amount}}"}"""
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var preview = await mm.PostAsJsonAsync($"/api/v1/message-templates/{id}/preview", new { context = new { customerName = "Công ty C" } });
        var pv = await preview.Content.ReadFromJsonAsync<JsonElement>();
        pv.GetProperty("body").GetString().Should().Contain("Công ty C");
        pv.GetProperty("missing").EnumerateArray().Select(e => e.GetString()).Should().Equal("amount");
        (await mm.PostAsJsonAsync("/api/v1/message-templates", new { code, channel = "ZALO", name = "dup", providerTemplateId = "1", body = "{}" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await mm.DeleteAsync($"/api/v1/message-templates/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await mm.GetAsync($"/api/v1/message-templates/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // zalo send uses the ZNS template id and rendered template data; phone normalised to 84xxxxxxxxx
        var zcode = "ZNS2_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await mm.PostAsJsonAsync("/api/v1/message-templates", new { code = zcode, channel = "ZALO", name = "ZNS", providerTemplateId = "999", body = """{"name":"{{fullName}}"}""" });
        await using var scope = _f.AutomationScope();
        var r = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("ZALO", "TRANSACTIONAL", "0987 654 321", zcode, "vi",
            new Dictionary<string, object?> { ["fullName"] = "Hoàng Lan" }));
        r.Status.Should().Be("SENT");
        _f.Zalo.Sent.Should().Contain(z => z.Phone == "84987654321" && z.TemplateId == "999" && z.TemplateData["name"] == "Hoàng Lan");
    }

    [Fact]
    public async Task Sms_daily_limit_blocks_when_reached()
    {
        _f.Sms.DailyLimit = 0;
        try
        {
            var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
            var code = "SMS_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
            (await mm.PostAsJsonAsync("/api/v1/message-templates", new { code, channel = "SMS", name = "OTP", body = "Ma xac nhan {{leadCode}}" }))
                .StatusCode.Should().Be(HttpStatusCode.Created);
            await using var scope = _f.AutomationScope();
            var r = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("SMS", "TRANSACTIONAL", "0912345678", code, "vi",
                new Dictionary<string, object?> { ["leadCode"] = "LD0000001" }));
            r.BlockReason.Should().Be(BlockReasons.DailyLimit);
        }
        finally { _f.Sms.DailyLimit = null; }
    }

    [Fact]
    public async Task Provider_settings_are_masked_and_secrets_preserved()
    {
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        var put = await admin.PutAsJsonAsync("/api/v1/messaging/providers/sms", new Dictionary<string, string?>
        {
            ["apiKey"] = "AK-123", ["secretKey"] = "SK-secret-value", ["brandname"] = "XFLOWAI", ["dailyLimit"] = "200"
        });
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        var masked = await put.Content.ReadFromJsonAsync<JsonElement>();
        masked.GetProperty("configured").GetBoolean().Should().BeTrue();
        masked.GetProperty("settings").GetProperty("secretKey").GetString().Should().Be("********");
        (await put.Content.ReadAsStringAsync()).Should().NotContain("SK-secret-value");

        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/sms", new Dictionary<string, string?> { ["secretKey"] = "********", ["brandname"] = "XFLOW" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var c = await _f.OpenAsync())
        {
            var raw = await c.ExecuteScalarAsync<string>("SELECT ValueJson FROM core.Settings WHERE [Key]='messaging.sms'");
            raw.Should().NotContain("SK-secret-value").And.Contain("enc:");
        }
        await using (var scope = _f.AutomationScope())
        {
            var s = await scope.ServiceProvider.GetRequiredService<IProviderSettingsStore>().GetAsync(ProviderSchemas.Sms);
            s["secretKey"].Should().Be("SK-secret-value");
            s["brandname"].Should().Be("XFLOW");
        }
        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/email", new Dictionary<string, string?> { ["port"] = "99999" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        (await mm.PutAsJsonAsync("/api/v1/messaging/providers/ai", new Dictionary<string, string?> { ["apiKey"] = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await mm.GetAsync("/api/v1/message-logs?channel=EMAIL")).StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/messaging/providers")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

/// <summary>Uses the real provider registrations (no stubs): unconfigured channels are BLOCKED NO_PROVIDER.</summary>
public class RealProviderTests : IClassFixture<CrmApiFactory>
{
    private readonly CrmApiFactory _f;
    public RealProviderTests(CrmApiFactory f) => _f = f;

    [Fact]
    public async Task Unconfigured_provider_blocks_with_no_provider()
    {
        await using var scope = _f.Services.CreateAsyncScope();
        var r = await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("EMAIL", "TRANSACTIONAL", "x@kh.vn",
            "LEAD_RECEIVED", "en", new Dictionary<string, object?> { ["fullName"] = "X" }));
        r.Status.Should().Be("BLOCKED");
        r.BlockReason.Should().Be(BlockReasons.NoProvider);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Subject FROM mkt.MessageDeliveryLogs WHERE Id=@id", new { id = r.DeliveryLogId }))
            .Should().Be(" - We received your request", "the English template is chosen when requested");
    }

}

/// <summary>Real SmtpEmailProvider (MailKit) against an in-process SMTP server; own database because it configures messaging.email.</summary>
public class SmtpProviderTests : IClassFixture<OnPremSmtpFactory>
{
    private readonly OnPremSmtpFactory _f;
    public SmtpProviderTests(OnPremSmtpFactory f) => _f = f;

    [Fact]
    public async Task Smtp_provider_delivers_through_mailkit_with_headers()
    {
        using var server = new FakeSmtpServer();
        var (_, admin) = await _f.LoginAsAsync("ADMIN");
        (await admin.PutAsJsonAsync("/api/v1/messaging/providers/email", new Dictionary<string, string?>
        {
            ["host"] = "127.0.0.1", ["port"] = server.Port.ToString(), ["security"] = "NONE", ["fromEmail"] = "noreply@xflow.vn", ["fromName"] = "xFlow AI"
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var test = await admin.PostAsJsonAsync("/api/v1/messaging/providers/email/test", new { recipient = "ops@kh.vn" });
        var tr = await test.Content.ReadFromJsonAsync<JsonElement>();
        tr.GetProperty("status").GetString().Should().Be("SENT", tr.ToString());
        server.Messages.Should().ContainSingle();
        server.Messages[0].Should().Contain("RCPT TO:<ops@kh.vn>").And.Contain("Subject:");

        await using var scope = _f.Services.CreateAsyncScope();
        var provider = new SmtpEmailProvider(scope.ServiceProvider.GetRequiredService<IProviderSettingsStore>(),
            new MessagingOptions { AllowPrivateSmtpHosts = true }, Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpEmailProvider>.Instance);
        await provider.SendAsync(new EmailEnvelope("kh@kh.vn", "Khách", "Chào", "<p>Xin chào</p>",
            new Dictionary<string, string> { ["List-Unsubscribe"] = "<https://crm/u?token=abc>" }));
        server.Messages.Should().HaveCount(2);
        server.Messages[1].Should().Contain("List-Unsubscribe: <https://crm/u?token=abc>");
    }
}

/// <summary>On-premise deployment whose SMTP relay is on a private address (the in-process server listens on loopback).</summary>
public sealed class OnPremSmtpFactory : CrmApiFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Messaging:AllowPrivateSmtpHosts"] = "true" };
}

/// <summary>Minimal in-process SMTP server (EHLO/MAIL/RCPT/DATA/QUIT) capturing the transcript of each message.</summary>
public sealed class FakeSmtpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    public List<string> Messages { get; } = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeSmtpServer()
    {
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); } catch { return; }
            _ = Task.Run(() => Handle(client));
        }
    }

    private async Task Handle(TcpClient client)
    {
        using var _ = client;
        var stream = client.GetStream();
        var reader = new StreamReader(stream, Encoding.UTF8);
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        var transcript = new StringBuilder();
        await writer.WriteLineAsync("220 fake.smtp ESMTP");
        while (await reader.ReadLineAsync() is { } line)
        {
            transcript.AppendLine(line);
            var cmd = line.ToUpperInvariant();
            if (cmd.StartsWith("EHLO")) { await writer.WriteLineAsync("250-fake.smtp"); await writer.WriteLineAsync("250 8BITMIME"); }
            else if (cmd.StartsWith("HELO") || cmd.StartsWith("MAIL") || cmd.StartsWith("RCPT") || cmd.StartsWith("RSET") || cmd.StartsWith("NOOP"))
                await writer.WriteLineAsync("250 OK");
            else if (cmd.StartsWith("DATA"))
            {
                await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                while (await reader.ReadLineAsync() is { } data && data != ".") transcript.AppendLine(data);
                lock (Messages) Messages.Add(transcript.ToString());
                await writer.WriteLineAsync("250 OK queued");
            }
            else if (cmd.StartsWith("QUIT")) { await writer.WriteLineAsync("221 Bye"); return; }
            else await writer.WriteLineAsync("502 Not implemented");
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}

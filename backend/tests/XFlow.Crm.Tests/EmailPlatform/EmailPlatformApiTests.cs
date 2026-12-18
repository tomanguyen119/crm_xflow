using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Email;
using XFlow.Crm.Tests.Marketing;

namespace XFlow.Crm.Tests.EmailPlatform;

public class EmailPlatformApiTests : IClassFixture<EmailPlatformApiFactory>
{
    private readonly EmailPlatformApiFactory _f;
    public EmailPlatformApiTests(EmailPlatformApiFactory f) => _f = f;

    private static string Domain() => $"m{Guid.NewGuid():N}"[..12] + ".kh.vn";

    private static async Task<JsonElement> Json(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<HttpClient> AdminAsync() => (await _f.LoginAsAsync("ADMIN")).Client;

    /// <summary>Publishes every record of the domain in the fake DNS exactly as the API asks for it.</summary>
    private void Publish(JsonElement domain, string? dkimTxt = null)
    {
        foreach (var r in domain.GetProperty("records").EnumerateArray())
        {
            var host = r.GetProperty("host").GetString()!;
            var value = r.GetProperty("matchMode").GetString() == "DKIM_KEY" ? dkimTxt ?? "v=DKIM1; k=rsa; p=MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDx" : r.GetProperty("value").GetString()!;
            if (r.GetProperty("recordType").GetString() == "CNAME") _f.Dns.Cname[host] = new[] { value };
            else _f.Dns.Txt[host] = (_f.Dns.Txt.TryGetValue(host, out var existing) ? existing : Array.Empty<string>()).Append(value).ToArray();
        }
    }

    [Fact]
    public async Task Email_platform_requires_messaging_manage()
    {
        var (_, sales) = await _f.LoginAsAsync("SALES_STAFF");
        (await sales.GetAsync("/api/v1/email/domains")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.PostAsJsonAsync("/api/v1/email/suppressions", new { email = "x@kh.vn" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sales.PostAsJsonAsync("/api/v1/email/ai/compose", new { action = "GENERATE", brief = "x" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _f.CreateClient().GetAsync("/api/v1/email/suppressions")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        (await mm.GetAsync("/api/v1/email/domains")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Smtp_domain_is_verified_by_live_dns_and_unlocks_marketing_email()
    {
        var admin = await AdminAsync();
        var d = Domain();
        // validation: sender must belong to the domain, SMTP needs the DKIM selector
        var bad = await Json(await admin.PostAsJsonAsync("/api/v1/email/domains", new { domain = d, provider = "SMTP", fromEmail = "news@other.vn" }), HttpStatusCode.BadRequest);
        bad.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().Contain(new[] { "fromEmail", "dkimSelector" });

        var created = await Json(await admin.PostAsJsonAsync("/api/v1/email/domains", new
        {
            domain = d, provider = "SMTP", fromEmail = $"news@{d}", fromName = "xFlow AI", spfInclude = "include:_spf.mailer.vn", dkimSelector = "s1", isDefault = true
        }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("status").GetString().Should().Be("PENDING");
        created.GetProperty("records").EnumerateArray().Select(r => r.GetProperty("purpose").GetString()).Should().BeEquivalentTo(new[] { "SPF", "DKIM", "DMARC" });
        created.GetProperty("records").EnumerateArray().First(r => r.GetProperty("purpose").GetString() == "SPF").GetProperty("value").GetString()
            .Should().Be("v=spf1 include:_spf.mailer.vn ~all");
        (await admin.PostAsJsonAsync("/api/v1/email/domains", new { domain = d.ToUpperInvariant(), provider = "SMTP", fromEmail = $"a@{d}", dkimSelector = "s1" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // marketing email is blocked while the default domain is not verified
        var template = await MarketingTemplateAsync(admin);
        var to = $"lead-{Guid.NewGuid():N}@kh.vn";
        await ConsentAsync(to);
        (await SendAsync(template, to, "MARKETING")).BlockReason.Should().Be(BlockReasons.DomainUnverified);

        // nothing published → FAILED with the missing records
        var failed = await Json(await admin.PostAsync($"/api/v1/email/domains/{id}/check", null));
        failed.GetProperty("status").GetString().Should().Be("FAILED");
        failed.GetProperty("records").EnumerateArray().Should().OnlyContain(r => r.GetProperty("status").GetString() == "MISSING");

        Publish(created);
        _f.Dns.Txt[$"_dmarc.{d}"] = new[] { "v=DMARC1; p=quarantine; rua=mailto:dmarc@" + d };
        var ok = await Json(await admin.PostAsync($"/api/v1/email/domains/{id}/check", null));
        ok.GetProperty("status").GetString().Should().Be("VERIFIED", ok.ToString());
        ok.GetProperty("verifiedAt").ValueKind.Should().NotBe(JsonValueKind.Null);

        var sent = await SendAsync(template, to, "MARKETING", dedupe: Guid.NewGuid().ToString());
        sent.Status.Should().Be(DeliveryStatuses.Sent, sent.Error);

        await using var c = await _f.OpenAsync();
        (await c.QueryAsync<string>("SELECT Action FROM core.AuditLogs WHERE EntityType='EMAIL_DOMAIN' AND EntityId=@id", new { id }))
            .Should().Contain(new[] { "email_domain.created", "email_domain.status_changed" });

        // changing the authentication settings sends the domain back to PENDING
        var updated = await Json(await admin.PutAsJsonAsync($"/api/v1/email/domains/{id}", new { provider = "SMTP", fromEmail = $"news@{d}", dkimSelector = "s2", spfInclude = "include:_spf.mailer.vn" }));
        updated.GetProperty("status").GetString().Should().Be("PENDING");
        (await SendAsync(template, to, "MARKETING", dedupe: Guid.NewGuid().ToString())).BlockReason.Should().Be(BlockReasons.DomainUnverified);
        await admin.DeleteAsync($"/api/v1/email/domains/{id}");
    }

    [Fact]
    public async Task Email_campaign_cannot_be_scheduled_while_the_default_sending_domain_is_unverified()
    {
        var admin = await AdminAsync();
        var tag = Mk.UniqueTag();
        await using (var c = await _f.OpenAsync())
        {
            var lead = await Mk.LeadAsync(c, Mk.Email("dom"), fullName: "Khách miền");
            await Mk.TagAsync(c, "LEAD", lead, tag);
        }
        var (templateId, _) = await Mk.EmailTemplateAsync(admin);
        var segmentId = await Mk.SegmentAsync(admin, Mk.TagSegment(tag));
        var campaignId = await Mk.CampaignAsync(admin, templateId, segmentId);
        await (await admin.PostAsync($"/api/v1/marketing/campaigns/{campaignId}/audience", null)).ReadJsonAsync(HttpStatusCode.OK);

        var d = Domain();
        var domain = await Json(await admin.PostAsJsonAsync("/api/v1/email/domains", new
        {
            domain = d, provider = "SMTP", fromEmail = $"news@{d}", spfInclude = "include:_spf.mailer.vn", dkimSelector = "s1", isDefault = true
        }), HttpStatusCode.Created);
        var refused = await (await admin.PostAsJsonAsync($"/api/v1/marketing/campaigns/{campaignId}/schedule", new { })).ReadJsonAsync((HttpStatusCode)422);
        refused.GetProperty("code").GetString().Should().Be("sending_domain_unverified");
        refused.GetProperty("title").GetString().Should().Contain(d);
        await admin.DeleteAsync($"/api/v1/email/domains/{domain.GetProperty("id").GetInt64()}");
    }

    [Fact]
    public async Task SendGrid_domain_records_come_from_the_provider_and_provider_validation_is_required()
    {
        var admin = await AdminAsync();
        var d = Domain();
        var created = await Json(await admin.PostAsJsonAsync("/api/v1/email/domains", new { domain = d, provider = "SENDGRID", fromEmail = $"hello@{d}" }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetInt64();
        created.GetProperty("providerConfigured").GetBoolean().Should().BeFalse();
        (await Json(await admin.PostAsync($"/api/v1/email/domains/{id}/sync", null), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("email_provider_not_configured");

        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/email_sendgrid", new Dictionary<string, string?> { ["apiKey"] = "SG.test-key" }));
        _f.Api.Routes["GET api.sendgrid.com/v3/whitelabel/domains"] = (_, _) => ProviderApiStub.Json(HttpStatusCode.OK, Array.Empty<object>());
        _f.Api.Routes["POST api.sendgrid.com/v3/whitelabel/domains"] = (req, body) =>
        {
            req.Headers.Authorization!.ToString().Should().Be("Bearer SG.test-key");
            body.Should().Contain($"\"domain\":\"{d}\"");
            return ProviderApiStub.Json(HttpStatusCode.Created, new
            {
                id = 4711, domain = d, valid = false,
                dns = new
                {
                    mail_cname = new { valid = false, type = "cname", host = $"em123.{d}", data = "u123.wl.sendgrid.net" },
                    dkim1 = new { valid = false, type = "cname", host = $"s1._domainkey.{d}", data = "s1.domainkey.u123.wl.sendgrid.net" },
                    dkim2 = new { valid = false, type = "cname", host = $"s2._domainkey.{d}", data = "s2.domainkey.u123.wl.sendgrid.net" },
                }
            });
        };
        var synced = await Json(await admin.PostAsync($"/api/v1/email/domains/{id}/sync", null));
        synced.GetProperty("providerDomainId").GetString().Should().Be("4711");
        synced.GetProperty("records").EnumerateArray().Where(r => r.GetProperty("source").GetString() == "PROVIDER")
            .Select(r => r.GetProperty("purpose").GetString()).Should().BeEquivalentTo(new[] { "RETURN_PATH", "DKIM", "DKIM" });

        Publish(synced);
        var valid = false;
        _f.Api.Routes["POST api.sendgrid.com/v3/whitelabel/domains/4711/validate"] = (_, _) => ProviderApiStub.Json(HttpStatusCode.OK, new { id = 4711, valid });
        (await Json(await admin.PostAsync($"/api/v1/email/domains/{id}/check", null))).GetProperty("status").GetString().Should().Be("FAILED");
        valid = true;
        (await Json(await admin.PostAsync($"/api/v1/email/domains/{id}/check", null))).GetProperty("status").GetString().Should().Be("VERIFIED");

        // provider test send from the providers page uses the SendGrid domain's sender and passes the delivery log id as custom arg
        _f.Api.Routes["POST api.sendgrid.com/v3/mail/send"] = (_, _) =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Accepted);
            r.Headers.Add("X-Message-Id", "sg-msg-1");
            return r;
        };
        var test = await Json(await admin.PostAsJsonAsync("/api/v1/messaging/providers/email_sendgrid/test", new { recipient = "ops@kh.vn" }));
        test.GetProperty("status").GetString().Should().Be("SENT");
        test.GetProperty("providerMessageId").GetString().Should().Be("sg-msg-1");
        var mail = _f.Api.Requests.Last(r => r.Request.RequestUri!.AbsolutePath == "/v3/mail/send").Body;
        using var doc = JsonDocument.Parse(mail);
        doc.RootElement.GetProperty("from").GetProperty("email").GetString().Should().Be($"hello@{d}");
        doc.RootElement.GetProperty("personalizations")[0].GetProperty("custom_args").GetProperty("xflow_id").GetString()
            .Should().Be(test.GetProperty("deliveryLogId").GetInt64().ToString());
        await admin.DeleteAsync($"/api/v1/email/domains/{id}");
    }

    [Fact]
    public async Task Ses_sends_raw_mime_signed_with_sigv4_and_mailgun_uses_the_domain_endpoint()
    {
        var admin = await AdminAsync();
        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/email_ses", new Dictionary<string, string?>
            { ["accessKeyId"] = "AKIAIOSFODNN7EXAMPLE", ["secretAccessKey"] = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", ["region"] = "ap-southeast-1", ["configurationSet"] = "xflow" }));
        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/email_mailgun", new Dictionary<string, string?> { ["apiKey"] = "mg-key" }));
        _f.Api.Routes["POST email.ap-southeast-1.amazonaws.com/v2/email/outbound-emails"] = (_, _) => ProviderApiStub.Json(HttpStatusCode.OK, new { MessageId = "ses-1" });
        _f.Api.Routes["POST api.mailgun.net/v3/"] = (_, _) => ProviderApiStub.Json(HttpStatusCode.OK, new { id = "<mg-1@mg.kh.vn>", message = "Queued" });

        await using var scope = _f.Services.CreateAsyncScope();
        var apis = scope.ServiceProvider.GetServices<IEmailApiProvider>().ToDictionary(a => a.Code);
        var envelope = new EmailEnvelope("to@kh.vn", "Khách", "Chào", "<p>Xin chào</p>", new Dictionary<string, string> { ["List-Unsubscribe"] = "<https://x/u>" },
            FromEmail: "news@mg.kh.vn", FromName: "xFlow", DeliveryLogId: 55);

        (await apis["SES"].SendAsync(envelope, default)).ProviderMessageId.Should().Be("ses-1");
        var ses = _f.Api.Requests.Last(r => r.Request.RequestUri!.Host.StartsWith("email."));
        ses.Request.Headers.GetValues("Authorization").Single().Should().StartWith("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/")
            .And.Contain("/ap-southeast-1/ses/aws4_request").And.Contain("SignedHeaders=content-type;host;x-amz-date");
        using (var doc = JsonDocument.Parse(ses.Body))
        {
            doc.RootElement.GetProperty("ConfigurationSetName").GetString().Should().Be("xflow");
            doc.RootElement.GetProperty("EmailTags")[0].GetProperty("Value").GetString().Should().Be("55");
            var mime = Encoding.UTF8.GetString(Convert.FromBase64String(doc.RootElement.GetProperty("Content").GetProperty("Raw").GetProperty("Data").GetString()!));
            mime.Should().Contain("List-Unsubscribe: <https://x/u>").And.Contain("news@mg.kh.vn").And.Contain("text/plain");
        }

        (await apis["MAILGUN"].SendAsync(envelope, default)).ProviderMessageId.Should().Be("mg-1@mg.kh.vn");
        var mg = _f.Api.Requests.Last(r => r.Request.RequestUri!.Host == "api.mailgun.net");
        mg.Request.RequestUri!.AbsolutePath.Should().Be("/v3/mg.kh.vn/messages");
        mg.Body.Should().Contain("v:xflow_id").And.Contain("h:List-Unsubscribe");
    }

    [Fact]
    public async Task Suppression_list_blocks_sends_and_removal_needs_a_reason()
    {
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var email = $"sup-{Guid.NewGuid():N}@kh.vn";
        (await mm.PostAsJsonAsync("/api/v1/email/suppressions", new { email = "not-an-email" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var added = await Json(await mm.PostAsJsonAsync("/api/v1/email/suppressions", new { email = email.ToUpperInvariant(), detail = "Khách yêu cầu" }));
        added.GetProperty("email").GetString().Should().Be(email);
        added.GetProperty("reason").GetString().Should().Be("MANUAL");
        (await mm.PostAsJsonAsync("/api/v1/email/suppressions", new { email })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var r = await SendAsync("LEAD_RECEIVED", email, "TRANSACTIONAL");
        r.Status.Should().Be(DeliveryStatuses.Blocked);
        r.BlockReason.Should().Be(BlockReasons.Suppressed);

        var id = added.GetProperty("id").GetInt64();
        (await mm.PostAsJsonAsync($"/api/v1/email/suppressions/{id}/remove", new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await mm.PostAsJsonAsync($"/api/v1/email/suppressions/{id}/remove", new { reason = "Khách xác nhận lại địa chỉ" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync("LEAD_RECEIVED", email, "TRANSACTIONAL")).Status.Should().Be(DeliveryStatuses.Sent);

        await using var c = await _f.OpenAsync();
        (await c.QueryAsync<string>("SELECT Action FROM core.AuditLogs WHERE EntityType='EMAIL_SUPPRESSION' AND EntityId=@id", new { id }))
            .Should().BeEquivalentTo(new[] { "email_suppression.added", "email_suppression.removed" });
    }

    [Fact]
    public async Task SendGrid_webhook_is_signature_checked_and_updates_delivery_status_and_suppressions()
    {
        var admin = await AdminAsync();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/email_sendgrid", new Dictionary<string, string?>
            { ["apiKey"] = "SG.test-key", ["webhookVerificationKey"] = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) }));
        var to = $"wh-{Guid.NewGuid():N}@kh.vn";
        var sent = await SendAsync("LEAD_RECEIVED", to, "TRANSACTIONAL");
        sent.Status.Should().Be(DeliveryStatuses.Sent);
        var logId = sent.DeliveryLogId;

        async Task<HttpResponseMessage> Post(object events, bool tamper = false)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(events);
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var sig = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(ts).Concat(body).ToArray(), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/public/email-events/sendgrid") { Content = new ByteArrayContent(tamper ? body.Append((byte)' ').ToArray() : body) };
            req.Headers.Add("X-Twilio-Email-Event-Webhook-Signature", sig);
            req.Headers.Add("X-Twilio-Email-Event-Webhook-Timestamp", ts);
            return await _f.CreateClient().SendAsync(req);
        }

        var delivered = new[] { new { email = to, @event = "delivered", sg_event_id = Guid.NewGuid().ToString(), sg_message_id = "x.filter1", xflow_id = logId.ToString(), timestamp = 1700000000 } };
        (await Post(delivered, tamper: true)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Json(await Post(delivered))).GetProperty("applied").GetInt32().Should().Be(1);
        (await Json(await Post(delivered))).GetProperty("duplicates").GetInt32().Should().Be(1);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Status FROM mkt.MessageDeliveryLogs WHERE Id=@logId", new { logId })).Should().Be("DELIVERED");

        var bounce = new[] { new { email = to, @event = "bounce", type = "bounce", reason = "550 5.1.1 user unknown", sg_event_id = Guid.NewGuid().ToString(), sg_message_id = "x.filter1", xflow_id = logId.ToString(), timestamp = 1700000001 } };
        await Json(await Post(bounce));
        var log = await c.QuerySingleAsync<(string Status, string BounceType)>("SELECT Status, BounceType FROM mkt.MessageDeliveryLogs WHERE Id=@logId", new { logId });
        log.Should().Be(("BOUNCED", "HARD"));
        (await c.ExecuteScalarAsync<string>("SELECT Reason FROM mkt.EmailSuppressions WHERE Email=@to", new { to })).Should().Be("HARD_BOUNCE");
        (await SendAsync("LEAD_RECEIVED", to, "TRANSACTIONAL", dedupe: Guid.NewGuid().ToString())).BlockReason.Should().Be(BlockReasons.Suppressed);

        var events = await Json(await admin.GetAsync($"/api/v1/email/events?deliveryLogId={logId}"));
        events.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("outcome").GetString()).Should().BeEquivalentTo(new[] { "APPLIED", "SUPPRESSED" });
    }

    [Fact]
    public async Task Mailgun_soft_bounces_are_counted_once_per_message_and_suppress_at_the_limit()
    {
        var admin = await AdminAsync();
        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/email_mailgun", new Dictionary<string, string?> { ["apiKey"] = "mg-key", ["webhookSigningKey"] = "mg-signing-key" }));
        await Json(await admin.PutAsJsonAsync("/api/v1/email/bounce-policy", new { softBounceLimit = 2 }));
        (await admin.PutAsJsonAsync("/api/v1/email/bounce-policy", new { softBounceLimit = 0 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var to = $"soft-{Guid.NewGuid():N}@kh.vn";

        async Task<JsonElement> Post(long logId, string signingKey = "mg-signing-key")
        {
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var token = Guid.NewGuid().ToString("N");
            var sig = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes(ts + token))).ToLowerInvariant();
            var res = await _f.CreateClient().PostAsJsonAsync("/api/public/email-events/mailgun", new Dictionary<string, object>
            {
                ["signature"] = new { timestamp = ts, token, signature = sig },
                ["event-data"] = new Dictionary<string, object>
                {
                    ["id"] = Guid.NewGuid().ToString(), ["event"] = "failed", ["severity"] = "temporary", ["recipient"] = to,
                    ["user-variables"] = new Dictionary<string, string> { ["xflow_id"] = logId.ToString() },
                    ["delivery-status"] = new { code = 452, description = "Mailbox full" },
                },
            });
            return await Json(res, signingKey == "mg-signing-key" ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
        }

        var first = (await SendAsync("LEAD_RECEIVED", to, "TRANSACTIONAL", dedupe: Guid.NewGuid().ToString())).DeliveryLogId;
        await Post(first, signingKey: "wrong");
        await Post(first);
        await Post(first); // a retry of the same message is not counted twice
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<int>("SELECT BounceCount FROM mkt.EmailSoftBounces WHERE Email=@to", new { to })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mkt.EmailSuppressions WHERE Email=@to", new { to })).Should().Be(0);

        var second = (await SendAsync("LEAD_RECEIVED", to, "TRANSACTIONAL", dedupe: Guid.NewGuid().ToString())).DeliveryLogId;
        await Post(second);
        (await c.ExecuteScalarAsync<string>("SELECT Reason FROM mkt.EmailSuppressions WHERE Email=@to", new { to })).Should().Be("SOFT_BOUNCE_LIMIT");
        var soft = await Json(await admin.GetAsync($"/api/v1/email/soft-bounces?search={to}"));
        soft.EnumerateArray().Single().GetProperty("bounceCount").GetInt32().Should().Be(2);
        await Json(await admin.PutAsJsonAsync("/api/v1/email/bounce-policy", new { softBounceLimit = 3 }));
    }

    [Fact]
    public async Task Ses_sns_notifications_are_verified_against_the_signing_certificate_and_topic()
    {
        var admin = await AdminAsync();
        const string topic = "arn:aws:sns:ap-southeast-1:123456789012:xflow-ses";
        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/email_ses", new Dictionary<string, string?>
            { ["accessKeyId"] = "AKIAIOSFODNN7EXAMPLE", ["secretAccessKey"] = "secret-key-123", ["snsTopicArn"] = topic }));
        var to = $"ses-{Guid.NewGuid():N}@kh.vn";
        var logId = (await SendAsync("LEAD_RECEIVED", to, "TRANSACTIONAL", dedupe: Guid.NewGuid().ToString())).DeliveryLogId;

        HttpRequestMessage Sns(string topicArn, bool badSignature = false)
        {
            var message = JsonSerializer.Serialize(new
            {
                eventType = "Complaint",
                mail = new { messageId = "ses-m-1", destination = new[] { to }, tags = new Dictionary<string, string[]> { ["xflow_id"] = new[] { logId.ToString() } } },
                complaint = new { complainedRecipients = new[] { new { emailAddress = to } }, complaintFeedbackType = "abuse", timestamp = DateTime.UtcNow.ToString("O") },
            });
            var fields = new Dictionary<string, string>
            {
                ["Type"] = "Notification", ["MessageId"] = Guid.NewGuid().ToString(), ["TopicArn"] = topicArn, ["Message"] = message,
                ["Timestamp"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), ["SignatureVersion"] = "2",
                ["SigningCertURL"] = "https://sns.ap-southeast-1.amazonaws.com/SimpleNotificationService-test.pem",
            };
            var toSign = EmailWebhookService.SnsStringToSign(JsonSerializer.SerializeToElement(fields));
            var sig = _f.Sns.Key.SignData(Encoding.UTF8.GetBytes(toSign + (badSignature ? "x" : "")), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            fields["Signature"] = Convert.ToBase64String(sig);
            return new HttpRequestMessage(HttpMethod.Post, "/api/public/email-events/ses") { Content = new StringContent(JsonSerializer.Serialize(fields), Encoding.UTF8, "text/plain") };
        }

        var anon = _f.CreateClient();
        (await anon.SendAsync(Sns("arn:aws:sns:ap-southeast-1:999999999999:other"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anon.SendAsync(Sns(topic, badSignature: true))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Json(await anon.SendAsync(Sns(topic)))).GetProperty("applied").GetInt32().Should().Be(1);
        await using var c = await _f.OpenAsync();
        (await c.ExecuteScalarAsync<string>("SELECT Reason FROM mkt.EmailSuppressions WHERE Email=@to", new { to })).Should().Be("COMPLAINT");
        (await c.ExecuteScalarAsync<DateTime?>("SELECT ComplainedAt FROM mkt.MessageDeliveryLogs WHERE Id=@logId", new { logId })).Should().NotBeNull();
    }

    [Fact]
    public async Task Designed_template_generates_html_and_text_and_can_be_test_sent()
    {
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var code = "DSG_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var design = new
        {
            version = 1,
            blocks = new object[]
            {
                new { type = "header", title = "Bản tin" },
                new { type = "text", text = "Chào **{{fullName}}**," },
                new { type = "button", label = "Xem demo", href = "https://xflow.vn/demo" },
            }
        };
        var noFooter = await Json(await mm.PostAsJsonAsync("/api/v1/message-templates", new { code, channel = "EMAIL", purpose = "MARKETING", language = "vi", name = "Bản tin", subject = "Tin {{fullName}}", design }), HttpStatusCode.BadRequest);
        noFooter.GetProperty("errors").TryGetProperty("design.footer", out _).Should().BeTrue();

        var full = new { version = 1, blocks = design.blocks.Append(new { type = "footer", text = "xFlow AI" }).ToArray() };
        var preview = await Json(await mm.PostAsJsonAsync("/api/v1/email/designer/render", new { design = full, language = "vi" }));
        preview.GetProperty("html").GetString().Should().Contain("{{unsubscribeUrl}}");

        var t = await Json(await mm.PostAsJsonAsync("/api/v1/message-templates", new { code, channel = "EMAIL", purpose = "MARKETING", language = "vi", name = "Bản tin", subject = "Tin {{fullName}}", body = "<p>ignored</p>", design = full }), HttpStatusCode.Created);
        t.GetProperty("body").GetString().Should().Contain("<strong>{{fullName}}</strong>").And.NotContain("ignored");
        t.GetProperty("textBody").GetString().Should().Contain("Xem demo: https://xflow.vn/demo");
        t.GetProperty("designJson").GetString().Should().Contain("\"footer\"");

        var id = t.GetProperty("id").GetInt64();
        var res = await Json(await mm.PostAsJsonAsync($"/api/v1/email/templates/{id}/test-send", new { recipient = "tester@kh.vn", context = new { fullName = "Lan <b>" } }));
        res.GetProperty("status").GetString().Should().Be("SENT");
        var mail = _f.Email.Sent.Last(e => e.To == "tester@kh.vn");
        mail.Subject.Should().Be("[TEST] Tin Lan <b>");
        mail.HtmlBody.Should().Contain("<strong>Lan &lt;b&gt;</strong>");
        mail.TextBody.Should().Contain("Chào Lan <b>,");
    }

    [Fact]
    public async Task Ai_content_reports_missing_configuration_then_uses_the_model_and_the_budget_ledger()
    {
        var (_, mm) = await _f.LoginAsAsync("MARKETING_MANAGER");
        var admin = await AdminAsync();
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("DELETE FROM core.Settings WHERE [Key]='ai'");
        (await Json(await mm.GetAsync("/api/v1/email/ai/status"))).GetProperty("configured").GetBoolean().Should().BeFalse();
        (await Json(await mm.PostAsJsonAsync("/api/v1/email/ai/compose", new { action = "GENERATE", language = "vi", brief = "Mời demo HrOnline" }), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be("ai_not_configured");

        await Json(await admin.PutAsJsonAsync("/api/v1/messaging/providers/ai", new Dictionary<string, string?> { ["apiKey"] = "sk-ant-test" }));
        (await mm.PostAsJsonAsync("/api/v1/email/ai/compose", new { action = "GENERATE", language = "vi" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var gen = await Json(await mm.PostAsJsonAsync("/api/v1/email/ai/compose", new { action = "GENERATE", language = "vi", brief = "Mời demo HrOnline", productLine = "HRONLINE", purpose = "MARKETING" }));
        gen.GetProperty("subject").GetString().Should().Be("Mời {{fullName}} dùng thử");
        gen.GetProperty("texts").GetArrayLength().Should().Be(2);

        var tr = await Json(await mm.PostAsJsonAsync("/api/v1/email/ai/compose", new { action = "TRANSLATE", language = "vi", subject = "Chào {{fullName}}", texts = new[] { "Xin chào", "Hẹn gặp lại" } }));
        tr.GetProperty("language").GetString().Should().Be("en");
        tr.GetProperty("texts").EnumerateArray().Select(x => x.GetString()).Should().Equal("AI: Xin chào", "AI: Hẹn gặp lại");
        _f.Ai.Requests.Last().Prompt.Should().Contain("to English");

        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM ai.UsageLedger WHERE Source='EMAIL_TEMPLATE'")).Should().BeGreaterOrEqualTo(2);
    }

    [Fact]
    public async Task Spec_example_templates_are_seeded_in_vi_and_en_from_their_design()
    {
        await using var c = await _f.OpenAsync();
        var rows = (await c.QueryAsync<(string Code, string Language, string Body, string DesignJson, string TextBody)>(@"SELECT Code, Language, Body, DesignJson, TextBody
FROM mkt.MessageTemplates WHERE Code IN ('PRODUCT_INTRO_HRONLINE','PRODUCT_INTRO_CONBASE','PRODUCT_INTRO_LANDCORE','DEMO_INVITATION','CONSULTATION_REMINDER',
 'CONTRACT_SIGN_REMINDER','PAYMENT_REMINDER','IMPLEMENTATION_GUIDE','POST_ACCEPTANCE_CARE') AND IsDeleted=0")).ToList();
        rows.Should().HaveCount(18);
        foreach (var r in rows)
        {
            var rendered = EmailDesigner.Render(JsonDocument.Parse(r.DesignJson).RootElement, r.Language);
            rendered.Html.Should().Be(r.Body, $"{r.Code}/{r.Language} body must be the designer output");
            rendered.Text.Should().Be(r.TextBody);
        }
    }

    // ------------------------------------------------------------------ helpers
    private static async Task<string> MarketingTemplateAsync(HttpClient admin)
    {
        var code = "MKT_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var res = await admin.PostAsJsonAsync("/api/v1/message-templates", new
        {
            code, channel = "EMAIL", purpose = "MARKETING", language = "vi", name = "Tin", subject = "Tin {{fullName}}", body = "<p>Chào {{fullName}}</p>"
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return code;
    }

    private async Task ConsentAsync(string email)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("INSERT INTO crm.Leads (FullName, Email, NormalizedEmail, MarketingConsent) VALUES (N'Lê Hoa', @email, @email, 1)", new { email });
    }

    private async Task<SendResult> SendAsync(string template, string to, string purpose, string? dedupe = null)
    {
        await using var scope = _f.AutomationScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageService>().SendAsync(new OutboundMessage("EMAIL", purpose, to, template, "vi",
            new Dictionary<string, object?> { ["fullName"] = "Lê Hoa", ["productName"] = "HrOnline", ["requestTypeLabel"] = "demo", ["leadCode"] = "LD1" }, DedupeKey: dedupe));
    }
}

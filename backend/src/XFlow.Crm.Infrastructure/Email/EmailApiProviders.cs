using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MimeKit;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Messaging;

namespace XFlow.Crm.Infrastructure.Email;

public static class EmailProviders
{
    public const string Smtp = "SMTP", SendGrid = "SENDGRID", Ses = "SES", Mailgun = "MAILGUN";
    public static readonly string[] All = { Smtp, SendGrid, Ses, Mailgun };
    /// <summary>Custom argument / tag / user variable carrying the delivery log id through the provider to its webhooks.</summary>
    public const string LogIdArg = "xflow_id";
    public const string HttpClientName = "email-api";
}

/// <summary>A DNS record a provider asks for (DKIM keys, return-path CNAME ...), as returned by its domain API.</summary>
public sealed record ProviderDnsRecord(string Purpose, string RecordType, string Host, string Value, bool Required);

public sealed record ProviderDomainSetup(string ProviderDomainId, IReadOnlyList<ProviderDnsRecord> Records, bool Verified);

/// <summary>An email API provider: sending plus domain authentication at the provider.</summary>
public interface IEmailApiProvider
{
    string Code { get; }
    ProviderSchema Schema { get; }
    /// <summary>Sends; <see cref="EmailEnvelope.FromEmail"/> is already resolved.</summary>
    Task<ProviderSendResult> SendAsync(EmailEnvelope email, CancellationToken ct);
    /// <summary>Creates (or reads, when it exists) the domain at the provider and returns the DNS records it requires.</summary>
    Task<ProviderDomainSetup> SetupDomainAsync(string domain, CancellationToken ct);
    /// <summary>Asks the provider to (re)validate the domain; true when the provider accepts it for sending.</summary>
    Task<bool> CheckDomainAsync(string domain, string? providerDomainId, CancellationToken ct);
}

/// <summary>Builds the MIME message shared by SMTP and the SES raw API.</summary>
public static class EmailMime
{
    public static MimeMessage Build(EmailEnvelope email, string fromEmail, string? fromName, string? replyTo)
    {
        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(fromName ?? "", fromEmail));
        msg.To.Add(new MailboxAddress(email.ToName ?? "", email.To));
        if (!string.IsNullOrWhiteSpace(replyTo)) msg.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        msg.Subject = email.Subject;
        foreach (var h in email.Headers) msg.Headers.Add(h.Key, h.Value);
        var builder = new BodyBuilder { HtmlBody = email.HtmlBody, TextBody = email.TextBody ?? HtmlToText(email.HtmlBody) };
        foreach (var a in email.Attachments ?? Array.Empty<EmailAttachment>())
            builder.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
        msg.Body = builder.ToMessageBody();
        return msg;
    }

    public static string HtmlToText(string html)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(html, "<(style|head)[^>]*>.*?</\\1>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        t = System.Text.RegularExpressions.Regex.Replace(t, "<(br|/p|/div|/li|/tr|/h[1-6])[^>]*>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        t = System.Text.RegularExpressions.Regex.Replace(t, "<[^>]+>", "");
        t = System.Text.RegularExpressions.Regex.Replace(WebUtility.HtmlDecode(t), "[ \t]+\n", "\n");
        return System.Text.RegularExpressions.Regex.Replace(t, "\n{3,}", "\n\n").Trim();
    }
}

/// <summary>Shared HTTP plumbing: provider error bodies go to the log only (never echoed to the client).</summary>
public abstract class EmailApiProviderBase : IEmailApiProvider
{
    protected readonly IProviderSettingsStore Settings;
    protected readonly IHttpClientFactory Http;
    protected readonly ILogger Log;
    protected EmailApiProviderBase(IProviderSettingsStore settings, IHttpClientFactory http, ILogger log) { Settings = settings; Http = http; Log = log; }

    public abstract string Code { get; }
    public abstract ProviderSchema Schema { get; }
    public abstract Task<ProviderSendResult> SendAsync(EmailEnvelope email, CancellationToken ct);
    public abstract Task<ProviderDomainSetup> SetupDomainAsync(string domain, CancellationToken ct);
    public abstract Task<bool> CheckDomainAsync(string domain, string? providerDomainId, CancellationToken ct);

    protected async Task<IReadOnlyDictionary<string, string?>> ConfiguredAsync(CancellationToken ct)
    {
        var s = await Settings.GetAsync(Schema, ct);
        if (!Schema.IsConfigured(s)) throw new ProviderNotConfiguredException($"Email provider {Code} is not configured");
        return s;
    }

    protected async Task<(HttpStatusCode Status, string Body, HttpResponseHeaders Headers)> SendHttpAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await Http.CreateClient(EmailProviders.HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        return (res.StatusCode, body, res.Headers);
    }

    /// <summary>4xx (except 408/429) = definitive rejection; other failures are transient (retried by the caller's policy).</summary>
    protected Exception Failure(string operation, HttpStatusCode status, string body)
    {
        Log.LogWarning("{Provider} {Operation} HTTP {Status}: {Body}", Code, operation, (int)status, body.Length > 1000 ? body[..1000] : body);
        var code = (int)status;
        return code is >= 400 and < 500 and not 408 and not 429
            ? new ProviderRejectedException($"{Code} {operation}: HTTP {code}")
            : new HttpRequestException($"{Code} {operation}: HTTP {code}", null, status);
    }

    protected static JsonElement Json(string body)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return doc.RootElement.Clone();
    }

    protected static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>SendGrid v3: POST /v3/mail/send (202 + X-Message-Id); domain authentication via /v3/whitelabel/domains.</summary>
public sealed class SendGridEmailProvider : EmailApiProviderBase
{
    public SendGridEmailProvider(IProviderSettingsStore s, IHttpClientFactory h, ILogger<SendGridEmailProvider> l) : base(s, h, l) { }
    public override string Code => EmailProviders.SendGrid;
    public override ProviderSchema Schema => ProviderSchemas.EmailSendGrid;

    private static HttpRequestMessage Request(HttpMethod m, IReadOnlyDictionary<string, string?> s, string path, object? body = null)
    {
        var req = new HttpRequestMessage(m, $"{s["baseUrl"]!.TrimEnd('/')}{path}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s["apiKey"]);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return req;
    }

    public override async Task<ProviderSendResult> SendAsync(EmailEnvelope e, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        var personalization = new Dictionary<string, object?>
        {
            ["to"] = new[] { e.ToName is null ? (object)new { email = e.To } : new { email = e.To, name = e.ToName } },
        };
        if (e.DeliveryLogId is { } id) personalization["custom_args"] = new Dictionary<string, string> { [EmailProviders.LogIdArg] = id.ToString() };
        var body = new Dictionary<string, object?>
        {
            ["personalizations"] = new[] { personalization },
            ["from"] = e.FromName is null ? new { email = e.FromEmail } : new { email = e.FromEmail, name = e.FromName },
            ["subject"] = e.Subject,
            ["content"] = new[]
            {
                new { type = "text/plain", value = e.TextBody ?? EmailMime.HtmlToText(e.HtmlBody) },
                new { type = "text/html", value = e.HtmlBody },
            },
        };
        if (!string.IsNullOrWhiteSpace(e.ReplyTo)) body["reply_to"] = new { email = e.ReplyTo };
        if (e.Headers.Count > 0) body["headers"] = e.Headers;
        if (e.Attachments is { Count: > 0 } att)
            body["attachments"] = att.Select(a => new { content = Convert.ToBase64String(a.Content), filename = a.FileName, type = a.ContentType, disposition = "attachment" }).ToArray();
        using var req = Request(HttpMethod.Post, s, "/v3/mail/send", body);
        var (status, resBody, headers) = await SendHttpAsync(req, ct);
        if ((int)status is < 200 or >= 300) throw Failure("mail/send", status, resBody);
        var msgId = headers.TryGetValues("X-Message-Id", out var v) ? v.FirstOrDefault() : null;
        return new ProviderSendResult(Code, msgId);
    }

    public override async Task<ProviderDomainSetup> SetupDomainAsync(string domain, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        using (var find = Request(HttpMethod.Get, s, $"/v3/whitelabel/domains?domain={Uri.EscapeDataString(domain)}&limit=50"))
        {
            var (st, b, _) = await SendHttpAsync(find, ct);
            if ((int)st is < 200 or >= 300) throw Failure("whitelabel/domains", st, b);
            var list = Json(b);
            if (list.ValueKind == JsonValueKind.Array)
                foreach (var d in list.EnumerateArray())
                    if (string.Equals(Str(d, "domain"), domain, StringComparison.OrdinalIgnoreCase))
                        return Parse(d);
        }
        using var create = Request(HttpMethod.Post, s, "/v3/whitelabel/domains", new { domain, automatic_security = true });
        var (status, body, _) = await SendHttpAsync(create, ct);
        if ((int)status is < 200 or >= 300) throw Failure("whitelabel/domains create", status, body);
        return Parse(Json(body));
    }

    private static ProviderDomainSetup Parse(JsonElement d)
    {
        var records = new List<ProviderDnsRecord>();
        if (d.TryGetProperty("dns", out var dns) && dns.ValueKind == JsonValueKind.Object)
            foreach (var p in dns.EnumerateObject())
            {
                var host = Str(p.Value, "host"); var data = Str(p.Value, "data"); var type = Str(p.Value, "type")?.ToUpperInvariant();
                if (host is null || data is null || type is not ("CNAME" or "TXT" or "MX")) continue;
                var purpose = p.Name.StartsWith("dkim", StringComparison.OrdinalIgnoreCase) ? "DKIM" : p.Name == "mail_cname" ? "RETURN_PATH" : "VERIFICATION";
                records.Add(new ProviderDnsRecord(purpose, type, host, data, true));
            }
        var id = d.TryGetProperty("id", out var idv) ? idv.GetRawText() : "";
        var valid = d.TryGetProperty("valid", out var v) && v.ValueKind == JsonValueKind.True;
        return new ProviderDomainSetup(id, records, valid);
    }

    public override async Task<bool> CheckDomainAsync(string domain, string? providerDomainId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(providerDomainId)) return false;
        var s = await ConfiguredAsync(ct);
        using var req = Request(HttpMethod.Post, s, $"/v3/whitelabel/domains/{Uri.EscapeDataString(providerDomainId)}/validate");
        var (status, body, _) = await SendHttpAsync(req, ct);
        if ((int)status is < 200 or >= 300) throw Failure("whitelabel/domains validate", status, body);
        return Json(body).TryGetProperty("valid", out var v) && v.ValueKind == JsonValueKind.True;
    }
}

/// <summary>
/// Amazon SES v2 (https://email.{region}.amazonaws.com): POST /v2/email/outbound-emails with a raw MIME message (keeps attachments and
/// List-Unsubscribe headers), EmailTags xflow_id; domain identities via /v2/email/identities (Easy DKIM tokens → 3 CNAME records).
/// </summary>
public sealed class SesEmailProvider : EmailApiProviderBase
{
    private readonly IClock _clock;
    public SesEmailProvider(IProviderSettingsStore s, IHttpClientFactory h, ILogger<SesEmailProvider> l, IClock clock) : base(s, h, l) { _clock = clock; }
    public override string Code => EmailProviders.Ses;
    public override ProviderSchema Schema => ProviderSchemas.EmailSes;

    private HttpRequestMessage Request(HttpMethod m, IReadOnlyDictionary<string, string?> s, string path, object? body = null)
    {
        var region = s["region"]!;
        var req = new HttpRequestMessage(m, $"https://email.{region}.amazonaws.com{path}");
        var bytes = body is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body));
        if (body is not null) req.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
        AwsSigV4.Sign(req, bytes, s["accessKeyId"]!, s["secretAccessKey"]!, region, "ses", _clock.UtcNow);
        return req;
    }

    public override async Task<ProviderSendResult> SendAsync(EmailEnvelope e, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        var mime = EmailMime.Build(e, e.FromEmail!, e.FromName, e.ReplyTo);
        using var ms = new MemoryStream();
        await mime.WriteToAsync(ms, ct);
        var body = new Dictionary<string, object?>
        {
            ["FromEmailAddress"] = mime.From.ToString(),
            ["Destination"] = new { ToAddresses = new[] { e.To } },
            ["Content"] = new { Raw = new { Data = Convert.ToBase64String(ms.ToArray()) } },
        };
        if (!string.IsNullOrWhiteSpace(s["configurationSet"])) body["ConfigurationSetName"] = s["configurationSet"];
        if (e.DeliveryLogId is { } id) body["EmailTags"] = new[] { new { Name = EmailProviders.LogIdArg, Value = id.ToString() } };
        using var req = Request(HttpMethod.Post, s, "/v2/email/outbound-emails", body);
        var (status, resBody, _) = await SendHttpAsync(req, ct);
        if ((int)status is < 200 or >= 300) throw Failure("SendEmail", status, resBody);
        return new ProviderSendResult(Code, Str(Json(resBody), "MessageId"));
    }

    public override async Task<ProviderDomainSetup> SetupDomainAsync(string domain, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        using (var get = Request(HttpMethod.Get, s, $"/v2/email/identities/{Uri.EscapeDataString(domain)}"))
        {
            var (st, b, _) = await SendHttpAsync(get, ct);
            if ((int)st is >= 200 and < 300) return Parse(domain, Json(b));
            if (st != HttpStatusCode.NotFound) throw Failure("GetEmailIdentity", st, b);
        }
        using var create = Request(HttpMethod.Post, s, "/v2/email/identities", new { EmailIdentity = domain });
        var (status, body, _) = await SendHttpAsync(create, ct);
        if ((int)status is < 200 or >= 300) throw Failure("CreateEmailIdentity", status, body);
        return Parse(domain, Json(body));
    }

    private static ProviderDomainSetup Parse(string domain, JsonElement r)
    {
        var records = new List<ProviderDnsRecord>();
        if (r.TryGetProperty("DkimAttributes", out var dkim) && dkim.TryGetProperty("Tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Array)
            foreach (var t in tokens.EnumerateArray().Select(x => x.GetString()).OfType<string>())
                records.Add(new ProviderDnsRecord("DKIM", "CNAME", $"{t}._domainkey.{domain}", $"{t}.dkim.amazonses.com", true));
        var verified = r.TryGetProperty("VerifiedForSendingStatus", out var v) && v.ValueKind == JsonValueKind.True;
        return new ProviderDomainSetup(domain, records, verified);
    }

    public override async Task<bool> CheckDomainAsync(string domain, string? providerDomainId, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        using var get = Request(HttpMethod.Get, s, $"/v2/email/identities/{Uri.EscapeDataString(providerDomainId ?? domain)}");
        var (st, b, _) = await SendHttpAsync(get, ct);
        if (st == HttpStatusCode.NotFound) return false;
        if ((int)st is < 200 or >= 300) throw Failure("GetEmailIdentity", st, b);
        return Parse(domain, Json(b)).Verified;
    }
}

/// <summary>Mailgun: POST /v3/{domain}/messages (multipart form, Basic api:key, v:xflow_id); domains via /v4/domains.</summary>
public sealed class MailgunEmailProvider : EmailApiProviderBase
{
    public MailgunEmailProvider(IProviderSettingsStore s, IHttpClientFactory h, ILogger<MailgunEmailProvider> l) : base(s, h, l) { }
    public override string Code => EmailProviders.Mailgun;
    public override ProviderSchema Schema => ProviderSchemas.EmailMailgun;

    private static HttpRequestMessage Request(HttpMethod m, IReadOnlyDictionary<string, string?> s, string path, HttpContent? content = null)
    {
        var req = new HttpRequestMessage(m, $"{s["baseUrl"]!.TrimEnd('/')}{path}") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("api:" + s["apiKey"])));
        return req;
    }

    public override async Task<ProviderSendResult> SendAsync(EmailEnvelope e, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        var from = e.FromEmail ?? throw new ProviderNotConfiguredException("No sender address for Mailgun");
        var domain = from[(from.IndexOf('@') + 1)..];
        var form = new MultipartFormDataContent();
        void Add(string k, string? v) { if (v is not null) form.Add(new StringContent(v, Encoding.UTF8), k); }
        Add("from", e.FromName is null ? e.FromEmail : new MailboxAddress(e.FromName, e.FromEmail).ToString());
        Add("to", e.ToName is null ? e.To : new MailboxAddress(e.ToName, e.To).ToString());
        Add("subject", e.Subject);
        Add("html", e.HtmlBody);
        Add("text", e.TextBody ?? EmailMime.HtmlToText(e.HtmlBody));
        if (!string.IsNullOrWhiteSpace(e.ReplyTo)) Add("h:Reply-To", e.ReplyTo);
        foreach (var h in e.Headers) Add("h:" + h.Key, h.Value);
        if (e.DeliveryLogId is { } id) Add("v:" + EmailProviders.LogIdArg, id.ToString());
        foreach (var a in e.Attachments ?? Array.Empty<EmailAttachment>())
        {
            var file = new ByteArrayContent(a.Content);
            file.Headers.ContentType = MediaTypeHeaderValue.Parse(a.ContentType);
            form.Add(file, "attachment", a.FileName);
        }
        using var req = Request(HttpMethod.Post, s, $"/v3/{Uri.EscapeDataString(domain)}/messages", form);
        var (status, body, _) = await SendHttpAsync(req, ct);
        if ((int)status is < 200 or >= 300) throw Failure("messages", status, body);
        return new ProviderSendResult(Code, Str(Json(body), "id")?.Trim('<', '>'));
    }

    public override async Task<ProviderDomainSetup> SetupDomainAsync(string domain, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        using (var get = Request(HttpMethod.Get, s, $"/v4/domains/{Uri.EscapeDataString(domain)}"))
        {
            var (st, b, _) = await SendHttpAsync(get, ct);
            if ((int)st is >= 200 and < 300) return Parse(domain, Json(b));
            if (st != HttpStatusCode.NotFound) throw Failure("domains get", st, b);
        }
        using var create = Request(HttpMethod.Post, s, "/v4/domains", new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = domain }));
        var (status, body, _) = await SendHttpAsync(create, ct);
        if ((int)status is < 200 or >= 300) throw Failure("domains create", status, body);
        return Parse(domain, Json(body));
    }

    private static ProviderDomainSetup Parse(string domain, JsonElement r)
    {
        var records = new List<ProviderDnsRecord>();
        if (r.TryGetProperty("sending_dns_records", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var x in list.EnumerateArray())
            {
                var type = Str(x, "record_type")?.ToUpperInvariant(); var name = Str(x, "name"); var value = Str(x, "value");
                if (type is not ("TXT" or "CNAME" or "MX") || name is null || value is null) continue;
                var purpose = type == "CNAME" ? "TRACKING"
                    : value.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase) ? "SPF"
                    : name.Contains("._domainkey.", StringComparison.OrdinalIgnoreCase) ? "DKIM" : "VERIFICATION";
                records.Add(new ProviderDnsRecord(purpose, type, name, value, purpose != "TRACKING"));
            }
        var state = r.TryGetProperty("domain", out var d) ? Str(d, "state") : null;
        return new ProviderDomainSetup(domain, records, string.Equals(state, "active", StringComparison.OrdinalIgnoreCase));
    }

    public override async Task<bool> CheckDomainAsync(string domain, string? providerDomainId, CancellationToken ct)
    {
        var s = await ConfiguredAsync(ct);
        using var req = Request(HttpMethod.Put, s, $"/v4/domains/{Uri.EscapeDataString(providerDomainId ?? domain)}/verify");
        var (status, body, _) = await SendHttpAsync(req, ct);
        if (status == HttpStatusCode.NotFound) return false;
        if ((int)status is < 200 or >= 300) throw Failure("domains verify", status, body);
        return Parse(domain, Json(body)).Verified;
    }
}

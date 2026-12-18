using System.Net.Http.Json;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using XFlow.Crm.Core.Messaging;

namespace XFlow.Crm.Infrastructure.Messaging;

/// <summary>SMTP via MailKit. Settings: core.Settings key messaging.email (password encrypted).</summary>
public sealed class SmtpEmailProvider : IEmailProvider
{
    private readonly IProviderSettingsStore _settings;
    public SmtpEmailProvider(IProviderSettingsStore settings) => _settings = settings;

    public async Task<ProviderSendResult> SendAsync(EmailEnvelope email, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Email, ct);
        if (!ProviderSchemas.Email.IsConfigured(s)) throw new ProviderNotConfiguredException("Email (SMTP) provider is not configured");

        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(s["fromName"] ?? "", s["fromEmail"]!));
        msg.To.Add(new MailboxAddress(email.ToName ?? "", email.To));
        if (!string.IsNullOrWhiteSpace(s["replyTo"])) msg.ReplyTo.Add(MailboxAddress.Parse(s["replyTo"]!));
        msg.Subject = email.Subject;
        foreach (var h in email.Headers) msg.Headers.Add(h.Key, h.Value);
        msg.Body = new BodyBuilder { HtmlBody = email.HtmlBody, TextBody = HtmlToText(email.HtmlBody) }.ToMessageBody();

        var security = (s["security"] ?? "AUTO") switch
        {
            "NONE" => SecureSocketOptions.None, "SSL" => SecureSocketOptions.SslOnConnect,
            "STARTTLS" => SecureSocketOptions.StartTls, _ => SecureSocketOptions.Auto
        };
        using var client = new SmtpClient { Timeout = 30_000 };
        try
        {
            await client.ConnectAsync(s["host"]!, int.Parse(s["port"]!), security, ct);
            if (!string.IsNullOrWhiteSpace(s["username"])) await client.AuthenticateAsync(s["username"]!, s["password"] ?? "", ct);
            var response = await client.SendAsync(new MailKit.SendRequest(msg), ct);
            await client.DisconnectAsync(true, ct);
            if (response.AcceptedRecipients.Count == 0) throw new ProviderRejectedException("SMTP server rejected the recipient");
            return new ProviderSendResult("SMTP", msg.MessageId ?? response.ResponseText);
        }
        catch (SmtpCommandException ex) when (ex.ErrorCode is SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.SenderNotAccepted
                                              || (int)ex.StatusCode >= 500)
        {
            throw new ProviderRejectedException($"SMTP rejected the message: {ex.StatusCode} {ex.Message}");
        }
        catch (AuthenticationException ex)
        {
            throw new ProviderRejectedException("SMTP authentication failed: " + ex.Message);
        }
    }

    private static string HtmlToText(string html)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(html, "<(br|/p|/div|/li)[^>]*>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        t = System.Text.RegularExpressions.Regex.Replace(t, "<[^>]+>", "");
        return System.Net.WebUtility.HtmlDecode(t).Trim();
    }
}

/// <summary>
/// Zalo OA ZNS (Zalo Notification Service) via the official HTTP API:
/// POST {apiUrl} (default https://business.openapi.zalo.me/message/template), header access_token,
/// body {phone:"84xxxxxxxxx", template_id, template_data:{...}, tracking_id}. Response error=0 means accepted.
/// </summary>
public sealed class ZaloZnsProvider : IZaloProvider
{
    public const string HttpClientName = "zalo-zns";
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;
    public ZaloZnsProvider(IProviderSettingsStore settings, IHttpClientFactory http) { _settings = settings; _http = http; }

    public async Task<ProviderSendResult> SendAsync(ZaloEnvelope m, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        if (!ProviderSchemas.Zalo.IsConfigured(s)) throw new ProviderNotConfiguredException("Zalo OA (ZNS) provider is not configured");
        using var req = new HttpRequestMessage(HttpMethod.Post, s["apiUrl"])
        {
            Content = JsonContent.Create(new { phone = m.Phone, template_id = m.TemplateId, template_data = m.TemplateData, tracking_id = m.TrackingId })
        };
        req.Headers.Add("access_token", s["accessToken"]);
        using var res = await _http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Zalo ZNS HTTP {(int)res.StatusCode}: {Trim(body)}");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var error = root.TryGetProperty("error", out var e) && e.TryGetInt32(out var code) ? code : -1;
        if (error != 0)
            throw new ProviderRejectedException($"Zalo ZNS error {error}: {(root.TryGetProperty("message", out var msg) ? msg.GetString() : Trim(body))}");
        var msgId = root.TryGetProperty("data", out var data) && data.TryGetProperty("msg_id", out var id) ? id.GetString() : null;
        return new ProviderSendResult("ZALO_ZNS", msgId);
    }

    private static string Trim(string s) => s.Length > 500 ? s[..500] : s;
}

/// <summary>
/// eSMS.vn brandname SMS (SendMultipleMessage_V4_post_json). Settings messaging.sms: apiKey, secretKey (encrypted), brandname,
/// smsType (2 = brandname customer care), dailyLimit. CodeResult "100" means accepted.
/// </summary>
public sealed class EsmsSmsProvider : ISmsProvider
{
    public const string HttpClientName = "esms";
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;
    public EsmsSmsProvider(IProviderSettingsStore settings, IHttpClientFactory http) { _settings = settings; _http = http; }

    public async Task<int?> GetDailyLimitAsync(CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Sms, ct);
        return int.TryParse(s["dailyLimit"], out var l) ? l : null;
    }

    public async Task<ProviderSendResult> SendAsync(SmsEnvelope m, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Sms, ct);
        if (!ProviderSchemas.Sms.IsConfigured(s)) throw new ProviderNotConfiguredException("SMS (eSMS.vn) provider is not configured");
        var localPhone = m.Phone.StartsWith("84") ? "0" + m.Phone[2..] : m.Phone;
        var payload = new
        {
            ApiKey = s["apiKey"], SecretKey = s["secretKey"], Content = m.Text, Phone = localPhone, Brandname = s["brandname"],
            SmsType = s["smsType"] ?? "2", IsUnicode = m.Text.Any(c => c > 127) ? "1" : "0", RequestId = m.RequestId
        };
        using var res = await _http.CreateClient(HttpClientName).PostAsJsonAsync(s["apiUrl"], payload, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"eSMS HTTP {(int)res.StatusCode}");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var code = root.TryGetProperty("CodeResult", out var c) ? (c.ValueKind == JsonValueKind.String ? c.GetString() : c.GetRawText()) : null;
        if (code != "100")
            throw new ProviderRejectedException($"eSMS error {code}: {(root.TryGetProperty("ErrorMessage", out var em) ? em.GetString() : "unknown")}");
        return new ProviderSendResult("ESMS", root.TryGetProperty("SMSID", out var id) ? id.GetString() : null);
    }
}

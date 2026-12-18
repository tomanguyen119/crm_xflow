using System.Net.Http.Json;
using System.Text.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Messaging;

/// <summary>SMTP via MailKit. Settings: core.Settings key messaging.email (password encrypted).
/// The host must resolve to a public address (checked when connecting) or to a private address allowlisted for SMTP in
/// Network:PrivateAllowlist (on-premise relay). The legacy switch Messaging:AllowPrivateSmtpHosts=true (any host) is honoured only in Development/Testing; elsewhere the API refuses to start with it. Error messages never contain the server's response text; details go to the server log.</summary>
public sealed class SmtpEmailProvider : IEmailProvider
{
    private readonly IProviderSettingsStore _settings;
    private readonly MessagingOptions _options;
    private readonly ILogger<SmtpEmailProvider> _log;
    private readonly PrivateNetworkAllowlist _allowlist;
    public SmtpEmailProvider(IProviderSettingsStore settings, MessagingOptions options, ILogger<SmtpEmailProvider> log, PrivateNetworkAllowlist? allowlist = null)
    {
        _settings = settings; _options = options; _log = log; _allowlist = allowlist ?? PrivateNetworkAllowlist.Empty;
    }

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
        var builder = new BodyBuilder { HtmlBody = email.HtmlBody, TextBody = HtmlToText(email.HtmlBody) };
        foreach (var a in email.Attachments ?? Array.Empty<EmailAttachment>())
            builder.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
        msg.Body = builder.ToMessageBody();

        var security = (s["security"] ?? "AUTO") switch
        {
            "NONE" => SecureSocketOptions.None, "SSL" => SecureSocketOptions.SslOnConnect,
            "STARTTLS" => SecureSocketOptions.StartTls, _ => SecureSocketOptions.Auto
        };
        var host = s["host"]!.Trim();
        var port = int.Parse(s["port"]!);
        using var client = new SmtpClient { Timeout = 30_000 };
        try
        {
            if (_options.AllowPrivateSmtpHosts) await client.ConnectAsync(host, port, security, ct);
            else
            {
                var addresses = await PublicNetworkGuard.ResolveAllowedAsync(host, NetworkPurposes.Smtp, _allowlist, ct);
                if (addresses is null)
                {
                    _log.LogWarning("SMTP host {Host} does not resolve to a public address or a private address allowlisted for SMTP; connection refused", host);
                    throw new ProviderNotConfiguredException(
                        "SMTP host does not resolve to a public address (allowlist an on-premise relay in Network:PrivateAllowlist with purpose SMTP)");
                }
                var socket = await PublicNetworkGuard.ConnectAsync(addresses, port, ct);
                await client.ConnectAsync(socket, host, port, security, ct);
            }
            if (!string.IsNullOrWhiteSpace(s["username"])) await client.AuthenticateAsync(s["username"]!, s["password"] ?? "", ct);
            var response = await client.SendAsync(new MailKit.SendRequest(msg), ct);
            await client.DisconnectAsync(true, ct);
            if (response.AcceptedRecipients.Count == 0) throw new ProviderRejectedException("SMTP server rejected the recipient");
            return new ProviderSendResult("SMTP", msg.MessageId ?? response.ResponseText);
        }
        catch (SmtpCommandException ex) when (ex.ErrorCode is SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.SenderNotAccepted
                                              || (int)ex.StatusCode >= 500)
        {
            _log.LogWarning(ex, "SMTP server {Host} rejected the message: {StatusCode} {Response}", host, ex.StatusCode, ex.Message);
            throw new ProviderRejectedException($"SMTP rejected the message (status {(int)ex.StatusCode})");
        }
        catch (AuthenticationException ex)
        {
            _log.LogWarning(ex, "SMTP authentication failed on {Host}", host);
            throw new ProviderRejectedException("SMTP authentication failed");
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
    private readonly ILogger<ZaloZnsProvider> _log;
    private readonly ZaloSms.IZaloAccessTokenSource? _tokens;
    private readonly ZaloSms.ZnsTemplateValidator? _validator;
    /// <param name="tokens">Connected OA token (OAuth, refreshed automatically); without it only the manual accessToken setting is used.</param>
    /// <param name="validator">Send-time check of the data against the synced ZNS template.</param>
    public ZaloZnsProvider(IProviderSettingsStore settings, IHttpClientFactory http, ILogger<ZaloZnsProvider> log,
        ZaloSms.IZaloAccessTokenSource? tokens = null, ZaloSms.ZnsTemplateValidator? validator = null)
    {
        _settings = settings; _http = http; _log = log; _tokens = tokens; _validator = validator;
    }

    public async Task<ProviderSendResult> SendAsync(ZaloEnvelope m, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        string token;
        if (_tokens is not null) token = await _tokens.GetAccessTokenAsync(ct);
        else if (!string.IsNullOrWhiteSpace(s["accessToken"])) token = s["accessToken"]!;
        else throw new ProviderNotConfiguredException("Zalo OA (ZNS) provider is not configured");
        if (_validator is not null) await _validator.ValidateForSendAsync(m.TemplateId, m.TemplateData, ct);
        using var req = new HttpRequestMessage(HttpMethod.Post, s["apiUrl"])
        {
            Content = JsonContent.Create(new { phone = m.Phone, template_id = m.TemplateId, template_data = m.TemplateData, tracking_id = m.TrackingId })
        };
        req.Headers.Add("access_token", token);
        using var res = await _http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            _log.LogWarning("Zalo ZNS HTTP {Status} from {Host}: {Body}", (int)res.StatusCode, req.RequestUri?.Host, Trim(body));
            throw new HttpRequestException($"Zalo ZNS HTTP {(int)res.StatusCode}", null, res.StatusCode);
        }
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(body);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            _log.LogWarning("Zalo ZNS returned a non-JSON response from {Host}: {Body}", req.RequestUri?.Host, Trim(body));
            throw new ProviderRejectedException("Zalo ZNS returned an unexpected response");
        }
        var error = root.TryGetProperty("error", out var e) && e.TryGetInt32(out var code) ? code : -1;
        if (error != 0)
        {
            _log.LogWarning("Zalo ZNS error {Error}: {Message}", error, root.TryGetProperty("message", out var msg) ? msg.ToString() : Trim(body));
            throw new ProviderRejectedException($"Zalo ZNS error {error}");
        }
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
    private static readonly JsonSerializerOptions EsmsJson = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<EsmsSmsProvider> _log;
    private readonly ZaloSms.SmsBudgetService? _budget;
    private readonly ZaloSms.ZaloSmsKeys? _keys;
    private readonly Marketing.PublicUrlResolver? _urls;
    /// <param name="budget">Per-message cost estimate (segments × cost per segment); the delivery report replaces it with the real price.</param>
    /// <param name="keys">Signs the CallbackUrl (delivery report) when the public base URL is known.</param>
    public EsmsSmsProvider(IProviderSettingsStore settings, IHttpClientFactory http, ILogger<EsmsSmsProvider> log, ZaloSms.SmsBudgetService? budget = null,
        ZaloSms.ZaloSmsKeys? keys = null, Marketing.PublicUrlResolver? urls = null)
    {
        _settings = settings; _http = http; _log = log; _budget = budget; _keys = keys; _urls = urls;
    }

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
        // marketing goes out under the advertising brandname / SMS type when one is configured (customer-care brandname otherwise)
        var marketing = m.Purpose == MessagePurposes.Marketing && !string.IsNullOrWhiteSpace(s["marketingBrandname"]);
        string? callbackUrl = null;
        if (_keys is not null && _urls is not null && await _urls.GetAsync(ct) is { } baseUrl)
            callbackUrl = $"{baseUrl}/api/public/messaging/esms/callback?t={_keys.SmsCallbackToken(m.RequestId)}";
        var payload = new
        {
            ApiKey = s["apiKey"], SecretKey = s["secretKey"], Content = m.Text, Phone = localPhone,
            Brandname = marketing ? s["marketingBrandname"] : s["brandname"],
            SmsType = marketing ? s["marketingSmsType"] ?? "1" : s["smsType"] ?? "2", IsUnicode = SmsSegments.IsUnicode(m.Text) ? "1" : "0", RequestId = m.RequestId,
            CallbackUrl = callbackUrl
        };
        // eSMS field names are PascalCase as documented (the default web serializer would camel-case them)
        using var res = await _http.CreateClient(HttpClientName).PostAsJsonAsync(s["apiUrl"], payload, EsmsJson, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            _log.LogWarning("eSMS HTTP {Status}: {Body}", (int)res.StatusCode, body.Length > 500 ? body[..500] : body);
            throw new HttpRequestException($"eSMS HTTP {(int)res.StatusCode}", null, res.StatusCode);
        }
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(body);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            _log.LogWarning("eSMS returned a non-JSON response: {Body}", body.Length > 500 ? body[..500] : body);
            throw new ProviderRejectedException("eSMS returned an unexpected response");
        }
        var code = root.TryGetProperty("CodeResult", out var c) ? (c.ValueKind == JsonValueKind.String ? c.GetString() : c.GetRawText()) : null;
        if (code != "100")
        {
            _log.LogWarning("eSMS error {Code}: {Message}", code, root.TryGetProperty("ErrorMessage", out var em) ? em.ToString() : "unknown");
            throw new ProviderRejectedException($"eSMS error {(code is { Length: <= 20 } ? code : "unknown")}");
        }
        var cost = _budget is null ? null : await _budget.EstimateCostAsync(m.Text, ct);
        return new ProviderSendResult("ESMS", root.TryGetProperty("SMSID", out var id) ? id.GetString() : null, cost);
    }
}

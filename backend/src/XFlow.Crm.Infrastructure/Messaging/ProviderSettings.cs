using System.Text.Json;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging;

/// <param name="Endpoint">The field decides where the provider's secrets are sent (URL, host, port). Changing it requires
/// settings.manage and clears the stored secrets of the provider unless new ones are supplied in the same request.</param>
public sealed record ProviderField(string Name, bool Secret, bool Required, string? Default = null, bool Endpoint = false);

/// <summary>Schema of a provider settings group stored as one core.Settings row (secrets encrypted with ISecretProtector).</summary>
public sealed record ProviderSchema(string Channel, string SettingsKey, string Provider, IReadOnlyList<ProviderField> Fields,
    Func<IReadOnlyDictionary<string, string?>, bool>? ConfiguredWhen = null)
{
    public bool IsConfigured(IReadOnlyDictionary<string, string?> values) =>
        Fields.Where(f => f.Required).All(f => !string.IsNullOrWhiteSpace(values.GetValueOrDefault(f.Name)))
        && (ConfiguredWhen is null || ConfiguredWhen(values));
}

public static class ProviderSchemas
{
    public const string Mask = "********";
    public static readonly ProviderSchema Email = new("EMAIL", "messaging.email", "SMTP", new ProviderField[]
    {
        new("host", false, true, Endpoint: true), new("port", false, true, "587", Endpoint: true), new("security", false, false, "AUTO"),
        new("username", false, false), new("password", true, false), new("fromEmail", false, true), new("fromName", false, false, "xFlow AI"),
        new("replyTo", false, false), new("publicBaseUrl", false, false),
    });
    /// <summary>Zalo OA: appId / appSecret are used by the OAuth v4 connect flow (tokens are kept in mkt.ZaloOaConnections and refreshed
    /// automatically); oaSecretKey verifies webhook signatures. accessToken is an optional manual token used only while no OA is connected.</summary>
    public static readonly ProviderSchema Zalo = new("ZALO", "messaging.zalo", "ZALO_ZNS", new ProviderField[]
    {
        new("appId", false, false), new("appSecret", true, false), new("oaSecretKey", true, false), new("accessToken", true, false),
        new("apiUrl", false, false, "https://business.openapi.zalo.me/message/template", Endpoint: true), new("oaName", false, false),
        new("templateApiUrl", false, false, "https://business.openapi.zalo.me/template", Endpoint: true),
        new("oauthUrl", false, false, "https://oauth.zaloapp.com/v4/oa", Endpoint: true),
    }, v => !string.IsNullOrWhiteSpace(v.GetValueOrDefault("accessToken"))
            || (!string.IsNullOrWhiteSpace(v.GetValueOrDefault("appId")) && !string.IsNullOrWhiteSpace(v.GetValueOrDefault("appSecret"))));
    public static readonly ProviderSchema Sms = new("SMS", "messaging.sms", "ESMS", new ProviderField[]
    {
        new("apiKey", true, true), new("secretKey", true, true), new("brandname", false, true), new("smsType", false, false, "2"),
        new("dailyLimit", false, false, "500"), new("marketingBrandname", false, false), new("marketingSmsType", false, false, "1"),
        new("apiUrl", false, false, "https://rest.esms.vn/MainService.svc/json/SendMultipleMessage_V4_post_json/", Endpoint: true),
    });
    /// <summary>SpeedSMS.vn (second SMS provider, see <see cref="SpeedSmsProvider"/>): accessToken (HTTP Basic user), sender = registered brandname
    /// (sms_type 3) or empty, marketingSender = advertising brandname, dailyLimit, apiUrl. The active provider is chosen in messaging.sms.routing.</summary>
    public static readonly ProviderSchema SmsSpeedSms = new("SMS_SPEEDSMS", "messaging.sms.speedsms", "SPEEDSMS", new ProviderField[]
    {
        new("accessToken", true, true), new("sender", false, false), new("smsType", false, false, "2"), new("marketingSender", false, false),
        new("dailyLimit", false, false, "500"),
        new("apiUrl", false, false, "https://api.speedsms.vn/index.php/sms/send", Endpoint: true),
    });
    public static readonly ProviderSchema Ai = new("AI", "ai", "ANTHROPIC", new ProviderField[]
    {
        new("apiKey", true, true), new("model", false, false, "claude-sonnet-5-5"), new("baseUrl", false, false, "https://api.anthropic.com", Endpoint: true),
        new("maxTokens", false, false, "1024"), new("fallbacks", false, false, "default"), new("timeoutSeconds", false, false, "60"),
    });
    public static readonly ProviderSchema Webhook = new("WEBHOOK", "automation.webhook", "HMAC_SHA256", new ProviderField[]
    {
        new("secret", true, true),
    });

    public static readonly ProviderSchema[] All = { Email, Zalo, Sms, SmsSpeedSms, Ai, Webhook };
    /// <summary>Schemas of the SMS provider adapters (tested and logged as channel SMS).</summary>
    public static readonly ProviderSchema[] SmsProviders = { Sms, SmsSpeedSms };

    // ---- email API providers (configured on the Email platform page; chosen per sending domain) ----
    /// <summary>SendGrid v3 Mail Send; webhookVerificationKey = the Event Webhook's ECDSA public key (signed event webhook).</summary>
    public static readonly ProviderSchema EmailSendGrid = new("EMAIL_SENDGRID", "messaging.email.sendgrid", "SENDGRID", new ProviderField[]
    {
        new("apiKey", true, true), new("webhookVerificationKey", false, false),
        new("baseUrl", false, false, "https://api.sendgrid.com", Endpoint: true),
    });
    /// <summary>Amazon SES v2 HTTP API signed with AWS Signature V4; events arrive via an SNS topic (snsTopicArn pins the topic).</summary>
    public static readonly ProviderSchema EmailSes = new("EMAIL_SES", "messaging.email.ses", "SES", new ProviderField[]
    {
        new("accessKeyId", false, true), new("secretAccessKey", true, true), new("region", false, true, "ap-southeast-1", Endpoint: true),
        new("configurationSet", false, false), new("snsTopicArn", false, false),
    });
    /// <summary>Mailgun Messages API (US api.mailgun.net or EU api.eu.mailgun.net); webhookSigningKey verifies webhook signatures.</summary>
    public static readonly ProviderSchema EmailMailgun = new("EMAIL_MAILGUN", "messaging.email.mailgun", "MAILGUN", new ProviderField[]
    {
        new("apiKey", true, true), new("webhookSigningKey", true, false),
        new("baseUrl", false, false, "https://api.mailgun.net", Endpoint: true),
    });
    public static readonly ProviderSchema[] EmailApi = { EmailSendGrid, EmailSes, EmailMailgun };

    /// <summary>Email schema for a sending-domain provider code (SMTP / SENDGRID / SES / MAILGUN).</summary>
    public static ProviderSchema? ForEmailProvider(string provider) =>
        provider == Email.Provider ? Email : EmailApi.FirstOrDefault(s => s.Provider == provider);

    public static ProviderSchema? ForChannel(string channel) =>
        All.Concat(EmailApi).FirstOrDefault(s => string.Equals(s.Channel, channel, StringComparison.OrdinalIgnoreCase));
}

public interface IProviderSettingsStore
{
    /// <summary>Settings with defaults applied and secrets decrypted. Never returns null (missing → defaults only).</summary>
    Task<IReadOnlyDictionary<string, string?>> GetAsync(ProviderSchema schema, CancellationToken ct = default);
    /// <summary>Settings for display: secrets replaced by a mask, plus "configured".</summary>
    Task<object> GetMaskedAsync(ProviderSchema schema, CancellationToken ct = default);
    /// <summary>Merges values; a secret left empty or equal to the mask keeps its stored value – unless an endpoint field changes:
    /// then every secret not re-entered in the same request is cleared, so a stored secret is never sent to a new destination.
    /// Changing an endpoint field without <paramref name="canChangeEndpoints"/> throws 403 endpoint_change_forbidden.</summary>
    Task<ProviderSaveResult> SaveAsync(ProviderSchema schema, IReadOnlyDictionary<string, string?> values, bool canChangeEndpoints, CancellationToken ct = default);
}

public sealed record ProviderSaveResult(IReadOnlyList<string> ChangedFields, IReadOnlyList<string> ChangedEndpoints, IReadOnlyList<string> ClearedSecrets);

public sealed class ProviderSettingsStore : IProviderSettingsStore
{
    private const string EncPrefix = "enc:";
    private readonly IDbConnectionFactory _db;
    private readonly ISecretProtector _protector;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;

    public ProviderSettingsStore(IDbConnectionFactory db, ISecretProtector protector, IAuditWriter audit, ICurrentUser user)
    { _db = db; _protector = protector; _audit = audit; _user = user; }

    private async Task<Dictionary<string, string?>> LoadRawAsync(ProviderSchema schema, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var json = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WHERE [Key]=@k", new { k = schema.SettingsKey }, cancellationToken: ct));
        return Parse(json);
    }

    private static Dictionary<string, string?> Parse(string? json)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return d;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return d;
        foreach (var p in doc.RootElement.EnumerateObject())
            d[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Null => null,
                _ => p.Value.GetRawText()
            };
        return d;
    }

    public async Task<IReadOnlyDictionary<string, string?>> GetAsync(ProviderSchema schema, CancellationToken ct = default)
    {
        var raw = await LoadRawAsync(schema, ct);
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in schema.Fields)
        {
            var v = raw.GetValueOrDefault(f.Name);
            if (f.Secret && v is not null && v.StartsWith(EncPrefix)) v = _protector.Unprotect(v[EncPrefix.Length..]);
            result[f.Name] = string.IsNullOrWhiteSpace(v) ? f.Default : v;
        }
        return result;
    }

    public async Task<object> GetMaskedAsync(ProviderSchema schema, CancellationToken ct = default)
    {
        string? rowVersion;
        await using (var conn = await _db.OpenAsync(ct))
        {
            await SettingsConcurrency.TrackAsync(conn, null, schema.SettingsKey, ct);
            rowVersion = await SettingsConcurrency.RowVersionAsync(conn, null, schema.SettingsKey, ct);
        }
        var values = await GetAsync(schema, ct);
        var settings = schema.Fields.ToDictionary(f => f.Name,
            f => f.Secret ? (string.IsNullOrEmpty(values[f.Name]) ? null : ProviderSchemas.Mask) : values[f.Name]);
        return new
        {
            channel = schema.Channel.ToLowerInvariant(), provider = schema.Provider, configured = schema.IsConfigured(values),
            settings, fields = schema.Fields.Select(f => new { f.Name, f.Secret, f.Required, f.Default, f.Endpoint }),
            rowVersion // send back as If-Match when saving (409 when changed meanwhile)
        };
    }

    public async Task<ProviderSaveResult> SaveAsync(ProviderSchema schema, IReadOnlyDictionary<string, string?> values, bool canChangeEndpoints,
        CancellationToken ct = default)
    {
        var unknown = values.Keys.Where(k => schema.Fields.All(f => !string.Equals(f.Name, k, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0) throw ValidationException.For("settings", $"Unknown settings: {string.Join(", ", unknown)}");
        Validate(schema, values);

        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await SettingsConcurrency.CheckAsync(conn, tx, schema.SettingsKey, ct);
        var currentJson = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ValueJson FROM core.Settings WITH (UPDLOCK, HOLDLOCK) WHERE [Key]=@k", new { k = schema.SettingsKey }, tx, cancellationToken: ct));
        var current = Parse(currentJson);

        // endpoint fields compared by effective value (an omitted value means the default)
        var endpointChanges = new Dictionary<string, object?>();
        foreach (var f in schema.Fields.Where(f => f.Endpoint))
        {
            if (!TryGet(values, f.Name, out var nv)) continue;
            var before = Effective(f, current.GetValueOrDefault(f.Name));
            var after = Effective(f, nv);
            if (!string.Equals(before, after, StringComparison.Ordinal)) endpointChanges[f.Name] = new { from = before, to = after };
        }
        if (endpointChanges.Count > 0 && !canChangeEndpoints)
            throw new ForbiddenException("endpoint_change_forbidden",
                "Thay đổi địa chỉ máy chủ của nhà cung cấp cần quyền settings.manage / Changing a provider endpoint requires settings.manage: " +
                string.Join(", ", endpointChanges.Keys));

        var merged = new Dictionary<string, string?>();
        var changed = new List<string>();
        var cleared = new List<string>();
        foreach (var f in schema.Fields)
        {
            var hasNew = TryGet(values, f.Name, out var nv);
            string? stored = current.GetValueOrDefault(f.Name);
            if (f.Secret)
            {
                if (hasNew && !string.IsNullOrEmpty(nv) && nv != ProviderSchemas.Mask) { stored = EncPrefix + _protector.Protect(nv); changed.Add(f.Name); }
                else if (endpointChanges.Count > 0 && !string.IsNullOrEmpty(stored)) { stored = null; changed.Add(f.Name); cleared.Add(f.Name); }
            }
            else if (hasNew && nv != stored) { stored = string.IsNullOrWhiteSpace(nv) ? null : nv.Trim(); changed.Add(f.Name); }
            merged[f.Name] = stored;
        }
        var json = JsonSerializer.Serialize(merged);
        await conn.ExecuteAsync(new CommandDefinition(@"
MERGE core.Settings AS t USING (SELECT @k AS [Key]) AS s ON t.[Key] = s.[Key]
WHEN MATCHED THEN UPDATE SET ValueJson=@json, IsSecret=1, UpdatedAt=SYSUTCDATETIME(), UpdatedBy=@uid
WHEN NOT MATCHED THEN INSERT ([Key], ValueJson, IsSecret, UpdatedBy) VALUES (@k, @json, 1, @uid);",
            new { k = schema.SettingsKey, json, uid = _user.UserId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "SETTINGS_UPDATED", "SETTINGS", null, null, new { key = schema.SettingsKey, changedFields = changed }, ct);
        if (endpointChanges.Count > 0)
            await _audit.WriteAsync(conn, tx, "provider.endpoint_changed", "SETTINGS", null, null,
                new { key = schema.SettingsKey, endpoints = endpointChanges, clearedSecrets = cleared }, ct);
        await SettingsConcurrency.TrackAsync(conn, tx, schema.SettingsKey, ct);
        await tx.CommitAsync(ct);
        return new ProviderSaveResult(changed, endpointChanges.Keys.ToList(), cleared);
    }

    private static string? Effective(ProviderField f, string? v) => string.IsNullOrWhiteSpace(v) ? f.Default : v.Trim();

    private static bool TryGet(IReadOnlyDictionary<string, string?> d, string key, out string? v)
    {
        foreach (var kv in d)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) { v = kv.Value; return true; }
        v = null; return false;
    }

    private static void Validate(ProviderSchema schema, IReadOnlyDictionary<string, string?> values)
    {
        var errors = new Dictionary<string, string[]>();
        void Check(string field, Func<string, bool> ok, string msg)
        {
            if (TryGet(values, field, out var v) && !string.IsNullOrWhiteSpace(v) && !ok(v!)) errors[field] = new[] { msg };
        }
        Check("port", v => int.TryParse(v, out var p) && p is > 0 and < 65536, "Port must be 1..65535");
        Check("security", v => v is "AUTO" or "NONE" or "SSL" or "STARTTLS", "security must be AUTO, NONE, SSL or STARTTLS");
        Check("fromEmail", v => Core.Messaging.RecipientNormalizer.NormalizeEmail(v) is not null, "Invalid sender email");
        Check("dailyLimit", v => int.TryParse(v, out var l) && l >= 0, "dailyLimit must be a non-negative integer");
        Check("smsType", v => int.TryParse(v, out _), "smsType must be a number");
        Check("marketingSmsType", v => int.TryParse(v, out _), "marketingSmsType must be a number");
        Check("maxTokens", v => int.TryParse(v, out var t) && t is >= 16 and <= 64000, "maxTokens must be 16..64000");
        Check("timeoutSeconds", v => int.TryParse(v, out var t) && t is >= 5 and <= 600, "timeoutSeconds must be 5..600");
        Check("fallbacks", v => v is "default" or "none", "fallbacks must be default or none");
        foreach (var urlField in new[] { "apiUrl", "baseUrl", "templateApiUrl", "oauthUrl" })
            Check(urlField, v => Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps, "Must be an absolute https URL");
        Check("publicBaseUrl", v => Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp), "Must be an absolute http(s) URL");
        Check("region", v => System.Text.RegularExpressions.Regex.IsMatch(v, "^[a-z]{2}(-[a-z]+)+-[0-9]$"), "region must be an AWS region code, e.g. ap-southeast-1");
        Check("accessKeyId", v => System.Text.RegularExpressions.Regex.IsMatch(v, "^[A-Z0-9]{16,128}$"), "accessKeyId must be an AWS access key id");
        Check("snsTopicArn", v => v.StartsWith("arn:aws:sns:", StringComparison.Ordinal), "snsTopicArn must be an SNS topic ARN (arn:aws:sns:...)");
        Check("webhookVerificationKey", v => { try { using var k = System.Security.Cryptography.ECDsa.Create(); k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(v), out _); return true; } catch { return false; } },
            "webhookVerificationKey must be the base64 public key shown by SendGrid (Signed Event Webhook)");
        Check("secret", v => v == ProviderSchemas.Mask || v.Length >= 16, "Webhook secret must be at least 16 characters");
        if (errors.Count > 0) throw new ValidationException("Invalid provider settings", errors);
    }
}

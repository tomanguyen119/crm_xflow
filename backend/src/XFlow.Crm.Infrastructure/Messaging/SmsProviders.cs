using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Workspace;

namespace XFlow.Crm.Infrastructure.Messaging;

/// <summary>One SMS provider (eSMS.vn, SpeedSMS …). The application sends through <see cref="SmsProviderRouter"/>, which picks the active adapter.</summary>
public interface ISmsProviderAdapter : ISmsProvider
{
    /// <summary><see cref="SmsProviderCodes"/> value, also written to mkt.MessageDeliveryLogs.Provider.</summary>
    string Code { get; }
    ProviderSchema Schema { get; }
}

/// <summary>Active SMS provider (core.Settings key <c>messaging.sms.routing</c>); eSMS.vn when nothing was chosen.</summary>
public sealed record SmsRoutingSettings
{
    public const string Key = "messaging.sms.routing";
    public string Provider { get; init; } = SmsProviderCodes.Esms;
}

/// <summary>
/// The application's <see cref="ISmsProvider"/>: hands every SMS (OTP, reminders, workflow and campaign messages) to the provider selected on
/// the provider settings screen. Budget, consent, daily limit and de-duplication stay in <see cref="MessageService"/>; the daily limit is the
/// active provider's <c>dailyLimit</c>.
/// </summary>
public sealed class SmsProviderRouter : ISmsProvider
{
    private readonly IEnumerable<ISmsProviderAdapter> _adapters;
    private readonly IDbConnectionFactory _db;
    private readonly ILogger<SmsProviderRouter> _log;

    public SmsProviderRouter(IEnumerable<ISmsProviderAdapter> adapters, IDbConnectionFactory db, ILogger<SmsProviderRouter> log)
    { _adapters = adapters; _db = db; _log = log; }

    public async Task<ISmsProviderAdapter> ActiveAsync(CancellationToken ct = default)
    {
        SmsRoutingSettings s;
        await using (var conn = await _db.OpenAsync(ct))
            (s, _, _) = await WorkspaceSettingsStore.GetAsync(conn, null, SmsRoutingSettings.Key, new SmsRoutingSettings(), ct);
        var adapter = _adapters.FirstOrDefault(a => a.Code == s.Provider);
        if (adapter is null)
        {
            _log.LogWarning("SMS provider {Provider} is selected but not available; using eSMS.vn", s.Provider);
            adapter = _adapters.FirstOrDefault(a => a.Code == SmsProviderCodes.Esms) ?? throw new ProviderNotConfiguredException("No SMS provider is available");
        }
        return adapter;
    }

    public async Task<ProviderSendResult> SendAsync(SmsEnvelope message, CancellationToken ct = default) =>
        await (await ActiveAsync(ct)).SendAsync(message, ct);

    public async Task<int?> GetDailyLimitAsync(CancellationToken ct = default) => await (await ActiveAsync(ct)).GetDailyLimitAsync(ct);
}

/// <summary>
/// SpeedSMS.vn (https://speedsms.vn, API v1, "sms/send"): POST {apiUrl} with HTTP Basic authentication (access token as user name, "x" as
/// password) and JSON <c>{to:["84…"], content, sms_type, sender}</c>. sms_type: 2 = customer care from a random number, 3 = registered brandname
/// (sender = the brandname), 4 = fixed notify number, 5 = Android app, 6 = 10-digit number. Success: <c>{status:"success", code:"00",
/// data:{tranId, totalSMS, totalPrice, invalidPhone:[]}}</c>; error: <c>{status:"error", code, message}</c>. The transaction id is kept as the
/// provider message id so the delivery report (callback configured in the SpeedSMS dashboard) finds the log.
/// </summary>
public sealed class SpeedSmsProvider : ISmsProviderAdapter
{
    public const string HttpClientName = "speedsms";
    private readonly IProviderSettingsStore _settings;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<SpeedSmsProvider> _log;
    private readonly ZaloSms.SmsBudgetService? _budget;

    public SpeedSmsProvider(IProviderSettingsStore settings, IHttpClientFactory http, ILogger<SpeedSmsProvider> log, ZaloSms.SmsBudgetService? budget = null)
    { _settings = settings; _http = http; _log = log; _budget = budget; }

    public string Code => SmsProviderCodes.SpeedSms;
    public ProviderSchema Schema => ProviderSchemas.SmsSpeedSms;

    public async Task<int?> GetDailyLimitAsync(CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(Schema, ct);
        return int.TryParse(s["dailyLimit"], out var l) ? l : null;
    }

    public async Task<ProviderSendResult> SendAsync(SmsEnvelope m, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(Schema, ct);
        if (!Schema.IsConfigured(s)) throw new ProviderNotConfiguredException("SMS (SpeedSMS) provider is not configured");
        // marketing goes out under the advertising brandname when one is configured (customer-care sender otherwise)
        var marketing = m.Purpose == MessagePurposes.Marketing && !string.IsNullOrWhiteSpace(s["marketingSender"]);
        var sender = marketing ? s["marketingSender"] : s["sender"];
        var smsType = int.TryParse(s["smsType"], out var t) ? t : 2;
        var payload = new Dictionary<string, object?> { ["to"] = new[] { m.Phone }, ["content"] = m.Text, ["sms_type"] = smsType };
        if (!string.IsNullOrWhiteSpace(sender)) payload["sender"] = sender;
        using var req = new HttpRequestMessage(HttpMethod.Post, s["apiUrl"]) { Content = JsonContent.Create(payload) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(s["accessToken"] + ":x")));
        using var res = await _http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            _log.LogWarning("SpeedSMS HTTP {Status}: {Body}", (int)res.StatusCode, Cut(body));
            if (res.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new ProviderRejectedException($"SpeedSMS rejected the access token (HTTP {(int)res.StatusCode})");
            throw new HttpRequestException($"SpeedSMS HTTP {(int)res.StatusCode}", null, res.StatusCode);
        }
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(body);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            _log.LogWarning("SpeedSMS returned a non-JSON response: {Body}", Cut(body));
            throw new ProviderRejectedException("SpeedSMS returned an unexpected response");
        }
        var status = Str(root, "status");
        var code = Str(root, "code");
        if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
        {
            _log.LogWarning("SpeedSMS error {Code}: {Message}", code, Str(root, "message") ?? "unknown");
            throw new ProviderRejectedException($"SpeedSMS error {(code is { Length: <= 20 } ? code : "unknown")}");
        }
        root.TryGetProperty("data", out var data);
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("invalidPhone", out var invalid) && invalid.ValueKind == JsonValueKind.Array
            && invalid.GetArrayLength() > 0)
            throw new ProviderRejectedException("SpeedSMS rejected the phone number as invalid");
        var tranId = data.ValueKind == JsonValueKind.Object ? Str(data, "tranId") : null;
        decimal? cost = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("totalPrice", out var price) && price.TryGetDecimal(out var p) ? p : null;
        cost ??= _budget is null ? null : await _budget.EstimateCostAsync(m.Text, ct);
        return new ProviderSendResult(SmsProviderCodes.SpeedSms, tranId, cost);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
            : null;

    private static string Cut(string s) => s.Length > 500 ? s[..500] : s;
}

public sealed record SmsProviderStatus(string Code, string Channel, bool Configured, bool Active, int? DailyLimit);

public sealed record SmsRoutingState(string Active, IReadOnlyList<SmsProviderStatus> Providers, string? SpeedSmsCallbackUrl, DateTime? UpdatedAt, long? UpdatedBy);

public sealed class SmsRoutingInput { public string? Provider { get; set; } }

/// <summary>Chooses the active SMS provider (permission messaging.manage); only a configured provider can be activated.</summary>
public sealed class SmsRoutingService
{
    private readonly IDbConnectionFactory _db;
    private readonly IEnumerable<ISmsProviderAdapter> _adapters;
    private readonly IProviderSettingsStore _settings;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IClock _clock;
    private readonly ZaloSms.ZaloSmsKeys _keys;
    private readonly Marketing.PublicUrlResolver _urls;
    private readonly ILogger<SmsRoutingService> _log;

    public SmsRoutingService(IDbConnectionFactory db, IEnumerable<ISmsProviderAdapter> adapters, IProviderSettingsStore settings, ICurrentUser user, IAuditWriter audit,
        IClock clock, ZaloSms.ZaloSmsKeys keys, Marketing.PublicUrlResolver urls, ILogger<SmsRoutingService> log)
    { _db = db; _adapters = adapters; _settings = settings; _user = user; _audit = audit; _clock = clock; _keys = keys; _urls = urls; _log = log; }

    public async Task<SmsRoutingState> GetAsync(CancellationToken ct)
    {
        SmsRoutingSettings s;
        DateTime? at;
        long? by;
        await using (var conn = await _db.OpenAsync(ct))
            (s, at, by) = await WorkspaceSettingsStore.GetAsync(conn, null, SmsRoutingSettings.Key, new SmsRoutingSettings(), ct);
        var list = new List<SmsProviderStatus>();
        foreach (var a in _adapters.OrderBy(a => Array.IndexOf(SmsProviderCodes.All, a.Code)))
        {
            var values = await _settings.GetAsync(a.Schema, ct);
            list.Add(new SmsProviderStatus(a.Code, a.Schema.Channel.ToLowerInvariant(), a.Schema.IsConfigured(values), a.Code == s.Provider,
                int.TryParse(values.GetValueOrDefault("dailyLimit"), out var l) ? l : null));
        }
        var baseUrl = await _urls.GetAsync(ct);
        var callback = baseUrl is null ? null : $"{baseUrl}/api/public/messaging/speedsms/callback?t={_keys.SpeedSmsCallbackToken()}";
        return new SmsRoutingState(s.Provider, list, callback, at, by);
    }

    public async Task<SmsRoutingState> SetAsync(SmsRoutingInput input, CancellationToken ct)
    {
        var code = input.Provider?.Trim().ToUpperInvariant();
        var adapter = _adapters.FirstOrDefault(a => a.Code == code)
                      ?? throw ValidationException.For("provider", $"Provider must be one of {string.Join(", ", _adapters.Select(a => a.Code))}");
        if (!adapter.Schema.IsConfigured(await _settings.GetAsync(adapter.Schema, ct)))
            throw new BusinessRuleException("sms_provider_not_configured", $"Configure {adapter.Code} before making it the active SMS provider.");
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var (old, _, _) = await WorkspaceSettingsStore.GetAsync(conn, tx, SmsRoutingSettings.Key, new SmsRoutingSettings(), ct);
            var value = new SmsRoutingSettings { Provider = adapter.Code };
            await WorkspaceSettingsStore.SaveAsync(conn, tx, SmsRoutingSettings.Key, value, _user.UserId, _clock.UtcNow, ct);
            await _audit.WriteAsync(conn, tx, "messaging.sms_provider_changed", "SETTINGS", null, old, value, ct);
            await tx.CommitAsync(ct);
            _log.LogInformation("Active SMS provider changed from {Old} to {New} by user {UserId}", old.Provider, value.Provider, _user.UserId);
        }
        return await GetAsync(ct);
    }
}

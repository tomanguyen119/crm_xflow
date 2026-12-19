using System.Data;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Messaging;
using XFlow.Crm.Infrastructure.Automation;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Messaging.ZaloSms;

public sealed class ZaloSmsOptions
{
    /// <summary>The access token is refreshed when it expires within this many minutes (Zalo issues 25-hour tokens).</summary>
    public int RefreshBeforeMinutes { get; set; } = 120;
    public int TokenWorkerIntervalMinutes { get; set; } = 10;
    public int OtpLengthMinutes { get; set; } = 5;
    public int OtpMaxAttempts { get; set; } = 5;
    public int OtpResendSeconds { get; set; } = 60;
    public int OtpMaxPerPhonePerHour { get; set; } = 5;
    public int OtpMaxPerUserPerDay { get; set; } = 10;
}

/// <summary>HMAC keys of the package, derived from Security:DataEncryptionKey (one purpose label each).</summary>
public sealed class ZaloSmsKeys
{
    public ZaloSmsKeys(IConfiguration cfg)
    {
        var baseKey = cfg["Security:DataEncryptionKey"] ?? "";
        if (baseKey.Length < 16) throw new InvalidOperationException("Security:DataEncryptionKey must be configured");
        Otp = Derive(baseKey, "xflow-crm/otp/v1");
        SmsCallback = Derive(baseKey, "xflow-crm/sms-callback/v1");
    }
    public byte[] Otp { get; }
    public byte[] SmsCallback { get; }

    private static byte[] Derive(string baseKey, string label)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(baseKey));
        return h.ComputeHash(Encoding.UTF8.GetBytes(label));
    }

    /// <summary>Per-message token added to the eSMS CallbackUrl (the delivery report has no signature of its own).</summary>
    public string SmsCallbackToken(string requestId)
    {
        using var h = new HMACSHA256(SmsCallback);
        return Pkce.B64Url(h.ComputeHash(Encoding.UTF8.GetBytes("esms|" + requestId)));
    }

    /// <summary>Token of the SpeedSMS delivery-report URL (one URL configured in the SpeedSMS dashboard, so not per message).</summary>
    public string SpeedSmsCallbackToken()
    {
        using var h = new HMACSHA256(SmsCallback);
        return Pkce.B64Url(h.ComputeHash(Encoding.UTF8.GetBytes("speedsms|delivery-report")));
    }

    public bool VerifySpeedSmsCallbackToken(string? token) =>
        !string.IsNullOrEmpty(token) && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(SpeedSmsCallbackToken()), Encoding.ASCII.GetBytes(token));

    public bool VerifySmsCallbackToken(string? requestId, string? token) =>
        !string.IsNullOrEmpty(requestId) && !string.IsNullOrEmpty(token) &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(SmsCallbackToken(requestId)), Encoding.ASCII.GetBytes(token));
}

/// <summary>Notifies the users who manage messaging (permission messaging.manage) about channel problems.</summary>
public static class MessagingAlerts
{
    public static async Task<int> NotifyManagersAsync(IDbConnection conn, IDbTransaction? tx, INotificationWriter notifier, string title, string body,
        string link, CancellationToken ct)
    {
        var users = (await conn.QueryAsync<long>(new CommandDefinition(@"
SELECT DISTINCT u.Id FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId = u.Id JOIN sec.RolePermissions rp ON rp.RoleId = ur.RoleId
JOIN sec.Permissions p ON p.Id = rp.PermissionId
WHERE p.Code = @perm AND u.IsActive = 1 AND u.IsDeleted = 0 AND u.UserType = 'STAFF'", new { perm = Permissions.MessagingManage }, tx, cancellationToken: ct))).ToList();
        foreach (var u in users) await notifier.NotifyAsync(conn, tx, u, ZaloSmsCodes.NotificationType, title, body, link, null, null, ct);
        return users.Count;
    }

    /// <summary>Inserts a de-duplication mark (wf.ScheduledEventMarks); false when it already exists.</summary>
    public static async Task<bool> MarkOnceAsync(IDbConnection conn, IDbTransaction tx, string eventType, string entityType, long entityId, string bucket, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long?>(new CommandDefinition(@"
IF NOT EXISTS (SELECT 1 FROM wf.ScheduledEventMarks WITH (UPDLOCK, HOLDLOCK) WHERE EventType=@eventType AND EntityType=@entityType AND EntityId=@entityId AND Bucket=@bucket)
    INSERT INTO wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket) OUTPUT INSERTED.Id VALUES (@eventType, @entityType, @entityId, @bucket);",
            new { eventType, entityType, entityId, bucket }, tx, cancellationToken: ct)) is not null;
}

/// <summary>Source of the Zalo OA access token used by the ZNS / template APIs.</summary>
public interface IZaloAccessTokenSource
{
    Task<string> GetAccessTokenAsync(CancellationToken ct = default);
}

public sealed record ZaloOaStatus(string Status, bool AppConfigured, bool WebhookSecretConfigured, bool ManualToken, string? OaId, string? OaName,
    DateTime? AccessTokenExpiresAt, DateTime? RefreshTokenExpiresAt, DateTime? LastRefreshedAt, string? LastRefreshError, int ConsecutiveFailures,
    DateTime? ConnectedAt, string? WebhookUrl);

public sealed record ZaloAuthorizeResult(string Url, string State, DateTime ExpiresAt);

public sealed class ZaloConnectInput { public string? RedirectUri { get; set; } }
public sealed class ZaloCallbackInput { public string? Code { get; set; } public string? State { get; set; } public string? OaId { get; set; } }

/// <summary>
/// Zalo Official Account connection: OAuth v4 permission flow with PKCE (authorize URL → callback with code → token exchange with the
/// code_verifier), encrypted token storage, refresh before expiry (refresh tokens are single use: refreshes are serialised with an
/// application lock) and admin alerts when a refresh fails or the refresh token expired.
/// </summary>
public sealed class ZaloOaService : IZaloAccessTokenSource
{
    public const string HttpClientName = "zalo-oauth";
    private const string Select = @"SELECT OaId, OaName, AccessTokenEnc, RefreshTokenEnc, AccessTokenExpiresAt, RefreshTokenExpiresAt, Status, LastRefreshedAt,
    LastRefreshError, ConsecutiveFailures, ConnectedAt FROM mkt.ZaloOaConnections WHERE Id = 1";
    private readonly IDbConnectionFactory _db;
    private readonly IProviderSettingsStore _settings;
    private readonly ISecretProtector _protector;
    private readonly IHttpClientFactory _http;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly INotificationWriter _notifier;
    private readonly IClock _clock;
    private readonly ZaloSmsOptions _opt;
    private readonly ILogger<ZaloOaService> _log;
    private readonly Marketing.PublicUrlResolver? _urls;

    public ZaloOaService(IDbConnectionFactory db, IProviderSettingsStore settings, ISecretProtector protector, IHttpClientFactory http, IAuditWriter audit,
        ICurrentUser user, INotificationWriter notifier, IClock clock, ZaloSmsOptions opt, ILogger<ZaloOaService> log, Marketing.PublicUrlResolver? urls = null)
    {
        _db = db; _settings = settings; _protector = protector; _http = http; _audit = audit; _user = user; _notifier = notifier; _clock = clock; _opt = opt;
        _log = log; _urls = urls;
    }

    private sealed class Row
    {
        public string? OaId { get; set; }
        public string? OaName { get; set; }
        public string? AccessTokenEnc { get; set; }
        public string? RefreshTokenEnc { get; set; }
        public DateTime? AccessTokenExpiresAt { get; set; }
        public DateTime? RefreshTokenExpiresAt { get; set; }
        public string Status { get; set; } = ZaloSmsCodes.ConnectionStatuses.Disconnected;
        public DateTime? LastRefreshedAt { get; set; }
        public string? LastRefreshError { get; set; }
        public int ConsecutiveFailures { get; set; }
        public DateTime? ConnectedAt { get; set; }
    }

    private static Task<Row?> LoadAsync(IDbConnection conn, IDbTransaction? tx, CancellationToken ct, bool lockRow = false) =>
        conn.QuerySingleOrDefaultAsync<Row?>(new CommandDefinition(lockRow ? Select.Replace("FROM mkt.ZaloOaConnections", "FROM mkt.ZaloOaConnections WITH (UPDLOCK, HOLDLOCK)") : Select,
            transaction: tx, cancellationToken: ct));

    public async Task<ZaloOaStatus> GetStatusAsync(CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        await using var conn = await _db.OpenAsync(ct);
        var r = await LoadAsync(conn, null, ct) ?? new Row();
        var baseUrl = _urls is null ? null : await _urls.GetAsync(ct);
        return new ZaloOaStatus(r.Status, !string.IsNullOrWhiteSpace(s["appId"]) && !string.IsNullOrWhiteSpace(s["appSecret"]),
            !string.IsNullOrWhiteSpace(s["oaSecretKey"]), !string.IsNullOrWhiteSpace(s["accessToken"]), r.OaId, r.OaName ?? s["oaName"],
            r.AccessTokenExpiresAt, r.RefreshTokenExpiresAt, r.LastRefreshedAt, r.LastRefreshError, r.ConsecutiveFailures, r.ConnectedAt,
            baseUrl is null ? null : baseUrl + "/api/public/messaging/zalo/webhook");
    }

    /// <summary>Starts the OAuth flow: stores state + encrypted code_verifier (15 minutes, single use) and returns the Zalo permission URL.</summary>
    public async Task<ZaloAuthorizeResult> BeginAuthorizeAsync(ZaloConnectInput input, CancellationToken ct)
    {
        if (_user.UserId is not { } uid) throw new ForbiddenException();
        var redirect = input.RedirectUri?.Trim();
        if (redirect is null || !Uri.TryCreate(redirect, UriKind.Absolute, out var ru) || (ru.Scheme != Uri.UriSchemeHttps && !(ru.Scheme == Uri.UriSchemeHttp && ru.IsLoopback))
            || redirect.Length > 500)
            throw ValidationException.For("redirectUri", "redirectUri must be an absolute https URL (registered as callback URL of the Zalo app)");
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        if (string.IsNullOrWhiteSpace(s["appId"]) || string.IsNullOrWhiteSpace(s["appSecret"]))
            throw new BusinessRuleException("zalo_app_not_configured", "Enter the Zalo app id and app secret before connecting the Official Account.");
        var verifier = Pkce.CreateVerifier();
        var state = Pkce.CreateState();
        var now = _clock.UtcNow;
        var expires = now.AddMinutes(15);
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(@"DELETE FROM mkt.ZaloOauthStates WHERE ExpiresAt < @now;
INSERT INTO mkt.ZaloOauthStates (State, CodeVerifierEnc, RedirectUri, UserId, CreatedAt, ExpiresAt) VALUES (@state, @enc, @redirect, @uid, @now, @expires)",
            new { state, enc = _protector.Protect(verifier), redirect, uid, now, expires }, cancellationToken: ct));
        var url = $"{s["oauthUrl"]!.TrimEnd('/')}/permission?app_id={Uri.EscapeDataString(s["appId"]!)}&redirect_uri={Uri.EscapeDataString(redirect)}" +
                  $"&code_challenge={Pkce.Challenge(verifier)}&state={state}";
        return new ZaloAuthorizeResult(url, state, expires);
    }

    /// <summary>Completes the flow with the code Zalo returned to the callback URL (same user that started it, state unused and not expired).</summary>
    public async Task<ZaloOaStatus> CompleteAuthorizeAsync(ZaloCallbackInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Code) || string.IsNullOrWhiteSpace(input.State))
            throw ValidationException.For("code", "code and state are required");
        var now = _clock.UtcNow;
        string verifier;
        await using (var conn = await _db.OpenAsync(ct))
        {
            var st = await conn.QuerySingleOrDefaultAsync<(string CodeVerifierEnc, long UserId, DateTime ExpiresAt, DateTime? UsedAt)?>(new CommandDefinition(
                "UPDATE mkt.ZaloOauthStates SET UsedAt = @now OUTPUT DELETED.CodeVerifierEnc, DELETED.UserId, DELETED.ExpiresAt, DELETED.UsedAt WHERE State = @state",
                new { state = input.State, now }, cancellationToken: ct));
            if (st is null || st.Value.UsedAt is not null || st.Value.ExpiresAt < now || st.Value.UserId != _user.UserId)
                throw new BusinessRuleException("zalo_oauth_state_invalid", "The Zalo authorisation request is invalid or expired. Start the connection again.");
            verifier = _protector.Unprotect(st.Value.CodeVerifierEnc);
        }
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        var tokens = await TokenRequestAsync(s, new Dictionary<string, string>
        {
            ["code"] = input.Code.Trim(), ["app_id"] = s["appId"]!, ["grant_type"] = "authorization_code", ["code_verifier"] = verifier,
        }, ct);
        if (tokens.Error is not null)
        {
            _log.LogWarning("Zalo OA authorisation code exchange failed: {Error}", tokens.Error);
            throw new BusinessRuleException("zalo_oauth_failed", "Zalo did not accept the authorisation code: " + tokens.Error);
        }
        await using (var conn = await _db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition(@"
MERGE mkt.ZaloOaConnections WITH (HOLDLOCK) AS t USING (SELECT 1 AS Id) AS s ON t.Id = s.Id
WHEN MATCHED THEN UPDATE SET OaId=@oaId, OaName=@oaName, AccessTokenEnc=@at, RefreshTokenEnc=@rt, AccessTokenExpiresAt=@atExp, RefreshTokenExpiresAt=@rtExp,
    Status='CONNECTED', LastRefreshedAt=@now, LastRefreshError=NULL, ConsecutiveFailures=0, ConnectedAt=@now, ConnectedBy=@uid, UpdatedAt=@now
WHEN NOT MATCHED THEN INSERT (Id, OaId, OaName, AccessTokenEnc, RefreshTokenEnc, AccessTokenExpiresAt, RefreshTokenExpiresAt, Status, LastRefreshedAt, ConnectedAt, ConnectedBy, UpdatedAt)
    VALUES (1, @oaId, @oaName, @at, @rt, @atExp, @rtExp, 'CONNECTED', @now, @now, @uid, @now);",
                new
                {
                    oaId = Trunc(input.OaId?.Trim(), 50), oaName = s["oaName"], at = _protector.Protect(tokens.AccessToken!), rt = _protector.Protect(tokens.RefreshToken!),
                    atExp = now.AddSeconds(tokens.ExpiresIn), rtExp = now.AddDays(90), now, uid = _user.UserId
                }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "zalo.oa_connected", "SETTINGS", null, null, new { oaId = input.OaId, accessTokenExpiresAt = now.AddSeconds(tokens.ExpiresIn) }, ct);
            await tx.CommitAsync(ct);
        }
        _log.LogInformation("Zalo OA {OaId} connected by user {UserId}", input.OaId, _user.UserId);
        return await GetStatusAsync(ct);
    }

    public async Task<ZaloOaStatus> DisconnectAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var old = await LoadAsync(conn, tx, ct, true);
        if (old is not null)
        {
            await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.ZaloOaConnections SET AccessTokenEnc=NULL, RefreshTokenEnc=NULL, AccessTokenExpiresAt=NULL,
    RefreshTokenExpiresAt=NULL, Status='DISCONNECTED', UpdatedAt=@now WHERE Id=1", new { now = _clock.UtcNow }, tx, cancellationToken: ct));
            await _audit.WriteAsync(conn, tx, "zalo.oa_disconnected", "SETTINGS", null, new { old.OaId, old.Status }, null, ct);
        }
        await tx.CommitAsync(ct);
        return await GetStatusAsync(ct);
    }

    /// <summary>Manual refresh from the admin screen.</summary>
    public async Task<ZaloOaStatus> RefreshNowAsync(CancellationToken ct)
    {
        var ok = await RefreshAsync(force: true, ct);
        await using (var conn = await _db.OpenAsync(ct))
            await _audit.WriteAsync(conn, null, "zalo.token_refreshed", "SETTINGS", null, null, new { manual = true, ok }, ct);
        var status = await GetStatusAsync(ct);
        if (!ok) throw new BusinessRuleException("zalo_token_refresh_failed", "Zalo refused to refresh the access token: " + status.LastRefreshError);
        return status;
    }

    /// <summary>Scheduled check: refreshes a token that expires within RefreshBeforeMinutes; marks EXPIRED when the refresh token is gone.</summary>
    public async Task<bool?> RunScheduledRefreshAsync(CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        var r = await LoadAsync(conn, null, ct);
        if (r is null || r.Status is ZaloSmsCodes.ConnectionStatuses.Disconnected or ZaloSmsCodes.ConnectionStatuses.Expired) return null;
        var now = _clock.UtcNow;
        if (r.Status == ZaloSmsCodes.ConnectionStatuses.Connected && r.AccessTokenExpiresAt > now.AddMinutes(_opt.RefreshBeforeMinutes)) return null;
        return await RefreshAsync(force: false, ct);
    }

    /// <summary>Refreshes the token pair (serialised: the refresh token is single use). Returns false on failure (state recorded, admins alerted on transition).</summary>
    public async Task<bool> RefreshAsync(bool force, CancellationToken ct)
    {
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("EXEC sp_getapplock @Resource='zalo-oa-token', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=60000",
            transaction: tx, cancellationToken: ct));
        var r = await LoadAsync(conn, tx, ct);
        var now = _clock.UtcNow;
        if (r is null || r.RefreshTokenEnc is null || r.Status == ZaloSmsCodes.ConnectionStatuses.Disconnected)
        {
            await tx.RollbackAsync(ct);
            throw new BusinessRuleException("zalo_not_connected", "No Zalo Official Account is connected.");
        }
        if (!force && r.Status == ZaloSmsCodes.ConnectionStatuses.Connected && r.AccessTokenExpiresAt > now.AddMinutes(_opt.RefreshBeforeMinutes))
        { await tx.CommitAsync(ct); return true; } // refreshed by a concurrent caller
        if (r.RefreshTokenExpiresAt is { } rtExp && rtExp <= now)
        {
            await FailAsync(conn, tx, r, ZaloSmsCodes.ConnectionStatuses.Expired, "The refresh token expired; reconnect the Official Account.", ct);
            await tx.CommitAsync(ct);
            return false;
        }
        TokenResponse tokens;
        if (string.IsNullOrWhiteSpace(s["appId"]) || string.IsNullOrWhiteSpace(s["appSecret"]))
            tokens = new TokenResponse(null, null, 0, "Zalo app id / app secret are not configured");
        else
            try
            {
                tokens = await TokenRequestAsync(s, new Dictionary<string, string>
                {
                    ["refresh_token"] = _protector.Unprotect(r.RefreshTokenEnc), ["app_id"] = s["appId"]!, ["grant_type"] = "refresh_token",
                }, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _log.LogWarning(ex, "Zalo OA token refresh request failed");
                tokens = new TokenResponse(null, null, 0, ex is TaskCanceledException ? "Timeout" : ex.Message);
            }
        if (tokens.Error is not null)
        {
            await FailAsync(conn, tx, r, ZaloSmsCodes.ConnectionStatuses.RefreshFailed, tokens.Error, ct);
            await tx.CommitAsync(ct);
            return false;
        }
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.ZaloOaConnections SET AccessTokenEnc=@at, RefreshTokenEnc=@rt, AccessTokenExpiresAt=@atExp,
    RefreshTokenExpiresAt=@rtExp, Status='CONNECTED', LastRefreshedAt=@now, LastRefreshError=NULL, ConsecutiveFailures=0, UpdatedAt=@now WHERE Id=1",
            new { at = _protector.Protect(tokens.AccessToken!), rt = _protector.Protect(tokens.RefreshToken!), atExp = now.AddSeconds(tokens.ExpiresIn), rtExp = now.AddDays(90), now },
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        _log.LogInformation("Zalo OA access token refreshed, valid until {ExpiresAt:o}", now.AddSeconds(tokens.ExpiresIn));
        return true;
    }

    private async Task FailAsync(SqlConnection conn, SqlTransaction tx, Row r, string status, string error, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // an access token that is still valid keeps working until it expires
        var effective = status == ZaloSmsCodes.ConnectionStatuses.RefreshFailed && r.AccessTokenExpiresAt <= now ? ZaloSmsCodes.ConnectionStatuses.Expired : status;
        await conn.ExecuteAsync(new CommandDefinition(@"UPDATE mkt.ZaloOaConnections SET Status=@effective, LastRefreshError=@error,
    ConsecutiveFailures=ConsecutiveFailures+1, UpdatedAt=@now WHERE Id=1", new { effective, error = Trunc(error, 1000), now }, tx, cancellationToken: ct));
        _log.LogError("Zalo OA token refresh failed ({Status}): {Error}", effective, error);
        await _audit.WriteAsync(conn, tx, "zalo.token_refresh_failed", "SETTINGS", null, new { r.Status }, new { status = effective, error }, ct);
        if (r.Status != effective) // alert once per transition, not on every retry
            await MessagingAlerts.NotifyManagersAsync(conn, tx, _notifier,
                effective == ZaloSmsCodes.ConnectionStatuses.Expired ? "Kết nối Zalo OA đã hết hạn" : "Không gia hạn được token Zalo OA",
                $"Tin Zalo ZNS sẽ không gửi được khi token hết hạn{(r.AccessTokenExpiresAt is { } e ? $" ({VietnamTime.ToLocal(e):HH:mm dd/MM/yyyy})" : "")}. Lỗi: {Trunc(error, 300)}. Vui lòng kết nối lại Official Account.",
                "/messaging/zalo", ct);
    }

    /// <summary>Access token for ZNS / template calls: the connected OA's token (refreshed inline when about to expire), else the manual token.</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken ct = default)
    {
        Row? r;
        await using (var conn = await _db.OpenAsync(ct)) r = await LoadAsync(conn, null, ct);
        var now = _clock.UtcNow;
        if (r is { AccessTokenEnc: not null } && r.Status is ZaloSmsCodes.ConnectionStatuses.Connected or ZaloSmsCodes.ConnectionStatuses.RefreshFailed)
        {
            if (r.AccessTokenExpiresAt <= now.AddMinutes(1) && r.RefreshTokenEnc is not null)
            {
                if (await RefreshAsync(force: false, ct))
                    await using (var conn = await _db.OpenAsync(ct)) r = await LoadAsync(conn, null, ct);
            }
            if (r is { AccessTokenEnc: not null } && r.AccessTokenExpiresAt > now) return _protector.Unprotect(r.AccessTokenEnc);
            throw new ProviderNotConfiguredException("Zalo OA access token expired; reconnect the Official Account");
        }
        var s = await _settings.GetAsync(ProviderSchemas.Zalo, ct);
        if (!string.IsNullOrWhiteSpace(s["accessToken"])) return s["accessToken"]!;
        throw new ProviderNotConfiguredException("Zalo OA is not connected");
    }

    private sealed record TokenResponse(string? AccessToken, string? RefreshToken, int ExpiresIn, string? Error);

    /// <summary>POST {oauthUrl}/access_token (form body, header secret_key = app secret). Errors come back as HTTP 200 with error / error_name.</summary>
    private async Task<TokenResponse> TokenRequestAsync(IReadOnlyDictionary<string, string?> s, Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{s["oauthUrl"]!.TrimEnd('/')}/access_token") { Content = new FormUrlEncodedContent(form) };
        req.Headers.Add("secret_key", s["appSecret"]);
        using var res = await _http.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            _log.LogWarning("Zalo OAuth HTTP {Status}: {Body}", (int)res.StatusCode, Trunc(body, 500));
            return new TokenResponse(null, null, 0, $"HTTP {(int)res.StatusCode}");
        }
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string? Str(string n) => root.TryGetProperty(n, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null) : null;
        var at = Str("access_token");
        var rt = Str("refresh_token");
        if (string.IsNullOrEmpty(at) || string.IsNullOrEmpty(rt))
        {
            var err = $"{Str("error") ?? "?"} {Str("error_name") ?? ""} {Str("error_description") ?? Str("message") ?? ""}".Trim();
            _log.LogWarning("Zalo OAuth error: {Error}", err);
            return new TokenResponse(null, null, 0, Trunc(err, 300));
        }
        var expiresIn = int.TryParse(Str("expires_in"), out var e) && e > 0 ? e : 90000;
        return new TokenResponse(at, rt, expiresIn, null);
    }

    private static string? Trunc(string? s, int n) => s is null ? null : s.Length > n ? s[..n] : s;
}

/// <summary>Refreshes the Zalo OA token before it expires (actor: scheduler).</summary>
public sealed class ZaloOaTokenWorker : BackgroundService
{
    private readonly IServiceProvider _root;
    private readonly ZaloSmsOptions _opt;
    private readonly ILogger<ZaloOaTokenWorker> _log;
    public ZaloOaTokenWorker(IServiceProvider root, ZaloSmsOptions opt, ILogger<ZaloOaTokenWorker> log) { _root = root; _opt = opt; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = ActorScope.Create(_root, ActorScope.Scheduler);
                await scope.ServiceProvider.GetRequiredService<ZaloOaService>().RunScheduledRefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Zalo OA token refresh check failed"); }
            try { await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, _opt.TokenWorkerIntervalMinutes)), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}

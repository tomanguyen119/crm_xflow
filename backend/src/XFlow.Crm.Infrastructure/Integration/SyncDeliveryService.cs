using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Delivers due intg.IntegrationSyncLogs rows to the websites' callback URLs (signed), with exponential backoff.</summary>
public sealed class SyncDeliveryService
{
    public const string HttpClientName = "integration-sync";
    private readonly IDbConnectionFactory _db;
    private readonly IHttpClientFactory _http;
    private readonly ISecretProtector _protector;
    private readonly IClock _clock;
    private readonly ILogger<SyncDeliveryService> _log;

    public SyncDeliveryService(IDbConnectionFactory db, IHttpClientFactory http, ISecretProtector protector, IClock clock, ILogger<SyncDeliveryService> log)
    {
        _db = db; _http = http; _protector = protector; _clock = clock; _log = log;
    }

    private sealed class DueDelivery
    {
        public long Id { get; set; }
        public long ApplicationId { get; set; }
        public string EventType { get; set; } = "";
        public string PayloadJson { get; set; } = "";
        public int Attempts { get; set; }
        public string? CallbackUrl { get; set; }
        public string? CallbackSecretEnc { get; set; }
        public bool SyncEnabled { get; set; }
        public bool IsActive { get; set; }
        public long? SubscriptionId { get; set; }
    }

    /// <summary>Claims and delivers due callbacks once. Returns the number of rows processed.</summary>
    public Task<int> DeliverDueAsync(int batchSize = 50, CancellationToken ct = default) => DeliverAsync(batchSize, null, ct);

    /// <summary>Delivers one specific due row now (subscription test / redelivery from the admin screen).</summary>
    public Task<int> DeliverNowAsync(long syncLogId, CancellationToken ct = default) => DeliverAsync(1, syncLogId, ct);

    private async Task<int> DeliverAsync(int batchSize, long? onlyId, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        List<DueDelivery> due;
        await using (var conn = await _db.OpenAsync(ct))
        {
            var ids = (await conn.QueryAsync<long>(new CommandDefinition(@"
SET TRANSACTION ISOLATION LEVEL READ COMMITTED; -- pooled connections keep the last isolation level; READPAST needs READ COMMITTED
UPDATE TOP (@batchSize) intg.IntegrationSyncLogs WITH (READPAST, UPDLOCK, ROWLOCK)
SET LockedUntil = DATEADD(MINUTE, 2, @now)
OUTPUT INSERTED.Id
WHERE Status IN ('PENDING','FAILED') AND NextAttemptAt <= @now AND (LockedUntil IS NULL OR LockedUntil < @now) AND (@onlyId IS NULL OR Id = @onlyId)",
                new { batchSize, now, onlyId }, cancellationToken: ct))).ToList();
            if (ids.Count == 0) return 0;
            due = (await conn.QueryAsync<DueDelivery>(new CommandDefinition(@"
SELECT s.Id, s.ApplicationId, s.EventType, s.PayloadJson, s.Attempts, s.SubscriptionId,
       CASE WHEN s.SubscriptionId IS NULL THEN a.CallbackUrl ELSE ws.Url END AS CallbackUrl,
       CASE WHEN s.SubscriptionId IS NULL THEN a.CallbackSecretEnc ELSE ws.SecretEnc END AS CallbackSecretEnc,
       CASE WHEN s.SubscriptionId IS NULL THEN a.SyncEnabled ELSE ws.IsActive END AS SyncEnabled, a.IsActive
FROM intg.IntegrationSyncLogs s JOIN intg.IntegrationApplications a ON a.Id = s.ApplicationId
LEFT JOIN intg.WebhookSubscriptions ws ON ws.Id = s.SubscriptionId
WHERE s.Id IN @ids ORDER BY s.Id", new { ids }, cancellationToken: ct))).ToList();
        }

        foreach (var d in due)
        {
            ct.ThrowIfCancellationRequested();
            await DeliverOneAsync(d, ct);
        }
        return due.Count;
    }

    private async Task DeliverOneAsync(DueDelivery d, CancellationToken ct)
    {
        if (!d.IsActive || !d.SyncEnabled || string.IsNullOrWhiteSpace(d.CallbackUrl))
        {
            await FinishAsync(d.Id, SyncStatuses.Skipped, d.Attempts, null, "Sync disabled or callback URL not configured at delivery time.", null, ct);
            return;
        }
        if (string.IsNullOrEmpty(d.CallbackSecretEnc))
        {
            await RecordFailureAsync(d, null, "Callback secret is not configured (rotate the callback secret).", ct);
            return;
        }

        int? status = null;
        string? error;
        try
        {
            var uri = new Uri(d.CallbackUrl);
            var body = Encoding.UTF8.GetBytes(d.PayloadJson);
            var ts = new DateTimeOffset(DateTime.SpecifyKind(_clock.UtcNow, DateTimeKind.Utc)).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var signature = RequestSigning.Sign(_protector.Unprotect(d.CallbackSecretEnc), ts, "POST", uri.AbsolutePath, body);
            using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(body) };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            req.Headers.Add("X-XFlow-Event", d.EventType);
            req.Headers.Add("X-XFlow-Delivery", d.Id.ToString(CultureInfo.InvariantCulture));
            req.Headers.Add("X-XFlow-Origin", "crm");
            if (d.SubscriptionId is { } subId) req.Headers.Add("X-XFlow-Subscription", subId.ToString(CultureInfo.InvariantCulture));
            req.Headers.Add("X-Timestamp", ts);
            req.Headers.Add("X-Signature", signature);
            req.Headers.UserAgent.ParseAdd("xFlow-CRM-Sync/1.0");

            using var res = await _http.CreateClient(HttpClientName).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            status = (int)res.StatusCode;
            if (res.IsSuccessStatusCode)
            {
                await FinishAsync(d.Id, SyncStatuses.Sent, d.Attempts + 1, status, null, _clock.UtcNow, ct);
                if (d.SubscriptionId is { } sid)
                {
                    await using var conn = await _db.OpenAsync(ct);
                    await conn.ExecuteAsync(new CommandDefinition("UPDATE intg.WebhookSubscriptions SET LastDeliveryAt = @now WHERE Id = @sid",
                        new { now = _clock.UtcNow, sid }, cancellationToken: ct));
                }
                _log.LogInformation("Sync delivery {DeliveryId} ({EventType}) → app {AppId}: HTTP {Status}", d.Id, d.EventType, d.ApplicationId, status);
                return;
            }
            error = $"HTTP {status} {res.ReasonPhrase}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            error = ex is TaskCanceledException ? "Timeout" : $"{ex.GetType().Name}: {ex.Message}";
        }
        await RecordFailureAsync(d, status, error, ct);
    }

    private async Task RecordFailureAsync(DueDelivery d, int? httpStatus, string? error, CancellationToken ct)
    {
        var attempts = d.Attempts + 1;
        var dead = attempts >= SyncRetryPolicy.MaxAttempts;
        var next = _clock.UtcNow.Add(SyncRetryPolicy.DelayAfter(attempts));
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationSyncLogs SET Status = @status, Attempts = @attempts, NextAttemptAt = @next, LockedUntil = NULL,
    ResponseStatus = @httpStatus, LastError = @error WHERE Id = @id",
            new { id = d.Id, status = dead ? SyncStatuses.Dead : SyncStatuses.Failed, attempts, next, httpStatus, error = error?.Length > 2000 ? error[..2000] : error },
            cancellationToken: ct));
        _log.LogWarning("Sync delivery {DeliveryId} ({EventType}) → app {AppId} failed (attempt {Attempt}): {Error}{Dead}",
            d.Id, d.EventType, d.ApplicationId, attempts, error, dead ? " – giving up (DEAD)" : "");
    }

    private async Task FinishAsync(long id, string status, int attempts, int? httpStatus, string? error, DateTime? sentAt, CancellationToken ct)
    {
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE intg.IntegrationSyncLogs SET Status = @status, Attempts = @attempts, LockedUntil = NULL, ResponseStatus = @httpStatus,
    LastError = @error, SentAt = @sentAt WHERE Id = @id",
            new { id, status, attempts, httpStatus, error, sentAt }, cancellationToken: ct));
    }
}

/// <summary>Runs <see cref="SyncDeliveryService.DeliverDueAsync"/> periodically when Workers:Enabled (default true).</summary>
public sealed class SyncDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _cfg;
    private readonly IntegrationOptions _opt;
    private readonly ILogger<SyncDeliveryWorker> _log;

    public SyncDeliveryWorker(IServiceScopeFactory scopes, IConfiguration cfg, IOptions<IntegrationOptions> opt, ILogger<SyncDeliveryWorker> log)
    {
        _scopes = scopes; _cfg = cfg; _opt = opt.Value; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_cfg.GetValue("Workers:Enabled", true)) return;
        var interval = TimeSpan.FromSeconds(Math.Max(1, _opt.DeliveryIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<SyncDeliveryService>();
                while (await svc.DeliverDueAsync(50, stoppingToken) == 50) { }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Integration sync delivery run failed"); }
            try { await Task.Delay(interval, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}

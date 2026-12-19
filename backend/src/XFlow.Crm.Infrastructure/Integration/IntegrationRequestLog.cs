using System.Text;
using Dapper;
using Microsoft.Data.SqlClient;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Security;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

/// <summary>Outcome of reserving an idempotency key.</summary>
public abstract record IdempotencyDecision
{
    public sealed record Proceed(long RequestId) : IdempotencyDecision;
    public sealed record Replay(long RequestId, int HttpStatus, string ResultJson) : IdempotencyDecision;
    public sealed record Conflict(string Message) : IdempotencyDecision;
}

/// <summary>Writes intg.IntegrationRequests: every inbound call (accepted or rejected) with secrets stripped from the payload.</summary>
public sealed class IntegrationRequestLog
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    public IntegrationRequestLog(IDbConnectionFactory db, IClock clock) { _db = db; _clock = clock; }

    private sealed class ExistingRequest
    {
        public long Id { get; set; }
        public string RequestHash { get; set; } = "";
        public string Status { get; set; } = "";
        public int? HttpStatus { get; set; }
        public string? ResultJson { get; set; }
        public string Endpoint { get; set; } = "";
    }

    private static string Synthetic(string kind) => $"~{kind}-{Guid.NewGuid():N}";
    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>Logs a request that was rejected before any business processing (auth, validation, malformed body).</summary>
    public async Task<long> LogRejectedAsync(long applicationId, string endpoint, string? clientKey, byte[] body, int httpStatus,
        string error, string? ip, string? userAgent, CancellationToken ct = default)
    {
        CrmTelemetry.RecordIntegrationRequest(endpoint, IntegrationRequestStatuses.Rejected, httpStatus);
        await using var conn = await _db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.IntegrationRequests (ApplicationId, Endpoint, IdempotencyKey, ClientIdempotencyKey, RequestHash, PayloadJson, Status,
    HttpStatus, ErrorMessage, IpAddress, UserAgent, ProcessedAt)
OUTPUT INSERTED.Id
VALUES (@applicationId, @endpoint, @key, @clientKey, @hash, @payload, 'REJECTED', @httpStatus, @error, @ip, @ua, @now)",
            new
            {
                applicationId, endpoint = Trunc(endpoint, 100), key = Synthetic("rej"), clientKey = Trunc(clientKey, 100),
                hash = RequestSigning.Sha256Hex(body), payload = PayloadSanitizer.Sanitize(Encoding.UTF8.GetString(body)),
                httpStatus, error = Trunc(error, 2000), ip = Trunc(ip, 64), ua = Trunc(userAgent, 300), now = _clock.UtcNow
            }, cancellationToken: ct));
    }

    /// <summary>Logs a processed call that needs no idempotency reservation (reads, licence activation / verification).</summary>
    public async Task<long> LogProcessedAsync(IntegrationCaller caller, string endpoint, string payloadJson, int httpStatus, string resultJson,
        string? entityType, long? entityId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.IntegrationRequests (ApplicationId, Endpoint, IdempotencyKey, RequestHash, PayloadJson, Status, HttpStatus, ResultJson,
    ResultEntityType, ResultEntityId, IpAddress, UserAgent, ProcessedAt)
OUTPUT INSERTED.Id
VALUES (@app, @endpoint, @key, @hash, @payload, 'PROCESSED', @httpStatus, @resultJson, @entityType, @entityId, @ip, @ua, @now)",
            new
            {
                app = caller.ApplicationId, endpoint = Trunc(endpoint, 100), key = Synthetic("ok"), hash = RequestSigning.Sha256Hex(payloadJson),
                payload = PayloadSanitizer.Sanitize(payloadJson), httpStatus, resultJson, entityType, entityId,
                ip = Trunc(caller.IpAddress, 64), ua = Trunc(caller.UserAgent, 300), now = _clock.UtcNow
            }, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("UPDATE intg.IntegrationApplications SET LastRequestAt = @now WHERE Id = @app",
            new { now = _clock.UtcNow, app = caller.ApplicationId }, cancellationToken: ct));
        CrmTelemetry.RecordIntegrationRequest(endpoint, IntegrationRequestStatuses.Processed, httpStatus);
        return id;
    }

    /// <summary>
    /// Reserves (application, Idempotency-Key). Same key + same body hash → replay of the stored response;
    /// same key + different body → conflict; key still being processed → conflict.
    /// </summary>
    public async Task<IdempotencyDecision> BeginAsync(IntegrationCaller caller, string endpoint, string key, byte[] body, CancellationToken ct = default)
    {
        var hash = RequestSigning.Sha256Hex(body);
        await using var conn = await _db.OpenAsync(ct);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var existing = await conn.QuerySingleOrDefaultAsync<ExistingRequest>(
                new CommandDefinition(@"SELECT Id, RequestHash, Status, HttpStatus, ResultJson, Endpoint FROM intg.IntegrationRequests
WHERE ApplicationId = @app AND IdempotencyKey = @key", new { app = caller.ApplicationId, key }, cancellationToken: ct));
            if (existing is not null)
            {
                if (!string.Equals(existing.RequestHash.Trim(), hash, StringComparison.OrdinalIgnoreCase) || existing.Endpoint != endpoint)
                    return new IdempotencyDecision.Conflict("Idempotency-Key was already used with a different request body.");
                if (existing.Status == IntegrationRequestStatuses.Processed && existing.ResultJson is not null)
                {
                    CrmTelemetry.RecordIntegrationRequest(endpoint, "REPLAYED", existing.HttpStatus ?? 200);
                    return new IdempotencyDecision.Replay(existing.Id, existing.HttpStatus ?? 200, existing.ResultJson);
                }
                return new IdempotencyDecision.Conflict("A request with this Idempotency-Key is still being processed; retry later.");
            }
            try
            {
                var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO intg.IntegrationRequests (ApplicationId, Endpoint, IdempotencyKey, ClientIdempotencyKey, RequestHash, PayloadJson, Status, IpAddress, UserAgent)
OUTPUT INSERTED.Id
VALUES (@app, @endpoint, @key, @key, @hash, @payload, 'ACCEPTED', @ip, @ua)",
                    new
                    {
                        app = caller.ApplicationId, endpoint, key, hash, payload = PayloadSanitizer.Sanitize(Encoding.UTF8.GetString(body)),
                        ip = Trunc(caller.IpAddress, 64), ua = Trunc(caller.UserAgent, 300)
                    }, cancellationToken: ct));
                await conn.ExecuteAsync(new CommandDefinition("UPDATE intg.IntegrationApplications SET LastRequestAt = @now WHERE Id = @app",
                    new { now = _clock.UtcNow, app = caller.ApplicationId }, cancellationToken: ct));
                return new IdempotencyDecision.Proceed(id);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                // concurrent request with the same key won the race: re-read and decide
            }
        }
        return new IdempotencyDecision.Conflict("A request with this Idempotency-Key is still being processed; retry later.");
    }

    public async Task CompleteAsync(long requestId, int httpStatus, string resultJson, string? entityType, long? entityId, bool isDuplicateLead,
        CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var endpoint = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(@"
UPDATE intg.IntegrationRequests SET Status = 'PROCESSED', HttpStatus = @httpStatus, ResultJson = @resultJson, ResultEntityType = @entityType,
    ResultEntityId = @entityId, IsDuplicateLead = @isDuplicateLead, ProcessedAt = @now OUTPUT INSERTED.Endpoint WHERE Id = @requestId",
            new { requestId, httpStatus, resultJson, entityType, entityId, isDuplicateLead, now = _clock.UtcNow }, cancellationToken: ct));
        CrmTelemetry.RecordIntegrationRequest(endpoint ?? "", isDuplicateLead ? "DUPLICATE" : IntegrationRequestStatuses.Processed, httpStatus);
    }

    /// <summary>Marks the request REJECTED/FAILED and frees the idempotency key so that the website can retry with the same key.</summary>
    public async Task FailAsync(long requestId, string status, int httpStatus, string error, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(CancellationToken.None);
        var endpoint = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(@"
UPDATE intg.IntegrationRequests SET Status = @status, HttpStatus = @httpStatus, ErrorMessage = @error, IdempotencyKey = @freed, ProcessedAt = @now
OUTPUT INSERTED.Endpoint WHERE Id = @requestId",
            new { requestId, status, httpStatus, error = Trunc(error, 2000), freed = Synthetic(status == IntegrationRequestStatuses.Rejected ? "rej" : "fail"), now = _clock.UtcNow },
            cancellationToken: CancellationToken.None));
        CrmTelemetry.RecordIntegrationRequest(endpoint ?? "", status, httpStatus);
    }
}

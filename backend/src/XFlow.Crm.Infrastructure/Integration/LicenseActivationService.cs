using System.Data;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Domain;
using XFlow.Crm.Core.Integration;
using XFlow.Crm.Core.Sales;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Integration;

public sealed class LicenseActivationDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public long ContractId { get; set; }
    public string ContractCode { get; set; } = "";
    public long? ContractItemId { get; set; }
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public long ProductId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public long? ApplicationId { get; set; }
    public string? ApplicationCode { get; set; }
    public string KeyLast4 { get; set; } = "";
    public string MaskedKey => $"XFL-•••••-•••••-•••••-•{KeyLast4}";
    public string Status { get; set; } = "";
    public DateTime? ExpiresAt { get; set; }
    public string? ActivatedDomain { get; set; }
    public string? InstanceId { get; set; }
    public DateTime? ActivatedAt { get; set; }
    public DateTime? LastVerifiedAt { get; set; }
    public string? StatusReason { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed record IssueLicenseRequest(long? ContractId, long? ContractItemId, long? ProductId, long? ApplicationId, DateTime? ExpiresAt, string? Notes);
public sealed record IssuedLicenseDto(LicenseActivationDto License, string ActivationKey);
public sealed record LicenseKeyDto(string ActivationKey);
public sealed record LicenseReasonRequest(string? Reason);

/// <summary>
/// Licence activation keys of signed contracts (sales.LicenseActivations). Staff issue a key per licence line; the website
/// activates it on one domain / instance through the public API (license.activate) and can verify it (license.read).
/// Status changes publish license.status_changed for webhook subscriptions. Visibility: contracts.view within data scope;
/// changes need licenses.manage.
/// </summary>
public sealed partial class LicenseActivationService
{
    private readonly IDbConnectionFactory _db;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly IEventPublisher _events;
    private readonly ISecretProtector _protector;
    private readonly IClock _clock;
    private readonly ILogger<LicenseActivationService> _log;

    public LicenseActivationService(IDbConnectionFactory db, ICurrentUser user, IAuditWriter audit, IEventPublisher events, ISecretProtector protector,
        IClock clock, ILogger<LicenseActivationService> log)
    {
        _db = db; _user = user; _audit = audit; _events = events; _protector = protector; _clock = clock; _log = log;
    }

    private const string Columns = @"x.Id, x.Code, x.ContractId, c.Code AS ContractCode, x.ContractItemId, x.CustomerId, cu.Name AS CustomerName, x.ProductId,
    pr.Code AS ProductCode, pr.Name AS ProductName, x.ApplicationId, a.Code AS ApplicationCode, x.KeyLast4, x.Status, x.ExpiresAt, x.ActivatedDomain,
    x.InstanceId, x.ActivatedAt, x.LastVerifiedAt, x.StatusReason, x.Notes, x.CreatedAt";
    private const string From = @"sales.LicenseActivations x
JOIN sales.Contracts c ON c.Id = x.ContractId
JOIN crm.Customers cu ON cu.Id = x.CustomerId
JOIN crm.Products pr ON pr.Id = x.ProductId
LEFT JOIN intg.IntegrationApplications a ON a.Id = x.ApplicationId";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public async Task<IReadOnlyList<LicenseActivationDto>> ListAsync(long? contractId, long? customerId, CancellationToken ct = default)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("contractId", contractId);
        p.Add("customerId", customerId);
        await using var conn = await _db.OpenAsync(ct);
        return (await conn.QueryAsync<LicenseActivationDto>(new CommandDefinition($@"SELECT {Columns} FROM {From}
WHERE c.IsDeleted = 0 AND {scope} AND (@contractId IS NULL OR x.ContractId = @contractId) AND (@customerId IS NULL OR x.CustomerId = @customerId)
ORDER BY x.Id DESC", p, cancellationToken: ct))).ToList();
    }

    private async Task<LicenseActivationDto> LoadAsync(IDbConnection conn, IDbTransaction? tx, long id, CancellationToken ct)
    {
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", id);
        return await conn.QuerySingleOrDefaultAsync<LicenseActivationDto>(new CommandDefinition(
            $"SELECT {Columns} FROM {From} WHERE x.Id = @id AND c.IsDeleted = 0 AND {scope}", p, tx, cancellationToken: ct))
            ?? throw new NotFoundException("LicenseActivation", id);
    }

    public async Task<LicenseActivationDto> GetAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await LoadAsync(conn, null, id, ct);
    }

    private sealed class ContractRow
    {
        public long Id { get; set; }
        public long CustomerId { get; set; }
        public string Status { get; set; } = "";
        public DateTime? EndDate { get; set; }
    }

    private sealed class LineRow { public long Id { get; set; } public long ProductId { get; set; } public string LicenseModel { get; set; } = ""; }

    public async Task<IssuedLicenseDto> IssueAsync(IssueLicenseRequest r, CancellationToken ct = default)
    {
        if (r.ContractId is null) throw ValidationException.For("contractId", "Hợp đồng là bắt buộc / contractId is required.");
        if (r.ContractItemId is null && r.ProductId is null) throw ValidationException.For("productId", "Chọn dòng bản quyền hoặc sản phẩm / contractItemId or productId is required.");
        if (Clean(r.Notes) is { Length: > 1000 }) throw ValidationException.For("notes", "≤ 1000");
        await using var conn = await _db.OpenAsync(ct);
        var (scope, p) = DataScopeFilter.For(_user, "c.OwnerUserId");
        p.Add("id", r.ContractId);
        var contract = await conn.QuerySingleOrDefaultAsync<ContractRow>(new CommandDefinition(
            $"SELECT c.Id, c.CustomerId, c.Status, c.EndDate FROM sales.Contracts c WHERE c.Id = @id AND c.IsDeleted = 0 AND {scope}", p, cancellationToken: ct))
            ?? throw new NotFoundException("Contract", r.ContractId.Value);
        if (!ContractStatuses.Payable.Contains(contract.Status))
            throw new BusinessRuleException("license_contract_not_signed", "Activation keys can only be issued for signed contracts.");
        var line = await conn.QueryFirstOrDefaultAsync<LineRow>(new CommandDefinition(@"
SELECT TOP 1 i.Id, i.ProductId, pr.LicenseModel FROM sales.ContractItems i JOIN crm.Products pr ON pr.Id = i.ProductId
WHERE i.ContractId = @contractId AND i.ItemType IN ('LICENSE','UPGRADE') AND i.ProductId IS NOT NULL
  AND (@itemId IS NULL OR i.Id = @itemId) AND (@productId IS NULL OR i.ProductId = @productId)
ORDER BY i.LineNumber", new { contractId = contract.Id, itemId = r.ContractItemId, productId = r.ProductId }, cancellationToken: ct))
            ?? throw new BusinessRuleException("license_line_not_found", "The contract has no licence line for this product.");
        var today = VietnamTime.Today(_clock);
        var expires = r.ExpiresAt?.Date ?? (line.LicenseModel == "SUBSCRIPTION" ? contract.EndDate?.Date : null);
        if (expires is { } e && e < today) throw ValidationException.For("expiresAt", "Ngày hết hạn không được ở quá khứ / expiresAt must not be in the past.");
        if (r.ApplicationId is { } appId && await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM intg.IntegrationApplications WHERE Id = @appId", new { appId }, cancellationToken: ct)) == 0)
            throw ValidationException.For("applicationId", "Ứng dụng không tồn tại / application not found.");

        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        string key;
        long id;
        for (var attempt = 0; ; attempt++)
        {
            key = ActivationKeys.Generate();
            try
            {
                id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sales.LicenseActivations (ContractId, ContractItemId, CustomerId, ProductId, ApplicationId, KeyHash, KeyEnc, KeyLast4, ExpiresAt, Notes, CreatedAt, CreatedBy)
OUTPUT INSERTED.Id VALUES (@contractId, @itemId, @customerId, @productId, @appId, @hash, @enc, @last4, @expires, @notes, @now, @userId)",
                    new
                    {
                        contractId = contract.Id, itemId = line.Id, customerId = contract.CustomerId, productId = line.ProductId, appId = r.ApplicationId,
                        hash = ActivationKeys.Hash(key), enc = _protector.Protect(key), last4 = key[^4..], expires, notes = Clean(r.Notes),
                        now = _clock.UtcNow, userId = _user.UserId
                    }, tx, cancellationToken: ct));
                break;
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627 && attempt < 3) { /* astronomically unlikely key collision: retry */ }
        }
        await PublishAsync(conn, tx, id, null, LicenseStatuses.Issued, null, ct);
        await _audit.WriteAsync(conn, tx, "ISSUE", "LICENSE_ACTIVATION", id, null,
            new { contractId = contract.Id, contractItemId = line.Id, productId = line.ProductId, r.ApplicationId, expires, keyLast4 = key[^4..] }, ct);
        await tx.CommitAsync(ct);
        return new IssuedLicenseDto(await LoadAsync(conn, null, id, ct), key);
    }

    /// <summary>Shows the full activation key again (to send it to the customer). Audited.</summary>
    public async Task<LicenseKeyDto> RevealAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var dto = await LoadAsync(conn, null, id, ct);
        var enc = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT KeyEnc FROM sales.LicenseActivations WHERE Id = @id", new { id }, cancellationToken: ct));
        await _audit.WriteAsync(conn, null, "REVEAL_KEY", "LICENSE_ACTIVATION", id, null, new { dto.Code }, ct);
        return new LicenseKeyDto(_protector.Unprotect(enc!));
    }

    private sealed class LicState
    {
        public long Id { get; set; }
        public string Status { get; set; } = "";
        public string? InstanceId { get; set; }
        public DateTime? ExpiresAt { get; set; }
    }

    private async Task<LicenseActivationDto> ChangeAsync(long id, string action, Func<LicState, (string NewStatus, bool ClearBinding)> decide, string? reason,
        bool reasonRequired, CancellationToken ct)
    {
        reason = Clean(reason);
        if (reasonRequired && reason is null) throw ValidationException.For("reason", "Lý do là bắt buộc / reason is required.");
        if (reason is { Length: > 1000 }) throw ValidationException.For("reason", "≤ 1000");
        await using var conn = await _db.OpenAsync(ct);
        await LoadAsync(conn, null, id, ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var s = await conn.QuerySingleAsync<LicState>(new CommandDefinition(
            "SELECT Id, Status, InstanceId, ExpiresAt FROM sales.LicenseActivations WITH (UPDLOCK, ROWLOCK) WHERE Id = @id", new { id }, tx, cancellationToken: ct));
        var (to, clear) = decide(s);
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.LicenseActivations SET Status = @to, StatusReason = @reason, UpdatedAt = @now, UpdatedBy = @userId,
    ActivatedDomain = CASE WHEN @clear = 1 THEN NULL ELSE ActivatedDomain END, InstanceId = CASE WHEN @clear = 1 THEN NULL ELSE InstanceId END,
    ActivatedAt = CASE WHEN @clear = 1 THEN NULL ELSE ActivatedAt END WHERE Id = @id",
            new { id, to, reason, clear, now = _clock.UtcNow, userId = _user.UserId }, tx, cancellationToken: ct));
        await PublishAsync(conn, tx, id, s.Status, to, null, ct);
        await _audit.WriteAsync(conn, tx, action, "LICENSE_ACTIVATION", id, new { s.Status, s.InstanceId }, new { Status = to, reason, bindingCleared = clear }, ct);
        await tx.CommitAsync(ct);
        return await LoadAsync(conn, null, id, ct);
    }

    private static BusinessRuleException InvalidTransition(string from, string to) =>
        new("license_invalid_transition", $"A {from} licence cannot be changed to {to}.");

    public Task<LicenseActivationDto> SuspendAsync(long id, string? reason, CancellationToken ct = default) =>
        ChangeAsync(id, "SUSPEND", s => s.Status is LicenseStatuses.Issued or LicenseStatuses.Active
            ? (LicenseStatuses.Suspended, false) : throw InvalidTransition(s.Status, LicenseStatuses.Suspended), reason, true, ct);

    public Task<LicenseActivationDto> ReinstateAsync(long id, CancellationToken ct = default) =>
        ChangeAsync(id, "REINSTATE", s =>
        {
            if (s.Status != LicenseStatuses.Suspended) throw InvalidTransition(s.Status, LicenseStatuses.Active);
            if (s.ExpiresAt is { } e && e < VietnamTime.Today(_clock)) throw new BusinessRuleException("license_expired", "The licence has expired.");
            return (s.InstanceId is null ? LicenseStatuses.Issued : LicenseStatuses.Active, false);
        }, null, false, ct);

    public Task<LicenseActivationDto> RevokeAsync(long id, string? reason, CancellationToken ct = default) =>
        ChangeAsync(id, "REVOKE", s => s.Status != LicenseStatuses.Revoked
            ? (LicenseStatuses.Revoked, false) : throw InvalidTransition(s.Status, LicenseStatuses.Revoked), reason, true, ct);

    /// <summary>Releases the domain / instance binding so that the key can be activated on another server.</summary>
    public Task<LicenseActivationDto> ResetBindingAsync(long id, string? reason, CancellationToken ct = default) =>
        ChangeAsync(id, "RESET_BINDING", s => s.Status == LicenseStatuses.Active
            ? (LicenseStatuses.Issued, true) : throw InvalidTransition(s.Status, LicenseStatuses.Issued), reason, false, ct);

    private Task PublishAsync(IDbConnection conn, IDbTransaction tx, long id, string? from, string to, long? originApp, CancellationToken ct) =>
        _events.PublishAsync(conn, tx, new DomainEventMessage(OutboundEvents.LicenseStatusChanged, "LICENSE_ACTIVATION", id,
            new { licenseId = id, from, to }, ActorUserId: _user.UserId, OriginApplicationId: originApp), ct);

    // ------------------------------------------------------------------ public API (websites)
    [GeneratedRegex(@"^(?=.{1,255}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$")] private static partial Regex DomainRegex();

    private sealed class PublicLic
    {
        public long Id { get; set; }
        public string Code { get; set; } = "";
        public string Status { get; set; } = "";
        public long? ApplicationId { get; set; }
        public string? InstanceId { get; set; }
        public string? ActivatedDomain { get; set; }
        public DateTime? ActivatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public string ProductCode { get; set; } = "";
        public string ProductLine { get; set; } = "";
    }

    private static (string? Key, string? Instance, string? Domain, Dictionary<string, string[]> Errors) ReadBody(JsonObject? body, bool domainAllowed)
    {
        var errors = new Dictionary<string, string[]>();
        string? Str(string n) => body is not null && body.TryGetPropertyValue(n, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
        if (body is null) errors["body"] = new[] { "Body phải là JSON object / body must be a JSON object." };
        var key = ActivationKeys.Normalize(Str("activationKey"));
        if (key is null) errors["activationKey"] = new[] { "activationKey là bắt buộc / activationKey is required." };
        var instance = Str("instanceId");
        if (instance is null || instance.Length > 200) errors["instanceId"] = new[] { "instanceId là bắt buộc, ≤ 200 ký tự / required (max 200)." };
        var domain = domainAllowed ? Str("domain")?.ToLowerInvariant() : null;
        if (domain is not null && !DomainRegex().IsMatch(domain)) errors["domain"] = new[] { "Tên miền không hợp lệ / invalid domain." };
        return (key, instance, domain, errors);
    }

    private async Task<PublicLic> FindForCallerAsync(IDbConnection conn, IDbTransaction? tx, IntegrationCaller caller, string key, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<PublicLic>(new CommandDefinition(@"
SELECT x.Id, x.Code, x.Status, x.ApplicationId, x.InstanceId, x.ActivatedDomain, x.ActivatedAt, x.ExpiresAt, pr.Code AS ProductCode, pr.ProductLine
FROM sales.LicenseActivations x WITH (UPDLOCK, ROWLOCK) JOIN crm.Products pr ON pr.Id = x.ProductId
WHERE x.KeyHash = @hash AND (x.ApplicationId IS NULL OR x.ApplicationId = @app)",
            new { hash = ActivationKeys.Hash(key), app = caller.ApplicationId }, tx, cancellationToken: ct))
        ?? throw new NotFoundException("License", key[^4..]);

    private static JsonObject Describe(PublicLic l, bool valid) => new()
    {
        ["licenseCode"] = l.Code, ["valid"] = valid, ["status"] = LicenseStatuses.SyncStatus(l.Status),
        ["statusLabel"] = LicenseStatuses.SyncLabels[LicenseStatuses.SyncStatus(l.Status)],
        ["productCode"] = l.ProductCode, ["productLine"] = l.ProductLine, ["domain"] = l.ActivatedDomain, ["instanceId"] = l.InstanceId,
        ["activatedAt"] = l.ActivatedAt is { } a ? DateTime.SpecifyKind(a, DateTimeKind.Utc) : null,
        ["expiresAt"] = l.ExpiresAt?.ToString("yyyy-MM-dd"),
    };

    /// <summary>POST licenses/activate: binds the key to { instanceId, domain }. Idempotent for the same instance.</summary>
    public async Task<JsonObject> ActivateFromWebsiteAsync(IntegrationCaller caller, JsonObject? body, CancellationToken ct = default)
    {
        var (key, instance, domain, errors) = ReadBody(body, true);
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var l = await FindForCallerAsync(conn, tx, caller, key!, ct);
        var today = VietnamTime.Today(_clock);
        if (l.ExpiresAt is { } e && e < today || l.Status == LicenseStatuses.Expired)
            throw new BusinessRuleException("license_expired", "The licence has expired.");
        if (l.Status is LicenseStatuses.Suspended or LicenseStatuses.Revoked)
            throw new BusinessRuleException("license_not_active", "The licence is suspended or revoked.");
        if (l.Status == LicenseStatuses.Active)
        {
            if (!string.Equals(l.InstanceId, instance, StringComparison.Ordinal))
                throw new BusinessRuleException("license_already_activated", "The licence is already activated on another instance.");
            await tx.CommitAsync(ct);
            return Describe(l, true);
        }
        var now = _clock.UtcNow;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sales.LicenseActivations SET Status = 'ACTIVE', InstanceId = @instance, ActivatedDomain = @domain, ActivatedAt = @now, LastVerifiedAt = @now,
    UpdatedAt = @now WHERE Id = @id", new { id = l.Id, instance, domain, now }, tx, cancellationToken: ct));
        await PublishAsync(conn, tx, l.Id, l.Status, LicenseStatuses.Active, caller.ApplicationId, ct);
        await _audit.WriteAsync(conn, tx, "ACTIVATE_FROM_WEBSITE", "LICENSE_ACTIVATION", l.Id, new { l.Status },
            new { Status = LicenseStatuses.Active, instance, domain, caller.Code }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Licence {Code} activated by {App} on {Instance} ({Domain})", l.Code, caller.Code, instance, domain);
        l.Status = LicenseStatuses.Active; l.InstanceId = instance; l.ActivatedDomain = domain; l.ActivatedAt = now;
        return Describe(l, true);
    }

    /// <summary>POST licenses/verify: valid = ACTIVE, bound to this instance and not expired.</summary>
    public async Task<JsonObject> VerifyFromWebsiteAsync(IntegrationCaller caller, JsonObject? body, CancellationToken ct = default)
    {
        var (key, instance, _, errors) = ReadBody(body, false);
        if (errors.Count > 0) throw new ValidationException("One or more fields are invalid.", errors);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var l = await FindForCallerAsync(conn, tx, caller, key!, ct);
        var valid = l.Status == LicenseStatuses.Active && string.Equals(l.InstanceId, instance, StringComparison.Ordinal)
            && (l.ExpiresAt is null || l.ExpiresAt >= VietnamTime.Today(_clock));
        if (valid)
            await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.LicenseActivations SET LastVerifiedAt = @now WHERE Id = @id",
                new { id = l.Id, now = _clock.UtcNow }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Describe(l, valid);
    }

    // ------------------------------------------------------------------ daily expiry
    public async Task<int> ExpireDueAsync(CancellationToken ct = default)
    {
        var today = VietnamTime.Today(_clock);
        await using var conn = await _db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var due = (await conn.QueryAsync<LicState>(new CommandDefinition(@"
SELECT Id, Status FROM sales.LicenseActivations WITH (UPDLOCK, READPAST)
WHERE Status IN ('ISSUED','ACTIVE','SUSPENDED') AND ExpiresAt < @today", new { today }, tx, cancellationToken: ct))).ToList();
        foreach (var (id, status) in due.Select(d => (d.Id, d.Status)))
        {
            await conn.ExecuteAsync(new CommandDefinition("UPDATE sales.LicenseActivations SET Status = 'EXPIRED', UpdatedAt = @now WHERE Id = @id",
                new { id, now = _clock.UtcNow }, tx, cancellationToken: ct));
            await _events.PublishAsync(conn, tx, new DomainEventMessage(OutboundEvents.LicenseStatusChanged, "LICENSE_ACTIVATION", id,
                new { licenseId = id, from = status, to = LicenseStatuses.Expired }), ct);
            await _audit.WriteAsync(conn, tx, "EXPIRE", "LICENSE_ACTIVATION", id, new { Status = status }, new { Status = LicenseStatuses.Expired }, ct);
        }
        await tx.CommitAsync(ct);
        if (due.Count > 0) _log.LogInformation("Expired {Count} licence activations", due.Count);
        return due.Count;
    }
}

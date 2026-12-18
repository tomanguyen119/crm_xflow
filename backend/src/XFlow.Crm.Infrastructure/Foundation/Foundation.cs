using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;

namespace XFlow.Crm.Infrastructure.Foundation;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // keep Vietnamese text readable in stored JSON (payloads are stored/compared as data, never embedded in HTML)
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public static string Serialize(object? o) => o is null ? "null" : JsonSerializer.Serialize(o, Options);
}

public sealed class OutboxEventPublisher : IEventPublisher
{
    private readonly ICurrentUser _user;
    public OutboxEventPublisher(ICurrentUser user) => _user = user;

    public Task<long> PublishAsync(IDbConnection conn, IDbTransaction? tx, DomainEventMessage e, CancellationToken ct = default) =>
        conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO wf.DomainEvents (EventType, EntityType, EntityId, PayloadJson, ActorUserId, OriginApplicationId, CorrelationId, CausationDepth)
OUTPUT INSERTED.Id
VALUES (@EventType, @EntityType, @EntityId, @PayloadJson, @ActorUserId, @OriginApplicationId, @CorrelationId, @CausationDepth)",
            new
            {
                e.EventType, e.EntityType, e.EntityId,
                PayloadJson = e.Payload is null ? null : JsonDefaults.Serialize(e.Payload),
                ActorUserId = e.ActorUserId ?? _user.UserId,
                e.OriginApplicationId,
                CorrelationId = e.CorrelationId ?? _user.CorrelationId,
                e.CausationDepth
            }, tx, cancellationToken: ct));
}

public sealed class AuditWriter : IAuditWriter
{
    private readonly ICurrentUser _user;
    public AuditWriter(ICurrentUser user) => _user = user;

    public Task WriteAsync(IDbConnection conn, IDbTransaction? tx, string action, string entityType, long? entityId,
        object? oldValues = null, object? newValues = null, CancellationToken ct = default) =>
        conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO core.AuditLogs (UserId, ActorType, ActorName, Action, EntityType, EntityId, OldValues, NewValues, IpAddress, CorrelationId)
VALUES (@UserId, @ActorType, @ActorName, @Action, @EntityType, @EntityId, @OldValues, @NewValues, @IpAddress, @CorrelationId)",
            new
            {
                _user.UserId, _user.ActorType, ActorName = _user.DisplayName, Action = action, EntityType = entityType, EntityId = entityId,
                OldValues = oldValues is null ? null : JsonDefaults.Serialize(oldValues),
                NewValues = newValues is null ? null : JsonDefaults.Serialize(newValues),
                _user.IpAddress, _user.CorrelationId
            }, tx, cancellationToken: ct));
}

/// <summary>AES-256-GCM. Output: base64(nonce(12) | tag(16) | ciphertext). Key = SHA-256 of the configured data key.</summary>
public sealed class AesGcmSecretProtector : ISecretProtector
{
    private readonly byte[] _key;
    public AesGcmSecretProtector(string dataKey)
    {
        if (string.IsNullOrWhiteSpace(dataKey) || dataKey.Length < 32)
            throw new InvalidOperationException("Security:DataEncryptionKey must be configured (>= 32 chars).");
        _key = SHA256.HashData(Encoding.UTF8.GetBytes(dataKey));
    }

    public string Protect(string plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(plaintext);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, pt, ct, tag);
        return Convert.ToBase64String(nonce.Concat(tag).Concat(ct).ToArray());
    }

    public string Unprotect(string protectedValue)
    {
        var all = Convert.FromBase64String(protectedValue);
        var nonce = all[..12]; var tag = all[12..28]; var ct = all[28..];
        var pt = new byte[ct.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(nonce, ct, tag, pt);
        return Encoding.UTF8.GetString(pt);
    }
}

/// <summary>
/// Builds the data-scope SQL filter for an owner column, based on the current user's role scope.
/// Usage: var (sql, p) = DataScopeFilter.For(user, "l.OwnerUserId"); ... WHERE ... AND {sql}
/// </summary>
public static class DataScopeFilter
{
    public static (string Sql, DynamicParameters Params) For(ICurrentUser user, string ownerColumn)
    {
        var p = new DynamicParameters();
        switch (user.DataScope)
        {
            case DataScope.All: return ("1=1", p);
            case DataScope.Department when user.DepartmentId is not null:
                p.Add("__scopeDept", user.DepartmentId);
                p.Add("__scopeUser", user.UserId);
                return ($"({ownerColumn} = @__scopeUser OR {ownerColumn} IN (SELECT Id FROM sec.Users WHERE DepartmentId = @__scopeDept))", p);
            case DataScope.Customer:
                return ("1=0", p); // customer users never see internal lists
            default:
                p.Add("__scopeUser", user.UserId ?? -1);
                return ($"{ownerColumn} = @__scopeUser", p);
        }
    }
}

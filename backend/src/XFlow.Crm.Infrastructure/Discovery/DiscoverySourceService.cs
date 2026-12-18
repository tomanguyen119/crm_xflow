using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Discovery;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Infrastructure.Discovery;

public sealed record DiscoverySourceDto(
    string Code, string Name, string SourceType, string Role, bool IsActive, IReadOnlyDictionary<string, string?> Config,
    IReadOnlyDictionary<string, string> Secrets, bool HasConnector, bool IsConfigured, string? ConfigurationIssue, string? TermsNote,
    DateTime? UpdatedAt);

/// <summary>PUT discovery/sources/{code}. Secrets: omitted key = keep, null/empty value = remove, other value = replace.</summary>
public sealed record UpdateDiscoverySourceRequest(string? Name, bool? IsActive, Dictionary<string, string?>? Config, Dictionary<string, string?>? Secrets);

public interface IDiscoverySourceService
{
    Task<IReadOnlyList<DiscoverySourceDto>> ListAsync(CancellationToken ct = default);
    Task<DiscoverySourceDto> UpdateAsync(string code, UpdateDiscoverySourceRequest req, CancellationToken ct = default);
    /// <summary>Loads decrypted settings for connector use. Returns null when the source row does not exist.</summary>
    Task<DiscoverySourceSettings?> GetSettingsAsync(string code, CancellationToken ct = default);
}

public sealed class DiscoverySourceService : IDiscoverySourceService
{
    private readonly IDbConnectionFactory _db;
    private readonly ISecretProtector _protector;
    private readonly IEnumerable<IDiscoveryConnector> _connectors;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<DiscoverySourceService> _log;

    public DiscoverySourceService(IDbConnectionFactory db, ISecretProtector protector, IEnumerable<IDiscoveryConnector> connectors,
        IAuditWriter audit, ICurrentUser user, ILogger<DiscoverySourceService> log)
    {
        _db = db; _protector = protector; _connectors = connectors; _audit = audit; _user = user; _log = log;
    }

    private sealed record SourceRow(long Id, string Code, string Name, string SourceType, string Role, string? ConfigJson, string? SecretsEnc,
        bool IsActive, string? TermsNote, DateTime? UpdatedAt);

    private const string SelectSql = "SELECT Id, Code, Name, SourceType, Role, ConfigJson, SecretsEnc, IsActive, TermsNote, UpdatedAt FROM discovery.Sources";

    public async Task<IReadOnlyList<DiscoverySourceDto>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SourceRow>(new CommandDefinition(SelectSql + " ORDER BY Role DESC, Code", cancellationToken: ct));
        return rows.Select(ToDto).ToList();
    }

    public async Task<DiscoverySourceSettings?> GetSettingsAsync(string code, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<SourceRow>(new CommandDefinition(SelectSql + " WHERE Code = @code", new { code }, cancellationToken: ct));
        return row is null ? null : ToSettings(row);
    }

    public async Task<DiscoverySourceDto> UpdateAsync(string code, UpdateDiscoverySourceRequest req, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<SourceRow>(new CommandDefinition(SelectSql + " WHERE Code = @code", new { code }, cancellationToken: ct))
                  ?? throw new NotFoundException("Discovery source", code);

        var config = ParseConfig(row.ConfigJson);
        if (req.Config is not null)
        {
            foreach (var (k, v) in req.Config)
            {
                if (string.IsNullOrWhiteSpace(k) || k.Length > 50) throw ValidationException.For("config", "Invalid config key.");
                if (v is { Length: > 1000 }) throw ValidationException.For("config", $"Value of '{k}' is too long.");
                if (string.IsNullOrWhiteSpace(v)) config.Remove(k); else config[k] = v.Trim();
            }
            if (config.Count > 30) throw ValidationException.For("config", "Too many config keys.");
        }

        var secrets = DecryptSecrets(row.SecretsEnc);
        if (req.Secrets is not null)
        {
            foreach (var (k, v) in req.Secrets)
            {
                if (string.IsNullOrWhiteSpace(k) || k.Length > 50) throw ValidationException.For("secrets", "Invalid secret key.");
                if (string.IsNullOrWhiteSpace(v)) secrets.Remove(k);
                else if (v.Length > 2000) throw ValidationException.For("secrets", $"Secret '{k}' is too long.");
                else secrets[k] = v.Trim();
            }
        }

        var name = string.IsNullOrWhiteSpace(req.Name) ? row.Name : req.Name.Trim();
        if (name.Length > 200) throw ValidationException.For("name", "Name is too long.");
        var isActive = req.IsActive ?? row.IsActive;
        var settings = new DiscoverySourceSettings(row.Code, isActive, config, secrets);
        if (isActive)
        {
            var connector = _connectors.FirstOrDefault(c => c.SourceCode == row.Code)
                            ?? throw ValidationException.For("isActive", $"No connector is installed for source '{row.Code}'.");
            if (connector.CheckConfiguration(settings) is { } issue) throw ValidationException.For("isActive", issue);
        }

        await using var tx = conn.BeginTransaction();
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE discovery.Sources SET Name = @name, IsActive = @isActive, ConfigJson = @configJson, SecretsEnc = @secretsEnc,
       UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @userId
WHERE Id = @id", new
        {
            id = row.Id, name, isActive,
            configJson = JsonSerializer.Serialize(config),
            secretsEnc = secrets.Count == 0 ? null : _protector.Protect(JsonSerializer.Serialize(secrets)),
            userId = _user.UserId
        }, tx, cancellationToken: ct));
        // secret values are never written to the audit log, only which keys exist
        await _audit.WriteAsync(conn, tx, "discovery.source.updated", "DISCOVERY_SOURCE", row.Id,
            new { row.Name, row.IsActive, Config = ParseConfig(row.ConfigJson), SecretKeys = DecryptSecrets(row.SecretsEnc).Keys },
            new { Name = name, IsActive = isActive, Config = config, SecretKeys = secrets.Keys }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Discovery source {Code} updated (active={Active}) by {UserId}", row.Code, isActive, _user.UserId);

        var updated = await conn.QuerySingleAsync<SourceRow>(new CommandDefinition(SelectSql + " WHERE Id = @id", new { id = row.Id }, cancellationToken: ct));
        return ToDto(updated);
    }

    private DiscoverySourceDto ToDto(SourceRow r)
    {
        var settings = ToSettings(r);
        var connector = _connectors.FirstOrDefault(c => c.SourceCode == r.Code);
        var issue = connector is null ? "No connector is installed for this source." : connector.CheckConfiguration(settings);
        if (issue is null && !r.IsActive) issue = "Source is not active.";
        var masked = settings.Secrets.ToDictionary(kv => kv.Key, kv => Mask(kv.Value));
        return new DiscoverySourceDto(r.Code, r.Name, r.SourceType, r.Role, r.IsActive, settings.Config, masked, connector is not null,
            issue is null, issue, r.TermsNote, r.UpdatedAt);
    }

    private DiscoverySourceSettings ToSettings(SourceRow r) =>
        new(r.Code, r.IsActive, ParseConfig(r.ConfigJson), DecryptSecrets(r.SecretsEnc));

    public static string Mask(string value) => value.Length <= 8 ? "********" : "********" + value[^4..];

    private static Dictionary<string, string?> ParseConfig(string? json)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return d;
        using var doc = JsonDocument.Parse(json);
        foreach (var p in doc.RootElement.EnumerateObject())
            d[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Null => null,
                _ => p.Value.GetRawText(),
            };
        return d;
    }

    private Dictionary<string, string> DecryptSecrets(string? enc)
    {
        if (string.IsNullOrWhiteSpace(enc)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var plain = _protector.Unprotect(enc);
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? new();
            return new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or JsonException)
        {
            _log.LogError(ex, "Discovery source secrets cannot be decrypted (was Security:DataEncryptionKey rotated?)");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}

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
    DateTime? UpdatedAt, int? RateLimitPerMinute = null, int? DailyQuota = null, int UsedToday = 0, bool CanTest = false,
    string? SearchIssue = null, IReadOnlyList<string>? Capabilities = null);

/// <summary>
/// PUT discovery/sources/{code}. Secrets: omitted key = keep, null/empty value = remove, other value = replace.
/// RateLimitPerMinute / DailyQuota: null = keep, 0 = no limit, &gt; 0 = limit.
/// </summary>
public sealed record UpdateDiscoverySourceRequest(string? Name, bool? IsActive, Dictionary<string, string?>? Config, Dictionary<string, string?>? Secrets,
    int? RateLimitPerMinute = null, int? DailyQuota = null);

/// <summary>POST discovery/sources/{code}/test: real request with the stored settings overlaid with unsaved config/secrets edits (same rules as PUT).</summary>
public sealed record TestDiscoverySourceRequest(string? Input, Dictionary<string, string?>? Config, Dictionary<string, string?>? Secrets);

public sealed record SourceTestCompany(string Name, string? TaxCode, string? Address, string? Province, string? Phone, string? Email, string? Website,
    string? Industry, string? SourceUrl);

public sealed record SourceTestResponse(string SourceCode, bool Success, string Message, int? HttpStatus, int DurationMs, int BillableRequests,
    IReadOnlyList<SourceTestCompany> Sample);

public interface IDiscoverySourceService
{
    Task<IReadOnlyList<DiscoverySourceDto>> ListAsync(CancellationToken ct = default);
    Task<DiscoverySourceDto> UpdateAsync(string code, UpdateDiscoverySourceRequest req, CancellationToken ct = default);
    /// <summary>Loads decrypted settings for connector use. Returns null when the source row does not exist.</summary>
    Task<DiscoverySourceSettings?> GetSettingsAsync(string code, CancellationToken ct = default);
    /// <summary>Makes a real request to the provider (counts against the quota and is written to the request log).</summary>
    Task<SourceTestResponse> TestAsync(string code, TestDiscoverySourceRequest req, CancellationToken ct = default);
}

public sealed class DiscoverySourceService : IDiscoverySourceService
{
    private readonly IDbConnectionFactory _db;
    private readonly ISecretProtector _protector;
    private readonly IEnumerable<IDiscoveryConnector> _connectors;
    private readonly IAuditWriter _audit;
    private readonly ICurrentUser _user;
    private readonly ILogger<DiscoverySourceService> _log;
    private readonly IDiscoverySourceUsage _usage;

    public DiscoverySourceService(IDbConnectionFactory db, ISecretProtector protector, IEnumerable<IDiscoveryConnector> connectors,
        IAuditWriter audit, ICurrentUser user, ILogger<DiscoverySourceService> log, IDiscoverySourceUsage usage)
    {
        _db = db; _protector = protector; _connectors = connectors; _audit = audit; _user = user; _log = log; _usage = usage;
    }

    private sealed record SourceRow(long Id, string Code, string Name, string SourceType, string Role, string? ConfigJson, string? SecretsEnc,
        bool IsActive, string? TermsNote, DateTime? UpdatedAt, int? RateLimitPerMinute, int? DailyQuota);

    private const string SelectSql = @"SELECT Id, Code, Name, SourceType, Role, ConfigJson, SecretsEnc, IsActive, TermsNote, UpdatedAt, RateLimitPerMinute, DailyQuota
FROM discovery.Sources";

    public async Task<IReadOnlyList<DiscoverySourceDto>> ListAsync(CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var rows = await conn.QueryAsync<SourceRow>(new CommandDefinition(SelectSql + " ORDER BY Role DESC, Code", cancellationToken: ct));
        var used = await _usage.UsedTodayAsync(ct);
        return rows.Select(r => ToDto(r, used.GetValueOrDefault(r.Code))).ToList();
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

        var (config, secrets) = Merge(row, req.Config, req.Secrets);
        if (req.RateLimitPerMinute is < 0 or > 100_000) throw ValidationException.For("rateLimitPerMinute", "rateLimitPerMinute must be between 0 (no limit) and 100000.");
        if (req.DailyQuota is < 0 or > 10_000_000) throw ValidationException.For("dailyQuota", "dailyQuota must be between 0 (no limit) and 10000000.");
        var rateLimit = req.RateLimitPerMinute is null ? row.RateLimitPerMinute : req.RateLimitPerMinute == 0 ? null : req.RateLimitPerMinute;
        var dailyQuota = req.DailyQuota is null ? row.DailyQuota : req.DailyQuota == 0 ? null : req.DailyQuota;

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
       RateLimitPerMinute = @rateLimit, DailyQuota = @dailyQuota, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @userId
WHERE Id = @id", new
        {
            id = row.Id, name, isActive, rateLimit, dailyQuota,
            configJson = JsonSerializer.Serialize(config),
            secretsEnc = secrets.Count == 0 ? null : _protector.Protect(JsonSerializer.Serialize(secrets)),
            userId = _user.UserId
        }, tx, cancellationToken: ct));
        // secret values are never written to the audit log, only which keys exist
        await _audit.WriteAsync(conn, tx, "discovery.source.updated", "DISCOVERY_SOURCE", row.Id,
            new { row.Name, row.IsActive, row.RateLimitPerMinute, row.DailyQuota, Config = ParseConfig(row.ConfigJson), SecretKeys = DecryptSecrets(row.SecretsEnc).Keys },
            new { Name = name, IsActive = isActive, RateLimitPerMinute = rateLimit, DailyQuota = dailyQuota, Config = config, SecretKeys = secrets.Keys }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("Discovery source {Code} updated (active={Active}) by {UserId}", row.Code, isActive, _user.UserId);

        var updated = await conn.QuerySingleAsync<SourceRow>(new CommandDefinition(SelectSql + " WHERE Id = @id", new { id = row.Id }, cancellationToken: ct));
        var used = await _usage.UsedTodayAsync(ct);
        return ToDto(updated, used.GetValueOrDefault(updated.Code));
    }

    public async Task<SourceTestResponse> TestAsync(string code, TestDiscoverySourceRequest req, CancellationToken ct = default)
    {
        SourceRow row;
        await using (var conn = await _db.OpenAsync(ct))
            row = await conn.QuerySingleOrDefaultAsync<SourceRow>(new CommandDefinition(SelectSql + " WHERE Code = @code", new { code }, cancellationToken: ct))
                  ?? throw new NotFoundException("Discovery source", code);
        var connector = _connectors.FirstOrDefault(c => c.SourceCode == row.Code)
                        ?? throw new BusinessRuleException("source_no_connector", $"No connector is installed for source '{row.Code}'.");
        if (connector is not ITestableDiscoveryConnector testable)
            throw new BusinessRuleException("source_not_testable", $"Source '{row.Code}' has no connection test (it does not call an external service).");
        var input = req.Input?.Trim();
        if (input is { Length: > 500 }) throw ValidationException.For("input", "Input is too long (max 500).");

        var (config, secrets) = Merge(row, req.Config, req.Secrets);
        var settings = new DiscoverySourceSettings(row.Code, row.IsActive, config, secrets);
        SourceTestResponse response;
        if (connector.CheckConfiguration(settings) is { } issue)
            response = new SourceTestResponse(row.Code, false, issue, null, 0, 0, Array.Empty<SourceTestCompany>());
        else
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var r = await _usage.TrackAsync(new SourceCallContext(row.Code, DiscoverySourceOperations.Test, input), settings, 1,
                    () => testable.TestAsync(settings, input, ct), x => (x.BillableRequests, x.Sample.Count, x.Success, x.HttpStatus, x.Success ? null : x.Message), ct);
                response = new SourceTestResponse(row.Code, r.Success, r.Message, r.HttpStatus, (int)sw.ElapsedMilliseconds, r.BillableRequests,
                    r.Sample.Take(10).Select(c => new SourceTestCompany(c.Name, c.TaxCode, c.Address, c.Province, c.Phone, c.Email, c.Website, c.Industry, c.SourceUrl)).ToList());
            }
            catch (DiscoverySourceException ex)
            {
                response = new SourceTestResponse(row.Code, false, Scrub(ex.Message, secrets.Values), ex.HttpStatus, (int)sw.ElapsedMilliseconds, 1, Array.Empty<SourceTestCompany>());
            }
            catch (DiscoveryQuotaException ex)
            {
                throw new BusinessRuleException(ex.DailyQuota ? "source_quota_exceeded" : "source_rate_limited", ex.Message);
            }
        }

        await using (var conn = await _db.OpenAsync(ct))
            await _audit.WriteAsync(conn, null, "discovery.source.tested", "DISCOVERY_SOURCE", row.Id, null,
                new { row.Code, response.Success, response.HttpStatus, response.Message, Input = input }, ct);
        _log.LogInformation("Discovery source {Code} connection test by {UserId}: {Success} {Message}", row.Code, _user.UserId, response.Success, response.Message);
        return response;
    }

    private static string Scrub(string message, IEnumerable<string> secrets)
    {
        foreach (var s in secrets.Where(x => x.Length >= 4)) message = message.Replace(s, "********", StringComparison.Ordinal);
        return message;
    }

    /// <summary>Applies config/secret edits to the stored values (validated, not saved).</summary>
    private (Dictionary<string, string?> Config, Dictionary<string, string> Secrets) Merge(SourceRow row, Dictionary<string, string?>? configEdits,
        Dictionary<string, string?>? secretEdits)
    {
        var config = ParseConfig(row.ConfigJson);
        if (configEdits is not null)
        {
            foreach (var (k, v) in configEdits)
            {
                if (string.IsNullOrWhiteSpace(k) || k.Length > 50) throw ValidationException.For("config", "Invalid config key.");
                if (v is { Length: > 1000 }) throw ValidationException.For("config", $"Value of '{k}' is too long.");
                if (string.IsNullOrWhiteSpace(v)) config.Remove(k); else config[k] = v.Trim();
            }
            if (config.Count > 40) throw ValidationException.For("config", "Too many config keys.");
        }

        var secrets = DecryptSecrets(row.SecretsEnc);
        if (secretEdits is not null)
        {
            foreach (var (k, v) in secretEdits)
            {
                if (string.IsNullOrWhiteSpace(k) || k.Length > 50) throw ValidationException.For("secrets", "Invalid secret key.");
                if (string.IsNullOrWhiteSpace(v)) secrets.Remove(k);
                else if (v.Length > 2000) throw ValidationException.For("secrets", $"Secret '{k}' is too long.");
                else secrets[k] = v.Trim();
            }
        }
        return (config, secrets);
    }

    private DiscoverySourceDto ToDto(SourceRow r, int usedToday)
    {
        var settings = ToSettings(r);
        var connector = _connectors.FirstOrDefault(c => c.SourceCode == r.Code);
        var issue = connector is null ? "No connector is installed for this source." : connector.CheckConfiguration(settings);
        if (issue is null && !r.IsActive) issue = "Source is not active.";
        var searchIssue = connector is IDiscoverySearchConnector search && r.Role == DiscoverySourceRoles.Search ? search.CheckSearchConfiguration(settings) : null;
        var caps = new List<string>();
        if (connector is IDiscoverySearchConnector && r.Role == DiscoverySourceRoles.Search && searchIssue is null) caps.Add("SEARCH");
        if (connector is IBusinessRegistryConnector) caps.Add("LOOKUP");
        if (connector is IDiscoveryEnrichmentConnector) caps.Add("ENRICH");
        if (r.Role == DiscoverySourceRoles.Import) caps.Add("IMPORT");
        if (connector is ITestableDiscoveryConnector) caps.Add("TEST");
        var masked = settings.Secrets.ToDictionary(kv => kv.Key, kv => Mask(kv.Value));
        return new DiscoverySourceDto(r.Code, r.Name, r.SourceType, r.Role, r.IsActive, settings.Config, masked, connector is not null,
            issue is null, issue, r.TermsNote, r.UpdatedAt, r.RateLimitPerMinute, r.DailyQuota, usedToday, connector is ITestableDiscoveryConnector,
            searchIssue, caps);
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

using System.Data;
using Dapper;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Crm;

/// <summary>Small SQL helpers shared by the CRM services.</summary>
internal static class CrmSql
{
    public static byte[] ParseRowVersion(string? rowVersion)
    {
        if (string.IsNullOrWhiteSpace(rowVersion)) throw ValidationException.For("rowVersion", "rowVersion is required.");
        try { return Convert.FromBase64String(rowVersion); }
        catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion is not valid base64."); }
    }

    /// <summary>Exclusive transaction-scoped application lock (sp_getapplock) used to serialise intake / assignment.</summary>
    public static async Task AcquireAppLockAsync(IDbConnection conn, IDbTransaction tx, string resource, int timeoutMs = 30000, CancellationToken ct = default)
    {
        var r = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
DECLARE @r INT;
EXEC @r = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeoutMs;
SELECT @r;", new { resource, timeoutMs }, tx, cancellationToken: ct));
        if (r < 0) throw new ConflictException($"The system is busy processing another request ({resource}); please retry.");
    }

    /// <summary>LIKE pattern for a user search term with wildcard characters escaped (use with ESCAPE '\').</summary>
    public static string? LikePattern(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        var s = search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
        return "%" + s + "%";
    }

    public static string OrderBy(string? sortBy, bool desc, IReadOnlyDictionary<string, string> allowed, string defaultColumn)
    {
        var col = sortBy is not null && allowed.TryGetValue(sortBy, out var c) ? c : defaultColumn;
        return $"{col} {(desc ? "DESC" : "ASC")}";
    }

    public static string? Trim(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > max ? s[..max] : s;
    }

    public static string? Upper(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
}

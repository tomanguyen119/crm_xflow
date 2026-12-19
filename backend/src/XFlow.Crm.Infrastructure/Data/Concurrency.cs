using System.Data;
using Dapper;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Data;

/// <summary>
/// Optimistic concurrency on ROWVERSION columns. DTOs expose the column as <c>byte[] RowVersion</c> (serialised as base64);
/// update requests send it back as a base64 string. Missing → 400, stale → 409 (ConflictException).
/// </summary>
public static class Concurrency
{
    /// <summary>Tables whose RowVersion can be checked by id (fixed list: the table name is never user input).</summary>
    private static readonly Dictionary<string, string> KeyColumns = new(StringComparer.Ordinal)
    {
        ["crm.PriceLists"] = "Id", ["sup.SlaPolicies"] = "Id", ["prj.ChecklistTemplates"] = "Id", ["sec.Roles"] = "Id",
        ["prj.ProjectDocuments"] = "FileId",
    };

    public static byte[] Parse(string? rowVersion, string field = "rowVersion")
    {
        if (string.IsNullOrWhiteSpace(rowVersion)) throw ValidationException.For(field, "rowVersion is required (reload the record and try again).");
        try { return Convert.FromBase64String(rowVersion.Trim()); }
        catch (FormatException) { throw ValidationException.For(field, "rowVersion is not valid base64."); }
    }

    /// <summary>Throws 409 when <paramref name="expected"/> does not match <paramref name="current"/>.</summary>
    public static void Ensure(byte[] current, string? expected, string entity)
    {
        if (!Parse(expected).AsSpan().SequenceEqual(current))
            throw new ConflictException($"The {entity} was changed by someone else; reload and try again.");
    }

    /// <summary>Locks the row (UPDLOCK) inside <paramref name="tx"/> and checks its RowVersion; 404 when the row does not exist.</summary>
    public static async Task CheckAsync(IDbConnection conn, IDbTransaction tx, string table, long id, string? expected, string entity, CancellationToken ct = default)
    {
        if (!KeyColumns.TryGetValue(table, out var key)) throw new ArgumentException($"Table {table} is not registered for concurrency checks.", nameof(table));
        var current = await conn.QuerySingleOrDefaultAsync<byte[]?>(new CommandDefinition(
            $"SELECT RowVersion FROM {table} WITH (UPDLOCK, ROWLOCK) WHERE {key} = @id", new { id }, tx, cancellationToken: ct));
        if (current is null) throw new NotFoundException(entity, id);
        Ensure(current, expected, entity);
    }
}

/// <summary>
/// Optimistic concurrency of core.Settings rows, carried by HTTP headers so every settings screen gets it without per-form code:
/// GET / PUT responses of a settings endpoint carry <c>ETag: "&lt;base64 RowVersion&gt;"</c>, and a PUT that sends
/// <c>If-Match</c> is rejected with 409 when the row changed meanwhile. The web client remembers the ETag per URL and sends it
/// back automatically. If-Match stays optional for API scripts for one release (documented in DEPLOYMENT_GUIDE).
/// The API middleware opens a <see cref="Scope"/> per request; settings readers and writers call <see cref="TrackAsync"/> /
/// <see cref="CheckAsync"/> with the row key.
/// </summary>
public static class SettingsConcurrency
{
    /// <summary>Per-request state (mutable so values set deep in the call chain are visible to the middleware).</summary>
    public sealed class Scope
    {
        private readonly Dictionary<string, string?> _tracked = new(StringComparer.Ordinal);
        public string? IfMatch { get; init; }

        /// <summary>The ETag of the response: only when exactly one settings row was read / saved (a list of rows has none).</summary>
        public string? ETag => _tracked.Count == 1 ? _tracked.Values.Single() : null;

        internal void Track(string key, string? rowVersion) { lock (_tracked) _tracked[key] = rowVersion; }
    }

    private static readonly AsyncLocal<Scope?> Current = new();

    public static Scope Begin(string? ifMatch)
    {
        var scope = new Scope { IfMatch = string.IsNullOrWhiteSpace(ifMatch) || ifMatch.Trim() == "*" ? null : ifMatch.Trim().Trim('"') };
        Current.Value = scope;
        return scope;
    }

    public static void End() => Current.Value = null;

    /// <summary>Records the current RowVersion of the row as the response ETag (no-op outside an HTTP request).</summary>
    public static async Task TrackAsync(IDbConnection conn, IDbTransaction? tx, string key, CancellationToken ct = default)
    {
        if (Current.Value is not { } scope) return;
        var rv = await conn.QuerySingleOrDefaultAsync<byte[]?>(new CommandDefinition(
            "SELECT RowVersion FROM core.Settings WHERE [Key] = @key", new { key }, tx, cancellationToken: ct));
        scope.Track(key, rv is null ? null : Convert.ToBase64String(rv));
    }

    /// <summary>Current RowVersion of a settings row (base64), null when the row does not exist yet.</summary>
    public static async Task<string?> RowVersionAsync(IDbConnection conn, IDbTransaction? tx, string key, CancellationToken ct = default)
    {
        var rv = await conn.QuerySingleOrDefaultAsync<byte[]?>(new CommandDefinition(
            "SELECT RowVersion FROM core.Settings WHERE [Key] = @key", new { key }, tx, cancellationToken: ct));
        return rv is null ? null : Convert.ToBase64String(rv);
    }

    /// <summary>Locks the row and, when the request sent If-Match, checks it (409 on mismatch). Call inside the save transaction.</summary>
    public static async Task CheckAsync(IDbConnection conn, IDbTransaction? tx, string key, CancellationToken ct = default)
    {
        var current = await conn.QuerySingleOrDefaultAsync<byte[]?>(new CommandDefinition(
            "SELECT RowVersion FROM core.Settings WITH (UPDLOCK, HOLDLOCK) WHERE [Key] = @key", new { key }, tx, cancellationToken: ct));
        var expected = Current.Value?.IfMatch;
        if (expected is null) return;
        if (current is null)
            throw new ConflictException("The setting was changed by someone else; reload and try again.");
        Concurrency.Ensure(current, expected, "setting");
    }
}

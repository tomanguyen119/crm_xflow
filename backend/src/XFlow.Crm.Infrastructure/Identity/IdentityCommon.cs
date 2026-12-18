using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using XFlow.Crm.Core.Common;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>ICurrentUser decorator used when the acting user is known but not (yet) authenticated, e.g. during login.</summary>
internal sealed class ActorOverride : ICurrentUser
{
    private readonly ICurrentUser _inner;
    public ActorOverride(ICurrentUser inner, long? userId, string? name) { _inner = inner; UserId = userId; DisplayName = name; }
    public long? UserId { get; }
    public string? DisplayName { get; }
    public string ActorType => "USER";
    public bool IsAuthenticated => true;
    public long? DepartmentId => _inner.DepartmentId;
    public long? CustomerId => _inner.CustomerId;
    public DataScope DataScope => _inner.DataScope;
    public IReadOnlySet<string> Permissions => _inner.Permissions;
    public string? IpAddress => _inner.IpAddress;
    public string? CorrelationId => _inner.CorrelationId;
}

internal static partial class IdentityRules
{
    public static readonly string[] Languages = { "vi", "en" };

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();
    public static bool IsValidEmail(string? email) => !string.IsNullOrWhiteSpace(email) && email.Length <= 256 && EmailRegex().IsMatch(email);
    public static string Normalize(string email) => email.Trim().ToUpperInvariant();

    public static string Sha256Hex(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    public static string NewRefreshToken() => Base64Url(RandomNumberGenerator.GetBytes(64));
    public static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[]? ParseRowVersion(string? rv)
    {
        if (string.IsNullOrWhiteSpace(rv)) return null;
        try { return Convert.FromBase64String(rv); } catch (FormatException) { throw ValidationException.For("rowVersion", "rowVersion không hợp lệ / invalid rowVersion."); }
    }

    public static string ToScope(IEnumerable<string> roleScopes, string userType) =>
        userType == "CUSTOMER" ? "CUSTOMER"
        : roleScopes.Contains("ALL") ? "ALL" : roleScopes.Contains("DEPARTMENT") ? "DEPARTMENT" : "OWN";

    /// <summary>Loads the user payload returned by login / me.</summary>
    public static async Task<AuthUserDto?> LoadAuthUserAsync(IDbConnection conn, long userId, IDbTransaction? tx = null)
    {
        var u = await conn.QuerySingleOrDefaultAsync<(long Id, string Email, string FullName, string UserType, long? CustomerId, string PreferredLanguage, bool TwoFactorEnabled)?>(
            "SELECT Id, Email, FullName, UserType, CustomerId, PreferredLanguage, TwoFactorEnabled FROM sec.Users WHERE Id=@userId AND IsDeleted=0",
            new { userId }, tx);
        if (u is null) return null;
        var roles = (await conn.QueryAsync<(string Code, string DataScope)>(
            "SELECT r.Code, r.DataScope FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=@userId ORDER BY r.Code", new { userId }, tx)).ToList();
        var perms = (await conn.QueryAsync<string>(@"SELECT DISTINCT p.Code FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId
JOIN sec.Permissions p ON p.Id=rp.PermissionId WHERE ur.UserId=@userId ORDER BY p.Code", new { userId }, tx)).ToList();
        var v = u.Value;
        return new AuthUserDto(v.Id, v.Email, v.FullName, v.UserType, v.CustomerId, roles.Select(r => r.Code).ToList(), perms,
            ToScope(roles.Select(r => r.DataScope), v.UserType), v.PreferredLanguage, v.TwoFactorEnabled);
    }

    public static Task<int> RevokeAllRefreshTokensAsync(IDbConnection conn, IDbTransaction? tx, long userId, string reason, DateTime now) =>
        conn.ExecuteAsync("UPDATE sec.RefreshTokens SET RevokedAt=@now, RevokedReason=@reason WHERE UserId=@userId AND RevokedAt IS NULL",
            new { userId, reason, now }, tx);

    public static Task RotateSecurityStampAsync(IDbConnection conn, IDbTransaction? tx, long userId, long? actorId, DateTime now) =>
        conn.ExecuteAsync("UPDATE sec.Users SET SecurityStamp=NEWID(), UpdatedAt=@now, UpdatedBy=@actorId WHERE Id=@userId",
            new { userId, actorId, now }, tx);

    public static string[] CleanCodes(string[]? codes) =>
        (codes ?? Array.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

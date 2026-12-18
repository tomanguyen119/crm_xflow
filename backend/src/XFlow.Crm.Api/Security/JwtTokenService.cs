using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Dapper;
using Microsoft.IdentityModel.Tokens;
using XFlow.Crm.Infrastructure.Data;

namespace XFlow.Crm.Api.Security;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "xflow-crm";
    public string Audience { get; set; } = "xflow-crm";
    public string SigningKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 14;
}

public sealed record IssuedAccessToken(string Token, DateTime ExpiresAt);

public interface IJwtTokenService
{
    /// <summary>Loads the user's roles/permissions/data scope from the database and issues a signed access token.</summary>
    Task<IssuedAccessToken> IssueAsync(long userId, CancellationToken ct = default);

    /// <summary>Same, bound to a sign-in session (refresh-token family): the token carries it as "sid" and stops working when the session is revoked.</summary>
    Task<IssuedAccessToken> IssueAsync(long userId, Guid? sessionId, CancellationToken ct = default) => IssueAsync(userId, ct);
}

public sealed class JwtTokenService : IJwtTokenService
{
    private readonly IDbConnectionFactory _db;
    private readonly JwtOptions _opt;
    public JwtTokenService(IDbConnectionFactory db, JwtOptions opt) { _db = db; _opt = opt; }

    public Task<IssuedAccessToken> IssueAsync(long userId, CancellationToken ct = default) => IssueAsync(userId, null, ct);

    public async Task<IssuedAccessToken> IssueAsync(long userId, Guid? sessionId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var user = await conn.QuerySingleOrDefaultAsync<(long Id, string Email, string FullName, string UserType, long? DepartmentId, long? CustomerId, Guid SecurityStamp, string PreferredLanguage)>(
            "SELECT Id, Email, FullName, UserType, DepartmentId, CustomerId, SecurityStamp, PreferredLanguage FROM sec.Users WHERE Id=@userId AND IsDeleted=0 AND IsActive=1", new { userId })
            ;
        if (user.Id == 0) throw new UnauthorizedAccessException("User not found or inactive");
        var roles = (await conn.QueryAsync<(string Code, string DataScope)>(
            "SELECT r.Code, r.DataScope FROM sec.UserRoles ur JOIN sec.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=@userId", new { userId })).ToList();
        var perms = await conn.QueryAsync<string>(@"SELECT DISTINCT p.Code FROM sec.UserRoles ur JOIN sec.RolePermissions rp ON rp.RoleId=ur.RoleId
JOIN sec.Permissions p ON p.Id=rp.PermissionId WHERE ur.UserId=@userId", new { userId });

        // widest data scope wins; customer users are always CUSTOMER scoped
        var scope = user.UserType == "CUSTOMER" ? "Customer"
            : roles.Any(r => r.DataScope == "ALL") ? "All" : roles.Any(r => r.DataScope == "DEPARTMENT") ? "Department" : "Own";

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.FullName),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(CrmClaims.UserType, user.UserType),
            new(CrmClaims.DataScope, scope),
            new(CrmClaims.Stamp, user.SecurityStamp.ToString()),
            new("lang", user.PreferredLanguage),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };
        if (sessionId is not null) claims.Add(new(XFlow.Crm.Infrastructure.Workspace.SessionClaims.SessionId, sessionId.Value.ToString()));
        if (user.DepartmentId is not null) claims.Add(new(CrmClaims.Department, user.DepartmentId.ToString()!));
        if (user.CustomerId is not null) claims.Add(new(CrmClaims.Customer, user.CustomerId.ToString()!));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r.Code)));
        claims.AddRange(perms.Select(p => new Claim(CrmClaims.Permission, p)));

        var expires = DateTime.UtcNow.AddMinutes(_opt.AccessTokenMinutes);
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_opt.SigningKey)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(_opt.Issuer, _opt.Audience, claims, DateTime.UtcNow, expires, creds);
        return new IssuedAccessToken(new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

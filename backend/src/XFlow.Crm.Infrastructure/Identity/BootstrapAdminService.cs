using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>
/// On startup, when no active ADMIN user exists and Bootstrap:AdminEmail / Bootstrap:AdminPassword are configured,
/// creates the first administrator. Credentials come only from configuration (environment variables / secrets).
/// </summary>
public sealed class BootstrapAdminService : IHostedService
{
    private readonly IConfiguration _cfg;
    private readonly IDbConnectionFactory _db;
    private readonly IPasswordHasher<object> _hasher;
    private readonly ILogger<BootstrapAdminService> _log;

    public BootstrapAdminService(IConfiguration cfg, IDbConnectionFactory db, IPasswordHasher<object> hasher, ILogger<BootstrapAdminService> log)
    {
        _cfg = cfg; _db = db; _hasher = hasher; _log = log;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        var email = _cfg["Bootstrap:AdminEmail"]?.Trim();
        var password = _cfg["Bootstrap:AdminPassword"];
        var name = string.IsNullOrWhiteSpace(_cfg["Bootstrap:AdminName"]) ? "Administrator" : _cfg["Bootstrap:AdminName"]!.Trim();
        try
        {
            await using var conn = await _db.OpenAsync(ct);
            var admins = await conn.ExecuteScalarAsync<int>(new CommandDefinition(@"
SELECT COUNT(*) FROM sec.Users u JOIN sec.UserRoles ur ON ur.UserId=u.Id JOIN sec.Roles r ON r.Id=ur.RoleId
WHERE r.Code='ADMIN' AND u.IsActive=1 AND u.IsDeleted=0", cancellationToken: ct));
            if (admins > 0) return;
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
            {
                _log.LogWarning("No active ADMIN user exists. Set Bootstrap:AdminEmail and Bootstrap:AdminPassword to create one.");
                return;
            }
            if (!IdentityRules.IsValidEmail(email)) { _log.LogError("Bootstrap:AdminEmail is not a valid e-mail; admin not created."); return; }
            var errors = PasswordPolicy.Validate(password);
            if (errors.Count > 0) { _log.LogError("Bootstrap:AdminPassword does not meet the password policy ({Errors}); admin not created.", string.Join(" ", errors)); return; }

            var norm = IdentityRules.Normalize(email);
            if (await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM sec.Users WHERE NormalizedEmail=@norm AND IsDeleted=0",
                    new { norm }, cancellationToken: ct)) > 0)
            {
                _log.LogError("Bootstrap:AdminEmail {Email} belongs to an existing user; refusing to elevate it automatically. Assign the ADMIN role manually.", email);
                return;
            }

            await using var tx = await conn.BeginTransactionAsync(ct);
            var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(@"
INSERT INTO sec.Users (Email, NormalizedEmail, FullName, PasswordHash, UserType) OUTPUT INSERTED.Id VALUES (@email, @norm, @name, @hash, 'STAFF')",
                new { email, norm, name, hash = _hasher.HashPassword(new object(), password) }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("INSERT INTO sec.UserRoles (UserId, RoleId) SELECT @id, Id FROM sec.Roles WHERE Code='ADMIN'",
                new { id }, tx, cancellationToken: ct));
            await new AuditWriter(new SystemUser("SYSTEM", "bootstrap")).WriteAsync(conn, tx, "user.bootstrap_admin_created", "USER", id, null, new { email }, ct);
            await tx.CommitAsync(ct);
            _log.LogInformation("Bootstrap administrator {Email} created (user {UserId})", email, id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Bootstrap admin creation failed");
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}

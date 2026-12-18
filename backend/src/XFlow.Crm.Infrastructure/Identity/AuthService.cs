using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using XFlow.Crm.Core.Common;
using XFlow.Crm.Core.Contracts;
using XFlow.Crm.Core.Identity;
using XFlow.Crm.Infrastructure.Data;
using XFlow.Crm.Infrastructure.Foundation;

namespace XFlow.Crm.Infrastructure.Identity;

/// <summary>
/// Credential verification, lockout, refresh-token rotation (with reuse detection), password change and TOTP 2FA.
/// Access tokens themselves are issued by the API layer's IJwtTokenService.
/// </summary>
public sealed class AuthService
{
    private readonly IDbConnectionFactory _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _user;
    private readonly IAuditWriter _audit;
    private readonly ISecretProtector _protector;
    private readonly IPasswordHasher<object> _hasher;
    private readonly IdentitySecurityOptions _opt;
    private readonly UserSecurityStampCache _stamps;
    private readonly ILogger<AuthService> _log;

    // Hash of a random password; verified when the e-mail is unknown so response time does not reveal account existence.
    private static readonly Lazy<string> DummyHash = new(() => new PasswordHasher<object>().HashPassword(new object(), Guid.NewGuid().ToString("N")));

    public AuthService(IDbConnectionFactory db, IClock clock, ICurrentUser user, IAuditWriter audit, ISecretProtector protector,
        IPasswordHasher<object> hasher, IdentitySecurityOptions opt, UserSecurityStampCache stamps, ILogger<AuthService> log)
    {
        _db = db; _clock = clock; _user = user; _audit = audit; _protector = protector; _hasher = hasher; _opt = opt; _stamps = stamps; _log = log;
    }

    private sealed record LoginRow(long Id, string Email, string FullName, string PasswordHash, bool IsActive, bool TwoFactorEnabled,
        string? TwoFactorSecretEnc, long? TwoFactorLastStep, int FailedLoginCount, DateTime? LockoutEndAt);

    private IAuditWriter AuditAs(long? userId, string? name) => new AuditWriter(new ActorOverride(_user, userId, name));

    // ------------------------------------------------------------------ login
    public async Task<LoginResult> LoginAsync(LoginRequest req, string? userAgent, CancellationToken ct = default)
    {
        var email = req.Email?.Trim() ?? "";
        var password = req.Password ?? "";
        if (email.Length == 0 || password.Length == 0 || email.Length > 256 || password.Length > 1024)
            return new LoginResult(LoginOutcome.Failed);

        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        var u = await conn.QuerySingleOrDefaultAsync<LoginRow>(new CommandDefinition(@"
SELECT Id, Email, FullName, PasswordHash, IsActive, TwoFactorEnabled, TwoFactorSecretEnc, TwoFactorLastStep, FailedLoginCount, LockoutEndAt
FROM sec.Users WHERE NormalizedEmail=@norm AND IsDeleted=0", new { norm = IdentityRules.Normalize(email) }, cancellationToken: ct));

        if (u is null)
        {
            _hasher.VerifyHashedPassword(new object(), DummyHash.Value, password);
            await AuditAs(null, null).WriteAsync(conn, null, "auth.login_failed", "USER", null, null, new { email, reason = "unknown_user" }, ct);
            _log.LogWarning("Login failed for unknown e-mail from {Ip}", _user.IpAddress);
            return new LoginResult(LoginOutcome.Failed);
        }

        var audit = AuditAs(u.Id, u.FullName);
        if (u.LockoutEndAt is not null && u.LockoutEndAt > now)
        {
            await audit.WriteAsync(conn, null, "auth.login_failed", "USER", u.Id, null, new { reason = "locked_out", u.LockoutEndAt }, ct);
            _log.LogWarning("Login attempt for locked-out user {UserId} from {Ip}", u.Id, _user.IpAddress);
            return new LoginResult(LoginOutcome.Failed);
        }

        var verify = _hasher.VerifyHashedPassword(new object(), u.PasswordHash, password);
        if (verify == PasswordVerificationResult.Failed)
        {
            await RegisterFailureAsync(conn, u, "invalid_password", now, ct);
            return new LoginResult(LoginOutcome.Failed);
        }
        if (!u.IsActive)
        {
            await audit.WriteAsync(conn, null, "auth.login_failed", "USER", u.Id, null, new { reason = "inactive" }, ct);
            return new LoginResult(LoginOutcome.Failed);
        }

        long? totpStep = null;
        if (u.TwoFactorEnabled)
        {
            if (string.IsNullOrWhiteSpace(req.TotpCode)) return new LoginResult(LoginOutcome.RequiresTwoFactor, u.Id);
            totpStep = VerifyTotp(u.TwoFactorSecretEnc, req.TotpCode, u.TwoFactorLastStep, now);
            if (totpStep is null)
            {
                await RegisterFailureAsync(conn, u, "invalid_totp", now, ct);
                return new LoginResult(LoginOutcome.Failed);
            }
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        var newHash = verify == PasswordVerificationResult.SuccessRehashNeeded ? _hasher.HashPassword(new object(), password) : null;
        await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.Users SET FailedLoginCount=0, LockoutEndAt=NULL, LastLoginAt=@now,
    PasswordHash = COALESCE(@newHash, PasswordHash),
    TwoFactorLastStep = COALESCE(@totpStep, TwoFactorLastStep)
WHERE Id=@Id", new { u.Id, now, newHash, totpStep }, tx, cancellationToken: ct));
        var sessionId = Guid.NewGuid();
        var refresh = await IssueRefreshTokenAsync(conn, tx, u.Id, sessionId, userAgent, now, ct);
        await audit.WriteAsync(conn, tx, "auth.login_success", "USER", u.Id, null, new { twoFactor = u.TwoFactorEnabled }, ct);
        await tx.CommitAsync(ct);
        _log.LogInformation("User {UserId} logged in from {Ip}", u.Id, _user.IpAddress);
        return new LoginResult(LoginOutcome.Success, u.Id, refresh, sessionId);
    }

    private Task RegisterFailureAsync(IDbConnection conn, LoginRow u, string reason, DateTime now, CancellationToken ct) =>
        RegisterFailureAsync(conn, u.Id, u.FullName, "auth.login_failed", reason, now, ct);

    /// <summary>Counts a failed credential check (password or TOTP) toward the account lockout. Returns true when the account
    /// is now locked out.</summary>
    private async Task<bool> RegisterFailureAsync(IDbConnection conn, long userId, string? fullName, string auditAction, string reason,
        DateTime now, CancellationToken ct)
    {
        var lockUntil = now.AddMinutes(_opt.LockoutMinutes);
        var lockedUntil = await conn.QuerySingleAsync<DateTime?>(new CommandDefinition(@"
UPDATE sec.Users SET
    LockoutEndAt = CASE WHEN FailedLoginCount + 1 >= @max THEN @lockUntil ELSE LockoutEndAt END,
    FailedLoginCount = CASE WHEN FailedLoginCount + 1 >= @max THEN 0 ELSE FailedLoginCount + 1 END
OUTPUT INSERTED.LockoutEndAt
WHERE Id=@userId", new { userId, max = _opt.MaxFailedAccessAttempts, lockUntil }, cancellationToken: ct));
        var audit = AuditAs(userId, fullName);
        await audit.WriteAsync(conn, null, auditAction, "USER", userId, null, new { reason }, ct);
        if (lockedUntil is not null && lockedUntil > now)
        {
            await audit.WriteAsync(conn, null, "auth.locked_out", "USER", userId, null, new { lockoutEndAt = lockedUntil, reason }, ct);
            _log.LogWarning("User {UserId} locked out until {LockoutEnd} after repeated failed credential checks ({Reason}) from {Ip}",
                userId, lockedUntil, reason, _user.IpAddress);
            return true;
        }
        _log.LogInformation("Failed credential check for user {UserId} ({Reason}) from {Ip}", userId, reason, _user.IpAddress);
        return false;
    }

    // ------------------------------------------------------------------ re-verification inside an authenticated session
    private sealed record VerifyRow(string PasswordHash, bool TwoFactorEnabled, string? TwoFactorSecretEnc, long? TwoFactorLastStep, DateTime? LockoutEndAt);

    private static async Task<VerifyRow> LoadVerifyRowAsync(IDbConnection conn, long userId, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<VerifyRow>(new CommandDefinition(@"
SELECT PasswordHash, TwoFactorEnabled, TwoFactorSecretEnc, TwoFactorLastStep, LockoutEndAt
FROM sec.Users WHERE Id=@userId AND IsDeleted=0 AND IsActive=1", new { userId }, cancellationToken: ct))
        ?? throw new NotFoundException("User", userId);

    /// <summary>A locked-out account cannot re-verify credentials from an existing session either (422 account_locked).</summary>
    private static void EnsureNotLockedOut(VerifyRow u, DateTime now)
    {
        if (u.LockoutEndAt is not null && u.LockoutEndAt > now)
            throw new BusinessRuleException("account_locked",
                "Tài khoản đang bị tạm khóa do nhập sai nhiều lần, vui lòng thử lại sau / The account is temporarily locked after repeated failed attempts.");
    }

    /// <summary>
    /// A wrong password / TOTP code entered inside an authenticated session (change password, enable/disable 2FA) counts toward
    /// the same lockout as a failed login, so a stolen session cannot brute-force the second factor or the password.
    /// When the lockout triggers, every session of the account is revoked (security stamp rotated, refresh tokens revoked).
    /// </summary>
    private async Task FailVerificationAsync(DbConnection conn, long userId, string reason, DateTime now, CancellationToken ct)
    {
        if (!await RegisterFailureAsync(conn, userId, null, "auth.verification_failed", reason, now, ct)) return;
        await using var tx = await conn.BeginTransactionAsync(ct);
        await IdentityRules.RotateSecurityStampAsync(conn, tx, userId, userId, now);
        await IdentityRules.RevokeAllRefreshTokensAsync(conn, tx, userId, "LOCKED_OUT", now);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(userId);
    }

    private long? VerifyTotp(string? secretEnc, string? code, long? lastStep, DateTime now)
    {
        if (string.IsNullOrEmpty(secretEnc)) return null;
        string secret;
        try { secret = _protector.Unprotect(secretEnc); }
        catch (Exception ex) { _log.LogError(ex, "Cannot decrypt 2FA secret"); return null; }
        var step = Totp.Verify(secret, code, now);
        if (step is null) return null;
        if (lastStep is not null && step <= lastStep) return null; // replayed code
        return step;
    }

    private async Task<string> IssueRefreshTokenAsync(IDbConnection conn, IDbTransaction tx, long userId, Guid familyId, string? userAgent,
        DateTime now, CancellationToken ct)
    {
        var token = IdentityRules.NewRefreshToken();
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sec.RefreshTokens (UserId, TokenHash, ExpiresAt, CreatedAt, CreatedByIp, UserAgent, FamilyId)
VALUES (@userId, @hash, @expires, @now, @ip, @ua, @familyId)",
            new
            {
                userId, hash = IdentityRules.Sha256Hex(token), expires = now.AddDays(_opt.RefreshTokenDays), now,
                ip = Truncate(_user.IpAddress, 64), ua = Truncate(userAgent, 300), familyId
            }, tx, cancellationToken: ct));
        return token;
    }

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    // ------------------------------------------------------------------ refresh / logout
    private sealed record TokenRow(long Id, long UserId, Guid FamilyId, DateTime ExpiresAt, DateTime? RevokedAt, string? RevokedReason);

    public async Task<RefreshResult> RefreshAsync(string? refreshToken, string? userAgent, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 200) throw new UnauthorizedAccessException("Invalid refresh token");
        var now = _clock.UtcNow;
        var hash = IdentityRules.Sha256Hex(refreshToken);
        await using var conn = await _db.OpenAsync(ct);
        var t = await conn.QuerySingleOrDefaultAsync<TokenRow>(new CommandDefinition(
            "SELECT Id, UserId, FamilyId, ExpiresAt, RevokedAt, RevokedReason FROM sec.RefreshTokens WHERE TokenHash=@hash", new { hash }, cancellationToken: ct));
        if (t is null) throw new UnauthorizedAccessException("Invalid refresh token");

        if (t.RevokedAt is not null)
        {
            await HandleReuseAsync(conn, t, now, ct);
            throw new UnauthorizedAccessException("Invalid refresh token");
        }
        if (t.ExpiresAt <= now) throw new UnauthorizedAccessException("Invalid refresh token");

        var active = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition(
            "SELECT IsActive FROM sec.Users WHERE Id=@UserId AND IsDeleted=0", new { t.UserId }, cancellationToken: ct));
        if (active != true)
        {
            await IdentityRules.RevokeAllRefreshTokensAsync(conn, null, t.UserId, "USER_INACTIVE", now);
            throw new UnauthorizedAccessException("Invalid refresh token");
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        var newToken = IdentityRules.NewRefreshToken();
        var rotated = await conn.ExecuteAsync(new CommandDefinition(@"
UPDATE sec.RefreshTokens SET RevokedAt=@now, RevokedReason='ROTATED', ReplacedByHash=@newHash WHERE Id=@Id AND RevokedAt IS NULL",
            new { t.Id, now, newHash = IdentityRules.Sha256Hex(newToken) }, tx, cancellationToken: ct));
        if (rotated == 0)
        {
            // another request rotated this token concurrently => treat as reuse
            await tx.RollbackAsync(ct);
            await HandleReuseAsync(conn, t, now, ct);
            throw new UnauthorizedAccessException("Invalid refresh token");
        }
        await conn.ExecuteAsync(new CommandDefinition(@"
INSERT INTO sec.RefreshTokens (UserId, TokenHash, ExpiresAt, CreatedAt, CreatedByIp, UserAgent, FamilyId)
VALUES (@UserId, @hash, @expires, @now, @ip, @ua, @FamilyId)",
            new
            {
                t.UserId, hash = IdentityRules.Sha256Hex(newToken), expires = now.AddDays(_opt.RefreshTokenDays), now,
                ip = Truncate(_user.IpAddress, 64), ua = Truncate(userAgent, 300), t.FamilyId
            }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new RefreshResult(t.UserId, newToken, t.FamilyId);
    }

    private async Task HandleReuseAsync(IDbConnection conn, TokenRow t, DateTime now, CancellationToken ct)
    {
        var revoked = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.RefreshTokens SET RevokedAt=@now, RevokedReason='REUSE_DETECTED' WHERE FamilyId=@FamilyId AND RevokedAt IS NULL",
            new { t.FamilyId, now }, cancellationToken: ct));
        if (t.RevokedReason is "ROTATED" or "REUSE_DETECTED" || revoked > 0)
        {
            await AuditAs(t.UserId, null).WriteAsync(conn, null, "auth.refresh_reuse_detected", "USER", t.UserId, null,
                new { familyId = t.FamilyId, revokedTokens = revoked }, ct);
            _log.LogWarning("Refresh token reuse detected for user {UserId} (family {FamilyId}) from {Ip}; family revoked",
                t.UserId, t.FamilyId, _user.IpAddress);
        }
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 200) return;
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        var t = await conn.QuerySingleOrDefaultAsync<(long UserId, Guid FamilyId)?>(new CommandDefinition(
            "SELECT UserId, FamilyId FROM sec.RefreshTokens WHERE TokenHash=@hash", new { hash = IdentityRules.Sha256Hex(refreshToken) }, cancellationToken: ct));
        if (t is null) return;
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.RefreshTokens SET RevokedAt=@now, RevokedReason='LOGOUT' WHERE FamilyId=@FamilyId AND RevokedAt IS NULL",
            new { t.Value.FamilyId, now }, cancellationToken: ct));
        await AuditAs(t.Value.UserId, null).WriteAsync(conn, null, "auth.logout", "USER", t.Value.UserId, null, null, ct);
    }

    // ------------------------------------------------------------------ me
    public async Task<AuthUserDto> GetUserAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        return await IdentityRules.LoadAuthUserAsync(conn, userId) ?? throw new NotFoundException("User", userId);
    }

    public async Task<RefreshResult> ChangePasswordAsync(long userId, ChangePasswordRequest req, string? userAgent, CancellationToken ct = default)
    {
        var errors = PasswordPolicy.Validate(req.NewPassword);
        if (errors.Count > 0)
            throw new ValidationException(errors[0], new Dictionary<string, string[]> { ["newPassword"] = errors.ToArray() });
        if (req.NewPassword == req.CurrentPassword)
            throw ValidationException.For("newPassword", "Mật khẩu mới phải khác mật khẩu hiện tại / New password must differ from the current one.");

        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        var u = await LoadVerifyRowAsync(conn, userId, ct);
        EnsureNotLockedOut(u, now);
        if (_hasher.VerifyHashedPassword(new object(), u.PasswordHash, req.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
        {
            await FailVerificationAsync(conn, userId, "invalid_current_password", now, ct);
            throw ValidationException.For("currentPassword", "Mật khẩu hiện tại không đúng / Current password is incorrect.");
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Users SET PasswordHash=@h, SecurityStamp=NEWID(), FailedLoginCount=0, UpdatedAt=@now, UpdatedBy=@userId WHERE Id=@userId",
            new { h = _hasher.HashPassword(new object(), req.NewPassword!), now, userId }, tx, cancellationToken: ct));
        await IdentityRules.RevokeAllRefreshTokensAsync(conn, tx, userId, "PASSWORD_CHANGED", now);
        var newSession = Guid.NewGuid();
        var refresh = await IssueRefreshTokenAsync(conn, tx, userId, newSession, userAgent, now, ct);
        await _audit.WriteAsync(conn, tx, "auth.password_changed", "USER", userId, null, null, ct);
        await tx.CommitAsync(ct);
        _stamps.Invalidate(userId);
        _log.LogInformation("User {UserId} changed password", userId);
        return new RefreshResult(userId, refresh, newSession);
    }

    public async Task SetLanguageAsync(long userId, string? language, CancellationToken ct = default)
    {
        var lang = language?.Trim().ToLowerInvariant();
        if (lang is null || !IdentityRules.Languages.Contains(lang))
            throw ValidationException.For("language", "Ngôn ngữ phải là 'vi' hoặc 'en' / Language must be 'vi' or 'en'.");
        await using var conn = await _db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Users SET PreferredLanguage=@lang, UpdatedAt=@now, UpdatedBy=@userId WHERE Id=@userId AND IsDeleted=0",
            new { lang, now = _clock.UtcNow, userId }, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ 2FA
    public async Task<TwoFactorSetupResponse> SetupTwoFactorAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _db.OpenAsync(ct);
        var u = await conn.QuerySingleOrDefaultAsync<(string Email, bool TwoFactorEnabled)?>(new CommandDefinition(
            "SELECT Email, TwoFactorEnabled FROM sec.Users WHERE Id=@userId AND IsDeleted=0", new { userId }, cancellationToken: ct))
            ?? throw new NotFoundException("User", userId);
        if (u.TwoFactorEnabled) throw new ConflictException("Xác thực 2 bước đã được bật / Two-factor authentication is already enabled.");
        var secret = Totp.GenerateSecret();
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Users SET TwoFactorSecretEnc=@enc, TwoFactorLastStep=NULL, UpdatedAt=@now, UpdatedBy=@userId WHERE Id=@userId",
            new { enc = _protector.Protect(secret), now = _clock.UtcNow, userId }, cancellationToken: ct));
        return new TwoFactorSetupResponse(secret, Totp.BuildOtpAuthUri(_opt.TotpIssuer, u.Email, secret));
    }

    public async Task EnableTwoFactorAsync(long userId, string? code, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        var u = await LoadVerifyRowAsync(conn, userId, ct);
        if (u.TwoFactorEnabled) throw new ConflictException("Xác thực 2 bước đã được bật / Two-factor authentication is already enabled.");
        if (u.TwoFactorSecretEnc is null) throw new BusinessRuleException("two_factor_not_setup", "Chưa khởi tạo xác thực 2 bước / Call 2fa/setup first.");
        EnsureNotLockedOut(u, now);
        var step = VerifyTotp(u.TwoFactorSecretEnc, code, u.TwoFactorLastStep, now);
        if (step is null)
        {
            await FailVerificationAsync(conn, userId, "invalid_totp_enable", now, ct);
            throw ValidationException.For("code", "Mã xác thực không đúng / Invalid verification code.");
        }
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Users SET TwoFactorEnabled=1, TwoFactorLastStep=@step, FailedLoginCount=0, UpdatedAt=@now, UpdatedBy=@userId WHERE Id=@userId",
            new { step, now, userId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "auth.2fa_enabled", "USER", userId, null, null, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DisableTwoFactorAsync(long userId, string? code, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        await using var conn = await _db.OpenAsync(ct);
        var u = await LoadVerifyRowAsync(conn, userId, ct);
        if (!u.TwoFactorEnabled) throw new BusinessRuleException("two_factor_not_enabled", "Xác thực 2 bước chưa được bật / Two-factor authentication is not enabled.");
        EnsureNotLockedOut(u, now);
        if (VerifyTotp(u.TwoFactorSecretEnc, code, u.TwoFactorLastStep, now) is null)
        {
            await FailVerificationAsync(conn, userId, "invalid_totp_disable", now, ct);
            throw ValidationException.For("code", "Mã xác thực không đúng / Invalid verification code.");
        }
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE sec.Users SET TwoFactorEnabled=0, TwoFactorSecretEnc=NULL, TwoFactorLastStep=NULL, FailedLoginCount=0, UpdatedAt=@now, UpdatedBy=@userId WHERE Id=@userId",
            new { now, userId }, tx, cancellationToken: ct));
        await _audit.WriteAsync(conn, tx, "auth.2fa_disabled", "USER", userId, null, null, ct);
        await tx.CommitAsync(ct);
    }
}

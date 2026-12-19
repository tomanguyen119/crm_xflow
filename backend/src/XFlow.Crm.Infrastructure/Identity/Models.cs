namespace XFlow.Crm.Infrastructure.Identity;

// ---------------- Options ----------------
public sealed class IdentitySecurityOptions
{
    public int MaxFailedAccessAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 14;
    public string TotpIssuer { get; set; } = "xFlow AI CRM";
    /// <summary>Seconds a validated security stamp is cached before re-checking the database.</summary>
    public int StampCacheSeconds { get; set; } = 60;
}

public sealed class LoginRateLimitOptions
{
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
}

public sealed class StorageOptions
{
    public string RootPath { get; set; } = "storage";
    public int MaxUploadMb { get; set; } = 50;
    public ClamAvOptions ClamAv { get; set; } = new();
}

public sealed class ClamAvOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 3310;
    public int TimeoutSeconds { get; set; } = 30;
    public int ChunkSize { get; set; } = 64 * 1024;
}

// ---------------- Auth ----------------
public sealed record LoginRequest(string? Email, string? Password, string? TotpCode);
public sealed record RefreshRequest(string? RefreshToken);
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public sealed record LanguageRequest(string? Language);
public sealed record TwoFactorCodeRequest(string? Code);
public sealed record TwoFactorSetupResponse(string Secret, string OtpauthUri);

public sealed record AuthUserDto(long Id, string Email, string FullName, string UserType, long? CustomerId,
    IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions, string DataScope, string PreferredLanguage, bool TwoFactorEnabled);

/// <summary>
/// Token pair. Browsers receive the refresh token as an HttpOnly cookie (xflow_rt) plus a CSRF token; RefreshToken in the body is
/// deprecated (null when Auth:RefreshCookie:ReturnTokenInBody=false).
/// </summary>
public sealed record LoginResponse(string AccessToken, DateTime ExpiresAt, string? RefreshToken, AuthUserDto User, string? CsrfToken = null);
public sealed record TwoFactorRequiredResponse(bool RequiresTwoFactor = true);

public enum LoginOutcome { Success, RequiresTwoFactor, Failed }

/// <summary>Result of credential verification. Access tokens are issued by the API layer (IJwtTokenService).</summary>
public sealed record LoginResult(LoginOutcome Outcome, long UserId = 0, string? RefreshToken = null, Guid? SessionId = null);

public sealed record RefreshResult(long UserId, string RefreshToken, Guid? SessionId = null);

// ---------------- Users ----------------
public sealed record UserListQuery(int Page = 1, int PageSize = 20, string? Search = null, string? SortBy = null, bool SortDesc = false,
    string? RoleCode = null, long? DepartmentId = null, bool? IsActive = null, string? UserType = null);

public sealed class UserDto
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Phone { get; set; }
    public string UserType { get; set; } = "STAFF";
    public long? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public long? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    public string? Title { get; set; }
    public string PreferredLanguage { get; set; } = "vi";
    public bool IsActive { get; set; }
    public bool TwoFactorEnabled { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime? LockoutEndAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public IReadOnlyList<string> Roles { get; set; } = Array.Empty<string>();
    public string? RowVersion { get; set; }
}

public sealed record CreateUserRequest(string? Email, string? FullName, string? Password, string? Phone, string? UserType,
    long? CustomerId, long? DepartmentId, string? Title, string? PreferredLanguage, string[]? RoleCodes);

public sealed record UpdateUserRequest(string? Email, string? FullName, string? Phone, long? CustomerId, long? DepartmentId,
    string? Title, string? PreferredLanguage, string? RowVersion);

public sealed record UserRolesRequest(string[]? RoleCodes);
public sealed record UserActiveRequest(bool IsActive);
public sealed record ResetPasswordRequest(string? NewPassword);

public sealed record SkillDto(string SkillCode, byte Level, decimal? YearsOfExperience, string? Note);
public sealed record SkillInput(string? SkillCode, int Level, decimal? YearsOfExperience, string? Note);
public sealed record SkillSearchRow(long UserId, string FullName, string Email, long? DepartmentId, string? DepartmentName,
    string SkillCode, byte Level, decimal? YearsOfExperience, int OpenTaskCount);

// ---------------- Roles ----------------
public sealed class RoleDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public bool IsSystem { get; set; }
    public string DataScope { get; set; } = "OWN";
    public int UserCount { get; set; }
    public int PermissionCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>Optimistic concurrency token (base64); required by update and set-permissions.</summary>
    public byte[]? RowVersion { get; set; }
    public IReadOnlyList<string>? PermissionCodes { get; set; }
}

public sealed record CreateRoleRequest(string? Code, string? Name, string? Description, string? DataScope, string[]? PermissionCodes);
public sealed record UpdateRoleRequest(string? Name, string? Description, string? DataScope, string? RowVersion = null);
public sealed record RolePermissionsRequest(string[]? PermissionCodes, string? RowVersion = null);
public sealed record PermissionDto(long Id, string Code, string Module, string Name);

// ---------------- Departments ----------------
public sealed class DepartmentDto
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public long? ParentId { get; set; }
    public string? ParentName { get; set; }
    public long? ManagerUserId { get; set; }
    public string? ManagerName { get; set; }
    public int UserCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? RowVersion { get; set; }
}

public sealed record DepartmentRequest(string? Code, string? Name, long? ParentId, long? ManagerUserId, string? RowVersion);

// ---------------- Notifications ----------------
public sealed record NotificationDto(long Id, string Type, string Title, string? Body, string? Link, string? EntityType, long? EntityId,
    bool IsRead, DateTime? ReadAt, DateTime CreatedAt);

// ---------------- Audit ----------------
public sealed record AuditLogQuery(int Page = 1, int PageSize = 50, string? EntityType = null, long? EntityId = null, long? UserId = null,
    string? Action = null, DateTime? From = null, DateTime? To = null, string? Search = null);

public sealed record AuditLogDto(long Id, long? UserId, string ActorType, string? ActorName, string Action, string EntityType, long? EntityId,
    string? OldValues, string? NewValues, string? IpAddress, string? CorrelationId, DateTime CreatedAt);

// ---------------- Files ----------------
public sealed record FileDto(long Id, string EntityType, long EntityId, string? Category, string FileName, string ContentType, long SizeBytes,
    string Sha256, string ScanStatus, int VersionNo, long? PreviousFileId, bool IsCustomerVisible, DateTime CreatedAt, long? CreatedBy,
    string? CreatedByName);

public sealed record FileUploadCommand(string EntityType, long EntityId, string? Category, string FileName, string? ContentType,
    long Length, Func<Stream> OpenStream, long? PreviousFileId, bool IsCustomerVisible);

public sealed record FileDownload(Stream Content, string FileName, string ContentType, long SizeBytes);

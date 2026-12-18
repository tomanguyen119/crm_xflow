# Identity, security & system services (module 1)

Owner files: `Infrastructure/Modules/IdentityModule.cs`, `Infrastructure/Identity/**`, `Api/Modules/IdentityPipeline.cs`,
`Api/Controllers/Identity/**`, `Core/Identity/**`, migration `0100_Identity_Security.sql`, tests `tests/XFlow.Crm.Tests/Identity/**`.

## Endpoints (`/api/v1`)

| Method & path | Auth | Notes |
|---|---|---|
| `POST auth/login {email,password,totpCode?}` | anonymous, rate limited (`login`) | → `{accessToken,expiresAt,refreshToken,user}` or `{requiresTwoFactor:true}`. Every failure: 401 `code=invalid_credentials` |
| `POST auth/refresh {refreshToken}` | anonymous | rotates the token; 401 `invalid_refresh_token` |
| `POST auth/logout {refreshToken}` | anonymous | revokes the token family, 204 |
| `GET auth/me` | signed in | `user` object (same as login) |
| `POST auth/change-password {currentPassword,newPassword}` | signed in | revokes all sessions, returns a fresh login response |
| `PUT auth/me/language {language}` | signed in | `vi` / `en`, 204 |
| `POST auth/2fa/setup` → `{secret,otpauthUri}` · `POST auth/2fa/enable {code}` · `POST auth/2fa/disable {code}` | signed in | enable/disable (and change-password) count wrong codes/passwords toward the lockout; 422 `account_locked` while locked; rate limited (`login`) |
| `GET users` (`search, roleCode, departmentId, isActive, userType, page, pageSize, sortBy, sortDesc`) · `GET users/{id}` | `users.view` | paged `{items,total,page,pageSize}`; user has `rowVersion` |
| `POST users` · `PUT users/{id}` (rowVersion) · `DELETE users/{id}` (soft) | `users.manage` | |
| `PUT users/{id}/roles {roleCodes}` · `PUT users/{id}/active {isActive}` · `POST users/{id}/reset-password {newPassword}` · `POST users/{id}/reset-2fa` | `users.manage` | on another user only if the target's permissions ⊆ the caller's, else 403 `target_has_more_permissions` (also PUT/DELETE users/{id}, PUT skills) |
| `GET users/{id}/skills` / `PUT users/{id}/skills [{skillCode,level,yearsOfExperience,note}]` | `users.view` / `users.manage` | PUT replaces the full set |
| `GET skills/search?skillCode=&minLevel=` | `users.view` | active staff, ordered by level desc then open task count asc |
| `GET roles` · `GET roles/{id}` (with `permissionCodes`) · `GET permissions` | `users.view` | |
| `POST roles` · `PUT roles/{id}` · `DELETE roles/{id}` · `PUT roles/{id}/permissions {permissionCodes}` | `roles.manage` | |
| `GET departments` · `GET departments/{id}` | `users.view` | |
| `POST/PUT/DELETE departments` | `users.manage` | PUT needs rowVersion |
| `GET settings/holidays?year=` · `GET settings/holidays/{id}` | signed in | public holidays `{id,date,name,createdAt,updatedAt,rowVersion}` ordered by date |
| `POST settings/holidays {date,name}` · `PUT settings/holidays/{id} {date,name,rowVersion}` · `DELETE settings/holidays/{id}` (200, body = deleted holiday) | `settings.manage` | one row per date (409 on duplicate); audited `holiday.created/updated/deleted`. Responses add `ticketsRecalculated` and `slaRecalculationDeferred`: every date change (not a rename) is recorded in `core.HolidayChanges` (migration 0120) and handed, in the same transaction (serialized by an app lock), to the Support module's `ISlaHolidayRecalculator`, which moves open SLA deadlines that are still ahead (see delivery.md §5). `HolidayCalendar` (singleton, `IHolidayCalendar`) caches `core.PublicHolidays` (migration 0110), reloads after each change and every 5 minutes; used by the SLA business-hours clock and the project working-day calendar. No dates are seeded or hard-coded |
| `GET notifications?unreadOnly=&page=&pageSize=` · `GET notifications/unread-count` → `{count}` · `POST notifications/{id}/read` · `POST notifications/read-all` → `{updated}` | signed in | the caller's own notifications only |
| `GET audit-logs` (`entityType, entityId, userId, action, from, to, search, page, pageSize`) | `audit.view` | `action` ending with `.` is a prefix match (`auth.`) |
| `POST files` multipart (`entityType, entityId, category?, file, previousFileId?, isCustomerVisible?`) · `GET files?entityType=&entityId=&includeAllVersions=` · `GET files/{id}` · `GET files/{id}/download` · `DELETE files/{id}` | entity-based (below) | |

Notification and file endpoints use `[Authorize]` plus checks in the service, because the permission depends on the record.

## Tables
- `sec.Users`, `sec.Roles`, `sec.Permissions`, `sec.RolePermissions`, `sec.UserRoles`, `sec.Departments`, `sec.EmployeeSkills`, `sec.RefreshTokens` (0001)
- `core.AuditLogs`, `core.Notifications`, `core.Files` (0001)
- **0100_Identity_Security**: `sec.RefreshTokens.FamilyId` and `RevokedReason`, `sec.Users.TwoFactorLastStep` (stops TOTP codes being used twice), and indexes for audit by user, file versions and skill search.

## Configuration
| Key | Default | Meaning |
|---|---|---|
| `Jwt:*` | — | access token (foundation); `Jwt:RefreshTokenDays` = refresh token lifetime |
| `Identity:MaxFailedAccessAttempts` / `Identity:LockoutMinutes` | 5 / 15 | account lockout |
| `Identity:StampCacheSeconds` | 60 | how long the security-stamp check is cached |
| `Identity:TotpIssuer` | `xFlow AI CRM` | issuer in the otpauth URI |
| `RateLimiting:Login:PermitLimit` / `WindowSeconds` | 10 / 60 | fixed window per client IP |
| `Bootstrap:AdminEmail` / `AdminPassword` / `AdminName` | empty | first administrator (env vars / secrets only) |
| `Storage:RootPath` / `Storage:MaxUploadMb` | `storage` / 50 | local file storage |
| `Storage:ClamAv:Host` / `Port` / `TimeoutSeconds` | empty / 3310 / 30 | ClamAV `clamd` scanning. Leave Host empty to turn scanning off (files are stored as `SKIPPED`) |

## Security design
- **Passwords**: `PasswordHasher<object>` (PBKDF2 from ASP.NET Core Identity). A hash in an old format is upgraded at the next login. Policy (`Core/Identity/PasswordPolicy`): at least 10 and at most 128 characters, with upper case, lower case and a digit.
- **Login**: e-mail matching ignores case (`NormalizedEmail`). An unknown e-mail still runs a password check against a dummy hash, so response time does not show whether an account exists. Wrong password, unknown user, locked account, inactive account and wrong TOTP code all return the same 401 message. After 5 failures the account is locked for 15 minutes and the counter resets. A successful login resets the counter and sets `LastLoginAt`. The audit log records `auth.login_success`, `auth.login_failed` (with the reason), `auth.locked_out` and `auth.logout`.
- **Refresh tokens**: 64 random bytes in base64url. Only the SHA-256 hex hash is stored. Each login starts a new *family*. A refresh revokes the old token (`ROTATED`, `ReplacedByHash`) and issues a new one in the same family. If a token that was already revoked is presented again (reuse), or two requests rotate the same token at once, every token in that family is revoked and `auth.refresh_reuse_detected` is audited.
- **Access token revocation**: `IdentityModule` uses `PostConfigure<JwtBearerOptions>` to chain `JwtSecurityStampValidator` onto `OnTokenValidated`. It compares the token's `stamp` claim with `sec.Users.SecurityStamp` and also rejects inactive or deleted users. Results are cached in `IMemoryCache` for 60 s and cleared on the same node when the stamp changes. The stamp is rotated on password change or reset, role change, role-permission or role data-scope change (for every user holding that role), activation or deactivation, delete, 2FA reset, and changes to e-mail, department or customer.
- **Account takeover**: every administrative action on another account (profile/e-mail change, roles incl. removal, activation, deletion, password and 2FA reset, skills) requires the target's effective permissions (union of its roles) to be a subset of the actor's – the same rule as granting. Otherwise 403 `target_has_more_permissions`, logged as a warning. Actions on one's own account and actors with the system `*` permission are not affected.
- **Re-verification inside a session**: a wrong current password (`change-password`) or TOTP code (`2fa/enable`, `2fa/disable`) increments the same `FailedLoginCount` as a failed login (audit `auth.verification_failed`). Reaching `MaxFailedAccessAttempts` locks the account (`auth.locked_out`), rotates the security stamp and revokes all refresh tokens, so a stolen session cannot brute-force the second factor. While locked these endpoints return 422 `account_locked`; a success resets the counter. They also use the per-IP `login` rate-limit policy.
- **Privilege escalation**: a user who assigns roles or role permissions may only grant permissions they hold themselves. The ADMIN role always keeps `users.view`, `users.manage` and `roles.manage`. The last active ADMIN cannot be deactivated, deleted or have the ADMIN role removed. A user cannot deactivate or delete their own account.
- **Customer users**: `UserType=CUSTOMER` requires an existing `CustomerId` and can only hold `CUSTOMER_*` roles. Staff users cannot hold `CUSTOMER_*` roles. A role has scope `CUSTOMER` exactly when its code is `CUSTOMER_*`.
- **2FA**: TOTP is implemented in `Core/Identity/Totp.cs` (RFC 6238, HMAC-SHA1, 30 s step, 6 digits, ±1 step) and tested against the RFC test vectors. The secret is encrypted with `ISecretProtector` (AES-GCM) in `TwoFactorSecretEnc`. Setup stores the secret while 2FA is still off; enable needs a valid code. A code from a step that was already used is rejected. An admin can clear 2FA with `users/{id}/reset-2fa`.
- **Rate limiting**: `services.AddRateLimiter` registers the named policy `login` (fixed window per IP, 429 with a `Retry-After` header). `app.UseRateLimiter()` is called in `IdentityPipeline`.
- **Bootstrap admin**: `BootstrapAdminService` (`IHostedService`) creates the ADMIN user only when no active admin exists and both settings are set and valid. It never takes over an existing account with that e-mail.
- **Files**:
  - Storage goes through `IFileStorage` (`LocalFileStorage`; S3 or Azure can be plugged in).
  - Storage keys are generated: `{entity}/{id}/{yyyy}/{MM}/{guid}{ext}`. They are validated with a regex and a root-containment check against path traversal. The user's file name is sanitised and only shown to users.
  - Allowed types: extension plus content type (pdf, doc(x), xls(x), csv, ppt(x), png, jpg, jpeg, gif, webp, mp4, zip, txt), and the leading bytes must match the type.
  - Size limit is `MaxUploadMb`, enforced on the request body and while streaming. SHA-256 is computed while streaming.
  - Versions are linked through `previousFileId` (same record only; only one newer version per file). Lists return the latest version unless `includeAllVersions=true`.
  - ClamAV `INSTREAM` returns `CLEAN`, `INFECTED` or `ERROR`. `INFECTED` files are kept but cannot be downloaded (422 `file_infected`).
  - Uploads, downloads, deletes and infections are audited.
- **File authorisation** (`FileEntityDefinition`; other modules can register more):

  | Entity type | Read | Write |
  |---|---|---|
  | LEAD | leads.view | leads.update |
  | CUSTOMER, CONTACT | customers.view | customers.update |
  | PROJECT (Delivery) | projects.view | projects.manage |
  | TICKET (Delivery) | tickets.view | tickets.manage |
  | OPPORTUNITY | opportunities.view | opportunities.update |
  | QUOTATION | quotations.view | quotations.update |
  | CONTRACT | contracts.view | contracts.update |
  | PAYMENT | payments.view | payments.record |
  | TASK | tasks.view | tasks.manage |
  | ACTIVITY | activities.manage | activities.manage |
  | PRODUCT | products.view | products.manage |

  Staff are also limited by data scope on the record's owner (OWN or DEPARTMENT): CONTACT by the owner of its customer (as `ContactService`), PAYMENT by the contract owner. A definition can instead give a `StaffAccess` predicate when visibility is not a plain owner column: PROJECT uses project access (ALL scope, PM or member – `ProjectService.StaffAccessFilter`). TICKET has no data scope because tickets are visible to all support staff by design. Files are never more visible than their record. Customer users can only read files that have `IsCustomerVisible=1` and belong to records of their own customer (CUSTOMER, CONTACT, OPPORTUNITY, QUOTATION, CONTRACT, PAYMENT). They cannot upload or delete.

## Contracts implemented
- `INotificationWriter` → `NotificationWriter` (inserts into `core.Notifications`, joins the caller's transaction).

## Limitations / notes
- The security-stamp cache is per process. In a multi-node deployment, other nodes see a revocation within `Identity:StampCacheSeconds`.
- `UseRateLimiter()` lives in `IdentityPipeline`. If another module adds rate-limit policies, the call must move to `Program.cs` so it runs exactly once.
- The login rate-limit partition uses `Connection.RemoteIpAddress`. Behind a reverse proxy, configure forwarded headers in `Program.cs`, otherwise all clients share one partition.
- Deleted files are soft-deleted; their content stays in storage for audit. There is no purge job yet.
- ClamAV scans run inline during upload. With no clamd configured, files are `SKIPPED`. If clamd is unreachable, files are `ERROR` and can still be downloaded.
- Customer-portal users can upload only to PROJECT and TICKET records of their own customer (`CustomerCanUpload`); their uploads are always customer-visible.

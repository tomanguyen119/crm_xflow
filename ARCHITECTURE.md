# xFlow AI CRM – Architecture

## 1. Goals
One platform that manages an enterprise customer end-to-end: discovered on the Internet or registered on one of the
four product websites (xflow.vn, hronline.vn, conbase.vn, landcore.vn) → qualified → consulted/demoed → quoted →
contracted → paid → deployed → supported → renewed. Designed for thousands of B2B customers, multiple product lines
and teams (marketing, sales, presales, delivery, support, accounting).

Principles: modular monolith, API first, automation first (one shared engine), event-driven side effects via a
transactional outbox, security by design, no fake data.

## 2. Stack
| Layer | Technology |
|---|---|
| API | ASP.NET Core 8 Web API, C#, JWT bearer, permission policies, problem+json errors, Swagger |
| Data | SQL Server 2022, Dapper, DbUp embedded SQL migrations (`dbo.SchemaVersions`) |
| Background | Hosted `BackgroundService` workers in the API process (switch `Workers:Enabled`; run on exactly one instance or move to a dedicated worker host) |
| Frontend | React 18 + TypeScript + Vite + Tailwind, TanStack Query, i18next (vi/en), React Flow (workflow builder) |
| Deployment | Docker / docker-compose or IIS; nginx for the SPA and reverse proxy |

## 3. Solution layout
```
backend/
  src/XFlow.Crm.Core            pure domain: codes, normalisation, scoring, pricing, signing, workflow model, cross-module contracts
  src/XFlow.Crm.Infrastructure  Dapper services per module, providers (SMTP/Zalo/SMS/Places/AI), workers, migrations
  src/XFlow.Crm.Api             controllers per module, auth, pipeline
  tests/XFlow.Crm.Tests         unit + integration tests (real SQL Server per test class)
frontend/                       SPA
deploy/, docker-compose.yml     deployment
docs/                           conventions, API contract, module docs
```

## 4. Modules and ownership
| Module | Responsibility | DB schema |
|---|---|---|
| Identity & System | login, refresh rotation, 2FA TOTP, users, roles/permissions, departments, skill matrix, notifications, audit log, files | `sec`, `core` |
| CRM | lead intake (normalise → dedupe → link customer → score → assign → task → event), leads, customers, contacts, activities, tasks, opportunities/pipeline | `crm` |
| Sales documents | products, modules, price lists, quotations (versions, approval, PDF), contracts, payment schedules, payments, receivables, bank webhook | `crm.Products*`, `sales` |
| Integration hub | signed website API, idempotency, rate limits, webhook events, two-way sync (CRM → website callbacks) | `intg` |
| Automation & messaging | outbox dispatcher, workflow engine, scheduler (stale/overdue/expiring), email/Zalo/SMS adapters, consent/unsubscribe/frequency cap | `wf`, `mkt` |
| Reporting & discovery | dashboards, report exports, lead discovery campaigns/connectors/review queue | read models, `discovery` |
| Workspace | activity calendar & reminders (appointments, payment due), notification center & preferences, sign-in sessions, global search, lead-scoring and data-retention settings (see docs/modules/workspace.md) | `crm.Activities`, `core.NotificationPreferences`, `core.Settings` |

Modules talk only through the contracts in `Core/Contracts/ModuleContracts.cs` (`ILeadIntakeService`, `ITaskWriter`,
`INotificationWriter`, `IMessageService`, `IEventPublisher`, `IDomainEventHandler`, ...). Each module registers itself in
`Infrastructure/Modules/<Module>Module.cs`.

## 5. Request flow and cross-cutting concerns
1. JWT validated; `HttpCurrentUser` exposes user id, permissions (claims), data scope (ALL/DEPARTMENT/OWN/CUSTOMER), department, customer.
2. `[HasPermission("x.y")]` policy on every endpoint; list/get queries apply `DataScopeFilter` on the owner column.
3. State changes run in a single SQL transaction: business rows + `core.AuditLogs` + `wf.DomainEvents` (outbox).
4. No side effect (email, Zalo, SMS, webhook, website sync) runs inside a request. Workers consume the outbox.
5. Errors → RFC 7807 problem details with a stable `code`.
6. Optimistic concurrency with `ROWVERSION` on editable aggregates.

## 6. Event-driven automation
```
request tx ──► wf.DomainEvents (PENDING)
                   │  EventDispatcher (lease/claim, retry, idempotent handlers)
                   ├─► AutomationHandler ─► WorkflowExecutions ─► nodes: condition, delay, send_email/zalo/sms,
                   │                                               create_task, assign_owner, notify, update_field,
                   │                                               webhook, ai_generate, end
                   └─► IntegrationSyncHandler ─► intg.IntegrationSyncLogs ─► SyncDelivery (HMAC, backoff, dead-letter)
Scheduler ─► opportunity.stale, payment.overdue, contract.maintenance_expiring/warranty_expiring, quotation.expired, task.overdue
```
Guards: unique (workflow, event) execution; `CausationDepth` ≥ 5 stops cascades; max runs per entity/day; step cap;
dedupe keys for messages/tasks; loop guard for website sync (`OriginApplicationId` never echoed back).

## 7. Website integration (summary – see INTEGRATION_GUIDE.md)
`POST /api/integration/v1/{leads|demo-requests|contact-requests|pricing-requests|trial-requests|support-requests}`
with `X-Api-Key` (or an OAuth2 client-credentials `Authorization: Bearer` token from `POST /api/integration/v1/oauth/token`),
`X-Timestamp`, `X-Signature` (HMAC-SHA256 over timestamp, method, path, body hash), `Idempotency-Key`.
Per-app rate limit and IP allowlist. Leads are tagged with the source website, product line and UTM data.

## 8. Security
PBKDF2 password hashing (ASP.NET Identity hasher), lockout, refresh-token rotation with reuse detection, optional TOTP 2FA,
security-stamp revocation, RBAC (15 roles, 45 permissions) + data scopes, customer users restricted to their own customer,
AES-256-GCM for stored secrets, API keys stored as SHA-256 hashes, HMAC request signing, rate limiting, parameterised SQL
only, security headers, upload allowlist + size limit + optional ClamAV, audit trail.
Sign-in sessions: each refresh-token family is a session and access tokens carry its id (`sid` claim); users can list and sign out
their sessions (or all others), administrators with `users.manage` can do so for any user; a revoked session's access tokens are
rejected within `Jwt:StampCacheSeconds` and every revoke is audited. Data retention: administrators set retention periods for the
audit log (≥ 365 days), integration and message logs and notifications (≥ 30 days); purges (manual or scheduled) delete only
operational log rows past their period, never business records, show a dry-run count first and are audited (`retention.purged`).
Notification e-mails are opt-in per type and go through the outbox and the messaging consent/dedupe pipeline.

Security hardening (migration `1160_Security_Hardening`, code in `XFlow.Crm.Api/Security` and `Infrastructure/Foundation/DistributedState.cs`):

| Concern | Design |
|---|---|
| Global API rate limiting | ASP.NET Core `GlobalLimiter`, two chained partitioned fixed windows: general (per user, or per IP when anonymous / `/api/public`) + strict categories (AI chat, export, upload). 429 problem+json `rate_limited` with `Retry-After`; logged. Per instance (in memory) by design: cheap, no shared hop on every request |
| Distributed state | `IRateLimitCounterStore` (fixed-window counters) + `IDistributedCache`, provider `Memory` / `SqlServer` (`core.RateLimitCounters` via `MERGE … WITH (HOLDLOCK)`, `core.DistributedCache`) / `Redis` (atomic Lua `INCRBY`+`PEXPIRE`). Used where limits must hold across instances: integration app limits, OAuth failed-attempt counters, discovery source per-minute limits |
| Upload scanning | `FileScanningGuard`: Production without `Storage:ClamAv:Host` fails at startup unless `Storage:AllowUnscannedUploads=true`, which makes `/health` `Degraded` (`file-scanning` check, JSON health response) |
| Browser session | refresh token only in an `HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth` cookie; double-submit CSRF token (`xflow_csrf` cookie echoed as `X-CSRF-Token`, compared in constant time) on refresh/logout; the SPA keeps the access token in memory. Body token still accepted/returned for one release (`Auth:RefreshCookie:ReturnTokenInBody`) |
| Optimistic concurrency | `ROWVERSION` on `crm.PriceLists`, `sup.SlaPolicies`, `prj.ChecklistTemplates`, `sec.Roles`, `prj.ProjectDocuments` (required `rowVersion` → 409) and `core.Settings` (`ETag` / `If-Match` through `SettingsConcurrencyMiddleware` and an `AsyncLocal` scope; the row is locked with `UPDLOCK, HOLDLOCK` before the check). The SPA api client replays the last `ETag` of a URL as `If-Match` |
| Integration OAuth2 | client credentials: `client_id` = key prefix, `client_secret` = API key; short-lived HS256 JWT (key derived from `Jwt:SigningKey`, audience `xflow-integration`, never valid on `/api/v1`) bound to app, key and scopes, recorded in `intg.IntegrationOAuthTokens` so key revocation or an admin revoke stops it at once; HMAC signing rules unchanged |
| Account status sync | `customer.account_provisioned` / `customer.account_status_changed` outbox events for portal accounts, delivered through webhook subscriptions with references and status only (no PII) |

## 9. Scalability
Stateless API instances behind a load balancer; workers use DB leases (`LockedUntil`) so they can scale out safely;
filtered indexes on hot predicates; paged lists capped at 200 rows; reporting queries are aggregate SQL.
Redis is optional: shared counters and the distributed cache run on SQL Server (`DistributedState:Provider=SqlServer`) or Redis;
the global per-user/per-IP API windows stay per instance (see section 8).

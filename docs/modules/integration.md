# Integration hub module (agent 4)

Central intake for the 4 product websites (xflow / hronline / conbase / landcore) and two-way status sync.
External contract for website teams: [`docs/INTEGRATION_GUIDE.md`](../INTEGRATION_GUIDE.md).

## Code map

| Area | Location |
|---|---|
| Pure rules (payload model + validation, IP allowlist/CIDR, payload sanitizer, status mapping, retry policy) | `backend/src/XFlow.Crm.Core/Integration/` |
| DI registration | `Infrastructure/Modules/IntegrationModule.cs` |
| Authentication (API key, HMAC, IP, rate limit, HTTPS) | `Infrastructure/Integration/IntegrationAuthenticator.cs` (+ `IntegrationRateLimiter`) |
| Request log + idempotency | `Infrastructure/Integration/IntegrationRequestLog.cs` |
| Lead intake + webhook events | `Infrastructure/Integration/IntegrationInboundService.cs` |
| Outbound sync (domain event handler `integration-sync`) | `Infrastructure/Integration/IntegrationSyncHandler.cs` |
| Callback delivery + background worker | `Infrastructure/Integration/SyncDeliveryService.cs` |
| Admin service | `Infrastructure/Integration/IntegrationAdminService.cs` |
| HTTP middleware | `Api/Modules/IntegrationPipeline.cs` (`IntegrationAuthMiddleware`) |
| Controllers | `Api/Controllers/Integration/` |
| Migration | `Database/Migrations/0400_Integration_Hub.sql` (adds `ClientIdempotencyKey`, `HttpStatus`, indexes) |
| Client SDKs | `sdk/typescript`, `sdk/php`, `sdk/csharp` |

## Inbound pipeline

`UseIntegrationModule()` branches **only** for the website endpoints (`/api/integration/v1/{leads|demo-requests|contact-requests|pricing-requests|trial-requests|support-requests|webhook/events|ping}`);
other routes under `/api/integration/v1` (e.g. the Sales bank webhook) are untouched. For those paths the middleware:

1. rejects bodies > `Integration:MaxBodyBytes` (413), buffers the raw body (used for the signature and by the controller);
2. HTTPS check (skipped in Development/Testing or when `Integration:RequireHttps=false`; `X-Forwarded-Proto` honoured only with `Integration:TrustForwardedHeaders`);
3. `X-Api-Key` → prefix lookup → constant-time SHA-256 hash compare → `IsActive`;
4. IP allowlist (exact IPs + CIDR, IPv4/IPv6). Client IP = connection address, or the **last** `X-Forwarded-For` entry when `TrustForwardedHeaders` (appended by the trusted proxy);
5. per-app fixed-window rate limit (`RateLimitPerMinute`, partition key = app id + limit) → 429 + `Retry-After`;
6. `X-Timestamp` (±300 s) + `X-Signature` per `RequestSigning` over the raw body (when `RequireSignature`, or whenever a signature is sent);
7. sets `HttpContext.Items[HttpCurrentUser.IntegrationAppItem] = app.Code` (audit rows get ActorType `INTEGRATION`, ActorName = app code).

Rejections after an app was identified are written to `intg.IntegrationRequests` with status `REJECTED`, the HTTP status and a synthetic
reservation key (`~rej-…`), so they never block the website's real `Idempotency-Key`.

Idempotency: `(ApplicationId, IdempotencyKey)` unique. Same key + same body hash → stored response replayed (200, `idempotentReplay:true`);
different body → 409; a key whose request failed (validation/intake error) is released (renamed `~rej-…`/`~fail-…`) so the website can retry.
Payloads are stored with secret-looking properties replaced by `***` (`PayloadSanitizer`).

Lead requests map to `LeadIntakeCommand` (SourceChannel `WEBSITE`, SourceWebsite = app code, SourceApplicationId, ProductLine defaulted
from the app, DefaultOwnerUserId) and call `ILeadIntakeService` (CRM module). The response exposes only `requestId, leadCode, status, duplicate`.

Webhook events: stored in `intg.WebhookEvents` (unique app + eventId, `UPDLOCK/HOLDLOCK` check in a transaction). Known types
(`trial.activated`, `account.created`, `customer.updated`) are linked to a lead (externalRef of the same app → email → phone), get a
`crm.Activities` SYSTEM row and publish `website.event_received` (OriginApplicationId = app). Unknown types → `IGNORED`.

## Outbound sync

`IntegrationSyncHandler` (`IDomainEventHandler`, name `integration-sync`) handles `lead.status_changed`, `lead.converted`,
`opportunity.stage_changed`, `opportunity.won`, `contract.signed`, `payment.confirmed`, `contract.deployment_ready`.
It resolves the source lead (lead → itself; opportunity → `LeadId`, else the customer's latest website lead; contract → opportunity lead, else
customer; payment → contract chain), requires app `IsActive`, `SyncEnabled`, `CallbackUrl` and the event in `SyncEventsCsv` (NULL = all),
maps to the public status vocabulary (`SyncStatusMapper`), and inserts a `PENDING` row (deduped by `UX_SyncLogs_Dedupe`; the payload
contains the domain event id so redelivery of the same event is a no-op). **Loop guard:** `OriginApplicationId == target app` → row stored as `SKIPPED`.
Status values are read from the event payload (`newStatus`/`status`/`toStatus`, `newStage`/`stage`/`toStage`) with the current DB value as fallback.

`SyncDeliveryService.DeliverDueAsync()` claims due rows (`READPAST` + `LockedUntil`), POSTs via the named HttpClient `integration-sync`
(timeout `Integration:CallbackTimeoutSeconds`, no redirects, no proxy; the callback host must resolve to a public IP address – checked at
connect time by `PublicNetworkGuard`, so a callback URL pointing to an internal address fails and is retried/dead-lettered) with `X-XFlow-Event`, `X-XFlow-Delivery`, `X-XFlow-Origin: crm`,
`X-Timestamp`, `X-Signature` (callback secret). Failures back off 1m, 5m, 15m, 1h, 6h…; `DEAD` after 8 attempts. `SyncDeliveryWorker`
runs it every `Integration:DeliveryIntervalSeconds` (15) when `Workers:Enabled` (default true).

## Admin API (`integration.manage`)

`GET/PUT /api/v1/integration/applications[/{id}]` (PUT requires `rowVersion`; validates https callback, IP/CIDR list, rate 1..6000,
sync events, active default owner), `POST …/{id}/rotate-key` → `{apiKey, hmacSecret, apiKeyPrefix, keyRotatedAt}` once,
`POST …/{id}/rotate-callback-secret` → `{callbackSecret}` once, `GET requests` (applicationId, status, from, to, search) / `GET requests/{id}`,
`GET sync-logs` (applicationId, status, eventType), `POST sync-logs/{id}/retry`, `GET webhook-events` (applicationId, status, eventType).
GET responses never contain secrets (only `hasApiKey`, `hasHmacSecret`, `hasCallbackSecret`, `apiKeyPrefix`). All writes are transactional + audited.

## Configuration

```json
"Integration": { "TrustForwardedHeaders": false, "RequireHttps": true, "MaxBodyBytes": 262144,
                 "CallbackTimeoutSeconds": 10, "DeliveryIntervalSeconds": 15 },
"Workers": { "Enabled": true }
```

## Dependencies on other modules

- `ILeadIntakeService` (CRM, agent 2) must be registered; it should publish `lead.created` with `OriginApplicationId = SourceApplicationId`.
- The outbox dispatcher (`IEventDispatcher`, agent 5) invokes `integration-sync`. Events published by other modules should carry
  `OriginApplicationId` when a change was caused by a website so the loop guard can work.

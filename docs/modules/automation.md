# Module: Automation & Messaging (agent 5)

The shared automation engine of xFlow AI CRM. **Every reminder, customer message, automatic task and webhook goes through this module** — other modules only publish domain events (outbox) and never send messages inline.

## Components
| Component | File | Purpose |
|---|---|---|
| `EventDispatcher` (`IEventDispatcher`) | `Infrastructure/Automation/EventDispatcher.cs` | Claims `wf.DomainEvents` (READPAST/UPDLOCK, 5-min lease), calls every `IDomainEventHandler.CanHandle` in its own DI scope as the `AUTOMATION` actor, marks `PROCESSED`; on failure re-queues with backoff 30s·2^(n-1), `FAILED` after 5 attempts. Handlers that already succeeded are recorded in `wf.DomainEventHandlerRuns` and skipped on retry. |
| `AutomationEventHandler` | same | Built-in handler `automation.workflows`: starts workflow executions. |
| `WorkflowEngine` (`IWorkflowEngine`) | `Infrastructure/Automation/WorkflowEngine.cs` | Start / resume / test-run / cancel executions; runs nodes. |
| `EntityContextLoader` | `Infrastructure/Automation/EntityContextLoader.cs` | Read-only data context (`lead.*`, `customer.*`, `contract.*`, `owner.*`, `event.payload.*`, flat template aliases). |
| `ScheduledScanner` (`IScheduledScanner.RunAsync(now)`) | `Infrastructure/Automation/ScheduledScanner.cs` | Time-based events, de-duplicated via `wf.ScheduledEventMarks`. |
| Workers | `AutomationWorkers.cs` | `AutomationDispatchWorker` (every 2s: dispatch + resume due executions), `AutomationSchedulerWorker` (every 5 min). Registered only when `Workers:Enabled` (default `true`). |
| `MessageService` (`IMessageService`, `IMessageDispatcher`) | `Infrastructure/Messaging/MessageService.cs` | The only path for outbound customer messages. |
| Providers | `Infrastructure/Messaging/Providers.cs` | `SmtpEmailProvider` (MailKit), `ZaloZnsProvider` (Zalo OA ZNS), `EsmsSmsProvider` (eSMS.vn) behind `IEmailProvider` / `IZaloProvider` / `ISmsProvider`. |
| `AnthropicTextGenerator` (`IAiTextGenerator`) | `Infrastructure/Automation/AnthropicTextGenerator.cs` | `ai_generate` node via Anthropic Messages API. |
| `ProviderSettingsStore` | `Infrastructure/Messaging/ProviderSettings.cs` | Provider settings in `core.Settings`, secrets encrypted with `ISecretProtector`, masked on read. |
| Admin services | `WorkflowAdminService.cs`, `MessagingAdminService.cs` | CRUD/versioning/validation behind the controllers in `Api/Controllers/Automation`. |
| Pure logic (unit-tested) | `Core/Automation/ConditionEvaluator.cs`, `AutomationCatalog.cs` (meta, `WorkflowConfigValidator`, `ReminderBuckets`), `Core/Messaging/Messaging.cs` (`MessagePolicy`, `RecipientNormalizer`, `UnsubscribeToken`) | |

## Background actor
`AddAutomationModule` decorates the host's `ICurrentUser` registration (`ActorScope.AddActorOverride`). A scope created with `ActorScope.Create(sp, ActorScope.Automation)` resolves `ICurrentUser` as `SystemUser("AUTOMATION")`, so audit rows/outbox events written by workers are attributed to `AUTOMATION` (scheduler: `SYSTEM`).

## Execution guard rails
- `CausationDepth >= 5` → execution recorded as `CANCELLED` (infinite loop protection). Events published by actions carry `depth + 1` and the original `CorrelationId`.
- Unique `(WorkflowId, DomainEventId)` → an event re-delivered never starts a second execution.
- `MaxRunsPerEntityPerDay` per workflow + rate-limit key (rolling 24h, serialized with `sp_getapplock`) → excess recorded as `CANCELLED`.
  The key is stored in `wf.WorkflowExecutions.RateLimitKey` (migration `0510_Workflow_Run_Limit_Key.sql`, index `IX_WfExecutions_RateLimit`):
  `<EntityType>:<EntityId>` for every event except CAMPAIGN events, which are limited per recipient — payload `leadId` (`LEAD:n`), else
  `contactId` (`CONTACT:n`), else `recipientId` (`CAMPAIGN_RECIPIENT:n`), else the campaign. Logic: `WorkflowRunLimitKey` (Core, unit-tested).
- `StepCount` cap 200; unknown node / exception → `FAILED` with message; each node logged in `wf.WorkflowExecutionLogs` (`OK`, `SKIPPED`, `BLOCKED`, `FAILED`, `WAITING`, `RETRY`, `CANCELLED`).
- Each step (DB side effect + log + state) is one transaction guarded by `Status='RUNNING'`, so a cancel between steps rolls the pending step back.
- Executions run the definition of their own `VersionNo` (from `wf.WorkflowVersions`); entity data is reloaded on every resume, `vars`/event/retry counters persist in `ContextJson`.
- Lease `LockedUntil` 5 min; a `RUNNING` execution whose lease expired (crashed worker) is resumed by the worker.

## Idempotency keys
| Effect | Key |
|---|---|
| Message | `mkt.MessageDeliveryLogs.DedupeKey = wf:{executionId}:{nodeId}` (row inserted `QUEUED` before the provider call) |
| Task | `CreateTaskCommand.SourceKey = wf:{executionId}:{nodeId}` |
| Webhook | header `Idempotency-Key: wf:{executionId}:{nodeId}` |
| Scheduler event | `wf.ScheduledEventMarks (EventType, EntityType, EntityId, Bucket)` |

## Scheduler events
| Event | Entity | Condition | Bucket |
|---|---|---|---|
| `opportunity.stale` | OPPORTUNITY | open, `COALESCE(LastActivityAt, UpdatedAt, CreatedAt)` older than `Automation:StaleOpportunityDays` (7) | last activity + period index (re-reminds each period) |
| `payment.overdue` | PAYMENT_SCHEDULE | `sales.vReceivables` PENDING/PARTIAL of a payable (signed or later) contract, due date before today (Vietnamese calendar day) | due date + 1/7/15/30/60/90 days overdue |
| `contract.maintenance_expiring`, `contract.warranty_expiring` | CONTRACT | SIGNED/IN_PROGRESS/COMPLETED, end date within the largest reminder day ahead / max(30, largest after-day) behind; maintenance reminders stop once a RENEWAL contract (SIGNED/IN_PROGRESS/COMPLETED) exists for it | end date + configured reminder days (setting `renewals.reminders`, default 90/60/30/7/0 before, 7 after); payload `daysRemaining`, `bucket`, `endDate`, `termId`, `termType` |
| `contract.service_expiring` | CONTRACT (mark on SERVICE_TERM) | active HOSTING/SUPPORT or manual service term (`sales.ServiceTerms`) in the reminder window; not when its renewal case is WON/LOST | same buckets; see [renewals](renewals.md) |
| `renewal.expired` | CONTRACT (mark on SERVICE_TERM) | active term past its end date, case not WON | term end date |
| `quotation.expired` | QUOTATION | `SENT` and `ValidUntil` passed → status set to `EXPIRED` (audited) | valid-until date |
| `task.overdue` | TASK | OPEN/IN_PROGRESS, `DueAt` passed (last 30 days) | due time |

## Messaging rules (`MessageService`)
1. Channel EMAIL / ZALO / SMS; template resolved by Code + Channel + Language with fallback to `vi`; inactive/missing → `FAILED`.
2. Recipient normalised (email lower-case; phone `84xxxxxxxxx`); invalid/missing → `FAILED`.
3. Purpose = MARKETING if either the template or the caller says so.
4. `UnsubscribeRecords` channel `ALL` blocks everything; a channel unsubscribe blocks MARKETING only (service notices still go out).
5. MARKETING requires consent recorded for the address actually messaged: a lead or contact whose normalised email / phone is the recipient has `MarketingConsent = 1` (the `marketingConsent` context value is kept for templates and conditions but is not trusted for sending, so a workflow cannot borrow the triggering record's consent for another address). At most `Messaging:MarketingCapPerWeek` (3) marketing messages per **person** per 7 days, counted over all addresses (emails and mobiles) of the leads/contacts holding the recipient, on every channel; per-address applocks are taken in one sorted order. Unsubscribe stays per address and channel (or ALL): unsubscribing SMS does not stop email.
6. ZALO only for TRANSACTIONAL templates with `ProviderTemplateId`; SMS daily budget `messaging.sms.dailyLimit`, counted per Vietnamese calendar day (from 00:00 ICT).
7. Marketing emails get a signed unsubscribe link (`{{unsubscribeUrl}}`, appended automatically if the template does not include it) and `List-Unsubscribe` + `List-Unsubscribe-Post` headers. Requires `Messaging:PublicBaseUrl` or `messaging.email.publicBaseUrl`.
8. Provider not configured → `BLOCKED NO_PROVIDER`; provider rejection/transport error → `FAILED`.
Block reasons: `NO_CONSENT`, `UNSUBSCRIBED`, `FREQUENCY_CAP`, `NO_PROVIDER`, `DAILY_LIMIT`, `SMS_BUDGET` (monthly SMS budget/limit exceeded, MARKETING only), `ZALO_TEMPLATE_REQUIRED`, `TEST_RUN`.

## Settings (`core.Settings`)
| Key | Fields (secret*) |
|---|---|
| `messaging.email` | host, port, security (AUTO/NONE/SSL/STARTTLS), username, password*, fromEmail, fromName, replyTo, publicBaseUrl |
| `messaging.zalo` | appId, appSecret*, oaSecretKey* (webhook signature), accessToken* (manual fallback; OAuth tokens live encrypted in `mkt.ZaloOaConnections`), apiUrl (default `https://business.openapi.zalo.me/message/template`), templateApiUrl, oauthUrl, oaName |
| `messaging.sms` | apiKey*, secretKey*, brandname, smsType (2), marketingBrandname, marketingSmsType (1), dailyLimit (500), apiUrl (eSMS SendMultipleMessage_V4_post_json) |
| `messaging.smsBudget` | monthlyBudget, monthlyMessageLimit, costPerSegment, alertPercent (80) |
| `messaging.customerReminders` | enabled, appointmentHoursBefore ([24]), paymentDueDays ([3,0]), language |
| `ai` | apiKey*, model (`claude-sonnet-5-5`), baseUrl, maxTokens, fallbacks (`default`/`none`), timeoutSeconds |
| `automation.webhook` | secret* (HMAC-SHA256 signing key, ≥16 chars) |

Configuration: `Workers:Enabled`, `Automation:StaleOpportunityDays|DispatchIntervalSeconds|ScanIntervalMinutes|TaskOverdueLookbackDays`, `Messaging:MarketingCapPerWeek|PublicBaseUrl|UnsubscribeSecret` (defaults to a key derived from `Security:DataEncryptionKey`), `Messaging:AllowPrivateSmtpHosts` (default false; Development/Testing only — elsewhere the API refuses to start with it).

Provider security:
- Endpoint fields (`ProviderField.Endpoint`): SMTP `host`/`port`, Zalo and SMS `apiUrl`, AI `baseUrl`. Changing one (compared by effective value, so
  re-sending the default is not a change) requires settings.manage and clears every stored secret of that provider unless new values are sent in
  the same request – a stored secret is never sent to a destination it was not entered for. Audit `provider.endpoint_changed` (old/new endpoint,
  cleared secrets) next to `SETTINGS_UPDATED`.
- Outbound HTTP clients of the webhook node, Zalo, SMS and AI use `PublicNetworkGuard` (connect-time DNS check against `Core.Security.NetworkAddressPolicy`,
  no proxy, no redirects). SMTP resolves and checks the host the same way before MailKit connects, unless `Messaging:AllowPrivateSmtpHosts=true`.
- Provider errors never contain the remote response body or server text (it is logged server-side); the provider test returns the HTTP status or
  provider error code with a generic message.

## API (`/api/v1`)
| Endpoint | Permission |
|---|---|
| `GET workflows` (status, triggerEvent, search) · `GET workflows/{id}` · `GET workflows/{id}/versions` | automation.view |
| `POST workflows` · `PUT workflows/{id}` (rowVersion; new version; ACTIVE → DRAFT unless caller has automation.approve) · `DELETE workflows/{id}` (not system) · `POST workflows/{id}/pause` · `POST workflows/{id}/test-run {entityType, entityId}` | automation.manage |
| `POST workflows/{id}/activate` (re-validates) | automation.approve |
| `GET workflow-executions` (workflowId, status, entityType, entityId, isTestRun) · `GET workflow-executions/{id}` (logs, messages, context) | automation.view |
| `POST workflow-executions/{id}/cancel` | automation.manage |
| `GET automation/meta` → triggerEvents, nodeTypes (configSchema), conditionOps, updateFieldWhitelist, channels, limits | automation.view |
| `GET message-templates` (channel, purpose) · `GET message-templates/{id}` | automation.view |
| `POST/PUT/DELETE message-templates` · `POST message-templates/{id}/preview {context?, entityType?, entityId?}` → subject, body, missing placeholders | messaging.manage |
| `GET message-logs` (channel, status, recipient, entityType, entityId, workflowExecutionId, from, to) · `GET/POST/DELETE unsubscribes` | messaging.manage |
| `GET messaging/providers` (masked) · `PUT messaging/providers/{email|zalo|sms|ai|webhook}` (ai/webhook and any endpoint change also need settings.manage → 403 `endpoint_change_forbidden`; secret `********`/empty keeps stored value, except that an endpoint change clears secrets not re-entered in the same request) · `POST messaging/providers/{channel}/test {recipient, templateId?, templateData?, message?}` | messaging.manage |
| `GET|POST /api/public/unsubscribe?token=` (no auth, HMAC token, RFC 8058 one-click) | public |

## Database (migration `0500_Automation_Engine.sql`)
`wf.DomainEventHandlerRuns`, `wf.ScheduledEventMarks`, `wf.AssignmentCursors`; indexes for frequency cap / execution messages; templates `MAINTENANCE_EXPIRING` (vi, en), `MAINTENANCE_EXPIRED` (vi); ACTIVE system workflows `CONTRACT_MAINTENANCE_RENEWAL` (contract.maintenance_expiring → renewal task for contract owner + service email to the customer's primary contact) and `PAYMENT_OVERDUE_REMINDER` (payment.overdue → collection task + notification for the contract owner).

## Dependencies on other modules
- `ITaskWriter` (CRM) — required by `create_task`; without it the node fails with a clear error.
- `INotificationWriter` (Identity/System) — optional; without it `notify` is logged `SKIPPED`.
- Entity tables of CRM/Sales are only read, except the whitelisted `update_field` / `assign_owner` writes (audited, events published).

## Engine extensions (migration `0970_Automation_Extensions.sql`)
Code: `Core/Automation/AutomationExtensions.cs` (node/trigger catalogue, `TriggerConfig`, `ScheduleCalculator`, validation),
`Infrastructure/Automation/WorkflowActionRunner.cs`, `AutomationCausation.cs`, `ScheduledScanner.Extensions.cs`, `WorkflowReminderDispatcher.cs`,
`WorkflowAdminService.Extensions.cs`, `Api/Controllers/Automation/WorkflowExtensionsController.cs`; UI `frontend/src/components/automation/*`, `lib/automationX.ts`.

- **Actor model.** Record-creating nodes resolve `wf.Workflows.ApprovedBy` into a `StoredUserPrincipal` (current roles, permissions, data scope)
  and run the module service in `ActorScope.Create(sp, principal)`; the node requires the permission of the matching endpoint
  (`quotations.create`, `contracts.create`, `projects.manage`, `tickets.manage`, `ai.use`). No / inactive approver or missing permission → node FAILED.
  `CausationOverride` + `CausationEventPublisher` (decorates `IEventPublisher`) give every event published by those services the execution's
  depth + 1 and correlation id, so the depth guard (5) applies; `create_ticket` is refused on `ticket.created`.
- **Idempotency.** `wf.WorkflowActionResults (ExecutionId, NodeId, ResultType, ResultId, Summary)` — a node with a recorded result is SKIPPED
  ("already done"). Quotation/contract creation happen inside the step transaction (record + audit + step log + result commit together).
  Reminders: `wf.WorkflowReminders` UNIQUE(ExecutionId, NodeId, UserId), delivered by the dispatch loop (`WorkflowReminderDispatcher`, UPDLOCK/READPAST)
  as `AUTOMATION_REMINDER` notifications; cancelling the execution cancels PENDING reminders.
- **AI agent node.** `AgentConversationService.CreateAsync/SendAsync` as the approver (budget enforced by the AI module; outcome BudgetExceeded → FAILED);
  other non-usable outcomes are logged as WARNING and the flow continues. `proposeTask` → `AgentActionService.ProposeAsync` (CREATE_TASK, status PROPOSED,
  `ToolCallId` NULL); never auto-confirmed. Results `AI_CONVERSATION`, `AI_ACTION`.
- **Triggers.** `wf.Workflows.TriggerConfigJson` (validated on save/activate; normalised per trigger). Scanner events: `customer.inactive`
  (entity CUSTOMER, bucket `{N}:{lastInteraction:yyyyMMddHHmm}:{period}`, payload inactiveDays/daysInactive/lastInteractionAt/period, one scan per distinct N)
  and `schedule.fired` (entity `SCHEDULE`, id = workflow id, bucket = local occurrence `yyyyMMddHHmm`, occurrences before ApprovedAt skipped).
  `WorkflowEngine.StartForEventAsync` filters candidates with `TriggerConfig.Matches` (same N / own schedule only). `GET workflows/{id}` returns `triggerConfig`, `nextRunAt`.
- **Versions.** `wf.WorkflowVersions` + Name, MaxRunsPerEntityPerDay, TriggerConfigJson, PublishedAt/By, RolledBackFromVersionNo; trigger
  `wf.TR_WorkflowVersions_Immutable` (THROW 51070 on delete, 51071 on content change; only PublishedAt NULL→value). Rollback copies an old version into
  version N+1, status ACTIVE, ApprovedBy = caller, audit `ROLLBACK`; `workflow_rollback_current` (422) for the current version.
- **Re-run.** `wf.WorkflowExecutions.RerunOfExecutionId/RerunBy`; the event unique index is filtered to original executions. A re-run is a WAITING execution
  of the current version (log `RERUN/QUEUED`, audit `RERUN` on WORKFLOW_EXECUTION with reason); single re-run runs immediately (`IWorkflowEngine.RunQueuedAsync`),
  bulk ones are picked up by the worker. Refusals (422): `execution_rerun_test_run`, `execution_rerun_not_failed`, `execution_rerun_workflow_deleted`,
  `execution_rerun_in_progress`, `execution_rerun_already_succeeded`.

| Endpoint | Permission |
|---|---|
| `GET workflows/{id}/versions` (now with publish/rollback info, `isCurrent`) · `GET workflows/{id}/versions/{versionNo}` | automation.view |
| `POST workflows/{id}/versions/{versionNo}/rollback {rowVersion?}` → workflow detail | automation.approve |
| `POST workflow-executions/{id}/rerun {reason?}` → execution detail of the new execution | automation.manage |
| `POST workflow-executions/rerun {executionIds[1..100], reason?}` → `[{executionId, newExecutionId, errorCode, error}]` | automation.manage |
| `GET workflow-executions` adds `from`, `to` (Vietnamese days, inclusive), `triggerEvent`, `rerunOf`, `origin` (EVENT/TEST/RERUN), `search` (also matches the error) | automation.view |
| `GET workflow-executions/{id}` adds `results` (records created) and `reruns` | automation.view |

Tests: `AutomationExtensionsTests` (save validation, quotation draft as approver + permission refusal, re-run single/bulk/refusals/audit/filters,
contract from ACCEPTED quotation + causation depth, ticket/project task/reminder dispatch, AI agent + PROPOSED action, versions/rollback/immutability,
schedule and inactive-customer scans) and `AutomationExtensionsUnitTests` (schedule maths in VN time, trigger matching, installments).

## Campaign builder nodes (migration `1030_Campaign_Nodes_Packages.sql`)
`wait_for_reply` and `branch_field` (both with an `else` output), `update_opportunity` and `convert_lead` — dispatched by `WorkflowEngine` to
`CampaignNodeRunner`, validated by `CampaignNodeCatalog.Validate`. A waiting `wait_for_reply` keeps the execution `WAITING` on the node
(`ResumeAt` = deadline) and is woken early by an inbound or manual reply; `CancelAsync` cancels open `wf.ReplyWaits`. Per-node statistics:
`GET workflows/{id}/node-stats`. Details, permissions and APIs: `docs/modules/marketing.md` → "Campaign builder nodes and replies".

## Tests (`tests/XFlow.Crm.Tests/Automation`)
Unit: condition evaluator, message policy/frequency cap, phone/email normalisation, unsubscribe token, HTML/Zalo rendering, reminder buckets, config validator.
Integration (`AutomationApiFactory` with stub providers, test task/notification writers, stub webhook handler): seeded lead intake exactly once, depth guard, delay + resume, cancel, round-robin assignment, ai_generate vars, test-run, webhook HMAC + retry, dispatcher retry/backoff/FAILED, marketing consent/cap, unsubscribe link, dedupe, templates CRUD/preview, Zalo/SMS, provider settings masking, NO_PROVIDER, MailKit against an in-process SMTP server, scheduler buckets (maintenance, overdue payment, quotation expiry, task overdue, stale opportunity), workflow validation 400 / versioning / approval / meta.

## Zalo OA & SMS extras (`Infrastructure/Messaging/ZaloSms`, migration `1050_Zalo_Sms_Extras.sql`)
- `ZaloOaService`: OAuth v4 + PKCE connect (`mkt.ZaloOauthStates`, single-use, 15 min, same user), encrypted access/refresh tokens in `mkt.ZaloOaConnections`,
  `ZaloOaTokenWorker` refreshes before expiry (applock `zalo-oa-token`), failures → status `REFRESH_FAILED`/`EXPIRED` + one `MESSAGING_ALERT` notification to `messaging.manage` users.
  `ZaloZnsProvider` takes its token from `IZaloAccessTokenSource` (falls back to the manual `accessToken`).
- `ZnsTemplateService` / `ZnsTemplateValidator`: template sync (`mkt.ZnsTemplates`), parameter → CRM variable mapping (creates the ZALO MessageTemplate), validation of every send.
- `MessagingCallbackService`: Zalo webhook (signature `mac=sha256(appId+body+timestamp+oaSecretKey)`, dedupe in `mkt.ProviderCallbacks`), `user_received_message` → DELIVERED,
  `user_send_*` → `mkt.InboundMessages` + ZALO activity + event `message.replied` (LEAD, or CUSTOMER with `contactId`); eSMS status callback (per-message HMAC token) → DELIVERED/FAILED + actual cost.
- `SmsBudgetService` (`ISmsBudgetGuard`, called by `MessageService` after the daily limit): monthly budget/limit, MARKETING blocked with `SMS_BUDGET`, TRANSACTIONAL sent and audited, dashboard.
- `OtpService`: HMAC-hashed 6-digit codes (`mkt.OtpChallenges`), expiry, attempts, resend/phone/user rate limits; portal phone verification (`mkt.PhoneVerifications`).
- `CustomerReminderService`: per-contact opt-in (`mkt.ContactReminderPreferences`), appointment + payment-due reminders by ZNS/SMS, run from `WorkspaceReminderWorker`.
- Config: `ZaloSms:RefreshBeforeMinutes|TokenWorkerIntervalMinutes|OtpLengthMinutes|OtpMaxAttempts|OtpResendSeconds|OtpMaxPerPhonePerHour|OtpMaxPerUserPerDay`.
- Tests: `tests/XFlow.Crm.Tests/Automation/ZaloSmsTests.cs` (stub `HttpMessageHandler` for the Zalo OAuth/template/ZNS and eSMS clients).

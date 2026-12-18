# Workspace module (calendar, notification center, sessions, search, admin settings)

Code: `Infrastructure/Workspace` (services, reminder scanner, retention job), `Infrastructure/Modules/WorkspaceModule.cs`,
`Api/Controllers/Workspace/WorkspaceControllers.cs`, frontend `pages/workspace/*`, `components/workspace/SessionsPanel.tsx`, `lib/workspace.ts`.
Migration: `0990_Workspace.sql`.

## Activities & calendar (`/activities`)
* `crm.Activities` gained `Status` (PLANNED / DONE / CANCELLED; existing rows are DONE), `Location`, `ReminderMinutes` (0–10080, PLANNED only),
  `CompletedAt`, `UpdatedAt/By`, `RowVersion`; activity type `APPOINTMENT` was added.
* `GET /activities?from&to&mine&status&activityType` (UTC `[from, to)`, at most 120 days), `GET/PUT /activities/{id}` (RowVersion, 409 on conflict),
  `POST /activities/{id}/complete|cancel` (`activity_not_planned` 422 otherwise). Permission `activities.manage`; the parent record's data scope applies;
  only the author or an ALL-scope user may change an activity; SYSTEM activities are immutable. Audit: `activity.updated/completed/cancelled`.
* Tasks join the calendar through `GET /tasks?assignee=me&dueFrom&dueTo` (`tasks.view`).
* The page shows a month or week grid (Monday first, Vietnamese calendar days) and a list, and creates, edits, completes and cancels activities.
  `/activities?date=yyyy-MM-dd&activity={id}` (the reminder link) opens that activity.

## Reminders
`WorkspaceReminderScanner` (worker `WorkspaceReminderWorker`, every `Workspace:ReminderScanIntervalMinutes`, default 1):
* **Appointments**: PLANNED activities whose `ActivityAt - ReminderMinutes` has passed (up to 30 minutes late) notify their owner (`ACTIVITY_REMINDER`).
  Idempotent through `wf.ScheduledEventMarks` (`activity.reminder`, bucket = time + minutes), so a rescheduled activity is reminded again.
* **Payment due**: installments in `sales.vReceivables` (PENDING/PARTIAL, remaining > 0, payable contract) due within the configured days notify the
  contract owner and, optionally, active ACCOUNTANT users (`PAYMENT_DUE_SOON`), once per installment and window (`payment.due_soon`).
* Settings `GET /settings/reminders` (any signed-in user), `PUT` (`settings.manage`): `paymentDueDays` (≤ 10 values, 0–90; default 7, 3, 1),
  `notifyAccountants`, `defaultActivityReminderMinutes`. Stored in `core.Settings` key `workspace.reminders`; audit `settings.reminders_updated`.

## Notification center (`/notifications`)
* `GET /notifications/history?type&read&from&to&search&page&pageSize`, `GET /notifications/types` (counts), `POST /notifications/{id}/read|unread`,
  `POST /notifications/history/read-all?type&from&to&search`. Only the caller's own notifications (others → 404).
* Preferences `GET/PUT /notifications/preferences` (table `core.NotificationPreferences`, defaults in-app on, e-mail off; audit
  `notification.preferences_updated`). `NotificationWriter` honours them: in-app off → no row; e-mail on → outbox event
  `notification.email_requested` → `NotificationEmailHandler` sends template `NOTIFICATION_EMAIL` (vi/en) with dedupe key per event.

## Sign-in sessions
A session is a refresh-token family (`sec.RefreshTokens.FamilyId`); access tokens carry its id in the `sid` claim.
* `GET /auth/sessions`, `DELETE /auth/sessions/{id}`, `POST /auth/sessions/revoke-others` (needs a token with `sid`, else `current_session_unknown`).
* Administrators (`users.manage`): `GET /users/{id}/sessions`, `DELETE /users/{id}/sessions/{sid}`, `POST /users/{id}/sessions/revoke-all`.
* Revoking marks every token of the family revoked; `SessionTokenValidator` rejects access tokens of a revoked family within
  `Jwt:StampCacheSeconds`. Audit: `auth.session_revoked`, `auth.sessions_revoked`, `auth.session_revoked_by_admin`, `auth.sessions_revoked_by_admin`.
* UI: "Sign-in sessions" card on the profile page; sessions button per user on the Users page.

## Global search
`GET /search?q&limit=5&groups=` (q 2–100 characters, limit 1–10) searches leads, customers, contacts, opportunities, quotations, contracts,
projects, tickets and products through each module's own list service, so permissions and data scope are exactly those of the list screens;
groups without permission are omitted; customer accounts get 403. The topbar search shows the groups with their totals.

## Lead scoring configuration (`/settings/lead-scoring`)
`LeadScoringConfig` (weights summing to 100, HOT/WARM/qualified thresholds, keyword lists) is stored in `core.Settings` key `leads.scoring`;
the built-in values are the defaults. `GET/PUT /settings/lead-scoring`, `POST .../reset`, `POST .../preview` (score sample facts with an unsaved
configuration), `POST .../rescore` (re-scores every non-converted lead in batches; audit `leads.rescored_all`). All require `settings.manage`.
Lead intake, lead edits and discovery read the active configuration (cached 30 s).

## Data retention (`/system/workspace`)
`GET/PUT /settings/retention` (`auditLogDays` ≥ 365, other periods ≥ 30, ≤ 3650, empty = keep forever, `autoPurgeEnabled`),
`POST /settings/retention/preview` (dry-run counts), `POST /settings/retention/purge`. Purged: `core.AuditLogs`, `intg.IntegrationRequests`,
processed `intg.WebhookEvents`, finished `intg.IntegrationSyncLogs`, non-campaign and non-queued `mkt.MessageDeliveryLogs`, `core.Notifications`.
Business records are never purged. Deletes run in batches of 5,000; every purge is audited (`retention.purged`).
`DataRetentionWorker` runs every `Workspace:RetentionIntervalHours` (default 6) when automatic purge is enabled.

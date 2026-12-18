# Module: Lead intake enrichment & nurture sequences

Extends the CRM lead intake (see `crm.md`) and the marketing module (see `marketing.md`). Code:
`XFlow.Crm.Core/Leads/LeadNurture.cs` (pure rules), `Infrastructure/Crm/LeadEnrichmentService.cs`, `LeadAssignmentRuleService.cs`,
`Infrastructure/Marketing/Nurture*.cs`, `Modules/LeadNurtureModule.cs`, controllers `Crm/LeadEnrichmentController.cs` and
`Marketing/NurtureController.cs`. Migration `1020_Lead_Nurture.sql`. Frontend: `src/pages/nurture/*`, `src/lib/nurture.ts`, i18n namespace `leadNurture`.

## 1. Intake enrichment (every new lead: web form, integration API, import, discovery, manual)
Runs inside the intake transaction of `LeadIntakeService` and writes `crm.LeadEnrichmentLogs` (one row per step, shown on the lead page):

| Step | Meaning |
|---|---|
| `NORMALIZE_PHONE` / `INVALID_PHONE` | phone normalised to `0xxxxxxxxx` (VN), or kept raw when it is not a valid number |
| `NORMALIZE_EMAIL` / `NORMALIZE_COMPANY` | lower-cased email; company name without legal-form words / diacritics |
| `DERIVE_DOMAIN` / `FREE_MAIL_IGNORED` | `Leads.CompanyDomain` from the corporate email domain (else website); gmail/yahoo/… ignored |
| `MATCH_LEAD` / `MATCH_CUSTOMER` / `MATCH_CONTACT` | duplicate of an existing lead; linked customer / contact (existing matching rules) |
| `SIMILAR_LEADS` | other open leads of the same company domain or normalised company name (merge candidates) |
| `ASSIGNMENT` | how the owner was chosen: `EXPLICIT`, `RULE` (+ rule id), `ROUND_ROBIN`, `DEFAULT_OWNER`, `NONE`, `DUPLICATE` |
| `MERGE` | written on both leads by a merge |

No external API is called (registry connectors are a separate package).

### Assignment rules (`crm.LeadAssignmentRules`, `crm.LeadAssignmentRuleMembers`)
`ILeadAssignmentService.ChooseAsync`: explicit owner → **first active rule by `Priority` (then id)** whose conditions all match
(product lines, provinces – compared without diacritics / "Thành phố", "TP.", "Tỉnh" –, source channels, source websites; empty = any)
and that has an active member → owner by `ROUND_ROBIN` (after `LastAssignedUserId`) or `LEAST_LOADED` (fewest NEW/CONTACTED/NURTURING/QUALIFIED
leads, then least recently assigned) → the existing skill-based round robin → `DefaultOwnerUserId` → unassigned. Duplicates keep the original owner.
`POST lead-assignment-rules/test` previews the decision in a rolled-back transaction (the round-robin pointer does not move).

### Duplicate suggestions & merge
`GET leads/{id}/merge-candidates` scores other leads in the caller's data scope (tax code 50, phone 40, email 40, company name 25,
company domain 20; capped 100) and returns the comparable fields. `POST leads/{targetId}/merge {sourceLeadId, takeFromSource[]}`
(applock `crm:lead-intake`): empty target fields are filled from the source, fields listed in `takeFromSource` overwrite; consent is OR-ed;
activities, tasks, files, tags and opportunities move to the target; leads pointing to the source as duplicate are re-pointed; the source's open
intake task is cancelled; the source becomes `DUPLICATE` with `MergedIntoLeadId/MergedAt`, its nurture enrollments exit (`MERGED`); a SYSTEM
activity is added on the target; audit `lead.merged`. Errors: `lead_merge_self`, `lead_already_merged`, `lead_merge_converted` (a converted lead can
only be the target).

## 2. Nurture sequences (`mkt.NurtureSequences`, `NurtureSteps`, `NurtureEnrollments`, `NurtureStepRuns`, `NurtureLinks`, `NurtureEvents`)
* **Sequence**: up to 20 steps (EMAIL / SMS / ZALO, an existing message template of that channel, delay 0–365 days + 0–23 hours after the
  previous step); send window in **Vietnam time** (`SendWindowStartHour`–`SendWindowEndHour`, `SendDays` Monday-first `1111100`, skip public
  holidays from `IHolidayCalendar`); exit flags (reply, converted, opportunity created, unsubscribed, disqualified); automatic enrollment
  (statuses among NEW/CONTACTED/NURTURING/QUALIFIED, score range, grades, product lines).
* **Status flow**: `DRAFT → ACTIVE ⇄ PAUSED → ARCHIVED` (archive from any; exits active enrollments with `SEQUENCE_ARCHIVED`). Steps and
  conditions are editable only in DRAFT/PAUSED; removing the step an enrollment waits on moves it to the following step (or completes it).
  Delete only for a DRAFT without enrollments. Activation needs ≥ 1 step and active templates.
* **Enrollment**: manual (`leadIds`, max 500, each in the caller's data scope), by **LEAD segment** (needs `nurture.manage`, audience limit as campaigns),
  or automatic (worker: leads created/updated after activation that match, each lead auto-enrolled once per sequence). One ACTIVE enrollment per
  lead and sequence (filtered unique index). Skips are reported (`LEAD_NOT_FOUND`, `LEAD_MERGED`, `LEAD_STATUS_x`, `ALREADY_ENROLLED`, `NO_STEPS`).
* **Worker** (`NurtureWorker`, every `Nurture:WorkerIntervalSeconds` = 60 s, `Nurture:MaxPerPass` 200, `MaxAutoEnrollPerPass` 500,
  `LeaseMinutes` 5): claims due enrollments of ACTIVE sequences with a lease (`UPDLOCK, READPAST`), re-checks exit conditions, aligns the due time
  to the window (outside → next allowed time, no send), writes a `PENDING` run row (`UNIQUE(EnrollmentId, StepId)`), then sends through
  `IMessageDispatcher` with purpose of the template and `DedupeKey = nurture:{enrollmentId}:{stepId}[:{attempt}]` → **idempotent** across crashes
  and passes. The messaging pipeline enforces consent, unsubscribe list, weekly MARKETING frequency cap and SMS daily limit:
  `FREQUENCY_CAP` → deferred to next day (skipped after 5 deferrals), `NO_PROVIDER` / `DAILY_LIMIT` → retry in 1 h, `UNSUBSCRIBED` → exit,
  other blocks (`NO_CONSENT`, `NO_ADDRESS`, `ZALO_TEMPLATE_REQUIRED`) → step skipped, sequence continues. Zalo marketing messages are
  blocked by the existing messaging policy (same as campaigns).
* **Tracking** (email): links rewritten to `/api/public/nurture/c/{token}`, open pixel `/api/public/nurture/o/{token}` (HMAC tokens with a key derived
  from the campaign tracking key; forged → 404). First click adds a lead activity; open/click counts per run and `OPENED`/`CLICKED` events.
* **Exit conditions**: domain events (`lead.status_changed`, `lead.converted`, `opportunity.created`) via `NurtureEventHandler`; re-registration of the
  lead (duplicate intake) and `POST nurture-enrollments/{id}/replied` count as a reply; unsubscribe detected at send time.
* **Timeline / stats**: per enrollment events + runs; per step sent / opened / clicked / replied / skipped / failed / pending and exit reasons.

## API (`/api/v1`) and permissions
| Endpoint | Permission |
|---|---|
| `GET leads/{id}/enrichment`, `GET leads/{id}/merge-candidates` | `leads.view` (+ data scope) |
| `POST leads/{id}/merge` | `leads.merge` (+ scope on both leads) |
| `GET/POST lead-assignment-rules`, `GET/PUT/DELETE lead-assignment-rules/{id}`, `POST lead-assignment-rules/test` | `leads.rules.manage` |
| `GET marketing/nurture-sequences[/{id}]`, `GET …/{id}/stats`, `GET …/{id}/enrollments`, `GET marketing/nurture-enrollments/{id}`, `GET leads/{id}/nurture` | `nurture.view` (enrollments lead-scoped) |
| `POST/PUT/DELETE marketing/nurture-sequences`, `POST …/{id}/activate|pause|archive` | `nurture.manage` |
| `POST …/{id}/enroll`, `POST marketing/nurture-enrollments/{id}/exit|replied` | `nurture.enroll` (segment: `nurture.manage`) |
| `GET /api/public/nurture/c/{token}`, `/o/{token}` | anonymous, signed token |

Seeded roles: ADMIN all; MARKETING_MANAGER `leads.merge`, `nurture.*`; MARKETING_STAFF `nurture.*`; SALES_MANAGER `leads.merge`,
`leads.rules.manage`, `nurture.view`, `nurture.enroll`; SALES_STAFF `nurture.view`, `nurture.enroll`; EXECUTIVE `nurture.view`.
Business errors (422): `nurture_name_taken`, `nurture_sequence_not_editable`, `nurture_sequence_not_deletable`, `nurture_invalid_transition`,
`nurture_no_steps`, `nurture_template_inactive`, `nurture_sequence_inactive`, `nurture_segment_not_lead`, `nurture_enrollment_closed`.
Audit: `lead_assignment_rule.*`, `lead.merged`, `nurture_sequence.created/updated/deleted/active/paused/archived`, `nurture.enrolled/exited/replied`.

## UI
* Marketing → **Chuỗi chăm sóc lead** (`/marketing/nurture`, `/marketing/nurture/:id`): list, editor (steps with D+n offsets, window, exit and
  auto-enroll conditions), statistics, enrolled leads with timeline, enroll dialog (leads or LEAD segment).
* Discovery/settings → **Phân công lead** (`/settings/lead-assignment`): rules CRUD with members and a preview.
* Lead detail: *Gộp lead* (candidates, side-by-side comparison, per-field choice, keep either lead), nurture panel (enroll, timeline, exit, mark
  replied), intake enrichment card, company domain, "merged into" banner.

## Tests
Backend `tests/XFlow.Crm.Tests/LeadNurture`: unit (domain, matcher, rules, schedule/window, exit evaluator), `LeadEnrichmentApiTests`
(intake log, scope 403/404, rules round robin / least loaded / preview / audit, merge, converted guard), `NurtureApiTests` (send + idempotency +
open/click tracking + completion, exit conditions incl. re-registration and unsubscribe, frequency-cap deferral, auto-enrollment + business-hours
alignment, lifecycle/validation/authorization/segments/archive). Frontend: `src/lib/nurture.test.ts`, `src/pages/nurture/NurturePages.test.tsx`.

# CRM module (Sales CRM core)

Owner: agent 2. Code: `Core/Crm/*`, `Infrastructure/Crm/*`, `Infrastructure/Modules/CrmModule.cs`, `Api/Controllers/Crm/*`,
tests in `tests/XFlow.Crm.Tests/Crm/*`, migration `0200_Crm_Indexes.sql`.

## Contracts implemented
| Contract | Implementation | Notes |
|---|---|---|
| `ILeadIntakeService` | `LeadIntakeService` | The single entry point for website (integration hub), discovery, manual and import leads |
| `ITaskWriter` | `TaskWriter` | Idempotent on `SourceKey` (`UPDLOCK, HOLDLOCK` + unique index) |

Optional dependency: `INotificationWriter` (implemented by another module) is resolved with `GetService`; when it is not
registered, no notification is written and everything else still works.

## Lead intake pipeline (one transaction, `sp_getapplock 'crm:lead-intake'`)
1. **Normalise** – phone → `0xxxxxxxxx` (`ContactNormalizer`), email lower-case, tax code (10 or 10-3 digits), company name
   (diacritics / legal-form words removed), website & `SourceWebsite` → domain (`https://hronline.vn/x` → `hronline.vn`).
   Invalid email / tax code / company size → `400` (`errors` per field). At least a valid phone, an email or a company name is required.
2. **Duplicate detection** – a non-deleted lead with the same `NormalizedPhone` OR `NormalizedEmail` OR `TaxCode` created in the
   last 180 days ⇒ the new lead is stored with `Status=DUPLICATE`, `DuplicateOfLeadId` = original (a chain always points at the
   first non-duplicate lead), owner = original owner, a `SYSTEM` activity *"Khách đăng ký lại từ {website}"* is added on the original
   and its `LastActivityAt` is bumped. No second follow-up task is created.
3. **Customer linking** – tax code → existing contact phone/email → corporate email domain / website domain = `Customers.WebsiteDomain`
   (free-mail and shared domains such as gmail.com, facebook.com are ignored). Sets `Leads.CustomerId` (and `ContactId`).
   Customers are only created by *convert*, which re-runs the same matching, so one company registering on several websites
   never yields two customers.
4. **Product** – `ProductLine` from the command → product code (`crm.Products.Code`) → the integration application
   (`SourceApplicationId`, else app whose website domain = source website). `ProductId` = the line's main product.
5. **Scoring** – `LeadScorer` (8 explained criteria, 0-100, HOT/WARM/COLD, priority). `InteractionCount` = number of earlier
   registrations of the same phone/email/tax code. Stored in `Score/Grade/Qualification/Priority/ScoreReasonsJson/ScoredAt`.
   `Qualification` (migration 0455) = QUALIFIED when score ≥ 45, the lead has a phone or e-mail and is not a support request, else
   UNQUALIFIED; recomputed on intake, edit and rescore, returned in lead list/detail, filterable (`?qualification=`), shown on the lead
   list (column + filter) and the lead score card. It is the scorer's verdict and independent of the workflow status `QUALIFIED`.
   **Engagement** (criterion `engagement`, max 10, migration 1110): earlier registrations ×3, marketing consent +1, campaign / nurture
   e-mail opens (≤ 2), link clicks ×2 (≤ 4), message replies ×3 (≤ 6) and logged DONE calls / meetings / demos / consultations /
   appointments ×2 (≤ 6) (`LeadEngagement.LoadAsync`). The outbox handler `leads.engagement_rescore` re-scores the lead on
   `campaign.email_opened` (first open), `campaign.link_clicked`, `message.replied` and `activity.logged`; a changed score is written
   to the enrichment log (step `ENGAGEMENT_RESCORE`, old → new score with the engagement explanation) and audited (`lead.rescored`).
   Converted, duplicate and merged leads are not re-scored.
6. **Assignment** (`LeadAssignmentService`, `sp_getapplock 'crm:lead-assignment'`): explicit owner → configurable assignment rules
   (`lead-nurture.md`) → round-robin among active STAFF users
   with role SALES_STAFF/SALES_MANAGER having skill `SALES_{PRODUCTLINE}` (fallback: active SALES_STAFF) choosing fewest open leads
   (NEW/CONTACTED/NURTURING/QUALIFIED), tie → least recently assigned (never assigned first) → lowest id → `DefaultOwnerUserId` → unassigned.
7. **Follow-up task** – `CALL` task, `SourceKey = lead-intake:{leadId}`, due +4h (HIGH) / +24h, assigned to the owner.
8. **Notification** to the owner (if `INotificationWriter` registered) · **audit** `lead.created` · **event** `lead.created`
   with `OriginApplicationId = SourceApplicationId`.

`lead.created` payload: `id, code, fullName, email, phone, productLine, requestType, sourceChannel, sourceWebsite, ownerUserId,
score, grade, priority, isDuplicate, duplicateOfLeadId, customerId, sourceApplicationId, marketingConsent`.

## Phone normalisation (`ContactNormalizer.NormalizePhone`)
Vietnamese numbers are stored as `0xxxxxxxxx` (landlines 11 digits). `+84`, `0084` and `84` prefixes are accepted with or without the domestic trunk zero after them: `+84 0912 345 678`, `+84 (0) 912 345 678`, `0084 0912345678`, `84 0912345678` → `0912345678`. Other country codes are kept as `+digits`. Migrations 0220 (crm.Customers/Contacts/Leads) and 0710 (discovery.Results) repaired values stored by the old rule (`00912345678`, or NULL).

Lead scoring keywords (needs, industry, decision-maker titles, budget words) match whole words of the diacritic-free text (`LeadScorer.HasWord`): `ai` does not match `lai`/`hai`, `kho` does not match `khong`.

## Lead status rules (`LeadStatusRules`)
| From | Allowed to |
|---|---|
| NEW | CONTACTED, NURTURING, QUALIFIED, UNQUALIFIED |
| CONTACTED | NURTURING, QUALIFIED, UNQUALIFIED |
| NURTURING | CONTACTED, QUALIFIED, UNQUALIFIED |
| QUALIFIED | NURTURING, UNQUALIFIED |
| UNQUALIFIED | CONTACTED, NURTURING |
| DUPLICATE | NEW (clears DuplicateOfLeadId), UNQUALIFIED |
| CONVERTED | – (terminal; only reachable through `convert`) |

UNQUALIFIED requires `reason` (stored in `UnqualifiedReason`, open lead tasks are cancelled). Invalid transition → `422 invalid_status_transition`.
`GET leads/{id}` returns `allowedNextStatuses`.

## Endpoints (`/api/v1`) and permissions
| Endpoint | Permission |
|---|---|
| `GET leads` (status, grade, qualification, ownerUserId, sourceWebsite, productLine, requestType, from, to, search) · `GET leads/{id}` · `GET leads/{id}/duplicates` | leads.view |
| `POST leads` (manual; channel MANUAL/REFERRAL/EVENT/OTHER; users without leads.assign own what they create) | leads.create |
| `PUT leads/{id}` (rowVersion; always rescored) · `POST leads/{id}/status` · `POST leads/{id}/rescore` | leads.update |
| `DELETE leads/{id}` (soft, cancels open tasks) | leads.delete |
| `POST leads/{id}/assign {ownerUserId}` (moves open tasks, `lead.assigned`, notification) | leads.assign |
| `POST leads/{id}/convert {customerId?,createOpportunity,opportunityName?,estimatedValue?,productId?}` → `{customerId,contactId,opportunityId,customerCreated}` | leads.convert |
| `POST leads/import` multipart `file` (+ optional `ownerUserId`, needs leads.assign) → `{totalRows,created,duplicates,errors[{row,message}]}` · `GET leads/import-template` | leads.import |
| `GET customers` (status, ownerUserId, industry, province, search) · `GET customers/{id}` (360) | customers.view |
| `POST customers` → 201, or **409** `{code:"duplicate_customer", existingCustomerId, matchedOn: taxCode|name|websiteDomain}` | customers.create |
| `PUT customers/{id}` · `DELETE customers/{id}` | customers.update / customers.delete |
| `GET contacts` (customerId, search) · `GET contacts/{id}` | customers.view |
| `POST/PUT/DELETE contacts` | customers.update |
| `GET opportunities` (stage, ownerUserId, customerId, productId) · `GET opportunities/pipeline` (ownerUserId, customerId, productId, search, itemsPerStage=50) · `GET opportunities/{id}` (stageHistory) | opportunities.view |
| `POST opportunities` · `PUT opportunities/{id}` · `POST opportunities/{id}/stage {stage,note?,winLossReason?}` · `DELETE` | opportunities.create / update / delete |
| `GET/POST activities`, `DELETE activities/{id}` | activities.manage |
| `GET tasks` (assignee=me|{id}, status, entityType, entityId, overdue) · `GET tasks/{id}` | tasks.view |
| `POST tasks` · `PUT tasks/{id}` · `POST tasks/{id}/complete` · `POST tasks/{id}/status` · `DELETE tasks/{id}` | tasks.manage |

### Data scope
Lists **and** get-by-id/mutations apply `DataScopeFilter` on the owner column (leads/customers/opportunities `OwnerUserId`,
contacts via their customer, tasks via `AssigneeUserId` or creator, activities via the parent record or author).
Records outside the scope return **404**.

### Customers
Duplicate rule at create/update: same tax code, OR same normalised name in the same province, OR same website domain.
360 detail: contacts, opportunities, contracts (from `sales.Contracts`), leads, last 30 activities, open pipeline / won / contract value.
Delete is refused with active contracts or open opportunities. Contacts: normalised phone/email, at most one primary per
customer (first contact becomes primary; setting a new primary demotes the previous one).

### Opportunities
`stage` changes only via `POST opportunities/{id}/stage`: probability is reset to the stage default (`OpportunityStages.Pipeline`),
history row written, WON/LOST require `winLossReason` and set `ClosedAt` (re-opening clears them). WON activates a PROSPECT customer.
- The opportunity row is update-locked before the stage is read, so concurrent identical requests close the deal once (the others get 422 `stage_unchanged`; one `opportunity.won`).
- Reopening a closed deal (WON/LOST → any other stage, including WON ↔ LOST) is a manager decision: permission `opportunities.reopen` (migration 0210: ADMIN, EXECUTIVE, SALES_MANAGER) and a `note` (the reason, kept in the stage history). A WON deal with a non-cancelled contract cannot be reopened (422 `opportunity_has_contract`).
- The probability of a WON/LOST deal is derived (100 / 0) and locked: `PUT` with another value → 422 `probability_locked`.
- Contract signing refuses a LOST opportunity (422 `opportunity_lost`, Sales module).
Events: `opportunity.created`, `opportunity.stage_changed`, `opportunity.won`, `opportunity.lost`.
Pipeline returns the 12 stages in order `[{stage, probability, count, totalValue, weightedValue, items[]}]`.

### Activities & tasks
Creating an activity checks access to the parent record and bumps `LastActivityAt` of the lead/opportunity. SYSTEM activities are
written by the module only and cannot be deleted. Task `isOverdue` = OPEN/IN_PROGRESS and `DueAt < now`.

## Import
`.xlsx` (first worksheet, ClosedXML) or `.csv` (UTF-8, `,`/`;`/tab auto-detected, RFC 4180 quoting). Header names are matched
case/diacritic-insensitively in Vietnamese or English (e.g. *Họ và tên / Full name*, *SĐT / Số điện thoại / Phone*, *MST / Tax code*,
*Sản phẩm / Product* – a product line code or product code). Max 5,000 data rows, 10 MB. Each row runs through the intake pipeline
in its own transaction with `SourceChannel=IMPORT` (RequestType from the *Loại yêu cầu* column, default IMPORT); per-row validation
and intake errors are returned with the file row number. The template contains headers and a guidance sheet only (no sample data).

## Events published
`lead.created`, `lead.status_changed`, `lead.assigned`, `lead.converted`, `customer.created`, `opportunity.created`,
`opportunity.stage_changed`, `opportunity.won`, `opportunity.lost` – all written in the same transaction as the change.

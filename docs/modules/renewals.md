# Renewal management (service terms, renewal cases)

Code: `Core/Sales/RenewalRules.cs`, `Infrastructure/Renewals/**`, `Infrastructure/Modules/RenewalsModule.cs`,
`Api/Controllers/Sales/RenewalsController.cs`, migration `0930_Renewals.sql`, tests `tests/XFlow.Crm.Tests/Sales/RenewalTests.cs`.
Frontend: `pages/renewals/RenewalsPage.tsx` (`/renewals`, menu Sales), `components/renewals/*`, tab "Service terms" on the contract page, i18n namespace `renewals`.

## Data
- `sales.ServiceTerms`: recurring services of a contract — `TermType` LICENSE_MAINTENANCE | HOSTING | SUPPORT | WARRANTY | OTHER, `StartDate`, `EndDate`,
  `RenewalPrice` (per billing period, before VAT), `VatPercent`, `BillingCycle` MONTHLY..TRIENNIAL (warranty: optional), `Status` ACTIVE | CANCELLED,
  `Source` CONTRACT (synced from the contract's maintenance / warranty end dates; one per contract and type) | MANUAL | RENEWAL (maintenance created when a warranty case is won).
  Backfilled by the migration from active contracts; the scanner keeps CONTRACT terms in sync with contract dates.
- `sales.RenewalCases`: one case per term and end date (idempotent, code `GH000001`), status `OPEN → CONTACTED → QUOTED → (AWAITING_PAYMENT →) WON | LOST`
  (QUOTED ↔ CONTACTED, LOST → OPEN to reopen; WON is terminal and only set by the system). Owner = active contract owner, else customer owner.
- `sales.RenewalCaseLogs`: CREATED, CONTACT (channel), RESPONSE (customer response), STATUS, QUOTATION, ACCEPTED, PAYMENT, WON, LOST, REOPENED, EXPIRED, OWNER.

## Flow
1. Scanner (`ScheduledScanner` → `IRenewalScanner`) reads `core.Settings` `renewals.reminders` (default `{"daysBefore":[90,60,30,7,0],"daysAfter":[7]}`;
   before: 1–12 unique values 0–365, after: 0–12 unique values 1–365). Terms ending within the largest before-day get a case; each reminder day emits
   `contract.maintenance_expiring` / `contract.warranty_expiring` / `contract.service_expiring` once. A warranty already followed by maintenance
   (contract maintenance end after the warranty end) opens no case. Past the end date without WON → `renewal.expired` once (owner notified).
2. Sales log contacts / responses, then **Create renewal quotation** (`QuotationService`, type RENEWAL, `periods × billing cycle`; price = term renewal price,
   else product maintenance rate). Warranty cases quote a 12-month maintenance package.
3. `quotation.accepted` of that quotation, or `contract.signed` of a RENEWAL contract created from it → case WON (or AWAITING_PAYMENT until paid, see below), term end date extended
   (`end + 1 day + months − 1 day`; for a warranty case a LICENSE_MAINTENANCE term is extended or created), outbox `renewal.succeeded`.
   `quotation.declined` is logged as a DECLINED response. LOST requires a reason. Cancelling a term closes its open case as LOST.

## Other services, payment tracking and when a renewal is extended (migration `1131_Renewal_Other_Payment.sql`)
- **Term type `OTHER`**: any other recurring service (subscription licence, SMS / e-invoice package, extra storage…). It needs a name and a billing cycle,
  is created manually (`POST service-terms`) and follows the same reminders, cases and quotations; the scanner emits `contract.service_expiring`.
- **Why `LICENSE_MAINTENANCE` stays one type**: the data it comes from has one date and one price — the contract's maintenance end date and the product's
  maintenance rate (`MAINTENANCE` quotation line), which covers both the right to updates of a perpetual licence and the maintenance service. A perpetual
  licence itself never expires, so splitting "licence" from "maintenance" would open two cases and two quotations for one invoice line. A subscription
  licence or any separately priced service is tracked as its own term (`OTHER`, `HOSTING`, `SUPPORT`).
- **Payment tracking** (spec step 7 "Theo dõi thanh toán"): the case keeps the renewal contract's payment progress — contract total, confirmed payments,
  installments paid / total, next due date — and a computed `paymentStatus` NONE | UNPAID | PARTIAL | OVERDUE | PAID, shown in the case drawer.
- **`extendOn`** (`core.Settings` `renewals.extension` = `{"extendOn":"PAYMENT"|"ACCEPTANCE"}`, default **PAYMENT**; snapshotted on each case as
  `sales.RenewalCases.ExtendOn`, cases that existed before the migration keep ACCEPTANCE):
  - ACCEPTANCE: `quotation.accepted` / `contract.signed` of the renewal → WON and the term is extended at once (previous behaviour).
  - PAYMENT: acceptance moves the case to **AWAITING_PAYMENT** (`AcceptedAt`, log ACCEPTED, audit `RENEWAL_CASE_ACCEPTED`, owner notified
    `RENEWAL_AWAITING_PAYMENT`); each `payment.confirmed` on the renewal contract (linked directly or through the accepted quotation) logs a PAYMENT entry;
    once the contract is **fully paid** (all non-cancelled installments PAID, or, without installments, confirmed payments ≥ contract total > 0) the case
    is WON and the term extended. AWAITING_PAYMENT counts as an active status (reminders, expiring list); manually it can only be set LOST.
  - `GET renewals/settings/extension` (`renewals.view`) / `PUT renewals/settings/extension {extendOn}` (`settings.manage`, audit `SETTINGS_UPDATED`);
    invalid value → 400. A separate endpoint from the reminder cycle so each settings row has its own ETag (`If-Match` with an out-of-date ETag → 409).
    Changing it affects cases opened afterwards only.
- UI: case drawer card "Thanh toán gia hạn", settings tab "Thời điểm gia hạn" (`components/renewals/RenewalPayment.tsx`, i18n `supportX.renewalPayment`).
- Tests: `tests/XFlow.Crm.Tests/Sales/RenewalPaymentTests.cs` (OTHER term → accept → AWAITING_PAYMENT → partial payment → full payment → WON;
  extendOn setting permissions / validation / snapshot), `components/renewals/RenewalPayment.test.tsx`.

## API (`/api/v1`)
| Endpoint | Permission |
|---|---|
| `GET renewals?status&caseType&ownerUserId&productLine&windowDays&activeOnly&search&page&pageSize` | `renewals.view` |
| `GET renewals/expiring?windowDays(1..730)&termType&ownerUserId&productLine&caseStatus(NONE\|status)&includeExpired` | `renewals.view` |
| `GET renewals/{id}` (with `logs`) | `renewals.view` |
| `POST renewals/{id}/interactions {kind: CONTACT\|RESPONSE, channel?, response?, note?, occurredAt?, nextFollowUpDate?}` | `renewals.manage` |
| `POST renewals/{id}/status {status: OPEN\|CONTACTED\|LOST, reason?}` | `renewals.manage` |
| `PUT renewals/{id}/owner {ownerUserId}` | `renewals.manage` (not for OWN data scope) |
| `POST renewals/{id}/quotation {periods 1..10, validUntil?, note?}` | `renewals.manage` + `quotations.create` |
| `GET renewals/settings` / `PUT renewals/settings {daysBefore[], daysAfter[]}` · `GET/PUT renewals/settings/extension {extendOn}` | `renewals.view` / `settings.manage` |
| `GET service-terms?contractId` · `GET service-terms/{id}` | `contracts.view` |
| `POST service-terms` · `PUT service-terms/{id}` (rowVersion) · `POST service-terms/{id}/cancel {reason}` | `renewals.terms.manage` |
| `POST service-terms/{id}/renewal-case` | `renewals.manage` |

Data scope: OWN/TEAM users see cases and terms of contracts or customers they own (or cases they own). Errors: `renewal_quotation_exists`,
`renewal_case_closed`, `renewal_price_missing`, `maintenance_rate_missing`, `service_term_cancelled`, `contract_not_active`, `invalid_status_transition`.
Roles: ADMIN, SALES_MANAGER, SALES_STAFF all renewal permissions; ACCOUNTANT view + terms; EXECUTIVE view. All changes are audited
(`SERVICE_TERM`, `RENEWAL_CASE`, `SETTINGS_UPDATED`). Out of scope here: renewal report, customer health score.

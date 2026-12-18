# Renewal management (service terms, renewal cases)

Code: `Core/Sales/RenewalRules.cs`, `Infrastructure/Renewals/**`, `Infrastructure/Modules/RenewalsModule.cs`,
`Api/Controllers/Sales/RenewalsController.cs`, migration `0930_Renewals.sql`, tests `tests/XFlow.Crm.Tests/Sales/RenewalTests.cs`.
Frontend: `pages/renewals/RenewalsPage.tsx` (`/renewals`, menu Sales), `components/renewals/*`, tab "Service terms" on the contract page, i18n namespace `renewals`.

## Data
- `sales.ServiceTerms`: recurring services of a contract — `TermType` LICENSE_MAINTENANCE | HOSTING | SUPPORT | WARRANTY, `StartDate`, `EndDate`,
  `RenewalPrice` (per billing period, before VAT), `VatPercent`, `BillingCycle` MONTHLY..TRIENNIAL (warranty: optional), `Status` ACTIVE | CANCELLED,
  `Source` CONTRACT (synced from the contract's maintenance / warranty end dates; one per contract and type) | MANUAL | RENEWAL (maintenance created when a warranty case is won).
  Backfilled by the migration from active contracts; the scanner keeps CONTRACT terms in sync with contract dates.
- `sales.RenewalCases`: one case per term and end date (idempotent, code `GH000001`), status `OPEN → CONTACTED → QUOTED → WON | LOST`
  (QUOTED ↔ CONTACTED, LOST → OPEN to reopen; WON is terminal and only set by the system). Owner = active contract owner, else customer owner.
- `sales.RenewalCaseLogs`: CREATED, CONTACT (channel), RESPONSE (customer response), STATUS, QUOTATION, WON, LOST, REOPENED, EXPIRED, OWNER.

## Flow
1. Scanner (`ScheduledScanner` → `IRenewalScanner`) reads `core.Settings` `renewals.reminders` (default `{"daysBefore":[90,60,30,7,0],"daysAfter":[7]}`;
   before: 1–12 unique values 0–365, after: 0–12 unique values 1–365). Terms ending within the largest before-day get a case; each reminder day emits
   `contract.maintenance_expiring` / `contract.warranty_expiring` / `contract.service_expiring` once. A warranty already followed by maintenance
   (contract maintenance end after the warranty end) opens no case. Past the end date without WON → `renewal.expired` once (owner notified).
2. Sales log contacts / responses, then **Create renewal quotation** (`QuotationService`, type RENEWAL, `periods × billing cycle`; price = term renewal price,
   else product maintenance rate). Warranty cases quote a 12-month maintenance package.
3. `quotation.accepted` of that quotation, or `contract.signed` of a RENEWAL contract created from it → case WON, term end date extended
   (`end + 1 day + months − 1 day`; for a warranty case a LICENSE_MAINTENANCE term is extended or created), outbox `renewal.succeeded`.
   `quotation.declined` is logged as a DECLINED response. LOST requires a reason. Cancelling a term closes its open case as LOST.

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
| `GET renewals/settings` / `PUT renewals/settings {daysBefore[], daysAfter[]}` | `renewals.view` / `settings.manage` |
| `GET service-terms?contractId` · `GET service-terms/{id}` | `contracts.view` |
| `POST service-terms` · `PUT service-terms/{id}` (rowVersion) · `POST service-terms/{id}/cancel {reason}` | `renewals.terms.manage` |
| `POST service-terms/{id}/renewal-case` | `renewals.manage` |

Data scope: OWN/TEAM users see cases and terms of contracts or customers they own (or cases they own). Errors: `renewal_quotation_exists`,
`renewal_case_closed`, `renewal_price_missing`, `maintenance_rate_missing`, `service_term_cancelled`, `contract_not_active`, `invalid_status_transition`.
Roles: ADMIN, SALES_MANAGER, SALES_STAFF all renewal permissions; ACCOUNTANT view + terms; EXECUTIVE view. All changes are audited
(`SERVICE_TERM`, `RENEWAL_CASE`, `SETTINGS_UPDATED`). Out of scope here: renewal report, customer health score.

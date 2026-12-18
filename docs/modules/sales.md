# Sales module (products, quotations, contracts, payments)

Owner: agent 3. Code: `Infrastructure/Sales/**`, `Infrastructure/Modules/SalesModule.cs`, `Api/Controllers/Sales/**`,
`Core/Sales/{SalesRules,SalesEvents,ESign}.cs` (pricing uses the shared `Core/Sales/QuotationCalculator`), migration `0300_Sales_Extensions.sql`,
tests `tests/XFlow.Crm.Tests/Sales/**`.

## Configuration
| Key | Default | Meaning |
|---|---|---|
| `Sales:QuotationAutoApproveBelow` | `0` | Quotations whose total is **below** this amount are approved on submit. `0` = always require approval. |
| `Payments:BankWebhookSecret` | empty | HMAC secret shared with the bank connector. Empty ⇒ webhook answers `503 bank_webhook_not_configured`. |
| `Sales:CompanyName`, `CompanyAddress`, `CompanyTaxCode`, `CompanyPhone`, `CompanyEmail` | empty | Seller block printed on quotation PDFs (falls back to "xFlow AI"). |
| `Workers:Enabled` | `true` | Enables the hourly quotation-expiry worker. |

## Product catalog
- `products` CRUD (`products.view` / `products.manage`), `features` is any JSON array/object, `licenseModel` defaults to `PERPETUAL`,
  `defaultMaintenanceRatePercent` (annual %) drives renewal quotations. Codes are upper-cased. Soft delete.
- Modules: `POST products/{id}/modules`, `PUT|DELETE product-modules/{id}`.
- Price lists: `price-lists` CRUD, `PUT price-lists/{id}/items` replaces all items (one price per product+module+itemType).
- `GET price-lists/lookup?productId=&moduleId=&itemType=&currency=VND&date=` → active price: list `IsActive`, `EffectiveFrom ≤ date ≤ EffectiveTo`,
  same currency, exact module match (no fallback from module to product), latest `EffectiveFrom` wins. 404 when none. No prices are seeded.

## Quotations
- Lines: `itemType` ∈ LICENSE, IMPLEMENTATION, CUSTOMIZATION, INTEGRATION, TRAINING, MAINTENANCE, UPGRADE, HOSTING, OTHER; optional `phase`, `productId`,
  `moduleId`. `vatPercent` is **required** per line (0 for VAT-exempt licences). When `unitPrice`/`unit` are omitted they come from the active price
  list (400 if there is none). Amounts are computed by `QuotationCalculator` (line discount → header discount → VAT per line, VND rounded to 1 đ).
- Workflow: `DRAFT → submit → PENDING_APPROVAL → approve|reject → APPROVED|REJECTED`, `APPROVED → send → SENT → accept|decline`,
  `APPROVED/SENT → EXPIRED` (worker, `ValidUntil < today` in UTC+7), any non-draft live version `→ SUPERSEDED` via `new-version`.
- Edit (`PUT`) only in DRAFT/REJECTED with `rowVersion` (409 on mismatch); editing a REJECTED quotation returns it to DRAFT. Customer cannot change.
- Separation of duties: approve/reject require `quotations.approve` **and** the approver must not be the creator or submitter (403 `forbidden`).
- `new-version` copies header + items into a new DRAFT with `VersionNo+1`, same `QuotationGroupId`; only the latest version can be revised.
  One deal = one active contract: when any version of the group already has a non-cancelled contract, `new-version` → 422 `quotation_already_contracted`
  (cancel the contract, or sell additional scope with an UPGRADE quotation). `from-quotation` checks the whole group the same way, under update locks.
- `send` publishes `quotation.sent` (payload: `quotation`, `customer`, `contact`, `recipientEmail`, `pdfUrl`) – the Automation module sends the email.
  If linked to an opportunity at an earlier stage, it moves to `QUOTE_SENT` (+ `crm.OpportunityStageHistory`, `opportunity.stage_changed`).
- `GET quotations/{id}/pdf?lang=vi|en` → `application/pdf`, QuestPDF (Community licence) with embedded DejaVu Sans (full Vietnamese coverage,
  system fonts disabled ⇒ identical output on Linux/Windows; QuestPDF throws on missing glyphs, so tests prove Vietnamese renders).

## Contracts
- `POST contracts/from-quotation` (APPROVED/ACCEPTED quotation only, one active contract per quotation): copies items/totals/customer/opportunity;
  `installments[{name,percent,dueDate?,condition?,isDeploymentTrigger}]` must sum to 100 and are split with `QuotationCalculator.SplitByPercent`
  (last installment absorbs rounding; any installment ≤ 0 after rounding → 422 `installment_amount_not_positive`, so a deployment-trigger installment is
  always a real amount). Warranty end = start + N months − 1 day; maintenance starts the day after warranty (or on start) for M months.
  RENEWAL quotations created from a contract produce `ContractType=RENEWAL` with `ParentContractId`.
- Workflow: `DRAFT → submit → PENDING_APPROVAL → approve (contracts.approve, approver ≠ creator/submitter) → PENDING_SIGNATURE → sign → SIGNED`;
  `POST contracts/{id}/status` handles `DRAFT` (back from approval), `IN_PROGRESS`, `COMPLETED`, `LIQUIDATED` (reason), `CANCELLED` (reason; refused when
  confirmed money exists; cancels open installments and rejects pending payments).
- `sign` (`contracts.sign`, body `{signedAt, signedByCustomer, signedByCompany}`): sets SignedAt, opportunity → WON (history + `opportunity.won`),
  customer → ACTIVE. Approval moves the opportunity to AWAITING_SIGNATURE when earlier. Signing a contract whose opportunity is LOST → 422
  `opportunity_lost` (reopen the opportunity first, `opportunities.reopen`).
- Events: `contract.created`, `contract.status_changed` (every transition), `contract.signed`.
- `PUT contracts/{id}` (DRAFT only, rowVersion) · `PUT contracts/{id}/payment-schedule` (until any non-rejected payment exists).
- `POST contracts/{id}/renewal-quotation {months, validUntil?}` → DRAFT RENEWAL quotation, one MAINTENANCE line per licence line:
  `licence net (after discounts) × product.defaultMaintenanceRatePercent × months/12`, VAT copied from the licence line. 422 when a rate is missing.
- e-signature: `Core.Sales.IESignProvider` (send document / get status). Default registration is `NotConfiguredESignProvider`
  (`GET contracts/esign/status` → `{configured:false}`, `POST contracts/{id}/esign` → 422 `esign_not_configured`). A real eContract provider registers
  its own `IESignProvider` before `AddSalesModule` (`TryAdd`).

## Payments & receivables
- `POST payments` (`payments.record`) → PENDING_CONFIRMATION, only on SIGNED/IN_PROGRESS/COMPLETED contracts; over-payment is rejected (422 `overpayment`)
  counting payments still awaiting confirmation. Without `paymentScheduleId` the amount is allocated to open installments in order.
- `POST payments/{id}/confirm` (`payments.confirm`, confirmer ≠ recorder ⇒ 403) in one transaction: locks installments, updates PaidAmount/Status
  (PARTIAL/PAID), publishes `payment.confirmed` (payload: `payment`, `contract`, `customer{email}`, `schedule`, `schedules`, plus flat `paymentCode`,
  `contractCode`, `customerName`, `amount` (formatted), `currency`, `installmentName` for the PAYMENT_CONFIRMED template), then checks deployment.
- `contract.deployment_ready` is published **once** (guard column `sales.Contracts.DeploymentReadyAt`) when the contract is SIGNED/IN_PROGRESS, has at
  least one `isDeploymentTrigger` installment and all of them are PAID. Checked after confirmations, signing and status changes.
- `POST payments/{id}/reject {reason}` → REJECTED + `payment.rejected`.
- `GET receivables?customerId=&contractId=&overdueOnly=` → rows of `sales.vReceivables` + `totals{receivable, paid, remaining, overdue, overdueCount}`.
  Since migration 0310 the view only contains contracts SIGNED / IN_PROGRESS / COMPLETED / LIQUIDATED (a draft or cancelled contract owes nothing), rows carry
  `contractStatus`, and `isOverdue` compares with the Vietnamese calendar day and only for payable contracts. The `payment.overdue` scheduler uses the same rule.
- Data scope: lists/gets filter by the document `OwnerUserId` (`DataScopeFilter`); payments/receivables use the contract owner. ACCOUNTANT/managers have ALL.
- Create/update of a quotation also checks the referenced records against the caller's scope, as the CRM screens do: the customer by its
  owner (outside the scope or unknown → 404 `not_found`, like `GET customers/{id}`), the opportunity by its owner and customer (400
  `errors.opportunityId`), the contact must belong to the customer. A renewal quotation is authorised through its contract (which is scoped);
  contracts are created from a scoped quotation and payments are recorded on a scoped contract.

## Bank webhook
`POST /api/integration/v1/payments/bank-webhook` (no JWT). Headers `X-Timestamp` (unix seconds, ±300 s) and
`X-Signature = hex(HMAC-SHA256(secret, "{ts}\nPOST\n/api/integration/v1/payments/bank-webhook\n{sha256hex(body)}"))` (`Core.Security.RequestSigning`).
Body `{transactionId, amount, currency?, transactionAt, description?, accountNumber?, referenceNo?}`.
- Idempotent on `transactionId` (`sales.BankTransactions` unique index): repeats return the first result with `duplicate:true`.
- Matching: contract codes `HD000123` (also `HD 000123`, `HD-000123`) or an official `ContractNumber` (≥ 4 chars) found in description/reference.
  Exactly one payable contract, same currency, amount ≤ outstanding and amount + payments still PENDING_CONFIRMATION ≤ outstanding ⇒ CONFIRMED payment (`Source=BANK_WEBHOOK`), `payment.recorded`,
  `payment.confirmed`, deployment check. Otherwise the transfer is stored as UNMATCHED with a reason and `payment.bank_unmatched` is published.
- Review: `GET payments/bank-transactions?status=`, `POST payments/bank-transactions/{id}/match {contractId, paymentScheduleId?}` (creates a
  PENDING_CONFIRMATION payment that a second person confirms), `POST payments/bank-transactions/{id}/ignore {reason}`.
- Visibility of bank transactions (finance data, one rule for list, match and ignore): users with the ALL data scope (accountants, sales
  managers) see every transaction; other users only transactions linked to a contract in their scope. Unmatched/ignored transfers have no
  contract, so only ALL-scope users see and resolve them (others get 404).
- Response `{status: MATCHED|UNMATCHED, bankTransactionId, paymentId, paymentCode, contractId, reason, duplicate}`; 401 invalid signature; 503 not configured.
- Concurrency: READ COMMITTED (duplicates stopped by the unique index), contract row locked before its schedules (same order as record/confirm/match),
  up to 3 attempts when SQL Server picks the request as deadlock victim (1205).

## Refunds (migration 0320, `Infrastructure/Sales/PaymentRefundService.cs`)
- `POST payments/{id}/refunds` (`payments.record`) records a refund request `PENDING_APPROVAL` on a CONFIRMED payment of a contract in the caller's scope.
  Validation 400 (amount > 0 whole VND, reason ≤ 1000, method BANK_TRANSFER/CASH/OFFSET, `refundedAt` not in the future and not before the payment date,
  reference ≤ 100); 422 `payment_not_refundable` (payment not CONFIRMED), 422 `refund_exceeds_payment` (pending + confirmed refunds would exceed the payment).
- `POST payments/refunds/{refundId}/approve {note?}` (`payments.confirm`, approver ≠ requester ⇒ 403 `separation_of_duties`) in one transaction, lock order
  contract → payment → refund → installments → allocations (same order as record/confirm): `RefundAllocator.Reverse` takes the amount back from the
  payment's installment allocations, **latest installment first** (`sales.PaymentAllocations`, written by every confirmation since 0320 and back-filled from
  the PAYMENT_CONFIRMED audit; legacy payments without allocation rows fall back to their latest paid installments), lowers installment `PaidAmount`/status,
  adds to `Payments.RefundedAmount` and sets the payment `REFUNDED` once fully refunded. Audit `PAYMENT_REFUND_APPROVED` + `PAYMENT_REFUNDED`; event
  `payment.refunded` (flat `paymentId, refundId, contractId, amount, fullyRefunded, paymentCode, contractCode, customerName, currency` + `refund`, `payment`,
  `contract`, `customer` objects for templates).
- `POST payments/refunds/{refundId}/reject {note}` (`payments.confirm`, note required) → `REJECTED`, `payment.refund_rejected`. Only PENDING_APPROVAL refunds
  can be decided (422 `invalid_status_transition`).
- Deployment condition: when a refund leaves a deployment-trigger installment unpaid on a contract that was already deployment-ready, the contract gets
  `DeploymentConditionLostAt` (once), audit `CONTRACT_DEPLOYMENT_CONDITION_LOST`, event `contract.deployment_condition_lost`, notification
  `CONTRACT_DEPLOYMENT_CONDITION_LOST` to the owner; Delivery notifies the project managers. The contract reads as not deployment-ready until the condition
  is met again; then `contract.deployment_condition_restored` clears the flag. `DeploymentReadyAt` is kept, so no second `contract.deployment_ready` and no
  second project (the restore handler calls the idempotent project creation, then notifies the PMs).
- Reporting: collected revenue = Σ(`Amount − RefundedAmount`) of CONFIRMED/REFUNDED payments; `sales.vReceivables` (recreated with every former column)
  adds `RefundedAmount`, `PaidAmount` is already net.

## Additional events (`Core/Sales/SalesEvents.cs`)
`quotation.accepted`, `quotation.declined`, `quotation.version_created`, `payment.rejected`, `payment.bank_unmatched` (not yet in `EventTypes.Triggerable`).

## Migration 0320
`sales.PaymentAllocations` (payment ↔ installment amounts, `RefundedAmount`), `sales.Payments.RefundedAmount` + status `REFUNDED`, `sales.Contracts.DeploymentConditionLostAt`,
table `sales.PaymentRefunds`, view `sales.vReceivables` + `RefundedAmount`.

## Migration 0300
`sales.Contracts` + `MaintenanceMonths`, `SubmittedAt`, `SubmittedBy`, `DeploymentReadyAt`; `sales.Quotations.SourceContractId`; table `sales.BankTransactions`.

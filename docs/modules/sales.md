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
| `Sales:QuotationLinkSecret` | empty | Key for signing public quotation links. Empty ⇒ derived from `Security:DataEncryptionKey` (≥ 16 chars, required). Changing it invalidates every link already sent. |
| `ESign:CallbackSecret` | empty | HMAC secret of the e-signature status callback. Empty ⇒ callback answers `503 esign_callback_not_configured` and status is only refreshed manually. |
| `Messaging:PublicBaseUrl` (or email provider setting `publicBaseUrl`) | empty | Public base URL used in quotation links and the e-sign callback URL. Empty ⇒ e-mailing / creating links → 422 `public_base_url_missing`. |

## Product catalog
- `products` CRUD (`products.view` / `products.manage`), `features` is any JSON array/object, `licenseModel` defaults to `PERPETUAL`,
  `defaultMaintenanceRatePercent` (annual %) drives renewal quotations. Codes are upper-cased. Soft delete.
- Modules: `POST products/{id}/modules`, `PUT|DELETE product-modules/{id}`.
- Price lists: `price-lists` CRUD, `PUT price-lists/{id}/items` replaces all items (one price per product+module+itemType).
- `GET price-lists/lookup?productId=&moduleId=&itemType=&currency=VND&date=` → active price: list `IsActive`, `EffectiveFrom ≤ date ≤ EffectiveTo`,
  same currency, exact module match (no fallback from module to product), latest `EffectiveFrom` wins. 404 when none. No prices are seeded.

## Product packages / editions (migration `1030_Campaign_Nodes_Packages.sql`, `Infrastructure/Sales/ProductPackageService.cs`)
A package (e.g. HrOnline Basic / Standard / Enterprise) is a set of modules of one product + a user tier (`minUsers`..`maxUsers`, either open)
+ a list price + an optional maintenance % (else the product's `defaultMaintenanceRatePercent`).
- Versioned: `crm.ProductPackages` holds code / name / edition / active flag and `CurrentVersionNo`; the content lives in immutable
  `crm.ProductPackageVersions` + `crm.ProductPackageVersionModules` (update/delete blocked by triggers, THROW 51080/51081). Changing modules,
  tier, price, currency or maintenance % creates version N+1 (audit `PRODUCT_PACKAGE_VERSION_CREATED`); renaming keeps the version.
- API (`/api/v1/product-packages`): `GET` (productId, isActive, search) · `GET {id}` (with versions) · `GET {id}/versions/{no}` — `products.view`;
  `POST` · `PUT {id}` (rowVersion) · `POST {id}/active {isActive, rowVersion}` · `DELETE {id}` — `products.manage`.
  Validation: code `[A-Za-z0-9][A-Za-z0-9_.-]*` unique, name, edition, users 1..1 000 000 with max ≥ min, price ≥ 0 (2 decimals), ISO currency,
  maintenance 0..100, 1..200 active modules of the same product. `422 package_product_inactive` (activate a package of an inactive product),
  `422 package_in_use` (delete a package used by a quotation or contract — deactivate it instead). Audit `PRODUCT_PACKAGE_*` on `PRODUCT_PACKAGE`.
- Quotation line: `items[].packageId` with `itemType` LICENSE (unit price = list price) or MAINTENANCE (list price × maintenance %); the product
  is the package's product, no module, same currency as the quotation; `unitPrice` / `unit` / `description` default from the package. The line
  stores `PackageVersionId`, so later versions do not change it (`SalesItemDto.packageId/packageCode/packageName/packageVersionNo`).
- Contract: `from-quotation` copies `PackageVersionId` and expands every package LICENSE line into one zero-priced line per module of that version
  (`ParentItemId` = the package line, same quantity / unit / VAT). The package line keeps the price, contract totals are unchanged, and the
  installed base (`cs.CustomerProducts`) gets the product row plus one row per module. Product revenue reports ignore the child lines.
- UI: Products → product detail → "Gói sản phẩm / phiên bản" (`components/products/ProductPackagesCard.tsx`: list, create / edit with module
  checklist and new-version hint, version history, activate / stop selling, delete); package picker on quotation lines; package tag on quotation and
  contract lines (module lines shown as "thuộc gói …").
- Tests: `Automation/CampaignNodeUnitTests.cs` (`ProductPackageRulesTests`), `Sales/ProductPackageTests.cs` (CRUD, versioning, immutability,
  403 for SALES_STAFF, validation, inactive product, in-use delete, quotation pricing, contract expansion + installed base).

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
- e-signature: see "Sales documents" below (`ContractESignService`).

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

## Sales documents (migration 0980, `Infrastructure/Sales/{QuotationShare,ContractESign,ContractAppendix,PaymentProof,BankStatement}Service.cs`)
Controllers: `Api/Controllers/Sales/SalesDocumentsControllers.cs`. Core helpers (token, statement parser, match scorer): `Core/Sales/SalesDocuments.cs`.
UI: `frontend/src/components/salesDocs/**`, `pages/payments/BankTransactionsPage.tsx` (i18n namespace `salesDocs`).

### Quotation e-mail and view tracking
- `GET quotations/email-templates` (`quotations.send`): active EMAIL/TRANSACTIONAL templates whose code starts with `QUOTATION` (seeded `QUOTATION_SEND`
  vi + en, editable in Messaging › Templates; placeholders `contactName customerName companyName quotationCode quotationTitle totalAmount validUntil
  message viewUrl linkExpiresAt senderName`).
- `POST quotations/{id}/email` `{contactIds[1..20], templateCode, language vi|en, subject?, message?, attachPdf=true, linkValidDays=30 (1–180)}`:
  only APPROVED/SENT/ACCEPTED, not past `ValidUntil` (422 `quotation_not_shareable` / `quotation_expired`); contacts must belong to the quotation's
  customer and have an email (400). One message per contact through `IMessageDispatcher` (template render, consent/suppression rules, delivery log,
  `SendOptions.Attachments` = the PDF rendered once); each contact gets its own signed link (revoked automatically when the message is not SENT).
  Rows in `sales.QuotationEmails`; audit `QUOTATION_EMAILED`. When at least one email is SENT and the quotation is APPROVED it goes through the normal
  `send` (→ SENT, opportunity QUOTE_SENT, `quotation.sent`).
- `POST quotations/{id}/links {validDays, language, contactId?}` → `{id, url, expiresAt}` (manual link to paste elsewhere); `POST quotations/{id}/links/{linkId}/revoke`.
- Public, anonymous: `GET /api/public/quotations/view?t=` (server-rendered HTML in the link's language: items, totals, payment terms, notes,
  PDF button; notice when the quotation is no longer current) and `GET /api/public/quotations/pdf?t=`. Token =
  `b64url("{linkId}.{expUnix}.{nonce}").b64url(HMAC-SHA256)`; the signature, the expiry in the token and in the row, the nonce hash and revocation
  are all checked (400 invalid, 410 expired/revoked). Each open inserts `sales.QuotationViews` (time, `IpHash` = HMAC of the IP – the address is never
  stored –, user agent, kind VIEW|PDF). The first VIEW of a quotation (serialised by an update lock) publishes **`quotation.viewed`** and notifies
  the owner (`QUOTATION_VIEWED`).
- `GET quotations/{id}/tracking` (data scope) → `viewCount, pdfDownloadCount, firstViewedAt, lastViewedAt, links[], emails[], recentViews[]`.
  UI: "Gửi email" button and tracking card on the quotation page.

### Contract e-signature (`IESignProvider`)
- No provider is bundled: the default `NotConfiguredESignProvider` makes `GET contracts/esign/status` return `configured:false` plus the list of
  required settings, and every action answers 422 `esign_not_configured`. Nothing is simulated. To go live, implement `IESignProvider` for the chosen
  vendor (VNPT eContract / Viettel CA (vContract) / FPT.eSign / MISA AMIS WeSign…) and register it before `AddSalesModule`. **Credentials to obtain from
  the vendor**: API base URL, client id + client secret (or API key), account / organisation code, the company signing certificate (HSM / remote
  signing account or USB token serial) for the COMPANY signature, and a webhook registration pointing to `{PublicBaseUrl}/api/integration/v1/esign/callback`
  with `ESign:CallbackSecret` (or the vendor's own signature scheme, adapted in the provider).
- `POST contracts/{id}/esign` (`contracts.sign`) `{fileId, signers[{fullName,email,phone?,role CUSTOMER|COMPANY}]}`: contract PENDING_SIGNATURE; the file
  must be a PDF attached to this contract whose scan is CLEAN/SKIPPED (422 `file_not_clean`); 1–10 signers with at least one of each role; one open
  request at a time (422 `esign_request_open`); provider exceptions → 422 `esign_provider_error`. Row in `sales.ContractESignRequests`, audit
  `CONTRACT_ESIGN_REQUESTED`.
- Status updates: `POST contracts/{id}/esign/{requestId}/refresh` or the HMAC callback `POST /api/integration/v1/esign/callback {documentId}`
  (`X-Timestamp`/`X-Signature` as the bank webhook). The status is **always re-read from the provider** (callback body is not trusted). SIGNED → the
  contract is signed through `ContractService.SignAsync` (same rules/events as manual signing, signer names from the request); DECLINED/EXPIRED/
  CANCELLED/FAILED → event **`contract.esign_failed`** + notification to the owner and requester. Manual "Xác nhận ký" remains available.

### Contract appendices
- `GET|POST contracts/{id}/appendices`, `GET|PUT contract-appendices/{id}` (rowVersion), `POST contract-appendices/{id}/submit|cancel`
  (`contracts.update`), `approve|reject` (`contracts.approve`, approver ≠ creator/submitter → 403 `separation_of_duties`; reject/cancel need a note).
- Fields: number (unique per contract, 409), title, effective date, reason, items `{itemDescription, oldValue?, newValue, amountDelta}` (1–50),
  `ValueDelta` = Σ amountDelta. Only on SIGNED/IN_PROGRESS/COMPLETED contracts (422 `contract_not_active`); editable in DRAFT/REJECTED
  (422 `appendix_not_editable`, editing returns to DRAFT). Approval publishes **`contract.appendix_approved`** and notifies the creator.
  An appendix is the legal record only: contract totals and the payment schedule are not changed. Files: entity `CONTRACT_APPENDIX` (staff only).

### Payment proofs (customer transfer receipts)
- Portal: `POST /api/v1/portal/payment-proofs` (multipart `paymentScheduleId, amount, paidAt?, referenceNo?, note?, files[1..5]`, `portal.access`):
  only the customer's own open installment (another customer's → 404; 422 `installment_not_open` / `overpayment`); files go through `FileService`
  (entity `PAYMENT_PROOF`, virus-scanned, infected files refused; any failure removes the proof). Publishes **`contract.payment_proof_submitted`**
  and notifies the contract owner. `GET /api/v1/portal/payment-proofs` = own proofs.
- Staff: `GET payment-proofs?contractId&status&paymentId` (`payments.view`, contract data scope), `POST payment-proofs/{id}/record`
  `{amount?, method?, paymentScheduleId?, note?}` (`payments.record`) records a **PENDING_CONFIRMATION** payment through `PaymentService` (a different
  person confirms – unchanged separation of duties); `POST payment-proofs/{id}/reject {note}` (reason shown to the customer).
- Staff can also attach receipts / payment orders directly to a payment (FilesPanel entity `PAYMENT` on the payment page).

### Bank statements and matching
- `POST payments/bank-statements/preview` (multipart `file`, .csv/.xlsx ≤ 10 MB, ≤ 5,000 rows) → headers, 10 sample rows, suggested mapping
  (vi/en header aliases), date formats. `POST payments/bank-statements/import` (multipart `file`, `mapping` JSON
  `{transactionAt, amount | credit[, debit], description?, referenceNo?, transactionId?, accountNumber?, dateFormat?, currency?}` – 0-based column
  indexes, `accountNumber?`). Credits only (debits counted as skipped); dates are Vietnam local time; amounts in vi/intl formats. Rows become
  `sales.BankTransactions` (Source `IMPORT`, UNMATCHED, `ImportId`); the external id is `IMP-{transactionId}` or a hash of
  date|amount|description|reference|account, so re-importing a statement only reports duplicates. History in `sales.BankStatementImports`
  (`GET payments/bank-statements`), audit `BANK_STATEMENT_IMPORTED`. All four endpoints need `payments.record`.
- Imported lines **never confirm money** (an uploaded file is not a verified source): `GET payments/bank-transactions/{id}/suggestions` ranks open
  installments in scope with the same currency (remaining amount 40, installment amount 25, contract code/number in text 40, tax code 25, customer
  name 15, due date ±15 days 10); `POST payments/bank-transactions/{id}/match` creates a PENDING_CONFIRMATION payment with Source `BANK_IMPORT`
  (webhook lines keep `BANK_WEBHOOK`), confirmed by another person. `GET payments/bank-transactions?source=IMPORT|WEBHOOK`.
- UI: Payments › "Giao dịch ngân hàng" tab (`/payments/bank-transactions`): filters, import wizard with column mapping, match dialog with suggestions, ignore.

### Events added to `EventTypes.Triggerable` / AutomationCatalog
`quotation.viewed` (QUOTATION), `contract.appendix_approved`, `contract.esign_failed`, `contract.payment_proof_submitted` (CONTRACT).

## Migration 0980 (`0980_Sales_Documents.sql`)
Tables `sales.QuotationShareLinks`, `sales.QuotationViews`, `sales.QuotationEmails`, `sales.ContractESignRequests`, `sales.ContractAppendices`,
`sales.ContractAppendixItems`, `sales.PaymentProofs`, `sales.BankStatementImports`; `sales.BankTransactions.Source` (WEBHOOK|IMPORT) + `ImportId`;
payment source `BANK_IMPORT`; seed templates `QUOTATION_SEND` (vi, en).

## Additional events (`Core/Sales/SalesEvents.cs`)
`quotation.accepted`, `quotation.declined`, `quotation.version_created`, `payment.rejected`, `payment.bank_unmatched` (not yet in `EventTypes.Triggerable`).

## Migration 0320
`sales.PaymentAllocations` (payment ↔ installment amounts, `RefundedAmount`), `sales.Payments.RefundedAmount` + status `REFUNDED`, `sales.Contracts.DeploymentConditionLostAt`,
table `sales.PaymentRefunds`, view `sales.vReceivables` + `RefundedAmount`.

## Migration 0300
`sales.Contracts` + `MaintenanceMonths`, `SubmittedAt`, `SubmittedBy`, `DeploymentReadyAt`; `sales.Quotations.SourceContractId`; table `sales.BankTransactions`.

## Contract acceptance (migration `1143_Contract_Acceptance.sql`, `Infrastructure/Sales/ContractAcceptanceService.cs`)
- `sales.Contracts` gains `AcceptedAt`, `AcceptedDate` (Vietnam calendar day), `AcceptanceSource` (`PORTAL` | `MANUAL`), `AcceptedByName`, `AcceptedByUserId`,
  `AcceptedByContactId`, `AcceptanceApprovalId`, `AcceptanceProjectId`, `AcceptanceFileId`, `AcceptanceFileVersionNo`, `AcceptanceNote`, `AcceptanceRecordedBy`.
  Existing approved `ACCEPTANCE` approvals of deployment projects are back-filled.
- **Portal**: when the customer approves the project's `ACCEPTANCE` request, the acceptance is written onto the contract in the same transaction (see delivery.md §9.4).
- **Manual** (minutes signed outside the system): `POST /api/v1/contracts/{id}/acceptance` `{ acceptedDate, acceptedByName?, contactId?, fileId, note? }`,
  permission `contracts.acceptance` (ADMIN, SALES_MANAGER, PROJECT_MANAGER) + contract data scope. Rules: contract `SIGNED|IN_PROGRESS|COMPLETED`
  (422 `contract_not_acceptable`), not accepted yet (422 `contract_already_accepted`), date required, not in the future and not before signing; signer name or a
  contact of the contract's customer; the minutes file is required and must be a file of the contract or of its deployment project (not infected → 422 `file_infected`).
- `GET /api/v1/contracts/{id}/acceptance` (`contracts.view`; owner scope or access to the deployment project) → acceptance + `canRecord` + `deploymentProjectId`.
- Both paths: audit `CONTRACT_ACCEPTED`, event `contract.accepted` (`SalesEvents.ContractAccepted`, in `EventTypes.Triggerable`, payload = contract payload +
  `source`, `approvalId`, `projectId`, `fileId`, `acceptedDate`), notification `CONTRACT_ACCEPTED` to the contract owner.
- UI: card "Nghiệm thu hợp đồng" on the contract page (`components/deliveryX/ContractAcceptanceCard.tsx`): status, signer, file + version, link to the approval;
  "Ghi nhận nghiệm thu" dialog uploads the minutes to the contract (or to the project when the user cannot update the contract).

## Customer addresses (migration `1144_Customer_Addresses.sql`, `Infrastructure/Crm/CustomerAddressService.cs`)
- `crm.CustomerAddresses`: `AddressType` `HEADQUARTERS|BILLING|SHIPPING|BRANCH|OTHER`, label, line 1/2, ward, district, province, country, postal code,
  recipient, phone, `IsDefault` (unique filtered index: one default per customer and type), soft delete. Existing `crm.Customers.Address` → default HEADQUARTERS row;
  new customers get one from their address.
- API `GET|POST /api/v1/customers/{customerId}/addresses`, `PUT|DELETE .../{id}` (`customers.view` / `customers.update` + customer data scope; max 50 → 422
  `too_many_addresses`). The first address of a type becomes default; setting a default clears the previous one; the default head office is mirrored into
  `crm.Customers.Address/Province`. Audited (`customer.address_created|updated|deleted`, entity CUSTOMER).
- Quotation and contract PDFs print the **default BILLING address** (fallback: `crm.Customers.Address`) via `SalesCrmSync.LoadCustomerAsync`.
- UI: tab "Địa chỉ" on the customer page (`components/deliveryX/CustomerAddressesPanel.tsx`).

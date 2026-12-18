# API contract (shared by backend modules and the frontend)

Base: `/api/v1` (JWT bearer). JSON camelCase. Lists: `?page=1&pageSize=20&search=&sortBy=&sortDesc=true` → `{ items, total, page, pageSize }`.
Errors: RFC7807 `{ status, title, code, errors? }`. Editable aggregates return `rowVersion` (base64) and accept it on PUT (409 on mismatch).

## Identity & System (agent 1)
- `POST auth/login {email,password,totpCode?}` → `{accessToken,expiresAt,refreshToken,user}` or `{requiresTwoFactor:true}`; user = `{id,email,fullName,userType,customerId,roles[],permissions[],dataScope,preferredLanguage}`
- `POST auth/refresh {refreshToken}` · `POST auth/logout {refreshToken}` · `GET auth/me` · `POST auth/change-password {currentPassword,newPassword}` · `PUT auth/me/language {language}`
- `POST auth/2fa/setup` → `{secret,otpauthUri}` · `POST auth/2fa/enable {code}` · `POST auth/2fa/disable {code}`
  — change-password, 2fa/enable and 2fa/disable count a wrong password/code toward the account lockout (same counter as login, 5 attempts → 15 min);
  the attempt that triggers the lockout also revokes every session of the account; while locked they return 422 `account_locked`; they share the per-IP login rate limit (429)
- `users` GET list(search, roleCode, departmentId, isActive) / GET {id} / POST / PUT {id} / `PUT users/{id}/roles {roleCodes}` / `PUT users/{id}/active {isActive}` / `POST users/{id}/reset-password {newPassword}` / `POST users/{id}/reset-2fa` / DELETE {id}
  — every action on another user (PUT, roles, active, reset-password, reset-2fa, skills, DELETE) requires the target's permissions to be a subset of the caller's, else 403 `target_has_more_permissions`
- `roles` GET / GET {id} (with permissionCodes) / POST / PUT {id} / `PUT roles/{id}/permissions {permissionCodes}` · `permissions` GET
- `departments` GET / POST / PUT {id} / DELETE {id}
- `settings/holidays` GET(year?) / GET {id} — any signed-in user · POST `{date: "yyyy-MM-dd", name}` → 201 / PUT {id} `{date, name, rowVersion}` → 200 / DELETE {id} → **200** (body = the deleted holiday) — `settings.manage`. Item `{id, date, name, createdAt, updatedAt, rowVersion}`; POST/PUT/DELETE responses also carry `ticketsRecalculated` (int: open tickets whose SLA deadlines were moved by this change) and `slaRecalculationDeferred` (bool: too many tickets or an earlier change still applying → moved shortly by the outbox worker, `ticketsRecalculated` is then 0). Duplicate date 409, missing/invalid date or name 400. Public holidays are skipped by the SLA business-hours clock and by the project working-day calendar (start dates, plan generation, Gantt critical path) from the next computation on. A change of date (create, date edit, delete; not a rename) also moves the **not-yet-reached** response/resolution deadlines of open business-hours tickets (not RESOLVED/WAITING_CONFIRMATION/CLOSED/WAITING_CUSTOMER) that fall on or after the changed day, keeping the SLA time left now (time already spent and pauses are untouched; passed deadlines, 24/7 policies and project dates are not changed). Each changed deadline gets a ticket history row; audit `SLA_RECALCULATED` (entity `HOLIDAY_CHANGE`). Nothing is seeded: enter each year's list (Tết and Giỗ Tổ move with the lunar calendar)
- `users/{id}/skills` GET / PUT `[{skillCode,level,yearsOfExperience,note}]` · `skills/search?skillCode=&minLevel=` → users with skill + open task count
- `notifications` GET(unreadOnly) · `notifications/unread-count` · `POST notifications/{id}/read` · `POST notifications/read-all`
- `audit-logs` GET(entityType, entityId, userId, action, from, to)
- `files` POST multipart(entityType, entityId, category, file, previousFileId?) · GET(entityType, entityId) · `GET files/{id}/download` · DELETE {id}
  — access follows the record: CONTACT by the customer owner's data scope, PROJECT by project access (ALL scope, PM or member), TICKET by tickets.view

## CRM (agent 2)
- `leads` GET(status, grade, qualification (QUALIFIED|UNQUALIFIED), ownerUserId, sourceWebsite, productLine, requestType, from, to, search) / GET {id} (incl. scoreReasons[]) / POST / PUT {id} / DELETE {id}
- `POST leads/{id}/assign {ownerUserId}` · `POST leads/{id}/status {status,reason?}` · `POST leads/{id}/rescore` · `GET leads/{id}/duplicates`
- `POST leads/{id}/convert {customerId?,createOpportunity,opportunityName?,estimatedValue?,productId?}` → `{customerId,contactId,opportunityId}`
- `POST leads/import` multipart(file .xlsx/.csv) → `{created,duplicates,errors:[{row,message}]}` · `GET leads/import-template`
- `customers` GET(status, ownerUserId, industry, province, search) / GET {id} (360: contacts, opportunities, contracts, recent activities) / POST / PUT {id} / DELETE {id}
- `contacts` GET(customerId, search) / POST / PUT {id} / DELETE {id}
- `opportunities` GET(stage, ownerUserId, customerId, productId) / `GET opportunities/pipeline` → `[{stage,count,totalValue,weightedValue,items[]}]` / GET {id} (incl. stageHistory) / POST / PUT {id} / DELETE {id}
  - PUT on a WON/LOST opportunity cannot change `probability` (fixed 100 / 0): 422 `probability_locked` (sending the current value is fine)
- `POST opportunities/{id}/stage {stage,note?,winLossReason?}` — `winLossReason` required for WON/LOST (400); same stage 422 `stage_unchanged` (also what the losers of concurrent identical requests get: the deal closes once, one `opportunity.won`); probability is reset to the stage default. Reopening a closed deal (WON/LOST → any other stage, incl. WON↔LOST) needs permission `opportunities.reopen` (ADMIN, EXECUTIVE, SALES_MANAGER; else 403) and `note` as the reason (400); a WON deal with a non-cancelled contract cannot be reopened: 422 `opportunity_has_contract`
- `activities` GET(entityType, entityId, customerId, from, to (UTC, ≤ 120 days), mine, status, activityType) / GET {id} / POST / PUT {id} (rowVersion) / DELETE {id} · `POST activities/{id}/complete|cancel {outcome?, rowVersion?}` (PLANNED only, else 422 `activity_not_planned`) — body adds `status` (PLANNED|DONE, default DONE), `location`, `reminderMinutes` (PLANNED only)
- `tasks` GET(assignee=me|{id}, status, entityType, entityId, overdue, dueFrom, dueTo) / POST / PUT {id} / `POST tasks/{id}/complete` / `POST tasks/{id}/status {status}`

## Sales documents (agent 3)
- `products` GET(productLine, isActive) / GET {id} (incl. modules) / POST / PUT {id} / DELETE {id} · `products/{id}/modules` POST · `product-modules/{id}` PUT / DELETE
- `price-lists` GET / GET {id} (items) / POST / PUT {id} · `PUT price-lists/{id}/items [..]` · `GET price-lists/lookup?productId=&moduleId=&itemType=` → active unit price
- `quotations` GET(status, customerId, opportunityId) / GET {id} (items, versions) / POST / PUT {id} (DRAFT/REJECTED only)
  — the customer must be in the caller's data scope (404 `not_found`, also for unknown ids); the opportunity must be in scope and of that customer (400 `errors.opportunityId`)
- `POST quotations/{id}/submit|approve {note}|reject {note}|send|accept|decline|new-version` · `GET quotations/{id}/pdf`
  - `new-version`: 422 `quotation_already_contracted` when any version of the quotation already has a non-cancelled contract (one deal = one active contract; cancel the contract first or use an upgrade quotation)
- `contracts` GET(status, customerId) / GET {id} (items, paymentSchedules, payments) / `POST contracts/from-quotation {quotationId,title?,contractNumber?,startDate,endDate?,warrantyMonths?,maintenanceMonths?,installments:[{name,percent,dueDate?,condition?,isDeploymentTrigger}]}` / PUT {id}
  - 422 `quotation_already_contracted` when another version of the quotation already has a non-cancelled contract (409 `conflict` when this very quotation has one, unchanged)
  - installments (here and in `PUT contracts/{id}/payment-schedule`): 422 `installment_amount_not_positive` when rounding the total by the percentages leaves an installment ≤ 0 (e.g. a tiny or zero total split in several installments)
- `POST contracts/{id}/submit|approve|sign {signedAt,signedByCustomer,signedByCompany}|status {status,reason?}` · `PUT contracts/{id}/payment-schedule [..]` · `POST contracts/{id}/renewal-quotation {months}`
  - `sign`: 422 `opportunity_lost` when the contract's opportunity is LOST (reopen the opportunity first)
- `payments` GET(contractId, status, customerId) / POST {contractId,paymentScheduleId?,amount,paidAt,method,referenceNo?,note?} / `POST payments/{id}/confirm` / `POST payments/{id}/reject {reason}`
  - payment items (list and GET {id}) carry `refundedAmount` (confirmed refunds); `status` gains `REFUNDED` (fully refunded). `GET payments/{id}` also has `refunds[]` (refund items below, newest first)
- **Refunds** (contract scope of the caller applies everywhere; unknown or out-of-scope ids → 404):
  - `POST payments/{id}/refunds` — `payments.record` — `{amount, reason, method: BANK_TRANSFER|CASH|OFFSET, refundedAt: "yyyy-MM-dd", reference?}` → **201** refund item, status `PENDING_APPROVAL`. 400: amount > 0 whole VND, reason required ≤ 1000, method in list, refundedAt required, not in the future (VN day) and not before the payment date, reference ≤ 100. 422 `payment_not_refundable` (payment not CONFIRMED), 422 `refund_exceeds_payment` (amount + pending + confirmed refunds > payment amount). Event `payment.refund_requested`
  - `POST payments/refunds/{refundId}/approve {note?}` — `payments.confirm` — → 200 refund item (`CONFIRMED`). 403 `separation_of_duties` when the approver requested it; 422 `invalid_status_transition` when not PENDING_APPROVAL; 422 `refund_exceeds_payment`. In one transaction (locks contract → payment → installments): reverses the payment's allocation to installments latest installment first (installment `paidAmount` decreases, PAID → PARTIALLY_PAID/PENDING), payment `refundedAmount` += amount, status `REFUNDED` when fully refunded. Event `payment.refunded {paymentId, refundId, contractId, amount, fullyRefunded, …}`. If a deployment-trigger installment is no longer paid on a deployment-ready contract: contract `deploymentConditionLostAt` set, event `contract.deployment_condition_lost`, notification to the contract owner and project managers (paying again clears it — `contract.deployment_condition_restored` — without creating a second project or a second `contract.deployment_ready`)
  - `POST payments/refunds/{refundId}/reject {note}` — `payments.confirm` — note required (400) → 200 refund item (`REJECTED`); 422 `invalid_status_transition`. Event `payment.refund_rejected`
  - `GET payments/refunds?status=&contractId=&paymentId=&page=&pageSize=` — `payments.view` → `{items, total, page, pageSize}` · `GET payments/refunds/{refundId}`
  - refund item: `{id, paymentId, paymentCode, contractId, contractCode, customerId, customerName, amount, currency, reason, method, refundedAt, reference, status: PENDING_APPROVAL|CONFIRMED|REJECTED, requestedBy, requestedByName, requestedAt, decidedBy, decidedByName, decidedAt, decisionNote, rowVersion}`
  - contracts (GET {id} and list) carry `deploymentConditionLostAt` (null unless a refund made a deployment-ready contract lose its deployment condition)
- `receivables` GET(customerId, overdueOnly) → rows of sales.vReceivables + totals. Only contracts SIGNED / IN_PROGRESS / COMPLETED / LIQUIDATED (drafts and cancelled contracts are not receivables); each row has `contractStatus` and `refundedAmount` (confirmed refunds reversed from the contract's installments; `paidAmount` is already net of them); `isOverdue` uses the Vietnamese calendar day and only payable contracts
- `payments/bank-transactions` GET(status, search) · `POST …/{id}/match {contractId, paymentScheduleId?, note?}` · `POST …/{id}/ignore {reason}` — ALL-scope users see every transaction; other users only those linked to a contract in their scope (unmatched transfers are hidden; match/ignore → 404)
- `POST /api/integration/v1/payments/bank-webhook` (HMAC signed by bank connector; creates CONFIRMED payment only when signature valid). A transfer that, together with payments still PENDING_CONFIRMATION on the contract, would exceed the outstanding balance is stored UNMATCHED with a `reason` ("…awaiting confirmation…") for manual matching instead of being auto-confirmed. Deadlocks are retried (3 attempts)
- **Sales documents** (migration 0980; details and rules in `docs/modules/sales.md` › "Sales documents"):
  - `GET quotations/email-templates` · `POST quotations/{id}/email {contactIds[], templateCode, language, subject?, message?, attachPdf, linkValidDays}` → `{results[{contactId, recipient, status, blockReason, error, deliveryLogId}], sentCount, quotationStatus}` · `POST quotations/{id}/links {validDays, language, contactId?}` → `{id, url, expiresAt}` · `POST quotations/{id}/links/{linkId}/revoke` (204) — `quotations.send`; 422 `quotation_not_shareable` / `quotation_expired` / `public_base_url_missing`
  - `GET quotations/{id}/tracking` (`quotations.view`) → `{viewCount, pdfDownloadCount, firstViewedAt, lastViewedAt, links[], emails[], recentViews[{linkId, kind, viewedAt, recipientEmail, viewer, userAgent}]}`
  - public `GET /api/public/quotations/view?t=` (HTML) / `pdf?t=` — 400 invalid, 410 expired/revoked; first view → event `quotation.viewed` + owner notification
  - `GET contracts/esign/status` → `{configured, provider, callbackConfigured, callbackPath, requiredSettings[]}` · `GET contracts/{id}/esign` · `POST contracts/{id}/esign {fileId, signers[{fullName,email,phone?,role: CUSTOMER|COMPANY}]}` · `POST contracts/{id}/esign/{requestId}/refresh` (`contracts.sign`; 422 `esign_not_configured`, `esign_request_open`, `esign_provider_error`, `file_not_clean`, `invalid_status_transition`) · `POST /api/integration/v1/esign/callback {documentId}` (HMAC `ESign:CallbackSecret`)
  - appendices: `GET|POST contracts/{id}/appendices`, `GET|PUT contract-appendices/{id}` `{appendixNumber, title, effectiveDate, reason, items[{itemDescription, oldValue?, newValue, amountDelta}], rowVersion}`, `POST contract-appendices/{id}/submit|cancel {note}` (`contracts.update`), `approve|reject {note}` (`contracts.approve`, 403 `separation_of_duties`); 422 `contract_not_active`, `appendix_not_editable`; 409 duplicate number
  - payment proofs: portal `POST portal/payment-proofs` (multipart `paymentScheduleId, amount, paidAt?, referenceNo?, note?, files[1..5]`) / `GET portal/payment-proofs`; staff `GET payment-proofs?contractId&status&paymentId` (`payments.view`), `POST payment-proofs/{id}/record {amount?, method?, paymentScheduleId?, note?}` → PENDING_CONFIRMATION payment, `POST payment-proofs/{id}/reject {note}` (`payments.record`); 422 `installment_not_open`, `overpayment`
  - bank statements (`payments.record`): `POST payments/bank-statements/preview` (multipart `file`) → `{headers, sampleRows, totalRows, suggestedMapping, dateFormats}` · `POST payments/bank-statements/import` (multipart `file`, `mapping` JSON, `accountNumber?`) → `{importId, totalRows, imported, duplicates, skippedDebits, errors[{row, message}]}` · `GET payments/bank-statements` · `GET payments/bank-transactions/{id}/suggestions` → `[{contractId, contractCode, customerName, paymentScheduleId, installmentName, amount, remaining, dueDate, score, reasons[]}]`; `GET payments/bank-transactions` gains `source=IMPORT|WEBHOOK` and items carry `source`, `importId`; matching an imported line creates a PENDING_CONFIRMATION payment with source `BANK_IMPORT`

- **Renewals** (details in `docs/modules/renewals.md`): `renewals` GET (status, caseType, ownerUserId, productLine, windowDays, activeOnly) / GET {id} (logs) / `GET renewals/expiring` / `POST renewals/{id}/interactions|status|quotation` / `PUT renewals/{id}/owner` / `GET|PUT renewals/settings {daysBefore[], daysAfter[]}` · `service-terms` GET ?contractId / GET {id} / POST / PUT {id} / `POST service-terms/{id}/cancel {reason}` / `POST service-terms/{id}/renewal-case`. Events `renewal.succeeded`, `renewal.expired`, `contract.service_expiring`

## Integration hub (agent 4)
- Public (API key + HMAC): `POST /api/integration/v1/leads|demo-requests|contact-requests|pricing-requests|trial-requests|support-requests` · `POST /api/integration/v1/webhook/events` · `GET /api/integration/v1/ping`
- Admin: `integration/applications` GET / GET {id} / PUT {id} · `POST integration/applications/{id}/rotate-key` → `{apiKey,hmacSecret}` (shown once) · `POST integration/applications/{id}/rotate-callback-secret` → `{callbackSecret}`
- `integration/requests` GET(applicationId, status, from, to) / GET {id} · `integration/sync-logs` GET(applicationId,status) · `POST integration/sync-logs/{id}/retry` · `integration/webhook-events` GET

## Automation & messaging (agent 5)
- `workflows` GET / GET {id} / POST / PUT {id} (creates a new version) / DELETE {id} · `POST workflows/{id}/activate|pause` · `POST workflows/{id}/test-run {entityType,entityId}` · `GET workflows/{id}/versions`
- `workflow-executions` GET(workflowId, status) / GET {id} (logs) / `POST workflow-executions/{id}/cancel`
- `automation/meta` → `{triggerEvents[], nodeTypes[{type,configSchema}]}`
- `message-templates` GET(channel) / GET {id} / POST / PUT {id} / DELETE {id} / `POST message-templates/{id}/preview {context}`
- `message-logs` GET(channel, status, recipient, entityType, entityId) · `unsubscribes` GET / POST / DELETE {id}
- Marketing send rules: consent = `marketingConsent` recorded on a lead or contact holding the recipient address (the `marketingConsent` value in a workflow/template context is no longer trusted); the weekly marketing cap counts messages to all of the person's addresses (emails and mobiles of the matching leads/contacts) across channels; unsubscribe stays per address and channel (or ALL). SMS daily quota counts the Vietnamese calendar day (00:00 ICT)
- `messaging/providers` GET (masked) · `PUT messaging/providers/{channel}` · `POST messaging/providers/{channel}/test {recipient}`
  — PUT: changing an endpoint field (Zalo/SMS `apiUrl`, SMTP `host`/`port`, AI `baseUrl`) needs settings.manage (403 `endpoint_change_forbidden`) and clears the provider's stored secrets unless new ones are sent in the same request (the response then shows `configured:false`); re-sending the current value is not a change
  — test: `error` is a generic message with the HTTP status / provider error code; remote response bodies are never returned (details are in the server log)
- `GET /api/public/unsubscribe?token=` (signed, no auth)
- Zalo OA (`messaging.manage`): `GET messaging/zalo/status` · `POST messaging/zalo/connect {redirectUri}` → `{url,state,expiresAt}` · `POST messaging/zalo/oauth-callback {code,state,oaId}` · `POST messaging/zalo/refresh` · `POST messaging/zalo/disconnect`
  · `GET messaging/zalo/templates` (paged, status) · `POST messaging/zalo/templates/sync` → `{total,created,updated,unavailable}` · `GET messaging/zalo/templates/{id}` · `GET|POST messaging/zalo/templates/{id}/mappings {code,name,language,params}` · `GET messaging/zalo/inbound` (paged, matched)
- SMS (`messaging.manage`): `GET|PUT messaging/sms/budget` · `GET messaging/sms/dashboard?month=yyyy-MM` · `GET|PUT messaging/customer-reminders` · `POST messaging/customer-reminders/run`
- `GET contacts/{id}/reminder-preferences` (customers.view) · `PUT` (customers.update) `{appointmentReminders,paymentReminders,channel}`; 422 `reminder_phone_missing`
- Portal (`portal.access`, own account only): `GET portal/phone` · `POST portal/phone/otp {phone}` → `{challengeId,maskedPhone,expiresAt,resendAfterSeconds}` · `POST portal/phone/verify {code}` · `PUT portal/phone/reminders`; 422 `otp_*`, `phone_not_verified`, `portal_contact_not_linked`
- Public, no auth: `POST /api/public/messaging/zalo/webhook` (X-ZEvent-Signature) · `GET|POST /api/public/messaging/esms/callback?t=`
- Event `message.replied` (entity LEAD or CUSTOMER) — trigger for workflows

## Reporting & lead discovery (agent 7)
- `dashboard/executive` (adds `delivery { projectsInProgress, lateProjects, openTickets }`, null without projects.view/tickets.view) · `dashboard/sales?from&to&ownerUserId` · `dashboard/marketing?from&to` (all from real data); collected revenue is net of confirmed refunds (payments CONFIRMED or REFUNDED, amount − refundedAmount)
- `reports/{name}?from&to&ownerUserId&productLine&customerId&format=json|xlsx` (name: sales-by-owner, sales-by-product, revenue-by-month, leads-by-source, receivables, pipeline)
- `dashboard/marketing` also returns `efficiency { campaignCost, campaignLeads, campaignWonLeads, costPerLead, costPerWon, emailOpenRate, emailClickRate }` (rates null outside ALL scope)
- Analytics reports (see docs/modules/reports.md): `GET reports/analytics/{marketing|projects|tickets|renewals}?from&to&ownerUserId&productLine&customerId&format=json|xlsx|pdf` → `ReportBook { name, title, from, to, kpis[{key,title,value,type,drill}], sections[{key,title,columns,rows,totals}], notes }`; rows may carry `_drill` and `_link`. Permissions: marketing `dashboard.view`, projects `projects.view`, tickets `tickets.view`, renewals `contracts.view`; customer accounts 403
- `GET reports/analytics/{name}/drill?kind=...&<drill params>&<same filters>&format=json|xlsx|pdf` → table `{ name, title, from, to, columns, rows, totals.count }` (max 5000 rows); unknown kind/param → 400
- Project costs: `GET projects/{id}/costs` (`projects.costs.view`) → `{ projectId, budget, actualCost, variance, usedPercent, canManage, byCategory[{category,amount}], entries[] }`; `POST projects/{id}/costs {entryDate, category, amount, description}` (201) · `PUT projects/{id}/costs/{costId} {..., rowVersion}` (409 on conflict) · `DELETE projects/{id}/costs/{costId}` (204) — `projects.costs.manage` + ALL scope or project manager
- `discovery/sources` GET / PUT {code} (config, masked keys) · `discovery/campaigns` GET / GET {id} / POST / PUT {id} / `POST discovery/campaigns/{id}/run` / `POST .../pause`
- `discovery/results` GET(campaignId, status) / GET {id} / `POST discovery/results/{id}/approve {ownerUserId?}` (→ lead via ILeadIntakeService) / `POST discovery/results/{id}/reject {reason}`

## Delivery: projects, customer portal, support (implemented)

All JSON is camelCase (including rows returned as dictionaries). Errors are problem+json: 400 validation, 403 forbidden, 404 not found / other customer's data, 409 concurrency, 422 business rule.

### Projects (staff) — `projects.view` / `projects.manage` / `projects.tasks.update`
| Method | Route | Notes |
|---|---|---|
| GET | /api/v1/projects?page&pageSize&search&status&customerId&projectManagerId&productLine&delayedOnly&bucket | paged `ProjectListItem`; `bucket` ACTIVE/LATE/COMPLETED_ON_TIME (dashboard drill-down, other → 400) |
| GET | /api/v1/projects/{id} | `{ project, phases, members, tasks, approvals }` |
| POST | /api/v1/projects | `{ name, customerId, contractId?, productId?, productLine?, scope?, startDate?, projectManagerId?, budget?, templateCode? }` → 201. With `contractId` the contract must be deployment-ready (SIGNED/IN_PROGRESS and every deployment-trigger installment paid): else 422 `deployment_not_ready`; the contract then moves SIGNED→IN_PROGRESS (`contract.status_changed` + audit). A start date on a weekend/public holiday moves to the next working day |
| POST | /api/v1/projects/from-contract/{contractId} | `projects.manage`; idempotent (returns the existing project); 404 unknown contract; 422 `deployment_not_ready`; always 200 with the project. Also runs automatically on `contract.deployment_ready` |
| PUT | /api/v1/projects/{id} | `{ name, scope, startDate, plannedEndDate, projectManagerId, budget, customerSummary, healthStatus, rowVersion }` |
| POST | /api/v1/projects/{id}/status | `{ status, note }`; WARRANTY/COMPLETED need an APPROVED ACCEPTANCE approval (422 `acceptance_required`) |
| POST | /api/v1/projects/{id}/baseline | snapshot planned dates |
| POST/DELETE | /api/v1/projects/{id}/members[/{userId}] | `{ userId, projectRole: PM/CONSULTANT/DEVELOPER/TESTER/SUPPORT/OBSERVER, allocationPercent }` |
| GET/POST | /api/v1/projects/{id}/tasks | `UpsertTaskRequest` |
| PUT/DELETE | /api/v1/projects/{id}/tasks/{taskId} | |
| POST | /api/v1/projects/{id}/tasks/{taskId}/progress | `{ status?, progressPercent?, checklistJson? }`; DONE on a task requiring customer approval → 422 |
| POST | /api/v1/projects/{id}/dependencies | `{ predecessorId, successorId, type: FS/SS/FF/SF, lagDays }`; cycles → 422 |
| DELETE | /api/v1/projects/{id}/dependencies/{pred}/{succ} | |
| GET | /api/v1/projects/{id}/gantt | critical path in working days of the holiday calendar; milestones have zero duration (successors may start the same day). `{ bars[{id,parentId,phaseCode,title,start,end,baselineStart,baselineEnd,progress,status,isMilestone,isCritical,totalFloatDays,isDelayed,assigneeName}], links, projectStart, projectEnd, baselineEnd, criticalTaskCount, delayedTaskCount }` |
| GET/POST | /api/v1/projects/{id}/comments[?taskId] | `{ body, taskId?, parentId?, isInternal, mentionUserIds? }` — rows carry `mentionUserIdsCsv` and `attachmentsJson` (`[{Id, FileName, ContentType, SizeBytes, ScanStatus}]`); `mentionUserIds` outside `/mentionable` → 400; `parentId` must be a comment of the project → 400 |
| GET | /api/v1/projects/{id}/mentionable | `[{ userId, fullName, role }]` — PM + project members (active staff) |
| POST | /api/v1/projects/{id}/approvals | `{ approvalType, title, content?, taskId?, fileId? }` — fileId must be a file of this project (400) shared with the customer (422 `file_not_customer_visible`) |
| POST | /api/v1/projects/{id}/approvals/{approvalId}/cancel | |
| GET/POST | /api/v1/projects/{id}/data-submissions | POST `{ fileId, category, title, note? }` (file uploaded first via /api/v1/files with entityType=PROJECT) |
| POST | /api/v1/projects/{id}/data-submissions/{sid}/review | projects.tasks.update — `{ status: IN_REVIEW/NEEDS_INFO/VALID/PROCESSED/REJECTED, reviewNote (required for NEEDS_INFO/REJECTED, customer-visible), internalNote? }`; latest version only (422 `data_submission_superseded`) |
| GET | /api/v1/projects/{id}/data-submissions/{sid}/history | `{ rootSubmissionId, versions[], history[] }` (all versions newest first, actions oldest first, incl. internalNote) |
| GET/POST | /api/v1/projects/{id}/documents | project documents (projects.view + project access). GET `?phaseId&docType&unclassified`; POST multipart `file, docType, phaseId?, title?, previousFileId?` (projects.manage) |
| PUT | /api/v1/projects/{id}/documents/{fileId} | `{ docType, phaseId?, title? }` classify all versions (projects.manage or PM) |
| POST | /api/v1/projects/{id}/documents/{fileId}/share | `{ shared }` (projects.manage or PM); only CLEAN files → else 422 `document_not_clean`; 422 `document_unclassified`, `document_customer_upload` |
| GET | /api/v1/projects/{id}/documents/{fileId}/versions | version history |
| GET | /api/v1/projects/staff-suggestions?skillCode&minLevel | ranked staff with reason |
| GET/POST | /api/v1/projects/checklist-templates | `projects.templates.manage` for POST |
| GET | /api/v1/projects/{id}/meetings?type&status&from&to | `projects.view` + project access; `ProjectMeeting[]` `{ id, meetingType: MEETING/TRAINING, title, agenda, startAt, endAt (UTC), location, onlineUrl, status: SCHEDULED/DONE/CANCELLED, isCustomerVisible, minutes, minutesFileId, minutesFileName, completedAt, completedByName, cancelReason, cancelledAt, cancelledByName, createdAt, createdByName, rowVersion, staffAttendees[], customerAttendees[] }`; from/to = Vietnam days of the start |
| GET | /api/v1/projects/{id}/meetings/{meetingId} | one meeting |
| POST | /api/v1/projects/{id}/meetings | `projects.manage` or the project's PM — `{ meetingType, title, agenda?, startAt, endAt, location?, onlineUrl?, isCustomerVisible, staffUserIds[], contactIds[] }` → 201; 400 (end ≤ start, no place/link, non-http(s) link, contact of another customer, inactive staff), 422 `meeting_duplicate` |
| PUT | /api/v1/projects/{id}/meetings/{meetingId} | same body + `rowVersion` (409 stale); SCHEDULED only (422 `meeting_not_scheduled`) |
| POST | /api/v1/projects/{id}/meetings/{meetingId}/complete | `{ minutes, minutesFileId?, attendedUserIds?, attendedContactIds?, rowVersion? }`; minutes required (400); 422 `meeting_not_started`; TRAINING with customer attendees needs `attendedContactIds`; file = entityType `PROJECT_MEETING` of this meeting |
| POST | /api/v1/projects/{id}/meetings/{meetingId}/cancel | `{ reason, rowVersion? }` |
| GET | /api/v1/customers/{id}/trainings | `customers.view` + customer data scope (404 outside) — completed trainings `{ id, projectId, projectCode, projectName, title, startAt, endAt, location, minutes, minutesFileId, minutesFileName, completedAt, trainers[], trainees[] }` |
| GET | /api/v1/projects/staff-suggestions?skillCode&minLevel&projectId&productLineOnly | ranked staff with reason and workload (openTasks, overdueTasks, activeProjects, allocationPercent); with projectId: productLineLevel boost, isProjectMember |
| GET | /api/v1/projects/{id}/tasks/{taskId}/history | `[{id, action, field, oldValue, newValue, changedBy, changedByName, changedAt}]` newest first; staff with project access only |
| GET/POST | /api/v1/projects/checklist-templates(?activeOnly) | `projects.templates.manage` for POST (create only; duplicate code → 422 `checklist_template_code_exists`) |
| GET/PUT/DELETE | /api/v1/projects/checklist-templates/{templateId} | detail with items; PUT `{name, productLine, isActive, items[]}` replaces items; DELETE deactivates (`projects.templates.manage`) |

### Customer portal — customer accounts only (staff get 403); always limited to the user's own company
| Method | Route | Permission |
|---|---|---|
| GET | /api/v1/portal/dashboard | portal.access — `{ customerName, projects, pendingApprovals, openTickets, ticketsWaitingForYou, contracts, openReceivables }` |
| GET | /api/v1/portal/dashboard/projects | portal.access — `{ projects[{projectId,code,name,status,progressPercent,currentPhaseCode,currentPhaseName,tasksTotal,tasksInProgress,tasksDone,tasksWaitingCustomer,tasksOverdue}], upcomingMilestones[{kind: MILESTONE/APPROVAL,id,projectId,projectName,title,approvalType,date,isOverdue}] }` (customer-visible tasks only) |
| GET | /api/v1/portal/projects, /projects/{id}, /projects/{id}/gantt | portal.access (customer-visible tasks only) |
| GET/POST | /api/v1/portal/projects/{id}/comments | portal.access — POST `{ body, taskId?, parentId? }` (internal comments never returned) |
| GET/POST | /api/v1/portal/projects/{id}/data-submissions | portal.access — upload via POST /api/v1/files (multipart: file, entityType=PROJECT, entityId, category) first; only files uploaded by a user of the same customer to that project are accepted, any other fileId → 404. GET returns the latest version of each submission (`versionNo`, `versionCount`, `canResubmit`) |
| GET | /api/v1/portal/projects/{id}/data-submissions/{sid}/history | portal.access — versions + action history, `internalNote` always null |
| POST | /api/v1/portal/projects/{id}/data-submissions/{sid}/resubmit | portal.access — `{ fileId, title?, note? }` → `{ id }` of the new version; only NEEDS_INFO/REJECTED latest versions submitted by the same company (422 `data_submission_accepted` / `data_submission_not_reviewed` / `data_submission_superseded`, other company → 404) |
| GET | /api/v1/portal/projects/{id}/documents | portal.access — shared, CLEAN, classified documents of the customer's own project (latest shared version each); other company → 404; download via /api/v1/files/{id}/download |
| GET/POST | /api/v1/portal/projects/{id}/comments[?taskId] | portal.access — POST `{ body, taskId?, parentId?, mentionUserIds? }` (internal comments, comments on hidden tasks and their files never returned; mentions limited to `/mentionable`, else 400) |
| GET | /api/v1/portal/projects/{id}/mentionable | portal.access — PM + non-OBSERVER members |
| GET | /api/v1/portal/projects/{id}/meetings | portal.access — customer-visible meetings/trainings `{ id, projectId, projectCode, projectName, meetingType, title, agenda, startAt, endAt, location, onlineUrl, status, minutes (DONE only), minutesFileId/minutesFileName (customer-visible file), staffAttendees[names], customerAttendees[names] }`; another company's project → 404 |
| GET | /api/v1/portal/meetings/upcoming?take | portal.access — scheduled, not yet ended, customer-visible, across the company's projects (soonest first, max 50) |
| POST | /api/v1/portal/projects/{id}/approvals/{approvalId}/respond | portal.approve — `{ approve, note }` (note required to reject); IP/time/content hash recorded |
| GET/POST | /api/v1/portal/tickets, /tickets/{id} | portal.tickets — POST `{ ticketType, title, description, impact?, contractId?, projectId?, productId?, softwareVersion? }` |
| POST | /api/v1/portal/tickets/{id}/comments | `{ body, mentionUserIds? }` — mentions limited to `/mentionable` (400) |
| GET | /api/v1/portal/tickets/{id}/mentionable | assignee + staff who replied publicly on the ticket |
| POST | /api/v1/portal/tickets/{id}/confirm | `{ resolved, note? }` — closes or reopens |
| POST | /api/v1/portal/tickets/{id}/rating | `{ score 1..5, note? }` after CLOSED |
| GET | /api/v1/portal/tickets/{id}/due-date-proposals | portal.tickets — agreed-deadline proposals of an own ticket (404 otherwise) |
| POST | /api/v1/portal/tickets/{id}/due-date-proposals/{proposalId}/respond | `{ accepted, note? }` — note required to decline (400); answered/replaced proposal 422 `proposal_not_pending`; accepting on a resolved/closed ticket 422 `ticket_not_open` |
| GET | /api/v1/portal/kb?q&productLine, /kb/{id} | public + published articles only |

### Support (staff)
| Method | Route | Permission |
|---|---|---|
| GET | /api/v1/tickets?page&pageSize&search&status&priority&ticketType&customerId&assigneeUserId&slaRiskOnly&openOnly&productLine&statusGroup | tickets.view — `statusGroup` PROCESSING/SLA_OVERDUE (other → 400) |
| GET | /api/v1/tickets/{id} | `{ ticket, comments, history, changeRequests }` |
| POST/PUT | /api/v1/tickets[/{id}] | tickets.manage |
| POST | /api/v1/tickets/{id}/assign `{ assigneeUserId }` | tickets.assign |
| POST | /api/v1/tickets/{id}/status `{ status, note }` | tickets.manage — NEW→ACKNOWLEDGED→ANALYZING→IN_PROGRESS→WAITING_TEST→RESOLVED→WAITING_CONFIRMATION→CLOSED (+WAITING_CUSTOMER pauses SLA); invalid jump 422. Leaving WAITING_CUSTOMER and reopening a resolved ticket move `resolutionDueAt` by exactly the time that was left, in the policy's own clock (24/7 or business hours with holidays); a priority change recomputes the deadlines and clears a breach flag the new deadline no longer justifies |
| POST | /api/v1/tickets/{id}/comments `{ body, isInternal, mentionUserIds? }` | tickets.view (+ tickets.manage) — mentioned staff get `TICKET_MENTION` |
| GET | /api/v1/tickets/{id}/mentionable | tickets.view — active staff with tickets.view |
| POST | /api/v1/tickets/{id}/scope `{ scopeDecision: IN_SCOPE/BILLABLE/OUT_OF_SCOPE, scopeNote }` | tickets.manage |
| POST | /api/v1/tickets/{id}/change-request `{ title?, estimatedEffortDays?, estimatedCost?, isBillable, kind? CHANGE/UPGRADE_PROJECT }` | change_requests.manage — free work requires IN_SCOPE; recorded in `sup.TicketConversions` |
| POST | /api/v1/tickets/{id}/opportunity `{ name?, estimatedValue?, expectedCloseDate?, ownerUserId?, note? }` | tickets.view + opportunities.create — upgrade opportunity (owner default: customer owner; customer data scope). 422 `ticket_in_scope`, 422 `ticket_already_converted` (live, not LOST) |
| GET | /api/v1/tickets/{id}/conversions | tickets.view — `[{ targetType OPPORTUNITY/CHANGE_REQUEST, targetId, targetCode, targetTitle, targetStatus, targetKind, createdByName, createdAt }]` |
| GET | /api/v1/opportunities/{id}/source-tickets | opportunities.view (opportunity data scope) — tickets the opportunity came from |
| GET/POST | /api/v1/tickets/{id}/due-date-proposals | GET tickets.view; POST tickets.manage `{ proposedDate (≥ today VN, ≤ 1 year), reason }` — replaces a pending proposal; 422 `ticket_not_open` |
| POST | /api/v1/tickets/{id}/due-date-proposals/{proposalId}/record `{ accepted, customerContact, note? }` | tickets.manage — customer answer given outside the portal |
| POST | /api/v1/tickets/{id}/due-date-proposals/{proposalId}/withdraw | tickets.manage — pending only (422 `proposal_not_pending`) |
| GET/PUT | /api/v1/contracts/{id}/support-package `{ supportPackage: BASIC/STANDARD/PREMIUM/null, reason? }` | contracts.view / contracts.update (contract data scope) — `{ contractId, code, status, supportPackage, coverageActive, policyCount }`; CANCELLED/LIQUIDATED 422 `contract_closed` |
| POST | /api/v1/tickets/{id}/project-task `{ projectId, phaseId?, assigneeUserId?, dueDate? }` | tickets.manage |
| GET/PUT | /api/v1/change-requests[?status&customerId], /{id} | PUT body gains `reason?`. Transitions: DRAFT→ESTIMATED/QUOTED/APPROVED/REJECTED/CANCELLED, ESTIMATED→DRAFT/QUOTED/APPROVED/REJECTED/CANCELLED, QUOTED→ESTIMATED/APPROVED/REJECTED/CANCELLED, APPROVED→IN_PROGRESS/CANCELLED, IN_PROGRESS→DONE/CANCELLED, REJECTED→DRAFT/CANCELLED; DONE/CANCELLED final. Errors: 422 `change_request_closed` (DONE/CANCELLED), 422 `invalid_status_transition`, 400 `reason` for REJECTED/CANCELLED, 422 `change_request_committed` (billing/quotation change once APPROVED/IN_PROGRESS), 422 `billing_locked` (billing change outside DRAFT/ESTIMATED), billable→free needs `change_requests.approve` (403) + `reason` (400) + ticket IN_SCOPE (422 `scope_not_confirmed`), →APPROVED needs `change_requests.approve` (403), billable →APPROVED/IN_PROGRESS needs a quotation APPROVED/SENT/ACCEPTED (422 `quotation_not_approved`), free → needs ticket IN_SCOPE (422 `scope_not_confirmed`). Events `change_request.status_changed`, `change_request.billing_changed` |
| GET/POST/PUT | /api/v1/sla-policies[/{id}] | sla.manage — `{ name, contractId?, productLine?, ticketType?, priority, firstResponseMinutes, resolutionMinutes, businessHoursOnly, warningPercent, isActive, supportPackage? }` |
| POST | /api/v1/sla-policies/scan | sla.manage (also runs every 5 min in the background) |
| GET/POST/PUT/DELETE | /api/v1/kb[/{id}] | tickets.view / kb.manage |

Automation trigger events: project.created, project.status_changed, project.approval_requested, project.approval_responded, project.accepted, project.customer_commented, project.data_submitted, project.meeting_scheduled, project.meeting_completed, ticket.created, ticket.status_changed, ticket.assigned, ticket.sla_warning, ticket.sla_breached, ticket.sla_escalated, ticket.agreed_due_overdue, ticket.customer_replied, ticket.closed, change_request.created, change_request.status_changed, change_request.billing_changed (entity types PROJECT, TICKET, CHANGE_REQUEST).

### Delivery dashboard
`GET /api/v1/dashboard/delivery` (projects.view and/or tickets.view; staff only) → `{ activeProjects, projectsByStatus[{key,count}], projectsByHealth, delayedProjects[{id,code,name,customerName,status,progressPercent,healthStatus,plannedEndDate,overdueTasks}], pendingCustomerApprovals, pendingDataReviews, openTickets, openTicketsByPriority, ticketsAtSlaRisk, ticketsResolvedLast30Days, slaBreachesLast30Days, slaComplianceLast30Days (null when nothing resolved), averageCsatLast90Days, averageResolutionHoursLast30Days }`. ALL-scope users see everything; others see projects they manage/are members of and tickets assigned to them.
`?section=projects|support` (400 otherwise; 403 without that section's permission) computes one part only. The response also carries `projects { inProgress, late, averageProgress, completed, completedOnTime, onTimeRate, acceptanceApproved, acceptanceDecided, acceptanceRate, pendingAcceptance, byStatus, byProductLine, workload[{userId,fullName,openTasks,overdueTasks,projects}] }` and `support { new, processing, slaOverdue, open, averageFirstResponseHoursLast30Days, averageResolutionHoursLast30Days, averageCsatLast90Days, csatResponsesLast90Days, openByProductLine, openByType, openByPriority, scopeAssigneeUserId }` (null when not permitted / not requested). Drill-down filters with the same definitions: `GET /api/v1/projects?bucket=ACTIVE|LATE|COMPLETED_ON_TIME`, `GET /api/v1/tickets?statusGroup=…&productLine=…`.

## Marketing campaigns
Details: `docs/modules/marketing.md`. Permissions: campaigns.view / campaigns.manage / campaigns.approve / segments.manage.
- `marketing/segments` GET(search, entityType) / GET {id} / POST / PUT {id} (rowVersion) / DELETE {id} · `GET marketing/segments/meta` (fields, ops, options)
  — body `{name, description?, entityType: LEAD|CONTACT|CUSTOMER, match: ALL|ANY, rules:[{field, op, value}]}`
- `POST marketing/segments/preview {entityType, match, rules, channel?, sampleSize?}` → `{count, sample[], channel, eligible, excluded:[{reason,count}], eligibilityTruncated}` · `POST marketing/segments/{id}/preview?channel=&sampleSize=`
- `marketing/tags` GET(entityType, search) → `[{tag, entityType, count}]` · `GET marketing/tags/{entityType}/{entityId}` · `POST marketing/tags {entityType, entityIds[], tags[]}` → `{added}` · `POST marketing/tags/remove {…}` → `{removed}`
- `marketing/campaigns` GET(status, channel, ownerUserId, segmentId, search) / GET {id} (template, segment, variants, links, autoTracking, autoLinks, audience, approval, allowedActions, trackingWarnings, rowVersion) / POST / PUT {id} (DRAFT, rowVersion) / DELETE {id}
  — body `{name, code?, objective?, channel: EMAIL|SMS, templateId, language?, segmentId?, throttlePerMinute?, budget?, actualCost?, currency?, ownerUserId?, variants?:[{key, subject, splitPercent}], links?:[{key, url, appendUtm}], autoTracking?: bool (EMAIL, default true; null on update keeps the value)}`
  — with `autoTracking` every absolute http(s) href of the rendered e-mail is rewritten to a signed click URL (stored as an `autoLinks` entry `{id, key:"auto:…", url, targetUrl, appendUtm, isAuto:true}`) and the open pixel is injected; unsubscribe, mailto:/tel:, relative and already-tracked links are left as they are. Hrefs of `a`/`area` and VML elements (`v:roundrect`, `v:rect`, …) inside Outlook conditional comments (`<!--[if mso]> … <![endif]-->`) are tracked with the same rules and the same stored link as their HTML twin (same URL → same `auto:` key); ordinary comments are untouched; the pixel is never placed inside a comment. `trackingWarnings` covers those hrefs too (only untrackable ones, e.g. relative, are reported)
- `POST marketing/campaigns/{id}/audience` → `{campaignId, matched, audienceCount, excluded:[{reason,count}], approvalRequired, approvalThreshold, variants:[{key,count}]}`
- `GET marketing/campaigns/{id}/recipients?status=&variant=&search=` (paged)
- `POST marketing/campaigns/{id}/approve {note?}` (campaigns.approve) · `POST …/{id}/schedule {sendAt?}` · `POST …/{id}/unschedule` · `POST …/{id}/pause {reason?}` · `POST …/{id}/resume` · `POST …/{id}/cancel {reason}` · `PUT …/{id}/cost {actualCost}`
- `GET marketing/campaigns/{id}/stats` → `{audience, queued, sent, skipped, skippedByReason[], failed, excludedFromAudience[], uniqueOpens, uniqueClicks, totalOpens, totalClicks, openRate, ctr, clickToOpenRate, unsubscribes, unsubscribeRate, leadsCreated, leadsConverted, returningLeads, conversionRate, budget, actualCost, messageCost, totalCost, currency, costPerLead, budgetUsedPercent, variants[], links[{key, url, isAuto, totalClicks, uniqueClicks}]}`
- Public (no auth): `GET /api/public/m/o/{token}` (1×1 GIF) · `GET /api/public/m/c/{token}` (302 to the stored campaign link, 404 otherwise)
- Automation trigger events: `campaign.sent`, `campaign.link_clicked` (entity type CAMPAIGN; payload has leadId/contactId/customerId, context loads lead/contact; `link_clicked` also `autoTracked`). The workflow limit `maxRunsPerEntityPerDay` counts these per recipient (lead, else contact, else campaign recipient), not per campaign.

## Workspace (calendar, notifications, sessions, search, admin settings)
Details: `docs/modules/workspace.md`.
- `GET notifications/history?type&read&from&to&search` (paged) · `GET notifications/types` → `[{type,total,unread}]` · `POST notifications/{id}/unread` · `POST notifications/history/read-all?type&from&to&search` → `{updated}`
- `GET|PUT notifications/preferences` → `[{type, group, inApp, email, isCustomized}]`; PUT body `[{type, inApp, email}]`
- `GET auth/sessions` → `[{id, createdAt, lastUsedAt, expiresAt, ipAddress, userAgent, firstIpAddress, isCurrent}]` · `DELETE auth/sessions/{id}` · `POST auth/sessions/revoke-others` → `{revoked}` (422 `current_session_unknown` without a `sid` claim)
- `users/{id}/sessions` GET / DELETE {sid} / `POST …/revoke-all` → `{revoked}` (`users.manage`)
- `GET search?q&limit=5&groups=` → `{query, groups:[{key, total, items:[{id, title, subtitle, status, link}]}]}` (groups: leads, customers, contacts, opportunities, quotations, contracts, projects, tickets, products)
- `GET settings/reminders` (signed in) / `PUT` (`settings.manage`) `{paymentDueDays[], notifyAccountants, defaultActivityReminderMinutes}` → `{value, updatedAt, updatedBy}`
- `settings/lead-scoring` GET → `{config, defaults, isDefault, updatedAt, updatedBy}` / PUT `{weights{criterion:int}, hotThreshold, warmThreshold, qualifiedThreshold, needKeywords[], decisionTitles[], conBaseIndustryKeywords[], landCoreIndustryKeywords[]}` · `POST …/reset` · `POST …/preview {config, input}` → `{score, grade, qualification, priority, reasons[]}` · `POST …/rescore` → `{scanned, changed, gradeCounts}` (`settings.manage`)
- `settings/retention` GET / PUT `{auditLogDays?, integrationLogDays?, messageLogDays?, notificationDays?, autoPurgeEnabled}` (400 below the minimums) · `POST …/preview` / `POST …/purge` (422 `retention_settings_invalid` if the stored settings are invalid) → `{dryRun, ranAt, total, targets:[{category, table, days, cutoff, rows}]}` (`settings.manage`)

## AI Agent Center
Staff only (customer accounts get 403). Details: `docs/modules/ai-agents.md`. Errors are problem+json; business errors carry `code`.

| Method | Route | Permission / notes |
|---|---|---|
| GET | /api/v1/ai/agents | ai.use — `[{ agentType, permission, tools[] }]` for the agents the caller may use |
| GET | /api/v1/ai/usage | ai.use — BudgetDto `{ usedToday, dailyBudget, remaining, maxToolIterations, orgUsed, orgLimit, orgRemaining }` (tokens since 00:00 UTC; `used*`/`remaining` = the caller, `org*` = all users together; `orgLimit` 0 = no organisation cap and then `orgRemaining` is null) |
| POST | /api/v1/ai/conversations | ai.use + ai.agents.{type} — `{ agentType: SALES/MARKETING/PROJECT/SUPPORT/MANAGEMENT, title?, message? }` → 201 `{ conversation, turn? }` (turn runs when message given) |
| GET | /api/v1/ai/conversations?page&pageSize&search&agentType&status | ai.use — own conversations |
| GET | /api/v1/ai/conversations/{id} | ai.use — `{ conversation, messages[], toolCalls[], actions[] }` (own only, else 404). message: `{ id, turnId, role, kind, text, outcome, stopReason, refusalCategory, citations[], unverifiedNumbers[], unverifiedCitations[], withheld, withheldText, inputTokens, outputTokens, cost, createdAt }` — `withheldText` only for ai.settings.manage, else null |
| POST | /api/v1/ai/conversations/{id}/messages | ai.use + agent permission — `{ message }` (≤ 8000 chars) → `{ conversationId, turnId, answer: { messageId, text, outcome, stopReason, refusalCategory, citations[], unverifiedCitations[], unverifiedNumbers[], withheld, withheldText }, toolCalls[], sources[], proposedActions[], usage: { inputTokens, outputTokens, cacheReadTokens, cacheWriteTokens, cost, modelCalls }, budget: BudgetDto }`. outcome: COMPLETED, REFUSED, MAX_ITERATIONS, BUDGET_EXCEEDED, MAX_TOKENS, WITHHELD, ERROR, CANCELLED (the last two only appear in the history). `withheld` = true when the grounding gate (BLOCK) replaced the answer with the notice "Câu trả lời bị giữ lại vì chứa số liệu/trích dẫn không có trong dữ liệu hệ thống. / The answer was withheld because it contained figures or citations not found in system data."; `unverifiedNumbers`/`unverifiedCitations` then list what was unsupported; `withheldText` (the model's text) only for ai.settings.manage, else null. 409 while a previous message is still running; 422 `ai_token_budget_exceeded`, `ai_org_token_budget_exceeded`, `ai_conversation_archived`, `ai_conversation_full`, `ai_not_configured`, `ai_provider_error` |
| POST | /api/v1/ai/conversations/{id}/messages/stream | Same body, permission and checks; failures before the turn starts are normal problem+json (400/403/404/409/422). Then `200 text/event-stream`, events `event: <name>\ndata: <json>\n\n`: `status` `{phase:"thinking"}` before each model call, `{phase:"tool", tool}` before each tool, `{phase:"verifying"}` before the grounding check, `{phase:"retrying"}` before the corrective call; `tool_result` `{tool, isError, recordCount}`; final `answer` = exactly the body of POST …/messages; or final `error` `{code, title, status}` (e.g. `ai_provider_error`/422, `internal_error`/500 without details). The answer text is not streamed token by token (it must pass the grounding gate first). A budget used up mid-turn ends with an `answer` whose outcome is BUDGET_EXCEEDED |
| POST | /api/v1/ai/conversations/{id}/status | ai.use — `{ status: ACTIVE/ARCHIVED }` |
| GET | /api/v1/ai/actions?page&pageSize&status&agentType&conversationId&actionType&mineOnly | ai.use — own proposals; with ai.actions.confirm also proposals of users in the caller's data scope. Filters and paging are applied on the server (newest first); `agentType` = SALES/MARKETING/PROJECT/SUPPORT/MANAGEMENT (400 otherwise). Each item has `requiredPermissions` and `canConfirm` |
| GET | /api/v1/ai/actions/{id} | ai.use |
| POST | /api/v1/ai/actions/{id}/confirm | ai.actions.confirm + the action's module permission (`requiredPermissions`) — `{ note? }` → EXECUTED / FAILED, or CONFIRMED for SEND_MESSAGE (sent via the outbox, then EXECUTED/FAILED); 409 if already decided |
| POST | /api/v1/ai/actions/{id}/reject | ai.actions.confirm — `{ note? }` → REJECTED |
| GET | /api/v1/ai/settings | ai.settings.manage — `{ policy: { dailyTokenBudgetPerUser, maxToolIterations, maxTokensPerResponse, digestEnabled, dailyTokenBudgetOrg, groundingMode }, provider }` (provider = masked `ai` provider settings; the API key is set via PUT /api/v1/messaging/providers/ai) |
| PUT | /api/v1/ai/settings | ai.settings.manage — `{ dailyTokenBudgetPerUser? (1000..100000000), maxToolIterations? (1..25), maxTokensPerResponse? (256..64000), digestEnabled?, dailyTokenBudgetOrg? (0 = no organisation cap, else 10000..1000000000; default 2000000), groundingMode? ("BLOCK" default / "WARN", case-insensitive) }` → the policy; omitted keys keep their value; 400 with `errors.<key>` on invalid values |
| GET | /api/v1/ai/insights?page&pageSize | ai.use — the caller's daily management digests |
| POST | /api/v1/ai/insights/digest/run | ai.settings.manage — `{ forDate? }` → `{ created }` (idempotent per user and day) |

Action types: CREATE_TASK, CREATE_ACTIVITY, UPDATE_LEAD_STATUS, ASSIGN_OWNER, QUOTATION_NOTES, SEND_MESSAGE. Statuses: PROPOSED, CONFIRMED, EXECUTED, FAILED, REJECTED.
Notification type: AI_DAILY_DIGEST (entity AI_INSIGHT).

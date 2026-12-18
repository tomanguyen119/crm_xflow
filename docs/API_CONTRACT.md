# API contract (shared by backend modules and the frontend)

Base: `/api/v1` (JWT bearer). JSON camelCase. Lists: `?page=1&pageSize=20&search=&sortBy=&sortDesc=true` → `{ items, total, page, pageSize }`.
Errors: RFC7807 `{ status, title, code, errors? }`. Editable aggregates return `rowVersion` (base64) and accept it on PUT (409 on mismatch).

## Identity & System (agent 1)
- `POST auth/login {email,password,totpCode?}` → `{accessToken,expiresAt,refreshToken,user}` or `{requiresTwoFactor:true}`; user = `{id,email,fullName,userType,customerId,roles[],permissions[],dataScope,preferredLanguage}`
- `POST auth/refresh {refreshToken}` · `POST auth/logout {refreshToken}` · `GET auth/me` · `POST auth/change-password {currentPassword,newPassword}` · `PUT auth/me/language {language}`
- `POST auth/2fa/setup` → `{secret,otpauthUri}` · `POST auth/2fa/enable {code}` · `POST auth/2fa/disable {code}`
- `users` GET list(search, roleCode, departmentId, isActive) / GET {id} / POST / PUT {id} / `PUT users/{id}/roles {roleCodes}` / `PUT users/{id}/active {isActive}` / `POST users/{id}/reset-password {newPassword}`
- `roles` GET / GET {id} (with permissionCodes) / POST / PUT {id} / `PUT roles/{id}/permissions {permissionCodes}` · `permissions` GET
- `departments` GET / POST / PUT {id} / DELETE {id}
- `users/{id}/skills` GET / PUT `[{skillCode,level,yearsOfExperience,note}]` · `skills/search?skillCode=&minLevel=` → users with skill + open task count
- `notifications` GET(unreadOnly) · `notifications/unread-count` · `POST notifications/{id}/read` · `POST notifications/read-all`
- `audit-logs` GET(entityType, entityId, userId, action, from, to)
- `files` POST multipart(entityType, entityId, category, file, previousFileId?) · GET(entityType, entityId) · `GET files/{id}/download` · DELETE {id}

## CRM (agent 2)
- `leads` GET(status, grade, ownerUserId, sourceWebsite, productLine, requestType, from, to, search) / GET {id} (incl. scoreReasons[]) / POST / PUT {id} / DELETE {id}
- `POST leads/{id}/assign {ownerUserId}` · `POST leads/{id}/status {status,reason?}` · `POST leads/{id}/rescore` · `GET leads/{id}/duplicates`
- `POST leads/{id}/convert {customerId?,createOpportunity,opportunityName?,estimatedValue?,productId?}` → `{customerId,contactId,opportunityId}`
- `POST leads/import` multipart(file .xlsx/.csv) → `{created,duplicates,errors:[{row,message}]}` · `GET leads/import-template`
- `customers` GET(status, ownerUserId, industry, province, search) / GET {id} (360: contacts, opportunities, contracts, recent activities) / POST / PUT {id} / DELETE {id}
- `contacts` GET(customerId, search) / POST / PUT {id} / DELETE {id}
- `opportunities` GET(stage, ownerUserId, customerId, productId) / `GET opportunities/pipeline` → `[{stage,count,totalValue,weightedValue,items[]}]` / GET {id} (incl. stageHistory) / POST / PUT {id} / DELETE {id}
- `POST opportunities/{id}/stage {stage,note?,winLossReason?}`
- `activities` GET(entityType, entityId, customerId) / POST / DELETE {id}
- `tasks` GET(assignee=me|{id}, status, entityType, entityId, overdue) / POST / PUT {id} / `POST tasks/{id}/complete` / `POST tasks/{id}/status {status}`

## Sales documents (agent 3)
- `products` GET(productLine, isActive) / GET {id} (incl. modules) / POST / PUT {id} / DELETE {id} · `products/{id}/modules` POST · `product-modules/{id}` PUT / DELETE
- `price-lists` GET / GET {id} (items) / POST / PUT {id} · `PUT price-lists/{id}/items [..]` · `GET price-lists/lookup?productId=&moduleId=&itemType=` → active unit price
- `quotations` GET(status, customerId, opportunityId) / GET {id} (items, versions) / POST / PUT {id} (DRAFT/REJECTED only)
- `POST quotations/{id}/submit|approve {note}|reject {note}|send|accept|decline|new-version` · `GET quotations/{id}/pdf`
- `contracts` GET(status, customerId) / GET {id} (items, paymentSchedules, payments) / `POST contracts/from-quotation {quotationId,title?,contractNumber?,startDate,endDate?,warrantyMonths?,maintenanceMonths?,installments:[{name,percent,dueDate?,condition?,isDeploymentTrigger}]}` / PUT {id}
- `POST contracts/{id}/submit|approve|sign {signedAt,signedByCustomer,signedByCompany}|status {status,reason?}` · `PUT contracts/{id}/payment-schedule [..]` · `POST contracts/{id}/renewal-quotation {months}`
- `payments` GET(contractId, status, customerId) / POST {contractId,paymentScheduleId?,amount,paidAt,method,referenceNo?,note?} / `POST payments/{id}/confirm` / `POST payments/{id}/reject {reason}`
- `receivables` GET(customerId, overdueOnly) → rows of sales.vReceivables + totals
- `POST /api/integration/v1/payments/bank-webhook` (HMAC signed by bank connector; creates CONFIRMED payment only when signature valid)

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
- `messaging/providers` GET (masked) · `PUT messaging/providers/{channel}` · `POST messaging/providers/{channel}/test {recipient}`
- `GET /api/public/unsubscribe?token=` (signed, no auth)

## Reporting & lead discovery (agent 7)
- `dashboard/executive` · `dashboard/sales?from&to&ownerUserId` · `dashboard/marketing?from&to` (all from real data)
- `reports/{name}?from&to&format=json|xlsx` (name: sales-by-owner, sales-by-product, revenue-by-month, leads-by-source, receivables, pipeline)
- `discovery/sources` GET / PUT {code} (config, masked keys) · `discovery/campaigns` GET / GET {id} / POST / PUT {id} / `POST discovery/campaigns/{id}/run` / `POST .../pause`
- `discovery/results` GET(campaignId, status) / GET {id} / `POST discovery/results/{id}/approve {ownerUserId?}` (→ lead via ILeadIntakeService) / `POST discovery/results/{id}/reject {reason}`

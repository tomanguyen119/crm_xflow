# API DOCUMENTATION — xFlow AI CRM

> Danh mục endpoint được **sinh từ OpenAPI của API đang chạy** (`/swagger/v1/swagger.json`, bật bằng `Swagger:Enabled=true` hoặc môi trường Development; chạy lại `tools/gen-api-doc.py`). Tổng cộng **365 endpoint** trong 65 nhóm.
> Hình dạng request/response chi tiết và quy tắc nghiệp vụ: `docs/API_CONTRACT.md` và `docs/modules/*.md`. Tích hợp website (API key + HMAC): `docs/INTEGRATION_GUIDE.md`. Swagger UI: `/swagger`.

## Quy ước chung

- Base URL: `/api/v1`. JSON camelCase (kể cả dữ liệu dạng dictionary); tiếng Việt không bị escape.
- Xác thực: `Authorization: Bearer <JWT>` từ `POST /api/v1/auth/login` (2FA TOTP nếu bật), làm mới bằng `POST /api/v1/auth/refresh` (refresh token xoay vòng).
- Phân quyền: mỗi endpoint yêu cầu một permission (`[HasPermission]`); dữ liệu lọc theo phạm vi ALL / DEPARTMENT / OWN / CUSTOMER của vai trò.
- Phân trang: `page`, `pageSize`, `search`, `sortBy`, `sortDesc` → `{ items, total, page, pageSize }`.
- Đồng thời: bản ghi có `rowVersion` (base64) — gửi lại khi cập nhật; lệch phiên bản → 409.
- Lỗi: `application/problem+json` `{ title, status, code, errors? }` — 400 validation, 401, 403, 404 (kể cả dữ liệu ngoài phạm vi), 409, 422 vi phạm quy tắc nghiệp vụ, 429 giới hạn tần suất.
- Endpoint công khai: `/api/public/*` (huỷ đăng ký, tracking), endpoint tích hợp website (API key + chữ ký HMAC), webhook ngân hàng (HMAC), `/health`.

## Activities

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/activities` |  |
| POST | `/api/v1/activities` |  |
| DELETE | `/api/v1/activities/{id}` |  |

## AiActions

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/ai/actions` |  |
| GET | `/api/v1/ai/actions/{id}` |  |
| POST | `/api/v1/ai/actions/{id}/confirm` |  |
| POST | `/api/v1/ai/actions/{id}/reject` |  |

## AiAdmin

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/ai/settings` |  |
| PUT | `/api/v1/ai/settings` |  |
| GET | `/api/v1/ai/insights` |  |
| POST | `/api/v1/ai/insights/digest/run` |  |

## AiAgents

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/ai/agents` |  |
| GET | `/api/v1/ai/usage` |  |
| POST | `/api/v1/ai/conversations` |  |
| GET | `/api/v1/ai/conversations` |  |
| GET | `/api/v1/ai/conversations/{id}` |  |
| POST | `/api/v1/ai/conversations/{id}/messages` |  |
| POST | `/api/v1/ai/conversations/{id}/messages/stream` |  |
| POST | `/api/v1/ai/conversations/{id}/status` |  |

## AuditLogs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/audit-logs` |  |

## Auth

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/auth/login` |  |
| POST | `/api/v1/auth/refresh` |  |
| POST | `/api/v1/auth/logout` |  |
| GET | `/api/v1/auth/me` |  |
| POST | `/api/v1/auth/change-password` |  |
| PUT | `/api/v1/auth/me/language` |  |
| POST | `/api/v1/auth/2fa/setup` |  |
| POST | `/api/v1/auth/2fa/enable` |  |
| POST | `/api/v1/auth/2fa/disable` |  |

## AutomationMeta

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/automation/meta` |  |

## BankWebhook

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/integration/v1/payments/bank-webhook` |  |

## Campaigns

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/marketing/campaigns` |  |
| POST | `/api/v1/marketing/campaigns` |  |
| GET | `/api/v1/marketing/campaigns/{id}` |  |
| PUT | `/api/v1/marketing/campaigns/{id}` |  |
| DELETE | `/api/v1/marketing/campaigns/{id}` |  |
| POST | `/api/v1/marketing/campaigns/{id}/audience` |  |
| GET | `/api/v1/marketing/campaigns/{id}/recipients` |  |
| POST | `/api/v1/marketing/campaigns/{id}/approve` |  |
| POST | `/api/v1/marketing/campaigns/{id}/schedule` |  |
| POST | `/api/v1/marketing/campaigns/{id}/unschedule` |  |
| POST | `/api/v1/marketing/campaigns/{id}/pause` |  |
| POST | `/api/v1/marketing/campaigns/{id}/resume` |  |
| POST | `/api/v1/marketing/campaigns/{id}/cancel` |  |
| PUT | `/api/v1/marketing/campaigns/{id}/cost` |  |
| GET | `/api/v1/marketing/campaigns/{id}/stats` |  |

## CampaignTracking

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/public/m/c/{token}` |  |
| GET | `/api/public/m/o/{token}` |  |

## ChangeRequests

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/change-requests` |  |
| PUT | `/api/v1/change-requests/{id}` |  |

## Contacts

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contacts` |  |
| POST | `/api/v1/contacts` |  |
| GET | `/api/v1/contacts/{id}` |  |
| PUT | `/api/v1/contacts/{id}` |  |
| DELETE | `/api/v1/contacts/{id}` |  |

## Contracts

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contracts` |  |
| GET | `/api/v1/contracts/{id}` |  |
| PUT | `/api/v1/contracts/{id}` |  |
| POST | `/api/v1/contracts/from-quotation` |  |
| PUT | `/api/v1/contracts/{id}/payment-schedule` |  |
| POST | `/api/v1/contracts/{id}/submit` |  |
| POST | `/api/v1/contracts/{id}/approve` |  |
| POST | `/api/v1/contracts/{id}/sign` |  |
| POST | `/api/v1/contracts/{id}/status` |  |
| POST | `/api/v1/contracts/{id}/renewal-quotation` |  |

## Customers

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/customers` |  |
| POST | `/api/v1/customers` |  |
| GET | `/api/v1/customers/{id}` |  |
| PUT | `/api/v1/customers/{id}` |  |
| DELETE | `/api/v1/customers/{id}` |  |

## CustomerTrainings

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/customers/{customerId}/trainings` |  |

## Dashboard

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/dashboard/executive` |  |
| GET | `/api/v1/dashboard/sales` |  |
| GET | `/api/v1/dashboard/marketing` |  |

## DeliveryDashboard

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/dashboard/delivery` |  |

## Departments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/departments` |  |
| POST | `/api/v1/departments` |  |
| GET | `/api/v1/departments/{id}` |  |
| PUT | `/api/v1/departments/{id}` |  |
| DELETE | `/api/v1/departments/{id}` |  |

## DiscoveryCampaigns

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/discovery/campaigns` |  |
| POST | `/api/v1/discovery/campaigns` |  |
| GET | `/api/v1/discovery/campaigns/{id}` |  |
| PUT | `/api/v1/discovery/campaigns/{id}` |  |
| POST | `/api/v1/discovery/campaigns/{id}/run` |  |
| POST | `/api/v1/discovery/campaigns/{id}/pause` |  |

## DiscoveryResults

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/discovery/results` |  |
| GET | `/api/v1/discovery/results/{id}` |  |
| POST | `/api/v1/discovery/results/{id}/approve` |  |
| POST | `/api/v1/discovery/results/{id}/reject` |  |

## DiscoverySources

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/discovery/sources` |  |
| PUT | `/api/v1/discovery/sources/{code}` |  |

## Files

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/files` |  |
| GET | `/api/v1/files` |  |
| GET | `/api/v1/files/{id}` |  |
| DELETE | `/api/v1/files/{id}` |  |
| GET | `/api/v1/files/{id}/download` |  |

## Holidays

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/settings/holidays` |  |
| POST | `/api/v1/settings/holidays` |  |
| GET | `/api/v1/settings/holidays/{id}` |  |
| PUT | `/api/v1/settings/holidays/{id}` |  |
| DELETE | `/api/v1/settings/holidays/{id}` |  |

## IntegrationAdmin

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/integration/applications` |  |
| GET | `/api/v1/integration/applications/{id}` |  |
| PUT | `/api/v1/integration/applications/{id}` |  |
| POST | `/api/v1/integration/applications/{id}/rotate-key` |  |
| POST | `/api/v1/integration/applications/{id}/rotate-callback-secret` |  |
| GET | `/api/v1/integration/requests` |  |
| GET | `/api/v1/integration/requests/{id}` |  |
| GET | `/api/v1/integration/sync-logs` |  |
| POST | `/api/v1/integration/sync-logs/{id}/retry` |  |
| GET | `/api/v1/integration/webhook-events` |  |

## IntegrationPublic

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/integration/v1/ping` |  |
| POST | `/api/integration/v1/{kind}` |  |
| POST | `/api/integration/v1/webhook/events` |  |

## KnowledgeBase

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/kb` |  |
| POST | `/api/v1/kb` |  |
| GET | `/api/v1/kb/{id}` |  |
| PUT | `/api/v1/kb/{id}` |  |
| DELETE | `/api/v1/kb/{id}` |  |

## Leads

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/leads` |  |
| POST | `/api/v1/leads` |  |
| GET | `/api/v1/leads/{id}` |  |
| PUT | `/api/v1/leads/{id}` |  |
| DELETE | `/api/v1/leads/{id}` |  |
| POST | `/api/v1/leads/{id}/assign` |  |
| POST | `/api/v1/leads/{id}/status` |  |
| POST | `/api/v1/leads/{id}/rescore` |  |
| GET | `/api/v1/leads/{id}/duplicates` |  |
| POST | `/api/v1/leads/{id}/convert` |  |
| POST | `/api/v1/leads/import` |  |
| GET | `/api/v1/leads/import-template` |  |

## MarketingTags

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/marketing/tags` |  |
| POST | `/api/v1/marketing/tags` |  |
| GET | `/api/v1/marketing/tags/{entityType}/{entityId}` |  |
| POST | `/api/v1/marketing/tags/remove` |  |

## MessageLogs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/message-logs` |  |

## MessageTemplates

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/message-templates` |  |
| POST | `/api/v1/message-templates` |  |
| GET | `/api/v1/message-templates/{id}` |  |
| PUT | `/api/v1/message-templates/{id}` |  |
| DELETE | `/api/v1/message-templates/{id}` |  |
| POST | `/api/v1/message-templates/{id}/preview` |  |

## MessagingProviders

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/messaging/providers` |  |
| PUT | `/api/v1/messaging/providers/{channel}` |  |
| POST | `/api/v1/messaging/providers/{channel}/test` |  |

## Notifications

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/notifications` |  |
| GET | `/api/v1/notifications/unread-count` |  |
| POST | `/api/v1/notifications/{id}/read` |  |
| POST | `/api/v1/notifications/read-all` |  |

## Opportunities

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/opportunities` |  |
| POST | `/api/v1/opportunities` |  |
| GET | `/api/v1/opportunities/pipeline` |  |
| GET | `/api/v1/opportunities/{id}` |  |
| PUT | `/api/v1/opportunities/{id}` |  |
| DELETE | `/api/v1/opportunities/{id}` |  |
| POST | `/api/v1/opportunities/{id}/stage` |  |

## Payments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/payments` |  |
| POST | `/api/v1/payments` |  |
| GET | `/api/v1/payments/{id}` |  |
| POST | `/api/v1/payments/{id}/confirm` |  |
| POST | `/api/v1/payments/{id}/reject` |  |
| POST | `/api/v1/payments/{id}/refunds` |  |
| GET | `/api/v1/payments/refunds` |  |
| GET | `/api/v1/payments/refunds/{refundId}` |  |
| POST | `/api/v1/payments/refunds/{refundId}/approve` |  |
| POST | `/api/v1/payments/refunds/{refundId}/reject` |  |
| POST | `/api/v1/payments/refunds/{refundId}/cancel` |  |
| GET | `/api/v1/payments/bank-transactions` |  |
| POST | `/api/v1/payments/bank-transactions/{id}/match` |  |
| POST | `/api/v1/payments/bank-transactions/{id}/ignore` |  |

## Portal

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/dashboard` |  |
| GET | `/api/v1/portal/projects` |  |
| GET | `/api/v1/portal/projects/{id}` |  |
| GET | `/api/v1/portal/projects/{id}/gantt` |  |
| GET | `/api/v1/portal/projects/{id}/comments` |  |
| POST | `/api/v1/portal/projects/{id}/comments` |  |
| GET | `/api/v1/portal/projects/{id}/mentionable` |  |
| GET | `/api/v1/portal/projects/{id}/data-submissions` |  |
| POST | `/api/v1/portal/projects/{id}/data-submissions` |  |
| GET | `/api/v1/portal/projects/{id}/data-submissions/{submissionId}/history` |  |
| POST | `/api/v1/portal/projects/{id}/data-submissions/{submissionId}/resubmit` |  |
| POST | `/api/v1/portal/projects/{id}/approvals/{approvalId}/respond` |  |
| GET | `/api/v1/portal/tickets` |  |
| POST | `/api/v1/portal/tickets` |  |
| GET | `/api/v1/portal/tickets/{id}` |  |
| GET | `/api/v1/portal/tickets/{id}/mentionable` |  |
| POST | `/api/v1/portal/tickets/{id}/comments` |  |
| POST | `/api/v1/portal/tickets/{id}/confirm` |  |
| POST | `/api/v1/portal/tickets/{id}/rating` |  |
| GET | `/api/v1/portal/kb` |  |
| GET | `/api/v1/portal/kb/{id}` |  |

## PortalMeetings

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/projects/{projectId}/meetings` |  |
| GET | `/api/v1/portal/meetings/upcoming` |  |

## PortalOverview

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/dashboard/projects` |  |

## PortalProjectDocuments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/projects/{projectId}/documents` |  |

## PriceLists

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/price-lists` |  |
| POST | `/api/v1/price-lists` |  |
| GET | `/api/v1/price-lists/{id}` |  |
| PUT | `/api/v1/price-lists/{id}` |  |
| GET | `/api/v1/price-lists/lookup` |  |
| PUT | `/api/v1/price-lists/{id}/items` |  |

## ProductModules

| Method | Path | Mô tả |
|---|---|---|
| PUT | `/api/v1/product-modules/{id}` |  |
| DELETE | `/api/v1/product-modules/{id}` |  |

## Products

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/products` |  |
| POST | `/api/v1/products` |  |
| GET | `/api/v1/products/{id}` |  |
| PUT | `/api/v1/products/{id}` |  |
| DELETE | `/api/v1/products/{id}` |  |
| POST | `/api/v1/products/{id}/modules` |  |

## ProjectDocuments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{projectId}/documents` |  |
| POST | `/api/v1/projects/{projectId}/documents` |  |
| PUT | `/api/v1/projects/{projectId}/documents/{fileId}` |  |
| POST | `/api/v1/projects/{projectId}/documents/{fileId}/share` |  |
| GET | `/api/v1/projects/{projectId}/documents/{fileId}/versions` |  |

## ProjectMeetings

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{projectId}/meetings` |  |
| POST | `/api/v1/projects/{projectId}/meetings` |  |
| GET | `/api/v1/projects/{projectId}/meetings/{meetingId}` |  |
| PUT | `/api/v1/projects/{projectId}/meetings/{meetingId}` |  |
| POST | `/api/v1/projects/{projectId}/meetings/{meetingId}/complete` |  |
| POST | `/api/v1/projects/{projectId}/meetings/{meetingId}/cancel` |  |

## ProjectPlanning

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{id}/tasks/{taskId}/history` |  |
| GET | `/api/v1/projects/checklist-templates/{templateId}` |  |
| PUT | `/api/v1/projects/checklist-templates/{templateId}` |  |
| DELETE | `/api/v1/projects/checklist-templates/{templateId}` |  |

## Projects

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects` |  |
| POST | `/api/v1/projects` |  |
| GET | `/api/v1/projects/{id}` |  |
| PUT | `/api/v1/projects/{id}` |  |
| POST | `/api/v1/projects/from-contract/{contractId}` |  |
| POST | `/api/v1/projects/{id}/status` |  |
| POST | `/api/v1/projects/{id}/baseline` |  |
| POST | `/api/v1/projects/{id}/members` |  |
| DELETE | `/api/v1/projects/{id}/members/{userId}` |  |
| GET | `/api/v1/projects/{id}/tasks` |  |
| POST | `/api/v1/projects/{id}/tasks` |  |
| PUT | `/api/v1/projects/{id}/tasks/{taskId}` |  |
| DELETE | `/api/v1/projects/{id}/tasks/{taskId}` |  |
| POST | `/api/v1/projects/{id}/tasks/{taskId}/progress` |  |
| POST | `/api/v1/projects/{id}/dependencies` |  |
| DELETE | `/api/v1/projects/{id}/dependencies/{predecessorId}/{successorId}` |  |
| GET | `/api/v1/projects/{id}/gantt` |  |
| GET | `/api/v1/projects/{id}/comments` |  |
| POST | `/api/v1/projects/{id}/comments` |  |
| GET | `/api/v1/projects/{id}/mentionable` |  |
| POST | `/api/v1/projects/{id}/approvals` |  |
| POST | `/api/v1/projects/{id}/approvals/{approvalId}/cancel` |  |
| GET | `/api/v1/projects/{id}/data-submissions` |  |
| POST | `/api/v1/projects/{id}/data-submissions` |  |
| GET | `/api/v1/projects/{id}/data-submissions/{submissionId}/history` |  |
| POST | `/api/v1/projects/{id}/data-submissions/{submissionId}/review` |  |
| GET | `/api/v1/projects/staff-suggestions` |  |
| GET | `/api/v1/projects/checklist-templates` |  |
| POST | `/api/v1/projects/checklist-templates` |  |

## PublicUnsubscribe

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/public/unsubscribe` |  |
| POST | `/api/public/unsubscribe` |  |

## Quotations

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/quotations` |  |
| POST | `/api/v1/quotations` |  |
| GET | `/api/v1/quotations/{id}` |  |
| PUT | `/api/v1/quotations/{id}` |  |
| POST | `/api/v1/quotations/{id}/submit` |  |
| POST | `/api/v1/quotations/{id}/approve` |  |
| POST | `/api/v1/quotations/{id}/reject` |  |
| POST | `/api/v1/quotations/{id}/send` |  |
| POST | `/api/v1/quotations/{id}/accept` |  |
| POST | `/api/v1/quotations/{id}/decline` |  |
| POST | `/api/v1/quotations/{id}/new-version` |  |
| GET | `/api/v1/quotations/{id}/pdf` |  |

## Receivables

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/receivables` |  |

## Reports

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/reports/receivables` |  |
| GET | `/api/v1/reports/{name}` |  |

## Roles

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/roles` |  |
| POST | `/api/v1/roles` |  |
| GET | `/api/v1/roles/{id}` |  |
| PUT | `/api/v1/roles/{id}` |  |
| DELETE | `/api/v1/roles/{id}` |  |
| PUT | `/api/v1/roles/{id}/permissions` |  |
| GET | `/api/v1/permissions` |  |

## Segments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/marketing/segments/meta` |  |
| GET | `/api/v1/marketing/segments` |  |
| POST | `/api/v1/marketing/segments` |  |
| GET | `/api/v1/marketing/segments/{id}` |  |
| PUT | `/api/v1/marketing/segments/{id}` |  |
| DELETE | `/api/v1/marketing/segments/{id}` |  |
| POST | `/api/v1/marketing/segments/preview` |  |
| POST | `/api/v1/marketing/segments/{id}/preview` |  |

## SlaPolicies

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/sla-policies` |  |
| POST | `/api/v1/sla-policies` |  |
| PUT | `/api/v1/sla-policies/{id}` |  |
| POST | `/api/v1/sla-policies/scan` |  |

## Tasks

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/tasks` |  |
| POST | `/api/v1/tasks` |  |
| GET | `/api/v1/tasks/{id}` |  |
| PUT | `/api/v1/tasks/{id}` |  |
| DELETE | `/api/v1/tasks/{id}` |  |
| POST | `/api/v1/tasks/{id}/complete` |  |
| POST | `/api/v1/tasks/{id}/status` |  |

## Tickets

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/tickets` |  |
| POST | `/api/v1/tickets` |  |
| GET | `/api/v1/tickets/{id}` |  |
| PUT | `/api/v1/tickets/{id}` |  |
| POST | `/api/v1/tickets/{id}/assign` |  |
| POST | `/api/v1/tickets/{id}/status` |  |
| GET | `/api/v1/tickets/{id}/mentionable` |  |
| POST | `/api/v1/tickets/{id}/comments` |  |
| POST | `/api/v1/tickets/{id}/scope` |  |
| POST | `/api/v1/tickets/{id}/change-request` |  |
| POST | `/api/v1/tickets/{id}/project-task` |  |

## Unsubscribes

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/unsubscribes` |  |
| POST | `/api/v1/unsubscribes` |  |
| DELETE | `/api/v1/unsubscribes/{id}` |  |

## Users

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/users` |  |
| POST | `/api/v1/users` |  |
| GET | `/api/v1/users/{id}` |  |
| PUT | `/api/v1/users/{id}` |  |
| DELETE | `/api/v1/users/{id}` |  |
| PUT | `/api/v1/users/{id}/roles` |  |
| PUT | `/api/v1/users/{id}/active` |  |
| POST | `/api/v1/users/{id}/reset-password` |  |
| POST | `/api/v1/users/{id}/reset-2fa` |  |
| GET | `/api/v1/users/{id}/skills` |  |
| PUT | `/api/v1/users/{id}/skills` |  |
| GET | `/api/v1/skills/search` |  |

## WorkflowExecutions

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/workflow-executions` |  |
| GET | `/api/v1/workflow-executions/{id}` |  |
| POST | `/api/v1/workflow-executions/{id}/cancel` |  |

## Workflows

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/workflows` |  |
| POST | `/api/v1/workflows` |  |
| GET | `/api/v1/workflows/{id}` |  |
| PUT | `/api/v1/workflows/{id}` |  |
| DELETE | `/api/v1/workflows/{id}` |  |
| GET | `/api/v1/workflows/{id}/versions` |  |
| POST | `/api/v1/workflows/{id}/activate` |  |
| POST | `/api/v1/workflows/{id}/pause` |  |
| POST | `/api/v1/workflows/{id}/test-run` |  |

## QuotationShare

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/quotations/email-templates` |  |
| POST | `/api/v1/quotations/{id}/email` |  |
| POST | `/api/v1/quotations/{id}/links` |  |
| POST | `/api/v1/quotations/{id}/links/{linkId}/revoke` |  |
| GET | `/api/v1/quotations/{id}/tracking` |  |

## PublicQuotation

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/public/quotations/view` |  |
| GET | `/api/public/quotations/pdf` |  |

## ContractDocuments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contracts/esign/status` |  |
| GET | `/api/v1/contracts/{id}/esign` |  |
| POST | `/api/v1/contracts/{id}/esign` |  |
| POST | `/api/v1/contracts/{id}/esign/{requestId}/refresh` |  |
| GET | `/api/v1/contracts/{id}/appendices` |  |
| POST | `/api/v1/contracts/{id}/appendices` |  |
| GET | `/api/v1/contract-appendices/{appendixId}` |  |
| PUT | `/api/v1/contract-appendices/{appendixId}` |  |
| POST | `/api/v1/contract-appendices/{appendixId}/submit` |  |
| POST | `/api/v1/contract-appendices/{appendixId}/approve` |  |
| POST | `/api/v1/contract-appendices/{appendixId}/reject` |  |
| POST | `/api/v1/contract-appendices/{appendixId}/cancel` |  |

## ESignCallback

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/integration/v1/esign/callback` |  |

## PaymentProofs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/payment-proofs` |  |
| GET | `/api/v1/payment-proofs/{id}` |  |
| POST | `/api/v1/payment-proofs/{id}/record` |  |
| POST | `/api/v1/payment-proofs/{id}/reject` |  |

## PortalPaymentProofs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/payment-proofs` |  |
| POST | `/api/v1/portal/payment-proofs` |  |

## BankStatements

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/payments/bank-statements/preview` |  |
| POST | `/api/v1/payments/bank-statements/import` |  |
| GET | `/api/v1/payments/bank-statements` |  |
| GET | `/api/v1/payments/bank-transactions/{id}/suggestions` |  |

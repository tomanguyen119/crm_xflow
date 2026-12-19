# API DOCUMENTATION — xFlow AI CRM

> Danh mục endpoint được **sinh từ OpenAPI của API đang chạy** (`/swagger/v1/swagger.json`, bật bằng `Swagger:Enabled=true` hoặc môi trường Development; chạy lại `tools/gen-api-doc.py`). Tổng cộng **625 endpoint** trong 113 nhóm.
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
| GET | `/api/v1/activities/{id}` |  |
| PUT | `/api/v1/activities/{id}` |  |
| DELETE | `/api/v1/activities/{id}` |  |
| POST | `/api/v1/activities/{id}/complete` |  |
| POST | `/api/v1/activities/{id}/cancel` |  |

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

## AiKnowledgeSources

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/ai/knowledge-sources` |  |
| POST | `/api/v1/ai/knowledge-sources` |  |
| GET | `/api/v1/ai/knowledge-sources/{id}` |  |
| PUT | `/api/v1/ai/knowledge-sources/{id}` |  |
| DELETE | `/api/v1/ai/knowledge-sources/{id}` |  |
| GET | `/api/v1/ai/knowledge-sources/search` |  |

## AnalyticsReports

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/reports/analytics/marketing` |  |
| GET | `/api/v1/reports/analytics/projects` |  |
| GET | `/api/v1/reports/analytics/tickets` |  |
| GET | `/api/v1/reports/analytics/renewals` |  |
| GET | `/api/v1/reports/analytics/marketing/drill` |  |
| GET | `/api/v1/reports/analytics/projects/drill` |  |
| GET | `/api/v1/reports/analytics/tickets/drill` |  |
| GET | `/api/v1/reports/analytics/renewals/drill` |  |

## AppendixList

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contract-appendices` |  |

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

## BankStatements

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/payments/bank-statements/preview` |  |
| POST | `/api/v1/payments/bank-statements/import` |  |
| GET | `/api/v1/payments/bank-statements` |  |
| GET | `/api/v1/payments/bank-transactions/{id}/suggestions` |  |

## BankWebhook

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/integration/v1/payments/bank-webhook` |  |

## Bugs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/bugs` |  |
| POST | `/api/v1/bugs` |  |
| GET | `/api/v1/bugs/{id}` |  |
| PUT | `/api/v1/bugs/{id}` |  |
| POST | `/api/v1/bugs/{id}/status` |  |
| POST | `/api/v1/bugs/{id}/assign` |  |
| POST | `/api/v1/bugs/{id}/tickets` |  |
| DELETE | `/api/v1/bugs/{id}/tickets/{ticketId}` |  |
| GET | `/api/v1/tickets/{id}/bugs` |  |
| POST | `/api/v1/tickets/{id}/bug` |  |

## CampaignNodes

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/workflows/{id}/node-stats` |  |
| GET | `/api/v1/workflows/{id}/node-stats/{nodeId}/recipients` |  |
| POST | `/api/v1/reply-waits/{id}/mark-replied` |  |
| GET | `/api/v1/message-replies` |  |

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

## ContactReminderPreferences

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contacts/{id}/reminder-preferences` |  |
| PUT | `/api/v1/contacts/{id}/reminder-preferences` |  |

## Contacts

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contacts` |  |
| POST | `/api/v1/contacts` |  |
| GET | `/api/v1/contacts/{id}` |  |
| PUT | `/api/v1/contacts/{id}` |  |
| DELETE | `/api/v1/contacts/{id}` |  |

## ContractAcceptance

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contracts/{id}/acceptance` |  |
| POST | `/api/v1/contracts/{id}/acceptance` |  |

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

## CustomerAddresses

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/customers/{customerId}/addresses` |  |
| POST | `/api/v1/customers/{customerId}/addresses` |  |
| PUT | `/api/v1/customers/{customerId}/addresses/{id}` |  |
| DELETE | `/api/v1/customers/{customerId}/addresses/{id}` |  |

## Customers

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/customers` |  |
| POST | `/api/v1/customers` |  |
| GET | `/api/v1/customers/{id}` |  |
| PUT | `/api/v1/customers/{id}` |  |
| DELETE | `/api/v1/customers/{id}` |  |

## CustomerSuccess

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/customer-success/customers/{customerId}/360` |  |
| GET | `/api/v1/customer-success/customers/{customerId}/installed-products` |  |
| PUT | `/api/v1/customer-success/installed-products/{id}/usage` |  |
| GET | `/api/v1/customer-success/customers/{customerId}/health` |  |
| POST | `/api/v1/customer-success/customers/{customerId}/health/recompute` |  |
| POST | `/api/v1/customer-success/health/recompute` |  |
| GET | `/api/v1/customer-success/health` |  |
| GET | `/api/v1/customer-success/health/summary` |  |
| GET | `/api/v1/customer-success/settings` |  |
| PUT | `/api/v1/customer-success/settings` |  |
| GET | `/api/v1/customer-success/upsell` |  |
| POST | `/api/v1/customer-success/upsell/opportunities` |  |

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

## DashboardExport

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/dashboard/drill` |  |
| GET | `/api/v1/dashboard/{name}/export` |  |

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

## DiscoveryImports

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/discovery/imports/preview` |  |
| POST | `/api/v1/discovery/imports` |  |
| GET | `/api/v1/discovery/imports` |  |

## DiscoveryResearch

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/discovery/results/{id}/research` |  |

## DiscoveryResults

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/discovery/results` |  |
| GET | `/api/v1/discovery/results/{id}` |  |
| POST | `/api/v1/discovery/results/{id}/approve` |  |
| POST | `/api/v1/discovery/results/{id}/reject` |  |

## DiscoverySourceOps

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/discovery/sources/{code}/test` |  |
| GET | `/api/v1/discovery/sources/{code}/stats` |  |
| GET | `/api/v1/discovery/sources/{code}/logs` |  |

## DiscoverySources

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/discovery/sources` |  |
| PUT | `/api/v1/discovery/sources/{code}` |  |

## EmailEventsWebhook

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/public/email-events/sendgrid` |  |
| POST | `/api/public/email-events/ses` |  |
| POST | `/api/public/email-events/mailgun` |  |

## EmailPlatform

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/email/providers` |  |
| GET | `/api/v1/email/domains` |  |
| POST | `/api/v1/email/domains` |  |
| GET | `/api/v1/email/domains/{id}` |  |
| PUT | `/api/v1/email/domains/{id}` |  |
| DELETE | `/api/v1/email/domains/{id}` |  |
| POST | `/api/v1/email/domains/{id}/default` |  |
| POST | `/api/v1/email/domains/{id}/sync` |  |
| POST | `/api/v1/email/domains/{id}/check` |  |
| POST | `/api/v1/email/domains/{id}/test-send` |  |
| GET | `/api/v1/email/suppressions` |  |
| POST | `/api/v1/email/suppressions` |  |
| POST | `/api/v1/email/suppressions/{id}/remove` |  |
| GET | `/api/v1/email/soft-bounces` |  |
| GET | `/api/v1/email/bounce-policy` |  |
| PUT | `/api/v1/email/bounce-policy` |  |
| GET | `/api/v1/email/events` |  |
| GET | `/api/v1/email/merge-fields` |  |
| POST | `/api/v1/email/designer/render` |  |
| GET | `/api/v1/email/ai/status` |  |
| POST | `/api/v1/email/ai/compose` |  |
| POST | `/api/v1/email/templates/{id}/test-send` |  |

## ESignCallback

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/integration/v1/esign/callback` |  |

## Files

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/files` |  |
| GET | `/api/v1/files` |  |
| GET | `/api/v1/files/{id}` |  |
| DELETE | `/api/v1/files/{id}` |  |
| GET | `/api/v1/files/{id}/download` |  |

## GlobalSearch

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/search` |  |

## Holidays

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/settings/holidays` |  |
| POST | `/api/v1/settings/holidays` |  |
| GET | `/api/v1/settings/holidays/{id}` |  |
| PUT | `/api/v1/settings/holidays/{id}` |  |
| DELETE | `/api/v1/settings/holidays/{id}` |  |

## Integration · Administration

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/integration/applications` |  |
| POST | `/api/v1/integration/applications` |  |
| GET | `/api/v1/integration/applications/{id}` |  |
| PUT | `/api/v1/integration/applications/{id}` |  |
| POST | `/api/v1/integration/applications/{id}/rotate-key` |  |
| GET | `/api/v1/integration/applications/{id}/keys` |  |
| POST | `/api/v1/integration/applications/{id}/keys/{keyId}/revoke` |  |
| GET | `/api/v1/integration/applications/{id}/subscriptions` |  |
| POST | `/api/v1/integration/applications/{id}/subscriptions` |  |
| PUT | `/api/v1/integration/applications/{id}/subscriptions/{subId}` |  |
| POST | `/api/v1/integration/applications/{id}/subscriptions/{subId}/rotate-secret` |  |
| POST | `/api/v1/integration/applications/{id}/subscriptions/{subId}/test` |  |
| POST | `/api/v1/integration/sync-logs/{id}/redeliver` |  |
| GET | `/api/v1/integration/catalog` |  |
| POST | `/api/v1/integration/applications/{id}/rotate-callback-secret` |  |
| GET | `/api/v1/integration/requests` |  |
| GET | `/api/v1/integration/requests/{id}` |  |
| GET | `/api/v1/integration/sync-logs` |  |
| POST | `/api/v1/integration/sync-logs/{id}/retry` |  |
| GET | `/api/v1/integration/webhook-events` |  |
| GET | `/api/v1/integration/applications/{id}/oauth` |  |
| POST | `/api/v1/integration/applications/{id}/oauth/revoke-tokens` |  |

## Integration · Licence activations

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/licenses` |  |
| POST | `/api/v1/licenses` |  |
| GET | `/api/v1/licenses/{id}` |  |
| POST | `/api/v1/licenses/{id}/reveal` |  |
| POST | `/api/v1/licenses/{id}/suspend` |  |
| POST | `/api/v1/licenses/{id}/reinstate` |  |
| POST | `/api/v1/licenses/{id}/revoke` |  |
| POST | `/api/v1/licenses/{id}/reset` |  |

## Integration · Public website API

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/integration/v1/oauth/token` |  |
| GET | `/api/integration/v1/ping` |  |
| POST | `/api/integration/v1/{kind}` |  |
| POST | `/api/integration/v1/webhook/events` |  |
| GET | `/api/integration/v1/customers/status` |  |
| POST | `/api/integration/v1/licenses/activate` |  |
| POST | `/api/integration/v1/licenses/verify` |  |
| POST | `/api/integration/v1/usage` |  |

## Integration · Trials

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/trials` |  |
| POST | `/api/v1/trials` |  |
| GET | `/api/v1/trials/{id}` |  |
| POST | `/api/v1/trials/{id}/activate` |  |
| POST | `/api/v1/trials/{id}/extend` |  |
| POST | `/api/v1/trials/{id}/convert` |  |
| POST | `/api/v1/trials/{id}/cancel` |  |

## KnowledgeBase

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/kb` |  |
| POST | `/api/v1/kb` |  |
| GET | `/api/v1/kb/{id}` |  |
| PUT | `/api/v1/kb/{id}` |  |
| DELETE | `/api/v1/kb/{id}` |  |

## LeadAssignmentRules

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/lead-assignment-rules` |  |
| POST | `/api/v1/lead-assignment-rules` |  |
| GET | `/api/v1/lead-assignment-rules/{id}` |  |
| PUT | `/api/v1/lead-assignment-rules/{id}` |  |
| DELETE | `/api/v1/lead-assignment-rules/{id}` |  |
| POST | `/api/v1/lead-assignment-rules/test` |  |

## LeadCompanyCheck

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/v1/leads/{id}/company-check` |  |

## LeadEnrichment

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/leads/{id}/enrichment` |  |
| GET | `/api/v1/leads/{id}/merge-candidates` |  |
| POST | `/api/v1/leads/{id}/merge` |  |

## LeadNurture

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/leads/{leadId}/nurture` |  |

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

## MessageRepliesIntegration

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/integration/v1/message-replies` |  |

## MessageTemplates

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/message-templates` |  |
| POST | `/api/v1/message-templates` |  |
| GET | `/api/v1/message-templates/{id}` |  |
| PUT | `/api/v1/message-templates/{id}` |  |
| DELETE | `/api/v1/message-templates/{id}` |  |
| POST | `/api/v1/message-templates/{id}/preview` |  |

## MessagingAutomation

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/messaging/sms/providers` |  |
| PUT | `/api/v1/messaging/sms/providers/active` |  |
| GET | `/api/v1/messaging/zalo/notice-workflows` |  |

## MessagingCallbacks

| Method | Path | Mô tả |
|---|---|---|
| POST | `/api/public/messaging/zalo/webhook` |  |
| POST | `/api/public/messaging/speedsms/callback` |  |
| GET | `/api/public/messaging/esms/callback` |  |
| POST | `/api/public/messaging/esms/callback` |  |

## MessagingProviders

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/messaging/providers` |  |
| PUT | `/api/v1/messaging/providers/{channel}` |  |
| POST | `/api/v1/messaging/providers/{channel}/test` |  |

## ModuleCatalog

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/product-modules` |  |

## MySessions

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/auth/sessions` |  |
| DELETE | `/api/v1/auth/sessions/{sessionId}` |  |
| POST | `/api/v1/auth/sessions/revoke-others` |  |

## NotificationCenter

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/notifications/history` |  |
| GET | `/api/v1/notifications/types` |  |
| POST | `/api/v1/notifications/{id}/unread` |  |
| POST | `/api/v1/notifications/history/read-all` |  |
| GET | `/api/v1/notifications/preferences` |  |
| PUT | `/api/v1/notifications/preferences` |  |

## Notifications

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/notifications` |  |
| GET | `/api/v1/notifications/unread-count` |  |
| POST | `/api/v1/notifications/{id}/read` |  |
| POST | `/api/v1/notifications/read-all` |  |

## NurtureEnrollments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/marketing/nurture-enrollments/{id}` |  |
| POST | `/api/v1/marketing/nurture-enrollments/{id}/exit` |  |
| POST | `/api/v1/marketing/nurture-enrollments/{id}/replied` |  |

## NurtureSequences

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/marketing/nurture-sequences` |  |
| POST | `/api/v1/marketing/nurture-sequences` |  |
| GET | `/api/v1/marketing/nurture-sequences/{id}` |  |
| PUT | `/api/v1/marketing/nurture-sequences/{id}` |  |
| DELETE | `/api/v1/marketing/nurture-sequences/{id}` |  |
| POST | `/api/v1/marketing/nurture-sequences/{id}/activate` |  |
| POST | `/api/v1/marketing/nurture-sequences/{id}/pause` |  |
| POST | `/api/v1/marketing/nurture-sequences/{id}/archive` |  |
| GET | `/api/v1/marketing/nurture-sequences/{id}/stats` |  |
| GET | `/api/v1/marketing/nurture-sequences/{id}/enrollments` |  |
| POST | `/api/v1/marketing/nurture-sequences/{id}/enroll` |  |

## NurtureTracking

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/public/nurture/c/{token}` |  |
| GET | `/api/public/nurture/o/{token}` |  |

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

## PaymentProofs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/payment-proofs` |  |
| GET | `/api/v1/payment-proofs/{id}` |  |
| POST | `/api/v1/payment-proofs/{id}/record` |  |
| POST | `/api/v1/payment-proofs/{id}/reject` |  |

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

## PortalApprovalHistory

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/projects/{projectId}/approvals/{approvalId}/history` |  |

## PortalMeetings

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/projects/{projectId}/meetings` |  |
| GET | `/api/v1/portal/meetings/upcoming` |  |

## PortalOverview

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/dashboard/projects` |  |

## PortalPaymentProofs

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/payment-proofs` |  |
| POST | `/api/v1/portal/payment-proofs` |  |

## PortalPhone

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/portal/phone` |  |
| POST | `/api/v1/portal/phone/otp` |  |
| POST | `/api/v1/portal/phone/verify` |  |
| PUT | `/api/v1/portal/phone/reminders` |  |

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

## ProductPackages

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/product-packages` |  |
| POST | `/api/v1/product-packages` |  |
| GET | `/api/v1/product-packages/{id}` |  |
| PUT | `/api/v1/product-packages/{id}` |  |
| DELETE | `/api/v1/product-packages/{id}` |  |
| GET | `/api/v1/product-packages/{id}/versions/{versionNo}` |  |
| POST | `/api/v1/product-packages/{id}/active` |  |

## Products

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/products` |  |
| POST | `/api/v1/products` |  |
| GET | `/api/v1/products/{id}` |  |
| PUT | `/api/v1/products/{id}` |  |
| DELETE | `/api/v1/products/{id}` |  |
| POST | `/api/v1/products/{id}/modules` |  |

## ProjectApprovalHistory

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{projectId}/approvals/{approvalId}/history` |  |
| POST | `/api/v1/projects/{projectId}/approvals/{approvalId}/remind` |  |
| POST | `/api/v1/projects/{projectId}/approvals/{approvalId}/re-request` |  |

## ProjectCosts

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{projectId}/costs` |  |
| POST | `/api/v1/projects/{projectId}/costs` |  |
| PUT | `/api/v1/projects/{projectId}/costs/{costId}` |  |
| DELETE | `/api/v1/projects/{projectId}/costs/{costId}` |  |

## ProjectDocumentFolders

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{projectId}/document-folders` |  |
| POST | `/api/v1/projects/{projectId}/document-folders` |  |
| PUT | `/api/v1/projects/{projectId}/document-folders/{folderId}` |  |
| DELETE | `/api/v1/projects/{projectId}/document-folders/{folderId}` |  |

## ProjectDocuments

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/projects/{projectId}/documents` |  |
| POST | `/api/v1/projects/{projectId}/documents` |  |
| PUT | `/api/v1/projects/{projectId}/documents/{fileId}` |  |
| POST | `/api/v1/projects/{projectId}/documents/{fileId}/share` |  |
| GET | `/api/v1/projects/{projectId}/documents/{fileId}/versions` |  |
| PUT | `/api/v1/projects/{projectId}/documents/{fileId}/access` |  |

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

## PublicQuotation

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/public/quotations/view` |  |
| GET | `/api/public/quotations/pdf` |  |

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

## QuotationShare

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/quotations/email-templates` |  |
| POST | `/api/v1/quotations/{id}/email` |  |
| POST | `/api/v1/quotations/{id}/links` |  |
| POST | `/api/v1/quotations/{id}/links/{linkId}/revoke` |  |
| GET | `/api/v1/quotations/{id}/tracking` |  |

## Receivables

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/receivables` |  |

## Renewals

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/renewals` |  |
| GET | `/api/v1/renewals/expiring` |  |
| GET | `/api/v1/renewals/{id}` |  |
| POST | `/api/v1/renewals/{id}/interactions` |  |
| POST | `/api/v1/renewals/{id}/status` |  |
| PUT | `/api/v1/renewals/{id}/owner` |  |
| POST | `/api/v1/renewals/{id}/quotation` |  |
| GET | `/api/v1/renewals/settings` |  |
| PUT | `/api/v1/renewals/settings` |  |
| GET | `/api/v1/renewals/settings/extension` |  |
| PUT | `/api/v1/renewals/settings/extension` |  |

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

## ServiceTerms

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/service-terms` |  |
| POST | `/api/v1/service-terms` |  |
| GET | `/api/v1/service-terms/{id}` |  |
| PUT | `/api/v1/service-terms/{id}` |  |
| POST | `/api/v1/service-terms/{id}/cancel` |  |
| POST | `/api/v1/service-terms/{id}/renewal-case` |  |

## SkillMatrix

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/skills/catalog` |  |
| POST | `/api/v1/skills/catalog` |  |
| PUT | `/api/v1/skills/catalog/{code}` |  |
| GET | `/api/v1/skills/matrix` |  |
| PUT | `/api/v1/skills/matrix/{userId}/{skillCode}` |  |

## SlaPolicies

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/sla-policies` |  |
| POST | `/api/v1/sla-policies` |  |
| PUT | `/api/v1/sla-policies/{id}` |  |
| POST | `/api/v1/sla-policies/scan` |  |

## SmsBudget

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/messaging/sms/budget` |  |
| PUT | `/api/v1/messaging/sms/budget` |  |
| GET | `/api/v1/messaging/sms/dashboard` |  |
| GET | `/api/v1/messaging/customer-reminders` |  |
| PUT | `/api/v1/messaging/customer-reminders` |  |
| POST | `/api/v1/messaging/customer-reminders/run` |  |

## SupportSla

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/contracts/{id}/support-package` |  |
| PUT | `/api/v1/contracts/{id}/support-package` |  |
| GET | `/api/v1/tickets/{id}/due-date-proposals` |  |
| POST | `/api/v1/tickets/{id}/due-date-proposals` |  |
| POST | `/api/v1/tickets/{id}/due-date-proposals/{proposalId}/record` |  |
| POST | `/api/v1/tickets/{id}/due-date-proposals/{proposalId}/withdraw` |  |
| GET | `/api/v1/portal/tickets/{id}/due-date-proposals` |  |
| POST | `/api/v1/portal/tickets/{id}/due-date-proposals/{proposalId}/respond` |  |
| POST | `/api/v1/tickets/{id}/opportunity` |  |
| GET | `/api/v1/tickets/{id}/conversions` |  |
| GET | `/api/v1/opportunities/{id}/source-tickets` |  |

## SystemSettingsOverview

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/settings/payments` |  |
| GET | `/api/v1/automation/settings` |  |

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

## UserSessions

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/users/{userId}/sessions` |  |
| DELETE | `/api/v1/users/{userId}/sessions/{sessionId}` |  |
| POST | `/api/v1/users/{userId}/sessions/revoke-all` |  |

## WebhookManagement

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/integration/webhook-subscriptions` |  |

## WorkflowExecutions

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/workflow-executions` |  |
| GET | `/api/v1/workflow-executions/{id}` |  |
| POST | `/api/v1/workflow-executions/{id}/cancel` |  |

## WorkflowExtensions

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/workflows/{id}/versions/{versionNo}` |  |
| POST | `/api/v1/workflows/{id}/versions/{versionNo}/rollback` |  |
| POST | `/api/v1/workflow-executions/{id}/rerun` |  |
| POST | `/api/v1/workflow-executions/rerun` |  |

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

## WorkspaceSettings

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/settings/reminders` |  |
| PUT | `/api/v1/settings/reminders` |  |
| GET | `/api/v1/settings/lead-scoring` |  |
| PUT | `/api/v1/settings/lead-scoring` |  |
| POST | `/api/v1/settings/lead-scoring/reset` |  |
| POST | `/api/v1/settings/lead-scoring/preview` |  |
| POST | `/api/v1/settings/lead-scoring/rescore` |  |
| GET | `/api/v1/settings/retention` |  |
| PUT | `/api/v1/settings/retention` |  |
| POST | `/api/v1/settings/retention/preview` |  |
| POST | `/api/v1/settings/retention/purge` |  |

## ZaloOa

| Method | Path | Mô tả |
|---|---|---|
| GET | `/api/v1/messaging/zalo/status` |  |
| POST | `/api/v1/messaging/zalo/connect` |  |
| POST | `/api/v1/messaging/zalo/oauth-callback` |  |
| POST | `/api/v1/messaging/zalo/refresh` |  |
| POST | `/api/v1/messaging/zalo/disconnect` |  |
| GET | `/api/v1/messaging/zalo/templates` |  |
| POST | `/api/v1/messaging/zalo/templates/sync` |  |
| GET | `/api/v1/messaging/zalo/templates/{id}` |  |
| GET | `/api/v1/messaging/zalo/templates/{id}/mappings` |  |
| POST | `/api/v1/messaging/zalo/templates/{id}/mappings` |  |
| GET | `/api/v1/messaging/zalo/inbound` |  |


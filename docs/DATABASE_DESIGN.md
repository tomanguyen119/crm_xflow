# DATABASE DESIGN — xFlow AI CRM

> Tài liệu này được **sinh tự động từ cơ sở dữ liệu thật** sau khi chạy toàn bộ migration (`backend/src/XFlow.Crm.Infrastructure/Database/Migrations`). Không chỉnh tay — chạy lại `tools/gen-db-doc.sh` khi schema thay đổi.

## Nguyên tắc thiết kế

- SQL Server 2014 trở lên (chạy chính thức trên SQL Server 2014, phát triển/CI trên 2022): không dùng hàm JSON, `STRING_AGG`, `STRING_SPLIT`, `CONCAT_WS`, `CREATE OR ALTER`… (kiểm tra bởi `SqlServer2014CompatibilityTests`, migration 1121b viết bằng C#); migration DbUp nhúng (journal `dbo.SchemaVersions`), chạy khi khởi động (`Database:MigrateOnStartup`). Dải số migration theo module: 0001–0099 nền tảng, 01xx identity, 02xx CRM, 03xx sales, 04xx integration, 05xx automation, 06xx marketing, 07xx reporting/discovery, 08xx delivery (dự án/hỗ trợ), 0900–0920 AI; sau đó số tăng dần theo gói mở rộng (09xx–10xx renewals, customer success, SLA, email/Zalo/SMS, integration hub…, 11xx vận hành/AI knowledge sources). Sơ đồ ER (Mermaid) mỗi schema sinh từ khoá ngoại thật.
- Khoá chính `BIGINT IDENTITY`; mã nghiệp vụ là cột tính toán PERSISTED (KH000001, LD0000001, DA000001, TK0000001…).
- Soft delete bằng `IsDeleted`; index lọc `WHERE IsDeleted = 0` cho truy vấn nóng.
- Kiểm soát đồng thời bằng `ROWVERSION` (API trả/nhận `rowVersion` base64).
- Trạng thái dùng `VARCHAR` + `CHECK` constraint; tiền tệ `DECIMAL(18,2)`; thời gian `DATETIME2(3)` UTC.
- Mọi thay đổi quan trọng ghi `core.AuditLogs`; sự kiện miền ghi cùng transaction vào outbox `wf.DomainEvents`.
- Bí mật (API key nhà cung cấp, secret tích hợp) mã hoá AES-256-GCM trước khi lưu; API key website chỉ lưu hash.

**Tổng số bảng:** 157 trong 12 schema. **View:** `sales.vReceivables`

## Ánh xạ bảng theo đặc tả (PHẦN XV) → triển khai

Danh sách bảng trong đặc tả là định hướng; bảng thực tế được chuẩn hoá lại (gộp bảng hoạt động dùng chung, tách phiên bản, dùng view cho số liệu tính toán).

### Integration

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| IntegrationSources | intg.IntegrationApplications | Mỗi website/đối tác là một ứng dụng tích hợp (Code, Website, ProductLine, DefaultOwnerUserId); lead ghi nguồn ở crm.Leads.SourceApplicationId/SourceWebsite |
| IntegrationApplications | intg.IntegrationApplications | scope, rate limit, IP allowlist, callback URL/secret, đồng bộ |
| IntegrationApiKeys | intg.IntegrationApiKeys | chỉ lưu hash + prefix; xoay vòng có thời gian chồng lấn |
| IntegrationRequests | intg.IntegrationRequests | mọi request vào (cả bị từ chối), idempotency key, payload đã lọc bí mật |
| IntegrationWebhookEvents | intg.WebhookEvents, intg.WebhookSubscriptions | webhook ra (sự kiện CRM → website), đăng ký theo sự kiện |
| IntegrationSyncLogs | intg.IntegrationSyncLogs | đồng bộ hai chiều, retry/dead-letter |

### Lead & Customer

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| Leads | crm.Leads |  |
| LeadSources | crm.Leads.SourceChannel / SourceApplicationId / SourceWebsite / LandingPage / Utm* | nguồn là thuộc tính của lead (không cần bảng riêng); báo cáo `leads-by-source` |
| LeadActivities | crm.Activities (EntityType = LEAD) | bảng hoạt động dùng chung cho lead / khách hàng / cơ hội / báo giá / hợp đồng |
| LeadScores | crm.Leads.Score / Grade / ScoreReasonsJson / ScoredAt, crm.LeadEnrichmentLogs | điểm hiện tại + lý do; lịch sử làm giàu dữ liệu |
| LeadCampaigns | crm.Leads.UtmCampaign, mkt.CampaignRecipients, mkt.NurtureEnrollments, discovery.Campaigns | lead từ chiến dịch quảng cáo / chăm sóc / tìm kiếm khách hàng |
| Customers | crm.Customers |  |
| CustomerContacts | crm.Contacts |  |
| CustomerAddresses | crm.Customers.Address / Province / Country | một địa chỉ giao dịch cho mỗi khách hàng doanh nghiệp |
| CustomerProducts | cs.CustomerProducts | sản phẩm/module khách đang dùng, hạn bảo trì |
| CustomerInteractions | crm.Activities, mkt.MessageDeliveryLogs, mkt.InboundMessages, mkt.MessageReplies | cuộc gọi/gặp/ghi chú + tin email/Zalo/SMS gửi và nhận |

### Marketing

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| MarketingCampaigns | mkt.Campaigns, mkt.CampaignVariants, mkt.CampaignLinks, mkt.CampaignEvents | A/B, tracking link, sự kiện mở/click |
| MarketingSegments | mkt.Segments | điều kiện phân khúc (JSON) |
| MarketingTemplates | mkt.MessageTemplates, mkt.ZnsTemplates | mẫu email (có DesignJson)/Zalo/SMS; mẫu ZNS đồng bộ từ Zalo |
| MarketingMessages | mkt.CampaignRecipients, mkt.MessageDeliveryLogs | mỗi người nhận của chiến dịch → một bản ghi gửi |
| EmailAccounts | core.Settings (messaging.email*), mkt.EmailSendingDomains, mkt.EmailDomainDnsRecords | cấu hình SMTP/SendGrid/SES/Mailgun (bí mật mã hoá) + tên miền gửi |
| ZaloAccounts | mkt.ZaloOaConnections, mkt.ZaloUsers, core.Settings (messaging.zalo) | OA kết nối OAuth, người theo dõi |
| SmsProviders | core.Settings (messaging.sms) | nhà cung cấp SMS + ngân sách |
| MessageDeliveryLogs | mkt.MessageDeliveryLogs, mkt.EmailProviderEvents, mkt.ProviderCallbacks |  |
| UnsubscribeRecords | mkt.UnsubscribeRecords, mkt.EmailSuppressions | huỷ đăng ký theo kênh + suppression bounce/complaint |

### Sales

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| Opportunities | crm.Opportunities |  |
| OpportunityActivities | crm.Activities (EntityType = OPPORTUNITY), crm.OpportunityStageHistory |  |
| Products | crm.Products, crm.ProductPackages, crm.ProductPackageVersions |  |
| ProductModules | crm.ProductModules, crm.ProductPackageVersionModules |  |
| PriceLists | crm.PriceLists, crm.PriceListItems |  |
| Quotations | sales.Quotations, sales.QuotationShareLinks, sales.QuotationViews, sales.QuotationEmails | phiên bản báo giá, link chia sẻ |
| QuotationDetails | sales.QuotationItems |  |
| Contracts | sales.Contracts, sales.ContractESignRequests, sales.ServiceTerms |  |
| ContractDetails | sales.ContractItems, sales.ContractAppendices, sales.ContractAppendixItems |  |
| ContractRenewals | sales.RenewalCases, sales.RenewalCaseLogs |  |
| PaymentSchedules | sales.PaymentSchedules |  |
| Payments | sales.Payments, sales.PaymentAllocations, sales.PaymentRefunds, sales.PaymentProofs, sales.BankTransactions |  |
| Receivables | view sales.vReceivables | công nợ tính từ lịch thanh toán − thanh toán đã xác nhận (không lưu trùng) |

### Project

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| Projects | prj.Projects |  |
| ProjectPhases | prj.ProjectPhases |  |
| ProjectTasks | prj.ProjectTasks, prj.ProjectTaskHistory |  |
| ProjectTaskDependencies | prj.ProjectTaskDependencies | FS/SS/FF/SF + độ trễ |
| ProjectMembers | prj.ProjectMembers |  |
| EmployeeSkills | sec.EmployeeSkills |  |
| ProjectDocuments | prj.ProjectDocuments (+ core.Files) | phân loại, phiên bản, chia sẻ cho khách |
| ProjectComments | prj.ProjectComments | nội bộ/khách hàng, mention |
| ProjectMilestones | prj.ProjectTasks.IsMilestone | mốc là công việc có IsMilestone = 1 |
| ProjectApprovals | prj.ProjectApprovals |  |
| ProjectUAT | prj.ProjectApprovals (ApprovalType = UAT / TEST_RESULT), prj.DataSubmissions |  |
| ProjectAcceptance | prj.ProjectApprovals (ApprovalType = ACCEPTANCE / HANDOVER), prj.ProjectDocuments (DocType = ACCEPTANCE) |  |

### Support

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| SupportTickets | sup.Tickets |  |
| TicketComments | sup.TicketComments |  |
| TicketAttachments | core.Files (EntityType = TICKET) | kho tệp dùng chung, quét virus |
| TicketAssignments | sup.Tickets.AssigneeUserId, sup.TicketHistory | người xử lý hiện tại + lịch sử phân công |
| TicketSLA | sup.SlaPolicies, sup.Tickets (…DueAt, …Breached), sup.TicketSlaAlerts, sup.SlaHolidayRecalculations |  |
| TicketHistory | sup.TicketHistory |  |
| ChangeRequests | sup.ChangeRequests |  |
| KnowledgeArticles | sup.KnowledgeArticles |  |

### Automation

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| AutomationWorkflows | wf.Workflows, wf.WorkflowVersions |  |
| AutomationNodes | wf.WorkflowVersions.DefinitionJson | các node/cạnh của workflow là JSON có phiên bản (thay đổi nguyên khối khi publish) |
| AutomationTriggers | wf.Workflows.TriggerEvent / TriggerConfigJson, wf.DomainEvents | sự kiện miền từ outbox kích hoạt workflow |
| AutomationExecutions | wf.WorkflowExecutions, wf.WorkflowActionResults |  |
| AutomationExecutionLogs | wf.WorkflowExecutionLogs |  |
| AutomationSchedules | wf.Workflows (TriggerEvent = schedule.fired, TriggerConfigJson cron), wf.ScheduledEventMarks, wf.WorkflowReminders |  |

### AI

| Đặc tả | Triển khai (schema.bảng / cột / view / cấu hình) | Ghi chú |
|---|---|---|
| AIAgents | mã nguồn (AgentTypes: SALES, MARKETING, PROJECT, SUPPORT, MANAGEMENT) + ai.Conversations.AgentType | agent là cấu hình trong code (prompt + bộ tool), không phải dữ liệu |
| AITasks | ai.AgentActions | hành động agent đề xuất, cần người xác nhận |
| AIExecutionLogs | ai.Messages, ai.ToolCalls, ai.UsageLedger | từng lượt, lời gọi tool, token/chi phí |
| AIConfigurations | core.Settings (ai, ai.agents) | khoá API (mã hoá), model, ngân sách token, chế độ kiểm chứng |
| AIKnowledgeSources | ai.KnowledgeSources | nguồn tri thức search_kb được dùng |

## Mục lục

- **ai** (7 bảng) — AI Agent Center: hội thoại, tin nhắn, lời gọi tool, hành động đề xuất (cần xác nhận), insight, sổ token, nguồn tri thức.
- **core** (9 bảng) — Dịch vụ dùng chung: audit log, thông báo, tệp đính kèm (quét virus), cấu hình (bí mật mã hoá AES-GCM).
- **crm** (19 bảng) — CRM: sản phẩm/module/bảng giá, khách hàng, người liên hệ, lead, cơ hội (12 giai đoạn), hoạt động, công việc.
- **cs** (4 bảng) — Customer success: sản phẩm khách đang dùng, điểm sức khoẻ khách hàng và lịch sử.
- **discovery** (6 bảng) — Tìm kiếm khách hàng tiềm năng (AI Lead Discovery): nguồn, chiến dịch, lần chạy, kết quả.
- **intg** (7 bảng) — Tích hợp website: ứng dụng tích hợp (API key/HMAC), nhật ký request, webhook, đồng bộ hai chiều.
- **mkt** (31 bảng) — Marketing: mẫu tin, nhật ký gửi, huỷ đăng ký, phân khúc, chiến dịch, người nhận, tracking, tag.
- **prj** (19 bảng) — Dự án triển khai: checklist mẫu, dự án, thành viên, giai đoạn, công việc (WBS), phụ thuộc, bình luận, phê duyệt, dữ liệu khách gửi.
- **sales** (21 bảng) — Bán hàng: báo giá (phiên bản), hợp đồng, lịch thanh toán, thanh toán, đối soát ngân hàng; view công nợ.
- **sec** (9 bảng) — Bảo mật & tổ chức: người dùng, phòng ban, vai trò, quyền, refresh token, kỹ năng nhân sự.
- **sup** (13 bảng) — Hỗ trợ: chính sách SLA, ticket, bình luận, lịch sử, yêu cầu thay đổi, kho tri thức.
- **wf** (12 bảng) — Automation: outbox sự kiện miền, workflow + phiên bản, thực thi, nhật ký thực thi.

## Schema `ai`

AI Agent Center: hội thoại, tin nhắn, lời gọi tool, hành động đề xuất (cần xác nhận), insight, sổ token, nguồn tri thức.

```mermaid
erDiagram
    ai_AgentActions {
        bigint Id PK
        bigint ConversationId FK
        bigint ToolCallId FK
        bigint ProposedBy FK
        bigint DecidedBy FK
    }
    ai_Conversations {
        bigint Id PK
        bigint UserId FK
    }
    ai_Insights {
        bigint Id PK
        bigint UserId FK
    }
    ai_KnowledgeSources {
        bigint Id PK
        bigint CreatedBy FK
        bigint UpdatedBy FK
    }
    ai_Messages {
        bigint Id PK
        bigint ConversationId FK
    }
    ai_ToolCalls {
        bigint Id PK
        bigint ConversationId FK
        bigint MessageId FK
    }
    ai_UsageLedger {
        bigint Id PK
        bigint UserId FK
    }
    ai_Conversations ||--o{ ai_AgentActions : "ConversationId"
    sec_Users |o--o{ ai_AgentActions : "DecidedBy"
    sec_Users ||--o{ ai_AgentActions : "ProposedBy"
    ai_ToolCalls |o--o{ ai_AgentActions : "ToolCallId"
    sec_Users ||--o{ ai_Conversations : "UserId"
    sec_Users ||--o{ ai_Insights : "UserId"
    sec_Users |o--o{ ai_KnowledgeSources : "CreatedBy"
    sec_Users |o--o{ ai_KnowledgeSources : "UpdatedBy"
    ai_Conversations ||--o{ ai_Messages : "ConversationId"
    ai_Conversations ||--o{ ai_ToolCalls : "ConversationId"
    ai_Messages ||--o{ ai_ToolCalls : "MessageId"
    sec_Users |o--o{ ai_UsageLedger : "UserId"
```

### ai.AgentActions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(10) | NOT NULL |  |  | computed |
| ConversationId | bigint | NOT NULL |  | ai.Conversations |  |
| ToolCallId | bigint | NULL |  | ai.ToolCalls |  |
| AgentType | varchar(20) | NOT NULL |  |  |  |
| ActionType | varchar(30) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| EntityType | varchar(30) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| EntityCode | nvarchar(50) | NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Reason | nvarchar(1000) | NULL |  |  |  |
| PayloadJson | nvarchar(max) | NOT NULL |  |  |  |
| ProposedBy | bigint | NOT NULL |  | sec.Users |  |
| DecidedBy | bigint | NULL |  | sec.Users |  |
| DecidedAt | datetime2 | NULL |  |  |  |
| DecisionNote | nvarchar(1000) | NULL |  |  |  |
| ExecutedAt | datetime2 | NULL |  |  |  |
| ResultJson | nvarchar(max) | NULL |  |  |  |
| Error | nvarchar(1000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_AiAgentActions_Conversation` (ConversationId, Id); `IX_AiAgentActions_ProposedBy` (ProposedBy, Status); `IX_AiAgentActions_Status` (Status, CreatedAt)

### ai.Conversations

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| AgentType | varchar(20) | NOT NULL |  |  |  |
| Title | nvarchar(200) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Model | varchar(100) | NULL |  |  |  |
| TotalInputTokens | bigint | NOT NULL |  |  |  |
| TotalOutputTokens | bigint | NOT NULL |  |  |  |
| TotalCost | decimal(18,6) | NOT NULL |  |  |  |
| LastMessageAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_AiConversations_User` (UserId, LastMessageAt) WHERE ([IsDeleted]=(0))

### ai.Insights

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| InsightType | varchar(30) | NOT NULL |  |  |  |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| ForDate | date | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Body | nvarchar(max) | NOT NULL |  |  |  |
| DataJson | nvarchar(max) | NOT NULL |  |  |  |
| NotificationId | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `UX_AiInsights` (InsightType, UserId, ForDate) UNIQUE

### ai.KnowledgeSources

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| SourceType | varchar(30) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Description | nvarchar(1000) | NULL |  |  |  |
| ProductLine | varchar(20) | NULL |  |  |  |
| KbTag | nvarchar(100) | NULL |  |  |  |
| PublishedOnly | bit | NOT NULL |  |  |  |
| DocType | varchar(30) | NULL |  |  |  |
| Url | nvarchar(1000) | NULL |  |  |  |
| Keywords | nvarchar(1000) | NULL |  |  |  |
| AgentTypes | varchar(200) | NULL |  |  |  |
| IsEnabled | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  | sec.Users |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  | sec.Users |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_AiKnowledgeSources_Enabled` (SourceType) WHERE ([IsDeleted]=(0) AND [IsEnabled]=(1))

### ai.Messages

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ConversationId | bigint | NOT NULL |  | ai.Conversations |  |
| UserId | bigint | NOT NULL |  |  |  |
| TurnId | uniqueidentifier | NOT NULL |  |  |  |
| Role | varchar(10) | NOT NULL |  |  |  |
| Kind | varchar(20) | NOT NULL |  |  |  |
| ContentJson | nvarchar(max) | NOT NULL |  |  |  |
| DisplayText | nvarchar(max) | NULL |  |  |  |
| IncludeInContext | bit | NOT NULL |  |  |  |
| Iteration | int | NOT NULL |  |  |  |
| StopReason | varchar(30) | NULL |  |  |  |
| Outcome | varchar(30) | NULL |  |  |  |
| RefusalCategory | varchar(50) | NULL |  |  |  |
| Model | varchar(100) | NULL |  |  |  |
| InputTokens | int | NOT NULL |  |  |  |
| OutputTokens | int | NOT NULL |  |  |  |
| CacheReadTokens | int | NOT NULL |  |  |  |
| CacheWriteTokens | int | NOT NULL |  |  |  |
| Cost | decimal(18,6) | NULL |  |  |  |
| CitationsJson | nvarchar(max) | NULL |  |  |  |
| UnverifiedNumbersJson | nvarchar(max) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| WithheldText | nvarchar(max) | NULL |  |  |  |
| UnverifiedCitationsJson | nvarchar(max) | NULL |  |  |  |

Index: `IX_AiMessages_Conversation` (ConversationId, Id); `IX_AiMessages_Day` (CreatedAt); `IX_AiMessages_UserDay` (UserId, CreatedAt)

### ai.ToolCalls

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ConversationId | bigint | NOT NULL |  | ai.Conversations |  |
| MessageId | bigint | NOT NULL |  | ai.Messages |  |
| TurnId | uniqueidentifier | NOT NULL |  |  |  |
| ToolUseId | varchar(100) | NOT NULL |  |  |  |
| ToolName | varchar(100) | NOT NULL |  |  |  |
| ArgumentsJson | nvarchar(max) | NOT NULL |  |  |  |
| ResultSummary | nvarchar(1000) | NULL |  |  |  |
| RecordsJson | nvarchar(max) | NULL |  |  |  |
| IsError | bit | NOT NULL |  |  |  |
| DurationMs | int | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_AiToolCalls_Conversation` (ConversationId, Id)

### ai.UsageLedger

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Source | varchar(30) | NOT NULL |  |  |  |
| UserId | bigint | NULL |  | sec.Users |  |
| Model | nvarchar(100) | NULL |  |  |  |
| InputTokens | int | NOT NULL |  |  |  |
| OutputTokens | int | NOT NULL |  |  |  |
| RefType | varchar(40) | NULL |  |  |  |
| RefId | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_AiUsageLedger_Day` (CreatedAt)


## Schema `core`

Dịch vụ dùng chung: audit log, thông báo, tệp đính kèm (quét virus), cấu hình (bí mật mã hoá AES-GCM).

```mermaid
erDiagram
    core_AuditLogs {
        bigint Id PK
    }
    core_DistributedCache {
        nvarchar Id PK
    }
    core_Files {
        bigint Id PK
        bigint PreviousFileId FK
    }
    core_HolidayChanges {
        bigint Id PK
    }
    core_NotificationPreferences {
        bigint UserId PK
        varchar Type PK
    }
    core_Notifications {
        bigint Id PK
        bigint UserId FK
    }
    core_PublicHolidays {
        bigint Id PK
    }
    core_RateLimitCounters {
        nvarchar CounterKey PK
        datetime2 WindowStart PK
    }
    core_Settings {
        bigint Id PK
    }
    core_Files |o--o{ core_Files : "PreviousFileId"
    sec_Users ||--o{ core_NotificationPreferences : "UserId"
    sec_Users ||--o{ core_Notifications : "UserId"
```

### core.AuditLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| UserId | bigint | NULL |  |  |  |
| ActorType | varchar(20) | NOT NULL |  |  |  |
| ActorName | nvarchar(200) | NULL |  |  |  |
| Action | varchar(60) | NOT NULL |  |  |  |
| EntityType | varchar(60) | NOT NULL |  |  |  |
| EntityId | bigint | NULL |  |  |  |
| OldValues | nvarchar(max) | NULL |  |  |  |
| NewValues | nvarchar(max) | NULL |  |  |  |
| IpAddress | varchar(64) | NULL |  |  |  |
| CorrelationId | varchar(64) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_AuditLogs_CreatedAt` (CreatedAt); `IX_AuditLogs_Entity` (EntityType, EntityId); `IX_AuditLogs_User` (UserId, CreatedAt)

### core.DistributedCache

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | nvarchar(449) | NOT NULL | PK |  |  |
| Value | varbinary(max) | NOT NULL |  |  |  |
| ExpiresAtTime | datetimeoffset | NOT NULL |  |  |  |
| SlidingExpirationInSeconds | bigint | NULL |  |  |  |
| AbsoluteExpiration | datetimeoffset | NULL |  |  |  |

Index: `IX_DistributedCache_ExpiresAtTime` (ExpiresAtTime)

### core.Files

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EntityType | varchar(60) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| Category | varchar(50) | NULL |  |  |  |
| FileName | nvarchar(260) | NOT NULL |  |  |  |
| ContentType | varchar(150) | NOT NULL |  |  |  |
| SizeBytes | bigint | NOT NULL |  |  |  |
| Sha256 | char(64) | NOT NULL |  |  |  |
| StorageKey | nvarchar(500) | NOT NULL |  |  |  |
| ScanStatus | varchar(20) | NOT NULL |  |  |  |
| VersionNo | int | NOT NULL |  |  |  |
| PreviousFileId | bigint | NULL |  | core.Files |  |
| IsCustomerVisible | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_Files_Entity` (EntityType, EntityId) WHERE ([IsDeleted]=(0)); `IX_Files_Previous` (PreviousFileId) WHERE ([PreviousFileId] IS NOT NULL)

### core.HolidayChanges

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| HolidayId | bigint | NOT NULL |  |  |  |
| ChangeType | varchar(10) | NOT NULL |  |  |  |
| AddedDate | date | NULL |  |  |  |
| RemovedDate | date | NULL |  |  |  |
| HolidaysAfterJson | nvarchar(max) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

### core.NotificationPreferences

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| UserId | bigint | NOT NULL | PK | sec.Users |  |
| Type | varchar(50) | NOT NULL | PK |  |  |
| InApp | bit | NOT NULL |  |  |  |
| Email | bit | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NOT NULL |  |  |  |

### core.Notifications

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| Type | varchar(50) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Body | nvarchar(2000) | NULL |  |  |  |
| Link | nvarchar(500) | NULL |  |  |  |
| EntityType | varchar(60) | NULL |  |  |  |
| EntityId | bigint | NULL |  |  |  |
| IsRead | bit | NOT NULL |  |  |  |
| ReadAt | datetime2 | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_Notifications_CreatedAt` (CreatedAt); `IX_Notifications_User` (UserId, IsRead, CreatedAt); `IX_Notifications_UserType` (UserId, Type, CreatedAt)

### core.PublicHolidays

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| HolidayDate | date | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_PublicHolidays_Date` (HolidayDate) UNIQUE

### core.RateLimitCounters

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| CounterKey | nvarchar(200) | NOT NULL | PK |  |  |
| WindowStart | datetime2 | NOT NULL | PK |  |  |
| Count | int | NOT NULL |  |  |  |
| ExpiresAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_RateLimitCounters_ExpiresAt` (ExpiresAt)

### core.Settings

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Key | varchar(100) | NOT NULL |  |  |  |
| ValueJson | nvarchar(max) | NOT NULL |  |  |  |
| IsSecret | bit | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UQ_Settings_Key` (Key) UNIQUE


## Schema `crm`

CRM: sản phẩm/module/bảng giá, khách hàng, người liên hệ, lead, cơ hội (12 giai đoạn), hoạt động, công việc.

```mermaid
erDiagram
    crm_Activities {
        bigint Id PK
        bigint CustomerId FK
        bigint UserId FK
    }
    crm_Contacts {
        bigint Id PK
        bigint CustomerId FK
    }
    crm_CustomerAddresses {
        bigint Id PK
        bigint CustomerId FK
    }
    crm_Customers {
        bigint Id PK
        bigint OwnerUserId FK
    }
    crm_LeadAssignmentRuleMembers {
        bigint RuleId PK
        bigint UserId PK
    }
    crm_LeadAssignmentRules {
        bigint Id PK
        bigint LastAssignedUserId FK
    }
    crm_LeadEnrichmentLogs {
        bigint Id PK
        bigint LeadId FK
    }
    crm_Leads {
        bigint Id PK
        bigint ProductId FK
        bigint SourceApplicationId FK
        bigint OwnerUserId FK
        bigint CustomerId FK
        bigint ContactId FK
        bigint DuplicateOfLeadId FK
        bigint ConvertedOpportunityId FK
        bigint AssignmentRuleId FK
        bigint MergedIntoLeadId FK
        bigint DiscoveryCampaignId FK
    }
    crm_Opportunities {
        bigint Id PK
        bigint CustomerId FK
        bigint ContactId FK
        bigint LeadId FK
        bigint ProductId FK
        bigint OwnerUserId FK
    }
    crm_OpportunityStageHistory {
        bigint Id PK
        bigint OpportunityId FK
    }
    crm_PriceListItems {
        bigint Id PK
        bigint PriceListId FK
        bigint ProductId FK
        bigint ModuleId FK
    }
    crm_PriceLists {
        bigint Id PK
    }
    crm_ProductModules {
        bigint Id PK
        bigint ProductId FK
    }
    crm_ProductPackages {
        bigint Id PK
        bigint ProductId FK
    }
    crm_ProductPackageVersionModules {
        bigint VersionId PK
        bigint ModuleId PK
    }
    crm_ProductPackageVersions {
        bigint Id PK
        bigint PackageId FK
    }
    crm_Products {
        bigint Id PK
    }
    crm_ProductTrials {
        bigint Id PK
        bigint ApplicationId FK
        bigint RequestId FK
        bigint LeadId FK
        bigint CustomerId FK
        bigint ProductId FK
        bigint ConvertedContractId FK
    }
    crm_Tasks {
        bigint Id PK
        bigint AssigneeUserId FK
    }
    crm_Customers |o--o{ crm_Activities : "CustomerId"
    sec_Users |o--o{ crm_Activities : "UserId"
    crm_Customers |o--o{ crm_Contacts : "CustomerId"
    crm_Customers ||--o{ crm_CustomerAddresses : "CustomerId"
    sec_Users |o--o{ crm_Customers : "OwnerUserId"
    crm_LeadAssignmentRules ||--o{ crm_LeadAssignmentRuleMembers : "RuleId"
    sec_Users ||--o{ crm_LeadAssignmentRuleMembers : "UserId"
    sec_Users |o--o{ crm_LeadAssignmentRules : "LastAssignedUserId"
    crm_Leads ||--o{ crm_LeadEnrichmentLogs : "LeadId"
    crm_LeadAssignmentRules |o--o{ crm_Leads : "AssignmentRuleId"
    crm_Contacts |o--o{ crm_Leads : "ContactId"
    crm_Opportunities |o--o{ crm_Leads : "ConvertedOpportunityId"
    crm_Customers |o--o{ crm_Leads : "CustomerId"
    discovery_Campaigns |o--o{ crm_Leads : "DiscoveryCampaignId"
    crm_Leads |o--o{ crm_Leads : "DuplicateOfLeadId"
    crm_Leads |o--o{ crm_Leads : "MergedIntoLeadId"
    sec_Users |o--o{ crm_Leads : "OwnerUserId"
    crm_Products |o--o{ crm_Leads : "ProductId"
    intg_IntegrationApplications |o--o{ crm_Leads : "SourceApplicationId"
    crm_Contacts |o--o{ crm_Opportunities : "ContactId"
    crm_Customers ||--o{ crm_Opportunities : "CustomerId"
    crm_Leads |o--o{ crm_Opportunities : "LeadId"
    sec_Users |o--o{ crm_Opportunities : "OwnerUserId"
    crm_Products |o--o{ crm_Opportunities : "ProductId"
    crm_Opportunities ||--o{ crm_OpportunityStageHistory : "OpportunityId"
    crm_ProductModules |o--o{ crm_PriceListItems : "ModuleId"
    crm_PriceLists ||--o{ crm_PriceListItems : "PriceListId"
    crm_Products ||--o{ crm_PriceListItems : "ProductId"
    crm_Products ||--o{ crm_ProductModules : "ProductId"
    crm_Products ||--o{ crm_ProductPackages : "ProductId"
    crm_ProductModules ||--o{ crm_ProductPackageVersionModules : "ModuleId"
    crm_ProductPackageVersions ||--o{ crm_ProductPackageVersionModules : "VersionId"
    crm_ProductPackages ||--o{ crm_ProductPackageVersions : "PackageId"
    intg_IntegrationApplications |o--o{ crm_ProductTrials : "ApplicationId"
    sales_Contracts |o--o{ crm_ProductTrials : "ConvertedContractId"
    crm_Customers |o--o{ crm_ProductTrials : "CustomerId"
    crm_Leads |o--o{ crm_ProductTrials : "LeadId"
    crm_Products |o--o{ crm_ProductTrials : "ProductId"
    intg_IntegrationRequests |o--o{ crm_ProductTrials : "RequestId"
    sec_Users |o--o{ crm_Tasks : "AssigneeUserId"
```

### crm.Activities

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EntityType | varchar(30) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| CustomerId | bigint | NULL |  | crm.Customers |  |
| ActivityType | varchar(20) | NOT NULL |  |  |  |
| Subject | nvarchar(300) | NOT NULL |  |  |  |
| Content | nvarchar(max) | NULL |  |  |  |
| Outcome | nvarchar(1000) | NULL |  |  |  |
| ActivityAt | datetime2 | NOT NULL |  |  |  |
| DurationMinutes | int | NULL |  |  |  |
| UserId | bigint | NULL |  | sec.Users |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Location | nvarchar(300) | NULL |  |  |  |
| ReminderMinutes | int | NULL |  |  |  |
| CompletedAt | datetime2 | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Activities_Customer` (CustomerId, ActivityAt) WHERE ([IsDeleted]=(0)); `IX_Activities_Entity` (EntityType, EntityId, ActivityAt) WHERE ([IsDeleted]=(0)); `IX_Activities_Planned` (Status, ActivityAt) WHERE ([IsDeleted]=(0)); `IX_Activities_User` (UserId, ActivityAt) WHERE ([IsDeleted]=(0))

### crm.Contacts

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CustomerId | bigint | NULL |  | crm.Customers |  |
| FullName | nvarchar(200) | NOT NULL |  |  |  |
| Title | nvarchar(150) | NULL |  |  |  |
| ContactRole | varchar(30) | NOT NULL |  |  |  |
| Phone | varchar(30) | NULL |  |  |  |
| NormalizedPhone | varchar(20) | NULL |  |  |  |
| Email | nvarchar(256) | NULL |  |  |  |
| NormalizedEmail | nvarchar(256) | NULL |  |  |  |
| IsPrimary | bit | NOT NULL |  |  |  |
| MarketingConsent | bit | NOT NULL |  |  |  |
| ConsentAt | datetime2 | NULL |  |  |  |
| ConsentSource | nvarchar(200) | NULL |  |  |  |
| Notes | nvarchar(2000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| LastActivityAt | datetime2 | NULL |  |  |  |

Index: `IX_Contacts_Customer` (CustomerId) WHERE ([IsDeleted]=(0)); `IX_Contacts_Email` (NormalizedEmail) WHERE ([NormalizedEmail] IS NOT NULL AND [IsDeleted]=(0)); `IX_Contacts_Phone` (NormalizedPhone) WHERE ([NormalizedPhone] IS NOT NULL AND [IsDeleted]=(0))

### crm.CustomerAddresses

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| AddressType | varchar(20) | NOT NULL |  |  |  |
| Label | nvarchar(200) | NULL |  |  |  |
| Line1 | nvarchar(300) | NOT NULL |  |  |  |
| Line2 | nvarchar(300) | NULL |  |  |  |
| Ward | nvarchar(100) | NULL |  |  |  |
| District | nvarchar(100) | NULL |  |  |  |
| Province | nvarchar(100) | NULL |  |  |  |
| Country | nvarchar(100) | NULL |  |  |  |
| PostalCode | varchar(20) | NULL |  |  |  |
| ContactName | nvarchar(200) | NULL |  |  |  |
| Phone | varchar(30) | NULL |  |  |  |
| IsDefault | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

Index: `IX_CustomerAddresses_Customer` (CustomerId, AddressType) WHERE ([IsDeleted]=(0)); `UX_CustomerAddresses_Default` (CustomerId, AddressType) UNIQUE WHERE ([IsDefault]=(1) AND [IsDeleted]=(0))

### crm.Customers

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| Name | nvarchar(300) | NOT NULL |  |  |  |
| NormalizedName | nvarchar(300) | NOT NULL |  |  |  |
| TaxCode | varchar(20) | NULL |  |  |  |
| Industry | nvarchar(150) | NULL |  |  |  |
| CompanySize | varchar(20) | NULL |  |  |  |
| EmployeeCount | int | NULL |  |  |  |
| Website | nvarchar(300) | NULL |  |  |  |
| WebsiteDomain | varchar(200) | NULL |  |  |  |
| Phone | varchar(30) | NULL |  |  |  |
| NormalizedPhone | varchar(20) | NULL |  |  |  |
| Email | nvarchar(256) | NULL |  |  |  |
| Address | nvarchar(500) | NULL |  |  |  |
| Province | nvarchar(100) | NULL |  |  |  |
| Country | char(2) | NOT NULL |  |  |  |
| LegalRepresentative | nvarchar(200) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| Notes | nvarchar(max) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Customers_Domain` (WebsiteDomain) WHERE ([WebsiteDomain] IS NOT NULL AND [IsDeleted]=(0)); `IX_Customers_NormalizedName` (NormalizedName) WHERE ([IsDeleted]=(0)); `IX_Customers_Owner` (OwnerUserId) WHERE ([IsDeleted]=(0)); `IX_Rpt_Customers_Phone` (NormalizedPhone) WHERE ([NormalizedPhone] IS NOT NULL AND [IsDeleted]=(0)); `UX_Customers_TaxCode` (TaxCode) UNIQUE WHERE ([TaxCode] IS NOT NULL AND [IsDeleted]=(0))

### crm.LeadAssignmentRuleMembers

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| RuleId | bigint | NOT NULL | PK | crm.LeadAssignmentRules |  |
| UserId | bigint | NOT NULL | PK | sec.Users |  |

### crm.LeadAssignmentRules

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Priority | int | NOT NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| ProductLines | varchar(200) | NULL |  |  |  |
| Provinces | nvarchar(1000) | NULL |  |  |  |
| SourceChannels | varchar(200) | NULL |  |  |  |
| SourceWebsites | varchar(1000) | NULL |  |  |  |
| Method | varchar(20) | NOT NULL |  |  |  |
| LastAssignedUserId | bigint | NULL |  | sec.Users |  |
| AssignedCount | int | NOT NULL |  |  |  |
| LastAssignedAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_LeadAssignmentRules_Active` (Priority, Id) WHERE ([IsDeleted]=(0) AND [IsActive]=(1))

### crm.LeadEnrichmentLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| LeadId | bigint | NOT NULL |  | crm.Leads |  |
| Step | varchar(40) | NOT NULL |  |  |  |
| Field | varchar(60) | NULL |  |  |  |
| OldValue | nvarchar(500) | NULL |  |  |  |
| NewValue | nvarchar(500) | NULL |  |  |  |
| Detail | nvarchar(1000) | NULL |  |  |  |
| RefEntityType | varchar(20) | NULL |  |  |  |
| RefEntityId | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_LeadEnrichmentLogs_Lead` (LeadId, Id)

### crm.Leads

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(9) | NOT NULL |  |  | computed |
| FullName | nvarchar(200) | NULL |  |  |  |
| Phone | varchar(30) | NULL |  |  |  |
| NormalizedPhone | varchar(20) | NULL |  |  |  |
| Email | nvarchar(256) | NULL |  |  |  |
| NormalizedEmail | nvarchar(256) | NULL |  |  |  |
| JobTitle | nvarchar(150) | NULL |  |  |  |
| CompanyName | nvarchar(300) | NULL |  |  |  |
| NormalizedCompanyName | nvarchar(300) | NULL |  |  |  |
| TaxCode | varchar(20) | NULL |  |  |  |
| Industry | nvarchar(150) | NULL |  |  |  |
| CompanySize | varchar(20) | NULL |  |  |  |
| EmployeeCount | int | NULL |  |  |  |
| Address | nvarchar(500) | NULL |  |  |  |
| Province | nvarchar(100) | NULL |  |  |  |
| Website | nvarchar(300) | NULL |  |  |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| Needs | nvarchar(2000) | NULL |  |  |  |
| Message | nvarchar(4000) | NULL |  |  |  |
| Budget | decimal(18,2) | NULL |  |  |  |
| HasDecisionMaker | bit | NULL |  |  |  |
| RequestType | varchar(20) | NOT NULL |  |  |  |
| SourceChannel | varchar(20) | NOT NULL |  |  |  |
| SourceApplicationId | bigint | NULL |  | intg.IntegrationApplications |  |
| SourceWebsite | varchar(100) | NULL |  |  |  |
| LandingPage | nvarchar(1000) | NULL |  |  |  |
| Referrer | nvarchar(1000) | NULL |  |  |  |
| UtmSource | nvarchar(200) | NULL |  |  |  |
| UtmMedium | nvarchar(200) | NULL |  |  |  |
| UtmCampaign | nvarchar(200) | NULL |  |  |  |
| UtmContent | nvarchar(200) | NULL |  |  |  |
| UtmTerm | nvarchar(200) | NULL |  |  |  |
| MarketingConsent | bit | NOT NULL |  |  |  |
| ConsentAt | datetime2 | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Score | int | NULL |  |  |  |
| Grade | varchar(10) | NULL |  |  |  |
| ScoreReasonsJson | nvarchar(max) | NULL |  |  |  |
| ScoredAt | datetime2 | NULL |  |  |  |
| Priority | varchar(10) | NOT NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| AssignedAt | datetime2 | NULL |  |  |  |
| CustomerId | bigint | NULL |  | crm.Customers |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| DuplicateOfLeadId | bigint | NULL |  | crm.Leads |  |
| ConvertedOpportunityId | bigint | NULL |  | crm.Opportunities |  |
| ConvertedAt | datetime2 | NULL |  |  |  |
| UnqualifiedReason | nvarchar(500) | NULL |  |  |  |
| LastActivityAt | datetime2 | NULL |  |  |  |
| RegisteredAt | datetime2 | NOT NULL |  |  |  |
| ExternalRef | nvarchar(200) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| Qualification | varchar(20) | NULL |  |  |  |
| CompanyDomain | varchar(255) | NULL |  |  |  |
| AssignmentRuleId | bigint | NULL |  | crm.LeadAssignmentRules |  |
| MergedIntoLeadId | bigint | NULL |  | crm.Leads |  |
| MergedAt | datetime2 | NULL |  |  |  |
| DiscoveryCampaignId | bigint | NULL |  | discovery.Campaigns |  |

Index: `IX_Leads_CompanyDomain` (CompanyDomain) WHERE ([CompanyDomain] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_CompanyName` (NormalizedCompanyName) WHERE ([NormalizedCompanyName] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_DiscoveryCampaign` (DiscoveryCampaignId) WHERE ([DiscoveryCampaignId] IS NOT NULL); `IX_Leads_Email` (NormalizedEmail) WHERE ([NormalizedEmail] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_Owner` (OwnerUserId, Status) WHERE ([IsDeleted]=(0)); `IX_Leads_OwnerAssignedAt` (OwnerUserId, AssignedAt); `IX_Leads_Phone` (NormalizedPhone) WHERE ([NormalizedPhone] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_Qualification` (Qualification, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_Leads_Source` (SourceWebsite, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_Leads_Status` (Status, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_Leads_TaxCode` (TaxCode) WHERE ([TaxCode] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_UtmCampaign` (UtmCampaign) WHERE ([UtmCampaign] IS NOT NULL AND [IsDeleted]=(0)); `IX_Rpt_Leads_CompanyName` (NormalizedCompanyName) WHERE ([NormalizedCompanyName] IS NOT NULL AND [IsDeleted]=(0)); `IX_Rpt_Leads_CreatedAt` (CreatedAt) WHERE ([IsDeleted]=(0))

### crm.Opportunities

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| Name | nvarchar(300) | NOT NULL |  |  |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| LeadId | bigint | NULL |  | crm.Leads |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| Stage | varchar(30) | NOT NULL |  |  |  |
| EstimatedValue | decimal(18,2) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| Probability | tinyint | NOT NULL |  |  |  |
| ExpectedCloseDate | date | NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| Needs | nvarchar(4000) | NULL |  |  |  |
| Competitors | nvarchar(1000) | NULL |  |  |  |
| WinLossReason | nvarchar(1000) | NULL |  |  |  |
| ClosedAt | datetime2 | NULL |  |  |  |
| LastActivityAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Opportunities_Customer` (CustomerId) WHERE ([IsDeleted]=(0)); `IX_Opportunities_Owner` (OwnerUserId, Stage) WHERE ([IsDeleted]=(0)); `IX_Opportunities_Stage` (Stage, OwnerUserId) WHERE ([IsDeleted]=(0)); `IX_Rpt_Opportunities_ClosedAt` (ClosedAt) WHERE ([ClosedAt] IS NOT NULL AND [IsDeleted]=(0)); `IX_Rpt_Opportunities_Lead` (LeadId) WHERE ([LeadId] IS NOT NULL AND [IsDeleted]=(0))

### crm.OpportunityStageHistory

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| OpportunityId | bigint | NOT NULL |  | crm.Opportunities |  |
| FromStage | varchar(30) | NULL |  |  |  |
| ToStage | varchar(30) | NOT NULL |  |  |  |
| Note | nvarchar(1000) | NULL |  |  |  |
| ChangedBy | bigint | NULL |  |  |  |
| ChangedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_OppStageHistory_Opp` (OpportunityId, ChangedAt)

### crm.PriceListItems

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| PriceListId | bigint | NOT NULL |  | crm.PriceLists |  |
| ProductId | bigint | NOT NULL |  | crm.Products |  |
| ModuleId | bigint | NULL |  | crm.ProductModules |  |
| ItemType | varchar(30) | NOT NULL |  |  |  |
| Unit | nvarchar(50) | NOT NULL |  |  |  |
| UnitPrice | decimal(18,2) | NOT NULL |  |  |  |
| Note | nvarchar(500) | NULL |  |  |  |

Index: `IX_PriceListItems_Product` (PriceListId, ProductId)

### crm.PriceLists

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| EffectiveFrom | date | NOT NULL |  |  |  |
| EffectiveTo | date | NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UQ_PriceLists_Code` (Code) UNIQUE

### crm.ProductModules

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProductId | bigint | NOT NULL |  | crm.Products |  |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Description | nvarchar(2000) | NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

Index: `UX_ProductModules_Code` (ProductId, Code) UNIQUE WHERE ([IsDeleted]=(0))

### crm.ProductPackages

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| ProductId | bigint | NOT NULL |  | crm.Products |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Edition | nvarchar(50) | NOT NULL |  |  |  |
| Description | nvarchar(2000) | NULL |  |  |  |
| CurrentVersionNo | int | NOT NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_ProductPackages_Product` (ProductId) WHERE ([IsDeleted]=(0)); `UX_ProductPackages_Code` (Code) UNIQUE WHERE ([IsDeleted]=(0))

### crm.ProductPackageVersionModules

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| VersionId | bigint | NOT NULL | PK | crm.ProductPackageVersions |  |
| ModuleId | bigint | NOT NULL | PK | crm.ProductModules |  |

### crm.ProductPackageVersions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| PackageId | bigint | NOT NULL |  | crm.ProductPackages |  |
| VersionNo | int | NOT NULL |  |  |  |
| MinUsers | int | NULL |  |  |  |
| MaxUsers | int | NULL |  |  |  |
| ListPrice | decimal(18,2) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| MaintenancePercent | decimal(5,2) | NULL |  |  |  |
| ChangeNote | nvarchar(500) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `UQ_ProductPackageVersions` (PackageId, VersionNo) UNIQUE

### crm.Products

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| ProductLine | varchar(30) | NOT NULL |  |  |  |
| Category | varchar(30) | NOT NULL |  |  |  |
| Description | nvarchar(max) | NULL |  |  |  |
| Version | nvarchar(50) | NULL |  |  |  |
| TargetSegment | nvarchar(500) | NULL |  |  |  |
| FeaturesJson | nvarchar(max) | NULL |  |  |  |
| LicenseModel | varchar(20) | NOT NULL |  |  |  |
| DeploymentPolicy | nvarchar(2000) | NULL |  |  |  |
| MaintenancePolicy | nvarchar(2000) | NULL |  |  |  |
| UpgradePolicy | nvarchar(2000) | NULL |  |  |  |
| DefaultMaintenanceRatePercent | decimal(5,2) | NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_Products_Code` (Code) UNIQUE WHERE ([IsDeleted]=(0))

### crm.ProductTrials

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| ApplicationId | bigint | NULL |  | intg.IntegrationApplications |  |
| RequestId | bigint | NULL |  | intg.IntegrationRequests |  |
| LeadId | bigint | NULL |  | crm.Leads |  |
| CustomerId | bigint | NULL |  | crm.Customers |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| ProductLine | varchar(30) | NOT NULL |  |  |  |
| TrialPlan | nvarchar(50) | NULL |  |  |  |
| ExternalRef | nvarchar(200) | NULL |  |  |  |
| DurationDays | int | NOT NULL |  |  |  |
| StartDate | date | NULL |  |  |  |
| EndDate | date | NULL |  |  |  |
| InstanceRef | nvarchar(300) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ConvertedContractId | bigint | NULL |  | sales.Contracts |  |
| StatusReason | nvarchar(1000) | NULL |  |  |  |
| Notes | nvarchar(2000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Trials_AppRef` (ApplicationId, ExternalRef) WHERE ([ExternalRef] IS NOT NULL); `IX_Trials_Customer` (CustomerId) WHERE ([CustomerId] IS NOT NULL); `IX_Trials_Due` (Status, EndDate); `IX_Trials_Lead` (LeadId) WHERE ([LeadId] IS NOT NULL); `UX_Trials_Request` (RequestId) UNIQUE WHERE ([RequestId] IS NOT NULL)

### crm.Tasks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Description | nvarchar(4000) | NULL |  |  |  |
| TaskType | varchar(30) | NOT NULL |  |  |  |
| EntityType | varchar(30) | NULL |  |  |  |
| EntityId | bigint | NULL |  |  |  |
| AssigneeUserId | bigint | NULL |  | sec.Users |  |
| DueAt | datetime2 | NULL |  |  |  |
| Priority | varchar(10) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| CompletedAt | datetime2 | NULL |  |  |  |
| SourceKey | varchar(200) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Tasks_Assignee` (AssigneeUserId, Status, DueAt) WHERE ([IsDeleted]=(0)); `IX_Tasks_Entity` (EntityType, EntityId) WHERE ([IsDeleted]=(0)); `UX_Tasks_SourceKey` (SourceKey) UNIQUE WHERE ([SourceKey] IS NOT NULL)


## Schema `cs`

Customer success: sản phẩm khách đang dùng, điểm sức khoẻ khách hàng và lịch sử.

```mermaid
erDiagram
    cs_CustomerHealth {
        bigint CustomerId PK
    }
    cs_CustomerHealthHistory {
        bigint Id PK
        bigint CustomerId FK
    }
    cs_CustomerProducts {
        bigint Id PK
        bigint CustomerId FK
        bigint ProductId FK
        bigint ModuleId FK
        bigint ContractId FK
        bigint ContractItemId FK
        bigint ActiveUsersUpdatedBy FK
    }
    cs_CustomerProductUsage {
        bigint Id PK
        bigint CustomerProductId FK
        bigint ApplicationId FK
        bigint RecordedBy FK
    }
    crm_Customers ||--o{ cs_CustomerHealth : "CustomerId"
    crm_Customers ||--o{ cs_CustomerHealthHistory : "CustomerId"
    sec_Users |o--o{ cs_CustomerProducts : "ActiveUsersUpdatedBy"
    sales_Contracts ||--o{ cs_CustomerProducts : "ContractId"
    sales_ContractItems ||--o{ cs_CustomerProducts : "ContractItemId"
    crm_Customers ||--o{ cs_CustomerProducts : "CustomerId"
    crm_ProductModules |o--o{ cs_CustomerProducts : "ModuleId"
    crm_Products ||--o{ cs_CustomerProducts : "ProductId"
    intg_IntegrationApplications |o--o{ cs_CustomerProductUsage : "ApplicationId"
    cs_CustomerProducts ||--o{ cs_CustomerProductUsage : "CustomerProductId"
    sec_Users |o--o{ cs_CustomerProductUsage : "RecordedBy"
```

### cs.CustomerHealth

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| CustomerId | bigint | NOT NULL | PK | crm.Customers |  |
| Score | int | NOT NULL |  |  |  |
| Band | varchar(10) | NOT NULL |  |  |  |
| PreviousScore | int | NULL |  |  |  |
| PreviousBand | varchar(10) | NULL |  |  |  |
| BandChangedAt | datetime2 | NULL |  |  |  |
| FactorsJson | nvarchar(max) | NOT NULL |  |  |  |
| OverdueAmount | decimal(18,2) | NOT NULL |  |  |  |
| MaxOverdueDays | int | NOT NULL |  |  |  |
| OpenTickets | int | NOT NULL |  |  |  |
| SlaBreachedTickets | int | NOT NULL |  |  |  |
| CsatAverage | decimal(4,2) | NULL |  |  |  |
| CsatResponses | int | NOT NULL |  |  |  |
| LateProjects | int | NOT NULL |  |  |  |
| DaysSinceLastContact | int | NOT NULL |  |  |  |
| ExpiringServices | int | NOT NULL |  |  |  |
| ComputedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_CustomerHealth_Band` (Band, Score)

### cs.CustomerHealthHistory

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| Score | int | NOT NULL |  |  |  |
| Band | varchar(10) | NOT NULL |  |  |  |
| ComputedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_CustomerHealthHistory_Customer` (CustomerId, ComputedAt)

### cs.CustomerProducts

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ProductId | bigint | NOT NULL |  | crm.Products |  |
| ModuleId | bigint | NULL |  | crm.ProductModules |  |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| ContractItemId | bigint | NOT NULL |  | sales.ContractItems |  |
| ProductLine | varchar(30) | NOT NULL |  |  |  |
| LicenseType | varchar(20) | NOT NULL |  |  |  |
| ItemType | varchar(30) | NOT NULL |  |  |  |
| Quantity | decimal(18,2) | NOT NULL |  |  |  |
| Unit | nvarchar(50) | NOT NULL |  |  |  |
| StartDate | date | NULL |  |  |  |
| EndDate | date | NULL |  |  |  |
| GoLiveDate | date | NULL |  |  |  |
| Status | varchar(10) | NOT NULL |  |  |  |
| ActiveUsers | int | NULL |  |  |  |
| ActiveUsersUpdatedAt | datetime2 | NULL |  |  |  |
| ActiveUsersUpdatedBy | bigint | NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| ActiveUsersSource | varchar(10) | NULL |  |  |  |
| ActiveUsersMeasuredAt | datetime2 | NULL |  |  |  |

Index: `IX_CustomerProducts_Contract` (ContractId); `IX_CustomerProducts_Customer` (CustomerId, Status); `UX_CustomerProducts_Item` (ContractItemId) UNIQUE

### cs.CustomerProductUsage

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CustomerProductId | bigint | NOT NULL |  | cs.CustomerProducts |  |
| ActiveUsers | int | NOT NULL |  |  |  |
| MeasuredAt | datetime2 | NOT NULL |  |  |  |
| Source | varchar(10) | NOT NULL |  |  |  |
| ApplicationId | bigint | NULL |  | intg.IntegrationApplications |  |
| RecordedBy | bigint | NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_CustomerProductUsage_Product` (CustomerProductId, MeasuredAt); `UX_CustomerProductUsage_Api` (CustomerProductId, MeasuredAt, ApplicationId) UNIQUE WHERE ([Source]='API')


## Schema `discovery`

Tìm kiếm khách hàng tiềm năng (AI Lead Discovery): nguồn, chiến dịch, lần chạy, kết quả.

```mermaid
erDiagram
    discovery_CampaignRuns {
        bigint Id PK
        bigint CampaignId FK
    }
    discovery_Campaigns {
        bigint Id PK
        bigint DefaultOwnerUserId FK
    }
    discovery_ImportBatches {
        bigint Id PK
        bigint CampaignId FK
        bigint RunId FK
    }
    discovery_Results {
        bigint Id PK
        bigint CampaignId FK
        bigint RunId FK
        bigint LeadId FK
    }
    discovery_SourceRequestLogs {
        bigint Id PK
        bigint CampaignId FK
        bigint RunId FK
    }
    discovery_Sources {
        bigint Id PK
    }
    discovery_Campaigns ||--o{ discovery_CampaignRuns : "CampaignId"
    sec_Users |o--o{ discovery_Campaigns : "DefaultOwnerUserId"
    discovery_Campaigns ||--o{ discovery_ImportBatches : "CampaignId"
    discovery_CampaignRuns |o--o{ discovery_ImportBatches : "RunId"
    discovery_Campaigns ||--o{ discovery_Results : "CampaignId"
    crm_Leads |o--o{ discovery_Results : "LeadId"
    discovery_CampaignRuns |o--o{ discovery_Results : "RunId"
    discovery_Campaigns |o--o{ discovery_SourceRequestLogs : "CampaignId"
    discovery_CampaignRuns |o--o{ discovery_SourceRequestLogs : "RunId"
```

### discovery.CampaignRuns

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | discovery.Campaigns |  |
| TriggerType | varchar(20) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| StopReason | varchar(30) | NULL |  |  |  |
| RequestCount | int | NOT NULL |  |  |  |
| Cost | decimal(18,4) | NOT NULL |  |  |  |
| FoundCount | int | NOT NULL |  |  |  |
| NewCount | int | NOT NULL |  |  |  |
| DuplicateCount | int | NOT NULL |  |  |  |
| SkippedCount | int | NOT NULL |  |  |  |
| ImportedCount | int | NOT NULL |  |  |  |
| Message | nvarchar(2000) | NULL |  |  |  |
| StartedAt | datetime2 | NOT NULL |  |  |  |
| FinishedAt | datetime2 | NULL |  |  |  |
| StartedBy | bigint | NULL |  |  |  |

Index: `IX_DiscoveryRuns_Campaign` (CampaignId, StartedAt)

### discovery.Campaigns

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(7) | NOT NULL |  |  | computed |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| ProductLine | varchar(30) | NOT NULL |  |  |  |
| SourceCodesCsv | varchar(500) | NOT NULL |  |  |  |
| EnrichWebsite | bit | NOT NULL |  |  |  |
| IndustriesJson | nvarchar(2000) | NULL |  |  |  |
| ProvincesJson | nvarchar(2000) | NULL |  |  |  |
| KeywordsJson | nvarchar(2000) | NULL |  |  |  |
| CompanySizeMin | int | NULL |  |  |  |
| CompanySizeMax | int | NULL |  |  |  |
| TargetCount | int | NOT NULL |  |  |  |
| DailyLimit | int | NOT NULL |  |  |  |
| Budget | decimal(18,2) | NULL |  |  |  |
| CostPerRequest | decimal(18,4) | NULL |  |  |  |
| ScheduleType | varchar(10) | NOT NULL |  |  |  |
| ScheduleCron | varchar(100) | NULL |  |  |  |
| ScheduleIntervalMinutes | int | NULL |  |  |  |
| NextRunAt | datetime2 | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| StatusReason | nvarchar(500) | NULL |  |  |  |
| RequireReview | bit | NOT NULL |  |  |  |
| AutoImportMinScore | int | NOT NULL |  |  |  |
| DefaultOwnerUserId | bigint | NULL |  | sec.Users |  |
| NextQueryIndex | int | NOT NULL |  |  |  |
| NextPageToken | nvarchar(1000) | NULL |  |  |  |
| TotalFound | int | NOT NULL |  |  |  |
| TotalDuplicates | int | NOT NULL |  |  |  |
| TotalImported | int | NOT NULL |  |  |  |
| TotalRequests | int | NOT NULL |  |  |  |
| CostSpent | decimal(18,4) | NOT NULL |  |  |  |
| LastRunAt | datetime2 | NULL |  |  |  |
| LockedUntil | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| RegionsJson | nvarchar(200) | NULL |  |  |  |
| BusinessTypesJson | nvarchar(500) | NULL |  |  |  |
| TargetWebsitesJson | nvarchar(max) | NULL |  |  |  |
| SoftwareNeedsJson | nvarchar(2000) | NULL |  |  |  |
| AiResearch | bit | NOT NULL |  |  |  |

Index: `IX_DiscoveryCampaigns_Due` (Status, NextRunAt) WHERE ([IsDeleted]=(0))

### discovery.ImportBatches

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | discovery.Campaigns |  |
| RunId | bigint | NULL |  | discovery.CampaignRuns |  |
| FileName | nvarchar(260) | NOT NULL |  |  |  |
| TotalRows | int | NOT NULL |  |  |  |
| ValidRows | int | NOT NULL |  |  |  |
| InvalidRows | int | NOT NULL |  |  |  |
| NewCount | int | NOT NULL |  |  |  |
| DuplicateCount | int | NOT NULL |  |  |  |
| SkippedCount | int | NOT NULL |  |  |  |
| ImportedCount | int | NOT NULL |  |  |  |
| EnrichWebsite | bit | NOT NULL |  |  |  |
| MappingJson | nvarchar(2000) | NULL |  |  |  |
| ErrorsJson | nvarchar(max) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_DiscoveryImportBatches_Campaign` (CampaignId, CreatedAt)

### discovery.Results

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | discovery.Campaigns |  |
| RunId | bigint | NULL |  | discovery.CampaignRuns |  |
| SourceCode | varchar(50) | NOT NULL |  |  |  |
| ExternalId | nvarchar(300) | NOT NULL |  |  |  |
| CompanyName | nvarchar(300) | NOT NULL |  |  |  |
| NormalizedName | nvarchar(300) | NULL |  |  |  |
| Address | nvarchar(500) | NULL |  |  |  |
| Province | nvarchar(100) | NULL |  |  |  |
| Phone | varchar(30) | NULL |  |  |  |
| NormalizedPhone | varchar(20) | NULL |  |  |  |
| Website | nvarchar(500) | NULL |  |  |  |
| WebsiteDomain | varchar(200) | NULL |  |  |  |
| Email | nvarchar(256) | NULL |  |  |  |
| EmailSourceUrl | nvarchar(1000) | NULL |  |  |  |
| PhoneSourceUrl | nvarchar(1000) | NULL |  |  |  |
| TaxCode | varchar(20) | NULL |  |  |  |
| IndustryGuess | nvarchar(150) | NULL |  |  |  |
| IndustrySource | varchar(30) | NULL |  |  |  |
| BusinessStatus | varchar(40) | NULL |  |  |  |
| WebsiteTitle | nvarchar(500) | NULL |  |  |  |
| WebsiteDescription | nvarchar(2000) | NULL |  |  |  |
| WebsiteSignalsJson | nvarchar(2000) | NULL |  |  |  |
| WebsiteVerified | bit | NOT NULL |  |  |  |
| WebsiteCheckNote | nvarchar(500) | NULL |  |  |  |
| SourceUrl | nvarchar(1000) | NULL |  |  |  |
| CollectedAt | datetime2 | NOT NULL |  |  |  |
| Confidence | decimal(4,3) | NOT NULL |  |  |  |
| RawJson | nvarchar(max) | NULL |  |  |  |
| FitScore | int | NOT NULL |  |  |  |
| FitGrade | varchar(10) | NOT NULL |  |  |  |
| FitReasonsJson | nvarchar(max) | NULL |  |  |  |
| SuggestedPitch | nvarchar(2000) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| DuplicateEntityType | varchar(20) | NULL |  |  |  |
| DuplicateEntityId | bigint | NULL |  |  |  |
| DuplicateReason | nvarchar(300) | NULL |  |  |  |
| LeadId | bigint | NULL |  | crm.Leads |  |
| ReviewedBy | bigint | NULL |  |  |  |
| ReviewedAt | datetime2 | NULL |  |  |  |
| RejectReason | nvarchar(500) | NULL |  |  |  |
| ImportError | nvarchar(1000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| RegistryVerified | bit | NULL |  |  |  |
| RegistryName | nvarchar(300) | NULL |  |  |  |
| RegistryNote | nvarchar(500) | NULL |  |  |  |
| BusinessType | varchar(20) | NULL |  |  |  |
| MatchedNeedsJson | nvarchar(1000) | NULL |  |  |  |
| WebsiteText | nvarchar(max) | NULL |  |  |  |
| AiResearchStatus | varchar(20) | NULL |  |  |  |
| AiResearchJson | nvarchar(max) | NULL |  |  |  |
| AiResearchNote | nvarchar(500) | NULL |  |  |  |
| AiResearchModel | varchar(100) | NULL |  |  |  |
| AiResearchedAt | datetime2 | NULL |  |  |  |

Index: `IX_DiscoveryResults_Collected` (CampaignId, CollectedAt); `IX_DiscoveryResults_Lead` (LeadId) WHERE ([LeadId] IS NOT NULL); `IX_DiscoveryResults_SourceExternal` (SourceCode, ExternalId); `IX_DiscoveryResults_Status` (CampaignId, Status, FitScore); `UX_DiscoveryResults_External` (CampaignId, SourceCode, ExternalId) UNIQUE

### discovery.SourceRequestLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| SourceCode | varchar(50) | NOT NULL |  |  |  |
| Operation | varchar(20) | NOT NULL |  |  |  |
| CampaignId | bigint | NULL |  | discovery.Campaigns |  |
| RunId | bigint | NULL |  | discovery.CampaignRuns |  |
| RequestText | nvarchar(500) | NULL |  |  |  |
| Success | bit | NOT NULL |  |  |  |
| HttpStatus | int | NULL |  |  |  |
| RequestCount | int | NOT NULL |  |  |  |
| ResultCount | int | NOT NULL |  |  |  |
| DurationMs | int | NOT NULL |  |  |  |
| ErrorMessage | nvarchar(1000) | NULL |  |  |  |
| UsageDate | date | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_DiscoverySourceRequestLogs_Created` (SourceCode, CreatedAt); `IX_DiscoverySourceRequestLogs_Day` (SourceCode, UsageDate); `IX_DiscoverySourceRequestLogs_Run` (RunId) WHERE ([RunId] IS NOT NULL)

### discovery.Sources

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| SourceType | varchar(20) | NOT NULL |  |  |  |
| Role | varchar(20) | NOT NULL |  |  |  |
| ConfigJson | nvarchar(max) | NULL |  |  |  |
| SecretsEnc | nvarchar(max) | NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| TermsNote | nvarchar(1000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| RateLimitPerMinute | int | NULL |  |  |  |
| DailyQuota | int | NULL |  |  |  |

Index: `UQ_DiscoverySources_Code` (Code) UNIQUE


## Schema `intg`

Tích hợp website: ứng dụng tích hợp (API key/HMAC), nhật ký request, webhook, đồng bộ hai chiều.

```mermaid
erDiagram
    intg_IntegrationApiKeys {
        bigint Id PK
        bigint ApplicationId FK
    }
    intg_IntegrationApplications {
        bigint Id PK
        bigint DefaultOwnerUserId FK
    }
    intg_IntegrationOAuthTokens {
        bigint Id PK
        bigint ApplicationId FK
        bigint ApiKeyId FK
    }
    intg_IntegrationRequests {
        bigint Id PK
        bigint ApplicationId FK
    }
    intg_IntegrationSyncLogs {
        bigint Id PK
        bigint ApplicationId FK
        bigint SubscriptionId FK
        bigint RedeliveryOfId FK
    }
    intg_WebhookEvents {
        bigint Id PK
        bigint ApplicationId FK
    }
    intg_WebhookSubscriptions {
        bigint Id PK
        bigint ApplicationId FK
    }
    intg_IntegrationApplications ||--o{ intg_IntegrationApiKeys : "ApplicationId"
    sec_Users |o--o{ intg_IntegrationApplications : "DefaultOwnerUserId"
    intg_IntegrationApiKeys ||--o{ intg_IntegrationOAuthTokens : "ApiKeyId"
    intg_IntegrationApplications ||--o{ intg_IntegrationOAuthTokens : "ApplicationId"
    intg_IntegrationApplications ||--o{ intg_IntegrationRequests : "ApplicationId"
    intg_IntegrationApplications ||--o{ intg_IntegrationSyncLogs : "ApplicationId"
    intg_IntegrationSyncLogs |o--o{ intg_IntegrationSyncLogs : "RedeliveryOfId"
    intg_WebhookSubscriptions |o--o{ intg_IntegrationSyncLogs : "SubscriptionId"
    intg_IntegrationApplications ||--o{ intg_WebhookEvents : "ApplicationId"
    intg_IntegrationApplications ||--o{ intg_WebhookSubscriptions : "ApplicationId"
```

### intg.IntegrationApiKeys

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ApplicationId | bigint | NOT NULL |  | intg.IntegrationApplications |  |
| KeyPrefix | varchar(16) | NOT NULL |  |  |  |
| KeyHash | char(64) | NOT NULL |  |  |  |
| HmacSecretEnc | nvarchar(500) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ExpiresAt | datetime2 | NULL |  |  |  |
| LastUsedAt | datetime2 | NULL |  |  |  |
| LastUsedIp | varchar(64) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| RevokedAt | datetime2 | NULL |  |  |  |
| RevokedBy | bigint | NULL |  |  |  |
| RevokeReason | nvarchar(500) | NULL |  |  |  |

Index: `IX_IntgApiKeys_App` (ApplicationId, Status); `UX_IntgApiKeys_Prefix` (KeyPrefix) UNIQUE

### intg.IntegrationApplications

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Website | nvarchar(300) | NULL |  |  |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| ApiKeyPrefix | varchar(16) | NULL |  |  |  |
| ApiKeyHash | char(64) | NULL |  |  |  |
| HmacSecretEnc | nvarchar(500) | NULL |  |  |  |
| RequireSignature | bit | NOT NULL |  |  |  |
| IpAllowlist | nvarchar(1000) | NULL |  |  |  |
| RateLimitPerMinute | int | NOT NULL |  |  |  |
| CallbackUrl | nvarchar(500) | NULL |  |  |  |
| CallbackSecretEnc | nvarchar(500) | NULL |  |  |  |
| SyncEnabled | bit | NOT NULL |  |  |  |
| SyncEventsCsv | nvarchar(1000) | NULL |  |  |  |
| DefaultOwnerUserId | bigint | NULL |  | sec.Users |  |
| IsActive | bit | NOT NULL |  |  |  |
| KeyRotatedAt | datetime2 | NULL |  |  |  |
| LastRequestAt | datetime2 | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| ScopesCsv | varchar(500) | NULL |  |  |  |
| Description | nvarchar(1000) | NULL |  |  |  |

Index: `UQ_IntegrationApplications_Code` (Code) UNIQUE; `UX_IntgApps_KeyPrefix` (ApiKeyPrefix) UNIQUE WHERE ([ApiKeyPrefix] IS NOT NULL)

### intg.IntegrationOAuthTokens

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TokenId | uniqueidentifier | NOT NULL |  |  |  |
| ApplicationId | bigint | NOT NULL |  | intg.IntegrationApplications |  |
| ApiKeyId | bigint | NOT NULL |  | intg.IntegrationApiKeys |  |
| ScopesCsv | nvarchar(500) | NOT NULL |  |  |  |
| IssuedAt | datetime2 | NOT NULL |  |  |  |
| ExpiresAt | datetime2 | NOT NULL |  |  |  |
| ClientIp | nvarchar(64) | NULL |  |  |  |
| LastUsedAt | datetime2 | NULL |  |  |  |
| RevokedAt | datetime2 | NULL |  |  |  |
| RevokedReason | nvarchar(100) | NULL |  |  |  |

Index: `IX_IntegrationOAuthTokens_App` (ApplicationId, IssuedAt); `UX_IntegrationOAuthTokens_TokenId` (TokenId) UNIQUE

### intg.IntegrationRequests

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ApplicationId | bigint | NOT NULL |  | intg.IntegrationApplications |  |
| Endpoint | varchar(100) | NOT NULL |  |  |  |
| IdempotencyKey | varchar(100) | NOT NULL |  |  |  |
| RequestHash | char(64) | NOT NULL |  |  |  |
| PayloadJson | nvarchar(max) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ResultEntityType | varchar(30) | NULL |  |  |  |
| ResultEntityId | bigint | NULL |  |  |  |
| ResultJson | nvarchar(max) | NULL |  |  |  |
| IsDuplicateLead | bit | NOT NULL |  |  |  |
| ErrorMessage | nvarchar(2000) | NULL |  |  |  |
| IpAddress | varchar(64) | NULL |  |  |  |
| UserAgent | nvarchar(300) | NULL |  |  |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |
| ProcessedAt | datetime2 | NULL |  |  |  |
| ClientIdempotencyKey | varchar(100) | NULL |  |  |  |
| HttpStatus | int | NULL |  |  |  |

Index: `IX_IntgRequests_App_ReceivedAt` (ApplicationId, ReceivedAt); `IX_IntgRequests_ReceivedAt` (ReceivedAt); `UQ_IntgRequests_Idempotency` (ApplicationId, IdempotencyKey) UNIQUE

### intg.IntegrationSyncLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ApplicationId | bigint | NOT NULL |  | intg.IntegrationApplications |  |
| EventType | varchar(100) | NOT NULL |  |  |  |
| EntityType | varchar(30) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| ExternalRef | nvarchar(200) | NULL |  |  |  |
| PayloadJson | nvarchar(max) | NOT NULL |  |  |  |
| PayloadHash | char(64) | NOT NULL |  |  |  |
| OriginApplicationId | bigint | NULL |  |  |  |
| DomainEventId | bigint | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Attempts | int | NOT NULL |  |  |  |
| NextAttemptAt | datetime2 | NOT NULL |  |  |  |
| LockedUntil | datetime2 | NULL |  |  |  |
| ResponseStatus | int | NULL |  |  |  |
| LastError | nvarchar(2000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| SentAt | datetime2 | NULL |  |  |  |
| SubscriptionId | bigint | NULL |  | intg.WebhookSubscriptions |  |
| RedeliveryOfId | bigint | NULL |  | intg.IntegrationSyncLogs |  |

Index: `IX_SyncLogs_App_CreatedAt` (ApplicationId, CreatedAt); `IX_SyncLogs_CreatedAt` (CreatedAt); `IX_SyncLogs_Pending` (Status, NextAttemptAt) WHERE ([Status] IN ('PENDING', 'FAILED')); `IX_SyncLogs_Subscription` (SubscriptionId, CreatedAt) WHERE ([SubscriptionId] IS NOT NULL); `UX_SyncLogs_Dedupe` (ApplicationId, SubscriptionId, EventType, EntityId, PayloadHash) UNIQUE WHERE ([RedeliveryOfId] IS NULL)

### intg.WebhookEvents

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ApplicationId | bigint | NOT NULL |  | intg.IntegrationApplications |  |
| EventId | varchar(100) | NOT NULL |  |  |  |
| EventType | varchar(100) | NOT NULL |  |  |  |
| OccurredAt | datetime2 | NULL |  |  |  |
| PayloadJson | nvarchar(max) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| LeadId | bigint | NULL |  |  |  |
| ErrorMessage | nvarchar(2000) | NULL |  |  |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |
| ProcessedAt | datetime2 | NULL |  |  |  |

Index: `IX_WebhookEvents_ReceivedAt` (ReceivedAt); `UQ_WebhookEvents` (ApplicationId, EventId) UNIQUE

### intg.WebhookSubscriptions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ApplicationId | bigint | NOT NULL |  | intg.IntegrationApplications |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Url | nvarchar(500) | NOT NULL |  |  |  |
| SecretEnc | nvarchar(500) | NOT NULL |  |  |  |
| EventTypesCsv | varchar(1000) | NOT NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| LastDeliveryAt | datetime2 | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_WebhookSubs_App` (ApplicationId, IsActive)


## Schema `mkt`

Marketing: mẫu tin, nhật ký gửi, huỷ đăng ký, phân khúc, chiến dịch, người nhận, tracking, tag.

```mermaid
erDiagram
    mkt_CampaignEvents {
        bigint Id PK
        bigint CampaignId FK
        bigint RecipientId FK
        bigint LinkId FK
    }
    mkt_CampaignLinks {
        bigint Id PK
        bigint CampaignId FK
    }
    mkt_CampaignRecipients {
        bigint Id PK
        bigint CampaignId FK
    }
    mkt_Campaigns {
        bigint Id PK
        bigint TemplateId FK
        bigint SegmentId FK
        bigint OwnerUserId FK
        bigint ApprovedBy FK
    }
    mkt_CampaignVariants {
        bigint Id PK
        bigint CampaignId FK
    }
    mkt_ContactReminderPreferences {
        bigint ContactId PK
    }
    mkt_EmailDomainDnsRecords {
        bigint Id PK
        bigint DomainId FK
    }
    mkt_EmailProviderEvents {
        bigint Id PK
    }
    mkt_EmailSendingDomains {
        bigint Id PK
    }
    mkt_EmailSoftBounces {
        nvarchar Email PK
    }
    mkt_EmailSuppressions {
        bigint Id PK
    }
    mkt_EntityTags {
        bigint Id PK
    }
    mkt_InboundMessages {
        bigint Id PK
        bigint RelatedDeliveryLogId FK
        bigint ActivityId FK
    }
    mkt_MessageDeliveryLogs {
        bigint Id PK
    }
    mkt_MessageReplies {
        bigint Id PK
        bigint LeadId FK
        bigint ContactId FK
        bigint CustomerId FK
        bigint InReplyToDeliveryLogId FK
        bigint CampaignId FK
        bigint SourceApplicationId FK
        bigint RecordedBy FK
    }
    mkt_MessageTemplates {
        bigint Id PK
    }
    mkt_NurtureEnrollments {
        bigint Id PK
        bigint SequenceId FK
        bigint LeadId FK
        bigint SegmentId FK
        bigint NextStepId FK
    }
    mkt_NurtureEvents {
        bigint Id PK
        bigint EnrollmentId FK
    }
    mkt_NurtureLinks {
        bigint Id PK
        bigint StepRunId FK
    }
    mkt_NurtureSequences {
        bigint Id PK
        bigint OwnerUserId FK
    }
    mkt_NurtureStepRuns {
        bigint Id PK
        bigint EnrollmentId FK
        bigint StepId FK
    }
    mkt_NurtureSteps {
        bigint Id PK
        bigint SequenceId FK
        bigint TemplateId FK
    }
    mkt_OtpChallenges {
        bigint Id PK
        bigint UserId FK
    }
    mkt_PhoneVerifications {
        bigint UserId PK
    }
    mkt_ProviderCallbacks {
        bigint Id PK
        bigint DeliveryLogId FK
    }
    mkt_Segments {
        bigint Id PK
        bigint OwnerUserId FK
    }
    mkt_UnsubscribeRecords {
        bigint Id PK
    }
    mkt_ZaloOaConnections {
        int Id PK
        bigint ConnectedBy FK
    }
    mkt_ZaloOauthStates {
        varchar State PK
        bigint UserId FK
    }
    mkt_ZaloUsers {
        varchar ZaloUserId PK
    }
    mkt_ZnsTemplates {
        bigint Id PK
    }
    mkt_Campaigns ||--o{ mkt_CampaignEvents : "CampaignId"
    mkt_CampaignLinks |o--o{ mkt_CampaignEvents : "LinkId"
    mkt_CampaignRecipients ||--o{ mkt_CampaignEvents : "RecipientId"
    mkt_Campaigns ||--o{ mkt_CampaignLinks : "CampaignId"
    mkt_Campaigns ||--o{ mkt_CampaignRecipients : "CampaignId"
    sec_Users |o--o{ mkt_Campaigns : "ApprovedBy"
    sec_Users |o--o{ mkt_Campaigns : "OwnerUserId"
    mkt_Segments |o--o{ mkt_Campaigns : "SegmentId"
    mkt_MessageTemplates ||--o{ mkt_Campaigns : "TemplateId"
    mkt_Campaigns ||--o{ mkt_CampaignVariants : "CampaignId"
    crm_Contacts ||--o{ mkt_ContactReminderPreferences : "ContactId"
    mkt_EmailSendingDomains ||--o{ mkt_EmailDomainDnsRecords : "DomainId"
    crm_Activities |o--o{ mkt_InboundMessages : "ActivityId"
    mkt_MessageDeliveryLogs |o--o{ mkt_InboundMessages : "RelatedDeliveryLogId"
    mkt_Campaigns |o--o{ mkt_MessageReplies : "CampaignId"
    crm_Contacts |o--o{ mkt_MessageReplies : "ContactId"
    crm_Customers |o--o{ mkt_MessageReplies : "CustomerId"
    mkt_MessageDeliveryLogs |o--o{ mkt_MessageReplies : "InReplyToDeliveryLogId"
    crm_Leads |o--o{ mkt_MessageReplies : "LeadId"
    sec_Users |o--o{ mkt_MessageReplies : "RecordedBy"
    intg_IntegrationApplications |o--o{ mkt_MessageReplies : "SourceApplicationId"
    crm_Leads ||--o{ mkt_NurtureEnrollments : "LeadId"
    mkt_NurtureSteps |o--o{ mkt_NurtureEnrollments : "NextStepId"
    mkt_Segments |o--o{ mkt_NurtureEnrollments : "SegmentId"
    mkt_NurtureSequences ||--o{ mkt_NurtureEnrollments : "SequenceId"
    mkt_NurtureEnrollments ||--o{ mkt_NurtureEvents : "EnrollmentId"
    mkt_NurtureStepRuns ||--o{ mkt_NurtureLinks : "StepRunId"
    sec_Users |o--o{ mkt_NurtureSequences : "OwnerUserId"
    mkt_NurtureEnrollments ||--o{ mkt_NurtureStepRuns : "EnrollmentId"
    mkt_NurtureSteps ||--o{ mkt_NurtureStepRuns : "StepId"
    mkt_NurtureSequences ||--o{ mkt_NurtureSteps : "SequenceId"
    mkt_MessageTemplates ||--o{ mkt_NurtureSteps : "TemplateId"
    sec_Users |o--o{ mkt_OtpChallenges : "UserId"
    sec_Users ||--o{ mkt_PhoneVerifications : "UserId"
    mkt_MessageDeliveryLogs |o--o{ mkt_ProviderCallbacks : "DeliveryLogId"
    sec_Users |o--o{ mkt_Segments : "OwnerUserId"
    sec_Users |o--o{ mkt_ZaloOaConnections : "ConnectedBy"
    sec_Users ||--o{ mkt_ZaloOauthStates : "UserId"
```

### mkt.CampaignEvents

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | mkt.Campaigns |  |
| RecipientId | bigint | NOT NULL |  | mkt.CampaignRecipients |  |
| EventType | varchar(10) | NOT NULL |  |  |  |
| LinkId | bigint | NULL |  | mkt.CampaignLinks |  |
| IpAddress | varchar(64) | NULL |  |  |  |
| UserAgent | nvarchar(500) | NULL |  |  |  |
| OccurredAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_CampaignEvents_Campaign` (CampaignId, EventType, RecipientId); `IX_CampaignEvents_RecipientLink` (RecipientId, LinkId) WHERE ([LinkId] IS NOT NULL)

### mkt.CampaignLinks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | mkt.Campaigns |  |
| LinkKey | varchar(50) | NOT NULL |  |  |  |
| Url | nvarchar(2000) | NOT NULL |  |  |  |
| TargetUrl | nvarchar(2400) | NOT NULL |  |  |  |
| AppendUtm | bit | NOT NULL |  |  |  |
| IsAuto | bit | NOT NULL |  |  |  |

Index: `UQ_CampaignLinks` (CampaignId, LinkKey) UNIQUE

### mkt.CampaignRecipients

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | mkt.Campaigns |  |
| Recipient | nvarchar(256) | NOT NULL |  |  |  |
| EntityType | varchar(20) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| LeadId | bigint | NULL |  |  |  |
| ContactId | bigint | NULL |  |  |  |
| CustomerId | bigint | NULL |  |  |  |
| FullName | nvarchar(200) | NULL |  |  |  |
| VariantKey | varchar(10) | NULL |  |  |  |
| Status | varchar(10) | NOT NULL |  |  |  |
| SkipReason | varchar(50) | NULL |  |  |  |
| Error | nvarchar(2000) | NULL |  |  |  |
| DeliveryLogId | bigint | NULL |  |  |  |
| SendAttemptNo | int | NOT NULL |  |  |  |
| Attempts | int | NOT NULL |  |  |  |
| LockedUntil | datetime2 | NULL |  |  |  |
| LastAttemptAt | datetime2 | NULL |  |  |  |
| SentAt | datetime2 | NULL |  |  |  |
| FirstOpenedAt | datetime2 | NULL |  |  |  |
| OpenCount | int | NOT NULL |  |  |  |
| FirstClickedAt | datetime2 | NULL |  |  |  |
| ClickCount | int | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_CampaignRecipients_Contact` (ContactId) WHERE ([ContactId] IS NOT NULL); `IX_CampaignRecipients_DeliveryLog` (DeliveryLogId) WHERE ([DeliveryLogId] IS NOT NULL); `IX_CampaignRecipients_Lead` (LeadId) WHERE ([LeadId] IS NOT NULL); `IX_CampaignRecipients_Status` (CampaignId, Status, Id); `UQ_CampaignRecipients` (CampaignId, Recipient) UNIQUE

### mkt.Campaigns

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Objective | nvarchar(1000) | NULL |  |  |  |
| Channel | varchar(10) | NOT NULL |  |  |  |
| TemplateId | bigint | NOT NULL |  | mkt.MessageTemplates |  |
| Language | varchar(5) | NOT NULL |  |  |  |
| SegmentId | bigint | NULL |  | mkt.Segments |  |
| ScheduledAt | datetime2 | NULL |  |  |  |
| ThrottlePerMinute | int | NOT NULL |  |  |  |
| Budget | decimal(18,2) | NULL |  |  |  |
| ActualCost | decimal(18,2) | NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| AudienceCount | int | NOT NULL |  |  |  |
| AudienceBuiltAt | datetime2 | NULL |  |  |  |
| AudienceMatched | int | NULL |  |  |  |
| AudienceDefinitionJson | nvarchar(max) | NULL |  |  |  |
| ExclusionsJson | nvarchar(1000) | NULL |  |  |  |
| ApprovalRequired | bit | NOT NULL |  |  |  |
| ApprovedBy | bigint | NULL |  | sec.Users |  |
| ApprovedAt | datetime2 | NULL |  |  |  |
| ApprovalNote | nvarchar(1000) | NULL |  |  |  |
| StartedAt | datetime2 | NULL |  |  |  |
| CompletedAt | datetime2 | NULL |  |  |  |
| PausedAt | datetime2 | NULL |  |  |  |
| PauseReason | nvarchar(1000) | NULL |  |  |  |
| CancelledAt | datetime2 | NULL |  |  |  |
| CancelReason | nvarchar(1000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| AutoTracking | bit | NOT NULL |  |  |  |

Index: `IX_Campaigns_Owner` (OwnerUserId) WHERE ([IsDeleted]=(0)); `IX_Campaigns_Status` (Status, ScheduledAt) WHERE ([IsDeleted]=(0)); `UX_Campaigns_Code` (Code) UNIQUE

### mkt.CampaignVariants

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CampaignId | bigint | NOT NULL |  | mkt.Campaigns |  |
| VariantKey | varchar(10) | NOT NULL |  |  |  |
| Subject | nvarchar(300) | NOT NULL |  |  |  |
| SplitPercent | int | NOT NULL |  |  |  |

Index: `UQ_CampaignVariants` (CampaignId, VariantKey) UNIQUE

### mkt.ContactReminderPreferences

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| ContactId | bigint | NOT NULL | PK | crm.Contacts |  |
| AppointmentReminders | bit | NOT NULL |  |  |  |
| PaymentReminders | bit | NOT NULL |  |  |  |
| Channel | varchar(20) | NOT NULL |  |  |  |
| Phone | varchar(20) | NULL |  |  |  |
| Source | varchar(10) | NOT NULL |  |  |  |
| OptInAt | datetime2 | NULL |  |  |  |
| UpdatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| ServiceNotices | bit | NOT NULL |  |  |  |

### mkt.EmailDomainDnsRecords

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| DomainId | bigint | NOT NULL |  | mkt.EmailSendingDomains |  |
| Purpose | varchar(20) | NOT NULL |  |  |  |
| RecordType | varchar(10) | NOT NULL |  |  |  |
| Host | varchar(255) | NOT NULL |  |  |  |
| ExpectedValue | nvarchar(2000) | NOT NULL |  |  |  |
| MatchMode | varchar(20) | NOT NULL |  |  |  |
| IsRequired | bit | NOT NULL |  |  |  |
| Source | varchar(20) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| FoundValue | nvarchar(2000) | NULL |  |  |  |
| CheckedAt | datetime2 | NULL |  |  |  |
| SortOrder | int | NOT NULL |  |  |  |

Index: `IX_EmailDomainDnsRecords_Domain` (DomainId, SortOrder)

### mkt.EmailProviderEvents

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Provider | varchar(20) | NOT NULL |  |  |  |
| EventKey | varchar(200) | NOT NULL |  |  |  |
| EventType | varchar(20) | NOT NULL |  |  |  |
| RawType | varchar(50) | NULL |  |  |  |
| Recipient | nvarchar(256) | NULL |  |  |  |
| ProviderMessageId | nvarchar(200) | NULL |  |  |  |
| DeliveryLogId | bigint | NULL |  |  |  |
| Outcome | varchar(30) | NOT NULL |  |  |  |
| Detail | nvarchar(1000) | NULL |  |  |  |
| OccurredAt | datetime2 | NULL |  |  |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_EmailProviderEvents_Log` (DeliveryLogId) WHERE ([DeliveryLogId] IS NOT NULL); `IX_EmailProviderEvents_Received` (ReceivedAt); `UX_EmailProviderEvents_Key` (Provider, EventKey) UNIQUE

### mkt.EmailSendingDomains

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Domain | varchar(253) | NOT NULL |  |  |  |
| Provider | varchar(20) | NOT NULL |  |  |  |
| FromEmail | nvarchar(256) | NOT NULL |  |  |  |
| FromName | nvarchar(200) | NULL |  |  |  |
| ReplyTo | nvarchar(256) | NULL |  |  |  |
| IsDefault | bit | NOT NULL |  |  |  |
| SpfInclude | varchar(200) | NULL |  |  |  |
| DkimSelector | varchar(63) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ProviderDomainId | nvarchar(100) | NULL |  |  |  |
| ProviderSyncedAt | datetime2 | NULL |  |  |  |
| LastCheckedAt | datetime2 | NULL |  |  |  |
| VerifiedAt | datetime2 | NULL |  |  |  |
| LastError | nvarchar(1000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_EmailSendingDomains_Default` (IsDefault) UNIQUE WHERE ([IsDefault]=(1) AND [IsDeleted]=(0)); `UX_EmailSendingDomains_Domain` (Domain) UNIQUE WHERE ([IsDeleted]=(0))

### mkt.EmailSoftBounces

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Email | nvarchar(256) | NOT NULL | PK |  |  |
| BounceCount | int | NOT NULL |  |  |  |
| FirstBounceAt | datetime2 | NOT NULL |  |  |  |
| LastBounceAt | datetime2 | NOT NULL |  |  |  |
| LastDetail | nvarchar(1000) | NULL |  |  |  |

### mkt.EmailSuppressions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Email | nvarchar(256) | NOT NULL |  |  |  |
| Reason | varchar(20) | NOT NULL |  |  |  |
| Detail | nvarchar(1000) | NULL |  |  |  |
| Source | varchar(30) | NOT NULL |  |  |  |
| DeliveryLogId | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_EmailSuppressions_Reason` (Reason, CreatedAt); `UQ_EmailSuppressions_Email` (Email) UNIQUE

### mkt.EntityTags

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EntityType | varchar(20) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| Tag | nvarchar(50) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_EntityTags_Tag` (Tag, EntityType); `UQ_EntityTags` (EntityType, EntityId, Tag) UNIQUE

### mkt.InboundMessages

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Channel | varchar(10) | NOT NULL |  |  |  |
| ProviderUserId | varchar(64) | NULL |  |  |  |
| ProviderMessageId | varchar(100) | NULL |  |  |  |
| Phone | varchar(20) | NULL |  |  |  |
| EntityType | varchar(20) | NULL |  |  |  |
| EntityId | bigint | NULL |  |  |  |
| CustomerId | bigint | NULL |  |  |  |
| MessageType | varchar(40) | NOT NULL |  |  |  |
| Text | nvarchar(4000) | NULL |  |  |  |
| AttachmentsJson | nvarchar(max) | NULL |  |  |  |
| RelatedDeliveryLogId | bigint | NULL |  | mkt.MessageDeliveryLogs |  |
| CampaignId | bigint | NULL |  |  |  |
| ActivityId | bigint | NULL |  | crm.Activities |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_InboundMessages_Entity` (EntityType, EntityId, ReceivedAt); `UX_InboundMessages_Provider` (Channel, ProviderMessageId) UNIQUE WHERE ([ProviderMessageId] IS NOT NULL)

### mkt.MessageDeliveryLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Channel | varchar(10) | NOT NULL |  |  |  |
| Purpose | varchar(20) | NOT NULL |  |  |  |
| Provider | varchar(50) | NULL |  |  |  |
| Recipient | nvarchar(256) | NOT NULL |  |  |  |
| TemplateCode | varchar(80) | NULL |  |  |  |
| Subject | nvarchar(300) | NULL |  |  |  |
| Body | nvarchar(max) | NULL |  |  |  |
| EntityType | varchar(30) | NULL |  |  |  |
| EntityId | bigint | NULL |  |  |  |
| WorkflowExecutionId | bigint | NULL |  |  |  |
| DedupeKey | varchar(200) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| BlockReason | varchar(50) | NULL |  |  |  |
| ProviderMessageId | nvarchar(200) | NULL |  |  |  |
| Error | nvarchar(2000) | NULL |  |  |  |
| Cost | decimal(18,2) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| SentAt | datetime2 | NULL |  |  |  |
| FromEmail | nvarchar(256) | NULL |  |  |  |
| DeliveredAt | datetime2 | NULL |  |  |  |
| BouncedAt | datetime2 | NULL |  |  |  |
| BounceType | varchar(10) | NULL |  |  |  |
| ComplainedAt | datetime2 | NULL |  |  |  |
| OpenedAt | datetime2 | NULL |  |  |  |
| ClickedAt | datetime2 | NULL |  |  |  |
| LastEventAt | datetime2 | NULL |  |  |  |

Index: `IX_MessageDeliveryLogs_Cap` (Recipient, Purpose, CreatedAt); `IX_MessageDeliveryLogs_Entity` (EntityType, EntityId); `IX_MessageDeliveryLogs_Exec` (WorkflowExecutionId) WHERE ([WorkflowExecutionId] IS NOT NULL); `IX_MessageDeliveryLogs_ProviderMessageId` (ProviderMessageId) WHERE ([ProviderMessageId] IS NOT NULL); `IX_MessageDeliveryLogs_Recipient` (Recipient, Channel, CreatedAt); `IX_Rpt_Delivery_CreatedAt` (CreatedAt); `UX_MessageDeliveryLogs_Dedupe` (DedupeKey) UNIQUE WHERE ([DedupeKey] IS NOT NULL)

### mkt.MessageReplies

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Channel | varchar(10) | NOT NULL |  |  |  |
| Sender | nvarchar(256) | NOT NULL |  |  |  |
| LeadId | bigint | NULL |  | crm.Leads |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| CustomerId | bigint | NULL |  | crm.Customers |  |
| InReplyToDeliveryLogId | bigint | NULL |  | mkt.MessageDeliveryLogs |  |
| CampaignId | bigint | NULL |  | mkt.Campaigns |  |
| Subject | nvarchar(300) | NULL |  |  |  |
| Snippet | nvarchar(1000) | NULL |  |  |  |
| Source | varchar(20) | NOT NULL |  |  |  |
| SourceApplicationId | bigint | NULL |  | intg.IntegrationApplications |  |
| ExternalMessageId | nvarchar(200) | NULL |  |  |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |
| RecordedBy | bigint | NULL |  | sec.Users |  |
| Note | nvarchar(500) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_MessageReplies_Contact` (ContactId, ReceivedAt) WHERE ([ContactId] IS NOT NULL); `IX_MessageReplies_Customer` (CustomerId, ReceivedAt) WHERE ([CustomerId] IS NOT NULL); `IX_MessageReplies_Lead` (LeadId, ReceivedAt) WHERE ([LeadId] IS NOT NULL); `IX_MessageReplies_Sender` (Sender, Channel, ReceivedAt); `UX_MessageReplies_External` (SourceApplicationId, ExternalMessageId) UNIQUE WHERE ([ExternalMessageId] IS NOT NULL AND [SourceApplicationId] IS NOT NULL)

### mkt.MessageTemplates

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(80) | NOT NULL |  |  |  |
| Channel | varchar(10) | NOT NULL |  |  |  |
| Purpose | varchar(20) | NOT NULL |  |  |  |
| Language | varchar(5) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Subject | nvarchar(300) | NULL |  |  |  |
| Body | nvarchar(max) | NOT NULL |  |  |  |
| ProviderTemplateId | nvarchar(100) | NULL |  |  |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| DesignJson | nvarchar(max) | NULL |  |  |  |
| TextBody | nvarchar(max) | NULL |  |  |  |

Index: `UX_MessageTemplates` (Code, Channel, Language) UNIQUE WHERE ([IsDeleted]=(0))

### mkt.NurtureEnrollments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| SequenceId | bigint | NOT NULL |  | mkt.NurtureSequences |  |
| LeadId | bigint | NOT NULL |  | crm.Leads |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Source | varchar(20) | NOT NULL |  |  |  |
| SegmentId | bigint | NULL |  | mkt.Segments |  |
| NextStepId | bigint | NULL |  | mkt.NurtureSteps |  |
| NextDueAt | datetime2 | NULL |  |  |  |
| Deferrals | int | NOT NULL |  |  |  |
| SendAttemptNo | int | NOT NULL |  |  |  |
| LockedUntil | datetime2 | NULL |  |  |  |
| LastSentAt | datetime2 | NULL |  |  |  |
| RepliedAt | datetime2 | NULL |  |  |  |
| ExitReason | varchar(30) | NULL |  |  |  |
| ExitNote | nvarchar(500) | NULL |  |  |  |
| ExitedAt | datetime2 | NULL |  |  |  |
| CompletedAt | datetime2 | NULL |  |  |  |
| EnrolledAt | datetime2 | NOT NULL |  |  |  |
| EnrolledBy | bigint | NULL |  |  |  |

Index: `IX_NurtureEnrollments_Due` (Status, NextDueAt) WHERE ([Status]='ACTIVE'); `IX_NurtureEnrollments_Lead` (LeadId, Status); `UX_NurtureEnrollments_Active` (SequenceId, LeadId) UNIQUE WHERE ([Status]='ACTIVE')

### mkt.NurtureEvents

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EnrollmentId | bigint | NOT NULL |  | mkt.NurtureEnrollments |  |
| StepId | bigint | NULL |  |  |  |
| EventType | varchar(20) | NOT NULL |  |  |  |
| Detail | nvarchar(1000) | NULL |  |  |  |
| UserId | bigint | NULL |  |  |  |
| OccurredAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_NurtureEvents_Enrollment` (EnrollmentId, Id)

### mkt.NurtureLinks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| StepRunId | bigint | NOT NULL |  | mkt.NurtureStepRuns |  |
| Url | nvarchar(2000) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_NurtureLinks_Run` (StepRunId)

### mkt.NurtureSequences

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Description | nvarchar(1000) | NULL |  |  |  |
| Language | varchar(5) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| AutoEnroll | bit | NOT NULL |  |  |  |
| AutoStatuses | varchar(200) | NULL |  |  |  |
| AutoMinScore | int | NULL |  |  |  |
| AutoMaxScore | int | NULL |  |  |  |
| AutoGrades | varchar(50) | NULL |  |  |  |
| AutoProductLines | varchar(200) | NULL |  |  |  |
| ExitOnReply | bit | NOT NULL |  |  |  |
| ExitOnConverted | bit | NOT NULL |  |  |  |
| ExitOnUnsubscribe | bit | NOT NULL |  |  |  |
| ExitOnOpportunity | bit | NOT NULL |  |  |  |
| ExitOnDisqualified | bit | NOT NULL |  |  |  |
| SendWindowStartHour | tinyint | NOT NULL |  |  |  |
| SendWindowEndHour | tinyint | NOT NULL |  |  |  |
| SendDays | char(7) | NOT NULL |  |  |  |
| SkipHolidays | bit | NOT NULL |  |  |  |
| ActivatedAt | datetime2 | NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_NurtureSequences_Name` (Name) UNIQUE WHERE ([IsDeleted]=(0))

### mkt.NurtureStepRuns

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EnrollmentId | bigint | NOT NULL |  | mkt.NurtureEnrollments |  |
| StepId | bigint | NOT NULL |  | mkt.NurtureSteps |  |
| Channel | varchar(10) | NOT NULL |  |  |  |
| Recipient | nvarchar(256) | NULL |  |  |  |
| Status | varchar(10) | NOT NULL |  |  |  |
| SkipReason | varchar(50) | NULL |  |  |  |
| Error | nvarchar(2000) | NULL |  |  |  |
| DeliveryLogId | bigint | NULL |  |  |  |
| ScheduledAt | datetime2 | NULL |  |  |  |
| ProcessedAt | datetime2 | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| FirstOpenedAt | datetime2 | NULL |  |  |  |
| OpenCount | int | NOT NULL |  |  |  |
| FirstClickedAt | datetime2 | NULL |  |  |  |
| ClickCount | int | NOT NULL |  |  |  |
| RepliedAt | datetime2 | NULL |  |  |  |

Index: `IX_NurtureStepRuns_Step` (StepId, Status); `UQ_NurtureStepRuns` (EnrollmentId, StepId) UNIQUE

### mkt.NurtureSteps

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| SequenceId | bigint | NOT NULL |  | mkt.NurtureSequences |  |
| SortOrder | int | NOT NULL |  |  |  |
| Name | nvarchar(200) | NULL |  |  |  |
| Channel | varchar(10) | NOT NULL |  |  |  |
| TemplateId | bigint | NOT NULL |  | mkt.MessageTemplates |  |
| DelayDays | int | NOT NULL |  |  |  |
| DelayHours | int | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_NurtureSteps_Sequence` (SequenceId, SortOrder) WHERE ([IsDeleted]=(0))

### mkt.OtpChallenges

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Purpose | varchar(30) | NOT NULL |  |  |  |
| Phone | varchar(20) | NOT NULL |  |  |  |
| UserId | bigint | NULL |  | sec.Users |  |
| CodeHash | varbinary(32) | NOT NULL |  |  |  |
| ExpiresAt | datetime2 | NOT NULL |  |  |  |
| Attempts | int | NOT NULL |  |  |  |
| MaxAttempts | int | NOT NULL |  |  |  |
| ConsumedAt | datetime2 | NULL |  |  |  |
| InvalidatedAt | datetime2 | NULL |  |  |  |
| DeliveryLogId | bigint | NULL |  |  |  |
| IpAddress | varchar(64) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_OtpChallenges_Phone` (Phone, CreatedAt); `IX_OtpChallenges_User` (UserId, Purpose, CreatedAt) WHERE ([UserId] IS NOT NULL)

### mkt.PhoneVerifications

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| UserId | bigint | NOT NULL | PK | sec.Users |  |
| Phone | varchar(20) | NOT NULL |  |  |  |
| VerifiedAt | datetime2 | NOT NULL |  |  |  |

### mkt.ProviderCallbacks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Provider | varchar(20) | NOT NULL |  |  |  |
| EventName | varchar(60) | NULL |  |  |  |
| PayloadHash | varbinary(32) | NOT NULL |  |  |  |
| PayloadJson | nvarchar(max) | NULL |  |  |  |
| DeliveryLogId | bigint | NULL |  | mkt.MessageDeliveryLogs |  |
| Outcome | varchar(20) | NOT NULL |  |  |  |
| Note | nvarchar(500) | NULL |  |  |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_ProviderCallbacks_Received` (ReceivedAt); `UQ_ProviderCallbacks` (Provider, PayloadHash) UNIQUE

### mkt.Segments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Description | nvarchar(1000) | NULL |  |  |  |
| EntityType | varchar(20) | NOT NULL |  |  |  |
| DefinitionJson | nvarchar(max) | NOT NULL |  |  |  |
| LastCount | int | NULL |  |  |  |
| LastCountedAt | datetime2 | NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_Segments_Name` (Name) UNIQUE WHERE ([IsDeleted]=(0))

### mkt.UnsubscribeRecords

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Channel | varchar(10) | NOT NULL |  |  |  |
| Recipient | nvarchar(256) | NOT NULL |  |  |  |
| Reason | nvarchar(500) | NULL |  |  |  |
| Source | varchar(50) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `UQ_UnsubscribeRecords` (Channel, Recipient) UNIQUE

### mkt.ZaloOaConnections

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | int | NOT NULL | PK |  |  |
| OaId | varchar(50) | NULL |  |  |  |
| OaName | nvarchar(200) | NULL |  |  |  |
| AccessTokenEnc | nvarchar(max) | NULL |  |  |  |
| RefreshTokenEnc | nvarchar(max) | NULL |  |  |  |
| AccessTokenExpiresAt | datetime2 | NULL |  |  |  |
| RefreshTokenExpiresAt | datetime2 | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| LastRefreshedAt | datetime2 | NULL |  |  |  |
| LastRefreshError | nvarchar(1000) | NULL |  |  |  |
| ConsecutiveFailures | int | NOT NULL |  |  |  |
| ConnectedAt | datetime2 | NULL |  |  |  |
| ConnectedBy | bigint | NULL |  | sec.Users |  |
| UpdatedAt | datetime2 | NOT NULL |  |  |  |

### mkt.ZaloOauthStates

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| State | varchar(64) | NOT NULL | PK |  |  |
| CodeVerifierEnc | nvarchar(1000) | NOT NULL |  |  |  |
| RedirectUri | nvarchar(500) | NOT NULL |  |  |  |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| ExpiresAt | datetime2 | NOT NULL |  |  |  |
| UsedAt | datetime2 | NULL |  |  |  |

### mkt.ZaloUsers

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| ZaloUserId | varchar(64) | NOT NULL | PK |  |  |
| Phone | varchar(20) | NULL |  |  |  |
| Source | varchar(30) | NOT NULL |  |  |  |
| IsFollower | bit | NULL |  |  |  |
| FirstSeenAt | datetime2 | NOT NULL |  |  |  |
| LastSeenAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_ZaloUsers_Phone` (Phone) WHERE ([Phone] IS NOT NULL)

### mkt.ZnsTemplates

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ZaloTemplateId | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(300) | NOT NULL |  |  |  |
| Status | varchar(30) | NOT NULL |  |  |  |
| Quality | varchar(20) | NULL |  |  |  |
| Tag | varchar(30) | NULL |  |  |  |
| Price | decimal(18,2) | NULL |  |  |  |
| PreviewUrl | nvarchar(1000) | NULL |  |  |  |
| ParamsJson | nvarchar(max) | NULL |  |  |  |
| IsAvailable | bit | NOT NULL |  |  |  |
| SyncedAt | datetime2 | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `UQ_ZnsTemplates` (ZaloTemplateId) UNIQUE


## Schema `prj`

Dự án triển khai: checklist mẫu, dự án, thành viên, giai đoạn, công việc (WBS), phụ thuộc, bình luận, phê duyệt, dữ liệu khách gửi.

```mermaid
erDiagram
    prj_ChecklistTemplateItems {
        bigint Id PK
        bigint TemplateId FK
    }
    prj_ChecklistTemplates {
        bigint Id PK
    }
    prj_DataSubmissionHistory {
        bigint Id PK
        bigint SubmissionId FK
        bigint RootSubmissionId FK
        bigint FileId FK
        bigint ActorUserId FK
    }
    prj_DataSubmissions {
        bigint Id PK
        bigint ProjectId FK
        bigint FileId FK
        bigint ReviewedBy FK
        bigint SubmittedBy FK
        bigint RootSubmissionId FK
        bigint PreviousSubmissionId FK
        bigint SupersededById FK
    }
    prj_ProjectApprovalEvents {
        bigint Id PK
        bigint ApprovalId FK
        bigint ActorUserId FK
        bigint FileId FK
    }
    prj_ProjectApprovals {
        bigint Id PK
        bigint ProjectId FK
        bigint TaskId FK
        bigint FileId FK
        bigint RequestedBy FK
        bigint RespondedBy FK
        bigint PreviousApprovalId FK
    }
    prj_ProjectComments {
        bigint Id PK
        bigint ProjectId FK
        bigint TaskId FK
        bigint ParentId FK
        bigint AuthorUserId FK
    }
    prj_ProjectCostEntries {
        bigint Id PK
        bigint ProjectId FK
    }
    prj_ProjectDocumentAccess {
        bigint Id PK
        bigint ProjectId FK
        bigint RootFileId FK
        bigint UserId FK
    }
    prj_ProjectDocumentFolders {
        bigint Id PK
        bigint ProjectId FK
        bigint ParentId FK
    }
    prj_ProjectDocuments {
        bigint FileId PK
        bigint ProjectId FK
        bigint RootFileId FK
        bigint PhaseId FK
        bigint FolderId FK
    }
    prj_ProjectMeetingAttendees {
        bigint Id PK
        bigint MeetingId FK
        bigint UserId FK
        bigint ContactId FK
    }
    prj_ProjectMeetings {
        bigint Id PK
        bigint ProjectId FK
        bigint MinutesFileId FK
        bigint CompletedBy FK
        bigint CancelledBy FK
    }
    prj_ProjectMembers {
        bigint Id PK
        bigint ProjectId FK
        bigint UserId FK
    }
    prj_ProjectPhases {
        bigint Id PK
        bigint ProjectId FK
    }
    prj_Projects {
        bigint Id PK
        bigint CustomerId FK
        bigint ContractId FK
        bigint ProductId FK
        bigint ProjectManagerId FK
    }
    prj_ProjectTaskDependencies {
        bigint Id PK
        bigint PredecessorId FK
        bigint SuccessorId FK
    }
    prj_ProjectTaskHistory {
        bigint Id PK
        bigint ProjectId FK
        bigint TaskId FK
    }
    prj_ProjectTasks {
        bigint Id PK
        bigint ProjectId FK
        bigint PhaseId FK
        bigint ParentTaskId FK
        bigint AssigneeUserId FK
        bigint ReviewerUserId FK
        bigint ApproverUserId FK
    }
    prj_ChecklistTemplates ||--o{ prj_ChecklistTemplateItems : "TemplateId"
    sec_Users ||--o{ prj_DataSubmissionHistory : "ActorUserId"
    core_Files |o--o{ prj_DataSubmissionHistory : "FileId"
    prj_DataSubmissions ||--o{ prj_DataSubmissionHistory : "RootSubmissionId"
    prj_DataSubmissions ||--o{ prj_DataSubmissionHistory : "SubmissionId"
    core_Files ||--o{ prj_DataSubmissions : "FileId"
    prj_DataSubmissions |o--o{ prj_DataSubmissions : "PreviousSubmissionId"
    prj_Projects ||--o{ prj_DataSubmissions : "ProjectId"
    sec_Users |o--o{ prj_DataSubmissions : "ReviewedBy"
    prj_DataSubmissions |o--o{ prj_DataSubmissions : "RootSubmissionId"
    sec_Users ||--o{ prj_DataSubmissions : "SubmittedBy"
    prj_DataSubmissions |o--o{ prj_DataSubmissions : "SupersededById"
    sec_Users |o--o{ prj_ProjectApprovalEvents : "ActorUserId"
    prj_ProjectApprovals ||--o{ prj_ProjectApprovalEvents : "ApprovalId"
    core_Files |o--o{ prj_ProjectApprovalEvents : "FileId"
    core_Files |o--o{ prj_ProjectApprovals : "FileId"
    prj_ProjectApprovals |o--o{ prj_ProjectApprovals : "PreviousApprovalId"
    prj_Projects ||--o{ prj_ProjectApprovals : "ProjectId"
    sec_Users ||--o{ prj_ProjectApprovals : "RequestedBy"
    sec_Users |o--o{ prj_ProjectApprovals : "RespondedBy"
    prj_ProjectTasks |o--o{ prj_ProjectApprovals : "TaskId"
    sec_Users ||--o{ prj_ProjectComments : "AuthorUserId"
    prj_ProjectComments |o--o{ prj_ProjectComments : "ParentId"
    prj_Projects ||--o{ prj_ProjectComments : "ProjectId"
    prj_ProjectTasks |o--o{ prj_ProjectComments : "TaskId"
    prj_Projects ||--o{ prj_ProjectCostEntries : "ProjectId"
    prj_Projects ||--o{ prj_ProjectDocumentAccess : "ProjectId"
    core_Files ||--o{ prj_ProjectDocumentAccess : "RootFileId"
    sec_Users |o--o{ prj_ProjectDocumentAccess : "UserId"
    prj_ProjectDocumentFolders |o--o{ prj_ProjectDocumentFolders : "ParentId"
    prj_Projects ||--o{ prj_ProjectDocumentFolders : "ProjectId"
    core_Files ||--o{ prj_ProjectDocuments : "FileId"
    prj_ProjectDocumentFolders |o--o{ prj_ProjectDocuments : "FolderId"
    prj_ProjectPhases |o--o{ prj_ProjectDocuments : "PhaseId"
    prj_Projects ||--o{ prj_ProjectDocuments : "ProjectId"
    core_Files ||--o{ prj_ProjectDocuments : "RootFileId"
    crm_Contacts |o--o{ prj_ProjectMeetingAttendees : "ContactId"
    prj_ProjectMeetings ||--o{ prj_ProjectMeetingAttendees : "MeetingId"
    sec_Users |o--o{ prj_ProjectMeetingAttendees : "UserId"
    sec_Users |o--o{ prj_ProjectMeetings : "CancelledBy"
    sec_Users |o--o{ prj_ProjectMeetings : "CompletedBy"
    core_Files |o--o{ prj_ProjectMeetings : "MinutesFileId"
    prj_Projects ||--o{ prj_ProjectMeetings : "ProjectId"
    prj_Projects ||--o{ prj_ProjectMembers : "ProjectId"
    sec_Users ||--o{ prj_ProjectMembers : "UserId"
    prj_Projects ||--o{ prj_ProjectPhases : "ProjectId"
    sales_Contracts |o--o{ prj_Projects : "ContractId"
    crm_Customers ||--o{ prj_Projects : "CustomerId"
    crm_Products |o--o{ prj_Projects : "ProductId"
    sec_Users |o--o{ prj_Projects : "ProjectManagerId"
    prj_ProjectTasks ||--o{ prj_ProjectTaskDependencies : "PredecessorId"
    prj_ProjectTasks ||--o{ prj_ProjectTaskDependencies : "SuccessorId"
    prj_Projects ||--o{ prj_ProjectTaskHistory : "ProjectId"
    prj_ProjectTasks ||--o{ prj_ProjectTaskHistory : "TaskId"
    sec_Users |o--o{ prj_ProjectTasks : "ApproverUserId"
    sec_Users |o--o{ prj_ProjectTasks : "AssigneeUserId"
    prj_ProjectTasks |o--o{ prj_ProjectTasks : "ParentTaskId"
    prj_ProjectPhases |o--o{ prj_ProjectTasks : "PhaseId"
    prj_Projects ||--o{ prj_ProjectTasks : "ProjectId"
    sec_Users |o--o{ prj_ProjectTasks : "ReviewerUserId"
```

### prj.ChecklistTemplateItems

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TemplateId | bigint | NOT NULL |  | prj.ChecklistTemplates |  |
| SortOrder | int | NOT NULL |  |  |  |
| PhaseCode | varchar(30) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| SkillCode | varchar(50) | NULL |  |  |  |
| DurationDays | int | NOT NULL |  |  |  |
| IsMilestone | bit | NOT NULL |  |  |  |
| RequiresCustomerApproval | bit | NOT NULL |  |  |  |
| ApprovalType | varchar(30) | NULL |  |  |  |
| IsCustomerVisible | bit | NOT NULL |  |  |  |

### prj.ChecklistTemplates

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| ProductLine | varchar(30) | NOT NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UQ_ChecklistTemplates_Code` (Code) UNIQUE

### prj.DataSubmissionHistory

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| SubmissionId | bigint | NOT NULL |  | prj.DataSubmissions |  |
| RootSubmissionId | bigint | NOT NULL |  | prj.DataSubmissions |  |
| VersionNo | int | NOT NULL |  |  |  |
| Action | varchar(20) | NOT NULL |  |  |  |
| FromStatus | varchar(20) | NULL |  |  |  |
| ToStatus | varchar(20) | NOT NULL |  |  |  |
| Note | nvarchar(2000) | NULL |  |  |  |
| InternalNote | nvarchar(2000) | NULL |  |  |  |
| FileId | bigint | NULL |  | core.Files |  |
| ActorUserId | bigint | NOT NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_DataSubmissionHistory_Root` (RootSubmissionId, CreatedAt, Id)

### prj.DataSubmissions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| FileId | bigint | NOT NULL |  | core.Files |  |
| Category | varchar(30) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Note | nvarchar(2000) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ReviewNote | nvarchar(2000) | NULL |  |  |  |
| ReviewedBy | bigint | NULL |  | sec.Users |  |
| ReviewedAt | datetime2 | NULL |  |  |  |
| SubmittedBy | bigint | NOT NULL |  | sec.Users |  |
| SubmittedAt | datetime2 | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| VersionNo | int | NOT NULL |  |  |  |
| RootSubmissionId | bigint | NULL |  | prj.DataSubmissions |  |
| PreviousSubmissionId | bigint | NULL |  | prj.DataSubmissions |  |
| SupersededById | bigint | NULL |  | prj.DataSubmissions |  |
| SupersededAt | datetime2 | NULL |  |  |  |

Index: `IX_DataSubmissions_Project` (ProjectId, Status) WHERE ([IsDeleted]=(0)); `IX_DataSubmissions_Root` (RootSubmissionId, VersionNo); `UX_DataSubmissions_Previous` (PreviousSubmissionId) UNIQUE WHERE ([PreviousSubmissionId] IS NOT NULL)

### prj.ProjectApprovalEvents

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ApprovalId | bigint | NOT NULL |  | prj.ProjectApprovals |  |
| EventType | varchar(20) | NOT NULL |  |  |  |
| ActorUserId | bigint | NULL |  | sec.Users |  |
| Note | nvarchar(2000) | NULL |  |  |  |
| FileId | bigint | NULL |  | core.Files |  |
| FileVersionNo | int | NULL |  |  |  |
| RelatedApprovalId | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_ProjectApprovalEvents_Approval` (ApprovalId, CreatedAt)

### prj.ProjectApprovals

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| TaskId | bigint | NULL |  | prj.ProjectTasks |  |
| ApprovalType | varchar(30) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Content | nvarchar(max) | NULL |  |  |  |
| FileId | bigint | NULL |  | core.Files |  |
| FileVersionNo | int | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| RequestedBy | bigint | NOT NULL |  | sec.Users |  |
| RequestedAt | datetime2 | NOT NULL |  |  |  |
| RespondedBy | bigint | NULL |  | sec.Users |  |
| RespondedAt | datetime2 | NULL |  |  |  |
| ResponseNote | nvarchar(2000) | NULL |  |  |  |
| ResponseIp | varchar(64) | NULL |  |  |  |
| ContentHash | char(64) | NULL |  |  |  |
| PreviousApprovalId | bigint | NULL |  | prj.ProjectApprovals |  |
| LastRemindedAt | datetime2 | NULL |  |  |  |
| ReminderCount | int | NOT NULL |  |  |  |

Index: `IX_ProjectApprovals_Project` (ProjectId, Status)

### prj.ProjectComments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| TaskId | bigint | NULL |  | prj.ProjectTasks |  |
| ParentId | bigint | NULL |  | prj.ProjectComments |  |
| AuthorUserId | bigint | NOT NULL |  | sec.Users |  |
| Body | nvarchar(max) | NOT NULL |  |  |  |
| IsInternal | bit | NOT NULL |  |  |  |
| MentionUserIdsCsv | varchar(500) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| EditedAt | datetime2 | NULL |  |  |  |

Index: `IX_ProjectComments_Project` (ProjectId, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_ProjectComments_Task` (TaskId, CreatedAt) WHERE ([TaskId] IS NOT NULL AND [IsDeleted]=(0))

### prj.ProjectCostEntries

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| EntryDate | date | NOT NULL |  |  |  |
| Category | varchar(20) | NOT NULL |  |  |  |
| Amount | decimal(18,2) | NOT NULL |  |  |  |
| Description | nvarchar(500) | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_ProjectCostEntries_Project` (ProjectId, EntryDate) WHERE ([IsDeleted]=(0))

### prj.ProjectDocumentAccess

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| RootFileId | bigint | NOT NULL |  | core.Files |  |
| ProjectRole | varchar(30) | NULL |  |  |  |
| UserId | bigint | NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |

Index: `IX_ProjectDocumentAccess_Root` (RootFileId)

### prj.ProjectDocumentFolders

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| ParentId | bigint | NULL |  | prj.ProjectDocumentFolders |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Depth | tinyint | NOT NULL |  |  |  |
| SortOrder | int | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

Index: `IX_ProjectDocumentFolders_Project` (ProjectId, ParentId)

### prj.ProjectDocuments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| FileId | bigint | NOT NULL | PK | core.Files |  |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| RootFileId | bigint | NOT NULL |  | core.Files |  |
| DocType | varchar(30) | NOT NULL |  |  |  |
| PhaseId | bigint | NULL |  | prj.ProjectPhases |  |
| Title | nvarchar(300) | NULL |  |  |  |
| SharedAt | datetime2 | NULL |  |  |  |
| SharedBy | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| FolderId | bigint | NULL |  | prj.ProjectDocumentFolders |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_ProjectDocuments_Folder` (FolderId) WHERE ([FolderId] IS NOT NULL); `IX_ProjectDocuments_Project` (ProjectId, PhaseId, DocType); `IX_ProjectDocuments_Root` (RootFileId)

### prj.ProjectMeetingAttendees

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| MeetingId | bigint | NOT NULL |  | prj.ProjectMeetings |  |
| UserId | bigint | NULL |  | sec.Users |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| Attended | bit | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_ProjectMeetingAttendees_UserId` (UserId) WHERE ([UserId] IS NOT NULL); `UX_ProjectMeetingAttendees_Contact` (MeetingId, ContactId) UNIQUE WHERE ([ContactId] IS NOT NULL); `UX_ProjectMeetingAttendees_User` (MeetingId, UserId) UNIQUE WHERE ([UserId] IS NOT NULL)

### prj.ProjectMeetings

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| MeetingType | varchar(10) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Agenda | nvarchar(4000) | NULL |  |  |  |
| StartAt | datetime2 | NOT NULL |  |  |  |
| EndAt | datetime2 | NOT NULL |  |  |  |
| Location | nvarchar(300) | NULL |  |  |  |
| OnlineUrl | nvarchar(1000) | NULL |  |  |  |
| Status | varchar(10) | NOT NULL |  |  |  |
| IsCustomerVisible | bit | NOT NULL |  |  |  |
| Minutes | nvarchar(max) | NULL |  |  |  |
| MinutesFileId | bigint | NULL |  | core.Files |  |
| CompletedAt | datetime2 | NULL |  |  |  |
| CompletedBy | bigint | NULL |  | sec.Users |  |
| CancelReason | nvarchar(1000) | NULL |  |  |  |
| CancelledAt | datetime2 | NULL |  |  |  |
| CancelledBy | bigint | NULL |  | sec.Users |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_ProjectMeetings_Project` (ProjectId, StartAt) WHERE ([IsDeleted]=(0)); `IX_ProjectMeetings_Upcoming` (Status, StartAt) WHERE ([IsDeleted]=(0))

### prj.ProjectMembers

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| ProjectRole | varchar(30) | NOT NULL |  |  |  |
| AllocationPercent | int | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `UQ_ProjectMembers` (ProjectId, UserId) UNIQUE

### prj.ProjectPhases

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| Code | varchar(30) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| SortOrder | int | NOT NULL |  |  |  |

Index: `UQ_ProjectPhases` (ProjectId, Code) UNIQUE

### prj.Projects

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| Name | nvarchar(300) | NOT NULL |  |  |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ContractId | bigint | NULL |  | sales.Contracts |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| Scope | nvarchar(max) | NULL |  |  |  |
| Status | varchar(30) | NOT NULL |  |  |  |
| StartDate | date | NULL |  |  |  |
| PlannedEndDate | date | NULL |  |  |  |
| ActualEndDate | date | NULL |  |  |  |
| BaselineSetAt | datetime2 | NULL |  |  |  |
| ProjectManagerId | bigint | NULL |  | sec.Users |  |
| Budget | decimal(18,2) | NULL |  |  |  |
| ProgressPercent | decimal(5,2) | NOT NULL |  |  |  |
| HealthStatus | varchar(10) | NOT NULL |  |  |  |
| CustomerSummary | nvarchar(2000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Projects_Customer` (CustomerId) WHERE ([IsDeleted]=(0)); `IX_Projects_PM` (ProjectManagerId, Status) WHERE ([IsDeleted]=(0)); `UX_Projects_ContractAuto` (ContractId) UNIQUE WHERE ([ContractId] IS NOT NULL AND [IsDeleted]=(0))

### prj.ProjectTaskDependencies

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| PredecessorId | bigint | NOT NULL |  | prj.ProjectTasks |  |
| SuccessorId | bigint | NOT NULL |  | prj.ProjectTasks |  |
| DependencyType | varchar(2) | NOT NULL |  |  |  |
| LagDays | int | NOT NULL |  |  |  |

Index: `UQ_TaskDeps` (PredecessorId, SuccessorId) UNIQUE

### prj.ProjectTaskHistory

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| TaskId | bigint | NOT NULL |  | prj.ProjectTasks |  |
| Action | varchar(20) | NOT NULL |  |  |  |
| Field | varchar(40) | NULL |  |  |  |
| OldValue | nvarchar(1000) | NULL |  |  |  |
| NewValue | nvarchar(1000) | NULL |  |  |  |
| ChangedBy | bigint | NULL |  |  |  |
| ChangedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_ProjectTaskHistory_Task` (TaskId, ChangedAt)

### prj.ProjectTasks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ProjectId | bigint | NOT NULL |  | prj.Projects |  |
| PhaseId | bigint | NULL |  | prj.ProjectPhases |  |
| ParentTaskId | bigint | NULL |  | prj.ProjectTasks |  |
| WbsCode | varchar(30) | NULL |  |  |  |
| SortOrder | int | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Description | nvarchar(max) | NULL |  |  |  |
| SkillCode | varchar(50) | NULL |  |  |  |
| AssigneeUserId | bigint | NULL |  | sec.Users |  |
| ReviewerUserId | bigint | NULL |  | sec.Users |  |
| ApproverUserId | bigint | NULL |  | sec.Users |  |
| CollaboratorIdsCsv | varchar(500) | NULL |  |  |  |
| StartDate | date | NULL |  |  |  |
| DueDate | date | NULL |  |  |  |
| BaselineStartDate | date | NULL |  |  |  |
| BaselineDueDate | date | NULL |  |  |  |
| ActualStartDate | date | NULL |  |  |  |
| ActualEndDate | date | NULL |  |  |  |
| Priority | varchar(10) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ProgressPercent | int | NOT NULL |  |  |  |
| IsMilestone | bit | NOT NULL |  |  |  |
| IsCustomerVisible | bit | NOT NULL |  |  |  |
| RequiresCustomerApproval | bit | NOT NULL |  |  |  |
| ApprovalType | varchar(30) | NULL |  |  |  |
| ChecklistJson | nvarchar(max) | NULL |  |  |  |
| InternalNote | nvarchar(max) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_ProjectTasks_Assignee` (AssigneeUserId, Status) WHERE ([IsDeleted]=(0)); `IX_ProjectTasks_Project` (ProjectId, SortOrder) WHERE ([IsDeleted]=(0))


## Schema `sales`

Bán hàng: báo giá (phiên bản), hợp đồng, lịch thanh toán, thanh toán, đối soát ngân hàng; view công nợ.

```mermaid
erDiagram
    sales_BankStatementImports {
        bigint Id PK
        bigint CreatedBy FK
    }
    sales_BankTransactions {
        bigint Id PK
        bigint ContractId FK
        bigint PaymentId FK
        bigint ResolvedBy FK
        bigint ImportId FK
    }
    sales_ContractAppendices {
        bigint Id PK
        bigint ContractId FK
        bigint SubmittedBy FK
        bigint DecidedBy FK
        bigint CreatedBy FK
    }
    sales_ContractAppendixItems {
        bigint Id PK
        bigint AppendixId FK
    }
    sales_ContractESignRequests {
        bigint Id PK
        bigint ContractId FK
        bigint FileId FK
        bigint RequestedBy FK
    }
    sales_ContractItems {
        bigint Id PK
        bigint ContractId FK
        bigint ProductId FK
        bigint ModuleId FK
        bigint PackageVersionId FK
        bigint ParentItemId FK
    }
    sales_Contracts {
        bigint Id PK
        bigint ParentContractId FK
        bigint CustomerId FK
        bigint OpportunityId FK
        bigint QuotationId FK
        bigint OwnerUserId FK
        bigint AcceptedByUserId FK
        bigint AcceptedByContactId FK
        bigint AcceptanceApprovalId FK
        bigint AcceptanceProjectId FK
        bigint AcceptanceFileId FK
        bigint AcceptanceRecordedBy FK
    }
    sales_LicenseActivations {
        bigint Id PK
        bigint ContractId FK
        bigint ContractItemId FK
        bigint CustomerId FK
        bigint ProductId FK
        bigint ApplicationId FK
    }
    sales_PaymentAllocations {
        bigint Id PK
        bigint PaymentId FK
        bigint PaymentScheduleId FK
    }
    sales_PaymentProofs {
        bigint Id PK
        bigint ContractId FK
        bigint PaymentScheduleId FK
        bigint CustomerId FK
        bigint PaymentId FK
        bigint SubmittedBy FK
        bigint ProcessedBy FK
    }
    sales_PaymentRefunds {
        bigint Id PK
        bigint PaymentId FK
        bigint ContractId FK
        bigint RequestedBy FK
        bigint DecidedBy FK
    }
    sales_Payments {
        bigint Id PK
        bigint ContractId FK
        bigint PaymentScheduleId FK
        bigint CustomerId FK
        bigint ConfirmedBy FK
    }
    sales_PaymentSchedules {
        bigint Id PK
        bigint ContractId FK
    }
    sales_QuotationEmails {
        bigint Id PK
        bigint QuotationId FK
        bigint ContactId FK
        bigint LinkId FK
        bigint DeliveryLogId FK
        bigint SentBy FK
    }
    sales_QuotationItems {
        bigint Id PK
        bigint QuotationId FK
        bigint ProductId FK
        bigint ModuleId FK
        bigint PackageVersionId FK
    }
    sales_Quotations {
        bigint Id PK
        bigint CustomerId FK
        bigint ContactId FK
        bigint OpportunityId FK
        bigint OwnerUserId FK
        bigint SourceContractId FK
    }
    sales_QuotationShareLinks {
        bigint Id PK
        bigint QuotationId FK
        bigint ContactId FK
        bigint RevokedBy FK
        bigint CreatedBy FK
    }
    sales_QuotationViews {
        bigint Id PK
        bigint QuotationId FK
        bigint LinkId FK
    }
    sales_RenewalCaseLogs {
        bigint Id PK
        bigint CaseId FK
        bigint CreatedBy FK
    }
    sales_RenewalCases {
        bigint Id PK
        bigint ServiceTermId FK
        bigint ContractId FK
        bigint CustomerId FK
        bigint OwnerUserId FK
        bigint QuotationId FK
        bigint RenewalContractId FK
    }
    sales_ServiceTerms {
        bigint Id PK
        bigint ContractId FK
        bigint ProductId FK
        bigint CancelledBy FK
    }
    sec_Users |o--o{ sales_BankStatementImports : "CreatedBy"
    sales_Contracts |o--o{ sales_BankTransactions : "ContractId"
    sales_BankStatementImports |o--o{ sales_BankTransactions : "ImportId"
    sales_Payments |o--o{ sales_BankTransactions : "PaymentId"
    sec_Users |o--o{ sales_BankTransactions : "ResolvedBy"
    sales_Contracts ||--o{ sales_ContractAppendices : "ContractId"
    sec_Users |o--o{ sales_ContractAppendices : "CreatedBy"
    sec_Users |o--o{ sales_ContractAppendices : "DecidedBy"
    sec_Users |o--o{ sales_ContractAppendices : "SubmittedBy"
    sales_ContractAppendices ||--o{ sales_ContractAppendixItems : "AppendixId"
    sales_Contracts ||--o{ sales_ContractESignRequests : "ContractId"
    core_Files |o--o{ sales_ContractESignRequests : "FileId"
    sec_Users |o--o{ sales_ContractESignRequests : "RequestedBy"
    sales_Contracts ||--o{ sales_ContractItems : "ContractId"
    crm_ProductModules |o--o{ sales_ContractItems : "ModuleId"
    crm_ProductPackageVersions |o--o{ sales_ContractItems : "PackageVersionId"
    sales_ContractItems |o--o{ sales_ContractItems : "ParentItemId"
    crm_Products |o--o{ sales_ContractItems : "ProductId"
    prj_ProjectApprovals |o--o{ sales_Contracts : "AcceptanceApprovalId"
    core_Files |o--o{ sales_Contracts : "AcceptanceFileId"
    prj_Projects |o--o{ sales_Contracts : "AcceptanceProjectId"
    sec_Users |o--o{ sales_Contracts : "AcceptanceRecordedBy"
    crm_Contacts |o--o{ sales_Contracts : "AcceptedByContactId"
    sec_Users |o--o{ sales_Contracts : "AcceptedByUserId"
    crm_Customers ||--o{ sales_Contracts : "CustomerId"
    crm_Opportunities |o--o{ sales_Contracts : "OpportunityId"
    sec_Users |o--o{ sales_Contracts : "OwnerUserId"
    sales_Contracts |o--o{ sales_Contracts : "ParentContractId"
    sales_Quotations |o--o{ sales_Contracts : "QuotationId"
    intg_IntegrationApplications |o--o{ sales_LicenseActivations : "ApplicationId"
    sales_Contracts ||--o{ sales_LicenseActivations : "ContractId"
    sales_ContractItems |o--o{ sales_LicenseActivations : "ContractItemId"
    crm_Customers ||--o{ sales_LicenseActivations : "CustomerId"
    crm_Products ||--o{ sales_LicenseActivations : "ProductId"
    sales_Payments ||--o{ sales_PaymentAllocations : "PaymentId"
    sales_PaymentSchedules ||--o{ sales_PaymentAllocations : "PaymentScheduleId"
    sales_Contracts ||--o{ sales_PaymentProofs : "ContractId"
    crm_Customers ||--o{ sales_PaymentProofs : "CustomerId"
    sales_Payments |o--o{ sales_PaymentProofs : "PaymentId"
    sales_PaymentSchedules ||--o{ sales_PaymentProofs : "PaymentScheduleId"
    sec_Users |o--o{ sales_PaymentProofs : "ProcessedBy"
    sec_Users |o--o{ sales_PaymentProofs : "SubmittedBy"
    sales_Contracts ||--o{ sales_PaymentRefunds : "ContractId"
    sec_Users |o--o{ sales_PaymentRefunds : "DecidedBy"
    sales_Payments ||--o{ sales_PaymentRefunds : "PaymentId"
    sec_Users ||--o{ sales_PaymentRefunds : "RequestedBy"
    sec_Users |o--o{ sales_Payments : "ConfirmedBy"
    sales_Contracts ||--o{ sales_Payments : "ContractId"
    crm_Customers ||--o{ sales_Payments : "CustomerId"
    sales_PaymentSchedules |o--o{ sales_Payments : "PaymentScheduleId"
    sales_Contracts ||--o{ sales_PaymentSchedules : "ContractId"
    crm_Contacts |o--o{ sales_QuotationEmails : "ContactId"
    mkt_MessageDeliveryLogs |o--o{ sales_QuotationEmails : "DeliveryLogId"
    sales_QuotationShareLinks |o--o{ sales_QuotationEmails : "LinkId"
    sales_Quotations ||--o{ sales_QuotationEmails : "QuotationId"
    sec_Users |o--o{ sales_QuotationEmails : "SentBy"
    crm_ProductModules |o--o{ sales_QuotationItems : "ModuleId"
    crm_ProductPackageVersions |o--o{ sales_QuotationItems : "PackageVersionId"
    crm_Products |o--o{ sales_QuotationItems : "ProductId"
    sales_Quotations ||--o{ sales_QuotationItems : "QuotationId"
    crm_Contacts |o--o{ sales_Quotations : "ContactId"
    crm_Customers ||--o{ sales_Quotations : "CustomerId"
    crm_Opportunities |o--o{ sales_Quotations : "OpportunityId"
    sec_Users |o--o{ sales_Quotations : "OwnerUserId"
    sales_Contracts |o--o{ sales_Quotations : "SourceContractId"
    crm_Contacts |o--o{ sales_QuotationShareLinks : "ContactId"
    sec_Users |o--o{ sales_QuotationShareLinks : "CreatedBy"
    sales_Quotations ||--o{ sales_QuotationShareLinks : "QuotationId"
    sec_Users |o--o{ sales_QuotationShareLinks : "RevokedBy"
    sales_QuotationShareLinks ||--o{ sales_QuotationViews : "LinkId"
    sales_Quotations ||--o{ sales_QuotationViews : "QuotationId"
    sales_RenewalCases ||--o{ sales_RenewalCaseLogs : "CaseId"
    sec_Users |o--o{ sales_RenewalCaseLogs : "CreatedBy"
    sales_Contracts ||--o{ sales_RenewalCases : "ContractId"
    crm_Customers ||--o{ sales_RenewalCases : "CustomerId"
    sec_Users |o--o{ sales_RenewalCases : "OwnerUserId"
    sales_Quotations |o--o{ sales_RenewalCases : "QuotationId"
    sales_Contracts |o--o{ sales_RenewalCases : "RenewalContractId"
    sales_ServiceTerms ||--o{ sales_RenewalCases : "ServiceTermId"
    sec_Users |o--o{ sales_ServiceTerms : "CancelledBy"
    sales_Contracts ||--o{ sales_ServiceTerms : "ContractId"
    crm_Products |o--o{ sales_ServiceTerms : "ProductId"
```

### sales.BankStatementImports

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| FileName | nvarchar(260) | NOT NULL |  |  |  |
| Sha256 | char(64) | NOT NULL |  |  |  |
| AccountNumber | nvarchar(50) | NULL |  |  |  |
| MappingJson | nvarchar(max) | NOT NULL |  |  |  |
| TotalRows | int | NOT NULL |  |  |  |
| ImportedCount | int | NOT NULL |  |  |  |
| DuplicateCount | int | NOT NULL |  |  |  |
| SkippedCount | int | NOT NULL |  |  |  |
| ErrorCount | int | NOT NULL |  |  |  |
| ErrorsJson | nvarchar(max) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  | sec.Users |  |

### sales.BankTransactions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ExternalTransactionId | nvarchar(200) | NOT NULL |  |  |  |
| Amount | decimal(18,2) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| TransactionAt | datetime2 | NOT NULL |  |  |  |
| Description | nvarchar(1000) | NULL |  |  |  |
| AccountNumber | nvarchar(50) | NULL |  |  |  |
| ReferenceNo | nvarchar(100) | NULL |  |  |  |
| PayloadJson | nvarchar(max) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| MatchNote | nvarchar(500) | NULL |  |  |  |
| ContractId | bigint | NULL |  | sales.Contracts |  |
| PaymentId | bigint | NULL |  | sales.Payments |  |
| ReceivedAt | datetime2 | NOT NULL |  |  |  |
| ResolvedAt | datetime2 | NULL |  |  |  |
| ResolvedBy | bigint | NULL |  | sec.Users |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| Source | varchar(20) | NOT NULL |  |  |  |
| ImportId | bigint | NULL |  | sales.BankStatementImports |  |

Index: `IX_BankTransactions_Status` (Status, ReceivedAt); `UX_BankTransactions_External` (ExternalTransactionId) UNIQUE

### sales.ContractAppendices

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| AppendixNumber | nvarchar(50) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| EffectiveDate | date | NOT NULL |  |  |  |
| Reason | nvarchar(2000) | NOT NULL |  |  |  |
| ValueDelta | decimal(18,2) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| SubmittedAt | datetime2 | NULL |  |  |  |
| SubmittedBy | bigint | NULL |  | sec.Users |  |
| DecidedAt | datetime2 | NULL |  |  |  |
| DecidedBy | bigint | NULL |  | sec.Users |  |
| DecisionNote | nvarchar(1000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  | sec.Users |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_ContractAppendices_Number` (ContractId, AppendixNumber) UNIQUE WHERE ([IsDeleted]=(0))

### sales.ContractAppendixItems

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| AppendixId | bigint | NOT NULL |  | sales.ContractAppendices |  |
| LineNumber | int | NOT NULL |  |  |  |
| ItemDescription | nvarchar(500) | NOT NULL |  |  |  |
| OldValue | nvarchar(1000) | NULL |  |  |  |
| NewValue | nvarchar(1000) | NOT NULL |  |  |  |
| AmountDelta | decimal(18,2) | NOT NULL |  |  |  |

Index: `IX_ContractAppendixItems_Appendix` (AppendixId, LineNumber)

### sales.ContractESignRequests

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| Provider | varchar(50) | NOT NULL |  |  |  |
| DocumentId | nvarchar(200) | NOT NULL |  |  |  |
| FileId | bigint | NULL |  | core.Files |  |
| FileName | nvarchar(260) | NOT NULL |  |  |  |
| SignersJson | nvarchar(max) | NOT NULL |  |  |  |
| SigningUrl | nvarchar(1000) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| SignedAt | datetime2 | NULL |  |  |  |
| LastError | nvarchar(1000) | NULL |  |  |  |
| LastCheckedAt | datetime2 | NULL |  |  |  |
| CompletedAt | datetime2 | NULL |  |  |  |
| RequestedAt | datetime2 | NOT NULL |  |  |  |
| RequestedBy | bigint | NULL |  | sec.Users |  |

Index: `IX_ContractESignRequests_Contract` (ContractId, RequestedAt); `UX_ContractESignRequests_Document` (Provider, DocumentId) UNIQUE

### sales.ContractItems

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| LineNumber | int | NOT NULL |  |  |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| ModuleId | bigint | NULL |  | crm.ProductModules |  |
| ItemType | varchar(30) | NOT NULL |  |  |  |
| Description | nvarchar(1000) | NOT NULL |  |  |  |
| Phase | nvarchar(100) | NULL |  |  |  |
| Quantity | decimal(18,2) | NOT NULL |  |  |  |
| Unit | nvarchar(50) | NOT NULL |  |  |  |
| UnitPrice | decimal(18,2) | NOT NULL |  |  |  |
| DiscountPercent | decimal(5,2) | NOT NULL |  |  |  |
| VatPercent | decimal(5,2) | NOT NULL |  |  |  |
| LineSubTotal | decimal(18,2) | NOT NULL |  |  |  |
| LineDiscount | decimal(18,2) | NOT NULL |  |  |  |
| LineVat | decimal(18,2) | NOT NULL |  |  |  |
| LineTotal | decimal(18,2) | NOT NULL |  |  |  |
| PackageVersionId | bigint | NULL |  | crm.ProductPackageVersions |  |
| ParentItemId | bigint | NULL |  | sales.ContractItems |  |

Index: `IX_ContractItems_PackageVersion` (PackageVersionId) WHERE ([PackageVersionId] IS NOT NULL); `IX_Rpt_ContractItems_Contract` (ContractId)

### sales.Contracts

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| ContractNumber | nvarchar(100) | NULL |  |  |  |
| ContractType | varchar(20) | NOT NULL |  |  |  |
| ParentContractId | bigint | NULL |  | sales.Contracts |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| OpportunityId | bigint | NULL |  | crm.Opportunities |  |
| QuotationId | bigint | NULL |  | sales.Quotations |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Scope | nvarchar(max) | NULL |  |  |  |
| Terms | nvarchar(max) | NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| SubTotal | decimal(18,2) | NOT NULL |  |  |  |
| DiscountAmount | decimal(18,2) | NOT NULL |  |  |  |
| VatAmount | decimal(18,2) | NOT NULL |  |  |  |
| TotalAmount | decimal(18,2) | NOT NULL |  |  |  |
| StartDate | date | NULL |  |  |  |
| EndDate | date | NULL |  |  |  |
| WarrantyMonths | int | NULL |  |  |  |
| WarrantyEndDate | date | NULL |  |  |  |
| MaintenanceStartDate | date | NULL |  |  |  |
| MaintenanceEndDate | date | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ApprovedAt | datetime2 | NULL |  |  |  |
| ApprovedBy | bigint | NULL |  |  |  |
| SignedAt | datetime2 | NULL |  |  |  |
| SignedByCustomer | nvarchar(200) | NULL |  |  |  |
| SignedByCompany | nvarchar(200) | NULL |  |  |  |
| ESignProvider | varchar(50) | NULL |  |  |  |
| ESignDocumentId | nvarchar(200) | NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| CancelReason | nvarchar(1000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| MaintenanceMonths | int | NULL |  |  |  |
| SubmittedAt | datetime2 | NULL |  |  |  |
| SubmittedBy | bigint | NULL |  |  |  |
| DeploymentReadyAt | datetime2 | NULL |  |  |  |
| DeploymentConditionLostAt | datetime2 | NULL |  |  |  |
| SupportPackage | varchar(20) | NULL |  |  |  |
| AcceptedAt | datetime2 | NULL |  |  |  |
| AcceptedDate | date | NULL |  |  |  |
| AcceptanceSource | varchar(10) | NULL |  |  |  |
| AcceptedByName | nvarchar(200) | NULL |  |  |  |
| AcceptedByUserId | bigint | NULL |  | sec.Users |  |
| AcceptedByContactId | bigint | NULL |  | crm.Contacts |  |
| AcceptanceApprovalId | bigint | NULL |  | prj.ProjectApprovals |  |
| AcceptanceProjectId | bigint | NULL |  | prj.Projects |  |
| AcceptanceFileId | bigint | NULL |  | core.Files |  |
| AcceptanceFileVersionNo | int | NULL |  |  |  |
| AcceptanceNote | nvarchar(2000) | NULL |  |  |  |
| AcceptanceRecordedBy | bigint | NULL |  | sec.Users |  |

Index: `IX_Contracts_Customer` (CustomerId) WHERE ([IsDeleted]=(0)); `IX_Contracts_MaintenanceEnd` (MaintenanceEndDate) WHERE ([IsDeleted]=(0) AND [MaintenanceEndDate] IS NOT NULL); `IX_Contracts_Status` (Status) WHERE ([IsDeleted]=(0)); `IX_Rpt_Contracts_SignedAt` (SignedAt) WHERE ([SignedAt] IS NOT NULL AND [IsDeleted]=(0)); `UX_Contracts_Quotation` (QuotationId) UNIQUE WHERE ([QuotationId] IS NOT NULL AND [IsDeleted]=(0) AND [Status]<>'CANCELLED')

### sales.LicenseActivations

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| ContractItemId | bigint | NULL |  | sales.ContractItems |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ProductId | bigint | NOT NULL |  | crm.Products |  |
| ApplicationId | bigint | NULL |  | intg.IntegrationApplications |  |
| KeyHash | char(64) | NOT NULL |  |  |  |
| KeyEnc | nvarchar(500) | NOT NULL |  |  |  |
| KeyLast4 | char(4) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ExpiresAt | date | NULL |  |  |  |
| ActivatedDomain | nvarchar(255) | NULL |  |  |  |
| InstanceId | nvarchar(200) | NULL |  |  |  |
| ActivatedAt | datetime2 | NULL |  |  |  |
| LastVerifiedAt | datetime2 | NULL |  |  |  |
| StatusReason | nvarchar(1000) | NULL |  |  |  |
| Notes | nvarchar(1000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_LicAct_Contract` (ContractId); `IX_LicAct_Customer` (CustomerId); `IX_LicAct_Due` (Status, ExpiresAt); `UX_LicAct_KeyHash` (KeyHash) UNIQUE

### sales.PaymentAllocations

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| PaymentId | bigint | NOT NULL |  | sales.Payments |  |
| PaymentScheduleId | bigint | NOT NULL |  | sales.PaymentSchedules |  |
| Amount | decimal(18,2) | NOT NULL |  |  |  |
| RefundedAmount | decimal(18,2) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_PaymentAllocations_Schedule` (PaymentScheduleId); `UX_PaymentAllocations` (PaymentId, PaymentScheduleId) UNIQUE

### sales.PaymentProofs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| PaymentScheduleId | bigint | NOT NULL |  | sales.PaymentSchedules |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| Amount | decimal(18,2) | NOT NULL |  |  |  |
| PaidAt | datetime2 | NOT NULL |  |  |  |
| ReferenceNo | nvarchar(100) | NULL |  |  |  |
| Note | nvarchar(1000) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| PaymentId | bigint | NULL |  | sales.Payments |  |
| RejectReason | nvarchar(500) | NULL |  |  |  |
| SubmittedBy | bigint | NULL |  | sec.Users |  |
| ProcessedAt | datetime2 | NULL |  |  |  |
| ProcessedBy | bigint | NULL |  | sec.Users |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_PaymentProofs_Contract` (ContractId, Status); `IX_PaymentProofs_Customer` (CustomerId, CreatedAt); `IX_PaymentProofs_Payment` (PaymentId) WHERE ([PaymentId] IS NOT NULL)

### sales.PaymentRefunds

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| PaymentId | bigint | NOT NULL |  | sales.Payments |  |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| Amount | decimal(18,0) | NOT NULL |  |  |  |
| Reason | nvarchar(1000) | NOT NULL |  |  |  |
| Method | varchar(20) | NOT NULL |  |  |  |
| RefundedAt | date | NOT NULL |  |  |  |
| Reference | nvarchar(100) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| RequestedBy | bigint | NOT NULL |  | sec.Users |  |
| RequestedAt | datetime2 | NOT NULL |  |  |  |
| DecidedBy | bigint | NULL |  | sec.Users |  |
| DecidedAt | datetime2 | NULL |  |  |  |
| DecisionNote | nvarchar(1000) | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_PaymentRefunds_Contract` (ContractId, Status); `IX_PaymentRefunds_Payment` (PaymentId, Status); `IX_PaymentRefunds_Status` (Status, RequestedAt)

### sales.Payments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| PaymentScheduleId | bigint | NULL |  | sales.PaymentSchedules |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| Amount | decimal(18,2) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| PaidAt | datetime2 | NOT NULL |  |  |  |
| Method | varchar(20) | NOT NULL |  |  |  |
| ReferenceNo | nvarchar(100) | NULL |  |  |  |
| Source | varchar(20) | NOT NULL |  |  |  |
| ExternalTransactionId | nvarchar(200) | NULL |  |  |  |
| Status | varchar(30) | NOT NULL |  |  |  |
| ConfirmedAt | datetime2 | NULL |  |  |  |
| ConfirmedBy | bigint | NULL |  | sec.Users |  |
| RejectReason | nvarchar(500) | NULL |  |  |  |
| Note | nvarchar(1000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| RefundedAmount | decimal(18,2) | NOT NULL |  |  |  |

Index: `IX_Payments_Contract` (ContractId, Status); `IX_Rpt_Payments_PaidAt` (Status, PaidAt) WHERE ([IsDeleted]=(0)); `UX_Payments_ExternalTx` (Source, ExternalTransactionId) UNIQUE WHERE ([ExternalTransactionId] IS NOT NULL)

### sales.PaymentSchedules

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| InstallmentNo | int | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| SharePercent | decimal(5,2) | NULL |  |  |  |
| Amount | decimal(18,2) | NOT NULL |  |  |  |
| DueDate | date | NULL |  |  |  |
| Condition | nvarchar(1000) | NULL |  |  |  |
| PaidAmount | decimal(18,2) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| IsDeploymentTrigger | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UQ_PaymentSchedules` (ContractId, InstallmentNo) UNIQUE

### sales.QuotationEmails

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| QuotationId | bigint | NOT NULL |  | sales.Quotations |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| Recipient | nvarchar(256) | NOT NULL |  |  |  |
| TemplateCode | varchar(80) | NOT NULL |  |  |  |
| Language | varchar(5) | NOT NULL |  |  |  |
| Subject | nvarchar(300) | NULL |  |  |  |
| LinkId | bigint | NULL |  | sales.QuotationShareLinks |  |
| DeliveryLogId | bigint | NULL |  | mkt.MessageDeliveryLogs |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| BlockReason | varchar(40) | NULL |  |  |  |
| Error | nvarchar(2000) | NULL |  |  |  |
| AttachedPdf | bit | NOT NULL |  |  |  |
| SentAt | datetime2 | NOT NULL |  |  |  |
| SentBy | bigint | NULL |  | sec.Users |  |

Index: `IX_QuotationEmails_Quotation` (QuotationId, SentAt)

### sales.QuotationItems

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| QuotationId | bigint | NOT NULL |  | sales.Quotations |  |
| LineNumber | int | NOT NULL |  |  |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| ModuleId | bigint | NULL |  | crm.ProductModules |  |
| ItemType | varchar(30) | NOT NULL |  |  |  |
| Description | nvarchar(1000) | NOT NULL |  |  |  |
| Phase | nvarchar(100) | NULL |  |  |  |
| Quantity | decimal(18,2) | NOT NULL |  |  |  |
| Unit | nvarchar(50) | NOT NULL |  |  |  |
| UnitPrice | decimal(18,2) | NOT NULL |  |  |  |
| DiscountPercent | decimal(5,2) | NOT NULL |  |  |  |
| VatPercent | decimal(5,2) | NOT NULL |  |  |  |
| LineSubTotal | decimal(18,2) | NOT NULL |  |  |  |
| LineDiscount | decimal(18,2) | NOT NULL |  |  |  |
| LineVat | decimal(18,2) | NOT NULL |  |  |  |
| LineTotal | decimal(18,2) | NOT NULL |  |  |  |
| PackageVersionId | bigint | NULL |  | crm.ProductPackageVersions |  |

Index: `IX_QuotationItems_PackageVersion` (PackageVersionId) WHERE ([PackageVersionId] IS NOT NULL); `IX_QuotationItems_Quotation` (QuotationId, LineNumber)

### sales.Quotations

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| QuotationGroupId | bigint | NULL |  |  |  |
| VersionNo | int | NOT NULL |  |  |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| OpportunityId | bigint | NULL |  | crm.Opportunities |  |
| QuotationType | varchar(20) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| IssueDate | date | NOT NULL |  |  |  |
| ValidUntil | date | NULL |  |  |  |
| SubTotal | decimal(18,2) | NOT NULL |  |  |  |
| DiscountAmount | decimal(18,2) | NOT NULL |  |  |  |
| VatAmount | decimal(18,2) | NOT NULL |  |  |  |
| TotalAmount | decimal(18,2) | NOT NULL |  |  |  |
| HeaderDiscountPercent | decimal(5,2) | NOT NULL |  |  |  |
| PaymentTerms | nvarchar(4000) | NULL |  |  |  |
| Notes | nvarchar(4000) | NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| SubmittedAt | datetime2 | NULL |  |  |  |
| SubmittedBy | bigint | NULL |  |  |  |
| ApprovedAt | datetime2 | NULL |  |  |  |
| ApprovedBy | bigint | NULL |  |  |  |
| ApprovalNote | nvarchar(1000) | NULL |  |  |  |
| SentAt | datetime2 | NULL |  |  |  |
| RespondedAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| SourceContractId | bigint | NULL |  | sales.Contracts |  |

Index: `IX_Quotations_Customer` (CustomerId) WHERE ([IsDeleted]=(0)); `IX_Quotations_Group` (QuotationGroupId, VersionNo); `IX_Quotations_Status` (Status) WHERE ([IsDeleted]=(0)); `IX_Rpt_Quotations_IssueDate` (IssueDate) WHERE ([IsDeleted]=(0))

### sales.QuotationShareLinks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| QuotationId | bigint | NOT NULL |  | sales.Quotations |  |
| NonceHash | varbinary(32) | NOT NULL |  |  |  |
| Language | varchar(5) | NOT NULL |  |  |  |
| ContactId | bigint | NULL |  | crm.Contacts |  |
| RecipientEmail | nvarchar(256) | NULL |  |  |  |
| ExpiresAt | datetime2 | NOT NULL |  |  |  |
| RevokedAt | datetime2 | NULL |  |  |  |
| RevokedBy | bigint | NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  | sec.Users |  |

Index: `IX_QuotationShareLinks_Quotation` (QuotationId)

### sales.QuotationViews

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| QuotationId | bigint | NOT NULL |  | sales.Quotations |  |
| LinkId | bigint | NOT NULL |  | sales.QuotationShareLinks |  |
| Kind | varchar(10) | NOT NULL |  |  |  |
| ViewedAt | datetime2 | NOT NULL |  |  |  |
| IpHash | char(64) | NULL |  |  |  |
| UserAgent | nvarchar(500) | NULL |  |  |  |

Index: `IX_QuotationViews_Quotation` (QuotationId, ViewedAt)

### sales.RenewalCaseLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| CaseId | bigint | NOT NULL |  | sales.RenewalCases |  |
| LogType | varchar(20) | NOT NULL |  |  |  |
| Channel | varchar(20) | NULL |  |  |  |
| Response | varchar(30) | NULL |  |  |  |
| FromStatus | varchar(20) | NULL |  |  |  |
| ToStatus | varchar(20) | NULL |  |  |  |
| Note | nvarchar(2000) | NULL |  |  |  |
| QuotationId | bigint | NULL |  |  |  |
| OccurredAt | datetime2 | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  | sec.Users |  |

Index: `IX_RenewalCaseLogs_Case` (CaseId, OccurredAt)

### sales.RenewalCases

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| ServiceTermId | bigint | NOT NULL |  | sales.ServiceTerms |  |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| CaseType | varchar(30) | NOT NULL |  |  |  |
| TermEndDate | date | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| OwnerUserId | bigint | NULL |  | sec.Users |  |
| QuotationId | bigint | NULL |  | sales.Quotations |  |
| RenewalContractId | bigint | NULL |  | sales.Contracts |  |
| ProposedPeriods | int | NULL |  |  |  |
| ProposedMonths | int | NULL |  |  |  |
| ProposedUnitPrice | decimal(18,2) | NULL |  |  |  |
| NewEndDate | date | NULL |  |  |  |
| LastContactAt | datetime2 | NULL |  |  |  |
| LastResponse | varchar(30) | NULL |  |  |  |
| NextFollowUpDate | date | NULL |  |  |  |
| LostReason | nvarchar(1000) | NULL |  |  |  |
| ClosedAt | datetime2 | NULL |  |  |  |
| ClosedBy | bigint | NULL |  |  |  |
| ExpiredAt | datetime2 | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| ExtendOn | varchar(20) | NOT NULL |  |  |  |
| AcceptedAt | datetime2 | NULL |  |  |  |

Index: `IX_RenewalCases_Contract` (ContractId); `IX_RenewalCases_Owner` (OwnerUserId) WHERE ([OwnerUserId] IS NOT NULL); `IX_RenewalCases_Quotation` (QuotationId) WHERE ([QuotationId] IS NOT NULL); `IX_RenewalCases_RenewalContract` (RenewalContractId) WHERE ([RenewalContractId] IS NOT NULL); `IX_RenewalCases_Status` (Status, TermEndDate); `UX_RenewalCases_TermEnd` (ServiceTermId, TermEndDate) UNIQUE

### sales.ServiceTerms

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ContractId | bigint | NOT NULL |  | sales.Contracts |  |
| TermType | varchar(30) | NOT NULL |  |  |  |
| Name | nvarchar(300) | NOT NULL |  |  |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| StartDate | date | NOT NULL |  |  |  |
| EndDate | date | NOT NULL |  |  |  |
| RenewalPrice | decimal(18,2) | NULL |  |  |  |
| VatPercent | decimal(5,2) | NOT NULL |  |  |  |
| Currency | char(3) | NOT NULL |  |  |  |
| BillingCycle | varchar(20) | NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Source | varchar(20) | NOT NULL |  |  |  |
| Notes | nvarchar(2000) | NULL |  |  |  |
| CancelReason | nvarchar(1000) | NULL |  |  |  |
| CancelledAt | datetime2 | NULL |  |  |  |
| CancelledBy | bigint | NULL |  | sec.Users |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_ServiceTerms_Contract` (ContractId); `IX_ServiceTerms_Expiry` (Status, EndDate); `UX_ServiceTerms_FromContract` (ContractId, TermType) UNIQUE WHERE ([Source]='CONTRACT')


## Schema `sec`

Bảo mật & tổ chức: người dùng, phòng ban, vai trò, quyền, refresh token, kỹ năng nhân sự.

```mermaid
erDiagram
    sec_Departments {
        bigint Id PK
        bigint ParentId FK
    }
    sec_EmployeeSkills {
        bigint Id PK
        bigint UserId FK
        varchar SkillCode FK
    }
    sec_Permissions {
        bigint Id PK
    }
    sec_RefreshTokens {
        bigint Id PK
        bigint UserId FK
    }
    sec_RolePermissions {
        bigint RoleId PK
        bigint PermissionId PK
    }
    sec_Roles {
        bigint Id PK
    }
    sec_SkillCatalog {
        varchar Code PK
    }
    sec_UserRoles {
        bigint UserId PK
        bigint RoleId PK
    }
    sec_Users {
        bigint Id PK
        bigint CustomerId FK
        bigint DepartmentId FK
    }
    sec_Departments |o--o{ sec_Departments : "ParentId"
    sec_SkillCatalog ||--o{ sec_EmployeeSkills : "SkillCode"
    sec_Users ||--o{ sec_EmployeeSkills : "UserId"
    sec_Users ||--o{ sec_RefreshTokens : "UserId"
    sec_Permissions ||--o{ sec_RolePermissions : "PermissionId"
    sec_Roles ||--o{ sec_RolePermissions : "RoleId"
    sec_Roles ||--o{ sec_UserRoles : "RoleId"
    sec_Users ||--o{ sec_UserRoles : "UserId"
    crm_Customers |o--o{ sec_Users : "CustomerId"
    sec_Departments |o--o{ sec_Users : "DepartmentId"
```

### sec.Departments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| ParentId | bigint | NULL |  | sec.Departments |  |
| ManagerUserId | bigint | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UX_Departments_Code` (Code) UNIQUE WHERE ([IsDeleted]=(0))

### sec.EmployeeSkills

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| SkillCode | varchar(50) | NOT NULL |  | sec.SkillCatalog |  |
| Level | tinyint | NOT NULL |  |  |  |
| YearsOfExperience | decimal(4,1) | NULL |  |  |  |
| Note | nvarchar(500) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

Index: `IX_EmployeeSkills_Skill` (SkillCode, Level); `UQ_EmployeeSkills` (UserId, SkillCode) UNIQUE

### sec.Permissions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(100) | NOT NULL |  |  |  |
| Module | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |

Index: `UQ_Permissions_Code` (Code) UNIQUE

### sec.RefreshTokens

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| TokenHash | char(64) | NOT NULL |  |  |  |
| ExpiresAt | datetime2 | NOT NULL |  |  |  |
| RevokedAt | datetime2 | NULL |  |  |  |
| ReplacedByHash | char(64) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedByIp | varchar(64) | NULL |  |  |  |
| UserAgent | nvarchar(300) | NULL |  |  |  |
| FamilyId | uniqueidentifier | NOT NULL |  |  |  |
| RevokedReason | varchar(40) | NULL |  |  |  |

Index: `IX_RefreshTokens_Family` (FamilyId); `IX_RefreshTokens_User` (UserId, RevokedAt); `IX_RefreshTokens_UserFamily` (UserId, FamilyId); `UX_RefreshTokens_Hash` (TokenHash) UNIQUE

### sec.RolePermissions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| RoleId | bigint | NOT NULL | PK | sec.Roles |  |
| PermissionId | bigint | NOT NULL | PK | sec.Permissions |  |

### sec.Roles

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(50) | NOT NULL |  |  |  |
| Name | nvarchar(150) | NOT NULL |  |  |  |
| Description | nvarchar(500) | NULL |  |  |  |
| IsSystem | bit | NOT NULL |  |  |  |
| DataScope | varchar(20) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `UQ_Roles_Code` (Code) UNIQUE

### sec.SkillCatalog

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Code | varchar(50) | NOT NULL | PK |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| SkillGroup | varchar(20) | NOT NULL |  |  |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| Description | nvarchar(500) | NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| SortOrder | int | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

Index: `IX_SkillCatalog_Group` (SkillGroup, ProductLine, IsActive)

### sec.UserRoles

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| UserId | bigint | NOT NULL | PK | sec.Users |  |
| RoleId | bigint | NOT NULL | PK | sec.Roles |  |

### sec.Users

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Email | nvarchar(256) | NOT NULL |  |  |  |
| NormalizedEmail | nvarchar(256) | NOT NULL |  |  |  |
| FullName | nvarchar(200) | NOT NULL |  |  |  |
| Phone | varchar(30) | NULL |  |  |  |
| PasswordHash | nvarchar(500) | NOT NULL |  |  |  |
| SecurityStamp | uniqueidentifier | NOT NULL |  |  |  |
| UserType | varchar(20) | NOT NULL |  |  |  |
| CustomerId | bigint | NULL |  | crm.Customers |  |
| DepartmentId | bigint | NULL |  | sec.Departments |  |
| Title | nvarchar(150) | NULL |  |  |  |
| PreferredLanguage | varchar(5) | NOT NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| TwoFactorEnabled | bit | NOT NULL |  |  |  |
| TwoFactorSecretEnc | nvarchar(500) | NULL |  |  |  |
| FailedLoginCount | int | NOT NULL |  |  |  |
| LockoutEndAt | datetime2 | NULL |  |  |  |
| LastLoginAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| TwoFactorLastStep | bigint | NULL |  |  |  |

Index: `UX_Users_NormalizedEmail` (NormalizedEmail) UNIQUE WHERE ([IsDeleted]=(0))


## Schema `sup`

Hỗ trợ: chính sách SLA, ticket, bình luận, lịch sử, yêu cầu thay đổi, kho tri thức.

```mermaid
erDiagram
    sup_BugHistory {
        bigint Id PK
        bigint BugId FK
    }
    sup_Bugs {
        bigint Id PK
        bigint ProductId FK
        bigint ModuleId FK
        bigint AssigneeUserId FK
        bigint DuplicateOfBugId FK
    }
    sup_BugTickets {
        bigint BugId PK
        bigint TicketId PK
        bigint LinkedBy FK
    }
    sup_ChangeRequests {
        bigint Id PK
        bigint TicketId FK
        bigint CustomerId FK
        bigint ProjectId FK
        bigint QuotationId FK
    }
    sup_KnowledgeArticles {
        bigint Id PK
    }
    sup_SlaHolidayRecalculations {
        bigint HolidayChangeId PK
    }
    sup_SlaPolicies {
        bigint Id PK
        bigint ContractId FK
        bigint ProductId FK
    }
    sup_TicketComments {
        bigint Id PK
        bigint TicketId FK
        bigint AuthorUserId FK
    }
    sup_TicketConversions {
        bigint Id PK
        bigint TicketId FK
    }
    sup_TicketDueDateProposals {
        bigint Id PK
        bigint TicketId FK
        bigint ProposedBy FK
        bigint RespondedBy FK
    }
    sup_TicketHistory {
        bigint Id PK
        bigint TicketId FK
    }
    sup_Tickets {
        bigint Id PK
        bigint CustomerId FK
        bigint ContractId FK
        bigint ProjectId FK
        bigint ProductId FK
        bigint RequesterUserId FK
        bigint AssigneeUserId FK
        bigint SlaPolicyId FK
        bigint LinkedProjectTaskId FK
        bigint AgreedDueProposalId FK
    }
    sup_TicketSlaAlerts {
        bigint Id PK
        bigint TicketId FK
    }
    sup_Bugs ||--o{ sup_BugHistory : "BugId"
    sec_Users |o--o{ sup_Bugs : "AssigneeUserId"
    sup_Bugs |o--o{ sup_Bugs : "DuplicateOfBugId"
    crm_ProductModules |o--o{ sup_Bugs : "ModuleId"
    crm_Products |o--o{ sup_Bugs : "ProductId"
    sup_Bugs ||--o{ sup_BugTickets : "BugId"
    sec_Users |o--o{ sup_BugTickets : "LinkedBy"
    sup_Tickets ||--o{ sup_BugTickets : "TicketId"
    crm_Customers ||--o{ sup_ChangeRequests : "CustomerId"
    prj_Projects |o--o{ sup_ChangeRequests : "ProjectId"
    sales_Quotations |o--o{ sup_ChangeRequests : "QuotationId"
    sup_Tickets |o--o{ sup_ChangeRequests : "TicketId"
    core_HolidayChanges ||--o{ sup_SlaHolidayRecalculations : "HolidayChangeId"
    sales_Contracts |o--o{ sup_SlaPolicies : "ContractId"
    crm_Products |o--o{ sup_SlaPolicies : "ProductId"
    sec_Users ||--o{ sup_TicketComments : "AuthorUserId"
    sup_Tickets ||--o{ sup_TicketComments : "TicketId"
    sup_Tickets ||--o{ sup_TicketConversions : "TicketId"
    sec_Users ||--o{ sup_TicketDueDateProposals : "ProposedBy"
    sec_Users |o--o{ sup_TicketDueDateProposals : "RespondedBy"
    sup_Tickets ||--o{ sup_TicketDueDateProposals : "TicketId"
    sup_Tickets ||--o{ sup_TicketHistory : "TicketId"
    sup_TicketDueDateProposals |o--o{ sup_Tickets : "AgreedDueProposalId"
    sec_Users |o--o{ sup_Tickets : "AssigneeUserId"
    sales_Contracts |o--o{ sup_Tickets : "ContractId"
    crm_Customers ||--o{ sup_Tickets : "CustomerId"
    prj_ProjectTasks |o--o{ sup_Tickets : "LinkedProjectTaskId"
    crm_Products |o--o{ sup_Tickets : "ProductId"
    prj_Projects |o--o{ sup_Tickets : "ProjectId"
    sec_Users |o--o{ sup_Tickets : "RequesterUserId"
    sup_SlaPolicies |o--o{ sup_Tickets : "SlaPolicyId"
    sup_Tickets ||--o{ sup_TicketSlaAlerts : "TicketId"
```

### sup.BugHistory

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| BugId | bigint | NOT NULL |  | sup.Bugs |  |
| Field | varchar(50) | NOT NULL |  |  |  |
| OldValue | nvarchar(500) | NULL |  |  |  |
| NewValue | nvarchar(500) | NULL |  |  |  |
| Note | nvarchar(2000) | NULL |  |  |  |
| ChangedBy | bigint | NULL |  |  |  |
| ChangedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_BugHistory_Bug` (BugId, ChangedAt)

### sup.Bugs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(9) | NOT NULL |  |  | computed |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Description | nvarchar(max) | NOT NULL |  |  |  |
| StepsToReproduce | nvarchar(max) | NULL |  |  |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| ModuleId | bigint | NULL |  | crm.ProductModules |  |
| AffectedVersion | nvarchar(50) | NULL |  |  |  |
| Severity | varchar(10) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| AssigneeUserId | bigint | NULL |  | sec.Users |  |
| FixVersion | nvarchar(50) | NULL |  |  |  |
| DuplicateOfBugId | bigint | NULL |  | sup.Bugs |  |
| ResolutionNote | nvarchar(2000) | NULL |  |  |  |
| FixedAt | datetime2 | NULL |  |  |  |
| VerifiedAt | datetime2 | NULL |  |  |  |
| ClosedAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

Index: `IX_Bugs_Assignee` (AssigneeUserId, Status) WHERE ([IsDeleted]=(0)); `IX_Bugs_Product` (ProductId) WHERE ([IsDeleted]=(0)); `IX_Bugs_Status` (Status, Severity) WHERE ([IsDeleted]=(0))

### sup.BugTickets

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| BugId | bigint | NOT NULL | PK | sup.Bugs |  |
| TicketId | bigint | NOT NULL | PK | sup.Tickets |  |
| LinkedAt | datetime2 | NOT NULL |  |  |  |
| LinkedBy | bigint | NULL |  | sec.Users |  |

Index: `IX_BugTickets_Ticket` (TicketId)

### sup.ChangeRequests

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(8) | NOT NULL |  |  | computed |
| TicketId | bigint | NULL |  | sup.Tickets |  |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ProjectId | bigint | NULL |  | prj.Projects |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Description | nvarchar(max) | NULL |  |  |  |
| EstimatedEffortDays | decimal(8,2) | NULL |  |  |  |
| EstimatedCost | decimal(18,2) | NULL |  |  |  |
| IsBillable | bit | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| QuotationId | bigint | NULL |  | sales.Quotations |  |
| ApprovedBy | bigint | NULL |  |  |  |
| ApprovedAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| Kind | varchar(20) | NOT NULL |  |  |  |

### sup.KnowledgeArticles

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Body | nvarchar(max) | NOT NULL |  |  |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| Tags | nvarchar(500) | NULL |  |  |  |
| IsPublic | bit | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| ViewCount | int | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

### sup.SlaHolidayRecalculations

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| HolidayChangeId | bigint | NOT NULL | PK | core.HolidayChanges |  |
| Status | varchar(10) | NOT NULL |  |  |  |
| Deferred | bit | NOT NULL |  |  |  |
| TicketsRecalculated | int | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CompletedAt | datetime2 | NULL |  |  |  |

Index: `IX_SlaHolidayRecalculations_Pending` (Status) WHERE ([Status]='PENDING')

### sup.SlaPolicies

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| ContractId | bigint | NULL |  | sales.Contracts |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| TicketType | varchar(30) | NULL |  |  |  |
| Priority | varchar(10) | NOT NULL |  |  |  |
| FirstResponseMinutes | int | NOT NULL |  |  |  |
| ResolutionMinutes | int | NOT NULL |  |  |  |
| BusinessHoursOnly | bit | NOT NULL |  |  |  |
| WarningPercent | int | NOT NULL |  |  |  |
| IsActive | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| SupportPackage | varchar(20) | NULL |  |  |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| RowVersion | timestamp | NOT NULL |  |  |  |

### sup.TicketComments

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TicketId | bigint | NOT NULL |  | sup.Tickets |  |
| AuthorUserId | bigint | NOT NULL |  | sec.Users |  |
| Body | nvarchar(max) | NOT NULL |  |  |  |
| IsInternal | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| MentionUserIdsCsv | varchar(500) | NULL |  |  |  |

Index: `IX_TicketComments_Ticket` (TicketId, CreatedAt)

### sup.TicketConversions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TicketId | bigint | NOT NULL |  | sup.Tickets |  |
| TargetType | varchar(20) | NOT NULL |  |  |  |
| TargetId | bigint | NOT NULL |  |  |  |
| Note | nvarchar(1000) | NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_TicketConversions_Ticket` (TicketId); `UX_TicketConversions_Target` (TargetType, TargetId) UNIQUE

### sup.TicketDueDateProposals

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TicketId | bigint | NOT NULL |  | sup.Tickets |  |
| ProposedDate | date | NOT NULL |  |  |  |
| Reason | nvarchar(1000) | NOT NULL |  |  |  |
| Status | varchar(12) | NOT NULL |  |  |  |
| ProposedBy | bigint | NOT NULL |  | sec.Users |  |
| ProposedAt | datetime2 | NOT NULL |  |  |  |
| RespondedBy | bigint | NULL |  | sec.Users |  |
| RespondedAt | datetime2 | NULL |  |  |  |
| ResponseChannel | varchar(10) | NULL |  |  |  |
| CustomerContact | nvarchar(200) | NULL |  |  |  |
| ResponseNote | nvarchar(1000) | NULL |  |  |  |

Index: `IX_TicketDueDateProposals_Ticket` (TicketId, ProposedAt); `UX_TicketDueDateProposals_Pending` (TicketId) UNIQUE WHERE ([Status]='PENDING')

### sup.TicketHistory

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TicketId | bigint | NOT NULL |  | sup.Tickets |  |
| Field | varchar(50) | NOT NULL |  |  |  |
| OldValue | nvarchar(500) | NULL |  |  |  |
| NewValue | nvarchar(500) | NULL |  |  |  |
| Note | nvarchar(1000) | NULL |  |  |  |
| ChangedBy | bigint | NULL |  |  |  |
| ChangedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_TicketHistory_Ticket` (TicketId, ChangedAt)

### sup.Tickets

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(9) | NOT NULL |  |  | computed |
| CustomerId | bigint | NOT NULL |  | crm.Customers |  |
| ContractId | bigint | NULL |  | sales.Contracts |  |
| ProjectId | bigint | NULL |  | prj.Projects |  |
| ProductId | bigint | NULL |  | crm.Products |  |
| ProductLine | varchar(30) | NULL |  |  |  |
| SoftwareVersion | nvarchar(50) | NULL |  |  |  |
| TicketType | varchar(30) | NOT NULL |  |  |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Description | nvarchar(max) | NOT NULL |  |  |  |
| Impact | varchar(10) | NOT NULL |  |  |  |
| Priority | varchar(10) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Channel | varchar(20) | NOT NULL |  |  |  |
| RequesterUserId | bigint | NULL |  | sec.Users |  |
| RequesterName | nvarchar(200) | NULL |  |  |  |
| AssigneeUserId | bigint | NULL |  | sec.Users |  |
| SlaPolicyId | bigint | NULL |  | sup.SlaPolicies |  |
| FirstResponseDueAt | datetime2 | NULL |  |  |  |
| ResolutionDueAt | datetime2 | NULL |  |  |  |
| FirstRespondedAt | datetime2 | NULL |  |  |  |
| ResolvedAt | datetime2 | NULL |  |  |  |
| ClosedAt | datetime2 | NULL |  |  |  |
| SlaPausedAt | datetime2 | NULL |  |  |  |
| SlaPausedMinutes | int | NOT NULL |  |  |  |
| ResponseBreached | bit | NOT NULL |  |  |  |
| ResolutionBreached | bit | NOT NULL |  |  |  |
| ReopenCount | int | NOT NULL |  |  |  |
| ScopeDecision | varchar(20) | NOT NULL |  |  |  |
| ScopeNote | nvarchar(1000) | NULL |  |  |  |
| LinkedProjectTaskId | bigint | NULL |  | prj.ProjectTasks |  |
| SatisfactionScore | tinyint | NULL |  |  |  |
| SatisfactionNote | nvarchar(1000) | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| SlaHolidayChangeId | bigint | NULL |  |  |  |
| SlaResolutionRemainingMinutes | int | NULL |  |  |  |
| SupportPackage | varchar(20) | NULL |  |  |  |
| AgreedDueDate | date | NULL |  |  |  |
| AgreedDueProposalId | bigint | NULL |  | sup.TicketDueDateProposals |  |
| AgreedDueOverdueNotifiedFor | date | NULL |  |  |  |

Index: `IX_Tickets_AgreedDue` (AgreedDueDate) WHERE ([IsDeleted]=(0) AND [AgreedDueDate] IS NOT NULL); `IX_Tickets_Assignee` (AssigneeUserId, Status) WHERE ([IsDeleted]=(0)); `IX_Tickets_Customer` (CustomerId, Status) WHERE ([IsDeleted]=(0)); `IX_Tickets_SlaDue` (Status, ResolutionDueAt) WHERE ([IsDeleted]=(0)); `IX_Tickets_SlaOpen` (Status, SlaPolicyId) WHERE ([IsDeleted]=(0))

### sup.TicketSlaAlerts

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| TicketId | bigint | NOT NULL |  | sup.Tickets |  |
| Kind | varchar(10) | NOT NULL |  |  |  |
| Level | varchar(10) | NOT NULL |  |  |  |
| DueAt | datetime2 | NOT NULL |  |  |  |
| UsedPercent | int | NULL |  |  |  |
| NotifiedUserIds | nvarchar(1000) | NULL |  |  |  |
| RaisedAt | datetime2 | NOT NULL |  |  |  |

Index: `UX_TicketSlaAlerts_Key` (TicketId, Kind, Level, DueAt) UNIQUE


## Schema `wf`

Automation: outbox sự kiện miền, workflow + phiên bản, thực thi, nhật ký thực thi.

```mermaid
erDiagram
    wf_AssignmentCursors {
        varchar Scope PK
    }
    wf_CampaignNodeOutcomes {
        bigint Id PK
        bigint ExecutionId FK
        bigint ReplyWaitId FK
    }
    wf_DomainEventHandlerRuns {
        bigint DomainEventId PK
        varchar HandlerName PK
    }
    wf_DomainEvents {
        bigint Id PK
    }
    wf_ReplyWaits {
        bigint Id PK
        bigint ExecutionId FK
        bigint ReplyId FK
    }
    wf_ScheduledEventMarks {
        bigint Id PK
    }
    wf_WorkflowActionResults {
        bigint Id PK
        bigint ExecutionId FK
    }
    wf_WorkflowExecutionLogs {
        bigint Id PK
        bigint ExecutionId FK
    }
    wf_WorkflowExecutions {
        bigint Id PK
        bigint WorkflowId FK
        bigint DomainEventId FK
        bigint RerunOfExecutionId FK
    }
    wf_WorkflowReminders {
        bigint Id PK
        bigint ExecutionId FK
        bigint UserId FK
    }
    wf_Workflows {
        bigint Id PK
    }
    wf_WorkflowVersions {
        bigint Id PK
        bigint WorkflowId FK
    }
    wf_WorkflowExecutions ||--o{ wf_CampaignNodeOutcomes : "ExecutionId"
    wf_ReplyWaits |o--o{ wf_CampaignNodeOutcomes : "ReplyWaitId"
    wf_DomainEvents ||--o{ wf_DomainEventHandlerRuns : "DomainEventId"
    wf_WorkflowExecutions ||--o{ wf_ReplyWaits : "ExecutionId"
    mkt_MessageReplies |o--o{ wf_ReplyWaits : "ReplyId"
    wf_WorkflowExecutions ||--o{ wf_WorkflowActionResults : "ExecutionId"
    wf_WorkflowExecutions ||--o{ wf_WorkflowExecutionLogs : "ExecutionId"
    wf_DomainEvents |o--o{ wf_WorkflowExecutions : "DomainEventId"
    wf_WorkflowExecutions |o--o{ wf_WorkflowExecutions : "RerunOfExecutionId"
    wf_Workflows ||--o{ wf_WorkflowExecutions : "WorkflowId"
    wf_WorkflowExecutions ||--o{ wf_WorkflowReminders : "ExecutionId"
    sec_Users ||--o{ wf_WorkflowReminders : "UserId"
    wf_Workflows ||--o{ wf_WorkflowVersions : "WorkflowId"
```

### wf.AssignmentCursors

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Scope | varchar(200) | NOT NULL | PK |  |  |
| LastUserId | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NOT NULL |  |  |  |

### wf.CampaignNodeOutcomes

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ExecutionId | bigint | NOT NULL |  | wf.WorkflowExecutions |  |
| WorkflowId | bigint | NOT NULL |  |  |  |
| NodeId | varchar(50) | NOT NULL |  |  |  |
| NodeType | varchar(40) | NOT NULL |  |  |  |
| RecipientType | varchar(20) | NULL |  |  |  |
| RecipientId | bigint | NULL |  |  |  |
| RecipientName | nvarchar(300) | NULL |  |  |  |
| Outcome | varchar(30) | NOT NULL |  |  |  |
| Detail | nvarchar(1000) | NULL |  |  |  |
| ReplyWaitId | bigint | NULL |  | wf.ReplyWaits |  |
| IsTestRun | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_CampaignNodeOutcomes_Exec` (ExecutionId); `IX_CampaignNodeOutcomes_Node` (WorkflowId, NodeId, Outcome)

### wf.DomainEventHandlerRuns

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| DomainEventId | bigint | NOT NULL | PK | wf.DomainEvents |  |
| HandlerName | varchar(100) | NOT NULL | PK |  |  |
| ProcessedAt | datetime2 | NOT NULL |  |  |  |

### wf.DomainEvents

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EventType | varchar(100) | NOT NULL |  |  |  |
| EntityType | varchar(30) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| PayloadJson | nvarchar(max) | NULL |  |  |  |
| ActorUserId | bigint | NULL |  |  |  |
| OriginApplicationId | bigint | NULL |  |  |  |
| CorrelationId | varchar(64) | NULL |  |  |  |
| CausationDepth | int | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Attempts | int | NOT NULL |  |  |  |
| LockedUntil | datetime2 | NULL |  |  |  |
| LastError | nvarchar(2000) | NULL |  |  |  |
| OccurredAt | datetime2 | NOT NULL |  |  |  |
| ProcessedAt | datetime2 | NULL |  |  |  |

Index: `IX_DomainEvents_Correlation` (CorrelationId) WHERE ([CorrelationId] IS NOT NULL); `IX_DomainEvents_Entity` (EntityType, EntityId); `IX_DomainEvents_Pending` (Status, Id) WHERE ([Status] IN ('PENDING', 'PROCESSING'))

### wf.ReplyWaits

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ExecutionId | bigint | NOT NULL |  | wf.WorkflowExecutions |  |
| WorkflowId | bigint | NOT NULL |  |  |  |
| NodeId | varchar(50) | NOT NULL |  |  |  |
| Channel | varchar(10) | NOT NULL |  |  |  |
| LeadId | bigint | NULL |  |  |  |
| ContactId | bigint | NULL |  |  |  |
| CustomerId | bigint | NULL |  |  |  |
| Email | nvarchar(256) | NULL |  |  |  |
| Phone | nvarchar(32) | NULL |  |  |  |
| SinceAt | datetime2 | NOT NULL |  |  |  |
| StartedAt | datetime2 | NOT NULL |  |  |  |
| DeadlineAt | datetime2 | NOT NULL |  |  |  |
| Status | varchar(12) | NOT NULL |  |  |  |
| ReplyId | bigint | NULL |  | mkt.MessageReplies |  |
| ResolvedAt | datetime2 | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_ReplyWaits_Exec` (ExecutionId, NodeId); `IX_ReplyWaits_Waiting` (Status) WHERE ([Status]='WAITING'); `IX_ReplyWaits_Workflow` (WorkflowId, NodeId, Status)

### wf.ScheduledEventMarks

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| EventType | varchar(100) | NOT NULL |  |  |  |
| EntityType | varchar(30) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| Bucket | varchar(60) | NOT NULL |  |  |  |
| DomainEventId | bigint | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `UQ_ScheduledEventMarks` (EventType, EntityType, EntityId, Bucket) UNIQUE

### wf.WorkflowActionResults

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ExecutionId | bigint | NOT NULL |  | wf.WorkflowExecutions |  |
| NodeId | varchar(50) | NOT NULL |  |  |  |
| NodeType | varchar(40) | NOT NULL |  |  |  |
| ResultType | varchar(30) | NOT NULL |  |  |  |
| ResultId | bigint | NOT NULL |  |  |  |
| Summary | nvarchar(500) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_WfActionResults_Exec` (ExecutionId, NodeId)

### wf.WorkflowExecutionLogs

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ExecutionId | bigint | NOT NULL |  | wf.WorkflowExecutions |  |
| NodeId | varchar(50) | NOT NULL |  |  |  |
| NodeType | varchar(40) | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| Message | nvarchar(2000) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_WfExecutionLogs_Exec` (ExecutionId, Id)

### wf.WorkflowExecutions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| WorkflowId | bigint | NOT NULL |  | wf.Workflows |  |
| VersionNo | int | NOT NULL |  |  |  |
| DomainEventId | bigint | NULL |  | wf.DomainEvents |  |
| EntityType | varchar(30) | NOT NULL |  |  |  |
| EntityId | bigint | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| CurrentNodeId | varchar(50) | NULL |  |  |  |
| ResumeAt | datetime2 | NULL |  |  |  |
| LockedUntil | datetime2 | NULL |  |  |  |
| StepCount | int | NOT NULL |  |  |  |
| IsTestRun | bit | NOT NULL |  |  |  |
| ContextJson | nvarchar(max) | NULL |  |  |  |
| Error | nvarchar(2000) | NULL |  |  |  |
| StartedAt | datetime2 | NOT NULL |  |  |  |
| FinishedAt | datetime2 | NULL |  |  |  |
| RateLimitKey | varchar(80) | NULL |  |  |  |
| RerunOfExecutionId | bigint | NULL |  | wf.WorkflowExecutions |  |
| RerunBy | bigint | NULL |  |  |  |

Index: `IX_WfExecutions_Entity` (WorkflowId, EntityType, EntityId, StartedAt); `IX_WfExecutions_RateLimit` (WorkflowId, RateLimitKey, StartedAt) WHERE ([RateLimitKey] IS NOT NULL); `IX_WfExecutions_RerunOf` (RerunOfExecutionId) WHERE ([RerunOfExecutionId] IS NOT NULL); `IX_WfExecutions_StartedAt` (StartedAt); `IX_WfExecutions_Waiting` (Status, ResumeAt) WHERE ([Status] IN ('WAITING', 'RUNNING')); `UX_WfExecutions_Event` (WorkflowId, DomainEventId) UNIQUE WHERE ([DomainEventId] IS NOT NULL AND [RerunOfExecutionId] IS NULL)

### wf.WorkflowReminders

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| ExecutionId | bigint | NOT NULL |  | wf.WorkflowExecutions |  |
| WorkflowId | bigint | NOT NULL |  |  |  |
| NodeId | varchar(50) | NOT NULL |  |  |  |
| UserId | bigint | NOT NULL |  | sec.Users |  |
| Title | nvarchar(300) | NOT NULL |  |  |  |
| Body | nvarchar(2000) | NULL |  |  |  |
| Link | nvarchar(500) | NULL |  |  |  |
| EntityType | varchar(30) | NULL |  |  |  |
| EntityId | bigint | NULL |  |  |  |
| DueAt | datetime2 | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| NotificationId | bigint | NULL |  |  |  |
| SentAt | datetime2 | NULL |  |  |  |
| Error | nvarchar(500) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

Index: `IX_WfReminders_Due` (Status, DueAt) WHERE ([Status]='PENDING'); `UQ_WfReminders` (ExecutionId, NodeId, UserId) UNIQUE

### wf.Workflows

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Code | varchar(80) | NOT NULL |  |  |  |
| Name | nvarchar(200) | NOT NULL |  |  |  |
| Description | nvarchar(2000) | NULL |  |  |  |
| TriggerEvent | varchar(100) | NOT NULL |  |  |  |
| DefinitionJson | nvarchar(max) | NOT NULL |  |  |  |
| VersionNo | int | NOT NULL |  |  |  |
| Status | varchar(20) | NOT NULL |  |  |  |
| IsSystem | bit | NOT NULL |  |  |  |
| MaxRunsPerEntityPerDay | int | NOT NULL |  |  |  |
| ApprovedBy | bigint | NULL |  |  |  |
| ApprovedAt | datetime2 | NULL |  |  |  |
| IsDeleted | bit | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| UpdatedAt | datetime2 | NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |
| RowVersion | timestamp | NOT NULL |  |  |  |
| TriggerConfigJson | nvarchar(2000) | NULL |  |  |  |

Index: `IX_Workflows_Trigger` (TriggerEvent, Status) WHERE ([IsDeleted]=(0)); `UX_Workflows_Code` (Code) UNIQUE WHERE ([IsDeleted]=(0))

### wf.WorkflowVersions

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| WorkflowId | bigint | NOT NULL |  | wf.Workflows |  |
| VersionNo | int | NOT NULL |  |  |  |
| TriggerEvent | varchar(100) | NOT NULL |  |  |  |
| DefinitionJson | nvarchar(max) | NOT NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |
| CreatedBy | bigint | NULL |  |  |  |
| TriggerConfigJson | nvarchar(2000) | NULL |  |  |  |
| Name | nvarchar(200) | NULL |  |  |  |
| MaxRunsPerEntityPerDay | int | NULL |  |  |  |
| PublishedAt | datetime2 | NULL |  |  |  |
| PublishedBy | bigint | NULL |  |  |  |
| RolledBackFromVersionNo | int | NULL |  |  |  |

Index: `UQ_WorkflowVersions` (WorkflowId, VersionNo) UNIQUE


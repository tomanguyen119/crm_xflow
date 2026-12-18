# DATABASE DESIGN — xFlow AI CRM

> Tài liệu này được **sinh tự động từ cơ sở dữ liệu thật** sau khi chạy toàn bộ migration (`backend/src/XFlow.Crm.Infrastructure/Database/Migrations`). Không chỉnh tay — chạy lại `tools/gen-db-doc.sh` khi schema thay đổi.

## Nguyên tắc thiết kế

- SQL Server 2022; migration DbUp nhúng (journal `dbo.SchemaVersions`), chạy khi khởi động (`Database:MigrateOnStartup`). Dải số migration theo module: 0001–0099 nền tảng, 01xx identity, 02xx CRM, 03xx sales, 04xx integration, 05xx automation, 06xx marketing, 07xx reporting/discovery, 08xx delivery (dự án/hỗ trợ), 09xx AI.
- Khoá chính `BIGINT IDENTITY`; mã nghiệp vụ là cột tính toán PERSISTED (KH000001, LD0000001, DA000001, TK0000001…).
- Soft delete bằng `IsDeleted`; index lọc `WHERE IsDeleted = 0` cho truy vấn nóng.
- Kiểm soát đồng thời bằng `ROWVERSION` (API trả/nhận `rowVersion` base64).
- Trạng thái dùng `VARCHAR` + `CHECK` constraint; tiền tệ `DECIMAL(18,2)`; thời gian `DATETIME2(3)` UTC.
- Mọi thay đổi quan trọng ghi `core.AuditLogs`; sự kiện miền ghi cùng transaction vào outbox `wf.DomainEvents`.
- Bí mật (API key nhà cung cấp, secret tích hợp) mã hoá AES-256-GCM trước khi lưu; API key website chỉ lưu hash.

**Tổng số bảng:** 144 trong 12 schema. **View:** `sales.vReceivables`

## Mục lục

- **ai** (6 bảng) — AI Agent Center: hội thoại, tin nhắn, lời gọi tool, hành động đề xuất (cần xác nhận), insight.
- **core** (7 bảng) — Dịch vụ dùng chung: audit log, thông báo, tệp đính kèm (quét virus), cấu hình (bí mật mã hoá AES-GCM).
- **crm** (18 bảng) — CRM: sản phẩm/module/bảng giá, khách hàng, người liên hệ, lead, cơ hội (12 giai đoạn), hoạt động, công việc.
- **cs** (3 bảng) — 
- **discovery** (6 bảng) — Tìm kiếm khách hàng tiềm năng (AI Lead Discovery): nguồn, chiến dịch, lần chạy, kết quả.
- **intg** (6 bảng) — Tích hợp website: ứng dụng tích hợp (API key/HMAC), nhật ký request, webhook, đồng bộ hai chiều.
- **mkt** (31 bảng) — Marketing: mẫu tin, nhật ký gửi, huỷ đăng ký, phân khúc, chiến dịch, người nhận, tracking, tag.
- **prj** (16 bảng) — Dự án triển khai: checklist mẫu, dự án, thành viên, giai đoạn, công việc (WBS), phụ thuộc, bình luận, phê duyệt, dữ liệu khách gửi.
- **sales** (21 bảng) — Bán hàng: báo giá (phiên bản), hợp đồng, lịch thanh toán, thanh toán, đối soát ngân hàng; view công nợ.
- **sec** (8 bảng) — Bảo mật & tổ chức: người dùng, phòng ban, vai trò, quyền, refresh token, kỹ năng nhân sự.
- **sup** (10 bảng) — Hỗ trợ: chính sách SLA, ticket, bình luận, lịch sử, yêu cầu thay đổi, kho tri thức.
- **wf** (12 bảng) — Automation: outbox sự kiện miền, workflow + phiên bản, thực thi, nhật ký thực thi.

## Schema `ai`

AI Agent Center: hội thoại, tin nhắn, lời gọi tool, hành động đề xuất (cần xác nhận), insight.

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

### core.Settings

| Cột | Kiểu | Null | Khoá | Tham chiếu | Ghi chú |
|---|---|---|---|---|---|
| Id | bigint | NOT NULL | PK |  | identity |
| Key | varchar(100) | NOT NULL |  |  |  |
| ValueJson | nvarchar(max) | NOT NULL |  |  |  |
| IsSecret | bit | NOT NULL |  |  |  |
| UpdatedAt | datetime2 | NOT NULL |  |  |  |
| UpdatedBy | bigint | NULL |  |  |  |

Index: `UQ_Settings_Key` (Key) UNIQUE


## Schema `crm`

CRM: sản phẩm/module/bảng giá, khách hàng, người liên hệ, lead, cơ hội (12 giai đoạn), hoạt động, công việc.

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

Index: `IX_Leads_CompanyDomain` (CompanyDomain) WHERE ([CompanyDomain] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_CompanyName` (NormalizedCompanyName) WHERE ([NormalizedCompanyName] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_Email` (NormalizedEmail) WHERE ([NormalizedEmail] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_Owner` (OwnerUserId, Status) WHERE ([IsDeleted]=(0)); `IX_Leads_OwnerAssignedAt` (OwnerUserId, AssignedAt); `IX_Leads_Phone` (NormalizedPhone) WHERE ([NormalizedPhone] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_Qualification` (Qualification, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_Leads_Source` (SourceWebsite, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_Leads_Status` (Status, CreatedAt) WHERE ([IsDeleted]=(0)); `IX_Leads_TaxCode` (TaxCode) WHERE ([TaxCode] IS NOT NULL AND [IsDeleted]=(0)); `IX_Leads_UtmCampaign` (UtmCampaign) WHERE ([UtmCampaign] IS NOT NULL AND [IsDeleted]=(0)); `IX_Rpt_Leads_CompanyName` (NormalizedCompanyName) WHERE ([NormalizedCompanyName] IS NOT NULL AND [IsDeleted]=(0)); `IX_Rpt_Leads_CreatedAt` (CreatedAt) WHERE ([IsDeleted]=(0))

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

Index: `IX_CustomerProducts_Contract` (ContractId); `IX_CustomerProducts_Customer` (CustomerId, Status); `UX_CustomerProducts_Item` (ContractItemId) UNIQUE


## Schema `discovery`

Tìm kiếm khách hàng tiềm năng (AI Lead Discovery): nguồn, chiến dịch, lần chạy, kết quả.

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

Index: `IX_ProjectDocuments_Project` (ProjectId, PhaseId, DocType); `IX_ProjectDocuments_Root` (RootFileId)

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

Index: `IX_RenewalCases_Contract` (ContractId); `IX_RenewalCases_Owner` (OwnerUserId) WHERE ([OwnerUserId] IS NOT NULL); `IX_RenewalCases_Quotation` (QuotationId) WHERE ([QuotationId] IS NOT NULL); `IX_RenewalCases_Status` (Status, TermEndDate); `UX_RenewalCases_TermEnd` (ServiceTermId, TermEndDate) UNIQUE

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
| SkillCode | varchar(50) | NOT NULL |  |  |  |
| Level | tinyint | NOT NULL |  |  |  |
| YearsOfExperience | decimal(4,1) | NULL |  |  |  |
| Note | nvarchar(500) | NULL |  |  |  |
| CreatedAt | datetime2 | NOT NULL |  |  |  |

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

Index: `UQ_Roles_Code` (Code) UNIQUE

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


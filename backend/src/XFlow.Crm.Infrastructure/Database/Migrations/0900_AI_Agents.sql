-- =============================================================
-- 0900 AI Agent Center: conversations, messages, tool calls,
--      proposed actions (human-confirmed), daily insights,
--      permissions and role mapping
-- =============================================================
IF SCHEMA_ID('ai') IS NULL EXEC('CREATE SCHEMA ai');
GO

CREATE TABLE ai.Conversations (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_AiConversations PRIMARY KEY,
    UserId             BIGINT NOT NULL CONSTRAINT FK_AiConversations_User REFERENCES sec.Users(Id),
    AgentType          VARCHAR(20) NOT NULL CONSTRAINT CK_AiConversations_Agent CHECK (AgentType IN ('SALES','MARKETING','PROJECT','SUPPORT','MANAGEMENT')),
    Title              NVARCHAR(200) NOT NULL,
    Status             VARCHAR(20) NOT NULL CONSTRAINT DF_AiConversations_Status DEFAULT 'ACTIVE'
                       CONSTRAINT CK_AiConversations_Status CHECK (Status IN ('ACTIVE','ARCHIVED')),
    Model              VARCHAR(100) NULL,
    TotalInputTokens   BIGINT NOT NULL CONSTRAINT DF_AiConversations_In DEFAULT 0,
    TotalOutputTokens  BIGINT NOT NULL CONSTRAINT DF_AiConversations_Out DEFAULT 0,
    TotalCost          DECIMAL(18,6) NOT NULL CONSTRAINT DF_AiConversations_Cost DEFAULT 0,
    LastMessageAt      DATETIME2(3) NULL,
    IsDeleted          BIT NOT NULL CONSTRAINT DF_AiConversations_IsDeleted DEFAULT 0,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_AiConversations_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION
);
CREATE INDEX IX_AiConversations_User ON ai.Conversations(UserId, LastMessageAt DESC) WHERE IsDeleted = 0;

-- One row per Messages API message. ContentJson is the exact content array sent to / returned by the model, so later turns
-- replay it unchanged (thinking and tool_use blocks included). DisplayText is what the UI shows.
CREATE TABLE ai.Messages (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_AiMessages PRIMARY KEY,
    ConversationId     BIGINT NOT NULL CONSTRAINT FK_AiMessages_Conversation REFERENCES ai.Conversations(Id),
    UserId             BIGINT NOT NULL,
    TurnId             UNIQUEIDENTIFIER NOT NULL,
    Role               VARCHAR(10) NOT NULL CONSTRAINT CK_AiMessages_Role CHECK (Role IN ('USER','ASSISTANT')),
    Kind               VARCHAR(20) NOT NULL CONSTRAINT CK_AiMessages_Kind CHECK (Kind IN ('PROMPT','TOOL_USE','TOOL_RESULT','ANSWER')),
    ContentJson        NVARCHAR(MAX) NOT NULL,
    DisplayText        NVARCHAR(MAX) NULL,
    IncludeInContext   BIT NOT NULL CONSTRAINT DF_AiMessages_Ctx DEFAULT 1,
    Iteration          INT NOT NULL CONSTRAINT DF_AiMessages_Iter DEFAULT 0,
    StopReason         VARCHAR(30) NULL,
    Outcome            VARCHAR(30) NULL CONSTRAINT CK_AiMessages_Outcome CHECK (Outcome IS NULL OR Outcome IN
                       ('COMPLETED','REFUSED','MAX_ITERATIONS','BUDGET_EXCEEDED','MAX_TOKENS','ERROR')),
    RefusalCategory    VARCHAR(50) NULL,
    Model              VARCHAR(100) NULL,
    InputTokens        INT NOT NULL CONSTRAINT DF_AiMessages_In DEFAULT 0,
    OutputTokens       INT NOT NULL CONSTRAINT DF_AiMessages_Out DEFAULT 0,
    CacheReadTokens    INT NOT NULL CONSTRAINT DF_AiMessages_CacheR DEFAULT 0,
    CacheWriteTokens   INT NOT NULL CONSTRAINT DF_AiMessages_CacheW DEFAULT 0,
    Cost               DECIMAL(18,6) NULL,
    CitationsJson      NVARCHAR(MAX) NULL,
    UnverifiedNumbersJson NVARCHAR(MAX) NULL,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_AiMessages_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL
);
CREATE INDEX IX_AiMessages_Conversation ON ai.Messages(ConversationId, Id);
CREATE INDEX IX_AiMessages_UserDay ON ai.Messages(UserId, CreatedAt) INCLUDE (InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens);

CREATE TABLE ai.ToolCalls (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_AiToolCalls PRIMARY KEY,
    ConversationId     BIGINT NOT NULL CONSTRAINT FK_AiToolCalls_Conversation REFERENCES ai.Conversations(Id),
    MessageId          BIGINT NOT NULL CONSTRAINT FK_AiToolCalls_Message REFERENCES ai.Messages(Id),
    TurnId             UNIQUEIDENTIFIER NOT NULL,
    ToolUseId          VARCHAR(100) NOT NULL,
    ToolName           VARCHAR(100) NOT NULL,
    ArgumentsJson      NVARCHAR(MAX) NOT NULL,
    ResultSummary      NVARCHAR(1000) NULL,
    RecordsJson        NVARCHAR(MAX) NULL,
    IsError            BIT NOT NULL CONSTRAINT DF_AiToolCalls_IsError DEFAULT 0,
    DurationMs         INT NOT NULL CONSTRAINT DF_AiToolCalls_Duration DEFAULT 0,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_AiToolCalls_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL
);
CREATE INDEX IX_AiToolCalls_Conversation ON ai.ToolCalls(ConversationId, Id);

CREATE TABLE ai.AgentActions (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_AiAgentActions PRIMARY KEY,
    Code               AS CONCAT('AIA', RIGHT(CONCAT('0000000', Id), 7)) PERSISTED,
    ConversationId     BIGINT NOT NULL CONSTRAINT FK_AiAgentActions_Conversation REFERENCES ai.Conversations(Id),
    ToolCallId         BIGINT NULL CONSTRAINT FK_AiAgentActions_ToolCall REFERENCES ai.ToolCalls(Id),
    AgentType          VARCHAR(20) NOT NULL,
    ActionType         VARCHAR(30) NOT NULL CONSTRAINT CK_AiAgentActions_Type CHECK (ActionType IN
                       ('CREATE_TASK','SEND_MESSAGE','UPDATE_LEAD_STATUS','ASSIGN_OWNER','CREATE_ACTIVITY','QUOTATION_NOTES')),
    Status             VARCHAR(20) NOT NULL CONSTRAINT DF_AiAgentActions_Status DEFAULT 'PROPOSED'
                       CONSTRAINT CK_AiAgentActions_Status CHECK (Status IN ('PROPOSED','CONFIRMED','EXECUTED','FAILED','REJECTED')),
    EntityType         VARCHAR(30) NOT NULL,
    EntityId           BIGINT NOT NULL,
    EntityCode         NVARCHAR(50) NULL,
    Title              NVARCHAR(300) NOT NULL,
    Reason             NVARCHAR(1000) NULL,
    PayloadJson        NVARCHAR(MAX) NOT NULL,
    ProposedBy         BIGINT NOT NULL CONSTRAINT FK_AiAgentActions_ProposedBy REFERENCES sec.Users(Id),
    DecidedBy          BIGINT NULL CONSTRAINT FK_AiAgentActions_DecidedBy REFERENCES sec.Users(Id),
    DecidedAt          DATETIME2(3) NULL,
    DecisionNote       NVARCHAR(1000) NULL,
    ExecutedAt         DATETIME2(3) NULL,
    ResultJson         NVARCHAR(MAX) NULL,
    Error              NVARCHAR(1000) NULL,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_AiAgentActions_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION
);
CREATE INDEX IX_AiAgentActions_Conversation ON ai.AgentActions(ConversationId, Id);
CREATE INDEX IX_AiAgentActions_Status ON ai.AgentActions(Status, CreatedAt DESC);
CREATE INDEX IX_AiAgentActions_ProposedBy ON ai.AgentActions(ProposedBy, Status);

-- Scheduled insights (daily management digest). One row per user, type and date (idempotent re-runs).
CREATE TABLE ai.Insights (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_AiInsights PRIMARY KEY,
    InsightType        VARCHAR(30) NOT NULL CONSTRAINT CK_AiInsights_Type CHECK (InsightType IN ('DAILY_DIGEST')),
    UserId             BIGINT NOT NULL CONSTRAINT FK_AiInsights_User REFERENCES sec.Users(Id),
    ForDate            DATE NOT NULL,
    Title              NVARCHAR(300) NOT NULL,
    Body               NVARCHAR(MAX) NOT NULL,
    DataJson           NVARCHAR(MAX) NOT NULL,
    NotificationId     BIGINT NULL,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_AiInsights_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UX_AiInsights ON ai.Insights(InsightType, UserId, ForDate);
GO

-- ------------------- permissions -------------------
INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('ai.use','ai',N'Sử dụng AI Agent Center'),
('ai.agents.sales','ai',N'AI agent bán hàng'),
('ai.agents.marketing','ai',N'AI agent marketing'),
('ai.agents.project','ai',N'AI agent dự án'),
('ai.agents.support','ai',N'AI agent hỗ trợ'),
('ai.agents.management','ai',N'AI agent quản trị'),
('ai.actions.confirm','ai',N'Xác nhận hành động do AI đề xuất'),
('ai.settings.manage','ai',N'Cấu hình AI agent');

-- Customer roles (CUSTOMER_ADMIN / CUSTOMER_USER) intentionally get no AI permission.
DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','ai.%'),
('EXECUTIVE','ai.use'),('EXECUTIVE','ai.agents.%'),('EXECUTIVE','ai.actions.confirm'),
('SALES_MANAGER','ai.use'),('SALES_MANAGER','ai.agents.sales'),('SALES_MANAGER','ai.agents.management'),('SALES_MANAGER','ai.actions.confirm'),
('SALES_STAFF','ai.use'),('SALES_STAFF','ai.agents.sales'),('SALES_STAFF','ai.actions.confirm'),
('PRESALES','ai.use'),('PRESALES','ai.agents.sales'),
('MARKETING_MANAGER','ai.use'),('MARKETING_MANAGER','ai.agents.marketing'),('MARKETING_MANAGER','ai.actions.confirm'),
('MARKETING_STAFF','ai.use'),('MARKETING_STAFF','ai.agents.marketing'),
('PROJECT_MANAGER','ai.use'),('PROJECT_MANAGER','ai.agents.project'),('PROJECT_MANAGER','ai.agents.support'),('PROJECT_MANAGER','ai.actions.confirm'),
('CONSULTANT','ai.use'),('CONSULTANT','ai.agents.project'),
('DEVELOPER','ai.use'),('DEVELOPER','ai.agents.project'),
('TESTER','ai.use'),('TESTER','ai.agents.project'),
('SUPPORT','ai.use'),('SUPPORT','ai.agents.support'),('SUPPORT','ai.actions.confirm'),
('ACCOUNTANT','ai.use'),('ACCOUNTANT','ai.agents.management');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

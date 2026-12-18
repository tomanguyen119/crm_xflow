-- =============================================================
-- 0850 Support: tickets, SLA policies, comments, history,
--      change requests, knowledge base
-- =============================================================
IF SCHEMA_ID('sup') IS NULL EXEC('CREATE SCHEMA sup');
GO

CREATE TABLE sup.SlaPolicies (
    Id                    BIGINT IDENTITY(1,1) CONSTRAINT PK_SlaPolicies PRIMARY KEY,
    Name                  NVARCHAR(200) NOT NULL,
    ContractId            BIGINT NULL CONSTRAINT FK_SlaPolicies_Contract REFERENCES sales.Contracts(Id),
    ProductLine           VARCHAR(30) NULL,
    TicketType            VARCHAR(30) NULL,
    Priority              VARCHAR(10) NOT NULL CONSTRAINT CK_SlaPolicies_Priority CHECK (Priority IN ('CRITICAL','HIGH','MEDIUM','LOW')),
    FirstResponseMinutes  INT NOT NULL CONSTRAINT CK_SlaPolicies_Resp CHECK (FirstResponseMinutes > 0),
    ResolutionMinutes     INT NOT NULL CONSTRAINT CK_SlaPolicies_Resol CHECK (ResolutionMinutes > 0),
    BusinessHoursOnly     BIT NOT NULL CONSTRAINT DF_SlaPolicies_BH DEFAULT 1,
    WarningPercent        INT NOT NULL CONSTRAINT DF_SlaPolicies_Warn DEFAULT 80,
    IsActive              BIT NOT NULL CONSTRAINT DF_SlaPolicies_IsActive DEFAULT 1,
    CreatedAt             DATETIME2(3) NOT NULL CONSTRAINT DF_SlaPolicies_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy             BIGINT NULL,
    UpdatedAt             DATETIME2(3) NULL,
    UpdatedBy             BIGINT NULL
);

CREATE TABLE sup.Tickets (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_Tickets PRIMARY KEY,
    Code              AS CONCAT('TK', RIGHT(CONCAT('0000000', Id), 7)) PERSISTED,
    CustomerId        BIGINT NOT NULL CONSTRAINT FK_Tickets_Customer REFERENCES crm.Customers(Id),
    ContractId        BIGINT NULL CONSTRAINT FK_Tickets_Contract REFERENCES sales.Contracts(Id),
    ProjectId         BIGINT NULL CONSTRAINT FK_Tickets_Project REFERENCES prj.Projects(Id),
    ProductId         BIGINT NULL CONSTRAINT FK_Tickets_Product REFERENCES crm.Products(Id),
    ProductLine       VARCHAR(30) NULL,
    SoftwareVersion   NVARCHAR(50) NULL,
    TicketType        VARCHAR(30) NOT NULL CONSTRAINT CK_Tickets_Type CHECK (TicketType IN ('BUG','BUSINESS_ERROR','SUPPORT','HOWTO','CHANGE_REQUEST','FEATURE_REQUEST','INTEGRATION','UPGRADE','MAINTENANCE')),
    Title             NVARCHAR(300) NOT NULL,
    Description       NVARCHAR(MAX) NOT NULL,
    Impact            VARCHAR(10) NOT NULL CONSTRAINT DF_Tickets_Impact DEFAULT 'MEDIUM' CONSTRAINT CK_Tickets_Impact CHECK (Impact IN ('CRITICAL','HIGH','MEDIUM','LOW')),
    Priority          VARCHAR(10) NOT NULL CONSTRAINT DF_Tickets_Priority DEFAULT 'MEDIUM' CONSTRAINT CK_Tickets_Priority CHECK (Priority IN ('CRITICAL','HIGH','MEDIUM','LOW')),
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_Tickets_Status DEFAULT 'NEW'
                      CONSTRAINT CK_Tickets_Status CHECK (Status IN ('NEW','ACKNOWLEDGED','ANALYZING','WAITING_CUSTOMER','IN_PROGRESS','WAITING_TEST','RESOLVED','WAITING_CONFIRMATION','CLOSED')),
    Channel           VARCHAR(20) NOT NULL CONSTRAINT DF_Tickets_Channel DEFAULT 'PORTAL' CONSTRAINT CK_Tickets_Channel CHECK (Channel IN ('PORTAL','STAFF','EMAIL','PHONE','WEBSITE')),
    RequesterUserId   BIGINT NULL CONSTRAINT FK_Tickets_Requester REFERENCES sec.Users(Id),
    RequesterName     NVARCHAR(200) NULL,
    AssigneeUserId    BIGINT NULL CONSTRAINT FK_Tickets_Assignee REFERENCES sec.Users(Id),
    SlaPolicyId       BIGINT NULL CONSTRAINT FK_Tickets_Sla REFERENCES sup.SlaPolicies(Id),
    FirstResponseDueAt DATETIME2(3) NULL,
    ResolutionDueAt   DATETIME2(3) NULL,
    FirstRespondedAt  DATETIME2(3) NULL,
    ResolvedAt        DATETIME2(3) NULL,
    ClosedAt          DATETIME2(3) NULL,
    SlaPausedAt       DATETIME2(3) NULL,        -- paused while WAITING_CUSTOMER
    SlaPausedMinutes  INT NOT NULL CONSTRAINT DF_Tickets_Paused DEFAULT 0,
    ResponseBreached  BIT NOT NULL CONSTRAINT DF_Tickets_RespBreach DEFAULT 0,
    ResolutionBreached BIT NOT NULL CONSTRAINT DF_Tickets_ResolBreach DEFAULT 0,
    ReopenCount       INT NOT NULL CONSTRAINT DF_Tickets_Reopen DEFAULT 0,
    -- scope check against contract/maintenance: IN_SCOPE (free under warranty/maintenance), BILLABLE, UNDECIDED
    ScopeDecision     VARCHAR(20) NOT NULL CONSTRAINT DF_Tickets_Scope DEFAULT 'UNDECIDED' CONSTRAINT CK_Tickets_Scope CHECK (ScopeDecision IN ('UNDECIDED','IN_SCOPE','BILLABLE','OUT_OF_SCOPE')),
    ScopeNote         NVARCHAR(1000) NULL,
    LinkedProjectTaskId BIGINT NULL CONSTRAINT FK_Tickets_ProjectTask REFERENCES prj.ProjectTasks(Id),
    SatisfactionScore TINYINT NULL CONSTRAINT CK_Tickets_Csat CHECK (SatisfactionScore BETWEEN 1 AND 5),
    SatisfactionNote  NVARCHAR(1000) NULL,
    IsDeleted         BIT NOT NULL CONSTRAINT DF_Tickets_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_Tickets_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION
);
CREATE INDEX IX_Tickets_Customer ON sup.Tickets(CustomerId, Status) WHERE IsDeleted = 0;
CREATE INDEX IX_Tickets_Assignee ON sup.Tickets(AssigneeUserId, Status) WHERE IsDeleted = 0;
CREATE INDEX IX_Tickets_SlaDue ON sup.Tickets(Status, ResolutionDueAt) WHERE IsDeleted = 0;

CREATE TABLE sup.TicketComments (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_TicketComments PRIMARY KEY,
    TicketId     BIGINT NOT NULL CONSTRAINT FK_TicketComments_Ticket REFERENCES sup.Tickets(Id),
    AuthorUserId BIGINT NOT NULL CONSTRAINT FK_TicketComments_Author REFERENCES sec.Users(Id),
    Body         NVARCHAR(MAX) NOT NULL,
    IsInternal   BIT NOT NULL CONSTRAINT DF_TicketComments_Internal DEFAULT 0,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_TicketComments_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_TicketComments_Ticket ON sup.TicketComments(TicketId, CreatedAt);

CREATE TABLE sup.TicketHistory (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_TicketHistory PRIMARY KEY,
    TicketId   BIGINT NOT NULL CONSTRAINT FK_TicketHistory_Ticket REFERENCES sup.Tickets(Id),
    Field      VARCHAR(50) NOT NULL,
    OldValue   NVARCHAR(500) NULL,
    NewValue   NVARCHAR(500) NULL,
    Note       NVARCHAR(1000) NULL,
    ChangedBy  BIGINT NULL,
    ChangedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_TicketHistory_ChangedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_TicketHistory_Ticket ON sup.TicketHistory(TicketId, ChangedAt);

CREATE TABLE sup.ChangeRequests (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_ChangeRequests PRIMARY KEY,
    Code            AS CONCAT('CR', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    TicketId        BIGINT NULL CONSTRAINT FK_ChangeRequests_Ticket REFERENCES sup.Tickets(Id),
    CustomerId      BIGINT NOT NULL CONSTRAINT FK_ChangeRequests_Customer REFERENCES crm.Customers(Id),
    ProjectId       BIGINT NULL CONSTRAINT FK_ChangeRequests_Project REFERENCES prj.Projects(Id),
    Title           NVARCHAR(300) NOT NULL,
    Description     NVARCHAR(MAX) NULL,
    EstimatedEffortDays DECIMAL(8,2) NULL,
    EstimatedCost   DECIMAL(18,2) NULL,
    IsBillable      BIT NOT NULL CONSTRAINT DF_ChangeRequests_Billable DEFAULT 1,
    Status          VARCHAR(20) NOT NULL CONSTRAINT DF_ChangeRequests_Status DEFAULT 'DRAFT'
                    CONSTRAINT CK_ChangeRequests_Status CHECK (Status IN ('DRAFT','ESTIMATED','QUOTED','APPROVED','REJECTED','IN_PROGRESS','DONE','CANCELLED')),
    QuotationId     BIGINT NULL CONSTRAINT FK_ChangeRequests_Quotation REFERENCES sales.Quotations(Id),
    ApprovedBy      BIGINT NULL,
    ApprovedAt      DATETIME2(3) NULL,
    IsDeleted       BIT NOT NULL CONSTRAINT DF_ChangeRequests_IsDeleted DEFAULT 0,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_ChangeRequests_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy       BIGINT NULL,
    UpdatedAt       DATETIME2(3) NULL,
    UpdatedBy       BIGINT NULL,
    RowVersion      ROWVERSION
);

CREATE TABLE sup.KnowledgeArticles (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_KnowledgeArticles PRIMARY KEY,
    Title        NVARCHAR(300) NOT NULL,
    Body         NVARCHAR(MAX) NOT NULL,
    ProductLine  VARCHAR(30) NULL,
    Tags         NVARCHAR(500) NULL,
    IsPublic     BIT NOT NULL CONSTRAINT DF_KnowledgeArticles_Public DEFAULT 0,   -- visible on customer portal
    Status       VARCHAR(20) NOT NULL CONSTRAINT DF_KnowledgeArticles_Status DEFAULT 'DRAFT' CONSTRAINT CK_KnowledgeArticles_Status CHECK (Status IN ('DRAFT','PUBLISHED','ARCHIVED')),
    ViewCount    INT NOT NULL CONSTRAINT DF_KnowledgeArticles_Views DEFAULT 0,
    IsDeleted    BIT NOT NULL CONSTRAINT DF_KnowledgeArticles_IsDeleted DEFAULT 0,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_KnowledgeArticles_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy    BIGINT NULL,
    UpdatedAt    DATETIME2(3) NULL,
    UpdatedBy    BIGINT NULL
);
GO

INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('tickets.view','support',N'Xem ticket'),('tickets.manage','support',N'Xử lý ticket'),('tickets.assign','support',N'Phân công ticket'),
('sla.manage','support',N'Cấu hình SLA'),('change_requests.manage','support',N'Quản lý change request'),('kb.manage','support',N'Quản lý knowledge base'),
('portal.tickets','portal',N'Tạo/theo dõi ticket trên cổng khách hàng');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','tickets.%'),('ADMIN','portal.tickets'),('ADMIN','sla.manage'),('ADMIN','change_requests.manage'),('ADMIN','kb.manage'),
('EXECUTIVE','tickets.view'),
('SUPPORT','tickets.%'),('SUPPORT','kb.manage'),('SUPPORT','change_requests.manage'),
('PROJECT_MANAGER','tickets.%'),('PROJECT_MANAGER','change_requests.manage'),('PROJECT_MANAGER','sla.manage'),
('DEVELOPER','tickets.view'),('DEVELOPER','tickets.manage'),('TESTER','tickets.view'),('TESTER','tickets.manage'),
('CONSULTANT','tickets.view'),('CONSULTANT','tickets.manage'),('CONSULTANT','kb.manage'),
('SALES_MANAGER','tickets.view'),('SALES_MANAGER','change_requests.manage'),
('CUSTOMER_ADMIN','portal.tickets'),('CUSTOMER_USER','portal.tickets');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

-- =============================================================
-- 1130 Support: bug management and SLA policy by product
--  * sup.Bugs: development bugs (code BUG000001) with steps to reproduce, product / module / affected version, severity, assignee and
--    fix version. Workflow NEW -> CONFIRMED -> IN_PROGRESS -> FIXED -> VERIFIED -> CLOSED, side exits REJECTED / DUPLICATE
--    (duplicate of another bug), reopen back to CONFIRMED / NEW (see XFlow.Crm.Core.Support.BugWorkflow).
--  * sup.BugTickets: many-to-many link between bugs and the customer tickets that reported them. A ticket converted into a bug is
--    also recorded in sup.TicketConversions (TargetType BUG); a ticket linked to an existing bug only gets the link row.
--  * sup.BugHistory: field / status history of a bug.
--  * sup.SlaPolicies.ProductId: SLA policy for a specific product. Resolution order: contract > product > support package >
--    product line > ticket type (most specific first).
--  * permissions bugs.view / bugs.manage (support, support manager, project manager, developer, tester; consultant + executive view).
-- =============================================================
CREATE TABLE sup.Bugs (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_Bugs PRIMARY KEY,
    Code              AS CONCAT('BUG', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    Title             NVARCHAR(300) NOT NULL,
    Description       NVARCHAR(MAX) NOT NULL,
    StepsToReproduce  NVARCHAR(MAX) NULL,
    ProductId         BIGINT NULL CONSTRAINT FK_Bugs_Product REFERENCES crm.Products(Id),
    ModuleId          BIGINT NULL CONSTRAINT FK_Bugs_Module REFERENCES crm.ProductModules(Id),
    AffectedVersion   NVARCHAR(50) NULL,
    Severity          VARCHAR(10) NOT NULL CONSTRAINT DF_Bugs_Severity DEFAULT 'MEDIUM'
                      CONSTRAINT CK_Bugs_Severity CHECK (Severity IN ('CRITICAL','HIGH','MEDIUM','LOW')),
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_Bugs_Status DEFAULT 'NEW'
                      CONSTRAINT CK_Bugs_Status CHECK (Status IN ('NEW','CONFIRMED','IN_PROGRESS','FIXED','VERIFIED','CLOSED','REJECTED','DUPLICATE')),
    AssigneeUserId    BIGINT NULL CONSTRAINT FK_Bugs_Assignee REFERENCES sec.Users(Id),
    FixVersion        NVARCHAR(50) NULL,
    DuplicateOfBugId  BIGINT NULL CONSTRAINT FK_Bugs_DuplicateOf REFERENCES sup.Bugs(Id),
    ResolutionNote    NVARCHAR(2000) NULL,
    FixedAt           DATETIME2(3) NULL,
    VerifiedAt        DATETIME2(3) NULL,
    ClosedAt          DATETIME2(3) NULL,
    IsDeleted         BIT NOT NULL CONSTRAINT DF_Bugs_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_Bugs_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION,
    CONSTRAINT CK_Bugs_Duplicate CHECK (Status <> 'DUPLICATE' OR DuplicateOfBugId IS NOT NULL),
    CONSTRAINT CK_Bugs_NotSelf CHECK (DuplicateOfBugId IS NULL OR DuplicateOfBugId <> Id)
);
CREATE INDEX IX_Bugs_Status ON sup.Bugs(Status, Severity) WHERE IsDeleted = 0;
CREATE INDEX IX_Bugs_Assignee ON sup.Bugs(AssigneeUserId, Status) WHERE IsDeleted = 0;
CREATE INDEX IX_Bugs_Product ON sup.Bugs(ProductId) WHERE IsDeleted = 0;

CREATE TABLE sup.BugTickets (
    BugId     BIGINT NOT NULL CONSTRAINT FK_BugTickets_Bug REFERENCES sup.Bugs(Id),
    TicketId  BIGINT NOT NULL CONSTRAINT FK_BugTickets_Ticket REFERENCES sup.Tickets(Id),
    LinkedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_BugTickets_LinkedAt DEFAULT SYSUTCDATETIME(),
    LinkedBy  BIGINT NULL CONSTRAINT FK_BugTickets_LinkedBy REFERENCES sec.Users(Id),
    CONSTRAINT PK_BugTickets PRIMARY KEY (BugId, TicketId)
);
CREATE INDEX IX_BugTickets_Ticket ON sup.BugTickets(TicketId);

CREATE TABLE sup.BugHistory (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_BugHistory PRIMARY KEY,
    BugId      BIGINT NOT NULL CONSTRAINT FK_BugHistory_Bug REFERENCES sup.Bugs(Id),
    Field      VARCHAR(50) NOT NULL,
    OldValue   NVARCHAR(500) NULL,
    NewValue   NVARCHAR(500) NULL,
    Note       NVARCHAR(2000) NULL,
    ChangedBy  BIGINT NULL,
    ChangedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_BugHistory_ChangedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_BugHistory_Bug ON sup.BugHistory(BugId, ChangedAt);
GO

ALTER TABLE sup.TicketConversions DROP CONSTRAINT CK_TicketConversions_Type;
ALTER TABLE sup.TicketConversions ADD CONSTRAINT CK_TicketConversions_Type CHECK (TargetType IN ('OPPORTUNITY','CHANGE_REQUEST','BUG'));
GO

ALTER TABLE sup.SlaPolicies ADD ProductId BIGINT NULL CONSTRAINT FK_SlaPolicies_Product REFERENCES crm.Products(Id);
GO

INSERT INTO sec.Permissions (Code, Module, Name)
SELECT v.Code, 'support', v.Name FROM (VALUES
    ('bugs.view', N'Xem bug phát triển'),
    ('bugs.manage', N'Quản lý bug phát triển (tạo, chuyển từ ticket, xử lý, liên kết ticket)')) v(Code, Name)
WHERE NOT EXISTS (SELECT 1 FROM sec.Permissions p WHERE p.Code = v.Code);

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','bugs.%'),('SUPPORT','bugs.%'),('SUPPORT_MANAGER','bugs.%'),('PROJECT_MANAGER','bugs.%'),('DEVELOPER','bugs.%'),('TESTER','bugs.%'),
('CONSULTANT','bugs.view'),('EXECUTIVE','bugs.view');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

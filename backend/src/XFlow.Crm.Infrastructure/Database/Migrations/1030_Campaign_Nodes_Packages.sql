-- =============================================================
-- 1030 Campaign builder nodes + product packages / editions
--   A. inbound replies (email / Zalo / SMS) recorded by the inbound integration or marked by staff;
--      "wait for reply" waits of workflow executions; per-recipient outcomes of the campaign nodes
--      (wait_for_reply, update_opportunity, convert_lead, branch_field) for the per-node statistics
--   B. product packages (editions such as HrOnline Basic / Standard / Enterprise): set of modules + user tier + list price
--      + optional maintenance %, immutable versions; quotation / contract lines referencing a package version, contract
--      module lines expanded from a package line (ParentItemId)
-- =============================================================

-- ------------------------------------------------------------------ A. replies
CREATE TABLE mkt.MessageReplies (
    Id                     BIGINT IDENTITY(1,1) CONSTRAINT PK_MessageReplies PRIMARY KEY,
    Channel                VARCHAR(10) NOT NULL CONSTRAINT CK_MessageReplies_Channel CHECK (Channel IN ('EMAIL','ZALO','SMS')),
    Sender                 NVARCHAR(256) NOT NULL,          -- normalised like MessageService (email lower-case / 84xxxxxxxxx)
    LeadId                 BIGINT NULL CONSTRAINT FK_MessageReplies_Lead REFERENCES crm.Leads(Id),
    ContactId              BIGINT NULL CONSTRAINT FK_MessageReplies_Contact REFERENCES crm.Contacts(Id),
    CustomerId             BIGINT NULL CONSTRAINT FK_MessageReplies_Customer REFERENCES crm.Customers(Id),
    InReplyToDeliveryLogId BIGINT NULL CONSTRAINT FK_MessageReplies_Delivery REFERENCES mkt.MessageDeliveryLogs(Id),
    CampaignId             BIGINT NULL CONSTRAINT FK_MessageReplies_Campaign REFERENCES mkt.Campaigns(Id),
    Subject                NVARCHAR(300) NULL,
    Snippet                NVARCHAR(1000) NULL,
    Source                 VARCHAR(20) NOT NULL CONSTRAINT CK_MessageReplies_Source CHECK (Source IN ('INTEGRATION','MANUAL')),
    SourceApplicationId    BIGINT NULL CONSTRAINT FK_MessageReplies_App REFERENCES intg.IntegrationApplications(Id),
    ExternalMessageId      NVARCHAR(200) NULL,
    ReceivedAt             DATETIME2(3) NOT NULL,
    RecordedBy             BIGINT NULL CONSTRAINT FK_MessageReplies_User REFERENCES sec.Users(Id),
    Note                   NVARCHAR(500) NULL,
    CreatedAt              DATETIME2(3) NOT NULL CONSTRAINT DF_MessageReplies_CreatedAt DEFAULT SYSUTCDATETIME()
);
-- the same provider message is recorded once per application (idempotent inbound calls)
CREATE UNIQUE INDEX UX_MessageReplies_External ON mkt.MessageReplies(SourceApplicationId, ExternalMessageId)
    WHERE ExternalMessageId IS NOT NULL AND SourceApplicationId IS NOT NULL;
CREATE INDEX IX_MessageReplies_Sender ON mkt.MessageReplies(Sender, Channel, ReceivedAt);
CREATE INDEX IX_MessageReplies_Lead ON mkt.MessageReplies(LeadId, ReceivedAt) WHERE LeadId IS NOT NULL;
CREATE INDEX IX_MessageReplies_Contact ON mkt.MessageReplies(ContactId, ReceivedAt) WHERE ContactId IS NOT NULL;
CREATE INDEX IX_MessageReplies_Customer ON mkt.MessageReplies(CustomerId, ReceivedAt) WHERE CustomerId IS NOT NULL;
GO

CREATE TABLE wf.ReplyWaits (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_ReplyWaits PRIMARY KEY,
    ExecutionId  BIGINT NOT NULL CONSTRAINT FK_ReplyWaits_Exec REFERENCES wf.WorkflowExecutions(Id) ON DELETE CASCADE,
    WorkflowId   BIGINT NOT NULL,
    NodeId       VARCHAR(50) NOT NULL,
    Channel      VARCHAR(10) NOT NULL CONSTRAINT CK_ReplyWaits_Channel CHECK (Channel IN ('ANY','EMAIL','ZALO','SMS')),
    LeadId       BIGINT NULL,
    ContactId    BIGINT NULL,
    CustomerId   BIGINT NULL,
    Email        NVARCHAR(256) NULL,   -- normalised addresses of the recipient (match replies from an unknown record too)
    Phone        NVARCHAR(32) NULL,
    SinceAt      DATETIME2(3) NOT NULL, -- replies received from this moment count (last message of the execution, else the wait start)
    StartedAt    DATETIME2(3) NOT NULL,
    DeadlineAt   DATETIME2(3) NOT NULL,
    Status       VARCHAR(12) NOT NULL CONSTRAINT DF_ReplyWaits_Status DEFAULT 'WAITING'
                 CONSTRAINT CK_ReplyWaits_Status CHECK (Status IN ('WAITING','REPLIED','TIMED_OUT','CANCELLED')),
    ReplyId      BIGINT NULL CONSTRAINT FK_ReplyWaits_Reply REFERENCES mkt.MessageReplies(Id),
    ResolvedAt   DATETIME2(3) NULL,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_ReplyWaits_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_ReplyWaits_Exec ON wf.ReplyWaits(ExecutionId, NodeId);
CREATE INDEX IX_ReplyWaits_Workflow ON wf.ReplyWaits(WorkflowId, NodeId, Status);
CREATE INDEX IX_ReplyWaits_Waiting ON wf.ReplyWaits(Status) INCLUDE (LeadId, ContactId, CustomerId, Email, Phone, Channel, SinceAt) WHERE Status = 'WAITING';
GO

-- one row per recipient and visit of a campaign node (logged inside the step transaction)
CREATE TABLE wf.CampaignNodeOutcomes (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_CampaignNodeOutcomes PRIMARY KEY,
    ExecutionId    BIGINT NOT NULL CONSTRAINT FK_CampaignNodeOutcomes_Exec REFERENCES wf.WorkflowExecutions(Id) ON DELETE CASCADE,
    WorkflowId     BIGINT NOT NULL,
    NodeId         VARCHAR(50) NOT NULL,
    NodeType       VARCHAR(40) NOT NULL,
    RecipientType  VARCHAR(20) NULL,
    RecipientId    BIGINT NULL,
    RecipientName  NVARCHAR(300) NULL,
    Outcome        VARCHAR(30) NOT NULL,
    Detail         NVARCHAR(1000) NULL,
    ReplyWaitId    BIGINT NULL CONSTRAINT FK_CampaignNodeOutcomes_Wait REFERENCES wf.ReplyWaits(Id),
    IsTestRun      BIT NOT NULL CONSTRAINT DF_CampaignNodeOutcomes_Test DEFAULT 0,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_CampaignNodeOutcomes_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_CampaignNodeOutcomes_Node ON wf.CampaignNodeOutcomes(WorkflowId, NodeId, Outcome) INCLUDE (IsTestRun, CreatedAt);
CREATE INDEX IX_CampaignNodeOutcomes_Exec ON wf.CampaignNodeOutcomes(ExecutionId);
GO

-- ------------------------------------------------------------------ B. product packages
CREATE TABLE crm.ProductPackages (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_ProductPackages PRIMARY KEY,
    Code              VARCHAR(50) NOT NULL,
    ProductId         BIGINT NOT NULL CONSTRAINT FK_ProductPackages_Product REFERENCES crm.Products(Id),
    Name              NVARCHAR(200) NOT NULL,
    Edition           NVARCHAR(50) NOT NULL,
    Description       NVARCHAR(2000) NULL,
    CurrentVersionNo  INT NOT NULL CONSTRAINT DF_ProductPackages_Version DEFAULT 1,
    IsActive          BIT NOT NULL CONSTRAINT DF_ProductPackages_IsActive DEFAULT 1,
    IsDeleted         BIT NOT NULL CONSTRAINT DF_ProductPackages_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_ProductPackages_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION
);
CREATE UNIQUE INDEX UX_ProductPackages_Code ON crm.ProductPackages(Code) WHERE IsDeleted = 0;
CREATE INDEX IX_ProductPackages_Product ON crm.ProductPackages(ProductId) WHERE IsDeleted = 0;

CREATE TABLE crm.ProductPackageVersions (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_ProductPackageVersions PRIMARY KEY,
    PackageId           BIGINT NOT NULL CONSTRAINT FK_ProductPackageVersions_Package REFERENCES crm.ProductPackages(Id),
    VersionNo           INT NOT NULL,
    MinUsers            INT NULL CONSTRAINT CK_ProductPackageVersions_Min CHECK (MinUsers IS NULL OR MinUsers >= 1),
    MaxUsers            INT NULL,
    ListPrice           DECIMAL(18,2) NOT NULL CONSTRAINT CK_ProductPackageVersions_Price CHECK (ListPrice >= 0),
    Currency            CHAR(3) NOT NULL CONSTRAINT DF_ProductPackageVersions_Currency DEFAULT 'VND',
    MaintenancePercent  DECIMAL(5,2) NULL CONSTRAINT CK_ProductPackageVersions_Maint CHECK (MaintenancePercent IS NULL OR MaintenancePercent BETWEEN 0 AND 100),
    ChangeNote          NVARCHAR(500) NULL,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_ProductPackageVersions_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy           BIGINT NULL,
    CONSTRAINT UQ_ProductPackageVersions UNIQUE (PackageId, VersionNo),
    CONSTRAINT CK_ProductPackageVersions_Tier CHECK (MaxUsers IS NULL OR (MaxUsers >= 1 AND (MinUsers IS NULL OR MaxUsers >= MinUsers)))
);

CREATE TABLE crm.ProductPackageVersionModules (
    VersionId  BIGINT NOT NULL CONSTRAINT FK_ProductPackageVersionModules_Version REFERENCES crm.ProductPackageVersions(Id),
    ModuleId   BIGINT NOT NULL CONSTRAINT FK_ProductPackageVersionModules_Module REFERENCES crm.ProductModules(Id),
    CONSTRAINT PK_ProductPackageVersionModules PRIMARY KEY (VersionId, ModuleId)
);
GO

-- a package version is what quotations and contracts were priced with: it never changes once saved
IF OBJECT_ID(N'crm.TR_ProductPackageVersions_Immutable', N'TR') IS NOT NULL DROP TRIGGER crm.TR_ProductPackageVersions_Immutable;  -- no CREATE OR ALTER on SQL Server 2014
GO
CREATE TRIGGER crm.TR_ProductPackageVersions_Immutable ON crm.ProductPackageVersions AFTER UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) THROW 51080, 'Product package versions are immutable.', 1;
END
GO
IF OBJECT_ID(N'crm.TR_ProductPackageVersionModules_Immutable', N'TR') IS NOT NULL DROP TRIGGER crm.TR_ProductPackageVersionModules_Immutable;
GO
CREATE TRIGGER crm.TR_ProductPackageVersionModules_Immutable ON crm.ProductPackageVersionModules AFTER UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted) THROW 51081, 'Product package versions are immutable.', 1;
END
GO

IF COL_LENGTH('sales.QuotationItems', 'PackageVersionId') IS NULL
    ALTER TABLE sales.QuotationItems ADD PackageVersionId BIGINT NULL
        CONSTRAINT FK_QuotationItems_PackageVersion REFERENCES crm.ProductPackageVersions(Id);
GO
IF COL_LENGTH('sales.ContractItems', 'PackageVersionId') IS NULL
    ALTER TABLE sales.ContractItems ADD
        PackageVersionId BIGINT NULL CONSTRAINT FK_ContractItems_PackageVersion REFERENCES crm.ProductPackageVersions(Id),
        ParentItemId     BIGINT NULL CONSTRAINT FK_ContractItems_Parent REFERENCES sales.ContractItems(Id);
GO
CREATE INDEX IX_QuotationItems_PackageVersion ON sales.QuotationItems(PackageVersionId) WHERE PackageVersionId IS NOT NULL;
CREATE INDEX IX_ContractItems_PackageVersion ON sales.ContractItems(PackageVersionId) WHERE PackageVersionId IS NOT NULL;
GO

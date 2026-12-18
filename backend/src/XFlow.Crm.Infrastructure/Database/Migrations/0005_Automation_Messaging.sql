-- =============================================================
-- 0005 Automation engine (outbox events, workflows, executions)
--      and messaging (templates, delivery log, unsubscribe)
-- =============================================================
CREATE TABLE wf.DomainEvents (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_DomainEvents PRIMARY KEY,
    EventType       VARCHAR(100) NOT NULL,
    EntityType      VARCHAR(30) NOT NULL,
    EntityId        BIGINT NOT NULL,
    PayloadJson     NVARCHAR(MAX) NULL,
    ActorUserId     BIGINT NULL,
    OriginApplicationId BIGINT NULL,     -- integration app that caused the event (sync loop guard)
    CorrelationId   VARCHAR(64) NULL,
    CausationDepth  INT NOT NULL CONSTRAINT DF_DomainEvents_Depth DEFAULT 0,  -- events raised by automation get depth+1
    Status          VARCHAR(20) NOT NULL CONSTRAINT DF_DomainEvents_Status DEFAULT 'PENDING'
                    CONSTRAINT CK_DomainEvents_Status CHECK (Status IN ('PENDING','PROCESSING','PROCESSED','FAILED')),
    Attempts        INT NOT NULL CONSTRAINT DF_DomainEvents_Attempts DEFAULT 0,
    LockedUntil     DATETIME2(3) NULL,
    LastError       NVARCHAR(2000) NULL,
    OccurredAt      DATETIME2(3) NOT NULL CONSTRAINT DF_DomainEvents_OccurredAt DEFAULT SYSUTCDATETIME(),
    ProcessedAt     DATETIME2(3) NULL
);
CREATE INDEX IX_DomainEvents_Pending ON wf.DomainEvents(Status, Id) WHERE Status IN ('PENDING','PROCESSING');
CREATE INDEX IX_DomainEvents_Entity ON wf.DomainEvents(EntityType, EntityId);

CREATE TABLE wf.Workflows (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_Workflows PRIMARY KEY,
    Code           VARCHAR(80) NOT NULL,
    Name           NVARCHAR(200) NOT NULL,
    Description    NVARCHAR(2000) NULL,
    TriggerEvent   VARCHAR(100) NOT NULL,
    DefinitionJson NVARCHAR(MAX) NOT NULL,
    VersionNo      INT NOT NULL CONSTRAINT DF_Workflows_Version DEFAULT 1,
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_Workflows_Status DEFAULT 'DRAFT'
                   CONSTRAINT CK_Workflows_Status CHECK (Status IN ('DRAFT','ACTIVE','PAUSED','ARCHIVED')),
    IsSystem       BIT NOT NULL CONSTRAINT DF_Workflows_IsSystem DEFAULT 0,
    MaxRunsPerEntityPerDay INT NOT NULL CONSTRAINT DF_Workflows_MaxRuns DEFAULT 5,
    ApprovedBy     BIGINT NULL,
    ApprovedAt     DATETIME2(3) NULL,
    IsDeleted      BIT NOT NULL CONSTRAINT DF_Workflows_IsDeleted DEFAULT 0,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_Workflows_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL,
    UpdatedAt      DATETIME2(3) NULL,
    UpdatedBy      BIGINT NULL,
    RowVersion     ROWVERSION
);
CREATE UNIQUE INDEX UX_Workflows_Code ON wf.Workflows(Code) WHERE IsDeleted = 0;
CREATE INDEX IX_Workflows_Trigger ON wf.Workflows(TriggerEvent, Status) WHERE IsDeleted = 0;

CREATE TABLE wf.WorkflowVersions (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_WorkflowVersions PRIMARY KEY,
    WorkflowId     BIGINT NOT NULL CONSTRAINT FK_WorkflowVersions_Workflow REFERENCES wf.Workflows(Id),
    VersionNo      INT NOT NULL,
    TriggerEvent   VARCHAR(100) NOT NULL,
    DefinitionJson NVARCHAR(MAX) NOT NULL,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_WorkflowVersions_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL,
    CONSTRAINT UQ_WorkflowVersions UNIQUE (WorkflowId, VersionNo)
);

CREATE TABLE wf.WorkflowExecutions (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_WorkflowExecutions PRIMARY KEY,
    WorkflowId     BIGINT NOT NULL CONSTRAINT FK_WfExecutions_Workflow REFERENCES wf.Workflows(Id),
    VersionNo      INT NOT NULL,
    DomainEventId  BIGINT NULL CONSTRAINT FK_WfExecutions_Event REFERENCES wf.DomainEvents(Id),
    EntityType     VARCHAR(30) NOT NULL,
    EntityId       BIGINT NOT NULL,
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_WfExecutions_Status DEFAULT 'RUNNING'
                   CONSTRAINT CK_WfExecutions_Status CHECK (Status IN ('RUNNING','WAITING','COMPLETED','FAILED','CANCELLED')),
    CurrentNodeId  VARCHAR(50) NULL,
    ResumeAt       DATETIME2(3) NULL,
    LockedUntil    DATETIME2(3) NULL,
    StepCount      INT NOT NULL CONSTRAINT DF_WfExecutions_Steps DEFAULT 0,
    IsTestRun      BIT NOT NULL CONSTRAINT DF_WfExecutions_Test DEFAULT 0,
    ContextJson    NVARCHAR(MAX) NULL,
    Error          NVARCHAR(2000) NULL,
    StartedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_WfExecutions_StartedAt DEFAULT SYSUTCDATETIME(),
    FinishedAt     DATETIME2(3) NULL
);
-- one execution per workflow per event: prevents double runs when an event is re-processed
CREATE UNIQUE INDEX UX_WfExecutions_Event ON wf.WorkflowExecutions(WorkflowId, DomainEventId) WHERE DomainEventId IS NOT NULL;
CREATE INDEX IX_WfExecutions_Waiting ON wf.WorkflowExecutions(Status, ResumeAt) WHERE Status IN ('WAITING','RUNNING');
CREATE INDEX IX_WfExecutions_Entity ON wf.WorkflowExecutions(WorkflowId, EntityType, EntityId, StartedAt);

CREATE TABLE wf.WorkflowExecutionLogs (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_WfExecutionLogs PRIMARY KEY,
    ExecutionId BIGINT NOT NULL CONSTRAINT FK_WfExecutionLogs_Exec REFERENCES wf.WorkflowExecutions(Id) ON DELETE CASCADE,
    NodeId      VARCHAR(50) NOT NULL,
    NodeType    VARCHAR(40) NOT NULL,
    Status      VARCHAR(20) NOT NULL,
    Message     NVARCHAR(2000) NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_WfExecutionLogs_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_WfExecutionLogs_Exec ON wf.WorkflowExecutionLogs(ExecutionId, Id);

CREATE TABLE mkt.MessageTemplates (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_MessageTemplates PRIMARY KEY,
    Code        VARCHAR(80) NOT NULL,
    Channel     VARCHAR(10) NOT NULL CONSTRAINT CK_MessageTemplates_Channel CHECK (Channel IN ('EMAIL','ZALO','SMS')),
    Purpose     VARCHAR(20) NOT NULL CONSTRAINT DF_MessageTemplates_Purpose DEFAULT 'TRANSACTIONAL'
                CONSTRAINT CK_MessageTemplates_Purpose CHECK (Purpose IN ('TRANSACTIONAL','MARKETING')),
    Language    VARCHAR(5) NOT NULL CONSTRAINT DF_MessageTemplates_Lang DEFAULT 'vi',
    Name        NVARCHAR(200) NOT NULL,
    Subject     NVARCHAR(300) NULL,
    Body        NVARCHAR(MAX) NOT NULL,
    ProviderTemplateId NVARCHAR(100) NULL,   -- Zalo ZNS template id / SMS brandname template
    ProductLine VARCHAR(30) NULL,
    IsActive    BIT NOT NULL CONSTRAINT DF_MessageTemplates_IsActive DEFAULT 1,
    IsDeleted   BIT NOT NULL CONSTRAINT DF_MessageTemplates_IsDeleted DEFAULT 0,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_MessageTemplates_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    UpdatedAt   DATETIME2(3) NULL,
    UpdatedBy   BIGINT NULL
);
CREATE UNIQUE INDEX UX_MessageTemplates ON mkt.MessageTemplates(Code, Channel, Language) WHERE IsDeleted = 0;

CREATE TABLE mkt.MessageDeliveryLogs (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_MessageDeliveryLogs PRIMARY KEY,
    Channel           VARCHAR(10) NOT NULL,
    Purpose           VARCHAR(20) NOT NULL,
    Provider          VARCHAR(50) NULL,
    Recipient         NVARCHAR(256) NOT NULL,
    TemplateCode      VARCHAR(80) NULL,
    Subject           NVARCHAR(300) NULL,
    Body              NVARCHAR(MAX) NULL,
    EntityType        VARCHAR(30) NULL,
    EntityId          BIGINT NULL,
    WorkflowExecutionId BIGINT NULL,
    DedupeKey         VARCHAR(200) NULL,
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_MessageDeliveryLogs_Status DEFAULT 'QUEUED'
                      CONSTRAINT CK_MessageDeliveryLogs_Status CHECK (Status IN ('QUEUED','SENT','DELIVERED','OPENED','CLICKED','BOUNCED','FAILED','BLOCKED')),
    BlockReason       VARCHAR(50) NULL,     -- NO_CONSENT, UNSUBSCRIBED, FREQUENCY_CAP, NO_PROVIDER
    ProviderMessageId NVARCHAR(200) NULL,
    Error             NVARCHAR(2000) NULL,
    Cost              DECIMAL(18,2) NULL,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_MessageDeliveryLogs_CreatedAt DEFAULT SYSUTCDATETIME(),
    SentAt            DATETIME2(3) NULL
);
CREATE UNIQUE INDEX UX_MessageDeliveryLogs_Dedupe ON mkt.MessageDeliveryLogs(DedupeKey) WHERE DedupeKey IS NOT NULL;
CREATE INDEX IX_MessageDeliveryLogs_Recipient ON mkt.MessageDeliveryLogs(Recipient, Channel, CreatedAt DESC);
CREATE INDEX IX_MessageDeliveryLogs_Entity ON mkt.MessageDeliveryLogs(EntityType, EntityId);

CREATE TABLE mkt.UnsubscribeRecords (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_UnsubscribeRecords PRIMARY KEY,
    Channel    VARCHAR(10) NOT NULL,
    Recipient  NVARCHAR(256) NOT NULL,
    Reason     NVARCHAR(500) NULL,
    Source     VARCHAR(50) NULL,
    CreatedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_UnsubscribeRecords_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_UnsubscribeRecords UNIQUE (Channel, Recipient)
);
GO

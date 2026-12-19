-- =============================================================
-- 0970 Automation engine extensions
--   * trigger settings per workflow (customer.inactive: inactiveDays; schedule.fired: frequency / time / day, Vietnam time)
--   * immutable, publishable workflow versions (snapshot of name, trigger, trigger settings, run limit; publish + rollback metadata)
--   * manual re-run of failed executions (new execution linked to the original)
--   * results of record-creating actions (idempotency + links in the execution log)
--   * reminders created by workflows (notification delivered at a relative time)
-- =============================================================
IF COL_LENGTH('wf.Workflows', 'TriggerConfigJson') IS NULL
    ALTER TABLE wf.Workflows ADD TriggerConfigJson NVARCHAR(2000) NULL;
GO

IF COL_LENGTH('wf.WorkflowVersions', 'TriggerConfigJson') IS NULL
    ALTER TABLE wf.WorkflowVersions ADD
        TriggerConfigJson       NVARCHAR(2000) NULL,
        Name                    NVARCHAR(200) NULL,
        MaxRunsPerEntityPerDay  INT NULL,
        PublishedAt             DATETIME2(3) NULL,
        PublishedBy             BIGINT NULL,
        RolledBackFromVersionNo INT NULL;
GO

-- the version that is live today counts as published
UPDATE v SET PublishedAt = COALESCE(w.ApprovedAt, w.UpdatedAt, w.CreatedAt), PublishedBy = w.ApprovedBy
FROM wf.WorkflowVersions v JOIN wf.Workflows w ON w.Id = v.WorkflowId AND w.VersionNo = v.VersionNo
WHERE w.Status = 'ACTIVE' AND v.PublishedAt IS NULL;
UPDATE v SET Name = w.Name, MaxRunsPerEntityPerDay = w.MaxRunsPerEntityPerDay
FROM wf.WorkflowVersions v JOIN wf.Workflows w ON w.Id = v.WorkflowId
WHERE v.Name IS NULL;
GO

-- A saved version never changes: only the publish metadata (PublishedAt / PublishedBy) may be filled in later.
IF OBJECT_ID(N'wf.TR_WorkflowVersions_Immutable', N'TR') IS NOT NULL DROP TRIGGER wf.TR_WorkflowVersions_Immutable;  -- no CREATE OR ALTER on SQL Server 2014
GO
CREATE TRIGGER wf.TR_WorkflowVersions_Immutable ON wf.WorkflowVersions AFTER UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM deleted) RETURN;
    IF NOT EXISTS (SELECT 1 FROM inserted)
        THROW 51070, 'Workflow versions are immutable and cannot be deleted.', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN deleted d ON d.Id = i.Id
               WHERE i.WorkflowId <> d.WorkflowId OR i.VersionNo <> d.VersionNo OR i.TriggerEvent <> d.TriggerEvent
                  OR i.DefinitionJson <> d.DefinitionJson OR ISNULL(i.TriggerConfigJson, N'') <> ISNULL(d.TriggerConfigJson, N'')
                  OR ISNULL(i.Name, N'') <> ISNULL(d.Name, N'') OR ISNULL(i.MaxRunsPerEntityPerDay, -1) <> ISNULL(d.MaxRunsPerEntityPerDay, -1)
                  OR ISNULL(i.RolledBackFromVersionNo, -1) <> ISNULL(d.RolledBackFromVersionNo, -1)
                  OR i.CreatedAt <> d.CreatedAt OR ISNULL(i.CreatedBy, -1) <> ISNULL(d.CreatedBy, -1)
                  OR (d.PublishedAt IS NOT NULL AND (i.PublishedAt IS NULL OR i.PublishedAt <> d.PublishedAt)))
        THROW 51071, 'Workflow versions are immutable.', 1;
END
GO

IF COL_LENGTH('wf.WorkflowExecutions', 'RerunOfExecutionId') IS NULL
    ALTER TABLE wf.WorkflowExecutions ADD
        RerunOfExecutionId BIGINT NULL CONSTRAINT FK_WfExecutions_RerunOf REFERENCES wf.WorkflowExecutions(Id),
        RerunBy            BIGINT NULL;
GO

-- one execution per workflow and event, except manual re-runs (linked to the original execution of that event)
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_WfExecutions_Event' AND object_id = OBJECT_ID('wf.WorkflowExecutions'))
    DROP INDEX UX_WfExecutions_Event ON wf.WorkflowExecutions;
GO
CREATE UNIQUE INDEX UX_WfExecutions_Event ON wf.WorkflowExecutions(WorkflowId, DomainEventId)
    WHERE DomainEventId IS NOT NULL AND RerunOfExecutionId IS NULL;
CREATE INDEX IX_WfExecutions_RerunOf ON wf.WorkflowExecutions(RerunOfExecutionId) WHERE RerunOfExecutionId IS NOT NULL;
CREATE INDEX IX_WfExecutions_StartedAt ON wf.WorkflowExecutions(StartedAt DESC) INCLUDE (WorkflowId, Status, IsTestRun);
GO

CREATE TABLE wf.WorkflowActionResults (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_WfActionResults PRIMARY KEY,
    ExecutionId  BIGINT NOT NULL CONSTRAINT FK_WfActionResults_Exec REFERENCES wf.WorkflowExecutions(Id) ON DELETE CASCADE,
    NodeId       VARCHAR(50) NOT NULL,
    NodeType     VARCHAR(40) NOT NULL,
    ResultType   VARCHAR(30) NOT NULL,   -- QUOTATION, CONTRACT, TICKET, PROJECT_TASK, AI_CONVERSATION, AI_ACTION, REMINDER
    ResultId     BIGINT NOT NULL,
    Summary      NVARCHAR(500) NULL,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_WfActionResults_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_WfActionResults_Exec ON wf.WorkflowActionResults(ExecutionId, NodeId);
GO

CREATE TABLE wf.WorkflowReminders (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_WfReminders PRIMARY KEY,
    ExecutionId    BIGINT NOT NULL CONSTRAINT FK_WfReminders_Exec REFERENCES wf.WorkflowExecutions(Id) ON DELETE CASCADE,
    WorkflowId     BIGINT NOT NULL,
    NodeId         VARCHAR(50) NOT NULL,
    UserId         BIGINT NOT NULL CONSTRAINT FK_WfReminders_User REFERENCES sec.Users(Id),
    Title          NVARCHAR(300) NOT NULL,
    Body           NVARCHAR(2000) NULL,
    Link           NVARCHAR(500) NULL,
    EntityType     VARCHAR(30) NULL,
    EntityId       BIGINT NULL,
    DueAt          DATETIME2(3) NOT NULL,
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_WfReminders_Status DEFAULT 'PENDING'
                   CONSTRAINT CK_WfReminders_Status CHECK (Status IN ('PENDING','SENT','CANCELLED','FAILED')),
    NotificationId BIGINT NULL,
    SentAt         DATETIME2(3) NULL,
    Error          NVARCHAR(500) NULL,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_WfReminders_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_WfReminders UNIQUE (ExecutionId, NodeId, UserId)
);
CREATE INDEX IX_WfReminders_Due ON wf.WorkflowReminders(Status, DueAt) WHERE Status = 'PENDING';
GO

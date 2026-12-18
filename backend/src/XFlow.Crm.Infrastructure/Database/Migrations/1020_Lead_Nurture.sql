-- =============================================================
-- 1020 Lead intake enrichment & nurture sequences
--  * crm.Leads: CompanyDomain (derived from website / corporate e-mail), AssignmentRuleId, MergedIntoLeadId / MergedAt
--  * crm.LeadEnrichmentLogs: what the intake pipeline normalised, derived, matched and how the owner was chosen
--  * crm.LeadAssignmentRules (+ members): configurable auto-assignment (product line / province / source, round robin or least loaded)
--  * mkt.NurtureSequences / NurtureSteps / NurtureEnrollments / NurtureStepRuns / NurtureEvents / NurtureLinks: drip sequences
--  * permissions leads.merge, leads.rules.manage, nurture.view, nurture.manage, nurture.enroll
-- =============================================================

ALTER TABLE crm.Leads ADD
    CompanyDomain     VARCHAR(255) NULL,
    AssignmentRuleId  BIGINT NULL,
    MergedIntoLeadId  BIGINT NULL CONSTRAINT FK_Leads_MergedInto REFERENCES crm.Leads(Id),
    MergedAt          DATETIME2(3) NULL;
GO

CREATE INDEX IX_Leads_CompanyDomain ON crm.Leads(CompanyDomain) WHERE CompanyDomain IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Leads_CompanyName ON crm.Leads(NormalizedCompanyName) WHERE NormalizedCompanyName IS NOT NULL AND IsDeleted = 0;
GO

CREATE TABLE crm.LeadEnrichmentLogs (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_LeadEnrichmentLogs PRIMARY KEY,
    LeadId      BIGINT NOT NULL CONSTRAINT FK_LeadEnrichmentLogs_Lead REFERENCES crm.Leads(Id),
    Step        VARCHAR(40) NOT NULL,
    Field       VARCHAR(60) NULL,
    OldValue    NVARCHAR(500) NULL,
    NewValue    NVARCHAR(500) NULL,
    Detail      NVARCHAR(1000) NULL,
    RefEntityType VARCHAR(20) NULL,      -- LEAD / CUSTOMER / CONTACT / USER / RULE
    RefEntityId BIGINT NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_LeadEnrichmentLogs_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL
);
CREATE INDEX IX_LeadEnrichmentLogs_Lead ON crm.LeadEnrichmentLogs(LeadId, Id);
GO

CREATE TABLE crm.LeadAssignmentRules (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_LeadAssignmentRules PRIMARY KEY,
    Name               NVARCHAR(200) NOT NULL,
    Priority           INT NOT NULL CONSTRAINT DF_LeadAssignmentRules_Priority DEFAULT 100,
    IsActive           BIT NOT NULL CONSTRAINT DF_LeadAssignmentRules_Active DEFAULT 1,
    ProductLines       VARCHAR(200) NULL,       -- CSV; NULL = any
    Provinces          NVARCHAR(1000) NULL,     -- CSV; NULL = any (compared without diacritics / "Tỉnh" / "TP.")
    SourceChannels     VARCHAR(200) NULL,       -- CSV; NULL = any
    SourceWebsites     VARCHAR(1000) NULL,      -- CSV of domains; NULL = any
    Method             VARCHAR(20) NOT NULL CONSTRAINT DF_LeadAssignmentRules_Method DEFAULT 'ROUND_ROBIN'
                       CONSTRAINT CK_LeadAssignmentRules_Method CHECK (Method IN ('ROUND_ROBIN','LEAST_LOADED')),
    LastAssignedUserId BIGINT NULL CONSTRAINT FK_LeadAssignmentRules_Last REFERENCES sec.Users(Id),
    AssignedCount      INT NOT NULL CONSTRAINT DF_LeadAssignmentRules_Count DEFAULT 0,
    LastAssignedAt     DATETIME2(3) NULL,
    IsDeleted          BIT NOT NULL CONSTRAINT DF_LeadAssignmentRules_IsDeleted DEFAULT 0,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_LeadAssignmentRules_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION
);
CREATE INDEX IX_LeadAssignmentRules_Active ON crm.LeadAssignmentRules(Priority, Id) WHERE IsDeleted = 0 AND IsActive = 1;

CREATE TABLE crm.LeadAssignmentRuleMembers (
    RuleId  BIGINT NOT NULL CONSTRAINT FK_LeadAssignmentRuleMembers_Rule REFERENCES crm.LeadAssignmentRules(Id),
    UserId  BIGINT NOT NULL CONSTRAINT FK_LeadAssignmentRuleMembers_User REFERENCES sec.Users(Id),
    CONSTRAINT PK_LeadAssignmentRuleMembers PRIMARY KEY (RuleId, UserId)
);
GO

ALTER TABLE crm.Leads ADD CONSTRAINT FK_Leads_AssignmentRule FOREIGN KEY (AssignmentRuleId) REFERENCES crm.LeadAssignmentRules(Id);
GO

-- ------------------------------------------------------------------ nurture sequences
CREATE TABLE mkt.NurtureSequences (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_NurtureSequences PRIMARY KEY,
    Name                NVARCHAR(200) NOT NULL,
    Description         NVARCHAR(1000) NULL,
    Language            VARCHAR(5) NOT NULL CONSTRAINT DF_NurtureSequences_Language DEFAULT 'vi',
    Status              VARCHAR(20) NOT NULL CONSTRAINT DF_NurtureSequences_Status DEFAULT 'DRAFT'
                        CONSTRAINT CK_NurtureSequences_Status CHECK (Status IN ('DRAFT','ACTIVE','PAUSED','ARCHIVED')),
    -- automatic enrollment (evaluated by the nurture worker for leads created / changed after ActivatedAt)
    AutoEnroll          BIT NOT NULL CONSTRAINT DF_NurtureSequences_AutoEnroll DEFAULT 0,
    AutoStatuses        VARCHAR(200) NULL,      -- CSV of lead statuses; NULL = any open status
    AutoMinScore        INT NULL CONSTRAINT CK_NurtureSequences_MinScore CHECK (AutoMinScore IS NULL OR AutoMinScore BETWEEN 0 AND 100),
    AutoMaxScore        INT NULL CONSTRAINT CK_NurtureSequences_MaxScore CHECK (AutoMaxScore IS NULL OR AutoMaxScore BETWEEN 0 AND 100),
    AutoGrades          VARCHAR(50) NULL,       -- CSV HOT/WARM/COLD
    AutoProductLines    VARCHAR(200) NULL,      -- CSV
    -- exit conditions
    ExitOnReply         BIT NOT NULL CONSTRAINT DF_NurtureSequences_ExitReply DEFAULT 1,
    ExitOnConverted     BIT NOT NULL CONSTRAINT DF_NurtureSequences_ExitConverted DEFAULT 1,
    ExitOnUnsubscribe   BIT NOT NULL CONSTRAINT DF_NurtureSequences_ExitUnsub DEFAULT 1,
    ExitOnOpportunity   BIT NOT NULL CONSTRAINT DF_NurtureSequences_ExitOpp DEFAULT 1,
    ExitOnDisqualified  BIT NOT NULL CONSTRAINT DF_NurtureSequences_ExitDisq DEFAULT 1,
    -- business-hours window (Vietnam time)
    SendWindowStartHour TINYINT NOT NULL CONSTRAINT DF_NurtureSequences_Start DEFAULT 8,
    SendWindowEndHour   TINYINT NOT NULL CONSTRAINT DF_NurtureSequences_End DEFAULT 17,
    SendDays            CHAR(7) NOT NULL CONSTRAINT DF_NurtureSequences_Days DEFAULT '1111100',   -- Monday first
    SkipHolidays        BIT NOT NULL CONSTRAINT DF_NurtureSequences_Holidays DEFAULT 1,
    CONSTRAINT CK_NurtureSequences_Window CHECK (SendWindowStartHour < SendWindowEndHour AND SendWindowEndHour <= 24),
    ActivatedAt         DATETIME2(3) NULL,
    OwnerUserId         BIGINT NULL CONSTRAINT FK_NurtureSequences_Owner REFERENCES sec.Users(Id),
    IsDeleted           BIT NOT NULL CONSTRAINT DF_NurtureSequences_IsDeleted DEFAULT 0,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_NurtureSequences_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy           BIGINT NULL,
    UpdatedAt           DATETIME2(3) NULL,
    UpdatedBy           BIGINT NULL,
    RowVersion          ROWVERSION
);
CREATE UNIQUE INDEX UX_NurtureSequences_Name ON mkt.NurtureSequences(Name) WHERE IsDeleted = 0;

CREATE TABLE mkt.NurtureSteps (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_NurtureSteps PRIMARY KEY,
    SequenceId  BIGINT NOT NULL CONSTRAINT FK_NurtureSteps_Sequence REFERENCES mkt.NurtureSequences(Id),
    SortOrder   INT NOT NULL,
    Name        NVARCHAR(200) NULL,
    Channel     VARCHAR(10) NOT NULL CONSTRAINT CK_NurtureSteps_Channel CHECK (Channel IN ('EMAIL','SMS','ZALO')),
    TemplateId  BIGINT NOT NULL CONSTRAINT FK_NurtureSteps_Template REFERENCES mkt.MessageTemplates(Id),
    DelayDays   INT NOT NULL CONSTRAINT DF_NurtureSteps_DelayDays DEFAULT 0 CONSTRAINT CK_NurtureSteps_DelayDays CHECK (DelayDays BETWEEN 0 AND 365),
    DelayHours  INT NOT NULL CONSTRAINT DF_NurtureSteps_DelayHours DEFAULT 0 CONSTRAINT CK_NurtureSteps_DelayHours CHECK (DelayHours BETWEEN 0 AND 23),
    IsDeleted   BIT NOT NULL CONSTRAINT DF_NurtureSteps_IsDeleted DEFAULT 0,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_NurtureSteps_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_NurtureSteps_Sequence ON mkt.NurtureSteps(SequenceId, SortOrder) WHERE IsDeleted = 0;

CREATE TABLE mkt.NurtureEnrollments (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_NurtureEnrollments PRIMARY KEY,
    SequenceId    BIGINT NOT NULL CONSTRAINT FK_NurtureEnrollments_Sequence REFERENCES mkt.NurtureSequences(Id),
    LeadId        BIGINT NOT NULL CONSTRAINT FK_NurtureEnrollments_Lead REFERENCES crm.Leads(Id),
    Status        VARCHAR(20) NOT NULL CONSTRAINT DF_NurtureEnrollments_Status DEFAULT 'ACTIVE'
                  CONSTRAINT CK_NurtureEnrollments_Status CHECK (Status IN ('ACTIVE','COMPLETED','EXITED')),
    Source        VARCHAR(20) NOT NULL CONSTRAINT CK_NurtureEnrollments_Source CHECK (Source IN ('MANUAL','SEGMENT','AUTO')),
    SegmentId     BIGINT NULL CONSTRAINT FK_NurtureEnrollments_Segment REFERENCES mkt.Segments(Id),
    NextStepId    BIGINT NULL CONSTRAINT FK_NurtureEnrollments_NextStep REFERENCES mkt.NurtureSteps(Id),
    NextDueAt     DATETIME2(3) NULL,
    Deferrals     INT NOT NULL CONSTRAINT DF_NurtureEnrollments_Deferrals DEFAULT 0,  -- of the current step (frequency cap / provider)
    SendAttemptNo INT NOT NULL CONSTRAINT DF_NurtureEnrollments_AttemptNo DEFAULT 0,  -- bumped when nothing left the system (new dedupe key)
    LockedUntil   DATETIME2(3) NULL,
    LastSentAt    DATETIME2(3) NULL,
    RepliedAt     DATETIME2(3) NULL,
    ExitReason    VARCHAR(30) NULL CONSTRAINT CK_NurtureEnrollments_Exit CHECK (ExitReason IS NULL OR ExitReason IN
                  ('REPLIED','CONVERTED','UNSUBSCRIBED','OPPORTUNITY_CREATED','DISQUALIFIED','MANUAL','MERGED','LEAD_DELETED','SEQUENCE_ARCHIVED')),
    ExitNote      NVARCHAR(500) NULL,
    ExitedAt      DATETIME2(3) NULL,
    CompletedAt   DATETIME2(3) NULL,
    EnrolledAt    DATETIME2(3) NOT NULL CONSTRAINT DF_NurtureEnrollments_EnrolledAt DEFAULT SYSUTCDATETIME(),
    EnrolledBy    BIGINT NULL
);
CREATE UNIQUE INDEX UX_NurtureEnrollments_Active ON mkt.NurtureEnrollments(SequenceId, LeadId) WHERE Status = 'ACTIVE';
CREATE INDEX IX_NurtureEnrollments_Due ON mkt.NurtureEnrollments(Status, NextDueAt) INCLUDE (LockedUntil) WHERE Status = 'ACTIVE';
CREATE INDEX IX_NurtureEnrollments_Lead ON mkt.NurtureEnrollments(LeadId, Status);

CREATE TABLE mkt.NurtureStepRuns (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_NurtureStepRuns PRIMARY KEY,
    EnrollmentId   BIGINT NOT NULL CONSTRAINT FK_NurtureStepRuns_Enrollment REFERENCES mkt.NurtureEnrollments(Id),
    StepId         BIGINT NOT NULL CONSTRAINT FK_NurtureStepRuns_Step REFERENCES mkt.NurtureSteps(Id),
    Channel        VARCHAR(10) NOT NULL,
    Recipient      NVARCHAR(256) NULL,
    Status         VARCHAR(10) NOT NULL CONSTRAINT CK_NurtureStepRuns_Status CHECK (Status IN ('PENDING','SENT','SKIPPED','FAILED')),
    SkipReason     VARCHAR(50) NULL,
    Error          NVARCHAR(2000) NULL,
    DeliveryLogId  BIGINT NULL,
    ScheduledAt    DATETIME2(3) NULL,
    ProcessedAt    DATETIME2(3) NULL,            -- set when the run reaches SENT / SKIPPED / FAILED
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_NurtureStepRuns_CreatedAt DEFAULT SYSUTCDATETIME(),
    FirstOpenedAt  DATETIME2(3) NULL,
    OpenCount      INT NOT NULL CONSTRAINT DF_NurtureStepRuns_Opens DEFAULT 0,
    FirstClickedAt DATETIME2(3) NULL,
    ClickCount     INT NOT NULL CONSTRAINT DF_NurtureStepRuns_Clicks DEFAULT 0,
    RepliedAt      DATETIME2(3) NULL,
    CONSTRAINT UQ_NurtureStepRuns UNIQUE (EnrollmentId, StepId)          -- one run per step and enrollment (idempotent worker)
);
CREATE INDEX IX_NurtureStepRuns_Step ON mkt.NurtureStepRuns(StepId, Status);

CREATE TABLE mkt.NurtureLinks (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_NurtureLinks PRIMARY KEY,
    StepRunId  BIGINT NOT NULL CONSTRAINT FK_NurtureLinks_Run REFERENCES mkt.NurtureStepRuns(Id),
    Url        NVARCHAR(2000) NOT NULL,      -- the only destination the click endpoint redirects to
    CreatedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_NurtureLinks_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_NurtureLinks_Run ON mkt.NurtureLinks(StepRunId);

CREATE TABLE mkt.NurtureEvents (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_NurtureEvents PRIMARY KEY,
    EnrollmentId BIGINT NOT NULL CONSTRAINT FK_NurtureEvents_Enrollment REFERENCES mkt.NurtureEnrollments(Id),
    StepId       BIGINT NULL,
    EventType    VARCHAR(20) NOT NULL CONSTRAINT CK_NurtureEvents_Type CHECK (EventType IN
                 ('ENROLLED','STEP_SENT','STEP_SKIPPED','STEP_FAILED','STEP_DEFERRED','OPENED','CLICKED','REPLIED','EXITED','COMPLETED')),
    Detail       NVARCHAR(1000) NULL,
    UserId       BIGINT NULL,
    OccurredAt   DATETIME2(3) NOT NULL CONSTRAINT DF_NurtureEvents_OccurredAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_NurtureEvents_Enrollment ON mkt.NurtureEvents(EnrollmentId, Id);
GO

-- ------------------------------------------------------------------ permissions
INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('leads.merge','crm',N'Gộp lead trùng'),
('leads.rules.manage','crm',N'Cấu hình quy tắc phân bổ lead'),
('nurture.view','marketing',N'Xem chuỗi chăm sóc lead'),
('nurture.manage','marketing',N'Quản lý chuỗi chăm sóc lead'),
('nurture.enroll','marketing',N'Đưa lead vào / rút lead khỏi chuỗi chăm sóc');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','leads.merge'),('ADMIN','leads.rules.manage'),('ADMIN','nurture.%'),
('EXECUTIVE','nurture.view'),
('SALES_MANAGER','leads.merge'),('SALES_MANAGER','leads.rules.manage'),('SALES_MANAGER','nurture.view'),('SALES_MANAGER','nurture.enroll'),
('SALES_STAFF','nurture.view'),('SALES_STAFF','nurture.enroll'),
('MARKETING_MANAGER','leads.merge'),('MARKETING_MANAGER','nurture.%'),
('MARKETING_STAFF','nurture.%');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

-- =============================================================
-- 0600 Marketing campaigns & segments
--      rule-based segments, entity tags, campaigns (A/B subjects, tracked links),
--      per-recipient audience snapshot / send state, open & click events, permissions
-- =============================================================

-- last activity of contacts (bumped by campaign opens/clicks; used by segment rules)
IF COL_LENGTH('crm.Contacts', 'LastActivityAt') IS NULL
    ALTER TABLE crm.Contacts ADD LastActivityAt DATETIME2(3) NULL;
GO

CREATE TABLE mkt.Segments (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_Segments PRIMARY KEY,
    Name            NVARCHAR(200) NOT NULL,
    Description     NVARCHAR(1000) NULL,
    EntityType      VARCHAR(20) NOT NULL CONSTRAINT CK_Segments_Entity CHECK (EntityType IN ('LEAD','CONTACT','CUSTOMER')),
    DefinitionJson  NVARCHAR(MAX) NOT NULL,          -- { entityType, match: ALL|ANY, rules: [{field, op, value}] }
    LastCount       INT NULL,
    LastCountedAt   DATETIME2(3) NULL,
    OwnerUserId     BIGINT NULL CONSTRAINT FK_Segments_Owner REFERENCES sec.Users(Id),
    IsDeleted       BIT NOT NULL CONSTRAINT DF_Segments_IsDeleted DEFAULT 0,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_Segments_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy       BIGINT NULL,
    UpdatedAt       DATETIME2(3) NULL,
    UpdatedBy       BIGINT NULL,
    RowVersion      ROWVERSION
);
CREATE UNIQUE INDEX UX_Segments_Name ON mkt.Segments(Name) WHERE IsDeleted = 0;

CREATE TABLE mkt.EntityTags (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_EntityTags PRIMARY KEY,
    EntityType  VARCHAR(20) NOT NULL CONSTRAINT CK_EntityTags_Entity CHECK (EntityType IN ('LEAD','CONTACT','CUSTOMER')),
    EntityId    BIGINT NOT NULL,
    Tag         NVARCHAR(50) NOT NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_EntityTags_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    CONSTRAINT UQ_EntityTags UNIQUE (EntityType, EntityId, Tag)
);
CREATE INDEX IX_EntityTags_Tag ON mkt.EntityTags(Tag, EntityType) INCLUDE (EntityId);

CREATE TABLE mkt.Campaigns (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_Campaigns PRIMARY KEY,
    Code                VARCHAR(50) NOT NULL,                 -- also the utm_campaign value used for lead attribution
    Name                NVARCHAR(200) NOT NULL,
    Objective           NVARCHAR(1000) NULL,
    Channel             VARCHAR(10) NOT NULL CONSTRAINT CK_Campaigns_Channel CHECK (Channel IN ('EMAIL','ZALO','SMS')),
    TemplateId          BIGINT NOT NULL CONSTRAINT FK_Campaigns_Template REFERENCES mkt.MessageTemplates(Id),
    Language            VARCHAR(5) NOT NULL CONSTRAINT DF_Campaigns_Language DEFAULT 'vi',
    SegmentId           BIGINT NULL CONSTRAINT FK_Campaigns_Segment REFERENCES mkt.Segments(Id),
    ScheduledAt         DATETIME2(3) NULL,                    -- NULL with status SCHEDULED = send now
    ThrottlePerMinute   INT NOT NULL CONSTRAINT DF_Campaigns_Throttle DEFAULT 60
                        CONSTRAINT CK_Campaigns_Throttle CHECK (ThrottlePerMinute BETWEEN 1 AND 10000),
    Budget              DECIMAL(18,2) NULL CONSTRAINT CK_Campaigns_Budget CHECK (Budget IS NULL OR Budget >= 0),
    ActualCost          DECIMAL(18,2) NULL CONSTRAINT CK_Campaigns_Cost CHECK (ActualCost IS NULL OR ActualCost >= 0),
    Currency            CHAR(3) NOT NULL CONSTRAINT DF_Campaigns_Currency DEFAULT 'VND',
    OwnerUserId         BIGINT NULL CONSTRAINT FK_Campaigns_Owner REFERENCES sec.Users(Id),
    Status              VARCHAR(20) NOT NULL CONSTRAINT DF_Campaigns_Status DEFAULT 'DRAFT'
                        CONSTRAINT CK_Campaigns_Status CHECK (Status IN ('DRAFT','SCHEDULED','SENDING','PAUSED','COMPLETED','CANCELLED')),
    AudienceCount       INT NOT NULL CONSTRAINT DF_Campaigns_Audience DEFAULT 0,
    AudienceBuiltAt     DATETIME2(3) NULL,
    AudienceMatched     INT NULL,                             -- rows matched by the segment when the snapshot was taken
    AudienceDefinitionJson NVARCHAR(MAX) NULL,                -- the segment rules the snapshot was built from
    ExclusionsJson      NVARCHAR(1000) NULL,                  -- {"NO_CONSENT":n,"UNSUBSCRIBED":n,"NO_ADDRESS":n,"DUPLICATE":n}
    ApprovalRequired    BIT NOT NULL CONSTRAINT DF_Campaigns_ApprovalRequired DEFAULT 0,
    ApprovedBy          BIGINT NULL CONSTRAINT FK_Campaigns_ApprovedBy REFERENCES sec.Users(Id),
    ApprovedAt          DATETIME2(3) NULL,
    ApprovalNote        NVARCHAR(1000) NULL,
    StartedAt           DATETIME2(3) NULL,
    CompletedAt         DATETIME2(3) NULL,
    PausedAt            DATETIME2(3) NULL,
    PauseReason         NVARCHAR(1000) NULL,
    CancelledAt         DATETIME2(3) NULL,
    CancelReason        NVARCHAR(1000) NULL,
    IsDeleted           BIT NOT NULL CONSTRAINT DF_Campaigns_IsDeleted DEFAULT 0,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_Campaigns_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy           BIGINT NULL,
    UpdatedAt           DATETIME2(3) NULL,
    UpdatedBy           BIGINT NULL,
    RowVersion          ROWVERSION
);
CREATE UNIQUE INDEX UX_Campaigns_Code ON mkt.Campaigns(Code);
CREATE INDEX IX_Campaigns_Status ON mkt.Campaigns(Status, ScheduledAt) WHERE IsDeleted = 0;
CREATE INDEX IX_Campaigns_Owner ON mkt.Campaigns(OwnerUserId) WHERE IsDeleted = 0;

CREATE TABLE mkt.CampaignVariants (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_CampaignVariants PRIMARY KEY,
    CampaignId    BIGINT NOT NULL CONSTRAINT FK_CampaignVariants_Campaign REFERENCES mkt.Campaigns(Id),
    VariantKey    VARCHAR(10) NOT NULL,
    Subject       NVARCHAR(300) NOT NULL,
    SplitPercent  INT NOT NULL CONSTRAINT CK_CampaignVariants_Split CHECK (SplitPercent BETWEEN 1 AND 99),
    CONSTRAINT UQ_CampaignVariants UNIQUE (CampaignId, VariantKey)
);

CREATE TABLE mkt.CampaignLinks (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_CampaignLinks PRIMARY KEY,
    CampaignId  BIGINT NOT NULL CONSTRAINT FK_CampaignLinks_Campaign REFERENCES mkt.Campaigns(Id),
    LinkKey     VARCHAR(50) NOT NULL,              -- template placeholder {{link.<key>}}
    Url         NVARCHAR(2000) NOT NULL,           -- destination entered by the marketer
    TargetUrl   NVARCHAR(2400) NOT NULL,           -- destination with UTM parameters (the only URL the click endpoint redirects to)
    AppendUtm   BIT NOT NULL CONSTRAINT DF_CampaignLinks_Utm DEFAULT 1,
    CONSTRAINT UQ_CampaignLinks UNIQUE (CampaignId, LinkKey)
);

CREATE TABLE mkt.CampaignRecipients (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_CampaignRecipients PRIMARY KEY,
    CampaignId      BIGINT NOT NULL CONSTRAINT FK_CampaignRecipients_Campaign REFERENCES mkt.Campaigns(Id),
    Recipient       NVARCHAR(256) NOT NULL,        -- normalised like MessageService (email lower-case / 84xxxxxxxxx)
    EntityType      VARCHAR(20) NOT NULL CONSTRAINT CK_CampaignRecipients_Entity CHECK (EntityType IN ('LEAD','CONTACT','CUSTOMER')),
    EntityId        BIGINT NOT NULL,
    LeadId          BIGINT NULL,
    ContactId       BIGINT NULL,
    CustomerId      BIGINT NULL,
    FullName        NVARCHAR(200) NULL,
    VariantKey      VARCHAR(10) NULL,
    Status          VARCHAR(10) NOT NULL CONSTRAINT DF_CampaignRecipients_Status DEFAULT 'QUEUED'
                    CONSTRAINT CK_CampaignRecipients_Status CHECK (Status IN ('QUEUED','SENT','SKIPPED','FAILED')),
    SkipReason      VARCHAR(50) NULL,
    Error           NVARCHAR(2000) NULL,
    DeliveryLogId   BIGINT NULL,
    SendAttemptNo   INT NOT NULL CONSTRAINT DF_CampaignRecipients_AttemptNo DEFAULT 0,  -- bumped only after a definitive non-delivery (NO_PROVIDER/DAILY_LIMIT)
    Attempts        INT NOT NULL CONSTRAINT DF_CampaignRecipients_Attempts DEFAULT 0,
    LockedUntil     DATETIME2(3) NULL,
    LastAttemptAt   DATETIME2(3) NULL,
    SentAt          DATETIME2(3) NULL,
    FirstOpenedAt   DATETIME2(3) NULL,
    OpenCount       INT NOT NULL CONSTRAINT DF_CampaignRecipients_Opens DEFAULT 0,
    FirstClickedAt  DATETIME2(3) NULL,
    ClickCount      INT NOT NULL CONSTRAINT DF_CampaignRecipients_Clicks DEFAULT 0,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_CampaignRecipients_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_CampaignRecipients UNIQUE (CampaignId, Recipient)
);
CREATE INDEX IX_CampaignRecipients_Status ON mkt.CampaignRecipients(CampaignId, Status, Id) INCLUDE (LockedUntil, LastAttemptAt);
CREATE INDEX IX_CampaignRecipients_Lead ON mkt.CampaignRecipients(LeadId) WHERE LeadId IS NOT NULL;
CREATE INDEX IX_CampaignRecipients_Contact ON mkt.CampaignRecipients(ContactId) WHERE ContactId IS NOT NULL;

CREATE TABLE mkt.CampaignEvents (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_CampaignEvents PRIMARY KEY,
    CampaignId   BIGINT NOT NULL CONSTRAINT FK_CampaignEvents_Campaign REFERENCES mkt.Campaigns(Id),
    RecipientId  BIGINT NOT NULL CONSTRAINT FK_CampaignEvents_Recipient REFERENCES mkt.CampaignRecipients(Id),
    EventType    VARCHAR(10) NOT NULL CONSTRAINT CK_CampaignEvents_Type CHECK (EventType IN ('OPEN','CLICK')),
    LinkId       BIGINT NULL CONSTRAINT FK_CampaignEvents_Link REFERENCES mkt.CampaignLinks(Id),
    IpAddress    VARCHAR(64) NULL,
    UserAgent    NVARCHAR(500) NULL,
    OccurredAt   DATETIME2(3) NOT NULL CONSTRAINT DF_CampaignEvents_OccurredAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_CampaignEvents_Campaign ON mkt.CampaignEvents(CampaignId, EventType, RecipientId);
CREATE INDEX IX_CampaignEvents_RecipientLink ON mkt.CampaignEvents(RecipientId, LinkId) WHERE LinkId IS NOT NULL;

-- UTM attribution (leads.UtmCampaign = campaign code)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Leads_UtmCampaign' AND object_id = OBJECT_ID('crm.Leads'))
    CREATE INDEX IX_Leads_UtmCampaign ON crm.Leads(UtmCampaign) INCLUDE (Status, ConvertedAt) WHERE UtmCampaign IS NOT NULL AND IsDeleted = 0;
GO

-- ------------------- permissions -------------------
INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('campaigns.view','marketing',N'Xem chiến dịch marketing'),('campaigns.manage','marketing',N'Quản lý chiến dịch marketing'),
('campaigns.approve','marketing',N'Duyệt chiến dịch marketing'),('segments.manage','marketing',N'Quản lý phân khúc khách hàng');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','campaigns.%'),('ADMIN','segments.manage'),
('MARKETING_MANAGER','campaigns.%'),('MARKETING_MANAGER','segments.manage'),
('MARKETING_STAFF','campaigns.view'),('MARKETING_STAFF','campaigns.manage'),('MARKETING_STAFF','segments.manage'),
('EXECUTIVE','campaigns.view');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

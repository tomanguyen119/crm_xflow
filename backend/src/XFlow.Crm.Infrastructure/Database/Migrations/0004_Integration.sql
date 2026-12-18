-- =============================================================
-- 0004 Integration Hub: website applications, keys, inbound requests,
--      inbound webhook events, outbound sync log (two-way sync)
-- =============================================================
CREATE TABLE intg.IntegrationApplications (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_IntegrationApplications PRIMARY KEY,
    Code               VARCHAR(50) NOT NULL CONSTRAINT UQ_IntegrationApplications_Code UNIQUE,
    Name               NVARCHAR(200) NOT NULL,
    Website            NVARCHAR(300) NULL,
    ProductLine        VARCHAR(30) NULL,     -- default product line for leads coming from this app
    ApiKeyPrefix       VARCHAR(16) NULL,     -- public, non-secret part of the key used for lookup
    ApiKeyHash         CHAR(64) NULL,        -- SHA-256 hex of the full key; plaintext never stored
    HmacSecretEnc      NVARCHAR(500) NULL,   -- AES-GCM encrypted with the server data key
    RequireSignature   BIT NOT NULL CONSTRAINT DF_IntgApps_RequireSig DEFAULT 1,
    IpAllowlist        NVARCHAR(1000) NULL,  -- comma separated IPs / CIDRs, NULL = any
    RateLimitPerMinute INT NOT NULL CONSTRAINT DF_IntgApps_RateLimit DEFAULT 60,
    CallbackUrl        NVARCHAR(500) NULL,   -- outbound sync endpoint on the website
    CallbackSecretEnc  NVARCHAR(500) NULL,
    SyncEnabled        BIT NOT NULL CONSTRAINT DF_IntgApps_Sync DEFAULT 0,
    SyncEventsCsv      NVARCHAR(1000) NULL,  -- which event types are synced back; NULL = default set
    DefaultOwnerUserId BIGINT NULL CONSTRAINT FK_IntgApps_Owner REFERENCES sec.Users(Id),
    IsActive           BIT NOT NULL CONSTRAINT DF_IntgApps_IsActive DEFAULT 1,
    KeyRotatedAt       DATETIME2(3) NULL,
    LastRequestAt      DATETIME2(3) NULL,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_IntgApps_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION
);
CREATE UNIQUE INDEX UX_IntgApps_KeyPrefix ON intg.IntegrationApplications(ApiKeyPrefix) WHERE ApiKeyPrefix IS NOT NULL;

ALTER TABLE crm.Leads ADD CONSTRAINT FK_Leads_SourceApplication FOREIGN KEY (SourceApplicationId) REFERENCES intg.IntegrationApplications(Id);

CREATE TABLE intg.IntegrationRequests (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_IntegrationRequests PRIMARY KEY,
    ApplicationId     BIGINT NOT NULL CONSTRAINT FK_IntgRequests_App REFERENCES intg.IntegrationApplications(Id),
    Endpoint          VARCHAR(100) NOT NULL,
    IdempotencyKey    VARCHAR(100) NOT NULL,
    RequestHash       CHAR(64) NOT NULL,
    PayloadJson       NVARCHAR(MAX) NOT NULL,
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_IntgRequests_Status DEFAULT 'ACCEPTED'
                      CONSTRAINT CK_IntgRequests_Status CHECK (Status IN ('ACCEPTED','PROCESSED','REJECTED','FAILED')),
    ResultEntityType  VARCHAR(30) NULL,
    ResultEntityId    BIGINT NULL,
    ResultJson        NVARCHAR(MAX) NULL,
    IsDuplicateLead   BIT NOT NULL CONSTRAINT DF_IntgRequests_Dup DEFAULT 0,
    ErrorMessage      NVARCHAR(2000) NULL,
    IpAddress         VARCHAR(64) NULL,
    UserAgent         NVARCHAR(300) NULL,
    ReceivedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_IntgRequests_ReceivedAt DEFAULT SYSUTCDATETIME(),
    ProcessedAt       DATETIME2(3) NULL,
    CONSTRAINT UQ_IntgRequests_Idempotency UNIQUE (ApplicationId, IdempotencyKey)
);
CREATE INDEX IX_IntgRequests_ReceivedAt ON intg.IntegrationRequests(ReceivedAt DESC);

-- Inbound generic events posted by websites (e.g. trial.activated, account.created, page.tracked)
CREATE TABLE intg.WebhookEvents (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_WebhookEvents PRIMARY KEY,
    ApplicationId  BIGINT NOT NULL CONSTRAINT FK_WebhookEvents_App REFERENCES intg.IntegrationApplications(Id),
    EventId        VARCHAR(100) NOT NULL,
    EventType      VARCHAR(100) NOT NULL,
    OccurredAt     DATETIME2(3) NULL,
    PayloadJson    NVARCHAR(MAX) NOT NULL,
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_WebhookEvents_Status DEFAULT 'RECEIVED'
                   CONSTRAINT CK_WebhookEvents_Status CHECK (Status IN ('RECEIVED','PROCESSED','IGNORED','FAILED')),
    LeadId         BIGINT NULL,
    ErrorMessage   NVARCHAR(2000) NULL,
    ReceivedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_WebhookEvents_ReceivedAt DEFAULT SYSUTCDATETIME(),
    ProcessedAt    DATETIME2(3) NULL,
    CONSTRAINT UQ_WebhookEvents UNIQUE (ApplicationId, EventId)
);

-- Outbound CRM -> website synchronisation (delivered by background worker with retry)
CREATE TABLE intg.IntegrationSyncLogs (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_IntegrationSyncLogs PRIMARY KEY,
    ApplicationId       BIGINT NOT NULL CONSTRAINT FK_SyncLogs_App REFERENCES intg.IntegrationApplications(Id),
    EventType           VARCHAR(100) NOT NULL,
    EntityType          VARCHAR(30) NOT NULL,
    EntityId            BIGINT NOT NULL,
    ExternalRef         NVARCHAR(200) NULL,
    PayloadJson         NVARCHAR(MAX) NOT NULL,
    PayloadHash         CHAR(64) NOT NULL,
    OriginApplicationId BIGINT NULL,     -- app that caused the change; never echoed back to it (loop guard)
    DomainEventId       BIGINT NULL,
    Status              VARCHAR(20) NOT NULL CONSTRAINT DF_SyncLogs_Status DEFAULT 'PENDING'
                        CONSTRAINT CK_SyncLogs_Status CHECK (Status IN ('PENDING','SENT','FAILED','SKIPPED','DEAD')),
    Attempts            INT NOT NULL CONSTRAINT DF_SyncLogs_Attempts DEFAULT 0,
    NextAttemptAt       DATETIME2(3) NOT NULL CONSTRAINT DF_SyncLogs_Next DEFAULT SYSUTCDATETIME(),
    LockedUntil         DATETIME2(3) NULL,
    ResponseStatus      INT NULL,
    LastError           NVARCHAR(2000) NULL,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_SyncLogs_CreatedAt DEFAULT SYSUTCDATETIME(),
    SentAt              DATETIME2(3) NULL
);
CREATE INDEX IX_SyncLogs_Pending ON intg.IntegrationSyncLogs(Status, NextAttemptAt) WHERE Status IN ('PENDING','FAILED');
CREATE UNIQUE INDEX UX_SyncLogs_Dedupe ON intg.IntegrationSyncLogs(ApplicationId, EventType, EntityId, PayloadHash);
GO

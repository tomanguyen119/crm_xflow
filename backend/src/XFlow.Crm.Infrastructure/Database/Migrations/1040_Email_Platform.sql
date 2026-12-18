-- Email platform: API providers (SendGrid / Amazon SES / Mailgun) next to SMTP, sending domains with DNS verification,
-- provider delivery / bounce / complaint webhooks, suppression list with soft-bounce counter, block-based email designer.

-- designer: block JSON next to the generated HTML body, plus the generated plain-text alternative
ALTER TABLE mkt.MessageTemplates ADD DesignJson NVARCHAR(MAX) NULL, TextBody NVARCHAR(MAX) NULL;
GO

-- delivery facts reported by provider webhooks
ALTER TABLE mkt.MessageDeliveryLogs ADD
    FromEmail     NVARCHAR(256) NULL,
    DeliveredAt   DATETIME2(3) NULL,
    BouncedAt     DATETIME2(3) NULL,
    BounceType    VARCHAR(10) NULL CONSTRAINT CK_MessageDeliveryLogs_BounceType CHECK (BounceType IN ('HARD','SOFT')),
    ComplainedAt  DATETIME2(3) NULL,
    OpenedAt      DATETIME2(3) NULL,
    ClickedAt     DATETIME2(3) NULL,
    LastEventAt   DATETIME2(3) NULL;
GO
CREATE INDEX IX_MessageDeliveryLogs_ProviderMessageId ON mkt.MessageDeliveryLogs(ProviderMessageId) WHERE ProviderMessageId IS NOT NULL;
GO

CREATE TABLE mkt.EmailSendingDomains (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_EmailSendingDomains PRIMARY KEY,
    Domain           VARCHAR(253) NOT NULL,
    Provider         VARCHAR(20) NOT NULL CONSTRAINT CK_EmailSendingDomains_Provider CHECK (Provider IN ('SMTP','SENDGRID','SES','MAILGUN')),
    FromEmail        NVARCHAR(256) NOT NULL,
    FromName         NVARCHAR(200) NULL,
    ReplyTo          NVARCHAR(256) NULL,
    IsDefault        BIT NOT NULL CONSTRAINT DF_EmailSendingDomains_IsDefault DEFAULT 0,
    SpfInclude       VARCHAR(200) NULL,      -- SMTP: mechanism the SPF record must contain (include:..., ip4:..., a, mx)
    DkimSelector     VARCHAR(63) NULL,       -- SMTP: selector of the mail server's DKIM key
    Status           VARCHAR(20) NOT NULL CONSTRAINT DF_EmailSendingDomains_Status DEFAULT 'PENDING'
                     CONSTRAINT CK_EmailSendingDomains_Status CHECK (Status IN ('PENDING','VERIFIED','FAILED')),
    ProviderDomainId NVARCHAR(100) NULL,     -- id of the domain at the provider (SendGrid domain id, SES identity, Mailgun domain)
    ProviderSyncedAt DATETIME2(3) NULL,
    LastCheckedAt    DATETIME2(3) NULL,
    VerifiedAt       DATETIME2(3) NULL,
    LastError        NVARCHAR(1000) NULL,
    IsDeleted        BIT NOT NULL CONSTRAINT DF_EmailSendingDomains_IsDeleted DEFAULT 0,
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_EmailSendingDomains_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy        BIGINT NULL,
    UpdatedAt        DATETIME2(3) NULL,
    UpdatedBy        BIGINT NULL,
    RowVersion       ROWVERSION
);
CREATE UNIQUE INDEX UX_EmailSendingDomains_Domain ON mkt.EmailSendingDomains(Domain) WHERE IsDeleted = 0;
CREATE UNIQUE INDEX UX_EmailSendingDomains_Default ON mkt.EmailSendingDomains(IsDefault) WHERE IsDefault = 1 AND IsDeleted = 0;

CREATE TABLE mkt.EmailDomainDnsRecords (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_EmailDomainDnsRecords PRIMARY KEY,
    DomainId      BIGINT NOT NULL CONSTRAINT FK_EmailDomainDnsRecords_Domain REFERENCES mkt.EmailSendingDomains(Id),
    Purpose       VARCHAR(20) NOT NULL CONSTRAINT CK_EmailDomainDnsRecords_Purpose CHECK (Purpose IN ('SPF','DKIM','DMARC','RETURN_PATH','TRACKING','VERIFICATION')),
    RecordType    VARCHAR(10) NOT NULL CONSTRAINT CK_EmailDomainDnsRecords_Type CHECK (RecordType IN ('TXT','CNAME','MX')),
    Host          VARCHAR(255) NOT NULL,
    ExpectedValue NVARCHAR(2000) NOT NULL,
    MatchMode     VARCHAR(20) NOT NULL CONSTRAINT CK_EmailDomainDnsRecords_Match CHECK (MatchMode IN ('EXACT','SPF_INCLUDE','PREFIX','DKIM_KEY')),
    IsRequired    BIT NOT NULL CONSTRAINT DF_EmailDomainDnsRecords_Required DEFAULT 1,
    Source        VARCHAR(20) NOT NULL CONSTRAINT DF_EmailDomainDnsRecords_Source DEFAULT 'SYSTEM'
                  CONSTRAINT CK_EmailDomainDnsRecords_Source CHECK (Source IN ('SYSTEM','PROVIDER')),
    Status        VARCHAR(20) NOT NULL CONSTRAINT DF_EmailDomainDnsRecords_Status DEFAULT 'PENDING'
                  CONSTRAINT CK_EmailDomainDnsRecords_Status CHECK (Status IN ('PENDING','VERIFIED','MISMATCH','MISSING','ERROR')),
    FoundValue    NVARCHAR(2000) NULL,
    CheckedAt     DATETIME2(3) NULL,
    SortOrder     INT NOT NULL CONSTRAINT DF_EmailDomainDnsRecords_Sort DEFAULT 0
);
CREATE INDEX IX_EmailDomainDnsRecords_Domain ON mkt.EmailDomainDnsRecords(DomainId, SortOrder);

CREATE TABLE mkt.EmailSuppressions (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_EmailSuppressions PRIMARY KEY,
    Email         NVARCHAR(256) NOT NULL CONSTRAINT UQ_EmailSuppressions_Email UNIQUE,
    Reason        VARCHAR(20) NOT NULL CONSTRAINT CK_EmailSuppressions_Reason CHECK (Reason IN ('HARD_BOUNCE','COMPLAINT','SOFT_BOUNCE_LIMIT','MANUAL')),
    Detail        NVARCHAR(1000) NULL,
    Source        VARCHAR(30) NOT NULL,      -- SENDGRID / SES / MAILGUN / ADMIN
    DeliveryLogId BIGINT NULL,
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_EmailSuppressions_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy     BIGINT NULL
);
CREATE INDEX IX_EmailSuppressions_Reason ON mkt.EmailSuppressions(Reason, CreatedAt DESC);

CREATE TABLE mkt.EmailSoftBounces (
    Email         NVARCHAR(256) NOT NULL CONSTRAINT PK_EmailSoftBounces PRIMARY KEY,
    BounceCount   INT NOT NULL,
    FirstBounceAt DATETIME2(3) NOT NULL,
    LastBounceAt  DATETIME2(3) NOT NULL,
    LastDetail    NVARCHAR(1000) NULL
);

CREATE TABLE mkt.EmailProviderEvents (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_EmailProviderEvents PRIMARY KEY,
    Provider          VARCHAR(20) NOT NULL,
    EventKey          VARCHAR(200) NOT NULL,
    EventType         VARCHAR(20) NOT NULL CONSTRAINT CK_EmailProviderEvents_Type
                      CHECK (EventType IN ('DELIVERED','HARD_BOUNCE','SOFT_BOUNCE','COMPLAINT','OPEN','CLICK','DEFERRED','DROPPED','UNSUBSCRIBE','OTHER')),
    RawType           VARCHAR(50) NULL,
    Recipient         NVARCHAR(256) NULL,
    ProviderMessageId NVARCHAR(200) NULL,
    DeliveryLogId     BIGINT NULL,
    Outcome           VARCHAR(30) NOT NULL,   -- APPLIED / SUPPRESSED / UNMATCHED / IGNORED
    Detail            NVARCHAR(1000) NULL,
    OccurredAt        DATETIME2(3) NULL,
    ReceivedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_EmailProviderEvents_ReceivedAt DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UX_EmailProviderEvents_Key ON mkt.EmailProviderEvents(Provider, EventKey);
CREATE INDEX IX_EmailProviderEvents_Log ON mkt.EmailProviderEvents(DeliveryLogId) WHERE DeliveryLogId IS NOT NULL;
CREATE INDEX IX_EmailProviderEvents_Received ON mkt.EmailProviderEvents(ReceivedAt DESC);
GO

-- AI content in the template editor is recorded in the AI usage ledger (counts toward the organisation budget)
DECLARE @ck SYSNAME = (SELECT name FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('ai.UsageLedger') AND name = 'CK_AiUsageLedger_Source');
DECLARE @def NVARCHAR(MAX) = (SELECT definition FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('ai.UsageLedger') AND name = 'CK_AiUsageLedger_Source');
IF @ck IS NOT NULL AND @def NOT LIKE '%EMAIL_TEMPLATE%'
BEGIN
    ALTER TABLE ai.UsageLedger DROP CONSTRAINT CK_AiUsageLedger_Source;
    -- keep every source the previous definition allowed (whatever other migrations added), add EMAIL_TEMPLATE
    DECLARE @sql NVARCHAR(MAX) = N'ALTER TABLE ai.UsageLedger ADD CONSTRAINT CK_AiUsageLedger_Source CHECK (' + @def + N' OR [Source]=''EMAIL_TEMPLATE'')';
    EXEC sp_executesql @sql;
END
GO

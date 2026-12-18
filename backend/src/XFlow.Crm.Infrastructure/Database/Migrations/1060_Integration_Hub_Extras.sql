-- =============================================================
-- 1060 Integration hub extras
--   * IntegrationApplications: allowed scopes (ScopesCsv) + description. The four seeded websites keep
--     the scopes they implicitly had before (lead.write, trial.write, events.write).
--   * intg.IntegrationApiKeys: one row per issued API key (+ its HMAC signing secret). Rotation can keep the
--     previous key valid for an overlap period (ExpiresAt); keys can be revoked; last use is tracked.
--     Existing application keys are migrated so that they keep working.
--   * intg.WebhookSubscriptions: outbound CRM -> website subscriptions (event types, https URL, signing secret)
--     per application. IntegrationSyncLogs.SubscriptionId links a delivery to its subscription
--     (NULL = the application's legacy callback URL); RedeliveryOfId marks manual re-deliveries.
--   * crm.ProductTrials: website/manual product trials linked to a lead and/or customer + product.
--   * sales.LicenseActivations: activation keys issued for signed contracts, bound to one domain/instance.
--   * Permissions trials.manage, licenses.manage.
-- =============================================================
ALTER TABLE intg.IntegrationApplications ADD
    ScopesCsv   VARCHAR(500) NULL,
    Description NVARCHAR(1000) NULL;
GO
UPDATE intg.IntegrationApplications SET ScopesCsv = 'lead.write,trial.write,events.write' WHERE ScopesCsv IS NULL;
GO

CREATE TABLE intg.IntegrationApiKeys (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_IntegrationApiKeys PRIMARY KEY,
    ApplicationId  BIGINT NOT NULL CONSTRAINT FK_IntgApiKeys_App REFERENCES intg.IntegrationApplications(Id),
    KeyPrefix      VARCHAR(16) NOT NULL,
    KeyHash        CHAR(64) NOT NULL,          -- SHA-256 hex of the full key; plaintext never stored
    HmacSecretEnc  NVARCHAR(500) NOT NULL,     -- AES-GCM encrypted signing secret issued with the key
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_IntgApiKeys_Status DEFAULT 'ACTIVE'
                   CONSTRAINT CK_IntgApiKeys_Status CHECK (Status IN ('ACTIVE','REVOKED')),
    ExpiresAt      DATETIME2(3) NULL,          -- end of the overlap period after a rotation (NULL = no expiry)
    LastUsedAt     DATETIME2(3) NULL,
    LastUsedIp     VARCHAR(64) NULL,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_IntgApiKeys_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL,
    RevokedAt      DATETIME2(3) NULL,
    RevokedBy      BIGINT NULL,
    RevokeReason   NVARCHAR(500) NULL
);
CREATE UNIQUE INDEX UX_IntgApiKeys_Prefix ON intg.IntegrationApiKeys(KeyPrefix);
CREATE INDEX IX_IntgApiKeys_App ON intg.IntegrationApiKeys(ApplicationId, Status);
GO
INSERT INTO intg.IntegrationApiKeys (ApplicationId, KeyPrefix, KeyHash, HmacSecretEnc, CreatedAt)
SELECT Id, ApiKeyPrefix, ApiKeyHash, HmacSecretEnc, COALESCE(KeyRotatedAt, CreatedAt)
FROM intg.IntegrationApplications WHERE ApiKeyPrefix IS NOT NULL AND ApiKeyHash IS NOT NULL AND HmacSecretEnc IS NOT NULL;
GO

CREATE TABLE intg.WebhookSubscriptions (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_WebhookSubscriptions PRIMARY KEY,
    ApplicationId  BIGINT NOT NULL CONSTRAINT FK_WebhookSubs_App REFERENCES intg.IntegrationApplications(Id),
    Name           NVARCHAR(200) NOT NULL,
    Url            NVARCHAR(500) NOT NULL,
    SecretEnc      NVARCHAR(500) NOT NULL,
    EventTypesCsv  VARCHAR(1000) NOT NULL,
    IsActive       BIT NOT NULL CONSTRAINT DF_WebhookSubs_IsActive DEFAULT 1,
    LastDeliveryAt DATETIME2(3) NULL,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_WebhookSubs_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL,
    UpdatedAt      DATETIME2(3) NULL,
    UpdatedBy      BIGINT NULL,
    RowVersion     ROWVERSION
);
CREATE INDEX IX_WebhookSubs_App ON intg.WebhookSubscriptions(ApplicationId, IsActive);
GO

ALTER TABLE intg.IntegrationSyncLogs ADD
    SubscriptionId BIGINT NULL CONSTRAINT FK_SyncLogs_Subscription REFERENCES intg.WebhookSubscriptions(Id),
    RedeliveryOfId BIGINT NULL CONSTRAINT FK_SyncLogs_RedeliveryOf REFERENCES intg.IntegrationSyncLogs(Id);
GO
DROP INDEX UX_SyncLogs_Dedupe ON intg.IntegrationSyncLogs;
CREATE UNIQUE INDEX UX_SyncLogs_Dedupe ON intg.IntegrationSyncLogs(ApplicationId, SubscriptionId, EventType, EntityId, PayloadHash)
    WHERE RedeliveryOfId IS NULL;
CREATE INDEX IX_SyncLogs_Subscription ON intg.IntegrationSyncLogs(SubscriptionId, CreatedAt DESC) WHERE SubscriptionId IS NOT NULL;
GO

CREATE TABLE crm.ProductTrials (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_ProductTrials PRIMARY KEY,
    Code                AS CONCAT('TR', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    ApplicationId       BIGINT NULL CONSTRAINT FK_Trials_App REFERENCES intg.IntegrationApplications(Id),
    RequestId           BIGINT NULL CONSTRAINT FK_Trials_Request REFERENCES intg.IntegrationRequests(Id),
    LeadId              BIGINT NULL CONSTRAINT FK_Trials_Lead REFERENCES crm.Leads(Id),
    CustomerId          BIGINT NULL CONSTRAINT FK_Trials_Customer REFERENCES crm.Customers(Id),
    ProductId           BIGINT NULL CONSTRAINT FK_Trials_Product REFERENCES crm.Products(Id),
    ProductLine         VARCHAR(30) NOT NULL,
    TrialPlan           NVARCHAR(50) NULL,
    ExternalRef         NVARCHAR(200) NULL,
    DurationDays        INT NOT NULL CONSTRAINT CK_Trials_Duration CHECK (DurationDays BETWEEN 1 AND 365),
    StartDate           DATE NULL,
    EndDate             DATE NULL,
    InstanceRef         NVARCHAR(300) NULL,   -- tenant / instance URL on the website
    Status              VARCHAR(20) NOT NULL CONSTRAINT DF_Trials_Status DEFAULT 'REQUESTED'
                        CONSTRAINT CK_Trials_Status CHECK (Status IN ('REQUESTED','ACTIVE','EXPIRED','CONVERTED','CANCELLED')),
    ConvertedContractId BIGINT NULL CONSTRAINT FK_Trials_Contract REFERENCES sales.Contracts(Id),
    StatusReason        NVARCHAR(1000) NULL,
    Notes               NVARCHAR(2000) NULL,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_Trials_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy           BIGINT NULL,
    UpdatedAt           DATETIME2(3) NULL,
    UpdatedBy           BIGINT NULL,
    RowVersion          ROWVERSION,
    CONSTRAINT CK_Trials_Party CHECK (LeadId IS NOT NULL OR CustomerId IS NOT NULL),
    CONSTRAINT CK_Trials_Dates CHECK (StartDate IS NULL OR EndDate IS NULL OR EndDate >= StartDate)
);
CREATE UNIQUE INDEX UX_Trials_Request ON crm.ProductTrials(RequestId) WHERE RequestId IS NOT NULL;
CREATE INDEX IX_Trials_Customer ON crm.ProductTrials(CustomerId) WHERE CustomerId IS NOT NULL;
CREATE INDEX IX_Trials_Lead ON crm.ProductTrials(LeadId) WHERE LeadId IS NOT NULL;
CREATE INDEX IX_Trials_Due ON crm.ProductTrials(Status, EndDate);
CREATE INDEX IX_Trials_AppRef ON crm.ProductTrials(ApplicationId, ExternalRef) WHERE ExternalRef IS NOT NULL;
GO

CREATE TABLE sales.LicenseActivations (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_LicenseActivations PRIMARY KEY,
    Code            AS CONCAT('LC', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    ContractId      BIGINT NOT NULL CONSTRAINT FK_LicAct_Contract REFERENCES sales.Contracts(Id),
    ContractItemId  BIGINT NULL CONSTRAINT FK_LicAct_Item REFERENCES sales.ContractItems(Id),
    CustomerId      BIGINT NOT NULL CONSTRAINT FK_LicAct_Customer REFERENCES crm.Customers(Id),
    ProductId       BIGINT NOT NULL CONSTRAINT FK_LicAct_Product REFERENCES crm.Products(Id),
    ApplicationId   BIGINT NULL CONSTRAINT FK_LicAct_App REFERENCES intg.IntegrationApplications(Id), -- website allowed to activate it
    KeyHash         CHAR(64) NOT NULL,
    KeyEnc          NVARCHAR(500) NOT NULL,
    KeyLast4        CHAR(4) NOT NULL,
    Status          VARCHAR(20) NOT NULL CONSTRAINT DF_LicAct_Status DEFAULT 'ISSUED'
                    CONSTRAINT CK_LicAct_Status CHECK (Status IN ('ISSUED','ACTIVE','SUSPENDED','REVOKED','EXPIRED')),
    ExpiresAt       DATE NULL,
    ActivatedDomain NVARCHAR(255) NULL,
    InstanceId      NVARCHAR(200) NULL,
    ActivatedAt     DATETIME2(3) NULL,
    LastVerifiedAt  DATETIME2(3) NULL,
    StatusReason    NVARCHAR(1000) NULL,
    Notes           NVARCHAR(1000) NULL,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_LicAct_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy       BIGINT NULL,
    UpdatedAt       DATETIME2(3) NULL,
    UpdatedBy       BIGINT NULL,
    RowVersion      ROWVERSION
);
CREATE UNIQUE INDEX UX_LicAct_KeyHash ON sales.LicenseActivations(KeyHash);
CREATE INDEX IX_LicAct_Contract ON sales.LicenseActivations(ContractId);
CREATE INDEX IX_LicAct_Customer ON sales.LicenseActivations(CustomerId);
CREATE INDEX IX_LicAct_Due ON sales.LicenseActivations(Status, ExpiresAt);
GO

INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('trials.manage','integration',N'Quản lý dùng thử sản phẩm (kích hoạt, gia hạn, chuyển đổi, hủy)'),
('licenses.manage','integration',N'Cấp và quản lý mã kích hoạt bản quyền của hợp đồng');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','trials.manage'),('ADMIN','licenses.manage'),
('SALES_MANAGER','trials.manage'),('SALES_MANAGER','licenses.manage'),
('SALES_STAFF','trials.manage'),
('PRESALES','trials.manage');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

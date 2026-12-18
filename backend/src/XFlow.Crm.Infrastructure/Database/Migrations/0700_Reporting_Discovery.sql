-- =============================================================
-- 0700 Reporting indexes + AI Lead Discovery engine
--   * covering indexes used by dashboard/report queries
--   * discovery schema: sources, campaigns, runs, results
--   * discovery permissions (discovery.view / discovery.manage)
-- =============================================================
IF SCHEMA_ID('discovery') IS NULL EXEC('CREATE SCHEMA discovery');
GO

-- ---------------- Reporting indexes (read paths of dashboards / reports) ----------------
CREATE INDEX IX_Rpt_Leads_CreatedAt ON crm.Leads(CreatedAt)
    INCLUDE (Status, Grade, OwnerUserId, SourceChannel, SourceWebsite, ProductLine, RequestType, ConvertedOpportunityId)
    WHERE IsDeleted = 0;
CREATE INDEX IX_Rpt_Leads_CompanyName ON crm.Leads(NormalizedCompanyName) INCLUDE (Province)
    WHERE NormalizedCompanyName IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Rpt_Customers_Phone ON crm.Customers(NormalizedPhone) WHERE NormalizedPhone IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Rpt_Opportunities_Lead ON crm.Opportunities(LeadId) INCLUDE (Stage, EstimatedValue) WHERE LeadId IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Rpt_Opportunities_ClosedAt ON crm.Opportunities(ClosedAt) INCLUDE (Stage, EstimatedValue, OwnerUserId)
    WHERE ClosedAt IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Rpt_Contracts_SignedAt ON sales.Contracts(SignedAt) INCLUDE (Status, TotalAmount, OwnerUserId)
    WHERE SignedAt IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Rpt_ContractItems_Contract ON sales.ContractItems(ContractId) INCLUDE (ProductId, Quantity, LineTotal);
CREATE INDEX IX_Rpt_Payments_PaidAt ON sales.Payments(Status, PaidAt) INCLUDE (Amount, ContractId) WHERE IsDeleted = 0;
CREATE INDEX IX_Rpt_Quotations_IssueDate ON sales.Quotations(IssueDate) INCLUDE (Status, TotalAmount, OwnerUserId) WHERE IsDeleted = 0;
CREATE INDEX IX_Rpt_Delivery_CreatedAt ON mkt.MessageDeliveryLogs(CreatedAt) INCLUDE (Channel, Status, Cost);
GO

-- ---------------- Discovery: data sources (connectors) ----------------
CREATE TABLE discovery.Sources (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_DiscoverySources PRIMARY KEY,
    Code          VARCHAR(50) NOT NULL CONSTRAINT UQ_DiscoverySources_Code UNIQUE,
    Name          NVARCHAR(200) NOT NULL,
    SourceType    VARCHAR(20) NOT NULL
                  CONSTRAINT CK_DiscoverySources_Type CHECK (SourceType IN ('PLACES_API','WEBSITE','DIRECTORY','PARTNER')),
    Role          VARCHAR(20) NOT NULL CONSTRAINT DF_DiscoverySources_Role DEFAULT 'SEARCH'
                  CONSTRAINT CK_DiscoverySources_Role CHECK (Role IN ('SEARCH','ENRICHMENT')),
    ConfigJson    NVARCHAR(MAX) NULL,       -- non-secret settings (language, region, page size, default cost per request)
    SecretsEnc    NVARCHAR(MAX) NULL,       -- AES-GCM encrypted JSON object of secrets (e.g. apiKey); never returned in clear
    IsActive      BIT NOT NULL CONSTRAINT DF_DiscoverySources_IsActive DEFAULT 0,
    TermsNote     NVARCHAR(1000) NULL,
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoverySources_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy     BIGINT NULL,
    UpdatedAt     DATETIME2(3) NULL,
    UpdatedBy     BIGINT NULL,
    RowVersion    ROWVERSION
);

-- ---------------- Discovery: campaigns ----------------
CREATE TABLE discovery.Campaigns (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_DiscoveryCampaigns PRIMARY KEY,
    Code               AS CONCAT('DC', RIGHT(CONCAT('00000', Id), 5)) PERSISTED,
    Name               NVARCHAR(200) NOT NULL,
    ProductLine        VARCHAR(30) NOT NULL
                       CONSTRAINT CK_DiscoveryCampaigns_Line CHECK (ProductLine IN ('XFLOW','HRONLINE','CONBASE','LANDCORE','CUSTOM','SERVICE')),
    SourceCodesCsv     VARCHAR(500) NOT NULL,  -- search sources used by the campaign, e.g. GOOGLE_PLACES
    EnrichWebsite      BIT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Enrich DEFAULT 1,
    IndustriesJson     NVARCHAR(2000) NULL,    -- ["Xây dựng", ...]
    ProvincesJson      NVARCHAR(2000) NULL,    -- ["Hà Nội", ...]
    KeywordsJson       NVARCHAR(2000) NULL,    -- ["công ty xây dựng", ...]
    CompanySizeMin     INT NULL,
    CompanySizeMax     INT NULL,
    TargetCount        INT NOT NULL CONSTRAINT CK_DiscoveryCampaigns_Target CHECK (TargetCount > 0),
    DailyLimit         INT NOT NULL CONSTRAINT CK_DiscoveryCampaigns_Daily CHECK (DailyLimit > 0),
    Budget             DECIMAL(18,2) NULL CONSTRAINT CK_DiscoveryCampaigns_Budget CHECK (Budget IS NULL OR Budget >= 0),
    CostPerRequest     DECIMAL(18,4) NULL CONSTRAINT CK_DiscoveryCampaigns_Cost CHECK (CostPerRequest IS NULL OR CostPerRequest >= 0),
    ScheduleType       VARCHAR(10) NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Schedule DEFAULT 'MANUAL'
                       CONSTRAINT CK_DiscoveryCampaigns_Schedule CHECK (ScheduleType IN ('MANUAL','INTERVAL','CRON')),
    ScheduleCron       VARCHAR(100) NULL,
    ScheduleIntervalMinutes INT NULL CONSTRAINT CK_DiscoveryCampaigns_Interval CHECK (ScheduleIntervalMinutes IS NULL OR ScheduleIntervalMinutes >= 15),
    NextRunAt          DATETIME2(3) NULL,
    Status             VARCHAR(20) NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Status DEFAULT 'DRAFT'
                       CONSTRAINT CK_DiscoveryCampaigns_Status CHECK (Status IN ('DRAFT','RUNNING','PAUSED','COMPLETED')),
    StatusReason       NVARCHAR(500) NULL,
    RequireReview      BIT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Review DEFAULT 1,
    AutoImportMinScore INT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_MinScore DEFAULT 45
                       CONSTRAINT CK_DiscoveryCampaigns_MinScore CHECK (AutoImportMinScore BETWEEN 0 AND 100),
    DefaultOwnerUserId BIGINT NULL CONSTRAINT FK_DiscoveryCampaigns_Owner REFERENCES sec.Users(Id),
    -- resumable query cursor (keyword x province index + provider page token)
    NextQueryIndex     INT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_QIdx DEFAULT 0,
    NextPageToken      NVARCHAR(1000) NULL,
    -- counters (maintained by the runner / review actions)
    TotalFound         INT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Found DEFAULT 0,
    TotalDuplicates    INT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Dups DEFAULT 0,
    TotalImported      INT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Imported DEFAULT 0,
    TotalRequests      INT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Requests DEFAULT 0,
    CostSpent          DECIMAL(18,4) NOT NULL CONSTRAINT DF_DiscoveryCampaigns_Spent DEFAULT 0,
    LastRunAt          DATETIME2(3) NULL,
    LockedUntil        DATETIME2(3) NULL,
    IsDeleted          BIT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_IsDeleted DEFAULT 0,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoveryCampaigns_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION,
    CONSTRAINT CK_DiscoveryCampaigns_Size CHECK (CompanySizeMin IS NULL OR CompanySizeMax IS NULL OR CompanySizeMin <= CompanySizeMax)
);
CREATE INDEX IX_DiscoveryCampaigns_Due ON discovery.Campaigns(Status, NextRunAt) WHERE IsDeleted = 0;

CREATE TABLE discovery.CampaignRuns (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_DiscoveryCampaignRuns PRIMARY KEY,
    CampaignId      BIGINT NOT NULL CONSTRAINT FK_DiscoveryRuns_Campaign REFERENCES discovery.Campaigns(Id),
    TriggerType     VARCHAR(20) NOT NULL CONSTRAINT CK_DiscoveryRuns_Trigger CHECK (TriggerType IN ('MANUAL','SCHEDULE')),
    Status          VARCHAR(20) NOT NULL CONSTRAINT DF_DiscoveryRuns_Status DEFAULT 'RUNNING'
                    CONSTRAINT CK_DiscoveryRuns_Status CHECK (Status IN ('RUNNING','COMPLETED','FAILED')),
    StopReason      VARCHAR(30) NULL,  -- DAILY_LIMIT, TARGET_REACHED, BUDGET_EXHAUSTED, QUERIES_EXHAUSTED, SOURCE_NOT_CONFIGURED, ERROR
    RequestCount    INT NOT NULL CONSTRAINT DF_DiscoveryRuns_Requests DEFAULT 0,
    Cost            DECIMAL(18,4) NOT NULL CONSTRAINT DF_DiscoveryRuns_Cost DEFAULT 0,
    FoundCount      INT NOT NULL CONSTRAINT DF_DiscoveryRuns_Found DEFAULT 0,
    NewCount        INT NOT NULL CONSTRAINT DF_DiscoveryRuns_New DEFAULT 0,
    DuplicateCount  INT NOT NULL CONSTRAINT DF_DiscoveryRuns_Dups DEFAULT 0,
    SkippedCount    INT NOT NULL CONSTRAINT DF_DiscoveryRuns_Skipped DEFAULT 0,
    ImportedCount   INT NOT NULL CONSTRAINT DF_DiscoveryRuns_Imported DEFAULT 0,
    Message         NVARCHAR(2000) NULL,
    StartedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoveryRuns_StartedAt DEFAULT SYSUTCDATETIME(),
    FinishedAt      DATETIME2(3) NULL,
    StartedBy       BIGINT NULL
);
CREATE INDEX IX_DiscoveryRuns_Campaign ON discovery.CampaignRuns(CampaignId, StartedAt DESC);

CREATE TABLE discovery.Results (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_DiscoveryResults PRIMARY KEY,
    CampaignId          BIGINT NOT NULL CONSTRAINT FK_DiscoveryResults_Campaign REFERENCES discovery.Campaigns(Id),
    RunId               BIGINT NULL CONSTRAINT FK_DiscoveryResults_Run REFERENCES discovery.CampaignRuns(Id),
    SourceCode          VARCHAR(50) NOT NULL,
    ExternalId          NVARCHAR(300) NOT NULL,
    CompanyName         NVARCHAR(300) NOT NULL,
    NormalizedName      NVARCHAR(300) NULL,
    Address             NVARCHAR(500) NULL,
    Province            NVARCHAR(100) NULL,
    Phone               VARCHAR(30) NULL,
    NormalizedPhone     VARCHAR(20) NULL,
    Website             NVARCHAR(500) NULL,
    WebsiteDomain       VARCHAR(200) NULL,
    Email               NVARCHAR(256) NULL,        -- only when visibly published on a public page (see EmailSourceUrl)
    EmailSourceUrl      NVARCHAR(1000) NULL,
    PhoneSourceUrl      NVARCHAR(1000) NULL,
    TaxCode             VARCHAR(20) NULL,
    IndustryGuess       NVARCHAR(150) NULL,
    IndustrySource      VARCHAR(30) NULL,          -- PLACE_TYPE, WEBSITE_SIGNALS
    BusinessStatus      VARCHAR(40) NULL,
    WebsiteTitle        NVARCHAR(500) NULL,
    WebsiteDescription  NVARCHAR(2000) NULL,
    WebsiteSignalsJson  NVARCHAR(2000) NULL,
    WebsiteVerified     BIT NOT NULL CONSTRAINT DF_DiscoveryResults_WebVerified DEFAULT 0,
    WebsiteCheckNote    NVARCHAR(500) NULL,
    SourceUrl           NVARCHAR(1000) NULL,
    CollectedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoveryResults_CollectedAt DEFAULT SYSUTCDATETIME(),
    Confidence          DECIMAL(4,3) NOT NULL CONSTRAINT CK_DiscoveryResults_Confidence CHECK (Confidence BETWEEN 0 AND 1),
    RawJson             NVARCHAR(MAX) NULL,
    FitScore            INT NOT NULL CONSTRAINT CK_DiscoveryResults_Fit CHECK (FitScore BETWEEN 0 AND 100),
    FitGrade            VARCHAR(10) NOT NULL CONSTRAINT CK_DiscoveryResults_Grade CHECK (FitGrade IN ('HOT','WARM','COLD')),
    FitReasonsJson      NVARCHAR(MAX) NULL,
    SuggestedPitch      NVARCHAR(2000) NULL,
    Status              VARCHAR(20) NOT NULL CONSTRAINT DF_DiscoveryResults_Status DEFAULT 'NEW'
                        CONSTRAINT CK_DiscoveryResults_Status CHECK (Status IN ('NEW','DUPLICATE','APPROVED','REJECTED','IMPORTED')),
    DuplicateEntityType VARCHAR(20) NULL,          -- LEAD, CUSTOMER, RESULT
    DuplicateEntityId   BIGINT NULL,
    DuplicateReason     NVARCHAR(300) NULL,
    LeadId              BIGINT NULL CONSTRAINT FK_DiscoveryResults_Lead REFERENCES crm.Leads(Id),
    ReviewedBy          BIGINT NULL,
    ReviewedAt          DATETIME2(3) NULL,
    RejectReason        NVARCHAR(500) NULL,
    ImportError         NVARCHAR(1000) NULL,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoveryResults_CreatedAt DEFAULT SYSUTCDATETIME(),
    UpdatedAt           DATETIME2(3) NULL,
    RowVersion          ROWVERSION
);
CREATE UNIQUE INDEX UX_DiscoveryResults_External ON discovery.Results(CampaignId, SourceCode, ExternalId);
CREATE INDEX IX_DiscoveryResults_Status ON discovery.Results(CampaignId, Status, FitScore DESC);
CREATE INDEX IX_DiscoveryResults_Collected ON discovery.Results(CampaignId, CollectedAt);
CREATE INDEX IX_DiscoveryResults_SourceExternal ON discovery.Results(SourceCode, ExternalId);
CREATE INDEX IX_DiscoveryResults_Lead ON discovery.Results(LeadId) WHERE LeadId IS NOT NULL;
GO

-- Connector registry rows (inactive, no credentials). An administrator enters the API key and activates a source.
INSERT INTO discovery.Sources (Code, Name, SourceType, Role, ConfigJson, IsActive, TermsNote) VALUES
('GOOGLE_PLACES', N'Google Places API (New) - Text Search', 'PLACES_API', 'SEARCH',
 N'{"languageCode":"vi","regionCode":"VN","pageSize":20,"maxPagesPerQuery":3,"costPerRequest":0}', 0,
 N'Requires a Google Maps Platform API key with Places API (New) enabled. Usage is billed by Google and subject to the Google Maps Platform Terms.'),
('WEBSITE_ANALYZER', N'Company website analyser (public homepage)', 'WEBSITE', 'ENRICHMENT',
 N'{"timeoutSeconds":10,"maxBytes":1048576}', 1,
 N'Fetches only the public homepage of a company found by a licensed source; honours robots.txt; never logs in or bypasses CAPTCHAs.');

-- Permissions for the discovery module
INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('discovery.view','discovery',N'Xem chiến dịch tìm kiếm khách hàng'),
('discovery.manage','discovery',N'Quản lý & duyệt kết quả tìm kiếm khách hàng');

INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT r.Id, p.Id
FROM sec.Roles r JOIN sec.Permissions p ON p.Code IN ('discovery.view','discovery.manage')
WHERE r.Code IN ('ADMIN','MARKETING_MANAGER','SALES_MANAGER')
UNION
SELECT r.Id, p.Id
FROM sec.Roles r JOIN sec.Permissions p ON p.Code = 'discovery.view'
WHERE r.Code IN ('EXECUTIVE','MARKETING_STAFF');
GO

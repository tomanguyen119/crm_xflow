-- =============================================================
-- 1010 Discovery connectors
--  * discovery.Sources: per-source rate limit (requests / minute) and daily quota (requests / Vietnam day); new source types
--    REGISTRY (business register / tax-code API), SEARCH_API (web search API), FILE (uploaded company lists); role IMPORT.
--  * discovery.SourceRequestLogs: every connector call (search, enrichment, registry lookup, connection test, file import)
--    with outcome, HTTP status, request / result counts and duration: run log, statistics and quota accounting.
--  * discovery.ImportBatches: CSV / XLSX imports into a campaign (row counts, row errors, mapping).
--  * discovery.CampaignRuns.TriggerType FILE_IMPORT; discovery.Results registry verification (RegistryVerified / Name / Note).
--  * New sources (inactive until configured, except FILE_IMPORT which needs no credentials):
--    BUSINESS_REGISTRY, SEARCH_ENGINE, FILE_IMPORT.
-- =============================================================

ALTER TABLE discovery.Sources ADD
    RateLimitPerMinute INT NULL CONSTRAINT CK_DiscoverySources_RateLimit CHECK (RateLimitPerMinute IS NULL OR RateLimitPerMinute > 0),
    DailyQuota         INT NULL CONSTRAINT CK_DiscoverySources_DailyQuota CHECK (DailyQuota IS NULL OR DailyQuota > 0);

ALTER TABLE discovery.Sources DROP CONSTRAINT CK_DiscoverySources_Type;
ALTER TABLE discovery.Sources ADD CONSTRAINT CK_DiscoverySources_Type
    CHECK (SourceType IN ('PLACES_API','WEBSITE','DIRECTORY','PARTNER','REGISTRY','SEARCH_API','FILE'));
ALTER TABLE discovery.Sources DROP CONSTRAINT CK_DiscoverySources_Role;
ALTER TABLE discovery.Sources ADD CONSTRAINT CK_DiscoverySources_Role CHECK (Role IN ('SEARCH','ENRICHMENT','IMPORT'));

ALTER TABLE discovery.CampaignRuns DROP CONSTRAINT CK_DiscoveryRuns_Trigger;
ALTER TABLE discovery.CampaignRuns ADD CONSTRAINT CK_DiscoveryRuns_Trigger CHECK (TriggerType IN ('MANUAL','SCHEDULE','FILE_IMPORT'));

ALTER TABLE discovery.Results ADD
    RegistryVerified BIT NULL,            -- NULL = not checked, 1 = tax code found in the business register, 0 = not found
    RegistryName     NVARCHAR(300) NULL,  -- registered name returned by the register
    RegistryNote     NVARCHAR(500) NULL;
GO

CREATE TABLE discovery.SourceRequestLogs (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_DiscoverySourceRequestLogs PRIMARY KEY,
    SourceCode    VARCHAR(50) NOT NULL,
    Operation     VARCHAR(20) NOT NULL
                  CONSTRAINT CK_DiscoverySourceRequestLogs_Op CHECK (Operation IN ('SEARCH','ENRICH','LOOKUP','TEST','IMPORT')),
    CampaignId    BIGINT NULL CONSTRAINT FK_DiscoverySourceRequestLogs_Campaign REFERENCES discovery.Campaigns(Id),
    RunId         BIGINT NULL CONSTRAINT FK_DiscoverySourceRequestLogs_Run REFERENCES discovery.CampaignRuns(Id),
    RequestText   NVARCHAR(500) NULL,     -- query text / tax code / URL / file name; never credentials
    Success       BIT NOT NULL,
    HttpStatus    INT NULL,
    RequestCount  INT NOT NULL CONSTRAINT DF_DiscoverySourceRequestLogs_Req DEFAULT 1,  -- billable requests (quota accounting)
    ResultCount   INT NOT NULL CONSTRAINT DF_DiscoverySourceRequestLogs_Res DEFAULT 0,
    DurationMs    INT NOT NULL CONSTRAINT DF_DiscoverySourceRequestLogs_Dur DEFAULT 0,
    ErrorMessage  NVARCHAR(1000) NULL,    -- provider error (secret values scrubbed)
    UsageDate     DATE NOT NULL,          -- Vietnam calendar day (daily quota)
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoverySourceRequestLogs_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy     BIGINT NULL
);
CREATE INDEX IX_DiscoverySourceRequestLogs_Day ON discovery.SourceRequestLogs(SourceCode, UsageDate) INCLUDE (RequestCount, ResultCount, Success);
CREATE INDEX IX_DiscoverySourceRequestLogs_Created ON discovery.SourceRequestLogs(SourceCode, CreatedAt DESC) INCLUDE (RequestCount);
CREATE INDEX IX_DiscoverySourceRequestLogs_Run ON discovery.SourceRequestLogs(RunId) WHERE RunId IS NOT NULL;

CREATE TABLE discovery.ImportBatches (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_DiscoveryImportBatches PRIMARY KEY,
    CampaignId     BIGINT NOT NULL CONSTRAINT FK_DiscoveryImportBatches_Campaign REFERENCES discovery.Campaigns(Id),
    RunId          BIGINT NULL CONSTRAINT FK_DiscoveryImportBatches_Run REFERENCES discovery.CampaignRuns(Id),
    FileName       NVARCHAR(260) NOT NULL,
    TotalRows      INT NOT NULL,
    ValidRows      INT NOT NULL,
    InvalidRows    INT NOT NULL,
    NewCount       INT NOT NULL CONSTRAINT DF_DiscoveryImportBatches_New DEFAULT 0,
    DuplicateCount INT NOT NULL CONSTRAINT DF_DiscoveryImportBatches_Dup DEFAULT 0,
    SkippedCount   INT NOT NULL CONSTRAINT DF_DiscoveryImportBatches_Skip DEFAULT 0,
    ImportedCount  INT NOT NULL CONSTRAINT DF_DiscoveryImportBatches_Imp DEFAULT 0,
    EnrichWebsite  BIT NOT NULL CONSTRAINT DF_DiscoveryImportBatches_Enrich DEFAULT 0,
    MappingJson    NVARCHAR(2000) NULL,   -- { field: columnIndex }
    ErrorsJson     NVARCHAR(MAX) NULL,    -- [{ row, field, code }] of rejected rows (first 500)
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_DiscoveryImportBatches_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL
);
CREATE INDEX IX_DiscoveryImportBatches_Campaign ON discovery.ImportBatches(CampaignId, CreatedAt DESC);

INSERT INTO discovery.Sources (Code, Name, SourceType, Role, ConfigJson, IsActive, TermsNote) VALUES
('BUSINESS_REGISTRY', N'Tra cứu doanh nghiệp theo mã số thuế (API đăng ký doanh nghiệp)', 'REGISTRY', 'SEARCH',
 N'{"provider":"VIETQR","baseUrl":"https://api.vietqr.io/v2","verifyTaxCodes":"true","pageSize":"20","maxPagesPerQuery":"5","costPerRequest":"0"}', 0,
 N'Only calls the configured licensed API (VietQR business lookup or a paid Vietnamese business-data API). Check the provider''s terms on storing data in a CRM and on request limits. No scraping of web pages.'),
('SEARCH_ENGINE', N'Tìm website doanh nghiệp qua API tìm kiếm (Google / Bing / Brave)', 'SEARCH_API', 'SEARCH',
 N'{"provider":"GOOGLE_CSE","searchEngineId":"","querySuffix":"công ty","pageSize":"10","maxPagesPerQuery":"3","language":"vi","country":"VN","costPerRequest":"0","excludeDomains":"masothue.com,thuvienphapluat.vn,trangvangvietnam.com,yellowpages.vn,vnexpress.net,cafef.vn,baomoi.com,tuoitre.vn,thanhnien.vn,dantri.com.vn,wikipedia.org,timviec365.vn,topcv.vn,vietnamworks.com"}', 0,
 N'Uses a licensed web search API (Google Custom Search JSON API, Bing Web Search API or Brave Search API) with your own key and is billed by the provider. Only result titles/URLs are used; company homepages are then checked by the website analyser (robots.txt honoured).'),
('FILE_IMPORT', N'Nhập danh sách doanh nghiệp từ file (CSV/XLSX)', 'FILE', 'IMPORT',
 N'{"maxRows":"2000","maxRowsWithWebsiteCheck":"200"}', 1,
 N'Import only lists you are allowed to use (own data, licensed directories, partner files, association member lists). Rows are validated and de-duplicated against leads, customers and earlier results.');
GO

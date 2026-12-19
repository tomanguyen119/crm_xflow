-- =====================================================================================
--  1160 Security hardening
--  * core.RateLimitCounters: fixed-window counters shared by every API instance
--    (DistributedState:Provider = SqlServer) — integration per-application limit and
--    discovery source per-minute limit.
--  * core.DistributedCache: table of Microsoft.Extensions.Caching.SqlServer (IDistributedCache).
--  * RowVersion (optimistic concurrency) on mutable tables edited through the UI:
--    crm.PriceLists, sup.SlaPolicies, prj.ProjectDocuments, prj.ChecklistTemplates, sec.Roles, core.Settings.
--  * intg.IntegrationOAuthTokens: OAuth2 client-credentials access tokens issued to integration
--    applications (audit + revocation; the token itself is never stored, only its id).
-- =====================================================================================

IF OBJECT_ID('core.RateLimitCounters') IS NULL
CREATE TABLE core.RateLimitCounters (
    CounterKey  NVARCHAR(200) NOT NULL,
    WindowStart DATETIME2(3)  NOT NULL,
    [Count]     INT           NOT NULL,
    ExpiresAt   DATETIME2(3)  NOT NULL,
    CONSTRAINT PK_RateLimitCounters PRIMARY KEY (CounterKey, WindowStart)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_RateLimitCounters_ExpiresAt')
    CREATE INDEX IX_RateLimitCounters_ExpiresAt ON core.RateLimitCounters (ExpiresAt);
GO

-- Schema required by SqlServerCache (same as `dotnet sql-cache create`)
IF OBJECT_ID('core.DistributedCache') IS NULL
CREATE TABLE core.DistributedCache (
    Id                         NVARCHAR(449)  COLLATE SQL_Latin1_General_CP1_CS_AS NOT NULL,
    Value                      VARBINARY(MAX) NOT NULL,
    ExpiresAtTime              DATETIMEOFFSET NOT NULL,
    SlidingExpirationInSeconds BIGINT NULL,
    AbsoluteExpiration         DATETIMEOFFSET NULL,
    CONSTRAINT PK_DistributedCache PRIMARY KEY (Id)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_DistributedCache_ExpiresAtTime')
    CREATE INDEX IX_DistributedCache_ExpiresAtTime ON core.DistributedCache (ExpiresAtTime);
GO

IF COL_LENGTH('crm.PriceLists', 'RowVersion') IS NULL ALTER TABLE crm.PriceLists ADD RowVersion ROWVERSION NOT NULL;
IF COL_LENGTH('sup.SlaPolicies', 'RowVersion') IS NULL ALTER TABLE sup.SlaPolicies ADD RowVersion ROWVERSION NOT NULL;
IF COL_LENGTH('prj.ProjectDocuments', 'RowVersion') IS NULL ALTER TABLE prj.ProjectDocuments ADD RowVersion ROWVERSION NOT NULL;
IF COL_LENGTH('prj.ChecklistTemplates', 'RowVersion') IS NULL ALTER TABLE prj.ChecklistTemplates ADD RowVersion ROWVERSION NOT NULL;
IF COL_LENGTH('sec.Roles', 'RowVersion') IS NULL ALTER TABLE sec.Roles ADD RowVersion ROWVERSION NOT NULL;
IF COL_LENGTH('core.Settings', 'RowVersion') IS NULL ALTER TABLE core.Settings ADD RowVersion ROWVERSION NOT NULL;
GO

IF OBJECT_ID('intg.IntegrationOAuthTokens') IS NULL
CREATE TABLE intg.IntegrationOAuthTokens (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_IntegrationOAuthTokens PRIMARY KEY,
    TokenId       UNIQUEIDENTIFIER NOT NULL,
    ApplicationId BIGINT NOT NULL CONSTRAINT FK_IntegrationOAuthTokens_App REFERENCES intg.IntegrationApplications (Id),
    ApiKeyId      BIGINT NOT NULL CONSTRAINT FK_IntegrationOAuthTokens_Key REFERENCES intg.IntegrationApiKeys (Id),
    ScopesCsv     NVARCHAR(500) NOT NULL,
    IssuedAt      DATETIME2(3) NOT NULL,
    ExpiresAt     DATETIME2(3) NOT NULL,
    ClientIp      NVARCHAR(64) NULL,
    LastUsedAt    DATETIME2(3) NULL,
    RevokedAt     DATETIME2(3) NULL,
    RevokedReason NVARCHAR(100) NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_IntegrationOAuthTokens_TokenId')
    CREATE UNIQUE INDEX UX_IntegrationOAuthTokens_TokenId ON intg.IntegrationOAuthTokens (TokenId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_IntegrationOAuthTokens_App')
    CREATE INDEX IX_IntegrationOAuthTokens_App ON intg.IntegrationOAuthTokens (ApplicationId, IssuedAt DESC);
GO

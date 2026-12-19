-- =============================================================
-- 1132 Customer Success: product usage data
--  * cs.CustomerProductUsage: history of active-user counts of an installed product (cs.CustomerProducts),
--    pushed by the products / websites through the public API (scope usage.write, POST /api/integration/v1/usage)
--    or entered manually on Customer 360. The newest measurement is copied to cs.CustomerProducts.ActiveUsers
--    (an older measurement only lands in the history).
--  * Health: factor LOW_USAGE (weight 0 by default, configurable) and upsell NEAR_LICENCE_LIMIT use ActiveUsers.
-- =============================================================
CREATE TABLE cs.CustomerProductUsage (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_CustomerProductUsage PRIMARY KEY,
    CustomerProductId BIGINT NOT NULL CONSTRAINT FK_CustomerProductUsage_Product REFERENCES cs.CustomerProducts(Id),
    ActiveUsers       INT NOT NULL CONSTRAINT CK_CustomerProductUsage_Users CHECK (ActiveUsers >= 0),
    MeasuredAt        DATETIME2(3) NOT NULL,
    Source            VARCHAR(10) NOT NULL CONSTRAINT CK_CustomerProductUsage_Source CHECK (Source IN ('API','MANUAL')),
    ApplicationId     BIGINT NULL CONSTRAINT FK_CustomerProductUsage_App REFERENCES intg.IntegrationApplications(Id),
    RecordedBy        BIGINT NULL CONSTRAINT FK_CustomerProductUsage_User REFERENCES sec.Users(Id),
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_CustomerProductUsage_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_CustomerProductUsage_Origin CHECK ((Source = 'API' AND ApplicationId IS NOT NULL) OR (Source = 'MANUAL' AND ApplicationId IS NULL))
);
CREATE INDEX IX_CustomerProductUsage_Product ON cs.CustomerProductUsage(CustomerProductId, MeasuredAt DESC);
-- one API measurement per product and instant: a re-sent payload is idempotent
CREATE UNIQUE INDEX UX_CustomerProductUsage_Api ON cs.CustomerProductUsage(CustomerProductId, MeasuredAt, ApplicationId) WHERE Source = 'API';
GO

ALTER TABLE cs.CustomerProducts ADD
    ActiveUsersSource     VARCHAR(10) NULL CONSTRAINT CK_CustomerProducts_UsageSource CHECK (ActiveUsersSource IS NULL OR ActiveUsersSource IN ('API','MANUAL')),
    ActiveUsersMeasuredAt DATETIME2(3) NULL;
GO

UPDATE cs.CustomerProducts SET ActiveUsersSource = 'MANUAL', ActiveUsersMeasuredAt = ActiveUsersUpdatedAt WHERE ActiveUsers IS NOT NULL;
GO

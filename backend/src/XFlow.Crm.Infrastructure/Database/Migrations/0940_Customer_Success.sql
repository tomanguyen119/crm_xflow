-- =============================================================
-- 0940 Customer 360, installed base and customer success
--  * cs.CustomerProducts: installed base = products / modules a customer owns, one row per LICENSE or UPGRADE line (with a product)
--    of a really signed contract (SIGNED / IN_PROGRESS / COMPLETED / LIQUIDATED). Kept in sync by the outbox handler
--    customer_success.installed_base (contract.status_changed, project.status_changed) and back-filled below.
--    Status: ACTIVE, or EXPIRED when the contract is LIQUIDATED or a SUBSCRIPTION licence is past the contract end date.
--    GoLiveDate: the day the contract's deployment project reached GO_LIVE / WARRANTY / COMPLETED (back-fill: ActualEndDate of
--    completed projects). ActiveUsers: licence usage recorded by customer success staff (feeds the near-licence-limit upsell rule).
--  * cs.CustomerHealth: current health snapshot per customer (score 0..100, band, factors JSON, raw metrics).
--  * cs.CustomerHealthHistory: one row per recomputation that changed the score or the band (trend).
--  * core.Settings 'customerSuccess.health': weights and thresholds of the score (JSON, see HealthSettings).
--  * permissions customer_success.view / customer_success.manage.
-- =============================================================
CREATE SCHEMA cs;
GO

CREATE TABLE cs.CustomerProducts (
    Id                   BIGINT IDENTITY(1,1) CONSTRAINT PK_CustomerProducts PRIMARY KEY,
    CustomerId           BIGINT NOT NULL CONSTRAINT FK_CustomerProducts_Customer REFERENCES crm.Customers(Id),
    ProductId            BIGINT NOT NULL CONSTRAINT FK_CustomerProducts_Product REFERENCES crm.Products(Id),
    ModuleId             BIGINT NULL CONSTRAINT FK_CustomerProducts_Module REFERENCES crm.ProductModules(Id),
    ContractId           BIGINT NOT NULL CONSTRAINT FK_CustomerProducts_Contract REFERENCES sales.Contracts(Id),
    ContractItemId       BIGINT NOT NULL CONSTRAINT FK_CustomerProducts_ContractItem REFERENCES sales.ContractItems(Id),
    ProductLine          VARCHAR(30) NOT NULL,
    LicenseType          VARCHAR(20) NOT NULL,
    ItemType             VARCHAR(30) NOT NULL,
    Quantity             DECIMAL(18,2) NOT NULL,
    Unit                 NVARCHAR(50) NOT NULL,
    StartDate            DATE NULL,
    EndDate              DATE NULL,
    GoLiveDate           DATE NULL,
    Status               VARCHAR(10) NOT NULL CONSTRAINT CK_CustomerProducts_Status CHECK (Status IN ('ACTIVE','EXPIRED')),
    ActiveUsers          INT NULL CONSTRAINT CK_CustomerProducts_ActiveUsers CHECK (ActiveUsers IS NULL OR ActiveUsers >= 0),
    ActiveUsersUpdatedAt DATETIME2(3) NULL,
    ActiveUsersUpdatedBy BIGINT NULL CONSTRAINT FK_CustomerProducts_UsageBy REFERENCES sec.Users(Id),
    CreatedAt            DATETIME2(3) NOT NULL CONSTRAINT DF_CustomerProducts_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy            BIGINT NULL,
    UpdatedAt            DATETIME2(3) NULL,
    UpdatedBy            BIGINT NULL,
    RowVersion           ROWVERSION
);
CREATE UNIQUE INDEX UX_CustomerProducts_Item ON cs.CustomerProducts(ContractItemId);
CREATE INDEX IX_CustomerProducts_Customer ON cs.CustomerProducts(CustomerId, Status) INCLUDE (ProductId, ModuleId, ProductLine);
CREATE INDEX IX_CustomerProducts_Contract ON cs.CustomerProducts(ContractId);
GO

CREATE TABLE cs.CustomerHealth (
    CustomerId          BIGINT NOT NULL CONSTRAINT PK_CustomerHealth PRIMARY KEY CONSTRAINT FK_CustomerHealth_Customer REFERENCES crm.Customers(Id),
    Score               INT NOT NULL CONSTRAINT CK_CustomerHealth_Score CHECK (Score BETWEEN 0 AND 100),
    Band                VARCHAR(10) NOT NULL CONSTRAINT CK_CustomerHealth_Band CHECK (Band IN ('HEALTHY','AT_RISK','CRITICAL')),
    PreviousScore       INT NULL,
    PreviousBand        VARCHAR(10) NULL,
    BandChangedAt       DATETIME2(3) NULL,
    FactorsJson         NVARCHAR(MAX) NOT NULL,
    OverdueAmount       DECIMAL(18,2) NOT NULL,
    MaxOverdueDays      INT NOT NULL,
    OpenTickets         INT NOT NULL,
    SlaBreachedTickets  INT NOT NULL,
    CsatAverage         DECIMAL(4,2) NULL,
    CsatResponses       INT NOT NULL,
    LateProjects        INT NOT NULL,
    DaysSinceLastContact INT NOT NULL,
    ExpiringServices    INT NOT NULL,
    ComputedAt          DATETIME2(3) NOT NULL
);
CREATE INDEX IX_CustomerHealth_Band ON cs.CustomerHealth(Band, Score);

CREATE TABLE cs.CustomerHealthHistory (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_CustomerHealthHistory PRIMARY KEY,
    CustomerId  BIGINT NOT NULL CONSTRAINT FK_CustomerHealthHistory_Customer REFERENCES crm.Customers(Id),
    Score       INT NOT NULL,
    Band        VARCHAR(10) NOT NULL,
    ComputedAt  DATETIME2(3) NOT NULL
);
CREATE INDEX IX_CustomerHealthHistory_Customer ON cs.CustomerHealthHistory(CustomerId, ComputedAt);
GO

-- ------------------- installed base back-fill (real signed contracts only) -------------------
INSERT INTO cs.CustomerProducts (CustomerId, ProductId, ModuleId, ContractId, ContractItemId, ProductLine, LicenseType, ItemType, Quantity, Unit,
    StartDate, EndDate, GoLiveDate, Status)
SELECT c.CustomerId, i.ProductId, i.ModuleId, c.Id, i.Id, p.ProductLine, p.LicenseModel, i.ItemType, i.Quantity, i.Unit,
       c.StartDate, c.EndDate,
       (SELECT MIN(pr.ActualEndDate) FROM prj.Projects pr WHERE pr.ContractId = c.Id AND pr.IsDeleted = 0 AND pr.Status = 'COMPLETED'),
       CASE WHEN c.Status = 'LIQUIDATED' THEN 'EXPIRED'
            WHEN p.LicenseModel = 'SUBSCRIPTION' AND c.EndDate < CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE) THEN 'EXPIRED'
            ELSE 'ACTIVE' END
FROM sales.ContractItems i
JOIN sales.Contracts c ON c.Id = i.ContractId AND c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED')
JOIN crm.Products p ON p.Id = i.ProductId
WHERE i.ItemType IN ('LICENSE','UPGRADE');
GO

-- ------------------- scoring settings (documented in docs/modules/customer-success.md) -------------------
IF NOT EXISTS (SELECT 1 FROM core.Settings WHERE [Key] = 'customerSuccess.health')
INSERT INTO core.Settings ([Key], ValueJson, IsSecret) VALUES ('customerSuccess.health', N'{"weightOverdueDebt":25,"weightSlaBreaches":15,"weightOpenTickets":10,"weightLowCsat":15,"weightLateProjects":15,"weightInactivity":10,"weightExpiringServices":10,"overdueDaysForFullPenalty":60,"openTicketsForFullPenalty":5,"slaBreachesForFullPenalty":3,"slaLookbackDays":90,"csatTarget":4.0,"csatLookbackDays":180,"inactivityWarnDays":30,"inactivityFullDays":90,"expiringWithinDays":60,"healthyMinScore":70,"atRiskMinScore":40,"licenceUsageThresholdPercent":90}', 0);
GO

-- ------------------- permissions -------------------
INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('customer_success.view','customer_success',N'Xem sức khỏe khách hàng, rủi ro rời bỏ và cơ hội bán thêm'),
('customer_success.manage','customer_success',N'Tính lại điểm sức khỏe, cấu hình trọng số, ghi nhận số người dùng');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','customer_success.%'),
('EXECUTIVE','customer_success.view'),
('SALES_MANAGER','customer_success.%'),
('SALES_STAFF','customer_success.view'),
('PROJECT_MANAGER','customer_success.view'),
('SUPPORT','customer_success.view'),
('ACCOUNTANT','customer_success.view');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

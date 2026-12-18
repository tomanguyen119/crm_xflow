-- =============================================================
-- 0930 Renewal management
--  * sales.ServiceTerms: renewable service terms of a contract: LICENSE_MAINTENANCE / HOSTING / SUPPORT / WARRANTY with
--    start / end date (Vietnamese calendar days), renewal price per billing cycle (excl. VAT), VAT % and billing cycle.
--    Source CONTRACT = generated from the contract's warranty / maintenance dates (one per contract and type, kept even when
--    cancelled so it is never generated again); MANUAL = entered by sales / accounting; RENEWAL = maintenance package created
--    when a WARRANTY renewal case was won. CANCELLED terms get no reminders and no renewal cases.
--  * sales.RenewalCases: one renewal case per term and end date (idempotent, opened by the scheduler when the term enters
--    the reminder window or manually). OPEN -> CONTACTED -> QUOTED -> WON / LOST (lost reason required). WON is reached
--    when the renewal quotation is accepted or the renewal contract signed; the term end date is then extended (NewEndDate).
--  * sales.RenewalCaseLogs: history of a case: contact attempts (channel), customer responses, status changes, quotations...
--  * core.Settings 'renewals.reminders': configurable reminder cycle (days before / after the end date).
--  * existing contract warranty / maintenance dates are backfilled into terms.
--  * permissions renewals.view / renewals.manage / renewals.terms.manage.
-- =============================================================
CREATE TABLE sales.ServiceTerms (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_ServiceTerms PRIMARY KEY,
    ContractId    BIGINT NOT NULL CONSTRAINT FK_ServiceTerms_Contract REFERENCES sales.Contracts(Id),
    TermType      VARCHAR(30) NOT NULL
                  CONSTRAINT CK_ServiceTerms_Type CHECK (TermType IN ('LICENSE_MAINTENANCE','HOSTING','SUPPORT','WARRANTY')),
    Name          NVARCHAR(300) NOT NULL,
    ProductId     BIGINT NULL CONSTRAINT FK_ServiceTerms_Product REFERENCES crm.Products(Id),
    StartDate     DATE NOT NULL,
    EndDate       DATE NOT NULL,
    RenewalPrice  DECIMAL(18,2) NULL CONSTRAINT CK_ServiceTerms_Price CHECK (RenewalPrice IS NULL OR RenewalPrice >= 0),
    VatPercent    DECIMAL(5,2) NOT NULL CONSTRAINT DF_ServiceTerms_Vat DEFAULT 0
                  CONSTRAINT CK_ServiceTerms_Vat CHECK (VatPercent BETWEEN 0 AND 100),
    Currency      CHAR(3) NOT NULL CONSTRAINT DF_ServiceTerms_Currency DEFAULT 'VND',
    BillingCycle  VARCHAR(20) NULL
                  CONSTRAINT CK_ServiceTerms_Cycle CHECK (BillingCycle IN ('MONTHLY','QUARTERLY','SEMI_ANNUAL','ANNUAL','BIENNIAL','TRIENNIAL')),
    Status        VARCHAR(20) NOT NULL CONSTRAINT DF_ServiceTerms_Status DEFAULT 'ACTIVE'
                  CONSTRAINT CK_ServiceTerms_Status CHECK (Status IN ('ACTIVE','CANCELLED')),
    Source        VARCHAR(20) NOT NULL CONSTRAINT DF_ServiceTerms_Source DEFAULT 'MANUAL'
                  CONSTRAINT CK_ServiceTerms_Source CHECK (Source IN ('CONTRACT','MANUAL','RENEWAL')),
    Notes         NVARCHAR(2000) NULL,
    CancelReason  NVARCHAR(1000) NULL,
    CancelledAt   DATETIME2(3) NULL,
    CancelledBy   BIGINT NULL CONSTRAINT FK_ServiceTerms_CancelledBy REFERENCES sec.Users(Id),
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_ServiceTerms_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy     BIGINT NULL,
    UpdatedAt     DATETIME2(3) NULL,
    UpdatedBy     BIGINT NULL,
    RowVersion    ROWVERSION,
    CONSTRAINT CK_ServiceTerms_Dates CHECK (EndDate >= StartDate),
    CONSTRAINT CK_ServiceTerms_CycleRequired CHECK (TermType = 'WARRANTY' OR BillingCycle IS NOT NULL),
    CONSTRAINT CK_ServiceTerms_Cancelled CHECK (Status <> 'CANCELLED' OR CancelReason IS NOT NULL)
);
CREATE UNIQUE INDEX UX_ServiceTerms_FromContract ON sales.ServiceTerms(ContractId, TermType) WHERE Source = 'CONTRACT';
CREATE INDEX IX_ServiceTerms_Contract ON sales.ServiceTerms(ContractId);
CREATE INDEX IX_ServiceTerms_Expiry ON sales.ServiceTerms(Status, EndDate) INCLUDE (ContractId, TermType, ProductId);

CREATE TABLE sales.RenewalCases (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_RenewalCases PRIMARY KEY,
    Code              AS CONCAT('GH', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    ServiceTermId     BIGINT NOT NULL CONSTRAINT FK_RenewalCases_Term REFERENCES sales.ServiceTerms(Id),
    ContractId        BIGINT NOT NULL CONSTRAINT FK_RenewalCases_Contract REFERENCES sales.Contracts(Id),
    CustomerId        BIGINT NOT NULL CONSTRAINT FK_RenewalCases_Customer REFERENCES crm.Customers(Id),
    CaseType          VARCHAR(30) NOT NULL
                      CONSTRAINT CK_RenewalCases_Type CHECK (CaseType IN ('LICENSE_MAINTENANCE','HOSTING','SUPPORT','WARRANTY')),
    TermEndDate       DATE NOT NULL,             -- the end date this case is about (idempotency key with the term)
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_RenewalCases_Status DEFAULT 'OPEN'
                      CONSTRAINT CK_RenewalCases_Status CHECK (Status IN ('OPEN','CONTACTED','QUOTED','WON','LOST')),
    OwnerUserId       BIGINT NULL CONSTRAINT FK_RenewalCases_Owner REFERENCES sec.Users(Id),
    QuotationId       BIGINT NULL CONSTRAINT FK_RenewalCases_Quotation REFERENCES sales.Quotations(Id),
    RenewalContractId BIGINT NULL CONSTRAINT FK_RenewalCases_RenewalContract REFERENCES sales.Contracts(Id),
    ProposedPeriods   INT NULL,
    ProposedMonths    INT NULL CONSTRAINT CK_RenewalCases_Months CHECK (ProposedMonths IS NULL OR ProposedMonths BETWEEN 1 AND 120),
    ProposedUnitPrice DECIMAL(18,2) NULL,
    NewEndDate        DATE NULL,
    LastContactAt     DATETIME2(3) NULL,
    LastResponse      VARCHAR(30) NULL,
    NextFollowUpDate  DATE NULL,
    LostReason        NVARCHAR(1000) NULL,
    ClosedAt          DATETIME2(3) NULL,
    ClosedBy          BIGINT NULL,
    ExpiredAt         DATETIME2(3) NULL,         -- renewal.expired published (end date passed while not won)
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_RenewalCases_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION,
    CONSTRAINT CK_RenewalCases_Lost CHECK (Status <> 'LOST' OR LostReason IS NOT NULL),
    CONSTRAINT CK_RenewalCases_Won CHECK (Status <> 'WON' OR NewEndDate IS NOT NULL)
);
CREATE UNIQUE INDEX UX_RenewalCases_TermEnd ON sales.RenewalCases(ServiceTermId, TermEndDate);
CREATE INDEX IX_RenewalCases_Status ON sales.RenewalCases(Status, TermEndDate) INCLUDE (OwnerUserId, ContractId, CustomerId);
CREATE INDEX IX_RenewalCases_Owner ON sales.RenewalCases(OwnerUserId) WHERE OwnerUserId IS NOT NULL;
CREATE INDEX IX_RenewalCases_Quotation ON sales.RenewalCases(QuotationId) WHERE QuotationId IS NOT NULL;
CREATE INDEX IX_RenewalCases_Contract ON sales.RenewalCases(ContractId);

CREATE TABLE sales.RenewalCaseLogs (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_RenewalCaseLogs PRIMARY KEY,
    CaseId      BIGINT NOT NULL CONSTRAINT FK_RenewalCaseLogs_Case REFERENCES sales.RenewalCases(Id),
    LogType     VARCHAR(20) NOT NULL
                CONSTRAINT CK_RenewalCaseLogs_Type CHECK (LogType IN ('CREATED','CONTACT','RESPONSE','STATUS','QUOTATION','WON','LOST','REOPENED','EXPIRED','OWNER','SYSTEM')),
    Channel     VARCHAR(20) NULL CONSTRAINT CK_RenewalCaseLogs_Channel CHECK (Channel IN ('CALL','EMAIL','ZALO','SMS','MEETING','OTHER')),
    Response    VARCHAR(30) NULL
                CONSTRAINT CK_RenewalCaseLogs_Response CHECK (Response IN ('INTERESTED','NEEDS_TIME','PRICE_CONCERN','AGREED','DECLINED','NO_RESPONSE')),
    FromStatus  VARCHAR(20) NULL,
    ToStatus    VARCHAR(20) NULL,
    Note        NVARCHAR(2000) NULL,
    QuotationId BIGINT NULL,
    OccurredAt  DATETIME2(3) NOT NULL CONSTRAINT DF_RenewalCaseLogs_OccurredAt DEFAULT SYSUTCDATETIME(),
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_RenewalCaseLogs_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL CONSTRAINT FK_RenewalCaseLogs_CreatedBy REFERENCES sec.Users(Id),
    CONSTRAINT CK_RenewalCaseLogs_ChannelRequired CHECK (LogType <> 'CONTACT' OR Channel IS NOT NULL),
    CONSTRAINT CK_RenewalCaseLogs_ResponseRequired CHECK (LogType <> 'RESPONSE' OR Response IS NOT NULL)
);
CREATE INDEX IX_RenewalCaseLogs_Case ON sales.RenewalCaseLogs(CaseId, OccurredAt);
GO

-- Backfill: maintenance and warranty dates of signed / running / completed contracts become terms.
INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, ProductId, StartDate, EndDate, VatPercent, Currency, BillingCycle, Status, Source)
SELECT c.Id, 'LICENSE_MAINTENANCE', N'Bảo trì bản quyền phần mềm', lic.ProductId,
       CASE WHEN COALESCE(c.MaintenanceStartDate, c.StartDate) <= c.MaintenanceEndDate THEN COALESCE(c.MaintenanceStartDate, c.StartDate) ELSE c.MaintenanceEndDate END,
       c.MaintenanceEndDate, COALESCE(lic.VatPercent, 0), c.Currency, 'ANNUAL', 'ACTIVE', 'CONTRACT'
FROM sales.Contracts c
OUTER APPLY (SELECT TOP 1 i.ProductId, i.VatPercent FROM sales.ContractItems i
             WHERE i.ContractId = c.Id AND i.ItemType = 'LICENSE' AND i.ProductId IS NOT NULL ORDER BY i.LineNumber) lic
WHERE c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND c.MaintenanceEndDate IS NOT NULL;

INSERT INTO sales.ServiceTerms (ContractId, TermType, Name, ProductId, StartDate, EndDate, VatPercent, Currency, BillingCycle, Status, Source)
SELECT c.Id, 'WARRANTY', N'Bảo hành', lic.ProductId,
       CASE WHEN c.StartDate IS NOT NULL AND c.StartDate <= c.WarrantyEndDate THEN c.StartDate ELSE c.WarrantyEndDate END,
       c.WarrantyEndDate, COALESCE(lic.VatPercent, 0), c.Currency, NULL, 'ACTIVE', 'CONTRACT'
FROM sales.Contracts c
OUTER APPLY (SELECT TOP 1 i.ProductId, i.VatPercent FROM sales.ContractItems i
             WHERE i.ContractId = c.Id AND i.ItemType = 'LICENSE' AND i.ProductId IS NOT NULL ORDER BY i.LineNumber) lic
WHERE c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED') AND c.WarrantyEndDate IS NOT NULL;
GO

-- Default reminder cycle = the former fixed list (90/60/30/7/0 days before, 7 days after the end date).
IF NOT EXISTS (SELECT 1 FROM core.Settings WHERE [Key] = 'renewals.reminders')
    INSERT INTO core.Settings ([Key], ValueJson, IsSecret) VALUES ('renewals.reminders', N'{"daysBefore":[90,60,30,7,0],"daysAfter":[7]}', 0);
GO

INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('renewals.view','renewals',N'Xem gia hạn hợp đồng / dịch vụ'),
('renewals.manage','renewals',N'Xử lý hồ sơ gia hạn (liên hệ, báo giá gia hạn, đóng hồ sơ)'),
('renewals.terms.manage','renewals',N'Quản lý thời hạn dịch vụ của hợp đồng');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','renewals.%'),
('EXECUTIVE','renewals.view'),
('SALES_MANAGER','renewals.%'),
('SALES_STAFF','renewals.%'),
('ACCOUNTANT','renewals.view'),('ACCOUNTANT','renewals.terms.manage');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

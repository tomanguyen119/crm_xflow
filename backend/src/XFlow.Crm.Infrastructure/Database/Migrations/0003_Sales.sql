-- =============================================================
-- 0003 Sales documents: quotations, contracts, payment schedules,
--      payments, receivables view
-- =============================================================
CREATE TABLE sales.Quotations (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_Quotations PRIMARY KEY,
    Code              AS CONCAT('BG', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    QuotationGroupId  BIGINT NULL,          -- Id of the first version; all versions share it
    VersionNo         INT NOT NULL CONSTRAINT DF_Quotations_Version DEFAULT 1,
    CustomerId        BIGINT NOT NULL CONSTRAINT FK_Quotations_Customer REFERENCES crm.Customers(Id),
    ContactId         BIGINT NULL CONSTRAINT FK_Quotations_Contact REFERENCES crm.Contacts(Id),
    OpportunityId     BIGINT NULL CONSTRAINT FK_Quotations_Opportunity REFERENCES crm.Opportunities(Id),
    QuotationType     VARCHAR(20) NOT NULL CONSTRAINT DF_Quotations_Type DEFAULT 'NEW'
                      CONSTRAINT CK_Quotations_Type CHECK (QuotationType IN ('NEW','RENEWAL','UPGRADE','CHANGE_REQUEST')),
    Title             NVARCHAR(300) NOT NULL,
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_Quotations_Status DEFAULT 'DRAFT'
                      CONSTRAINT CK_Quotations_Status CHECK (Status IN ('DRAFT','PENDING_APPROVAL','APPROVED','REJECTED','SENT','ACCEPTED','DECLINED','EXPIRED','SUPERSEDED')),
    Currency          CHAR(3) NOT NULL CONSTRAINT DF_Quotations_Currency DEFAULT 'VND',
    IssueDate         DATE NOT NULL,
    ValidUntil        DATE NULL,
    SubTotal          DECIMAL(18,2) NOT NULL CONSTRAINT DF_Quotations_SubTotal DEFAULT 0,
    DiscountAmount    DECIMAL(18,2) NOT NULL CONSTRAINT DF_Quotations_Discount DEFAULT 0,
    VatAmount         DECIMAL(18,2) NOT NULL CONSTRAINT DF_Quotations_Vat DEFAULT 0,
    TotalAmount       DECIMAL(18,2) NOT NULL CONSTRAINT DF_Quotations_Total DEFAULT 0,
    HeaderDiscountPercent DECIMAL(5,2) NOT NULL CONSTRAINT DF_Quotations_HeaderDisc DEFAULT 0,
    PaymentTerms      NVARCHAR(4000) NULL,
    Notes             NVARCHAR(4000) NULL,
    OwnerUserId       BIGINT NULL CONSTRAINT FK_Quotations_Owner REFERENCES sec.Users(Id),
    SubmittedAt       DATETIME2(3) NULL,
    SubmittedBy       BIGINT NULL,
    ApprovedAt        DATETIME2(3) NULL,
    ApprovedBy        BIGINT NULL,
    ApprovalNote      NVARCHAR(1000) NULL,
    SentAt            DATETIME2(3) NULL,
    RespondedAt       DATETIME2(3) NULL,
    IsDeleted         BIT NOT NULL CONSTRAINT DF_Quotations_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_Quotations_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION
);
CREATE INDEX IX_Quotations_Customer ON sales.Quotations(CustomerId) WHERE IsDeleted = 0;
CREATE INDEX IX_Quotations_Group ON sales.Quotations(QuotationGroupId, VersionNo);
CREATE INDEX IX_Quotations_Status ON sales.Quotations(Status) WHERE IsDeleted = 0;

CREATE TABLE sales.QuotationItems (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_QuotationItems PRIMARY KEY,
    QuotationId     BIGINT NOT NULL CONSTRAINT FK_QuotationItems_Quotation REFERENCES sales.Quotations(Id) ON DELETE CASCADE,
    LineNumber          INT NOT NULL,
    ProductId       BIGINT NULL CONSTRAINT FK_QuotationItems_Product REFERENCES crm.Products(Id),
    ModuleId        BIGINT NULL CONSTRAINT FK_QuotationItems_Module REFERENCES crm.ProductModules(Id),
    ItemType        VARCHAR(30) NOT NULL
                    CONSTRAINT CK_QuotationItems_Type CHECK (ItemType IN ('LICENSE','IMPLEMENTATION','CUSTOMIZATION','INTEGRATION','TRAINING','MAINTENANCE','UPGRADE','HOSTING','OTHER')),
    Description     NVARCHAR(1000) NOT NULL,
    Phase           NVARCHAR(100) NULL,
    Quantity        DECIMAL(18,2) NOT NULL CONSTRAINT CK_QuotationItems_Qty CHECK (Quantity > 0),
    Unit            NVARCHAR(50) NOT NULL,
    UnitPrice       DECIMAL(18,2) NOT NULL CONSTRAINT CK_QuotationItems_Price CHECK (UnitPrice >= 0),
    DiscountPercent DECIMAL(5,2) NOT NULL CONSTRAINT DF_QuotationItems_Disc DEFAULT 0,
    VatPercent      DECIMAL(5,2) NOT NULL CONSTRAINT DF_QuotationItems_Vat DEFAULT 0,
    LineSubTotal    DECIMAL(18,2) NOT NULL,
    LineDiscount    DECIMAL(18,2) NOT NULL,
    LineVat         DECIMAL(18,2) NOT NULL,
    LineTotal       DECIMAL(18,2) NOT NULL
);
CREATE INDEX IX_QuotationItems_Quotation ON sales.QuotationItems(QuotationId, LineNumber);

CREATE TABLE sales.Contracts (
    Id                  BIGINT IDENTITY(1,1) CONSTRAINT PK_Contracts PRIMARY KEY,
    Code                AS CONCAT('HD', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    ContractNumber      NVARCHAR(100) NULL,       -- official number agreed with the customer
    ContractType        VARCHAR(20) NOT NULL CONSTRAINT DF_Contracts_Type DEFAULT 'NEW'
                        CONSTRAINT CK_Contracts_Type CHECK (ContractType IN ('NEW','RENEWAL','APPENDIX','UPGRADE')),
    ParentContractId    BIGINT NULL CONSTRAINT FK_Contracts_Parent REFERENCES sales.Contracts(Id),
    CustomerId          BIGINT NOT NULL CONSTRAINT FK_Contracts_Customer REFERENCES crm.Customers(Id),
    OpportunityId       BIGINT NULL CONSTRAINT FK_Contracts_Opportunity REFERENCES crm.Opportunities(Id),
    QuotationId         BIGINT NULL CONSTRAINT FK_Contracts_Quotation REFERENCES sales.Quotations(Id),
    Title               NVARCHAR(300) NOT NULL,
    Scope               NVARCHAR(MAX) NULL,
    Terms               NVARCHAR(MAX) NULL,
    Currency            CHAR(3) NOT NULL CONSTRAINT DF_Contracts_Currency DEFAULT 'VND',
    SubTotal            DECIMAL(18,2) NOT NULL CONSTRAINT DF_Contracts_SubTotal DEFAULT 0,
    DiscountAmount      DECIMAL(18,2) NOT NULL CONSTRAINT DF_Contracts_Discount DEFAULT 0,
    VatAmount           DECIMAL(18,2) NOT NULL CONSTRAINT DF_Contracts_Vat DEFAULT 0,
    TotalAmount         DECIMAL(18,2) NOT NULL CONSTRAINT DF_Contracts_Total DEFAULT 0,
    StartDate           DATE NULL,
    EndDate             DATE NULL,
    WarrantyMonths      INT NULL,
    WarrantyEndDate     DATE NULL,
    MaintenanceStartDate DATE NULL,
    MaintenanceEndDate  DATE NULL,
    Status              VARCHAR(20) NOT NULL CONSTRAINT DF_Contracts_Status DEFAULT 'DRAFT'
                        CONSTRAINT CK_Contracts_Status CHECK (Status IN ('DRAFT','PENDING_APPROVAL','PENDING_SIGNATURE','SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED','CANCELLED')),
    ApprovedAt          DATETIME2(3) NULL,
    ApprovedBy          BIGINT NULL,
    SignedAt            DATETIME2(3) NULL,
    SignedByCustomer    NVARCHAR(200) NULL,
    SignedByCompany     NVARCHAR(200) NULL,
    ESignProvider       VARCHAR(50) NULL,
    ESignDocumentId     NVARCHAR(200) NULL,
    OwnerUserId         BIGINT NULL CONSTRAINT FK_Contracts_Owner REFERENCES sec.Users(Id),
    CancelReason        NVARCHAR(1000) NULL,
    IsDeleted           BIT NOT NULL CONSTRAINT DF_Contracts_IsDeleted DEFAULT 0,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_Contracts_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy           BIGINT NULL,
    UpdatedAt           DATETIME2(3) NULL,
    UpdatedBy           BIGINT NULL,
    RowVersion          ROWVERSION
);
CREATE INDEX IX_Contracts_Customer ON sales.Contracts(CustomerId) WHERE IsDeleted = 0;
CREATE INDEX IX_Contracts_Status ON sales.Contracts(Status) WHERE IsDeleted = 0;
CREATE INDEX IX_Contracts_MaintenanceEnd ON sales.Contracts(MaintenanceEndDate) WHERE IsDeleted = 0 AND MaintenanceEndDate IS NOT NULL;
CREATE UNIQUE INDEX UX_Contracts_Quotation ON sales.Contracts(QuotationId) WHERE QuotationId IS NOT NULL AND IsDeleted = 0 AND Status <> 'CANCELLED';

CREATE TABLE sales.ContractItems (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_ContractItems PRIMARY KEY,
    ContractId      BIGINT NOT NULL CONSTRAINT FK_ContractItems_Contract REFERENCES sales.Contracts(Id) ON DELETE CASCADE,
    LineNumber          INT NOT NULL,
    ProductId       BIGINT NULL CONSTRAINT FK_ContractItems_Product REFERENCES crm.Products(Id),
    ModuleId        BIGINT NULL CONSTRAINT FK_ContractItems_Module REFERENCES crm.ProductModules(Id),
    ItemType        VARCHAR(30) NOT NULL,
    Description     NVARCHAR(1000) NOT NULL,
    Phase           NVARCHAR(100) NULL,
    Quantity        DECIMAL(18,2) NOT NULL,
    Unit            NVARCHAR(50) NOT NULL,
    UnitPrice       DECIMAL(18,2) NOT NULL,
    DiscountPercent DECIMAL(5,2) NOT NULL,
    VatPercent      DECIMAL(5,2) NOT NULL,
    LineSubTotal    DECIMAL(18,2) NOT NULL,
    LineDiscount    DECIMAL(18,2) NOT NULL,
    LineVat         DECIMAL(18,2) NOT NULL,
    LineTotal       DECIMAL(18,2) NOT NULL
);

CREATE TABLE sales.PaymentSchedules (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_PaymentSchedules PRIMARY KEY,
    ContractId      BIGINT NOT NULL CONSTRAINT FK_PaymentSchedules_Contract REFERENCES sales.Contracts(Id) ON DELETE CASCADE,
    InstallmentNo   INT NOT NULL,
    Name            NVARCHAR(200) NOT NULL,
    SharePercent    DECIMAL(5,2) NULL,
    Amount          DECIMAL(18,2) NOT NULL CONSTRAINT CK_PaymentSchedules_Amount CHECK (Amount >= 0),
    DueDate         DATE NULL,
    Condition       NVARCHAR(1000) NULL,
    PaidAmount      DECIMAL(18,2) NOT NULL CONSTRAINT DF_PaymentSchedules_Paid DEFAULT 0,
    Status          VARCHAR(20) NOT NULL CONSTRAINT DF_PaymentSchedules_Status DEFAULT 'PENDING'
                    CONSTRAINT CK_PaymentSchedules_Status CHECK (Status IN ('PENDING','PARTIAL','PAID','CANCELLED')),
    -- When this installment is fully paid, the contract meets the payment condition to start deployment
    IsDeploymentTrigger BIT NOT NULL CONSTRAINT DF_PaymentSchedules_Trigger DEFAULT 0,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentSchedules_CreatedAt DEFAULT SYSUTCDATETIME(),
    UpdatedAt       DATETIME2(3) NULL,
    RowVersion      ROWVERSION,
    CONSTRAINT UQ_PaymentSchedules UNIQUE (ContractId, InstallmentNo)
);

CREATE TABLE sales.Payments (
    Id                    BIGINT IDENTITY(1,1) CONSTRAINT PK_Payments PRIMARY KEY,
    Code                  AS CONCAT('PT', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    ContractId            BIGINT NOT NULL CONSTRAINT FK_Payments_Contract REFERENCES sales.Contracts(Id),
    PaymentScheduleId     BIGINT NULL CONSTRAINT FK_Payments_Schedule REFERENCES sales.PaymentSchedules(Id),
    CustomerId            BIGINT NOT NULL CONSTRAINT FK_Payments_Customer REFERENCES crm.Customers(Id),
    Amount                DECIMAL(18,2) NOT NULL CONSTRAINT CK_Payments_Amount CHECK (Amount > 0),
    Currency              CHAR(3) NOT NULL CONSTRAINT DF_Payments_Currency DEFAULT 'VND',
    PaidAt                DATETIME2(3) NOT NULL,
    Method                VARCHAR(20) NOT NULL CONSTRAINT DF_Payments_Method DEFAULT 'BANK_TRANSFER'
                          CONSTRAINT CK_Payments_Method CHECK (Method IN ('BANK_TRANSFER','CASH','CARD','GATEWAY','OTHER')),
    ReferenceNo           NVARCHAR(100) NULL,
    Source                VARCHAR(20) NOT NULL CONSTRAINT DF_Payments_Source DEFAULT 'MANUAL'
                          CONSTRAINT CK_Payments_Source CHECK (Source IN ('MANUAL','BANK_WEBHOOK','GATEWAY')),
    ExternalTransactionId NVARCHAR(200) NULL,
    Status                VARCHAR(30) NOT NULL CONSTRAINT DF_Payments_Status DEFAULT 'PENDING_CONFIRMATION'
                          CONSTRAINT CK_Payments_Status CHECK (Status IN ('PENDING_CONFIRMATION','CONFIRMED','REJECTED')),
    ConfirmedAt           DATETIME2(3) NULL,
    ConfirmedBy           BIGINT NULL CONSTRAINT FK_Payments_ConfirmedBy REFERENCES sec.Users(Id),
    RejectReason          NVARCHAR(500) NULL,
    Note                  NVARCHAR(1000) NULL,
    IsDeleted             BIT NOT NULL CONSTRAINT DF_Payments_IsDeleted DEFAULT 0,
    CreatedAt             DATETIME2(3) NOT NULL CONSTRAINT DF_Payments_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy             BIGINT NULL,
    UpdatedAt             DATETIME2(3) NULL,
    UpdatedBy             BIGINT NULL,
    RowVersion            ROWVERSION
);
CREATE UNIQUE INDEX UX_Payments_ExternalTx ON sales.Payments(Source, ExternalTransactionId) WHERE ExternalTransactionId IS NOT NULL;
CREATE INDEX IX_Payments_Contract ON sales.Payments(ContractId, Status);
GO

-- Receivables per installment (phải thu / đã thu / còn phải thu)
CREATE VIEW sales.vReceivables AS
SELECT  ps.Id                AS PaymentScheduleId,
        c.Id                 AS ContractId,
        c.Code               AS ContractCode,
        c.Title              AS ContractTitle,
        c.CustomerId,
        cu.Name              AS CustomerName,
        ps.InstallmentNo,
        ps.Name              AS InstallmentName,
        ps.Amount,
        ps.PaidAmount,
        ps.Amount - ps.PaidAmount AS RemainingAmount,
        ps.DueDate,
        ps.Status,
        CASE WHEN ps.Status IN ('PENDING','PARTIAL') AND ps.DueDate < CAST(SYSUTCDATETIME() AS DATE) THEN 1 ELSE 0 END AS IsOverdue,
        c.OwnerUserId
FROM sales.PaymentSchedules ps
JOIN sales.Contracts c  ON c.Id = ps.ContractId AND c.IsDeleted = 0 AND c.Status NOT IN ('CANCELLED','DRAFT')
JOIN crm.Customers  cu ON cu.Id = c.CustomerId
WHERE ps.Status <> 'CANCELLED';
GO

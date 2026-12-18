-- =============================================================
-- 0002 CRM core: products, customers, contacts, leads, opportunities,
--      activities, tasks
-- =============================================================
CREATE TABLE crm.Products (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_Products PRIMARY KEY,
    Code             VARCHAR(50) NOT NULL,
    Name             NVARCHAR(200) NOT NULL,
    ProductLine      VARCHAR(30) NOT NULL
                     CONSTRAINT CK_Products_Line CHECK (ProductLine IN ('XFLOW','HRONLINE','CONBASE','LANDCORE','CUSTOM','SERVICE')),
    Category         VARCHAR(30) NOT NULL CONSTRAINT DF_Products_Category DEFAULT 'SOFTWARE'
                     CONSTRAINT CK_Products_Category CHECK (Category IN ('SOFTWARE','SERVICE')),
    Description      NVARCHAR(MAX) NULL,
    Version          NVARCHAR(50) NULL,
    TargetSegment    NVARCHAR(500) NULL,
    FeaturesJson     NVARCHAR(MAX) NULL,
    LicenseModel     VARCHAR(20) NOT NULL CONSTRAINT DF_Products_License DEFAULT 'PERPETUAL'
                     CONSTRAINT CK_Products_License CHECK (LicenseModel IN ('PERPETUAL','SUBSCRIPTION','SERVICE')),
    DeploymentPolicy NVARCHAR(2000) NULL,
    MaintenancePolicy NVARCHAR(2000) NULL,
    UpgradePolicy    NVARCHAR(2000) NULL,
    DefaultMaintenanceRatePercent DECIMAL(5,2) NULL,
    IsActive         BIT NOT NULL CONSTRAINT DF_Products_IsActive DEFAULT 1,
    IsDeleted        BIT NOT NULL CONSTRAINT DF_Products_IsDeleted DEFAULT 0,
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_Products_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy        BIGINT NULL,
    UpdatedAt        DATETIME2(3) NULL,
    UpdatedBy        BIGINT NULL,
    RowVersion       ROWVERSION
);
CREATE UNIQUE INDEX UX_Products_Code ON crm.Products(Code) WHERE IsDeleted = 0;

CREATE TABLE crm.ProductModules (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_ProductModules PRIMARY KEY,
    ProductId   BIGINT NOT NULL CONSTRAINT FK_ProductModules_Product REFERENCES crm.Products(Id),
    Code        VARCHAR(50) NOT NULL,
    Name        NVARCHAR(200) NOT NULL,
    Description NVARCHAR(2000) NULL,
    IsActive    BIT NOT NULL CONSTRAINT DF_ProductModules_IsActive DEFAULT 1,
    IsDeleted   BIT NOT NULL CONSTRAINT DF_ProductModules_IsDeleted DEFAULT 0,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ProductModules_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    UpdatedAt   DATETIME2(3) NULL,
    UpdatedBy   BIGINT NULL
);
CREATE UNIQUE INDEX UX_ProductModules_Code ON crm.ProductModules(ProductId, Code) WHERE IsDeleted = 0;

CREATE TABLE crm.PriceLists (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_PriceLists PRIMARY KEY,
    Code          VARCHAR(50) NOT NULL CONSTRAINT UQ_PriceLists_Code UNIQUE,
    Name          NVARCHAR(200) NOT NULL,
    Currency      CHAR(3) NOT NULL CONSTRAINT DF_PriceLists_Currency DEFAULT 'VND',
    EffectiveFrom DATE NOT NULL,
    EffectiveTo   DATE NULL,
    IsActive      BIT NOT NULL CONSTRAINT DF_PriceLists_IsActive DEFAULT 1,
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_PriceLists_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy     BIGINT NULL,
    UpdatedAt     DATETIME2(3) NULL,
    UpdatedBy     BIGINT NULL
);

CREATE TABLE crm.PriceListItems (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_PriceListItems PRIMARY KEY,
    PriceListId BIGINT NOT NULL CONSTRAINT FK_PriceListItems_PriceList REFERENCES crm.PriceLists(Id) ON DELETE CASCADE,
    ProductId   BIGINT NOT NULL CONSTRAINT FK_PriceListItems_Product REFERENCES crm.Products(Id),
    ModuleId    BIGINT NULL CONSTRAINT FK_PriceListItems_Module REFERENCES crm.ProductModules(Id),
    ItemType    VARCHAR(30) NOT NULL
                CONSTRAINT CK_PriceListItems_Type CHECK (ItemType IN ('LICENSE','IMPLEMENTATION','CUSTOMIZATION','INTEGRATION','TRAINING','MAINTENANCE','UPGRADE','HOSTING','OTHER')),
    Unit        NVARCHAR(50) NOT NULL,
    UnitPrice   DECIMAL(18,2) NOT NULL CONSTRAINT CK_PriceListItems_Price CHECK (UnitPrice >= 0),
    Note        NVARCHAR(500) NULL
);
CREATE INDEX IX_PriceListItems_Product ON crm.PriceListItems(PriceListId, ProductId);

CREATE TABLE crm.Customers (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_Customers PRIMARY KEY,
    Code             AS CONCAT('KH', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    Name             NVARCHAR(300) NOT NULL,
    NormalizedName   NVARCHAR(300) NOT NULL,
    TaxCode          VARCHAR(20) NULL,
    Industry         NVARCHAR(150) NULL,
    CompanySize      VARCHAR(20) NULL,     -- 1-10, 11-50, 51-200, 201-500, 501-1000, 1000+
    EmployeeCount    INT NULL,
    Website          NVARCHAR(300) NULL,
    WebsiteDomain    VARCHAR(200) NULL,
    Phone            VARCHAR(30) NULL,
    NormalizedPhone  VARCHAR(20) NULL,
    Email            NVARCHAR(256) NULL,
    Address          NVARCHAR(500) NULL,
    Province         NVARCHAR(100) NULL,
    Country          CHAR(2) NOT NULL CONSTRAINT DF_Customers_Country DEFAULT 'VN',
    LegalRepresentative NVARCHAR(200) NULL,
    Status           VARCHAR(20) NOT NULL CONSTRAINT DF_Customers_Status DEFAULT 'PROSPECT'
                     CONSTRAINT CK_Customers_Status CHECK (Status IN ('PROSPECT','ACTIVE','INACTIVE','CHURNED')),
    OwnerUserId      BIGINT NULL CONSTRAINT FK_Customers_Owner REFERENCES sec.Users(Id),
    Notes            NVARCHAR(MAX) NULL,
    IsDeleted        BIT NOT NULL CONSTRAINT DF_Customers_IsDeleted DEFAULT 0,
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_Customers_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy        BIGINT NULL,
    UpdatedAt        DATETIME2(3) NULL,
    UpdatedBy        BIGINT NULL,
    RowVersion       ROWVERSION
);
CREATE UNIQUE INDEX UX_Customers_TaxCode ON crm.Customers(TaxCode) WHERE TaxCode IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Customers_NormalizedName ON crm.Customers(NormalizedName) WHERE IsDeleted = 0;
CREATE INDEX IX_Customers_Domain ON crm.Customers(WebsiteDomain) WHERE WebsiteDomain IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Customers_Owner ON crm.Customers(OwnerUserId) WHERE IsDeleted = 0;

ALTER TABLE sec.Users ADD CONSTRAINT FK_Users_Customer FOREIGN KEY (CustomerId) REFERENCES crm.Customers(Id);

CREATE TABLE crm.Contacts (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_Contacts PRIMARY KEY,
    CustomerId       BIGINT NULL CONSTRAINT FK_Contacts_Customer REFERENCES crm.Customers(Id),
    FullName         NVARCHAR(200) NOT NULL,
    Title            NVARCHAR(150) NULL,
    ContactRole      VARCHAR(30) NOT NULL CONSTRAINT DF_Contacts_Role DEFAULT 'OTHER'
                     CONSTRAINT CK_Contacts_Role CHECK (ContactRole IN ('REPRESENTATIVE','DECISION_MAKER','IT','BUSINESS','FINANCE','OTHER')),
    Phone            VARCHAR(30) NULL,
    NormalizedPhone  VARCHAR(20) NULL,
    Email            NVARCHAR(256) NULL,
    NormalizedEmail  NVARCHAR(256) NULL,
    IsPrimary        BIT NOT NULL CONSTRAINT DF_Contacts_IsPrimary DEFAULT 0,
    MarketingConsent BIT NOT NULL CONSTRAINT DF_Contacts_Consent DEFAULT 0,
    ConsentAt        DATETIME2(3) NULL,
    ConsentSource    NVARCHAR(200) NULL,
    Notes            NVARCHAR(2000) NULL,
    IsDeleted        BIT NOT NULL CONSTRAINT DF_Contacts_IsDeleted DEFAULT 0,
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_Contacts_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy        BIGINT NULL,
    UpdatedAt        DATETIME2(3) NULL,
    UpdatedBy        BIGINT NULL,
    RowVersion       ROWVERSION
);
CREATE INDEX IX_Contacts_Customer ON crm.Contacts(CustomerId) WHERE IsDeleted = 0;
CREATE INDEX IX_Contacts_Phone ON crm.Contacts(NormalizedPhone) WHERE NormalizedPhone IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Contacts_Email ON crm.Contacts(NormalizedEmail) WHERE NormalizedEmail IS NOT NULL AND IsDeleted = 0;

CREATE TABLE crm.Leads (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_Leads PRIMARY KEY,
    Code               AS CONCAT('LD', RIGHT(CONCAT('0000000', Id), 7)) PERSISTED,
    FullName           NVARCHAR(200) NULL,
    Phone              VARCHAR(30) NULL,
    NormalizedPhone    VARCHAR(20) NULL,
    Email              NVARCHAR(256) NULL,
    NormalizedEmail    NVARCHAR(256) NULL,
    JobTitle           NVARCHAR(150) NULL,
    CompanyName        NVARCHAR(300) NULL,
    NormalizedCompanyName NVARCHAR(300) NULL,
    TaxCode            VARCHAR(20) NULL,
    Industry           NVARCHAR(150) NULL,
    CompanySize        VARCHAR(20) NULL,
    EmployeeCount      INT NULL,
    Address            NVARCHAR(500) NULL,
    Province           NVARCHAR(100) NULL,
    Website            NVARCHAR(300) NULL,
    ProductLine        VARCHAR(30) NULL,
    ProductId          BIGINT NULL CONSTRAINT FK_Leads_Product REFERENCES crm.Products(Id),
    Needs              NVARCHAR(2000) NULL,
    Message            NVARCHAR(4000) NULL,
    Budget             DECIMAL(18,2) NULL,
    HasDecisionMaker   BIT NULL,
    RequestType        VARCHAR(20) NOT NULL CONSTRAINT DF_Leads_RequestType DEFAULT 'MANUAL'
                       CONSTRAINT CK_Leads_RequestType CHECK (RequestType IN ('LEAD','DEMO','CONTACT','PRICING','TRIAL','SUPPORT','MANUAL','DISCOVERY','IMPORT')),
    SourceChannel      VARCHAR(20) NOT NULL CONSTRAINT DF_Leads_SourceChannel DEFAULT 'MANUAL'
                       CONSTRAINT CK_Leads_SourceChannel CHECK (SourceChannel IN ('WEBSITE','DISCOVERY','MANUAL','IMPORT','REFERRAL','EVENT','OTHER')),
    SourceApplicationId BIGINT NULL,     -- FK added in 0004
    SourceWebsite      VARCHAR(100) NULL,
    LandingPage        NVARCHAR(1000) NULL,
    Referrer           NVARCHAR(1000) NULL,
    UtmSource          NVARCHAR(200) NULL,
    UtmMedium          NVARCHAR(200) NULL,
    UtmCampaign        NVARCHAR(200) NULL,
    UtmContent         NVARCHAR(200) NULL,
    UtmTerm            NVARCHAR(200) NULL,
    MarketingConsent   BIT NOT NULL CONSTRAINT DF_Leads_Consent DEFAULT 0,
    ConsentAt          DATETIME2(3) NULL,
    Status             VARCHAR(20) NOT NULL CONSTRAINT DF_Leads_Status DEFAULT 'NEW'
                       CONSTRAINT CK_Leads_Status CHECK (Status IN ('NEW','CONTACTED','NURTURING','QUALIFIED','UNQUALIFIED','CONVERTED','DUPLICATE')),
    Score              INT NULL CONSTRAINT CK_Leads_Score CHECK (Score BETWEEN 0 AND 100),
    Grade              VARCHAR(10) NULL CONSTRAINT CK_Leads_Grade CHECK (Grade IN ('HOT','WARM','COLD')),
    ScoreReasonsJson   NVARCHAR(MAX) NULL,
    ScoredAt           DATETIME2(3) NULL,
    Priority           VARCHAR(10) NOT NULL CONSTRAINT DF_Leads_Priority DEFAULT 'MEDIUM'
                       CONSTRAINT CK_Leads_Priority CHECK (Priority IN ('HIGH','MEDIUM','LOW')),
    OwnerUserId        BIGINT NULL CONSTRAINT FK_Leads_Owner REFERENCES sec.Users(Id),
    AssignedAt         DATETIME2(3) NULL,
    CustomerId         BIGINT NULL CONSTRAINT FK_Leads_Customer REFERENCES crm.Customers(Id),
    ContactId          BIGINT NULL CONSTRAINT FK_Leads_Contact REFERENCES crm.Contacts(Id),
    DuplicateOfLeadId  BIGINT NULL CONSTRAINT FK_Leads_DuplicateOf REFERENCES crm.Leads(Id),
    ConvertedOpportunityId BIGINT NULL,  -- FK added below
    ConvertedAt        DATETIME2(3) NULL,
    UnqualifiedReason  NVARCHAR(500) NULL,
    LastActivityAt     DATETIME2(3) NULL,
    RegisteredAt       DATETIME2(3) NOT NULL CONSTRAINT DF_Leads_RegisteredAt DEFAULT SYSUTCDATETIME(),
    ExternalRef        NVARCHAR(200) NULL,
    IsDeleted          BIT NOT NULL CONSTRAINT DF_Leads_IsDeleted DEFAULT 0,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_Leads_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION
);
CREATE INDEX IX_Leads_Phone ON crm.Leads(NormalizedPhone) WHERE NormalizedPhone IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Leads_Email ON crm.Leads(NormalizedEmail) WHERE NormalizedEmail IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Leads_TaxCode ON crm.Leads(TaxCode) WHERE TaxCode IS NOT NULL AND IsDeleted = 0;
CREATE INDEX IX_Leads_Status ON crm.Leads(Status, CreatedAt DESC) WHERE IsDeleted = 0;
CREATE INDEX IX_Leads_Owner ON crm.Leads(OwnerUserId, Status) WHERE IsDeleted = 0;
CREATE INDEX IX_Leads_Source ON crm.Leads(SourceWebsite, CreatedAt) WHERE IsDeleted = 0;

CREATE TABLE crm.Opportunities (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_Opportunities PRIMARY KEY,
    Code              AS CONCAT('OP', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    Name              NVARCHAR(300) NOT NULL,
    CustomerId        BIGINT NOT NULL CONSTRAINT FK_Opportunities_Customer REFERENCES crm.Customers(Id),
    ContactId         BIGINT NULL CONSTRAINT FK_Opportunities_Contact REFERENCES crm.Contacts(Id),
    LeadId            BIGINT NULL CONSTRAINT FK_Opportunities_Lead REFERENCES crm.Leads(Id),
    ProductId         BIGINT NULL CONSTRAINT FK_Opportunities_Product REFERENCES crm.Products(Id),
    Stage             VARCHAR(30) NOT NULL CONSTRAINT DF_Opportunities_Stage DEFAULT 'NEW'
                      CONSTRAINT CK_Opportunities_Stage CHECK (Stage IN ('NEW','CONTACTED','DISCOVERY','NEEDS_IDENTIFIED','CONSULTED','DEMO','QUOTING','QUOTE_SENT','NEGOTIATION','AWAITING_SIGNATURE','WON','LOST')),
    EstimatedValue    DECIMAL(18,2) NOT NULL CONSTRAINT DF_Opportunities_Value DEFAULT 0,
    Currency          CHAR(3) NOT NULL CONSTRAINT DF_Opportunities_Currency DEFAULT 'VND',
    Probability       TINYINT NOT NULL CONSTRAINT DF_Opportunities_Prob DEFAULT 10 CONSTRAINT CK_Opportunities_Prob CHECK (Probability <= 100),
    ExpectedCloseDate DATE NULL,
    OwnerUserId       BIGINT NULL CONSTRAINT FK_Opportunities_Owner REFERENCES sec.Users(Id),
    Needs             NVARCHAR(4000) NULL,
    Competitors       NVARCHAR(1000) NULL,
    WinLossReason     NVARCHAR(1000) NULL,
    ClosedAt          DATETIME2(3) NULL,
    LastActivityAt    DATETIME2(3) NULL,
    IsDeleted         BIT NOT NULL CONSTRAINT DF_Opportunities_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_Opportunities_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION
);
CREATE INDEX IX_Opportunities_Stage ON crm.Opportunities(Stage, OwnerUserId) WHERE IsDeleted = 0;
CREATE INDEX IX_Opportunities_Customer ON crm.Opportunities(CustomerId) WHERE IsDeleted = 0;

ALTER TABLE crm.Leads ADD CONSTRAINT FK_Leads_ConvertedOpportunity FOREIGN KEY (ConvertedOpportunityId) REFERENCES crm.Opportunities(Id);

CREATE TABLE crm.OpportunityStageHistory (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_OpportunityStageHistory PRIMARY KEY,
    OpportunityId BIGINT NOT NULL CONSTRAINT FK_OppStageHistory_Opp REFERENCES crm.Opportunities(Id),
    FromStage     VARCHAR(30) NULL,
    ToStage       VARCHAR(30) NOT NULL,
    Note          NVARCHAR(1000) NULL,
    ChangedBy     BIGINT NULL,
    ChangedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_OppStageHistory_ChangedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_OppStageHistory_Opp ON crm.OpportunityStageHistory(OpportunityId, ChangedAt);

-- Unified interaction log for leads, customers, contacts, opportunities
CREATE TABLE crm.Activities (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_Activities PRIMARY KEY,
    EntityType      VARCHAR(30) NOT NULL CONSTRAINT CK_Activities_Entity CHECK (EntityType IN ('LEAD','CUSTOMER','CONTACT','OPPORTUNITY','QUOTATION','CONTRACT')),
    EntityId        BIGINT NOT NULL,
    CustomerId      BIGINT NULL CONSTRAINT FK_Activities_Customer REFERENCES crm.Customers(Id),
    ActivityType    VARCHAR(20) NOT NULL
                    CONSTRAINT CK_Activities_Type CHECK (ActivityType IN ('CALL','EMAIL','MEETING','DEMO','CONSULT','DOCUMENT','QUOTE','FOLLOWUP','NOTE','SMS','ZALO','SYSTEM')),
    Subject         NVARCHAR(300) NOT NULL,
    Content         NVARCHAR(MAX) NULL,
    Outcome         NVARCHAR(1000) NULL,
    ActivityAt      DATETIME2(3) NOT NULL,
    DurationMinutes INT NULL,
    UserId          BIGINT NULL CONSTRAINT FK_Activities_User REFERENCES sec.Users(Id),
    IsDeleted       BIT NOT NULL CONSTRAINT DF_Activities_IsDeleted DEFAULT 0,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_Activities_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy       BIGINT NULL
);
CREATE INDEX IX_Activities_Entity ON crm.Activities(EntityType, EntityId, ActivityAt DESC) WHERE IsDeleted = 0;
CREATE INDEX IX_Activities_Customer ON crm.Activities(CustomerId, ActivityAt DESC) WHERE IsDeleted = 0;

CREATE TABLE crm.Tasks (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_Tasks PRIMARY KEY,
    Title          NVARCHAR(300) NOT NULL,
    Description    NVARCHAR(4000) NULL,
    TaskType       VARCHAR(30) NOT NULL CONSTRAINT DF_Tasks_Type DEFAULT 'GENERAL',
    EntityType     VARCHAR(30) NULL,
    EntityId       BIGINT NULL,
    AssigneeUserId BIGINT NULL CONSTRAINT FK_Tasks_Assignee REFERENCES sec.Users(Id),
    DueAt          DATETIME2(3) NULL,
    Priority       VARCHAR(10) NOT NULL CONSTRAINT DF_Tasks_Priority DEFAULT 'MEDIUM'
                   CONSTRAINT CK_Tasks_Priority CHECK (Priority IN ('HIGH','MEDIUM','LOW')),
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_Tasks_Status DEFAULT 'OPEN'
                   CONSTRAINT CK_Tasks_Status CHECK (Status IN ('OPEN','IN_PROGRESS','DONE','CANCELLED')),
    CompletedAt    DATETIME2(3) NULL,
    SourceKey      VARCHAR(200) NULL,       -- idempotency key used by automation to avoid duplicates
    IsDeleted      BIT NOT NULL CONSTRAINT DF_Tasks_IsDeleted DEFAULT 0,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_Tasks_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL,
    UpdatedAt      DATETIME2(3) NULL,
    UpdatedBy      BIGINT NULL,
    RowVersion     ROWVERSION
);
CREATE UNIQUE INDEX UX_Tasks_SourceKey ON crm.Tasks(SourceKey) WHERE SourceKey IS NOT NULL;
CREATE INDEX IX_Tasks_Assignee ON crm.Tasks(AssigneeUserId, Status, DueAt) WHERE IsDeleted = 0;
CREATE INDEX IX_Tasks_Entity ON crm.Tasks(EntityType, EntityId) WHERE IsDeleted = 0;
GO

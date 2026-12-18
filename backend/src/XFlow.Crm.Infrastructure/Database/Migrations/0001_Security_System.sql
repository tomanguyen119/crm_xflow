-- =============================================================
-- 0001 Security & system foundation
-- Schemas: sec (identity/RBAC), core (audit, notifications, files)
-- =============================================================
IF SCHEMA_ID('sec') IS NULL EXEC('CREATE SCHEMA sec');
IF SCHEMA_ID('core') IS NULL EXEC('CREATE SCHEMA core');
IF SCHEMA_ID('crm') IS NULL EXEC('CREATE SCHEMA crm');
IF SCHEMA_ID('sales') IS NULL EXEC('CREATE SCHEMA sales');
IF SCHEMA_ID('intg') IS NULL EXEC('CREATE SCHEMA intg');
IF SCHEMA_ID('wf') IS NULL EXEC('CREATE SCHEMA wf');
IF SCHEMA_ID('mkt') IS NULL EXEC('CREATE SCHEMA mkt');
GO

CREATE TABLE sec.Departments (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_Departments PRIMARY KEY,
    Code         VARCHAR(50)    NOT NULL,
    Name         NVARCHAR(200)  NOT NULL,
    ParentId     BIGINT NULL CONSTRAINT FK_Departments_Parent REFERENCES sec.Departments(Id),
    ManagerUserId BIGINT NULL,
    IsDeleted    BIT NOT NULL CONSTRAINT DF_Departments_IsDeleted DEFAULT 0,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_Departments_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy    BIGINT NULL,
    UpdatedAt    DATETIME2(3) NULL,
    UpdatedBy    BIGINT NULL,
    RowVersion   ROWVERSION
);
CREATE UNIQUE INDEX UX_Departments_Code ON sec.Departments(Code) WHERE IsDeleted = 0;

CREATE TABLE sec.Users (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_Users PRIMARY KEY,
    Email            NVARCHAR(256) NOT NULL,
    NormalizedEmail  NVARCHAR(256) NOT NULL,
    FullName         NVARCHAR(200) NOT NULL,
    Phone            VARCHAR(30) NULL,
    PasswordHash     NVARCHAR(500) NOT NULL,
    SecurityStamp    UNIQUEIDENTIFIER NOT NULL CONSTRAINT DF_Users_SecurityStamp DEFAULT NEWID(),
    UserType         VARCHAR(20) NOT NULL CONSTRAINT DF_Users_UserType DEFAULT 'STAFF'
                     CONSTRAINT CK_Users_UserType CHECK (UserType IN ('STAFF','CUSTOMER')),
    CustomerId       BIGINT NULL,          -- for CUSTOMER users (portal); FK added in 0002
    DepartmentId     BIGINT NULL CONSTRAINT FK_Users_Department REFERENCES sec.Departments(Id),
    Title            NVARCHAR(150) NULL,
    PreferredLanguage VARCHAR(5) NOT NULL CONSTRAINT DF_Users_Lang DEFAULT 'vi',
    IsActive         BIT NOT NULL CONSTRAINT DF_Users_IsActive DEFAULT 1,
    TwoFactorEnabled BIT NOT NULL CONSTRAINT DF_Users_2FA DEFAULT 0,
    TwoFactorSecretEnc NVARCHAR(500) NULL,
    FailedLoginCount INT NOT NULL CONSTRAINT DF_Users_Failed DEFAULT 0,
    LockoutEndAt     DATETIME2(3) NULL,
    LastLoginAt      DATETIME2(3) NULL,
    IsDeleted        BIT NOT NULL CONSTRAINT DF_Users_IsDeleted DEFAULT 0,
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_Users_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy        BIGINT NULL,
    UpdatedAt        DATETIME2(3) NULL,
    UpdatedBy        BIGINT NULL,
    RowVersion       ROWVERSION
);
CREATE UNIQUE INDEX UX_Users_NormalizedEmail ON sec.Users(NormalizedEmail) WHERE IsDeleted = 0;

CREATE TABLE sec.Roles (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_Roles PRIMARY KEY,
    Code        VARCHAR(50) NOT NULL CONSTRAINT UQ_Roles_Code UNIQUE,
    Name        NVARCHAR(150) NOT NULL,
    Description NVARCHAR(500) NULL,
    IsSystem    BIT NOT NULL CONSTRAINT DF_Roles_IsSystem DEFAULT 0,
    -- Data scope: ALL = every record, DEPARTMENT = records owned by users of same department, OWN = only owned records
    DataScope   VARCHAR(20) NOT NULL CONSTRAINT DF_Roles_DataScope DEFAULT 'OWN'
                CONSTRAINT CK_Roles_DataScope CHECK (DataScope IN ('ALL','DEPARTMENT','OWN','CUSTOMER')),
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_Roles_CreatedAt DEFAULT SYSUTCDATETIME(),
    UpdatedAt   DATETIME2(3) NULL
);

CREATE TABLE sec.Permissions (
    Id      BIGINT IDENTITY(1,1) CONSTRAINT PK_Permissions PRIMARY KEY,
    Code    VARCHAR(100) NOT NULL CONSTRAINT UQ_Permissions_Code UNIQUE,
    Module  VARCHAR(50) NOT NULL,
    Name    NVARCHAR(200) NOT NULL
);

CREATE TABLE sec.RolePermissions (
    RoleId       BIGINT NOT NULL CONSTRAINT FK_RolePermissions_Role REFERENCES sec.Roles(Id) ON DELETE CASCADE,
    PermissionId BIGINT NOT NULL CONSTRAINT FK_RolePermissions_Permission REFERENCES sec.Permissions(Id) ON DELETE CASCADE,
    CONSTRAINT PK_RolePermissions PRIMARY KEY (RoleId, PermissionId)
);

CREATE TABLE sec.UserRoles (
    UserId BIGINT NOT NULL CONSTRAINT FK_UserRoles_User REFERENCES sec.Users(Id) ON DELETE CASCADE,
    RoleId BIGINT NOT NULL CONSTRAINT FK_UserRoles_Role REFERENCES sec.Roles(Id) ON DELETE CASCADE,
    CONSTRAINT PK_UserRoles PRIMARY KEY (UserId, RoleId)
);

CREATE TABLE sec.RefreshTokens (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_RefreshTokens PRIMARY KEY,
    UserId      BIGINT NOT NULL CONSTRAINT FK_RefreshTokens_User REFERENCES sec.Users(Id) ON DELETE CASCADE,
    TokenHash   CHAR(64) NOT NULL,
    ExpiresAt   DATETIME2(3) NOT NULL,
    RevokedAt   DATETIME2(3) NULL,
    ReplacedByHash CHAR(64) NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_RefreshTokens_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedByIp VARCHAR(64) NULL,
    UserAgent   NVARCHAR(300) NULL
);
CREATE UNIQUE INDEX UX_RefreshTokens_Hash ON sec.RefreshTokens(TokenHash);
CREATE INDEX IX_RefreshTokens_User ON sec.RefreshTokens(UserId, RevokedAt);

-- Skill matrix (used by assignment for sales by product line and later by project staffing)
CREATE TABLE sec.EmployeeSkills (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_EmployeeSkills PRIMARY KEY,
    UserId      BIGINT NOT NULL CONSTRAINT FK_EmployeeSkills_User REFERENCES sec.Users(Id) ON DELETE CASCADE,
    SkillCode   VARCHAR(50) NOT NULL,        -- e.g. HRM, PAYROLL, CONBASE, LANDCORE, SALES_HRONLINE ...
    Level       TINYINT NOT NULL CONSTRAINT DF_EmployeeSkills_Level DEFAULT 3 CONSTRAINT CK_EmployeeSkills_Level CHECK (Level BETWEEN 1 AND 5),
    YearsOfExperience DECIMAL(4,1) NULL,
    Note        NVARCHAR(500) NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_EmployeeSkills_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_EmployeeSkills UNIQUE (UserId, SkillCode)
);

CREATE TABLE core.AuditLogs (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_AuditLogs PRIMARY KEY,
    UserId        BIGINT NULL,
    ActorType     VARCHAR(20) NOT NULL CONSTRAINT DF_AuditLogs_ActorType DEFAULT 'USER', -- USER, INTEGRATION, SYSTEM, AUTOMATION
    ActorName     NVARCHAR(200) NULL,
    Action        VARCHAR(60) NOT NULL,
    EntityType    VARCHAR(60) NOT NULL,
    EntityId      BIGINT NULL,
    OldValues     NVARCHAR(MAX) NULL,
    NewValues     NVARCHAR(MAX) NULL,
    IpAddress     VARCHAR(64) NULL,
    CorrelationId VARCHAR(64) NULL,
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_AuditLogs_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_AuditLogs_Entity ON core.AuditLogs(EntityType, EntityId);
CREATE INDEX IX_AuditLogs_CreatedAt ON core.AuditLogs(CreatedAt DESC);

CREATE TABLE core.Notifications (
    Id        BIGINT IDENTITY(1,1) CONSTRAINT PK_Notifications PRIMARY KEY,
    UserId    BIGINT NOT NULL CONSTRAINT FK_Notifications_User REFERENCES sec.Users(Id) ON DELETE CASCADE,
    Type      VARCHAR(50) NOT NULL,
    Title     NVARCHAR(300) NOT NULL,
    Body      NVARCHAR(2000) NULL,
    Link      NVARCHAR(500) NULL,
    EntityType VARCHAR(60) NULL,
    EntityId  BIGINT NULL,
    IsRead    BIT NOT NULL CONSTRAINT DF_Notifications_IsRead DEFAULT 0,
    ReadAt    DATETIME2(3) NULL,
    CreatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_Notifications_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_Notifications_User ON core.Notifications(UserId, IsRead, CreatedAt DESC);

CREATE TABLE core.Files (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_Files PRIMARY KEY,
    EntityType  VARCHAR(60) NOT NULL,
    EntityId    BIGINT NOT NULL,
    Category    VARCHAR(50) NULL,
    FileName    NVARCHAR(260) NOT NULL,
    ContentType VARCHAR(150) NOT NULL,
    SizeBytes   BIGINT NOT NULL,
    Sha256      CHAR(64) NOT NULL,
    StorageKey  NVARCHAR(500) NOT NULL,
    ScanStatus  VARCHAR(20) NOT NULL CONSTRAINT DF_Files_ScanStatus DEFAULT 'PENDING'
                CONSTRAINT CK_Files_ScanStatus CHECK (ScanStatus IN ('PENDING','CLEAN','INFECTED','SKIPPED','ERROR')),
    VersionNo   INT NOT NULL CONSTRAINT DF_Files_Version DEFAULT 1,
    PreviousFileId BIGINT NULL CONSTRAINT FK_Files_Previous REFERENCES core.Files(Id),
    IsCustomerVisible BIT NOT NULL CONSTRAINT DF_Files_CustomerVisible DEFAULT 0,
    IsDeleted   BIT NOT NULL CONSTRAINT DF_Files_IsDeleted DEFAULT 0,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_Files_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL
);
CREATE INDEX IX_Files_Entity ON core.Files(EntityType, EntityId) WHERE IsDeleted = 0;

-- Encrypted provider/system settings (SMTP, Zalo OA, SMS, AI, payment...)
CREATE TABLE core.Settings (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_Settings PRIMARY KEY,
    [Key]       VARCHAR(100) NOT NULL CONSTRAINT UQ_Settings_Key UNIQUE,
    ValueJson   NVARCHAR(MAX) NOT NULL,     -- secrets inside are encrypted by the application
    IsSecret    BIT NOT NULL CONSTRAINT DF_Settings_IsSecret DEFAULT 0,
    UpdatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_Settings_UpdatedAt DEFAULT SYSUTCDATETIME(),
    UpdatedBy   BIGINT NULL
);
GO

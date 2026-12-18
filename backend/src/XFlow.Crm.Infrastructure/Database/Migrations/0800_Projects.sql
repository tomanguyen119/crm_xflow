-- =============================================================
-- 0800 Customer project management (software deployment)
--      projects, phases, WBS tasks, dependencies, members, milestones,
--      checklist templates per product, comments, customer approvals
-- =============================================================
IF SCHEMA_ID('prj') IS NULL EXEC('CREATE SCHEMA prj');
GO

CREATE TABLE prj.ChecklistTemplates (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_ChecklistTemplates PRIMARY KEY,
    Code        VARCHAR(50) NOT NULL CONSTRAINT UQ_ChecklistTemplates_Code UNIQUE,
    Name        NVARCHAR(200) NOT NULL,
    ProductLine VARCHAR(30) NOT NULL,
    IsActive    BIT NOT NULL CONSTRAINT DF_ChecklistTemplates_IsActive DEFAULT 1,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ChecklistTemplates_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    UpdatedAt   DATETIME2(3) NULL,
    UpdatedBy   BIGINT NULL
);

CREATE TABLE prj.ChecklistTemplateItems (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_ChecklistTemplateItems PRIMARY KEY,
    TemplateId    BIGINT NOT NULL CONSTRAINT FK_ChecklistTemplateItems_Template REFERENCES prj.ChecklistTemplates(Id) ON DELETE CASCADE,
    SortOrder     INT NOT NULL,
    PhaseCode     VARCHAR(30) NOT NULL,
    Title         NVARCHAR(300) NOT NULL,
    SkillCode     VARCHAR(50) NULL,
    DurationDays  INT NOT NULL CONSTRAINT DF_ChecklistTemplateItems_Duration DEFAULT 1 CONSTRAINT CK_ChecklistTemplateItems_Duration CHECK (DurationDays > 0),
    IsMilestone   BIT NOT NULL CONSTRAINT DF_ChecklistTemplateItems_Milestone DEFAULT 0,
    RequiresCustomerApproval BIT NOT NULL CONSTRAINT DF_ChecklistTemplateItems_Approval DEFAULT 0,
    ApprovalType  VARCHAR(30) NULL,
    IsCustomerVisible BIT NOT NULL CONSTRAINT DF_ChecklistTemplateItems_Visible DEFAULT 1
);

CREATE TABLE prj.Projects (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_Projects PRIMARY KEY,
    Code             AS CONCAT('DA', RIGHT(CONCAT('000000', Id), 6)) PERSISTED,
    Name             NVARCHAR(300) NOT NULL,
    CustomerId       BIGINT NOT NULL CONSTRAINT FK_Projects_Customer REFERENCES crm.Customers(Id),
    ContractId       BIGINT NULL CONSTRAINT FK_Projects_Contract REFERENCES sales.Contracts(Id),
    ProductId        BIGINT NULL CONSTRAINT FK_Projects_Product REFERENCES crm.Products(Id),
    ProductLine      VARCHAR(30) NULL,
    Scope            NVARCHAR(MAX) NULL,
    Status           VARCHAR(30) NOT NULL CONSTRAINT DF_Projects_Status DEFAULT 'PENDING'
                     CONSTRAINT CK_Projects_Status CHECK (Status IN ('PENDING','KICKOFF','SURVEY','BUSINESS_ANALYSIS','SOLUTION_DESIGN','CONFIGURATION',
                        'CUSTOM_DEVELOPMENT','INTEGRATION','DATA_MIGRATION','TESTING','TRAINING','UAT','ACCEPTANCE','GO_LIVE','WARRANTY','COMPLETED','ON_HOLD','CANCELLED')),
    StartDate        DATE NULL,
    PlannedEndDate   DATE NULL,
    ActualEndDate    DATE NULL,
    BaselineSetAt    DATETIME2(3) NULL,
    ProjectManagerId BIGINT NULL CONSTRAINT FK_Projects_PM REFERENCES sec.Users(Id),
    Budget           DECIMAL(18,2) NULL,
    ProgressPercent  DECIMAL(5,2) NOT NULL CONSTRAINT DF_Projects_Progress DEFAULT 0,
    HealthStatus     VARCHAR(10) NOT NULL CONSTRAINT DF_Projects_Health DEFAULT 'GREEN' CONSTRAINT CK_Projects_Health CHECK (HealthStatus IN ('GREEN','AMBER','RED')),
    CustomerSummary  NVARCHAR(2000) NULL,     -- text shown on the customer portal
    IsDeleted        BIT NOT NULL CONSTRAINT DF_Projects_IsDeleted DEFAULT 0,
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_Projects_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy        BIGINT NULL,
    UpdatedAt        DATETIME2(3) NULL,
    UpdatedBy        BIGINT NULL,
    RowVersion       ROWVERSION
);
CREATE INDEX IX_Projects_Customer ON prj.Projects(CustomerId) WHERE IsDeleted = 0;
CREATE INDEX IX_Projects_PM ON prj.Projects(ProjectManagerId, Status) WHERE IsDeleted = 0;
-- one auto-created deployment project per contract (manual extra projects allowed via IsDeleted / different contract)
CREATE UNIQUE INDEX UX_Projects_ContractAuto ON prj.Projects(ContractId) WHERE ContractId IS NOT NULL AND IsDeleted = 0;

CREATE TABLE prj.ProjectMembers (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectMembers PRIMARY KEY,
    ProjectId  BIGINT NOT NULL CONSTRAINT FK_ProjectMembers_Project REFERENCES prj.Projects(Id) ON DELETE CASCADE,
    UserId     BIGINT NOT NULL CONSTRAINT FK_ProjectMembers_User REFERENCES sec.Users(Id),
    ProjectRole VARCHAR(30) NOT NULL CONSTRAINT CK_ProjectMembers_Role CHECK (ProjectRole IN ('PM','CONSULTANT','DEVELOPER','TESTER','TRAINER','DBA','INTEGRATION','DEVOPS','CUSTOMER','OBSERVER')),
    AllocationPercent INT NOT NULL CONSTRAINT DF_ProjectMembers_Alloc DEFAULT 100 CONSTRAINT CK_ProjectMembers_Alloc CHECK (AllocationPercent BETWEEN 0 AND 100),
    CreatedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectMembers_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_ProjectMembers UNIQUE (ProjectId, UserId)
);

CREATE TABLE prj.ProjectPhases (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectPhases PRIMARY KEY,
    ProjectId   BIGINT NOT NULL CONSTRAINT FK_ProjectPhases_Project REFERENCES prj.Projects(Id) ON DELETE CASCADE,
    Code        VARCHAR(30) NOT NULL,
    Name        NVARCHAR(200) NOT NULL,
    SortOrder   INT NOT NULL,
    CONSTRAINT UQ_ProjectPhases UNIQUE (ProjectId, Code)
);

CREATE TABLE prj.ProjectTasks (
    Id                 BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectTasks PRIMARY KEY,
    ProjectId          BIGINT NOT NULL CONSTRAINT FK_ProjectTasks_Project REFERENCES prj.Projects(Id),
    PhaseId            BIGINT NULL CONSTRAINT FK_ProjectTasks_Phase REFERENCES prj.ProjectPhases(Id),
    ParentTaskId       BIGINT NULL CONSTRAINT FK_ProjectTasks_Parent REFERENCES prj.ProjectTasks(Id),
    WbsCode            VARCHAR(30) NULL,
    SortOrder          INT NOT NULL CONSTRAINT DF_ProjectTasks_Sort DEFAULT 0,
    Title              NVARCHAR(300) NOT NULL,
    Description        NVARCHAR(MAX) NULL,
    SkillCode          VARCHAR(50) NULL,
    AssigneeUserId     BIGINT NULL CONSTRAINT FK_ProjectTasks_Assignee REFERENCES sec.Users(Id),
    ReviewerUserId     BIGINT NULL CONSTRAINT FK_ProjectTasks_Reviewer REFERENCES sec.Users(Id),
    ApproverUserId     BIGINT NULL CONSTRAINT FK_ProjectTasks_Approver REFERENCES sec.Users(Id),
    CollaboratorIdsCsv VARCHAR(500) NULL,
    StartDate          DATE NULL,
    DueDate            DATE NULL,
    BaselineStartDate  DATE NULL,
    BaselineDueDate    DATE NULL,
    ActualStartDate    DATE NULL,
    ActualEndDate      DATE NULL,
    Priority           VARCHAR(10) NOT NULL CONSTRAINT DF_ProjectTasks_Priority DEFAULT 'MEDIUM' CONSTRAINT CK_ProjectTasks_Priority CHECK (Priority IN ('HIGH','MEDIUM','LOW')),
    Status             VARCHAR(20) NOT NULL CONSTRAINT DF_ProjectTasks_Status DEFAULT 'TODO'
                       CONSTRAINT CK_ProjectTasks_Status CHECK (Status IN ('TODO','IN_PROGRESS','WAITING_CUSTOMER','IN_REVIEW','DONE','CANCELLED')),
    ProgressPercent    INT NOT NULL CONSTRAINT DF_ProjectTasks_Progress DEFAULT 0 CONSTRAINT CK_ProjectTasks_Progress CHECK (ProgressPercent BETWEEN 0 AND 100),
    IsMilestone        BIT NOT NULL CONSTRAINT DF_ProjectTasks_Milestone DEFAULT 0,
    IsCustomerVisible  BIT NOT NULL CONSTRAINT DF_ProjectTasks_Visible DEFAULT 1,
    RequiresCustomerApproval BIT NOT NULL CONSTRAINT DF_ProjectTasks_ReqApproval DEFAULT 0,
    ApprovalType       VARCHAR(30) NULL,
    ChecklistJson      NVARCHAR(MAX) NULL,      -- [{text, done}]
    InternalNote       NVARCHAR(MAX) NULL,      -- never exposed on the portal
    IsDeleted          BIT NOT NULL CONSTRAINT DF_ProjectTasks_IsDeleted DEFAULT 0,
    CreatedAt          DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectTasks_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy          BIGINT NULL,
    UpdatedAt          DATETIME2(3) NULL,
    UpdatedBy          BIGINT NULL,
    RowVersion         ROWVERSION,
    CONSTRAINT CK_ProjectTasks_Dates CHECK (DueDate IS NULL OR StartDate IS NULL OR DueDate >= StartDate)
);
CREATE INDEX IX_ProjectTasks_Project ON prj.ProjectTasks(ProjectId, SortOrder) WHERE IsDeleted = 0;
CREATE INDEX IX_ProjectTasks_Assignee ON prj.ProjectTasks(AssigneeUserId, Status) WHERE IsDeleted = 0;

CREATE TABLE prj.ProjectTaskDependencies (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectTaskDependencies PRIMARY KEY,
    PredecessorId  BIGINT NOT NULL CONSTRAINT FK_TaskDeps_Pred REFERENCES prj.ProjectTasks(Id),
    SuccessorId    BIGINT NOT NULL CONSTRAINT FK_TaskDeps_Succ REFERENCES prj.ProjectTasks(Id),
    DependencyType VARCHAR(2) NOT NULL CONSTRAINT DF_TaskDeps_Type DEFAULT 'FS' CONSTRAINT CK_TaskDeps_Type CHECK (DependencyType IN ('FS','SS','FF','SF')),
    LagDays        INT NOT NULL CONSTRAINT DF_TaskDeps_Lag DEFAULT 0,
    CONSTRAINT UQ_TaskDeps UNIQUE (PredecessorId, SuccessorId),
    CONSTRAINT CK_TaskDeps_Self CHECK (PredecessorId <> SuccessorId)
);

-- Comments / conversation on projects and tasks (internal or shared with the customer)
CREATE TABLE prj.ProjectComments (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectComments PRIMARY KEY,
    ProjectId   BIGINT NOT NULL CONSTRAINT FK_ProjectComments_Project REFERENCES prj.Projects(Id),
    TaskId      BIGINT NULL CONSTRAINT FK_ProjectComments_Task REFERENCES prj.ProjectTasks(Id),
    ParentId    BIGINT NULL CONSTRAINT FK_ProjectComments_Parent REFERENCES prj.ProjectComments(Id),
    AuthorUserId BIGINT NOT NULL CONSTRAINT FK_ProjectComments_Author REFERENCES sec.Users(Id),
    Body        NVARCHAR(MAX) NOT NULL,
    IsInternal  BIT NOT NULL CONSTRAINT DF_ProjectComments_Internal DEFAULT 0,
    MentionUserIdsCsv VARCHAR(500) NULL,
    IsDeleted   BIT NOT NULL CONSTRAINT DF_ProjectComments_IsDeleted DEFAULT 0,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectComments_CreatedAt DEFAULT SYSUTCDATETIME(),
    EditedAt    DATETIME2(3) NULL
);
CREATE INDEX IX_ProjectComments_Project ON prj.ProjectComments(ProjectId, CreatedAt DESC) WHERE IsDeleted = 0;

-- Customer confirmations (survey done, BRD, configuration, test, training, UAT, acceptance, handover)
CREATE TABLE prj.ProjectApprovals (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectApprovals PRIMARY KEY,
    ProjectId     BIGINT NOT NULL CONSTRAINT FK_ProjectApprovals_Project REFERENCES prj.Projects(Id),
    TaskId        BIGINT NULL CONSTRAINT FK_ProjectApprovals_Task REFERENCES prj.ProjectTasks(Id),
    ApprovalType  VARCHAR(30) NOT NULL CONSTRAINT CK_ProjectApprovals_Type CHECK (ApprovalType IN ('SURVEY','BUSINESS_DOCUMENT','CONFIGURATION','TEST_RESULT','TRAINING','UAT','ACCEPTANCE','HANDOVER','OTHER')),
    Title         NVARCHAR(300) NOT NULL,
    Content       NVARCHAR(MAX) NULL,
    FileId        BIGINT NULL CONSTRAINT FK_ProjectApprovals_File REFERENCES core.Files(Id),
    FileVersionNo INT NULL,
    Status        VARCHAR(20) NOT NULL CONSTRAINT DF_ProjectApprovals_Status DEFAULT 'PENDING'
                  CONSTRAINT CK_ProjectApprovals_Status CHECK (Status IN ('PENDING','APPROVED','REJECTED','CANCELLED')),
    RequestedBy   BIGINT NOT NULL CONSTRAINT FK_ProjectApprovals_RequestedBy REFERENCES sec.Users(Id),
    RequestedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectApprovals_RequestedAt DEFAULT SYSUTCDATETIME(),
    RespondedBy   BIGINT NULL CONSTRAINT FK_ProjectApprovals_RespondedBy REFERENCES sec.Users(Id),
    RespondedAt   DATETIME2(3) NULL,
    ResponseNote  NVARCHAR(2000) NULL,
    ResponseIp    VARCHAR(64) NULL,
    ContentHash   CHAR(64) NULL          -- SHA-256 of title+content+file hash at request time (evidence of what was approved)
);
CREATE INDEX IX_ProjectApprovals_Project ON prj.ProjectApprovals(ProjectId, Status);

-- Customer Data Center: data files uploaded by the customer for deployment, reviewed by the delivery team
CREATE TABLE prj.DataSubmissions (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_DataSubmissions PRIMARY KEY,
    ProjectId    BIGINT NOT NULL CONSTRAINT FK_DataSubmissions_Project REFERENCES prj.Projects(Id),
    FileId       BIGINT NOT NULL CONSTRAINT FK_DataSubmissions_File REFERENCES core.Files(Id),
    Category     VARCHAR(30) NOT NULL CONSTRAINT CK_DataSubmissions_Category CHECK (Category IN ('EMPLOYEES','DEPARTMENTS','MATERIALS','PROJECTS','PRODUCTS','CUSTOMERS','FORMS','OTHER')),
    Title        NVARCHAR(300) NOT NULL,
    Note         NVARCHAR(2000) NULL,
    Status       VARCHAR(20) NOT NULL CONSTRAINT DF_DataSubmissions_Status DEFAULT 'SUBMITTED'
                 CONSTRAINT CK_DataSubmissions_Status CHECK (Status IN ('SUBMITTED','IN_REVIEW','NEEDS_INFO','VALID','PROCESSED','REJECTED')),
    ReviewNote   NVARCHAR(2000) NULL,
    ReviewedBy   BIGINT NULL CONSTRAINT FK_DataSubmissions_ReviewedBy REFERENCES sec.Users(Id),
    ReviewedAt   DATETIME2(3) NULL,
    SubmittedBy  BIGINT NOT NULL CONSTRAINT FK_DataSubmissions_SubmittedBy REFERENCES sec.Users(Id),
    SubmittedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_DataSubmissions_SubmittedAt DEFAULT SYSUTCDATETIME(),
    IsDeleted    BIT NOT NULL CONSTRAINT DF_DataSubmissions_IsDeleted DEFAULT 0
);
CREATE INDEX IX_DataSubmissions_Project ON prj.DataSubmissions(ProjectId, Status) WHERE IsDeleted = 0;
GO

-- ------------------- product checklists (configurable) -------------------
DECLARE @t TABLE (Code VARCHAR(50), Name NVARCHAR(200), Line VARCHAR(30));
INSERT INTO @t VALUES ('HRONLINE_STD', N'Triển khai HrOnline tiêu chuẩn', 'HRONLINE'),
                      ('CONBASE_STD',  N'Triển khai ConBase tiêu chuẩn',  'CONBASE'),
                      ('LANDCORE_STD', N'Triển khai LandCore tiêu chuẩn', 'LANDCORE');
INSERT INTO prj.ChecklistTemplates (Code, Name, ProductLine) SELECT Code, Name, Line FROM @t;

DECLARE @items TABLE (Tpl VARCHAR(50), Ord INT, Phase VARCHAR(30), Title NVARCHAR(300), Skill VARCHAR(50), Dur INT, Ms BIT, Appr BIT, ApprType VARCHAR(30));
INSERT INTO @items VALUES
('HRONLINE_STD',1,'SURVEY',N'Khảo sát cơ cấu tổ chức','HRM',2,0,0,NULL),
('HRONLINE_STD',2,'SURVEY',N'Khảo sát danh mục nhân sự','HRM',2,0,0,NULL),
('HRONLINE_STD',3,'SURVEY',N'Khảo sát quy trình tuyển dụng','HRM',1,0,0,NULL),
('HRONLINE_STD',4,'SURVEY',N'Khảo sát chấm công','TIMEKEEPING',2,0,0,NULL),
('HRONLINE_STD',5,'SURVEY',N'Khảo sát tính lương','PAYROLL',3,0,0,NULL),
('HRONLINE_STD',6,'SURVEY',N'Khảo sát bảo hiểm','SOCIAL_INSURANCE',1,0,0,NULL),
('HRONLINE_STD',7,'SURVEY',N'Khảo sát thuế TNCN','PAYROLL',1,1,1,'SURVEY'),
('HRONLINE_STD',8,'DATA_MIGRATION',N'Chuẩn hóa dữ liệu nhân sự','HRM',3,0,0,NULL),
('HRONLINE_STD',9,'DATA_MIGRATION',N'Import dữ liệu','DATABASE',2,0,0,NULL),
('HRONLINE_STD',10,'CONFIGURATION',N'Cấu hình hệ thống','HRM',5,0,1,'CONFIGURATION'),
('HRONLINE_STD',11,'TESTING',N'Kiểm thử','HRM',3,0,1,'TEST_RESULT'),
('HRONLINE_STD',12,'TRAINING',N'Đào tạo','TRAINING',3,0,1,'TRAINING'),
('HRONLINE_STD',13,'UAT',N'UAT','HRM',5,1,1,'UAT'),
('HRONLINE_STD',14,'GO_LIVE',N'Go-live','HRM',1,1,1,'ACCEPTANCE'),
('CONBASE_STD',1,'SURVEY',N'Khảo sát mô hình doanh nghiệp','CONBASE',2,0,0,NULL),
('CONBASE_STD',2,'SURVEY',N'Khảo sát quy trình dự án','CONBASE',2,0,0,NULL),
('CONBASE_STD',3,'SURVEY',N'Khảo sát WBS','CONBASE',1,0,0,NULL),
('CONBASE_STD',4,'SURVEY',N'Khảo sát CBS','CONBASE',1,0,0,NULL),
('CONBASE_STD',5,'SURVEY',N'Khảo sát dự toán','ESTIMATION',2,0,0,NULL),
('CONBASE_STD',6,'SURVEY',N'Khảo sát mua hàng','CONBASE',1,0,0,NULL),
('CONBASE_STD',7,'SURVEY',N'Khảo sát kho','CONBASE',1,0,0,NULL),
('CONBASE_STD',8,'SURVEY',N'Khảo sát vật tư','CONBASE',1,0,0,NULL),
('CONBASE_STD',9,'SURVEY',N'Khảo sát thầu phụ','CONBASE',1,0,0,NULL),
('CONBASE_STD',10,'SURVEY',N'Khảo sát quản lý thi công','CONSTRUCTION',2,1,1,'SURVEY'),
('CONBASE_STD',11,'DATA_MIGRATION',N'Chuẩn hóa dữ liệu','DATABASE',3,0,0,NULL),
('CONBASE_STD',12,'CONFIGURATION',N'Cấu hình hệ thống','CONBASE',5,0,1,'CONFIGURATION'),
('CONBASE_STD',13,'TRAINING',N'Đào tạo','TRAINING',3,0,1,'TRAINING'),
('CONBASE_STD',14,'UAT',N'UAT','CONBASE',5,1,1,'UAT'),
('CONBASE_STD',15,'GO_LIVE',N'Go-live','CONBASE',1,1,1,'ACCEPTANCE'),
('LANDCORE_STD',1,'SURVEY',N'Khảo sát mô hình đầu tư','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',2,'SURVEY',N'Khảo sát dự án bất động sản','LANDCORE',2,0,0,NULL),
('LANDCORE_STD',3,'SURVEY',N'Khảo sát sản phẩm','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',4,'SURVEY',N'Khảo sát giỏ hàng','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',5,'SURVEY',N'Khảo sát bảng giá','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',6,'SURVEY',N'Khảo sát đại lý','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',7,'SURVEY',N'Khảo sát bán hàng','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',8,'SURVEY',N'Khảo sát thanh toán','LANDCORE',1,0,0,NULL),
('LANDCORE_STD',9,'SURVEY',N'Khảo sát bàn giao','LANDCORE',1,1,1,'SURVEY'),
('LANDCORE_STD',10,'DATA_MIGRATION',N'Import dữ liệu','DATABASE',2,0,0,NULL),
('LANDCORE_STD',11,'CONFIGURATION',N'Cấu hình hệ thống','LANDCORE',4,0,1,'CONFIGURATION'),
('LANDCORE_STD',12,'TRAINING',N'Đào tạo','TRAINING',2,0,1,'TRAINING'),
('LANDCORE_STD',13,'UAT',N'UAT','LANDCORE',4,1,1,'UAT'),
('LANDCORE_STD',14,'GO_LIVE',N'Go-live','LANDCORE',1,1,1,'ACCEPTANCE');
INSERT INTO prj.ChecklistTemplateItems (TemplateId, SortOrder, PhaseCode, Title, SkillCode, DurationDays, IsMilestone, RequiresCustomerApproval, ApprovalType)
SELECT t.Id, i.Ord, i.Phase, i.Title, i.Skill, i.Dur, i.Ms, i.Appr, i.ApprType FROM @items i JOIN prj.ChecklistTemplates t ON t.Code = i.Tpl;

-- ------------------- permissions -------------------
INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('projects.view','projects',N'Xem dự án'),('projects.manage','projects',N'Quản lý dự án'),
('projects.tasks.update','projects',N'Cập nhật công việc dự án'),('projects.templates.manage','projects',N'Quản lý checklist triển khai'),
('portal.access','portal',N'Truy cập cổng khách hàng'),('portal.approve','portal',N'Xác nhận/nghiệm thu trên cổng khách hàng');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','projects.%'),('ADMIN','portal.%'),('EXECUTIVE','projects.view'),('SALES_MANAGER','projects.view'),
('PROJECT_MANAGER','projects.%'),('CONSULTANT','projects.view'),('CONSULTANT','projects.tasks.update'),
('DEVELOPER','projects.view'),('DEVELOPER','projects.tasks.update'),('TESTER','projects.view'),('TESTER','projects.tasks.update'),
('SUPPORT','projects.view'),('PRESALES','projects.view'),
('CUSTOMER_ADMIN','portal.%'),('CUSTOMER_USER','portal.access');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

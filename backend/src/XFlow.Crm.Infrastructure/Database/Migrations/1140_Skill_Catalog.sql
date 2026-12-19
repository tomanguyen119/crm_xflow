-- =============================================================
-- 1140 Skill catalog (Skill Matrix, spec PHẦN VII §3)
--  * sec.SkillCatalog: the skills a staff member can hold (code, name, group, product line, active). Seeded with the
--    spec's expertise list (HRM, chấm công, tiền lương, BHXH, ERP xây dựng, dự toán, thi công, bất động sản, CRM,
--    database, API integration, infrastructure, đào tạo) plus the codes the system itself routes on (product-line
--    skills such as HRONLINE, PM, SALES_<line>, SUPPORT_<line>, UAT).
--  * Existing free-text codes (sec.EmployeeSkills, checklist templates, project tasks) that are not in the catalog get a
--    catalog row (group OTHER, name = code) so nothing is lost; then sec.EmployeeSkills.SkillCode references the catalog.
--  * Permissions skills.view / skills.manage (people x skills matrix, catalog administration).
-- =============================================================
CREATE TABLE sec.SkillCatalog (
    Code         VARCHAR(50) NOT NULL CONSTRAINT PK_SkillCatalog PRIMARY KEY,
    Name         NVARCHAR(200) NOT NULL,
    SkillGroup   VARCHAR(20) NOT NULL CONSTRAINT CK_SkillCatalog_Group
                 CHECK (SkillGroup IN ('BUSINESS','PRODUCT','TECHNICAL','SERVICE','MANAGEMENT','SALES','SUPPORT','OTHER')),
    ProductLine  VARCHAR(30) NULL,
    Description  NVARCHAR(500) NULL,
    IsActive     BIT NOT NULL CONSTRAINT DF_SkillCatalog_Active DEFAULT 1,
    SortOrder    INT NOT NULL CONSTRAINT DF_SkillCatalog_Sort DEFAULT 0,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_SkillCatalog_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy    BIGINT NULL,
    UpdatedAt    DATETIME2(3) NULL,
    UpdatedBy    BIGINT NULL
);
CREATE INDEX IX_SkillCatalog_Group ON sec.SkillCatalog(SkillGroup, ProductLine, IsActive);
GO

INSERT INTO sec.SkillCatalog (Code, Name, SkillGroup, ProductLine, Description, SortOrder) VALUES
('HRM', N'HRM - Quản trị nhân sự', 'BUSINESS', 'HRONLINE', N'Chuyên gia nhân sự', 10),
('TIMEKEEPING', N'Chấm công', 'BUSINESS', 'HRONLINE', N'Chuyên viên chấm công', 20),
('PAYROLL', N'Tiền lương (C&B)', 'BUSINESS', 'HRONLINE', N'Chuyên gia C&B', 30),
('SOCIAL_INSURANCE', N'BHXH', 'BUSINESS', 'HRONLINE', N'Chuyên viên bảo hiểm', 40),
('CONBASE', N'ERP xây dựng (ConBase)', 'PRODUCT', 'CONBASE', N'Chuyên gia ConBase', 50),
('ESTIMATION', N'Dự toán', 'BUSINESS', 'CONBASE', N'Chuyên gia dự toán', 60),
('CONSTRUCTION', N'Thi công', 'BUSINESS', 'CONBASE', N'Chuyên gia thi công', 70),
('LANDCORE', N'Bất động sản (LandCore)', 'PRODUCT', 'LANDCORE', N'Chuyên gia LandCore', 80),
('CRM', N'CRM', 'PRODUCT', 'XFLOW', N'Chuyên gia CRM', 90),
('DATABASE', N'Database', 'TECHNICAL', NULL, N'Database Engineer', 100),
('API_INTEGRATION', N'API Integration', 'TECHNICAL', NULL, N'Integration Engineer', 110),
('INFRASTRUCTURE', N'Infrastructure', 'TECHNICAL', NULL, N'DevOps Engineer', 120),
('TRAINING', N'Đào tạo', 'SERVICE', NULL, N'Training Specialist', 130),
('HRONLINE', N'Sản phẩm HrOnline', 'PRODUCT', 'HRONLINE', N'Kỹ năng dòng sản phẩm (dùng khi chọn PM / gợi ý nhân sự)', 200),
('XFLOW', N'Sản phẩm xFlow', 'PRODUCT', 'XFLOW', N'Kỹ năng dòng sản phẩm', 210),
('PM', N'Quản lý dự án', 'MANAGEMENT', NULL, N'Project Manager (dùng khi tự phân công PM)', 220),
('UAT', N'Kiểm thử chấp nhận (UAT)', 'SERVICE', NULL, NULL, 230),
('SALES_HRONLINE', N'Bán hàng HrOnline', 'SALES', 'HRONLINE', N'Phân công lead theo dòng sản phẩm', 300),
('SALES_CONBASE', N'Bán hàng ConBase', 'SALES', 'CONBASE', N'Phân công lead theo dòng sản phẩm', 310),
('SALES_LANDCORE', N'Bán hàng LandCore', 'SALES', 'LANDCORE', N'Phân công lead theo dòng sản phẩm', 320),
('SALES_XFLOW', N'Bán hàng xFlow', 'SALES', 'XFLOW', N'Phân công lead theo dòng sản phẩm', 330),
('SUPPORT_HRONLINE', N'Hỗ trợ HrOnline', 'SUPPORT', 'HRONLINE', N'Phân công ticket theo dòng sản phẩm', 400),
('SUPPORT_CONBASE', N'Hỗ trợ ConBase', 'SUPPORT', 'CONBASE', N'Phân công ticket theo dòng sản phẩm', 410),
('SUPPORT_LANDCORE', N'Hỗ trợ LandCore', 'SUPPORT', 'LANDCORE', N'Phân công ticket theo dòng sản phẩm', 420),
('SUPPORT_XFLOW', N'Hỗ trợ xFlow', 'SUPPORT', 'XFLOW', N'Phân công ticket theo dòng sản phẩm', 430);
GO

-- existing free-text codes become catalog rows (group OTHER) so every skill already recorded keeps its meaning
INSERT INTO sec.SkillCatalog (Code, Name, SkillGroup, SortOrder)
SELECT x.Code, x.Code, 'OTHER', 900
FROM (SELECT UPPER(LTRIM(RTRIM(SkillCode))) AS Code FROM sec.EmployeeSkills
      UNION SELECT UPPER(LTRIM(RTRIM(SkillCode))) FROM prj.ChecklistTemplateItems WHERE SkillCode IS NOT NULL
      UNION SELECT UPPER(LTRIM(RTRIM(SkillCode))) FROM prj.ProjectTasks WHERE SkillCode IS NOT NULL) x
WHERE x.Code <> '' AND NOT EXISTS (SELECT 1 FROM sec.SkillCatalog s WHERE s.Code = x.Code);
GO

UPDATE sec.EmployeeSkills SET SkillCode = UPPER(LTRIM(RTRIM(SkillCode))) WHERE SkillCode <> UPPER(LTRIM(RTRIM(SkillCode)));
GO
ALTER TABLE sec.EmployeeSkills ADD CONSTRAINT FK_EmployeeSkills_Skill FOREIGN KEY (SkillCode) REFERENCES sec.SkillCatalog(Code);
ALTER TABLE sec.EmployeeSkills ADD UpdatedAt DATETIME2(3) NULL, UpdatedBy BIGINT NULL;
GO

INSERT INTO sec.Permissions (Code, Module, Name) VALUES
('skills.view', 'system', N'Xem ma trận kỹ năng'), ('skills.manage', 'system', N'Quản lý danh mục và ma trận kỹ năng');
DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES ('ADMIN','skills.%'), ('EXECUTIVE','skills.view'), ('PROJECT_MANAGER','skills.%'), ('SALES_MANAGER','skills.view'),
    ('PRESALES','skills.view'), ('SUPPORT','skills.view'), ('MARKETING_MANAGER','skills.view');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

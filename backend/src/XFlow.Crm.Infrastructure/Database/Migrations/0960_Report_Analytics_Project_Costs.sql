-- =============================================================
-- 0960 Analytics reports & project costs
--  * prj.ProjectCostEntries: actual cost entries of a deployment project (labour, travel, licences, outsourcing, hardware, other),
--    compared with the planned budget (prj.Projects.Budget) on the project and in the project report. Soft-deleted (IsDeleted).
--  * permissions projects.costs.view / projects.costs.manage (ADMIN, PROJECT_MANAGER: both; EXECUTIVE: view).
--  * index used by the marketing report to read campaign opens / clicks of a message delivery log.
-- =============================================================
CREATE TABLE prj.ProjectCostEntries (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectCostEntries PRIMARY KEY,
    ProjectId    BIGINT NOT NULL CONSTRAINT FK_ProjectCostEntries_Project REFERENCES prj.Projects(Id),
    EntryDate    DATE NOT NULL,
    Category     VARCHAR(20) NOT NULL CONSTRAINT CK_ProjectCostEntries_Category
                 CHECK (Category IN ('LABOR','TRAVEL','LICENSE','OUTSOURCING','HARDWARE','OTHER')),
    Amount       DECIMAL(18,2) NOT NULL CONSTRAINT CK_ProjectCostEntries_Amount CHECK (Amount > 0),
    Description  NVARCHAR(500) NOT NULL,
    IsDeleted    BIT NOT NULL CONSTRAINT DF_ProjectCostEntries_IsDeleted DEFAULT 0,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectCostEntries_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy    BIGINT NULL,
    UpdatedAt    DATETIME2(3) NULL,
    UpdatedBy    BIGINT NULL,
    RowVersion   ROWVERSION
);
CREATE INDEX IX_ProjectCostEntries_Project ON prj.ProjectCostEntries(ProjectId, EntryDate) INCLUDE (Amount, Category) WHERE IsDeleted = 0;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CampaignRecipients_DeliveryLog' AND object_id = OBJECT_ID('mkt.CampaignRecipients'))
    CREATE INDEX IX_CampaignRecipients_DeliveryLog ON mkt.CampaignRecipients(DeliveryLogId) INCLUDE (FirstOpenedAt, FirstClickedAt) WHERE DeliveryLogId IS NOT NULL;
GO

INSERT INTO sec.Permissions (Code, Module, Name)
SELECT v.Code, 'projects', v.Name FROM (VALUES
    ('projects.costs.view', N'Xem ngân sách và chi phí dự án'),
    ('projects.costs.manage', N'Ghi nhận chi phí thực tế dự án')) v(Code, Name)
WHERE NOT EXISTS (SELECT 1 FROM sec.Permissions p WHERE p.Code = v.Code);

DECLARE @map TABLE (RoleCode VARCHAR(50), PermCode VARCHAR(100));
INSERT INTO @map VALUES
('ADMIN','projects.costs.view'),('ADMIN','projects.costs.manage'),
('PROJECT_MANAGER','projects.costs.view'),('PROJECT_MANAGER','projects.costs.manage'),
('EXECUTIVE','projects.costs.view');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code = m.PermCode
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

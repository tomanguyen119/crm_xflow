-- =============================================================
-- 1141 Project document folders and per-document access (spec PHẦN VIII §4: "Phân loại theo thư mục, giai đoạn và quyền truy cập")
--  * prj.ProjectDocumentFolders: custom folder tree per project (max depth 3), in addition to the phase.
--  * prj.ProjectDocuments.FolderId: the folder of a document (every version of the document carries it).
--  * prj.ProjectDocumentAccess: optional staff restriction of a document (keyed by the version-chain root, so it covers every
--    version): only the listed project roles / members (plus the PM and project administrators) may see and download it.
--    Visibility to the customer stays core.Files.IsCustomerVisible (INTERNAL / CUSTOMER).
-- =============================================================
CREATE TABLE prj.ProjectDocumentFolders (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectDocumentFolders PRIMARY KEY,
    ProjectId   BIGINT NOT NULL CONSTRAINT FK_ProjectDocumentFolders_Project REFERENCES prj.Projects(Id),
    ParentId    BIGINT NULL CONSTRAINT FK_ProjectDocumentFolders_Parent REFERENCES prj.ProjectDocumentFolders(Id),
    Name        NVARCHAR(200) NOT NULL,
    Depth       TINYINT NOT NULL CONSTRAINT CK_ProjectDocumentFolders_Depth CHECK (Depth BETWEEN 1 AND 3),
    SortOrder   INT NOT NULL CONSTRAINT DF_ProjectDocumentFolders_Sort DEFAULT 0,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectDocumentFolders_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    UpdatedAt   DATETIME2(3) NULL,
    UpdatedBy   BIGINT NULL
);
CREATE INDEX IX_ProjectDocumentFolders_Project ON prj.ProjectDocumentFolders(ProjectId, ParentId);
GO

ALTER TABLE prj.ProjectDocuments ADD FolderId BIGINT NULL CONSTRAINT FK_ProjectDocuments_Folder REFERENCES prj.ProjectDocumentFolders(Id);
GO
CREATE INDEX IX_ProjectDocuments_Folder ON prj.ProjectDocuments(FolderId) WHERE FolderId IS NOT NULL;
GO

CREATE TABLE prj.ProjectDocumentAccess (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectDocumentAccess PRIMARY KEY,
    ProjectId   BIGINT NOT NULL CONSTRAINT FK_ProjectDocumentAccess_Project REFERENCES prj.Projects(Id),
    RootFileId  BIGINT NOT NULL CONSTRAINT FK_ProjectDocumentAccess_Root REFERENCES core.Files(Id),
    ProjectRole VARCHAR(30) NULL,
    UserId      BIGINT NULL CONSTRAINT FK_ProjectDocumentAccess_User REFERENCES sec.Users(Id),
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectDocumentAccess_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    CONSTRAINT CK_ProjectDocumentAccess_Target CHECK ((ProjectRole IS NULL AND UserId IS NOT NULL) OR (ProjectRole IS NOT NULL AND UserId IS NULL))
);
CREATE INDEX IX_ProjectDocumentAccess_Root ON prj.ProjectDocumentAccess(RootFileId) INCLUDE (ProjectRole, UserId);
GO

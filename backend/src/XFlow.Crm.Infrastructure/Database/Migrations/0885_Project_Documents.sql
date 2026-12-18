-- =============================================================
-- 0885 Project document management
--  * prj.ProjectDocuments: document metadata of a project file (core.Files, EntityType PROJECT), one row per file version.
--    core.Files stays generic (storage, hash, virus scan, version chain via PreviousFileId); this table adds the fixed
--    document type, the project phase (folder) and the version-chain root so every version of a document is grouped.
--  * Visibility to the customer is core.Files.IsCustomerVisible (the flag the secured download already enforces);
--    sharing is done through the documents API only for CLEAN (virus-scanned) files and is audited (SharedAt/SharedBy).
-- =============================================================
CREATE TABLE prj.ProjectDocuments (
    FileId      BIGINT NOT NULL CONSTRAINT PK_ProjectDocuments PRIMARY KEY
                CONSTRAINT FK_ProjectDocuments_File REFERENCES core.Files(Id),
    ProjectId   BIGINT NOT NULL CONSTRAINT FK_ProjectDocuments_Project REFERENCES prj.Projects(Id),
    RootFileId  BIGINT NOT NULL CONSTRAINT FK_ProjectDocuments_Root REFERENCES core.Files(Id),
    DocType     VARCHAR(30) NOT NULL CONSTRAINT CK_ProjectDocuments_DocType CHECK (DocType IN ('CONTRACT','APPENDIX','SURVEY','BRD','DESIGN',
                'MEETING_MINUTES','TRAINING_MINUTES','SAMPLE_DATA','IMPORT_FILE','USER_GUIDE','ACCEPTANCE','HANDOVER','OTHER')),
    PhaseId     BIGINT NULL CONSTRAINT FK_ProjectDocuments_Phase REFERENCES prj.ProjectPhases(Id),
    Title       NVARCHAR(300) NULL,
    SharedAt    DATETIME2(3) NULL,
    SharedBy    BIGINT NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectDocuments_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    UpdatedAt   DATETIME2(3) NULL,
    UpdatedBy   BIGINT NULL
);
CREATE INDEX IX_ProjectDocuments_Project ON prj.ProjectDocuments(ProjectId, PhaseId, DocType) INCLUDE (RootFileId);
CREATE INDEX IX_ProjectDocuments_Root ON prj.ProjectDocuments(RootFileId);
GO

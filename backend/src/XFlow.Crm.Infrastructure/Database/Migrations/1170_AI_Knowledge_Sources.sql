-- =============================================================
-- 1170 AI knowledge sources: registry of what the agents may use for grounding through the search_kb tool
--      (spec PHẦN XV "AIKnowledgeSources"). Managed in AI > Settings > Knowledge sources (ai.settings.manage).
--        KB_ARTICLES        knowledge-base articles (sup.KnowledgeArticles), optionally one product line and/or one tag (category)
--        PROJECT_DOCUMENTS  project documents of one document type (prj.ProjectDocuments.DocType, e.g. USER_GUIDE),
--                           only of projects the asking user can access
--        URL                an approved external page (product documentation, release notes) the agents may cite
--      AgentTypes: CSV of agent types allowed to use the source (NULL = every agent that has search_kb).
-- =============================================================
IF OBJECT_ID('ai.KnowledgeSources') IS NULL
CREATE TABLE ai.KnowledgeSources (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiKnowledgeSources PRIMARY KEY,
    SourceType    VARCHAR(30)    NOT NULL CONSTRAINT CK_AiKnowledgeSources_Type CHECK (SourceType IN ('KB_ARTICLES','PROJECT_DOCUMENTS','URL')),
    Name          NVARCHAR(200)  NOT NULL,
    Description   NVARCHAR(1000) NULL,
    ProductLine   VARCHAR(20)    NULL,
    KbTag         NVARCHAR(100)  NULL,
    PublishedOnly BIT            NOT NULL CONSTRAINT DF_AiKnowledgeSources_Published DEFAULT 1,
    DocType       VARCHAR(30)    NULL,
    Url           NVARCHAR(1000) NULL,
    Keywords      NVARCHAR(1000) NULL,
    AgentTypes    VARCHAR(200)   NULL,
    IsEnabled     BIT            NOT NULL CONSTRAINT DF_AiKnowledgeSources_Enabled DEFAULT 1,
    IsDeleted     BIT            NOT NULL CONSTRAINT DF_AiKnowledgeSources_Deleted DEFAULT 0,
    CreatedAt     DATETIME2(3)   NOT NULL CONSTRAINT DF_AiKnowledgeSources_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy     BIGINT         NULL CONSTRAINT FK_AiKnowledgeSources_CreatedBy REFERENCES sec.Users(Id),
    UpdatedAt     DATETIME2(3)   NULL,
    UpdatedBy     BIGINT         NULL CONSTRAINT FK_AiKnowledgeSources_UpdatedBy REFERENCES sec.Users(Id),
    RowVersion    ROWVERSION     NOT NULL,
    CONSTRAINT CK_AiKnowledgeSources_Shape CHECK (
        (SourceType = 'KB_ARTICLES' AND DocType IS NULL AND Url IS NULL)
     OR (SourceType = 'PROJECT_DOCUMENTS' AND DocType IS NOT NULL AND Url IS NULL AND KbTag IS NULL)
     OR (SourceType = 'URL' AND Url IS NOT NULL AND DocType IS NULL AND KbTag IS NULL AND ProductLine IS NULL))
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AiKnowledgeSources_Enabled' AND object_id = OBJECT_ID('ai.KnowledgeSources'))
    CREATE INDEX IX_AiKnowledgeSources_Enabled ON ai.KnowledgeSources(SourceType) WHERE IsDeleted = 0 AND IsEnabled = 1;
GO
-- default configuration (not business data): search_kb keeps searching the knowledge base, now limited to published articles;
-- project user guides are registered but off until an administrator enables them.
IF NOT EXISTS (SELECT 1 FROM ai.KnowledgeSources)
INSERT INTO ai.KnowledgeSources (SourceType, Name, Description, PublishedOnly, DocType, IsEnabled) VALUES
    ('KB_ARTICLES', N'Kho tri thức - bài đã xuất bản', N'Tất cả bài viết đã xuất bản của mọi dòng sản phẩm', 1, NULL, 1),
    ('PROJECT_DOCUMENTS', N'Hướng dẫn sử dụng của dự án', N'Tài liệu loại USER_GUIDE trong các dự án người hỏi được quyền xem', 1, 'USER_GUIDE', 0);
GO

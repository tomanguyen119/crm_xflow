-- =============================================================
-- 1110 AI Lead Engine gaps
--  * discovery.Campaigns: new search criteria – regions (NORTH / CENTRAL / SOUTH), business types (legal form), target websites
--    (company domains analysed directly), software needs (keywords appended to web-search queries and matched on websites),
--    AiResearch switch (optional LLM pass over the analysed website text).
--  * discovery.Results: business type detected from the (registered) name, matched software needs, analysed website text
--    (purged with the raw payload), AI web research (JSON with source URLs, status, note, model, time).
--  * crm.Leads.DiscoveryCampaignId: the discovery campaign a lead was imported from (backfilled from discovery.Results.LeadId,
--    then from UtmCampaign = campaign code of DISCOVERY leads); used by the campaign conversion statistics.
--  * discovery.Sources: licensed JSON feed sources (RECRUITMENT_FEED, ASSOCIATION_FEED, FORUM_FEED, PARTNER_FEED), source type FEED.
--  * ai.AgentActions: action type DISCOVERY_CAMPAIGN_DRAFT; ai.UsageLedger: source DISCOVERY_RESEARCH (constraints are extended
--    keeping whatever other migrations allowed).
-- =============================================================

ALTER TABLE discovery.Campaigns ADD
    RegionsJson        NVARCHAR(200) NULL,     -- ["NORTH","SOUTH"]
    BusinessTypesJson  NVARCHAR(500) NULL,     -- ["CO_PHAN","TNHH"]
    TargetWebsitesJson NVARCHAR(MAX) NULL,     -- ["congty-a.vn", ...] company domains analysed directly by WEBSITE_ANALYZER
    SoftwareNeedsJson  NVARCHAR(2000) NULL,    -- ["quản lý dự án","chấm công"]
    AiResearch         BIT NOT NULL CONSTRAINT DF_DiscoveryCampaigns_AiResearch DEFAULT 0;
GO

ALTER TABLE discovery.Results ADD
    BusinessType       VARCHAR(20) NULL,       -- legal form detected from the company / registered name (TNHH, CO_PHAN, ...)
    MatchedNeedsJson   NVARCHAR(1000) NULL,    -- campaign software needs found on the analysed website
    WebsiteText        NVARCHAR(MAX) NULL,     -- visible text of the analysed homepage (max 8000 chars, purged with RawJson)
    AiResearchStatus   VARCHAR(20) NULL
                       CONSTRAINT CK_DiscoveryResults_AiStatus CHECK (AiResearchStatus IS NULL OR AiResearchStatus IN
                       ('DONE','NOT_CONFIGURED','BUDGET_EXCEEDED','FAILED','NO_CONTENT','INVALID_ANSWER')),
    AiResearchJson     NVARCHAR(MAX) NULL,
    AiResearchNote     NVARCHAR(500) NULL,
    AiResearchModel    VARCHAR(100) NULL,
    AiResearchedAt     DATETIME2(3) NULL;
GO

ALTER TABLE crm.Leads ADD DiscoveryCampaignId BIGINT NULL CONSTRAINT FK_Leads_DiscoveryCampaign REFERENCES discovery.Campaigns(Id);
GO

UPDATE l SET DiscoveryCampaignId = r.CampaignId
FROM crm.Leads l JOIN discovery.Results r ON r.LeadId = l.Id
WHERE l.DiscoveryCampaignId IS NULL;

UPDATE l SET DiscoveryCampaignId = c.Id
FROM crm.Leads l JOIN discovery.Campaigns c ON c.Code = l.UtmCampaign
WHERE l.DiscoveryCampaignId IS NULL AND l.SourceChannel = 'DISCOVERY';

CREATE INDEX IX_Leads_DiscoveryCampaign ON crm.Leads(DiscoveryCampaignId) INCLUDE (Status, ConvertedAt) WHERE DiscoveryCampaignId IS NOT NULL;
GO

-- ------------------------------------------------------------------ licensed JSON feed sources
ALTER TABLE discovery.Sources DROP CONSTRAINT CK_DiscoverySources_Type;
ALTER TABLE discovery.Sources ADD CONSTRAINT CK_DiscoverySources_Type
    CHECK (SourceType IN ('PLACES_API','WEBSITE','DIRECTORY','PARTNER','REGISTRY','SEARCH_API','FILE','FEED'));
GO

INSERT INTO discovery.Sources (Code, Name, SourceType, Role, ConfigJson, IsActive, TermsNote) VALUES
('RECRUITMENT_FEED', N'Nền tảng tuyển dụng (API / feed được cấp phép)', 'FEED', 'SEARCH',
 N'{"url":"","itemsPath":"","authHeader":"","method":"GET","paginationMode":"PAGE","firstPage":"1","pageSize":"20","maxPagesPerQuery":"3","fieldName":"companyName","fieldWebsite":"companyWebsite","fieldProvince":"location","fieldUrl":"url","costPerRequest":"0"}', 0,
 N'Only for recruitment platforms that give you an API or a data feed under contract (employer / job-posting feed). The connector calls the configured URL with your key; it never logs in, scrapes pages or bypasses limits.'),
('ASSOCIATION_FEED', N'Hiệp hội ngành nghề (danh sách hội viên qua API / feed)', 'FEED', 'SEARCH',
 N'{"url":"","itemsPath":"","authHeader":"","method":"GET","paginationMode":"PAGE","firstPage":"1","pageSize":"50","maxPagesPerQuery":"5","costPerRequest":"0"}', 0,
 N'Member directories published by an industry association as an API / JSON export you are allowed to use (membership agreement or open data licence).'),
('FORUM_FEED', N'Diễn đàn chuyên ngành (API được cấp phép)', 'FEED', 'SEARCH',
 N'{"url":"","itemsPath":"","authHeader":"","method":"GET","paginationMode":"PAGE","firstPage":"1","pageSize":"20","maxPagesPerQuery":"3","costPerRequest":"0"}', 0,
 N'Only forums that offer an official API for business listings / member companies. No scraping of threads or personal profiles; only company data is mapped.'),
('PARTNER_FEED', N'Nguồn dữ liệu đối tác (JSON feed)', 'FEED', 'SEARCH',
 N'{"url":"","itemsPath":"","authHeader":"","method":"GET","paginationMode":"PAGE","firstPage":"1","pageSize":"50","maxPagesPerQuery":"10","costPerRequest":"0"}', 0,
 N'Company lists shared by partners through an API under a data-sharing agreement. Check that the partner may share the data for sales prospecting.');
GO

-- ------------------------------------------------------------------ AI: action type and ledger source
DECLARE @def NVARCHAR(MAX) = (SELECT definition FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('ai.AgentActions') AND name = 'CK_AiAgentActions_Type');
IF @def IS NOT NULL AND @def NOT LIKE '%DISCOVERY_CAMPAIGN_DRAFT%'
BEGIN
    ALTER TABLE ai.AgentActions DROP CONSTRAINT CK_AiAgentActions_Type;
    DECLARE @sql NVARCHAR(MAX) = N'ALTER TABLE ai.AgentActions ADD CONSTRAINT CK_AiAgentActions_Type CHECK (' + @def + N' OR [ActionType]=''DISCOVERY_CAMPAIGN_DRAFT'')';
    EXEC sp_executesql @sql;
END
GO

DECLARE @def NVARCHAR(MAX) = (SELECT definition FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('ai.UsageLedger') AND name = 'CK_AiUsageLedger_Source');
IF @def IS NOT NULL AND @def NOT LIKE '%DISCOVERY_RESEARCH%'
BEGIN
    ALTER TABLE ai.UsageLedger DROP CONSTRAINT CK_AiUsageLedger_Source;
    DECLARE @sql NVARCHAR(MAX) = N'ALTER TABLE ai.UsageLedger ADD CONSTRAINT CK_AiUsageLedger_Source CHECK (' + @def + N' OR [Source]=''DISCOVERY_RESEARCH'')';
    EXEC sp_executesql @sql;
END
GO

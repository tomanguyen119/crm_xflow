-- =============================================================
-- 0920 AI usage ledger: token usage of model calls made outside agent conversations
--      (ai_generate workflow node, AI provider test in messaging settings).
--      Agent conversations keep their usage on ai.Messages; the organisation daily budget sums both.
-- =============================================================
IF OBJECT_ID('ai.UsageLedger') IS NULL
CREATE TABLE ai.UsageLedger (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiUsageLedger PRIMARY KEY,
    Source        VARCHAR(30)   NOT NULL CONSTRAINT CK_AiUsageLedger_Source CHECK (Source IN ('WORKFLOW','PROVIDER_TEST')),
    UserId        BIGINT        NULL CONSTRAINT FK_AiUsageLedger_User REFERENCES sec.Users(Id),
    Model         NVARCHAR(100) NULL,
    InputTokens   INT           NOT NULL CONSTRAINT CK_AiUsageLedger_In CHECK (InputTokens >= 0),
    OutputTokens  INT           NOT NULL CONSTRAINT CK_AiUsageLedger_Out CHECK (OutputTokens >= 0),
    RefType       VARCHAR(40)   NULL,
    RefId         BIGINT        NULL,
    CreatedAt     DATETIME2(3)  NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AiUsageLedger_Day' AND object_id = OBJECT_ID('ai.UsageLedger'))
    CREATE INDEX IX_AiUsageLedger_Day ON ai.UsageLedger(CreatedAt) INCLUDE (InputTokens, OutputTokens, Source);
GO

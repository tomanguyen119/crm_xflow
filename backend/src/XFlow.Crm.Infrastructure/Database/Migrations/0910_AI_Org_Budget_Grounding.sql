-- =============================================================
-- 0910 AI agents: organisation-wide daily token budget and the grounding gate
--      * IX_AiMessages_Day: today's token usage of all users (org budget) without scanning the table
--      * Messages.WithheldText: original model text of an answer withheld by the grounding gate (DisplayText then holds the notice)
--      * Messages.UnverifiedCitationsJson: citations the answer made that no tool returned (listed to the user)
--      * Outcome WITHHELD (grounding gate) and CANCELLED (client disconnected / request aborted mid-turn)
--      * Kind CORRECTION: the application's corrective follow-up to the model (never evidence for the grounding check)
-- =============================================================
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AiMessages_Day' AND object_id = OBJECT_ID('ai.Messages'))
    CREATE INDEX IX_AiMessages_Day ON ai.Messages(CreatedAt) INCLUDE (InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens);
GO

IF COL_LENGTH('ai.Messages', 'WithheldText') IS NULL
    ALTER TABLE ai.Messages ADD WithheldText NVARCHAR(MAX) NULL;
GO

IF COL_LENGTH('ai.Messages', 'UnverifiedCitationsJson') IS NULL
    ALTER TABLE ai.Messages ADD UnverifiedCitationsJson NVARCHAR(MAX) NULL;
GO

ALTER TABLE ai.Messages DROP CONSTRAINT CK_AiMessages_Outcome;
GO
ALTER TABLE ai.Messages ADD CONSTRAINT CK_AiMessages_Outcome CHECK (Outcome IS NULL OR Outcome IN
    ('COMPLETED','REFUSED','MAX_ITERATIONS','BUDGET_EXCEEDED','MAX_TOKENS','ERROR','WITHHELD','CANCELLED'));
GO

ALTER TABLE ai.Messages DROP CONSTRAINT CK_AiMessages_Kind;
GO
ALTER TABLE ai.Messages ADD CONSTRAINT CK_AiMessages_Kind CHECK (Kind IN ('PROMPT','TOOL_USE','TOOL_RESULT','ANSWER','CORRECTION'));
GO

-- =============================================================
-- 0510 Per-recipient run limit of campaign-triggered workflows
--      MaxRunsPerEntityPerDay is counted per (workflow, RateLimitKey). For CAMPAIGN events the key is the campaign recipient
--      (LEAD:<leadId>, else CONTACT:<contactId>, else RECIPIENT:<recipientId> from the event payload); for every other event it is
--      '<EntityType>:<EntityId>', i.e. the previous per-entity behaviour.
-- =============================================================
IF COL_LENGTH('wf.WorkflowExecutions', 'RateLimitKey') IS NULL
    ALTER TABLE wf.WorkflowExecutions ADD RateLimitKey VARCHAR(80) NULL;
GO

UPDATE wf.WorkflowExecutions SET RateLimitKey = CONCAT(EntityType, ':', EntityId) WHERE RateLimitKey IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WfExecutions_RateLimit' AND object_id = OBJECT_ID('wf.WorkflowExecutions'))
    CREATE INDEX IX_WfExecutions_RateLimit ON wf.WorkflowExecutions(WorkflowId, RateLimitKey, StartedAt)
        INCLUDE (IsTestRun, Status) WHERE RateLimitKey IS NOT NULL;
GO

-- =============================================================
-- 0895 Collaboration in project discussions and ticket conversations
--  * sup.TicketComments.IsDeleted: comments can carry attachments (core.Files EntityType TICKET_COMMENT); FileService requires
--    the owning table to have IsDeleted. Backfill 0 (no comment was ever deleted).
--  * sup.TicketComments.MentionUserIdsCsv: users @mentioned in the comment (as prj.ProjectComments already has). Backfill NULL.
--  * IX_ProjectComments_Task: comments of one task (task discussion drawer, staff and portal).
-- =============================================================
ALTER TABLE sup.TicketComments ADD
    IsDeleted         BIT NOT NULL CONSTRAINT DF_TicketComments_IsDeleted DEFAULT 0,
    MentionUserIdsCsv VARCHAR(500) NULL;
GO

CREATE INDEX IX_ProjectComments_Task ON prj.ProjectComments(TaskId, CreatedAt) WHERE TaskId IS NOT NULL AND IsDeleted = 0;
GO

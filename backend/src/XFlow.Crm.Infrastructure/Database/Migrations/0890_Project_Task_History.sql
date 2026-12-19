-- =============================================================
-- 0890 Project task change history
--  * prj.ProjectTaskHistory: one row per changed field of a project task (readable values: user / phase names, dates
--    yyyy-MM-dd, codes for status / priority / approval type, checklist as "done/total"), plus one row for creation and
--    deletion. Written by ProjectService in the same transaction as the change; read by
--    GET /api/v1/projects/{id}/tasks/{taskId}/history (staff with access to the project only, never the portal).
--  * Backfill: changes made before this migration are only in core.AuditLogs (PROJECT_TASK) without old values; they are
--    imported as one row per audit entry (who + when + action; status for progress updates) so the history is not empty.
-- =============================================================
CREATE TABLE prj.ProjectTaskHistory (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectTaskHistory PRIMARY KEY,
    ProjectId  BIGINT NOT NULL CONSTRAINT FK_ProjectTaskHistory_Project REFERENCES prj.Projects(Id),
    TaskId     BIGINT NOT NULL CONSTRAINT FK_ProjectTaskHistory_Task REFERENCES prj.ProjectTasks(Id),
    Action     VARCHAR(20) NOT NULL CONSTRAINT CK_ProjectTaskHistory_Action CHECK (Action IN ('CREATE','UPDATE','PROGRESS','DELETE')),
    Field      VARCHAR(40) NULL,
    OldValue   NVARCHAR(1000) NULL,
    NewValue   NVARCHAR(1000) NULL,
    ChangedBy  BIGINT NULL,
    ChangedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectTaskHistory_ChangedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_ProjectTaskHistory_Task ON prj.ProjectTaskHistory(TaskId, ChangedAt DESC);
GO

-- Backfill from the audit trail. Only databases created before this migration have task audit rows; those ran on SQL Server 2016+
-- (JSON_VALUE). The statement is compiled only when needed, so a new database on SQL Server 2014 (no JSON functions) skips it.
IF EXISTS (SELECT 1 FROM core.AuditLogs WHERE EntityType = 'PROJECT_TASK')
EXEC(N'INSERT INTO prj.ProjectTaskHistory (ProjectId, TaskId, Action, Field, OldValue, NewValue, ChangedBy, ChangedAt)
SELECT t.ProjectId, t.Id, a.Action,
       CASE WHEN a.Action = ''PROGRESS'' AND j.NewStatus IS NOT NULL THEN ''status'' END,
       CASE WHEN a.Action = ''PROGRESS'' AND j.NewStatus IS NOT NULL THEN j.OldStatus END,
       CASE WHEN a.Action = ''PROGRESS'' THEN j.NewStatus WHEN a.Action = ''CREATE'' THEN LEFT(j.Title, 1000) END,
       a.UserId, a.CreatedAt
FROM core.AuditLogs a JOIN prj.ProjectTasks t ON t.Id = a.EntityId
CROSS APPLY (SELECT
    CASE WHEN ISJSON(a.OldValues) = 1 THEN JSON_VALUE(a.OldValues, ''$.status'') END AS OldStatus,
    CASE WHEN ISJSON(a.NewValues) = 1 THEN JSON_VALUE(a.NewValues, ''$.status'') END AS NewStatus,
    CASE WHEN ISJSON(a.NewValues) = 1 THEN JSON_VALUE(a.NewValues, ''$.title'') END AS Title) j
WHERE a.EntityType = ''PROJECT_TASK'' AND a.Action IN (''CREATE'',''UPDATE'',''PROGRESS'',''DELETE'');');
GO

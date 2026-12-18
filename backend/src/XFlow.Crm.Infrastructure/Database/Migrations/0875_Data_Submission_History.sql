-- =============================================================
-- 0875 Customer Data Center: version chain and action history of data submissions
--  * prj.DataSubmissions gains a version chain: a corrected file re-submitted by the customer is a NEW row
--    (VersionNo = previous + 1, PreviousSubmissionId = the version it corrects, RootSubmissionId = first version).
--    The corrected version is closed (SupersededById / SupersededAt set) and stays read-only and downloadable;
--    reviews always apply to the latest version (SupersededById IS NULL). At most one successor per version (filtered unique index).
--    Backfill: every existing row is version 1 of its own chain.
--  * prj.DataSubmissionHistory: one row per action (SUBMITTED, RESUBMITTED, REVIEWED), written in the same transaction
--    as the action, with actor, time, status change, customer-visible note and an internal note (staff only, never sent to the portal).
--    Backfill: a SUBMITTED row per existing submission and a REVIEWED row for those already reviewed (latest review only:
--    earlier reviews were overwritten before this migration and cannot be recovered).
-- =============================================================
ALTER TABLE prj.DataSubmissions ADD
    VersionNo            INT NOT NULL CONSTRAINT DF_DataSubmissions_VersionNo DEFAULT 1,
    RootSubmissionId     BIGINT NULL CONSTRAINT FK_DataSubmissions_Root REFERENCES prj.DataSubmissions(Id),
    PreviousSubmissionId BIGINT NULL CONSTRAINT FK_DataSubmissions_Previous REFERENCES prj.DataSubmissions(Id),
    SupersededById       BIGINT NULL CONSTRAINT FK_DataSubmissions_SupersededBy REFERENCES prj.DataSubmissions(Id),
    SupersededAt         DATETIME2(3) NULL;
GO

UPDATE prj.DataSubmissions SET RootSubmissionId = Id WHERE RootSubmissionId IS NULL;
CREATE UNIQUE INDEX UX_DataSubmissions_Previous ON prj.DataSubmissions(PreviousSubmissionId) WHERE PreviousSubmissionId IS NOT NULL;
CREATE INDEX IX_DataSubmissions_Root ON prj.DataSubmissions(RootSubmissionId, VersionNo);
GO

CREATE TABLE prj.DataSubmissionHistory (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_DataSubmissionHistory PRIMARY KEY,
    SubmissionId     BIGINT NOT NULL CONSTRAINT FK_DataSubmissionHistory_Submission REFERENCES prj.DataSubmissions(Id),
    RootSubmissionId BIGINT NOT NULL CONSTRAINT FK_DataSubmissionHistory_Root REFERENCES prj.DataSubmissions(Id),
    VersionNo        INT NOT NULL,
    Action           VARCHAR(20) NOT NULL CONSTRAINT CK_DataSubmissionHistory_Action CHECK (Action IN ('SUBMITTED','RESUBMITTED','REVIEWED')),
    FromStatus       VARCHAR(20) NULL,
    ToStatus         VARCHAR(20) NOT NULL,
    Note             NVARCHAR(2000) NULL,
    InternalNote     NVARCHAR(2000) NULL,
    FileId           BIGINT NULL CONSTRAINT FK_DataSubmissionHistory_File REFERENCES core.Files(Id),
    ActorUserId      BIGINT NOT NULL CONSTRAINT FK_DataSubmissionHistory_Actor REFERENCES sec.Users(Id),
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_DataSubmissionHistory_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_DataSubmissionHistory_Root ON prj.DataSubmissionHistory(RootSubmissionId, CreatedAt, Id);
GO

INSERT INTO prj.DataSubmissionHistory (SubmissionId, RootSubmissionId, VersionNo, Action, FromStatus, ToStatus, Note, FileId, ActorUserId, CreatedAt)
SELECT Id, Id, 1, 'SUBMITTED', NULL, 'SUBMITTED', Note, FileId, SubmittedBy, SubmittedAt FROM prj.DataSubmissions;
INSERT INTO prj.DataSubmissionHistory (SubmissionId, RootSubmissionId, VersionNo, Action, FromStatus, ToStatus, Note, ActorUserId, CreatedAt)
SELECT Id, Id, 1, 'REVIEWED', 'SUBMITTED', Status, ReviewNote, ReviewedBy, ReviewedAt FROM prj.DataSubmissions WHERE ReviewedBy IS NOT NULL AND ReviewedAt IS NOT NULL;
GO

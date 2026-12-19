-- =============================================================
-- 1142 Customer approval history (spec PHẦN VIII §5: mọi xác nhận lưu người xác nhận, thời gian, nội dung, phiên bản tài liệu, lịch sử thay đổi)
--  * prj.ProjectApprovals.PreviousApprovalId: a re-request (after a rejection / cancellation) links to the request it replaces.
--  * prj.ProjectApprovalEvents: one row per step of a request: REQUESTED, REMINDED, APPROVED, REJECTED, CANCELLED, RE_REQUESTED.
--    Existing requests are back-filled from their own columns (request, response, cancellation).
-- =============================================================
ALTER TABLE prj.ProjectApprovals ADD PreviousApprovalId BIGINT NULL CONSTRAINT FK_ProjectApprovals_Previous REFERENCES prj.ProjectApprovals(Id),
    LastRemindedAt DATETIME2(3) NULL, ReminderCount INT NOT NULL CONSTRAINT DF_ProjectApprovals_ReminderCount DEFAULT 0;
GO

CREATE TABLE prj.ProjectApprovalEvents (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectApprovalEvents PRIMARY KEY,
    ApprovalId    BIGINT NOT NULL CONSTRAINT FK_ProjectApprovalEvents_Approval REFERENCES prj.ProjectApprovals(Id),
    EventType     VARCHAR(20) NOT NULL CONSTRAINT CK_ProjectApprovalEvents_Type
                  CHECK (EventType IN ('REQUESTED','REMINDED','APPROVED','REJECTED','CANCELLED','RE_REQUESTED')),
    ActorUserId   BIGINT NULL CONSTRAINT FK_ProjectApprovalEvents_Actor REFERENCES sec.Users(Id),
    Note          NVARCHAR(2000) NULL,
    FileId        BIGINT NULL CONSTRAINT FK_ProjectApprovalEvents_File REFERENCES core.Files(Id),
    FileVersionNo INT NULL,
    RelatedApprovalId BIGINT NULL,
    CreatedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectApprovalEvents_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_ProjectApprovalEvents_Approval ON prj.ProjectApprovalEvents(ApprovalId, CreatedAt);
GO

INSERT INTO prj.ProjectApprovalEvents (ApprovalId, EventType, ActorUserId, FileId, FileVersionNo, CreatedAt)
SELECT Id, 'REQUESTED', RequestedBy, FileId, FileVersionNo, RequestedAt FROM prj.ProjectApprovals;
INSERT INTO prj.ProjectApprovalEvents (ApprovalId, EventType, ActorUserId, Note, CreatedAt)
SELECT Id, Status, RespondedBy, ResponseNote, RespondedAt FROM prj.ProjectApprovals WHERE Status IN ('APPROVED','REJECTED') AND RespondedAt IS NOT NULL;
INSERT INTO prj.ProjectApprovalEvents (ApprovalId, EventType, ActorUserId, CreatedAt)
SELECT Id, 'CANCELLED', NULL, COALESCE(RespondedAt, RequestedAt) FROM prj.ProjectApprovals WHERE Status = 'CANCELLED';
GO

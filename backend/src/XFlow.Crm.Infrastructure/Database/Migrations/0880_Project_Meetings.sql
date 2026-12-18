-- =============================================================
-- 0880 Project meetings & training sessions
--  * prj.ProjectMeetings: meetings (MEETING) and training sessions (TRAINING) of a deployment project. Times are UTC.
--    SCHEDULED -> DONE (minutes required: meeting minutes / training content) or SCHEDULED -> CANCELLED (reason required).
--    IsCustomerVisible: shown on the customer portal (schedule, minutes, minutes file when the file itself is customer-visible).
--    MinutesFileId: optional minutes document uploaded through core.Files (entity type PROJECT_MEETING, this meeting).
--  * prj.ProjectMeetingAttendees: staff attendees (sec.Users) and customer attendees (crm.Contacts of the project's customer).
--    Attended is recorded when the meeting / training is completed (NULL = not recorded). Feeds the per-customer training history.
-- =============================================================
CREATE TABLE prj.ProjectMeetings (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectMeetings PRIMARY KEY,
    ProjectId         BIGINT NOT NULL CONSTRAINT FK_ProjectMeetings_Project REFERENCES prj.Projects(Id),
    MeetingType       VARCHAR(10) NOT NULL CONSTRAINT CK_ProjectMeetings_Type CHECK (MeetingType IN ('MEETING','TRAINING')),
    Title             NVARCHAR(300) NOT NULL,
    Agenda            NVARCHAR(4000) NULL,
    StartAt           DATETIME2(0) NOT NULL,
    EndAt             DATETIME2(0) NOT NULL,
    Location          NVARCHAR(300) NULL,
    OnlineUrl         NVARCHAR(1000) NULL,
    Status            VARCHAR(10) NOT NULL CONSTRAINT DF_ProjectMeetings_Status DEFAULT 'SCHEDULED'
                      CONSTRAINT CK_ProjectMeetings_Status CHECK (Status IN ('SCHEDULED','DONE','CANCELLED')),
    IsCustomerVisible BIT NOT NULL CONSTRAINT DF_ProjectMeetings_Visible DEFAULT 1,
    Minutes           NVARCHAR(MAX) NULL,
    MinutesFileId     BIGINT NULL CONSTRAINT FK_ProjectMeetings_MinutesFile REFERENCES core.Files(Id),
    CompletedAt       DATETIME2(3) NULL,
    CompletedBy       BIGINT NULL CONSTRAINT FK_ProjectMeetings_CompletedBy REFERENCES sec.Users(Id),
    CancelReason      NVARCHAR(1000) NULL,
    CancelledAt       DATETIME2(3) NULL,
    CancelledBy       BIGINT NULL CONSTRAINT FK_ProjectMeetings_CancelledBy REFERENCES sec.Users(Id),
    IsDeleted         BIT NOT NULL CONSTRAINT DF_ProjectMeetings_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectMeetings_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    UpdatedAt         DATETIME2(3) NULL,
    UpdatedBy         BIGINT NULL,
    RowVersion        ROWVERSION,
    CONSTRAINT CK_ProjectMeetings_Time CHECK (EndAt > StartAt),
    CONSTRAINT CK_ProjectMeetings_Done CHECK (Status <> 'DONE' OR (Minutes IS NOT NULL AND CompletedAt IS NOT NULL)),
    CONSTRAINT CK_ProjectMeetings_Cancelled CHECK (Status <> 'CANCELLED' OR (CancelReason IS NOT NULL AND CancelledAt IS NOT NULL))
);
CREATE INDEX IX_ProjectMeetings_Project ON prj.ProjectMeetings(ProjectId, StartAt) WHERE IsDeleted = 0;
CREATE INDEX IX_ProjectMeetings_Upcoming ON prj.ProjectMeetings(Status, StartAt) INCLUDE (ProjectId, IsCustomerVisible) WHERE IsDeleted = 0;

CREATE TABLE prj.ProjectMeetingAttendees (
    Id         BIGINT IDENTITY(1,1) CONSTRAINT PK_ProjectMeetingAttendees PRIMARY KEY,
    MeetingId  BIGINT NOT NULL CONSTRAINT FK_ProjectMeetingAttendees_Meeting REFERENCES prj.ProjectMeetings(Id) ON DELETE CASCADE,
    UserId     BIGINT NULL CONSTRAINT FK_ProjectMeetingAttendees_User REFERENCES sec.Users(Id),
    ContactId  BIGINT NULL CONSTRAINT FK_ProjectMeetingAttendees_Contact REFERENCES crm.Contacts(Id),
    Attended   BIT NULL,
    CreatedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_ProjectMeetingAttendees_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_ProjectMeetingAttendees_One CHECK ((UserId IS NULL AND ContactId IS NOT NULL) OR (UserId IS NOT NULL AND ContactId IS NULL))
);
CREATE UNIQUE INDEX UX_ProjectMeetingAttendees_User ON prj.ProjectMeetingAttendees(MeetingId, UserId) WHERE UserId IS NOT NULL;
CREATE UNIQUE INDEX UX_ProjectMeetingAttendees_Contact ON prj.ProjectMeetingAttendees(MeetingId, ContactId) WHERE ContactId IS NOT NULL;
CREATE INDEX IX_ProjectMeetingAttendees_UserId ON prj.ProjectMeetingAttendees(UserId) WHERE UserId IS NOT NULL;

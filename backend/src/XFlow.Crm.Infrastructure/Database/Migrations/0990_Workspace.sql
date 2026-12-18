-- =============================================================
-- 0990 User workspace & administration
--  * crm.Activities: planned activities for the calendar (Status PLANNED / DONE / CANCELLED, location, reminder N minutes before,
--    completion time, concurrency token). Existing rows are interactions that already happened: backfilled as DONE.
--    New activity type APPOINTMENT (lịch hẹn / lịch tư vấn).
--  * core.NotificationPreferences: per user and notification type, in-app and e-mail on/off (no row = in-app on, e-mail off).
--  * NOTIFICATION_EMAIL template (vi/en) used when a user turned e-mail on for a notification type.
--  * Indexes used by the notification filters, the data-retention purge and the calendar / reminder scans.
--  Settings (reminders, data retention, lead scoring) are core.Settings rows written by the application
--  (keys workspace.reminders, workspace.retention, leads.scoring); absent rows mean the built-in defaults.
-- =============================================================
ALTER TABLE crm.Activities ADD
    Status          VARCHAR(20) NOT NULL CONSTRAINT DF_Activities_Status DEFAULT 'DONE',
    Location        NVARCHAR(300) NULL,
    ReminderMinutes INT NULL,
    CompletedAt     DATETIME2(3) NULL,
    UpdatedAt       DATETIME2(3) NULL,
    UpdatedBy       BIGINT NULL,
    RowVersion      ROWVERSION;
GO

ALTER TABLE crm.Activities ADD CONSTRAINT CK_Activities_Status CHECK (Status IN ('PLANNED','DONE','CANCELLED'));
ALTER TABLE crm.Activities ADD CONSTRAINT CK_Activities_Reminder CHECK (ReminderMinutes IS NULL OR ReminderMinutes BETWEEN 0 AND 10080);
ALTER TABLE crm.Activities DROP CONSTRAINT CK_Activities_Type;
ALTER TABLE crm.Activities ADD CONSTRAINT CK_Activities_Type
    CHECK (ActivityType IN ('CALL','EMAIL','MEETING','DEMO','CONSULT','DOCUMENT','QUOTE','FOLLOWUP','NOTE','SMS','ZALO','SYSTEM','APPOINTMENT'));
UPDATE crm.Activities SET CompletedAt = ActivityAt WHERE CompletedAt IS NULL;
CREATE INDEX IX_Activities_Planned ON crm.Activities(Status, ActivityAt) INCLUDE (UserId, ReminderMinutes) WHERE IsDeleted = 0;
GO

CREATE TABLE core.NotificationPreferences (
    UserId    BIGINT NOT NULL CONSTRAINT FK_NotificationPreferences_User REFERENCES sec.Users(Id) ON DELETE CASCADE,
    Type      VARCHAR(50) NOT NULL,
    InApp     BIT NOT NULL,
    Email     BIT NOT NULL,
    UpdatedAt DATETIME2(3) NOT NULL CONSTRAINT DF_NotificationPreferences_UpdatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_NotificationPreferences PRIMARY KEY (UserId, Type)
);

CREATE INDEX IX_Notifications_UserType ON core.Notifications(UserId, Type, CreatedAt DESC);
CREATE INDEX IX_Notifications_CreatedAt ON core.Notifications(CreatedAt);
CREATE INDEX IX_SyncLogs_CreatedAt ON intg.IntegrationSyncLogs(CreatedAt) INCLUDE (Status);
CREATE INDEX IX_RefreshTokens_UserFamily ON sec.RefreshTokens(UserId, FamilyId) INCLUDE (RevokedAt, ExpiresAt, CreatedAt);
GO

INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('NOTIFICATION_EMAIL', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Thông báo hệ thống (e-mail)',
 N'[xFlow CRM] {{title}}',
 N'<p>Xin chào {{fullName}},</p><p><b>{{title}}</b></p><p>{{body}}</p><p><a href="{{url}}">Mở trong xFlow CRM</a></p><p style="color:#64748b;font-size:12px">Bạn nhận e-mail này vì đã bật nhận e-mail cho loại thông báo {{type}}. Có thể tắt trong mục Thông báo &gt; Tùy chọn.</p>'),
('NOTIFICATION_EMAIL', 'EMAIL', 'TRANSACTIONAL', 'en', N'System notification (e-mail)',
 N'[xFlow CRM] {{title}}',
 N'<p>Hello {{fullName}},</p><p><b>{{title}}</b></p><p>{{body}}</p><p><a href="{{url}}">Open in xFlow CRM</a></p><p style="color:#64748b;font-size:12px">You receive this e-mail because e-mail is turned on for notification type {{type}}. You can turn it off under Notifications &gt; Preferences.</p>');
GO

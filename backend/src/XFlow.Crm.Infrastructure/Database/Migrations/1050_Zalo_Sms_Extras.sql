-- =============================================================
-- 1050 Zalo OA & SMS extras
--  * mkt.ZaloOaConnections: the connected Zalo Official Account (single row): OAuth v4 access / refresh tokens (encrypted with
--    ISecretProtector), expiry times, status (CONNECTED / REFRESH_FAILED / EXPIRED / DISCONNECTED) and the last refresh error.
--  * mkt.ZaloOauthStates: pending OAuth authorisations (state + encrypted PKCE code_verifier, single use, 15 minutes).
--  * mkt.ZnsTemplates: ZNS templates synced from Zalo (status, quality, parameters) used to map / validate CRM templates.
--  * mkt.ProviderCallbacks: every provider callback received (Zalo OA webhook, eSMS delivery report), de-duplicated by payload hash.
--  * mkt.ZaloUsers: Zalo user id <-> phone mapping learned from ZNS delivery reports, user_submit_info and follow events.
--  * mkt.InboundMessages: customer messages received through the OA (replies), linked to the lead / contact and the CRM activity.
--  * mkt.OtpChallenges: one-time codes sent by SMS (HMAC-hashed code, expiry, attempts).
--  * mkt.PhoneVerifications: phone numbers verified by portal users with an OTP.
--  * mkt.ContactReminderPreferences: per contact opt-in for appointment / payment-due reminders by Zalo ZNS / SMS.
--  * SMS templates OTP_VERIFY, CUSTOMER_APPOINTMENT_REMINDER, CUSTOMER_PAYMENT_REMINDER (vi / en).
--  Settings rows messaging.smsBudget and messaging.customerReminders are written by the application (absent = defaults).
-- =============================================================
CREATE TABLE mkt.ZaloOaConnections (
    Id                     INT NOT NULL CONSTRAINT PK_ZaloOaConnections PRIMARY KEY CONSTRAINT CK_ZaloOaConnections_Single CHECK (Id = 1),
    OaId                   VARCHAR(50) NULL,
    OaName                 NVARCHAR(200) NULL,
    AccessTokenEnc         NVARCHAR(MAX) NULL,
    RefreshTokenEnc        NVARCHAR(MAX) NULL,
    AccessTokenExpiresAt   DATETIME2(3) NULL,
    RefreshTokenExpiresAt  DATETIME2(3) NULL,
    Status                 VARCHAR(20) NOT NULL CONSTRAINT CK_ZaloOaConnections_Status CHECK (Status IN ('CONNECTED','REFRESH_FAILED','EXPIRED','DISCONNECTED')),
    LastRefreshedAt        DATETIME2(3) NULL,
    LastRefreshError       NVARCHAR(1000) NULL,
    ConsecutiveFailures    INT NOT NULL CONSTRAINT DF_ZaloOaConnections_Failures DEFAULT 0,
    ConnectedAt            DATETIME2(3) NULL,
    ConnectedBy            BIGINT NULL CONSTRAINT FK_ZaloOaConnections_User REFERENCES sec.Users(Id),
    UpdatedAt              DATETIME2(3) NOT NULL CONSTRAINT DF_ZaloOaConnections_UpdatedAt DEFAULT SYSUTCDATETIME()
);

CREATE TABLE mkt.ZaloOauthStates (
    State            VARCHAR(64) NOT NULL CONSTRAINT PK_ZaloOauthStates PRIMARY KEY,
    CodeVerifierEnc  NVARCHAR(1000) NOT NULL,
    RedirectUri      NVARCHAR(500) NOT NULL,
    UserId           BIGINT NOT NULL CONSTRAINT FK_ZaloOauthStates_User REFERENCES sec.Users(Id),
    CreatedAt        DATETIME2(3) NOT NULL CONSTRAINT DF_ZaloOauthStates_CreatedAt DEFAULT SYSUTCDATETIME(),
    ExpiresAt        DATETIME2(3) NOT NULL,
    UsedAt           DATETIME2(3) NULL
);

CREATE TABLE mkt.ZnsTemplates (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_ZnsTemplates PRIMARY KEY,
    ZaloTemplateId  VARCHAR(50) NOT NULL CONSTRAINT UQ_ZnsTemplates UNIQUE,
    Name            NVARCHAR(300) NOT NULL,
    Status          VARCHAR(30) NOT NULL,          -- ENABLE, PENDING_REVIEW, REJECT, DISABLE, DELETE
    Quality         VARCHAR(20) NULL,              -- HIGH, MEDIUM, LOW, UNDEFINED
    Tag             VARCHAR(30) NULL,              -- TRANSACTION, CUSTOMER_CARE, PROMOTION, OTP
    Price           DECIMAL(18,2) NULL,
    PreviewUrl      NVARCHAR(1000) NULL,
    ParamsJson      NVARCHAR(MAX) NULL,            -- [{name, require, type, maxLength, minLength, acceptNull}]
    IsAvailable     BIT NOT NULL CONSTRAINT DF_ZnsTemplates_Available DEFAULT 1, -- still returned by Zalo at the last sync
    SyncedAt        DATETIME2(3) NOT NULL,
    CreatedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_ZnsTemplates_CreatedAt DEFAULT SYSUTCDATETIME()
);

CREATE TABLE mkt.ProviderCallbacks (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_ProviderCallbacks PRIMARY KEY,
    Provider       VARCHAR(20) NOT NULL,           -- ZALO_OA, ESMS
    EventName      VARCHAR(60) NULL,
    PayloadHash    VARBINARY(32) NOT NULL,
    PayloadJson    NVARCHAR(MAX) NULL,
    DeliveryLogId  BIGINT NULL CONSTRAINT FK_ProviderCallbacks_Log REFERENCES mkt.MessageDeliveryLogs(Id),
    Outcome        VARCHAR(20) NOT NULL,           -- APPLIED, IGNORED, UNMATCHED, INBOUND
    Note           NVARCHAR(500) NULL,
    ReceivedAt     DATETIME2(3) NOT NULL CONSTRAINT DF_ProviderCallbacks_ReceivedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_ProviderCallbacks UNIQUE (Provider, PayloadHash)
);
CREATE INDEX IX_ProviderCallbacks_Received ON mkt.ProviderCallbacks(ReceivedAt DESC);

CREATE TABLE mkt.ZaloUsers (
    ZaloUserId   VARCHAR(64) NOT NULL CONSTRAINT PK_ZaloUsers PRIMARY KEY,
    Phone        VARCHAR(20) NULL,                -- 84xxxxxxxxx
    Source       VARCHAR(30) NOT NULL,            -- ZNS_DELIVERY, SUBMIT_INFO, FOLLOW, MESSAGE
    IsFollower   BIT NULL,
    FirstSeenAt  DATETIME2(3) NOT NULL CONSTRAINT DF_ZaloUsers_First DEFAULT SYSUTCDATETIME(),
    LastSeenAt   DATETIME2(3) NOT NULL CONSTRAINT DF_ZaloUsers_Last DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_ZaloUsers_Phone ON mkt.ZaloUsers(Phone) WHERE Phone IS NOT NULL;

CREATE TABLE mkt.InboundMessages (
    Id                    BIGINT IDENTITY(1,1) CONSTRAINT PK_InboundMessages PRIMARY KEY,
    Channel               VARCHAR(10) NOT NULL,
    ProviderUserId        VARCHAR(64) NULL,
    ProviderMessageId     VARCHAR(100) NULL,
    Phone                 VARCHAR(20) NULL,
    EntityType            VARCHAR(20) NULL,        -- LEAD, CONTACT
    EntityId              BIGINT NULL,
    CustomerId            BIGINT NULL,
    MessageType           VARCHAR(40) NOT NULL,     -- user_send_text, user_send_image ...
    Text                  NVARCHAR(4000) NULL,
    AttachmentsJson       NVARCHAR(MAX) NULL,
    RelatedDeliveryLogId  BIGINT NULL CONSTRAINT FK_InboundMessages_Log REFERENCES mkt.MessageDeliveryLogs(Id),
    CampaignId            BIGINT NULL,
    ActivityId            BIGINT NULL CONSTRAINT FK_InboundMessages_Activity REFERENCES crm.Activities(Id),
    ReceivedAt            DATETIME2(3) NOT NULL
);
CREATE UNIQUE INDEX UX_InboundMessages_Provider ON mkt.InboundMessages(Channel, ProviderMessageId) WHERE ProviderMessageId IS NOT NULL;
CREATE INDEX IX_InboundMessages_Entity ON mkt.InboundMessages(EntityType, EntityId, ReceivedAt DESC);

CREATE TABLE mkt.OtpChallenges (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_OtpChallenges PRIMARY KEY,
    Purpose        VARCHAR(30) NOT NULL,
    Phone          VARCHAR(20) NOT NULL,           -- 84xxxxxxxxx
    UserId         BIGINT NULL CONSTRAINT FK_OtpChallenges_User REFERENCES sec.Users(Id),
    CodeHash       VARBINARY(32) NOT NULL,
    ExpiresAt      DATETIME2(3) NOT NULL,
    Attempts       INT NOT NULL CONSTRAINT DF_OtpChallenges_Attempts DEFAULT 0,
    MaxAttempts    INT NOT NULL,
    ConsumedAt     DATETIME2(3) NULL,
    InvalidatedAt  DATETIME2(3) NULL,
    DeliveryLogId  BIGINT NULL,
    IpAddress      VARCHAR(64) NULL,
    CreatedAt      DATETIME2(3) NOT NULL
);
CREATE INDEX IX_OtpChallenges_Phone ON mkt.OtpChallenges(Phone, CreatedAt DESC);
CREATE INDEX IX_OtpChallenges_User ON mkt.OtpChallenges(UserId, Purpose, CreatedAt DESC) WHERE UserId IS NOT NULL;

CREATE TABLE mkt.PhoneVerifications (
    UserId      BIGINT NOT NULL CONSTRAINT PK_PhoneVerifications PRIMARY KEY CONSTRAINT FK_PhoneVerifications_User REFERENCES sec.Users(Id),
    Phone       VARCHAR(20) NOT NULL,
    VerifiedAt  DATETIME2(3) NOT NULL
);

CREATE TABLE mkt.ContactReminderPreferences (
    ContactId              BIGINT NOT NULL CONSTRAINT PK_ContactReminderPreferences PRIMARY KEY CONSTRAINT FK_ContactReminderPreferences_Contact REFERENCES crm.Contacts(Id),
    AppointmentReminders   BIT NOT NULL,
    PaymentReminders       BIT NOT NULL,
    Channel                VARCHAR(20) NOT NULL CONSTRAINT CK_ContactReminderPreferences_Channel CHECK (Channel IN ('ZALO','SMS','ZALO_THEN_SMS')),
    Phone                  VARCHAR(20) NULL,       -- phone verified by the customer on the portal (84xxxxxxxxx); null = the contact's phone
    Source                 VARCHAR(10) NOT NULL CONSTRAINT CK_ContactReminderPreferences_Source CHECK (Source IN ('STAFF','PORTAL')),
    OptInAt                DATETIME2(3) NULL,
    UpdatedAt              DATETIME2(3) NOT NULL,
    UpdatedBy              BIGINT NULL
);
GO

INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Body) VALUES
('OTP_VERIFY', 'SMS', 'TRANSACTIONAL', 'vi', N'Mã OTP xác thực số điện thoại', N'Ma xac thuc xFlow cua ban la {{code}}, hieu luc {{minutes}} phut. Khong chia se ma nay cho bat ky ai.'),
('OTP_VERIFY', 'SMS', 'TRANSACTIONAL', 'en', N'Phone verification OTP', N'Your xFlow verification code is {{code}}, valid for {{minutes}} minutes. Do not share this code.'),
('CUSTOMER_APPOINTMENT_REMINDER', 'SMS', 'TRANSACTIONAL', 'vi', N'Nhắc lịch hẹn cho khách hàng', N'xFlow nhac lich: {{subject}} luc {{startAt}}{{locationText}}. Lien he {{ownerName}} neu can doi lich.'),
('CUSTOMER_APPOINTMENT_REMINDER', 'SMS', 'TRANSACTIONAL', 'en', N'Customer appointment reminder', N'xFlow reminder: {{subject}} at {{startAt}}{{locationText}}. Contact {{ownerName}} to reschedule.'),
('CUSTOMER_PAYMENT_REMINDER', 'SMS', 'TRANSACTIONAL', 'vi', N'Nhắc thanh toán cho khách hàng', N'xFlow thong bao: HD {{contractCode}} - {{installmentName}} con {{amount}} VND, han thanh toan {{dueDate}}. Xin cam on.'),
('CUSTOMER_PAYMENT_REMINDER', 'SMS', 'TRANSACTIONAL', 'en', N'Customer payment reminder', N'xFlow notice: contract {{contractCode}} - {{installmentName}}: {{amount}} VND due on {{dueDate}}. Thank you.');
GO

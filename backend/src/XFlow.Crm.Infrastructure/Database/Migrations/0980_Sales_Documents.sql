-- =============================================================
-- 0980 Sales documents
--   * quotation email (per-recipient signed public links) and view tracking
--   * contract e-signature requests (provider envelopes, status, callbacks)
--   * contract appendices (number, effective date, changed items, approval with separation of duties)
--   * payment proofs sent by customers from the portal (files: core.Files entity PAYMENT_PROOF)
--   * bank statement import (CSV/XLSX) into sales.BankTransactions
-- =============================================================

-- ---------------------------------------------------------------- quotation links / views / emails
CREATE TABLE sales.QuotationShareLinks (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_QuotationShareLinks PRIMARY KEY,
    QuotationId    BIGINT NOT NULL CONSTRAINT FK_QuotationShareLinks_Quotation REFERENCES sales.Quotations(Id),
    NonceHash      VARBINARY(32) NOT NULL,              -- SHA-256 of the token nonce (the token itself is never stored)
    Language       VARCHAR(5) NOT NULL CONSTRAINT DF_QuotationShareLinks_Lang DEFAULT 'vi'
                   CONSTRAINT CK_QuotationShareLinks_Lang CHECK (Language IN ('vi','en')),
    ContactId      BIGINT NULL CONSTRAINT FK_QuotationShareLinks_Contact REFERENCES crm.Contacts(Id),
    RecipientEmail NVARCHAR(256) NULL,
    ExpiresAt      DATETIME2(3) NOT NULL,
    RevokedAt      DATETIME2(3) NULL,
    RevokedBy      BIGINT NULL CONSTRAINT FK_QuotationShareLinks_RevokedBy REFERENCES sec.Users(Id),
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_QuotationShareLinks_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL CONSTRAINT FK_QuotationShareLinks_CreatedBy REFERENCES sec.Users(Id)
);
CREATE INDEX IX_QuotationShareLinks_Quotation ON sales.QuotationShareLinks(QuotationId);

CREATE TABLE sales.QuotationViews (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_QuotationViews PRIMARY KEY,
    QuotationId BIGINT NOT NULL CONSTRAINT FK_QuotationViews_Quotation REFERENCES sales.Quotations(Id),
    LinkId      BIGINT NOT NULL CONSTRAINT FK_QuotationViews_Link REFERENCES sales.QuotationShareLinks(Id),
    Kind        VARCHAR(10) NOT NULL CONSTRAINT CK_QuotationViews_Kind CHECK (Kind IN ('VIEW','PDF')),
    ViewedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_QuotationViews_ViewedAt DEFAULT SYSUTCDATETIME(),
    IpHash      CHAR(64) NULL,                          -- HMAC of the viewer IP (no clear IP stored)
    UserAgent   NVARCHAR(500) NULL
);
CREATE INDEX IX_QuotationViews_Quotation ON sales.QuotationViews(QuotationId, ViewedAt);

CREATE TABLE sales.QuotationEmails (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_QuotationEmails PRIMARY KEY,
    QuotationId   BIGINT NOT NULL CONSTRAINT FK_QuotationEmails_Quotation REFERENCES sales.Quotations(Id),
    ContactId     BIGINT NULL CONSTRAINT FK_QuotationEmails_Contact REFERENCES crm.Contacts(Id),
    Recipient     NVARCHAR(256) NOT NULL,
    TemplateCode  VARCHAR(80) NOT NULL,
    Language      VARCHAR(5) NOT NULL,
    Subject       NVARCHAR(300) NULL,
    LinkId        BIGINT NULL CONSTRAINT FK_QuotationEmails_Link REFERENCES sales.QuotationShareLinks(Id),
    DeliveryLogId BIGINT NULL CONSTRAINT FK_QuotationEmails_DeliveryLog REFERENCES mkt.MessageDeliveryLogs(Id),
    Status        VARCHAR(20) NOT NULL,                 -- status returned by the messaging pipeline (SENT, BLOCKED, FAILED)
    BlockReason   VARCHAR(40) NULL,
    Error         NVARCHAR(2000) NULL,
    AttachedPdf   BIT NOT NULL,
    SentAt        DATETIME2(3) NOT NULL CONSTRAINT DF_QuotationEmails_SentAt DEFAULT SYSUTCDATETIME(),
    SentBy        BIGINT NULL CONSTRAINT FK_QuotationEmails_SentBy REFERENCES sec.Users(Id)
);
CREATE INDEX IX_QuotationEmails_Quotation ON sales.QuotationEmails(QuotationId, SentAt);
GO

-- Email templates for sending a quotation (editable in Messaging > Templates; codes starting with QUOTATION are offered in the send dialog)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body) VALUES
('QUOTATION_SEND', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Gửi báo giá cho khách hàng',
 N'Báo giá {{quotationCode}} - {{quotationTitle}}',
 N'<p>Kính gửi {{contactName}},</p><p>{{companyName}} trân trọng gửi Quý công ty <b>{{customerName}}</b> báo giá <b>{{quotationCode}}</b> – {{quotationTitle}}, tổng giá trị <b>{{totalAmount}}</b>, hiệu lực đến {{validUntil}}.</p><p>{{message}}</p><p>Quý khách có thể xem báo giá trực tuyến tại: <a href="{{viewUrl}}">{{viewUrl}}</a> (liên kết có hiệu lực đến {{linkExpiresAt}}). Bản PDF được đính kèm email này.</p><p>Trân trọng,<br/>{{senderName}}<br/>{{companyName}}</p>'),
('QUOTATION_SEND', 'EMAIL', 'TRANSACTIONAL', 'en', N'Quotation to customer',
 N'Quotation {{quotationCode}} - {{quotationTitle}}',
 N'<p>Dear {{contactName}},</p><p>{{companyName}} is pleased to send <b>{{customerName}}</b> quotation <b>{{quotationCode}}</b> – {{quotationTitle}}, total <b>{{totalAmount}}</b>, valid until {{validUntil}}.</p><p>{{message}}</p><p>You can view the quotation online at: <a href="{{viewUrl}}">{{viewUrl}}</a> (link valid until {{linkExpiresAt}}). The PDF is attached to this email.</p><p>Best regards,<br/>{{senderName}}<br/>{{companyName}}</p>');
GO

-- ---------------------------------------------------------------- e-signature requests
CREATE TABLE sales.ContractESignRequests (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_ContractESignRequests PRIMARY KEY,
    ContractId     BIGINT NOT NULL CONSTRAINT FK_ContractESignRequests_Contract REFERENCES sales.Contracts(Id),
    Provider       VARCHAR(50) NOT NULL,
    DocumentId     NVARCHAR(200) NOT NULL,
    FileId         BIGINT NULL CONSTRAINT FK_ContractESignRequests_File REFERENCES core.Files(Id),
    FileName       NVARCHAR(260) NOT NULL,
    SignersJson    NVARCHAR(MAX) NOT NULL,
    SigningUrl     NVARCHAR(1000) NULL,
    Status         VARCHAR(20) NOT NULL
                   CONSTRAINT CK_ContractESignRequests_Status CHECK (Status IN ('SENT','PARTIALLY_SIGNED','SIGNED','DECLINED','EXPIRED','CANCELLED','FAILED')),
    SignedAt       DATETIME2(3) NULL,
    LastError      NVARCHAR(1000) NULL,
    LastCheckedAt  DATETIME2(3) NULL,
    CompletedAt    DATETIME2(3) NULL,
    RequestedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_ContractESignRequests_RequestedAt DEFAULT SYSUTCDATETIME(),
    RequestedBy    BIGINT NULL CONSTRAINT FK_ContractESignRequests_RequestedBy REFERENCES sec.Users(Id)
);
CREATE UNIQUE INDEX UX_ContractESignRequests_Document ON sales.ContractESignRequests(Provider, DocumentId);
CREATE INDEX IX_ContractESignRequests_Contract ON sales.ContractESignRequests(ContractId, RequestedAt);
GO

-- ---------------------------------------------------------------- contract appendices
CREATE TABLE sales.ContractAppendices (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_ContractAppendices PRIMARY KEY,
    ContractId     BIGINT NOT NULL CONSTRAINT FK_ContractAppendices_Contract REFERENCES sales.Contracts(Id),
    AppendixNumber NVARCHAR(50) NOT NULL,
    Title          NVARCHAR(300) NOT NULL,
    EffectiveDate  DATE NOT NULL,
    Reason         NVARCHAR(2000) NOT NULL,
    ValueDelta     DECIMAL(18,2) NOT NULL CONSTRAINT DF_ContractAppendices_ValueDelta DEFAULT 0,
    Status         VARCHAR(20) NOT NULL CONSTRAINT DF_ContractAppendices_Status DEFAULT 'DRAFT'
                   CONSTRAINT CK_ContractAppendices_Status CHECK (Status IN ('DRAFT','PENDING_APPROVAL','APPROVED','REJECTED','CANCELLED')),
    SubmittedAt    DATETIME2(3) NULL,
    SubmittedBy    BIGINT NULL CONSTRAINT FK_ContractAppendices_SubmittedBy REFERENCES sec.Users(Id),
    DecidedAt      DATETIME2(3) NULL,
    DecidedBy      BIGINT NULL CONSTRAINT FK_ContractAppendices_DecidedBy REFERENCES sec.Users(Id),
    DecisionNote   NVARCHAR(1000) NULL,
    IsDeleted      BIT NOT NULL CONSTRAINT DF_ContractAppendices_IsDeleted DEFAULT 0,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_ContractAppendices_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL CONSTRAINT FK_ContractAppendices_CreatedBy REFERENCES sec.Users(Id),
    UpdatedAt      DATETIME2(3) NULL,
    UpdatedBy      BIGINT NULL,
    RowVersion     ROWVERSION
);
CREATE UNIQUE INDEX UX_ContractAppendices_Number ON sales.ContractAppendices(ContractId, AppendixNumber) WHERE IsDeleted = 0;

CREATE TABLE sales.ContractAppendixItems (
    Id              BIGINT IDENTITY(1,1) CONSTRAINT PK_ContractAppendixItems PRIMARY KEY,
    AppendixId      BIGINT NOT NULL CONSTRAINT FK_ContractAppendixItems_Appendix REFERENCES sales.ContractAppendices(Id),
    LineNumber      INT NOT NULL,
    ItemDescription NVARCHAR(500) NOT NULL,
    OldValue        NVARCHAR(1000) NULL,
    NewValue        NVARCHAR(1000) NOT NULL,
    AmountDelta     DECIMAL(18,2) NOT NULL CONSTRAINT DF_ContractAppendixItems_AmountDelta DEFAULT 0
);
CREATE INDEX IX_ContractAppendixItems_Appendix ON sales.ContractAppendixItems(AppendixId, LineNumber);
GO

-- ---------------------------------------------------------------- payment proofs (from the customer portal)
CREATE TABLE sales.PaymentProofs (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_PaymentProofs PRIMARY KEY,
    ContractId        BIGINT NOT NULL CONSTRAINT FK_PaymentProofs_Contract REFERENCES sales.Contracts(Id),
    PaymentScheduleId BIGINT NOT NULL CONSTRAINT FK_PaymentProofs_Schedule REFERENCES sales.PaymentSchedules(Id),
    CustomerId        BIGINT NOT NULL CONSTRAINT FK_PaymentProofs_Customer REFERENCES crm.Customers(Id),
    Amount            DECIMAL(18,2) NOT NULL CONSTRAINT CK_PaymentProofs_Amount CHECK (Amount > 0),
    PaidAt            DATETIME2(3) NOT NULL,
    ReferenceNo       NVARCHAR(100) NULL,
    Note              NVARCHAR(1000) NULL,
    Status            VARCHAR(20) NOT NULL CONSTRAINT DF_PaymentProofs_Status DEFAULT 'SUBMITTED'
                      CONSTRAINT CK_PaymentProofs_Status CHECK (Status IN ('SUBMITTED','RECORDED','REJECTED')),
    PaymentId         BIGINT NULL CONSTRAINT FK_PaymentProofs_Payment REFERENCES sales.Payments(Id),
    RejectReason      NVARCHAR(500) NULL,
    SubmittedBy       BIGINT NULL CONSTRAINT FK_PaymentProofs_SubmittedBy REFERENCES sec.Users(Id),
    ProcessedAt       DATETIME2(3) NULL,
    ProcessedBy       BIGINT NULL CONSTRAINT FK_PaymentProofs_ProcessedBy REFERENCES sec.Users(Id),
    IsDeleted         BIT NOT NULL CONSTRAINT DF_PaymentProofs_IsDeleted DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentProofs_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_PaymentProofs_Contract ON sales.PaymentProofs(ContractId, Status);
CREATE INDEX IX_PaymentProofs_Customer ON sales.PaymentProofs(CustomerId, CreatedAt);
CREATE INDEX IX_PaymentProofs_Payment ON sales.PaymentProofs(PaymentId) WHERE PaymentId IS NOT NULL;
GO

-- ---------------------------------------------------------------- bank statement import
CREATE TABLE sales.BankStatementImports (
    Id             BIGINT IDENTITY(1,1) CONSTRAINT PK_BankStatementImports PRIMARY KEY,
    FileName       NVARCHAR(260) NOT NULL,
    Sha256         CHAR(64) NOT NULL,
    AccountNumber  NVARCHAR(50) NULL,
    MappingJson    NVARCHAR(MAX) NOT NULL,
    TotalRows      INT NOT NULL,
    ImportedCount  INT NOT NULL,
    DuplicateCount INT NOT NULL,
    SkippedCount   INT NOT NULL,
    ErrorCount     INT NOT NULL,
    ErrorsJson     NVARCHAR(MAX) NULL,
    CreatedAt      DATETIME2(3) NOT NULL CONSTRAINT DF_BankStatementImports_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy      BIGINT NULL CONSTRAINT FK_BankStatementImports_CreatedBy REFERENCES sec.Users(Id)
);
GO

ALTER TABLE sales.BankTransactions ADD
    Source   VARCHAR(20) NOT NULL CONSTRAINT DF_BankTransactions_Source DEFAULT 'WEBHOOK'
             CONSTRAINT CK_BankTransactions_Source CHECK (Source IN ('WEBHOOK','IMPORT')),
    ImportId BIGINT NULL CONSTRAINT FK_BankTransactions_Import REFERENCES sales.BankStatementImports(Id);
GO

-- payments recorded from an imported statement line keep their origin
ALTER TABLE sales.Payments DROP CONSTRAINT CK_Payments_Source;
ALTER TABLE sales.Payments ADD CONSTRAINT CK_Payments_Source CHECK (Source IN ('MANUAL','BANK_WEBHOOK','BANK_IMPORT','GATEWAY'));
GO

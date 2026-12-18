-- =============================================================
-- 0950 Support / SLA improvements
--  * Support package (BASIC / STANDARD / PREMIUM) on the contract and on SLA policies: a ticket's SLA policy is chosen from
--    the package of the customer's active contract (policies without a package remain the default rule).
--  * sup.TicketSlaAlerts: one row per ticket, SLA kind (RESPONSE / RESOLUTION), level (WARNING / ESCALATION) and deadline,
--    so warnings and breach escalations are raised exactly once per deadline (unique index = idempotency key).
--  * Agreed ticket deadline: staff propose a due date, the customer accepts / declines it on the portal (or staff record the
--    customer's answer); the accepted date is stored on the ticket and an overdue agreed deadline notifies the assignee once.
--  * Ticket conversion to an upgrade opportunity or change request / upgrade project, linked both ways (sup.TicketConversions).
--  * SUPPORT_MANAGER role: receives SLA escalations.
-- =============================================================
ALTER TABLE sales.Contracts ADD SupportPackage VARCHAR(20) NULL
    CONSTRAINT CK_Contracts_SupportPackage CHECK (SupportPackage IN ('BASIC','STANDARD','PREMIUM'));
ALTER TABLE sup.SlaPolicies ADD SupportPackage VARCHAR(20) NULL
    CONSTRAINT CK_SlaPolicies_SupportPackage CHECK (SupportPackage IN ('BASIC','STANDARD','PREMIUM'));
ALTER TABLE sup.Tickets ADD
    SupportPackage              VARCHAR(20) NULL,      -- package the SLA policy was chosen with (snapshot)
    AgreedDueDate               DATE NULL,             -- Vietnam calendar day agreed with the customer
    AgreedDueProposalId         BIGINT NULL,
    AgreedDueOverdueNotifiedFor DATE NULL;             -- agreed date for which the overdue notification was sent
ALTER TABLE sup.ChangeRequests ADD Kind VARCHAR(20) NOT NULL CONSTRAINT DF_ChangeRequests_Kind DEFAULT 'CHANGE'
    CONSTRAINT CK_ChangeRequests_Kind CHECK (Kind IN ('CHANGE','UPGRADE_PROJECT'));
GO

CREATE TABLE sup.TicketSlaAlerts (
    Id        BIGINT IDENTITY(1,1) CONSTRAINT PK_TicketSlaAlerts PRIMARY KEY,
    TicketId  BIGINT NOT NULL CONSTRAINT FK_TicketSlaAlerts_Ticket REFERENCES sup.Tickets(Id),
    Kind      VARCHAR(10) NOT NULL CONSTRAINT CK_TicketSlaAlerts_Kind CHECK (Kind IN ('RESPONSE','RESOLUTION')),
    Level     VARCHAR(10) NOT NULL CONSTRAINT CK_TicketSlaAlerts_Level CHECK (Level IN ('WARNING','ESCALATION')),
    DueAt     DATETIME2(3) NOT NULL,
    UsedPercent INT NULL,
    NotifiedUserIds NVARCHAR(1000) NULL,
    RaisedAt  DATETIME2(3) NOT NULL CONSTRAINT DF_TicketSlaAlerts_RaisedAt DEFAULT SYSUTCDATETIME()
);
CREATE UNIQUE INDEX UX_TicketSlaAlerts_Key ON sup.TicketSlaAlerts(TicketId, Kind, Level, DueAt);
GO

-- earlier scans deduplicated through sup.TicketHistory (Field SlaWarning*/SlaBreach*, Note = deadline): keep them raised once
INSERT INTO sup.TicketSlaAlerts (TicketId, Kind, Level, DueAt, RaisedAt)
SELECT DISTINCT x.TicketId, x.Kind, x.Level, x.DueAt, x.ChangedAt FROM (
    SELECT h.TicketId,
           CASE WHEN h.Field LIKE '%RESPONSE' THEN 'RESPONSE' ELSE 'RESOLUTION' END AS Kind,
           CASE WHEN h.Field LIKE 'SlaWarning%' THEN 'WARNING' ELSE 'ESCALATION' END AS Level,
           COALESCE(TRY_CONVERT(DATETIME2(3), h.Note, 127), CASE WHEN h.Field LIKE '%RESPONSE' THEN t.FirstResponseDueAt ELSE t.ResolutionDueAt END) AS DueAt,
           MIN(h.ChangedAt) OVER (PARTITION BY h.TicketId, h.Field, h.Note) AS ChangedAt
    FROM sup.TicketHistory h JOIN sup.Tickets t ON t.Id = h.TicketId
    WHERE h.Field IN ('SlaWarningRESPONSE','SlaWarningRESOLUTION','SlaBreachRESPONSE','SlaBreachRESOLUTION')
) x WHERE x.DueAt IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM sup.TicketSlaAlerts a WHERE a.TicketId = x.TicketId AND a.Kind = x.Kind AND a.Level = x.Level AND a.DueAt = x.DueAt);
GO

CREATE TABLE sup.TicketDueDateProposals (
    Id               BIGINT IDENTITY(1,1) CONSTRAINT PK_TicketDueDateProposals PRIMARY KEY,
    TicketId         BIGINT NOT NULL CONSTRAINT FK_TicketDueDateProposals_Ticket REFERENCES sup.Tickets(Id),
    ProposedDate     DATE NOT NULL,
    Reason           NVARCHAR(1000) NOT NULL,      -- shown to the customer
    Status           VARCHAR(12) NOT NULL CONSTRAINT DF_TicketDueDateProposals_Status DEFAULT 'PENDING'
                     CONSTRAINT CK_TicketDueDateProposals_Status CHECK (Status IN ('PENDING','ACCEPTED','DECLINED','WITHDRAWN','SUPERSEDED')),
    ProposedBy       BIGINT NOT NULL CONSTRAINT FK_TicketDueDateProposals_ProposedBy REFERENCES sec.Users(Id),
    ProposedAt       DATETIME2(3) NOT NULL CONSTRAINT DF_TicketDueDateProposals_ProposedAt DEFAULT SYSUTCDATETIME(),
    RespondedBy      BIGINT NULL CONSTRAINT FK_TicketDueDateProposals_RespondedBy REFERENCES sec.Users(Id),
    RespondedAt      DATETIME2(3) NULL,
    ResponseChannel  VARCHAR(10) NULL CONSTRAINT CK_TicketDueDateProposals_Channel CHECK (ResponseChannel IN ('PORTAL','STAFF')),
    CustomerContact  NVARCHAR(200) NULL,           -- who agreed / declined when staff record the answer (phone, meeting, e-mail)
    ResponseNote     NVARCHAR(1000) NULL
);
CREATE INDEX IX_TicketDueDateProposals_Ticket ON sup.TicketDueDateProposals(TicketId, ProposedAt);
CREATE UNIQUE INDEX UX_TicketDueDateProposals_Pending ON sup.TicketDueDateProposals(TicketId) WHERE Status = 'PENDING';
ALTER TABLE sup.Tickets ADD CONSTRAINT FK_Tickets_AgreedDueProposal FOREIGN KEY (AgreedDueProposalId) REFERENCES sup.TicketDueDateProposals(Id);
CREATE INDEX IX_Tickets_AgreedDue ON sup.Tickets(AgreedDueDate) INCLUDE (Status, AgreedDueOverdueNotifiedFor) WHERE IsDeleted = 0 AND AgreedDueDate IS NOT NULL;
GO

CREATE TABLE sup.TicketConversions (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_TicketConversions PRIMARY KEY,
    TicketId    BIGINT NOT NULL CONSTRAINT FK_TicketConversions_Ticket REFERENCES sup.Tickets(Id),
    TargetType  VARCHAR(20) NOT NULL CONSTRAINT CK_TicketConversions_Type CHECK (TargetType IN ('OPPORTUNITY','CHANGE_REQUEST')),
    TargetId    BIGINT NOT NULL,
    Note        NVARCHAR(1000) NULL,
    CreatedBy   BIGINT NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_TicketConversions_CreatedAt DEFAULT SYSUTCDATETIME()
);
CREATE INDEX IX_TicketConversions_Ticket ON sup.TicketConversions(TicketId);
CREATE UNIQUE INDEX UX_TicketConversions_Target ON sup.TicketConversions(TargetType, TargetId);

-- change requests created from tickets before this migration are conversions too
INSERT INTO sup.TicketConversions (TicketId, TargetType, TargetId, CreatedBy, CreatedAt)
SELECT cr.TicketId, 'CHANGE_REQUEST', cr.Id, cr.CreatedBy, cr.CreatedAt FROM sup.ChangeRequests cr
WHERE cr.TicketId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM sup.TicketConversions x WHERE x.TargetType = 'CHANGE_REQUEST' AND x.TargetId = cr.Id);
GO

-- support manager role: receives SLA escalations, manages SLA, tickets and change requests, can open upgrade opportunities
IF NOT EXISTS (SELECT 1 FROM sec.Roles WHERE Code = 'SUPPORT_MANAGER')
    INSERT INTO sec.Roles (Code, Name, IsSystem, DataScope) VALUES ('SUPPORT_MANAGER', N'Trưởng nhóm hỗ trợ', 1, 'ALL');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES
('SUPPORT_MANAGER','tickets.%'),('SUPPORT_MANAGER','sla.manage'),('SUPPORT_MANAGER','kb.manage'),('SUPPORT_MANAGER','change_requests.manage'),
('SUPPORT_MANAGER','customers.view'),('SUPPORT_MANAGER','contracts.view'),('SUPPORT_MANAGER','projects.view'),('SUPPORT_MANAGER','products.view'),
('SUPPORT_MANAGER','tasks.%'),('SUPPORT_MANAGER','activities.manage'),('SUPPORT_MANAGER','dashboard.view'),('SUPPORT_MANAGER','users.view'),
('SUPPORT_MANAGER','opportunities.view'),('SUPPORT_MANAGER','opportunities.create');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

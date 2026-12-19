-- =============================================================
-- 0320 Payment refunds / reversals
--  * sales.PaymentAllocations: how much of each confirmed payment was applied to each installment (written on confirmation),
--    so a refund can reverse exactly the installments the payment paid (latest installment first).
--    Backfill: from the PAYMENT_CONFIRMED audit rows (NewValues.allocations), else the payment's own installment.
--  * sales.PaymentRefunds: refund requests (PENDING_APPROVAL → CONFIRMED | REJECTED), amounts in whole VND.
--  * sales.Payments.RefundedAmount (sum of confirmed refunds) and status REFUNDED (fully refunded).
--  * sales.Contracts.DeploymentConditionLostAt: set when a refund makes a deployment-ready contract's trigger installment(s)
--    unpaid again, cleared when they are paid in full again (DeploymentReadyAt is never reset: no second project).
--  * sales.vReceivables gains RefundedAmount (PaidAmount was already net: refunds reduce the installments' PaidAmount).
-- =============================================================
CREATE TABLE sales.PaymentAllocations (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_PaymentAllocations PRIMARY KEY,
    PaymentId         BIGINT NOT NULL CONSTRAINT FK_PaymentAllocations_Payment REFERENCES sales.Payments(Id),
    PaymentScheduleId BIGINT NOT NULL CONSTRAINT FK_PaymentAllocations_Schedule REFERENCES sales.PaymentSchedules(Id),
    Amount            DECIMAL(18,2) NOT NULL CONSTRAINT CK_PaymentAllocations_Amount CHECK (Amount > 0),
    RefundedAmount    DECIMAL(18,2) NOT NULL CONSTRAINT DF_PaymentAllocations_Refunded DEFAULT 0,
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentAllocations_CreatedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_PaymentAllocations_Refunded CHECK (RefundedAmount >= 0 AND RefundedAmount <= Amount),
    CONSTRAINT UX_PaymentAllocations UNIQUE (PaymentId, PaymentScheduleId)
);
CREATE INDEX IX_PaymentAllocations_Schedule ON sales.PaymentAllocations(PaymentScheduleId);
GO

-- backfill 1: allocations recorded in the audit trail when the payment was confirmed.
-- Only databases created before this migration have such rows; those ran on SQL Server 2016+ (OPENJSON). The statement is
-- compiled only when needed, so a new database on SQL Server 2014 (no JSON functions) skips it.
IF EXISTS (SELECT 1 FROM core.AuditLogs WHERE Action = 'PAYMENT_CONFIRMED' AND EntityType = 'PAYMENT')
EXEC(N';WITH lastConfirm AS (
    SELECT a.EntityId AS PaymentId, a.NewValues, ROW_NUMBER() OVER (PARTITION BY a.EntityId ORDER BY a.Id DESC) AS rn
    FROM core.AuditLogs a
    WHERE a.Action = ''PAYMENT_CONFIRMED'' AND a.EntityType = ''PAYMENT'' AND ISJSON(a.NewValues) = 1
)
INSERT INTO sales.PaymentAllocations (PaymentId, PaymentScheduleId, Amount)
SELECT p.Id, j.ScheduleId, SUM(j.Applied)
FROM lastConfirm l
JOIN sales.Payments p ON p.Id = l.PaymentId AND p.Status = ''CONFIRMED'' AND p.IsDeleted = 0
CROSS APPLY OPENJSON(l.NewValues, ''$.allocations'') WITH (ScheduleId BIGINT ''$.scheduleId'', Applied DECIMAL(18,2) ''$.applied'') j
JOIN sales.PaymentSchedules ps ON ps.Id = j.ScheduleId AND ps.ContractId = p.ContractId
WHERE l.rn = 1 AND j.Applied > 0
GROUP BY p.Id, j.ScheduleId;');

-- backfill 2: confirmed payments without audit allocations that name their installment
INSERT INTO sales.PaymentAllocations (PaymentId, PaymentScheduleId, Amount)
SELECT p.Id, p.PaymentScheduleId, p.Amount
FROM sales.Payments p
JOIN sales.PaymentSchedules ps ON ps.Id = p.PaymentScheduleId AND ps.ContractId = p.ContractId
WHERE p.Status = 'CONFIRMED' AND p.IsDeleted = 0
  AND NOT EXISTS (SELECT 1 FROM sales.PaymentAllocations a WHERE a.PaymentId = p.Id);
GO

ALTER TABLE sales.Payments ADD RefundedAmount DECIMAL(18,2) NOT NULL CONSTRAINT DF_Payments_RefundedAmount DEFAULT 0;
GO
ALTER TABLE sales.Payments DROP CONSTRAINT CK_Payments_Status;
ALTER TABLE sales.Payments ADD CONSTRAINT CK_Payments_Status CHECK (Status IN ('PENDING_CONFIRMATION','CONFIRMED','REJECTED','REFUNDED'));
ALTER TABLE sales.Payments ADD CONSTRAINT CK_Payments_RefundedAmount CHECK (RefundedAmount >= 0 AND RefundedAmount <= Amount);
GO

ALTER TABLE sales.Contracts ADD DeploymentConditionLostAt DATETIME2(3) NULL;
GO

CREATE TABLE sales.PaymentRefunds (
    Id            BIGINT IDENTITY(1,1) CONSTRAINT PK_PaymentRefunds PRIMARY KEY,
    PaymentId     BIGINT NOT NULL CONSTRAINT FK_PaymentRefunds_Payment REFERENCES sales.Payments(Id),
    ContractId    BIGINT NOT NULL CONSTRAINT FK_PaymentRefunds_Contract REFERENCES sales.Contracts(Id),
    Amount        DECIMAL(18,0) NOT NULL CONSTRAINT CK_PaymentRefunds_Amount CHECK (Amount > 0),
    Reason        NVARCHAR(1000) NOT NULL CONSTRAINT CK_PaymentRefunds_Reason CHECK (LEN(Reason) > 0),
    Method        VARCHAR(20) NOT NULL CONSTRAINT CK_PaymentRefunds_Method CHECK (Method IN ('BANK_TRANSFER','CASH','OFFSET')),
    RefundedAt    DATE NOT NULL,
    Reference     NVARCHAR(100) NULL,
    Status        VARCHAR(20) NOT NULL CONSTRAINT DF_PaymentRefunds_Status DEFAULT 'PENDING_APPROVAL'
                  CONSTRAINT CK_PaymentRefunds_Status CHECK (Status IN ('PENDING_APPROVAL','CONFIRMED','REJECTED')),
    RequestedBy   BIGINT NOT NULL CONSTRAINT FK_PaymentRefunds_RequestedBy REFERENCES sec.Users(Id),
    RequestedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_PaymentRefunds_RequestedAt DEFAULT SYSUTCDATETIME(),
    DecidedBy     BIGINT NULL CONSTRAINT FK_PaymentRefunds_DecidedBy REFERENCES sec.Users(Id),
    DecidedAt     DATETIME2(3) NULL,
    DecisionNote  NVARCHAR(1000) NULL,
    RowVersion    ROWVERSION,
    CONSTRAINT CK_PaymentRefunds_Decision CHECK ((Status = 'PENDING_APPROVAL' AND DecidedAt IS NULL) OR (Status <> 'PENDING_APPROVAL' AND DecidedAt IS NOT NULL))
);
CREATE INDEX IX_PaymentRefunds_Payment ON sales.PaymentRefunds(PaymentId, Status);
CREATE INDEX IX_PaymentRefunds_Contract ON sales.PaymentRefunds(ContractId, Status);
CREATE INDEX IX_PaymentRefunds_Status ON sales.PaymentRefunds(Status, RequestedAt DESC);
GO

-- Same rows and columns as 0310; RefundedAmount = confirmed refunds reversed from the installment. PaidAmount is net of them.
IF OBJECT_ID(N'sales.vReceivables', N'V') IS NOT NULL DROP VIEW sales.vReceivables;
GO
CREATE VIEW sales.vReceivables AS
SELECT  ps.Id                AS PaymentScheduleId,
        c.Id                 AS ContractId,
        c.Code               AS ContractCode,
        c.Title              AS ContractTitle,
        c.CustomerId,
        cu.Name              AS CustomerName,
        ps.InstallmentNo,
        ps.Name              AS InstallmentName,
        ps.Amount,
        ps.PaidAmount,
        ps.Amount - ps.PaidAmount AS RemainingAmount,
        ps.DueDate,
        ps.Status,
        CASE WHEN ps.Status IN ('PENDING','PARTIAL') AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED')
                  AND ps.DueDate < CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE) THEN 1 ELSE 0 END AS IsOverdue,
        c.OwnerUserId,
        c.Status             AS ContractStatus,
        COALESCE((SELECT SUM(pa.RefundedAmount) FROM sales.PaymentAllocations pa WHERE pa.PaymentScheduleId = ps.Id), 0) AS RefundedAmount
FROM sales.PaymentSchedules ps
JOIN sales.Contracts c  ON c.Id = ps.ContractId AND c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED')
JOIN crm.Customers  cu ON cu.Id = c.CustomerId
WHERE ps.Status <> 'CANCELLED';
GO

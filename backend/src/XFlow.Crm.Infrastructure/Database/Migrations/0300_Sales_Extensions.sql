-- =============================================================
-- 0300 Sales module extensions
--  * contracts: deployment-ready guard, maintenance months, approval trail
--  * quotations: link to the contract a renewal quotation was created from
--  * bank transactions received through the bank webhook (idempotency +
--    manual review of unmatched transfers)
-- =============================================================
ALTER TABLE sales.Contracts ADD
    MaintenanceMonths   INT NULL,
    SubmittedAt         DATETIME2(3) NULL,
    SubmittedBy         BIGINT NULL,
    DeploymentReadyAt   DATETIME2(3) NULL;   -- set once when contract.deployment_ready is published
GO

ALTER TABLE sales.Quotations ADD
    SourceContractId    BIGINT NULL CONSTRAINT FK_Quotations_SourceContract REFERENCES sales.Contracts(Id);
GO

CREATE TABLE sales.BankTransactions (
    Id                    BIGINT IDENTITY(1,1) CONSTRAINT PK_BankTransactions PRIMARY KEY,
    ExternalTransactionId NVARCHAR(200) NOT NULL,
    Amount                DECIMAL(18,2) NOT NULL,
    Currency              CHAR(3) NOT NULL CONSTRAINT DF_BankTransactions_Currency DEFAULT 'VND',
    TransactionAt         DATETIME2(3) NOT NULL,
    Description           NVARCHAR(1000) NULL,
    AccountNumber         NVARCHAR(50) NULL,
    ReferenceNo           NVARCHAR(100) NULL,
    PayloadJson           NVARCHAR(MAX) NULL,
    Status                VARCHAR(20) NOT NULL
                          CONSTRAINT CK_BankTransactions_Status CHECK (Status IN ('MATCHED','UNMATCHED','RESOLVED','IGNORED')),
    MatchNote             NVARCHAR(500) NULL,
    ContractId            BIGINT NULL CONSTRAINT FK_BankTransactions_Contract REFERENCES sales.Contracts(Id),
    PaymentId             BIGINT NULL CONSTRAINT FK_BankTransactions_Payment REFERENCES sales.Payments(Id),
    ReceivedAt            DATETIME2(3) NOT NULL CONSTRAINT DF_BankTransactions_ReceivedAt DEFAULT SYSUTCDATETIME(),
    ResolvedAt            DATETIME2(3) NULL,
    ResolvedBy            BIGINT NULL CONSTRAINT FK_BankTransactions_ResolvedBy REFERENCES sec.Users(Id),
    RowVersion            ROWVERSION
);
CREATE UNIQUE INDEX UX_BankTransactions_External ON sales.BankTransactions(ExternalTransactionId);
CREATE INDEX IX_BankTransactions_Status ON sales.BankTransactions(Status, ReceivedAt);
GO

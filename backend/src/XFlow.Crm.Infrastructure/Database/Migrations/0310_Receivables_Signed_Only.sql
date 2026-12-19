-- Receivables (phải thu) only exist once the contract is signed.
-- * Installments of DRAFT / PENDING_APPROVAL / PENDING_SIGNATURE contracts are not owed yet: they are no longer receivables,
--   never overdue and never trigger payment.overdue (payments can only be recorded on SIGNED / IN_PROGRESS / COMPLETED contracts).
-- * LIQUIDATED contracts stay in the view (history of what was billed and paid) but are never overdue.
-- * IsOverdue compares the due date with the Vietnamese calendar day (UTC+7), not the UTC day.
-- * ContractStatus is exposed so callers (scheduler, reports) can tell payable contracts from liquidated ones.
IF OBJECT_ID(N'sales.vReceivables', N'V') IS NOT NULL DROP VIEW sales.vReceivables;  -- no CREATE OR ALTER on SQL Server 2014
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
        c.Status             AS ContractStatus
FROM sales.PaymentSchedules ps
JOIN sales.Contracts c  ON c.Id = ps.ContractId AND c.IsDeleted = 0 AND c.Status IN ('SIGNED','IN_PROGRESS','COMPLETED','LIQUIDATED')
JOIN crm.Customers  cu ON cu.Id = c.CustomerId
WHERE ps.Status <> 'CANCELLED';
GO

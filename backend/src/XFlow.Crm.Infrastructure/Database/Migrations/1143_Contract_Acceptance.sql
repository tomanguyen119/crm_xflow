-- =============================================================
-- 1143 Contract acceptance record (biên bản nghiệm thu, spec PHẦN V §2)
--  * sales.Contracts acceptance columns: when the customer approves the project's ACCEPTANCE request on the portal
--    (Source PORTAL: approval id, the approved file version, the customer user) or when staff record an acceptance signed
--    offline (Source MANUAL: date, signer, the scanned minutes file - required).
--  * Permission contracts.acceptance (record a manual acceptance).
-- =============================================================
ALTER TABLE sales.Contracts ADD
    AcceptedAt            DATETIME2(3) NULL,
    AcceptedDate          DATE NULL,
    AcceptanceSource      VARCHAR(10) NULL CONSTRAINT CK_Contracts_AcceptanceSource CHECK (AcceptanceSource IN ('PORTAL','MANUAL')),
    AcceptedByName        NVARCHAR(200) NULL,
    AcceptedByUserId      BIGINT NULL CONSTRAINT FK_Contracts_AcceptedByUser REFERENCES sec.Users(Id),
    AcceptedByContactId   BIGINT NULL CONSTRAINT FK_Contracts_AcceptedByContact REFERENCES crm.Contacts(Id),
    AcceptanceApprovalId  BIGINT NULL CONSTRAINT FK_Contracts_AcceptanceApproval REFERENCES prj.ProjectApprovals(Id),
    AcceptanceProjectId   BIGINT NULL CONSTRAINT FK_Contracts_AcceptanceProject REFERENCES prj.Projects(Id),
    AcceptanceFileId      BIGINT NULL CONSTRAINT FK_Contracts_AcceptanceFile REFERENCES core.Files(Id),
    AcceptanceFileVersionNo INT NULL,
    AcceptanceNote        NVARCHAR(2000) NULL,
    AcceptanceRecordedBy  BIGINT NULL CONSTRAINT FK_Contracts_AcceptanceRecordedBy REFERENCES sec.Users(Id);
GO

-- projects already accepted on the portal before this migration: record the acceptance on their contract
UPDATE c SET AcceptedAt = a.RespondedAt, AcceptedDate = CAST(DATEADD(HOUR, 7, a.RespondedAt) AS DATE), AcceptanceSource = 'PORTAL',
    AcceptedByName = u.FullName, AcceptedByUserId = a.RespondedBy, AcceptanceApprovalId = a.Id, AcceptanceProjectId = p.Id,
    AcceptanceFileId = a.FileId, AcceptanceFileVersionNo = a.FileVersionNo, AcceptanceRecordedBy = a.RespondedBy
FROM sales.Contracts c
JOIN prj.Projects p ON p.ContractId = c.Id AND p.IsDeleted = 0
CROSS APPLY (SELECT TOP 1 x.* FROM prj.ProjectApprovals x WHERE x.ProjectId = p.Id AND x.ApprovalType = 'ACCEPTANCE' AND x.Status = 'APPROVED'
             ORDER BY x.RespondedAt DESC) a
LEFT JOIN sec.Users u ON u.Id = a.RespondedBy
WHERE c.AcceptedAt IS NULL;
GO

INSERT INTO sec.Permissions (Code, Module, Name) VALUES ('contracts.acceptance', 'sales', N'Ghi nhận biên bản nghiệm thu hợp đồng');
DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES ('ADMIN','contracts.acceptance'), ('SALES_MANAGER','contracts.acceptance'), ('PROJECT_MANAGER','contracts.acceptance');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

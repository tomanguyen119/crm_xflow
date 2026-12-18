-- Opportunities: reopening a closed deal (WON/LOST -> an open stage, or WON <-> LOST) is a management decision.
-- opportunities.reopen is required and a reason (note) is mandatory; a WON deal with a live contract cannot be reopened.
-- Mapped explicitly: the seed's 'opportunities.%' patterns were applied when the seed ran and do not cover new codes.
INSERT INTO sec.Permissions (Code, Module, Name)
SELECT 'opportunities.reopen', 'opportunities', N'Mở lại cơ hội đã đóng (thắng/thua)'
WHERE NOT EXISTS (SELECT 1 FROM sec.Permissions WHERE Code = 'opportunities.reopen');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES ('ADMIN','opportunities.reopen'),('EXECUTIVE','opportunities.reopen'),('SALES_MANAGER','opportunities.reopen');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

-- Change requests: explicit manager approval.
-- change_requests.approve is required to approve a change request (DRAFT/ESTIMATED/QUOTED -> APPROVED) and to turn billable
-- work into free work (billable -> free, only while DRAFT/ESTIMATED, with a mandatory reason and the ticket judged IN_SCOPE).
-- Free work is a commercial commitment, so only management roles hold it (not SUPPORT / PROJECT_MANAGER).
INSERT INTO sec.Permissions (Code, Module, Name)
SELECT 'change_requests.approve', 'support', N'Duyệt change request / quyết định làm miễn phí'
WHERE NOT EXISTS (SELECT 1 FROM sec.Permissions WHERE Code = 'change_requests.approve');

DECLARE @map TABLE (RoleCode VARCHAR(50), Pattern VARCHAR(100));
INSERT INTO @map VALUES ('ADMIN','change_requests.approve'),('EXECUTIVE','change_requests.approve'),('SALES_MANAGER','change_requests.approve');
INSERT INTO sec.RolePermissions (RoleId, PermissionId)
SELECT DISTINCT r.Id, p.Id FROM @map m JOIN sec.Roles r ON r.Code = m.RoleCode JOIN sec.Permissions p ON p.Code LIKE m.Pattern
WHERE NOT EXISTS (SELECT 1 FROM sec.RolePermissions x WHERE x.RoleId = r.Id AND x.PermissionId = p.Id);
GO

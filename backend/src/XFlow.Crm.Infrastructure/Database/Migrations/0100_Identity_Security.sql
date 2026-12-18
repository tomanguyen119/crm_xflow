-- =============================================================
-- 0100 Identity module: refresh-token families (reuse detection),
--      TOTP replay protection, notification/audit query indexes.
-- =============================================================
ALTER TABLE sec.RefreshTokens ADD FamilyId UNIQUEIDENTIFIER NULL;
ALTER TABLE sec.RefreshTokens ADD RevokedReason VARCHAR(40) NULL;
ALTER TABLE sec.Users ADD TwoFactorLastStep BIGINT NULL;
GO
UPDATE sec.RefreshTokens SET FamilyId = NEWID() WHERE FamilyId IS NULL;
ALTER TABLE sec.RefreshTokens ALTER COLUMN FamilyId UNIQUEIDENTIFIER NOT NULL;
CREATE INDEX IX_RefreshTokens_Family ON sec.RefreshTokens(FamilyId) INCLUDE (RevokedAt);
CREATE INDEX IX_AuditLogs_User ON core.AuditLogs(UserId, CreatedAt DESC);
CREATE INDEX IX_Files_Previous ON core.Files(PreviousFileId) WHERE PreviousFileId IS NOT NULL;
CREATE INDEX IX_EmployeeSkills_Skill ON sec.EmployeeSkills(SkillCode, Level);
GO

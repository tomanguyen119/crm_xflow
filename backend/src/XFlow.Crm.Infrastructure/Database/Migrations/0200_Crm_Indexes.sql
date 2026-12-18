-- =============================================================
-- 0200 CRM module: supporting indexes
--  - lead assignment load balancing reads MAX(AssignedAt) per owner
--  - opportunity pipeline / lists filter by owner and stage
--  - activities list by author (data-scope predicate)
-- =============================================================
CREATE INDEX IX_Leads_OwnerAssignedAt ON crm.Leads(OwnerUserId, AssignedAt);
CREATE INDEX IX_Opportunities_Owner ON crm.Opportunities(OwnerUserId, Stage) INCLUDE (EstimatedValue, Probability) WHERE IsDeleted = 0;
CREATE INDEX IX_Activities_User ON crm.Activities(UserId, ActivityAt DESC) WHERE IsDeleted = 0;
GO

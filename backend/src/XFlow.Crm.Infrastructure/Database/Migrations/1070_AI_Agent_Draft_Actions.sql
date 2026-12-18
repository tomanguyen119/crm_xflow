-- =============================================================
-- 1070 AI agent tool gaps: new human-confirmed action types
--   QUOTATION_DRAFT  DRAFT quotation priced from the active price list
--   CAMPAIGN_DRAFT   DRAFT marketing campaign (approval/schedule stay manual)
--   TEMPLATE_DRAFT   inactive e-mail / SMS message template (generated content)
--   TICKET_REPLY     reply (public or internal) on a support ticket
--   TICKET_ASSIGN    assignment of a support ticket
-- =============================================================
ALTER TABLE ai.AgentActions DROP CONSTRAINT CK_AiAgentActions_Type;
GO
ALTER TABLE ai.AgentActions ADD CONSTRAINT CK_AiAgentActions_Type CHECK (ActionType IN
    ('CREATE_TASK','SEND_MESSAGE','UPDATE_LEAD_STATUS','ASSIGN_OWNER','CREATE_ACTIVITY','QUOTATION_NOTES',
     'QUOTATION_DRAFT','CAMPAIGN_DRAFT','TEMPLATE_DRAFT','TICKET_REPLY','TICKET_ASSIGN'));
GO

-- =============================================================
-- 1133 AI agents: two more human-confirmed proposals
--  * TICKET_CLASSIFY  (Support agent, propose_ticket_classification): new type / priority / impact of a ticket;
--    executed through SupportService (tickets.manage), the SLA is recalculated like a manual change.
--  * MEETING_MINUTES (Project agent, propose_meeting_minutes): minutes text drafted from the meeting's agenda / discussion;
--    written on a SCHEDULED or DONE meeting through ProjectMeetingService (PM or projects.manage).
-- =============================================================
ALTER TABLE ai.AgentActions DROP CONSTRAINT CK_AiAgentActions_Type;
GO
ALTER TABLE ai.AgentActions ADD CONSTRAINT CK_AiAgentActions_Type CHECK (ActionType IN
    ('CREATE_TASK','SEND_MESSAGE','UPDATE_LEAD_STATUS','ASSIGN_OWNER','CREATE_ACTIVITY','QUOTATION_NOTES',
     'QUOTATION_DRAFT','CAMPAIGN_DRAFT','TEMPLATE_DRAFT','TICKET_REPLY','TICKET_ASSIGN','DISCOVERY_CAMPAIGN_DRAFT','TICKET_CLASSIFY','MEETING_MINUTES'));
GO

-- Lead qualification (QUALIFIED / UNQUALIFIED) computed by LeadScorer together with Score/Grade/Priority.
-- Rule (LeadScorer): score >= 45, a phone or e-mail to reach the lead, and not a support request.
ALTER TABLE crm.Leads ADD Qualification VARCHAR(20) NULL
    CONSTRAINT CK_Leads_Qualification CHECK (Qualification IN ('QUALIFIED','UNQUALIFIED'));
GO
-- Backfill from the facts already stored with each scored lead (same rule as LeadScorer).
UPDATE crm.Leads SET Qualification =
    CASE WHEN Score >= 45 AND (NULLIF(LTRIM(RTRIM(Phone)), '') IS NOT NULL OR NULLIF(LTRIM(RTRIM(Email)), '') IS NOT NULL) AND RequestType <> 'SUPPORT'
         THEN 'QUALIFIED' ELSE 'UNQUALIFIED' END
WHERE Score IS NOT NULL AND Qualification IS NULL;
GO
CREATE INDEX IX_Leads_Qualification ON crm.Leads(Qualification, CreatedAt DESC) WHERE IsDeleted = 0;
GO

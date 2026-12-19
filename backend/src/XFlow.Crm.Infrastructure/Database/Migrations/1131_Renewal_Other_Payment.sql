-- =============================================================
-- 1131 Renewals: other recurring services and payment tracking
--  * Term / case type OTHER: any other recurring service of a contract (domain, SSL, SMS package, cloud storage...), named freely
--    (ServiceTerms.Name). Billing cycle required like every recurring term; renewed through an OTHER quotation line.
--    LICENSE_MAINTENANCE stays one type ("bản quyền / bảo trì"): licences are perpetual or carried by the contract itself, so
--    the recurring part of a licence is its maintenance (documented in docs/modules/renewals.md).
--  * Payment tracking: a case remembers when its term is extended (ExtendOn):
--      ACCEPTANCE - as before: renewal quotation accepted or renewal contract signed;
--      PAYMENT    - the accepted quotation / signed contract moves the case to AWAITING_PAYMENT, and the term is extended when the
--                   renewal contract is fully paid (payment.confirmed: every installment PAID, or confirmed payments >= total).
--    Existing cases keep ACCEPTANCE (won cases stay as they are); new cases take the core.Settings 'renewals.extension' value
--    (default PAYMENT). AcceptedAt = when the customer accepted / signed.
-- =============================================================
ALTER TABLE sales.ServiceTerms DROP CONSTRAINT CK_ServiceTerms_Type;
ALTER TABLE sales.ServiceTerms ADD CONSTRAINT CK_ServiceTerms_Type CHECK (TermType IN ('LICENSE_MAINTENANCE','HOSTING','SUPPORT','WARRANTY','OTHER'));
ALTER TABLE sales.RenewalCases DROP CONSTRAINT CK_RenewalCases_Type;
ALTER TABLE sales.RenewalCases ADD CONSTRAINT CK_RenewalCases_Type CHECK (CaseType IN ('LICENSE_MAINTENANCE','HOSTING','SUPPORT','WARRANTY','OTHER'));
ALTER TABLE sales.RenewalCases DROP CONSTRAINT CK_RenewalCases_Status;
ALTER TABLE sales.RenewalCases ADD CONSTRAINT CK_RenewalCases_Status CHECK (Status IN ('OPEN','CONTACTED','QUOTED','AWAITING_PAYMENT','WON','LOST'));
GO

ALTER TABLE sales.RenewalCases ADD
    ExtendOn   VARCHAR(20) NOT NULL CONSTRAINT DF_RenewalCases_ExtendOn DEFAULT 'ACCEPTANCE'
               CONSTRAINT CK_RenewalCases_ExtendOn CHECK (ExtendOn IN ('ACCEPTANCE','PAYMENT')),
    AcceptedAt DATETIME2(3) NULL;
GO

ALTER TABLE sales.RenewalCaseLogs DROP CONSTRAINT CK_RenewalCaseLogs_Type;
ALTER TABLE sales.RenewalCaseLogs ADD CONSTRAINT CK_RenewalCaseLogs_Type CHECK (LogType IN
    ('CREATED','CONTACT','RESPONSE','STATUS','QUOTATION','WON','LOST','REOPENED','EXPIRED','OWNER','SYSTEM','ACCEPTED','PAYMENT'));
CREATE INDEX IX_RenewalCases_RenewalContract ON sales.RenewalCases(RenewalContractId) WHERE RenewalContractId IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM core.Settings WHERE [Key] = 'renewals.extension')
    INSERT INTO core.Settings ([Key], ValueJson, IsSecret) VALUES ('renewals.extension', N'{"extendOn":"PAYMENT"}', 0);
GO

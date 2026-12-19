-- =============================================================
-- 1144 Customer addresses
--  * crm.CustomerAddresses: several addresses per customer by type (HEADQUARTERS, BILLING, SHIPPING, BRANCH, OTHER), one default per type.
--  * The existing single crm.Customers.Address / Province becomes the default HEADQUARTERS address. crm.Customers.Address keeps
--    mirroring the default head-office address (written by the address API) for lists, search and older reports.
--  * Quotation PDFs / contract payloads use the default BILLING address when one exists, otherwise the head office.
-- =============================================================
CREATE TABLE crm.CustomerAddresses (
    Id           BIGINT IDENTITY(1,1) CONSTRAINT PK_CustomerAddresses PRIMARY KEY,
    CustomerId   BIGINT NOT NULL CONSTRAINT FK_CustomerAddresses_Customer REFERENCES crm.Customers(Id),
    AddressType  VARCHAR(20) NOT NULL CONSTRAINT CK_CustomerAddresses_Type CHECK (AddressType IN ('HEADQUARTERS','BILLING','SHIPPING','BRANCH','OTHER')),
    Label        NVARCHAR(200) NULL,
    Line1        NVARCHAR(300) NOT NULL,
    Line2        NVARCHAR(300) NULL,
    Ward         NVARCHAR(100) NULL,
    District     NVARCHAR(100) NULL,
    Province     NVARCHAR(100) NULL,
    Country      NVARCHAR(100) NULL,
    PostalCode   VARCHAR(20) NULL,
    ContactName  NVARCHAR(200) NULL,
    Phone        VARCHAR(30) NULL,
    IsDefault    BIT NOT NULL CONSTRAINT DF_CustomerAddresses_Default DEFAULT 0,
    IsDeleted    BIT NOT NULL CONSTRAINT DF_CustomerAddresses_Deleted DEFAULT 0,
    CreatedAt    DATETIME2(3) NOT NULL CONSTRAINT DF_CustomerAddresses_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy    BIGINT NULL,
    UpdatedAt    DATETIME2(3) NULL,
    UpdatedBy    BIGINT NULL
);
CREATE INDEX IX_CustomerAddresses_Customer ON crm.CustomerAddresses(CustomerId, AddressType) WHERE IsDeleted = 0;
CREATE UNIQUE INDEX UX_CustomerAddresses_Default ON crm.CustomerAddresses(CustomerId, AddressType) WHERE IsDefault = 1 AND IsDeleted = 0;
GO

INSERT INTO crm.CustomerAddresses (CustomerId, AddressType, Line1, Province, Country, IsDefault, CreatedAt, CreatedBy)
SELECT Id, 'HEADQUARTERS', LEFT(LTRIM(RTRIM(Address)), 300), Province, Country, 1, CreatedAt, CreatedBy
FROM crm.Customers WHERE Address IS NOT NULL AND LTRIM(RTRIM(Address)) <> '';
GO

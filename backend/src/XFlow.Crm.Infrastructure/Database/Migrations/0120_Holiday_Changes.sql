-- Change log of the public holiday calendar (one row per create / date change / delete made through api/v1/settings/holidays).
-- Each row is a calendar version: the dates added/removed and the complete holiday list right after the change, so that
-- consumers (SLA deadline recalculation) can compare the calendars before and after the change exactly, even when they
-- process it later (outbox) and further changes were made in between.
CREATE TABLE core.HolidayChanges (
    Id                BIGINT IDENTITY(1,1) CONSTRAINT PK_HolidayChanges PRIMARY KEY,
    HolidayId         BIGINT NOT NULL,
    ChangeType        VARCHAR(10) NOT NULL CONSTRAINT CK_HolidayChanges_Type CHECK (ChangeType IN ('CREATED','UPDATED','DELETED')),
    AddedDate         DATE NULL,
    RemovedDate       DATE NULL,
    HolidaysAfterJson NVARCHAR(MAX) NOT NULL CONSTRAINT CK_HolidayChanges_Json CHECK (HolidaysAfterJson LIKE N'[[]%]'),  -- a JSON array (no ISJSON on SQL Server 2014)
    CreatedAt         DATETIME2(3) NOT NULL CONSTRAINT DF_HolidayChanges_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy         BIGINT NULL,
    CONSTRAINT CK_HolidayChanges_Dates CHECK (AddedDate IS NOT NULL OR RemovedDate IS NOT NULL)
);
GO

-- Public holidays (non-working days) maintained by administrators (settings.manage) through api/v1/settings/holidays.
-- Used by the support SLA business-hours clock and by the project working-day calendar (plan generation, Gantt critical path).
-- Dates are Vietnamese calendar days. No dates are seeded: lunar holidays (Tết, Giỗ Tổ) move every year and
-- compensatory days off are announced yearly, so the administrator enters each year's list.
CREATE TABLE core.PublicHolidays (
    Id          BIGINT IDENTITY(1,1) CONSTRAINT PK_PublicHolidays PRIMARY KEY,
    HolidayDate DATE NOT NULL,
    Name        NVARCHAR(200) NOT NULL,
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_PublicHolidays_CreatedAt DEFAULT SYSUTCDATETIME(),
    CreatedBy   BIGINT NULL,
    UpdatedAt   DATETIME2(3) NULL,
    UpdatedBy   BIGINT NULL,
    RowVersion  ROWVERSION NOT NULL
);
CREATE UNIQUE INDEX UX_PublicHolidays_Date ON core.PublicHolidays(HolidayDate);
GO

-- =============================================================
-- 0870 Recalculation of open SLA deadlines when public holidays change
--  * sup.Tickets.SlaHolidayChangeId: holiday calendar version (core.HolidayChanges.Id) the ticket's deadlines are based on.
--    Set when deadlines are computed (create, priority change, resume) and when a holiday change is applied, so a change is
--    never applied twice to the same ticket (idempotent batches) nor to deadlines computed with the new calendar already.
--    Backfill: NULL = computed before any recorded change.
--  * sup.Tickets.SlaResolutionRemainingMinutes: SLA minutes (business minutes for business-hours policies) left on the
--    resolution deadline when the clock stopped (WAITING_CUSTOMER, RESOLVED, WAITING_CONFIRMATION, CLOSED). On resume the new
--    deadline = resume time + this value, so a holiday added or removed while the clock is stopped does not change the time
--    the ticket still has. Backfill: NULL for tickets stopped before this migration = remaining computed on resume from the
--    stored deadline, exactly as before.
--  * sup.SlaHolidayRecalculations: one row per holiday change (DONE inline in the holiday request, or PENDING until the outbox
--    handler of sla.recalculation_requested has processed every affected ticket in batches).
-- =============================================================
ALTER TABLE sup.Tickets ADD
    SlaHolidayChangeId            BIGINT NULL,
    SlaResolutionRemainingMinutes INT NULL;
GO

CREATE TABLE sup.SlaHolidayRecalculations (
    HolidayChangeId     BIGINT NOT NULL CONSTRAINT PK_SlaHolidayRecalculations PRIMARY KEY
                        CONSTRAINT FK_SlaHolidayRecalculations_Change REFERENCES core.HolidayChanges(Id),
    Status              VARCHAR(10) NOT NULL CONSTRAINT CK_SlaHolidayRecalculations_Status CHECK (Status IN ('PENDING','DONE')),
    Deferred            BIT NOT NULL CONSTRAINT DF_SlaHolidayRecalculations_Deferred DEFAULT 0,
    TicketsRecalculated INT NOT NULL CONSTRAINT DF_SlaHolidayRecalculations_Count DEFAULT 0,
    CreatedAt           DATETIME2(3) NOT NULL CONSTRAINT DF_SlaHolidayRecalculations_CreatedAt DEFAULT SYSUTCDATETIME(),
    CompletedAt         DATETIME2(3) NULL
);
CREATE INDEX IX_SlaHolidayRecalculations_Pending ON sup.SlaHolidayRecalculations(Status) WHERE Status = 'PENDING';
CREATE INDEX IX_Tickets_SlaOpen ON sup.Tickets(Status, SlaPolicyId) INCLUDE (ResolutionDueAt, FirstResponseDueAt, FirstRespondedAt, SlaHolidayChangeId) WHERE IsDeleted = 0;
GO

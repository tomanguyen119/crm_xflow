-- =============================================================
-- 0400 Integration hub runtime columns
--   * IntegrationRequests.ClientIdempotencyKey: the Idempotency-Key the website sent.
--     IdempotencyKey stays the unique reservation key; rejected/failed requests get a
--     synthetic key ("~...") so that the website can retry with the same key after fixing the request.
--   * IntegrationRequests.HttpStatus: HTTP status returned (replayed for idempotent retries).
--   * Indexes for the admin request/webhook/sync log screens.
-- =============================================================
ALTER TABLE intg.IntegrationRequests ADD
    ClientIdempotencyKey VARCHAR(100) NULL,
    HttpStatus           INT NULL;
GO
CREATE INDEX IX_IntgRequests_App_ReceivedAt ON intg.IntegrationRequests(ApplicationId, ReceivedAt DESC);
CREATE INDEX IX_WebhookEvents_ReceivedAt ON intg.WebhookEvents(ReceivedAt DESC);
CREATE INDEX IX_SyncLogs_App_CreatedAt ON intg.IntegrationSyncLogs(ApplicationId, CreatedAt DESC);
GO

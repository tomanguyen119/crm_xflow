-- =============================================================
-- 0610 Automatic click / open tracking of e-mail campaigns
--      Campaigns.AutoTracking (default on): every absolute http(s) href of the rendered e-mail is rewritten to a signed click URL and
--      the open pixel is injected when the template has none. The rewritten destinations are stored as campaign links (IsAuto = 1,
--      LinkKey 'auto:<sha256 prefix>') so the click endpoint still only redirects to URLs stored with the campaign.
-- =============================================================
IF COL_LENGTH('mkt.Campaigns', 'AutoTracking') IS NULL
    ALTER TABLE mkt.Campaigns ADD AutoTracking BIT NOT NULL CONSTRAINT DF_Campaigns_AutoTracking DEFAULT 1;
GO

IF COL_LENGTH('mkt.CampaignLinks', 'IsAuto') IS NULL
    ALTER TABLE mkt.CampaignLinks ADD IsAuto BIT NOT NULL CONSTRAINT DF_CampaignLinks_IsAuto DEFAULT 0;
GO

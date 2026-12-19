/** Licensed JSON feed sources (backend DiscoverySourceCodes.Feeds, JsonFeedConnector): same connector, one discovery source each. */
export const FEED_SOURCES = ['RECRUITMENT_FEED', 'ASSOCIATION_FEED', 'FORUM_FEED', 'PARTNER_FEED'] as const;

/** Secret fields of the feed sources: the API key sent in the configured auth header. */
export const FEED_SECRETS: Record<string, string[]> = Object.fromEntries(FEED_SOURCES.map((c) => [c, ['apiKey']]));

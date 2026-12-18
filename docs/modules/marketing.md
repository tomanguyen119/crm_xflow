# Module: Marketing campaigns & segments (agent 8)

Saved, rule-based audiences over leads, contacts and customers; email/SMS campaigns sent through the shared `MessageService`;
open/click tracking; per-campaign statistics with UTM lead attribution.

Code: `Core/Marketing/*` (rule compiler, tokens, codes), `Infrastructure/Marketing/*`, `Infrastructure/Modules/MarketingModule.cs`,
`Api/Controllers/Marketing/*`, migration `0600_Marketing_Campaigns.sql`, tests `tests/XFlow.Crm.Tests/Marketing/*`.

## Components
| Component | File | Purpose |
|---|---|---|
| `SegmentRuleCompiler` | `Core/Marketing/SegmentRules.cs` | Whitelisted JSON rules → parameterised SQL (pure, unit-tested) |
| `SegmentService` | `Infrastructure/Marketing/SegmentService.cs` | Segment CRUD, preview (count, sample, channel eligibility), entity tags |
| `AudienceQuery` | `Infrastructure/Marketing/MarketingInfrastructure.cs` | Runs a compiled segment; applies the exclusion rules shared by preview and snapshot |
| `CampaignService` | `Infrastructure/Marketing/CampaignService.cs` | Campaign CRUD, audience snapshot, approval, status flow, recipients, stats |
| `CampaignSender` / `CampaignSendWorker` | `Infrastructure/Marketing/CampaignSender.cs` | Throttled, resumable, idempotent sending through `IMessageDispatcher` |
| `CampaignTrackingService` | `Infrastructure/Marketing/CampaignTrackingService.cs` | Open pixel / click redirect, events, last activity, `campaign.link_clicked` |

## Segments
A segment is `{ entityType: LEAD|CONTACT|CUSTOMER, match: ALL|ANY, rules: [{ field, op, value }] }`. Every row is one person:
a lead, a contact, or a customer's primary contact (first contact by `IsPrimary DESC, Id`). Duplicate leads (`Status=DUPLICATE`) are never
part of a lead segment. `ALL` joins rules with AND, `ANY` with OR; base filters (not deleted) are always applied.

| Field | Ops | Value | Entities | Column / logic |
|---|---|---|---|---|
| productLine | in, not_in | ProductLines | all | lead `ProductLine`; contact/customer: the customer has a non-draft contract with a product of the line, or a lead of the line |
| industry | in, not_in, contains | text | all | customer `Industry` (leads: customer's, else the lead's) |
| companySize | in, not_in | `1-10`…`1000+` | all | as industry |
| province | in, not_in | text | all | as industry |
| leadStatus | in, not_in | lead statuses except DUPLICATE | LEAD | |
| leadGrade | in, not_in | HOT/WARM/COLD | LEAD | |
| leadScore | gte, lte, between | 0–100 (`[min,max]`) | LEAD | |
| sourceWebsite / sourceChannel / utmCampaign | in, not_in | text / channel enum / text | LEAD | |
| tags | any_of, all_of, none_of | tags | all | `mkt.EntityTags` of the segment's entity type |
| lastActivity | before, after (ISO date), within_days, not_within_days (1–3650) | | all | `COALESCE(LastActivityAt, CreatedAt)`; customers: latest `crm.Activities.ActivityAt` |
| consentChannel | eq | EMAIL/SMS/ZALO | all | marketing consent = 1, address present, not unsubscribed from the channel or ALL |
| customerStatus | in, not_in | PROSPECT/ACTIVE/INACTIVE/CHURNED | all | related customer |
| contractExpiringWithinDays / maintenanceExpiringWithinDays | lte | 0–730 | all | a SIGNED/IN_PROGRESS/COMPLETED contract of the customer whose `EndDate` / `MaintenanceEndDate` is between today and today+N |

**Safety.** Field names and operators come from a fixed catalog that maps to SQL written in code; values are validated (enum values
against the CHECK-constraint lists, integers/dates parsed and range-checked, text ≤ 200 chars, lists ≤ 200 items, ≤ 30 rules) and only
ever passed as Dapper parameters. LIKE wildcards are escaped. Anything unknown → `400` with `errors["rules[i]"]`.
`GET marketing/segments/meta` returns the catalog for the UI.

**Exclusions** (preview with `channel`, and the campaign snapshot): `NO_ADDRESS` (no valid email / VN mobile, normalised exactly like
MessageService), `NO_CONSENT`, `DUPLICATE` (same normalised recipient; first row wins), `UNSUBSCRIBED` (`mkt.UnsubscribeRecords` channel or ALL).

**Tags.** `mkt.EntityTags (EntityType, EntityId, Tag)`; tags are trimmed, lower-cased, 1–50 letters/digits/space/`-_.`.

## Campaigns
Fields: name, code (3–50 `[A-Za-z0-9_-]`, generated `CMP000123` if empty; it is the `utm_campaign` value), objective, channel, template
(an active `mkt.MessageTemplates` row of the same channel), language, segment, throttle per minute (1–10000, default 60), budget,
actual cost, currency, owner (default: creator), A/B subject variants (EMAIL only, 2–5 variants, splits 1–99 summing to 100), links
(`[{key, url, appendUtm}]`, absolute http(s) only).

Channels: **EMAIL** and **SMS**. **ZALO is refused** (`400`): MessageService only sends TRANSACTIONAL ZNS templates, so every marketing
Zalo message would be blocked with `ZALO_TEMPLATE_REQUIRED`.

### Template placeholders added per recipient
`{{fullName}}`, `{{email}}`, `{{phone}}`, `{{companyName}}`, `{{customerName}}`, `{{leadCode}}`, `{{productName}}`, `{{campaignName}}`,
`{{campaignCode}}`, `{{link.<key>}}` (signed click-tracking URL of the campaign link), `{{openPixelUrl}}` (use as
`<img src="{{openPixelUrl}}" width="1" height="1" alt="">`), plus MessageService's `{{unsubscribeUrl}}`. Campaign detail returns
`trackingWarnings` (unused links, links used by the template but not defined, missing pixel); scheduling is refused when the template uses
an undefined link (`422 undefined_link_placeholder`).

### Status flow
| From | Action | To |
|---|---|---|
| DRAFT | `schedule {sendAt?}` (null = now) | SCHEDULED |
| SCHEDULED | `unschedule` | DRAFT |
| SCHEDULED | worker when `ScheduledAt` ≤ now | SENDING |
| SENDING | worker when no QUEUED recipient remains | COMPLETED |
| SCHEDULED, SENDING | `pause {reason?}` (also automatic on NO_PROVIDER / SMS DAILY_LIMIT) | PAUSED |
| PAUSED | `resume` | SENDING (if started) / SCHEDULED |
| DRAFT, SCHEDULED, SENDING, PAUSED | `cancel {reason}` (queued recipients → SKIPPED `CAMPAIGN_CANCELLED`) | CANCELLED |

Only DRAFT campaigns can be edited (rowVersion, 409 on mismatch). Changing channel, segment or variant keys/splits clears the audience;
any edit resets the approval. Delete: DRAFT/CANCELLED without sent messages (soft delete).

### Audience snapshot and approval
`POST campaigns/{id}/audience` (DRAFT only) compiles the segment, applies the exclusions, assigns A/B variants deterministically
(SHA-256 of campaign + recipient → bucket 0–99) and bulk-inserts `mkt.CampaignRecipients` (unique `(CampaignId, Recipient)`, status QUEUED).
Rebuilding replaces the snapshot and resets approval. Max size `Marketing:MaxAudience` (100000, `422 audience_too_large`).

If the audience has more than `Marketing:ApprovalThreshold` (default 500) recipients, `schedule` returns `422 approval_required` until a
`campaigns.approve` holder calls `POST campaigns/{id}/approve {note?}`. Schedule also requires a usable template and, for EMAIL or when links
exist, a public base URL (`Messaging:PublicBaseUrl` or `messaging.email.publicBaseUrl`; `422 public_base_url_required`).

### Sending (`CampaignSender.RunOnceAsync(now)`, worker every `Marketing:WorkerIntervalSeconds` = 15 s)
- Registered only when `Workers:Enabled`; runs as the SYSTEM actor.
- Throttle: at most `ThrottlePerMinute` attempts in any rolling minute, spread over the worker interval; at most `Marketing:MaxBatchPerTick` per pass.
- Recipients are claimed with `UPDLOCK, READPAST` and a lease (`Marketing:LeaseMinutes`, 5); a crashed worker's claims are picked up after the lease.
- Every message goes through `IMessageDispatcher.SendAsync` with purpose MARKETING, `EntityType=CAMPAIGN`, `EntityId=campaignId` and
  `DedupeKey = mkt:{campaignId}:{recipientId}` – so consent, unsubscribe, the weekly frequency cap, provider selection and delivery logs are
  MessageService's. Re-processing a recipient returns the earlier delivery instead of sending twice.
- Result mapping: SENT → `SENT` (+ `campaign.sent` event); BLOCKED → `SKIPPED` with the block reason (`NO_CONSENT`, `UNSUBSCRIBED`,
  `FREQUENCY_CAP`, …); FAILED → `FAILED`; a dedupe hit still QUEUED (crash between MessageService's claim and the provider answer) →
  `FAILED`/`INTERRUPTED` (not retried, to avoid duplicates); lead/contact deleted since the snapshot → `SKIPPED RECORD_DELETED`.
- `NO_PROVIDER` / `DAILY_LIMIT`: nothing left the system, so the recipient stays QUEUED (its next attempt uses `…:{n}` as dedupe key) and the
  campaign is PAUSED with the reason.
- The person's current consent is re-read at send time (withdrawn consent → `SKIPPED NO_CONSENT`).

### Tracking (public, no auth)
- `GET /api/public/m/o/{token}` – 1×1 GIF, always 200; valid tokens record an OPEN event.
- `GET /api/public/m/c/{token}` – 302 to the link's stored `TargetUrl`; forged/tampered tokens, open tokens, or a link id that does not
  belong to the recipient's campaign → 404. The token never contains a URL and query parameters are ignored (no open redirect).
- Tokens: `base64url("o:{recipientId}" | "c:{recipientId}:{linkId}") . base64url(HMAC-SHA256[..16])`, key = `Marketing:TrackingSecret` or
  derived from `Security:DataEncryptionKey` with the label `xflow-crm/campaign-tracking/v1` (same mechanism as unsubscribe links).
- Each hit: `mkt.CampaignEvents` row, recipient counters (`OpenCount`, `ClickCount`, first open/click; a click also counts as an open),
  `LastActivityAt` of the lead and/or contact. The first click of a recipient adds a SYSTEM activity on the lead (or contact).
  The first click per recipient and link publishes `campaign.link_clicked`.
- With `appendUtm` (default) the stored target gets `utm_source=xflow-crm`, `utm_medium=<channel>`, `utm_campaign=<code>` unless present.

### Statistics (`GET campaigns/{id}/stats`)
audience, queued, sent, skipped, `skippedByReason[{reason,count}]`, failed, `excludedFromAudience[{reason,count}]`, uniqueOpens, uniqueClicks,
totalOpens, totalClicks, openRate (unique opens / sent), ctr (unique clicks / sent), clickToOpenRate, unsubscribes (recipients whose
unsubscribe record for the channel or ALL was created after their message was sent), unsubscribeRate, leadsCreated / leadsConverted /
returningLeads (`crm.Leads.UtmCampaign = code`; DUPLICATE leads count as returning), conversionRate, budget, actualCost, messageCost
(provider cost from `mkt.MessageDeliveryLogs`), totalCost = actualCost + messageCost, costPerLead = totalCost / leadsCreated,
budgetUsedPercent, per-variant and per-link breakdowns. Rates are fractions (0.5 = 50 %), null when the denominator is 0.

## Domain events (entity type `CAMPAIGN`, entity id = campaign id; both in `EventTypes.Triggerable`)
| Event | When | Payload |
|---|---|---|
| `campaign.sent` | a recipient's message was accepted by the provider | campaignId, campaignCode, campaignName, channel, recipientId, recipient, recipientEntityType, recipientEntityId, leadId, contactId, customerId, variant, ownerUserId, deliveryLogId |
| `campaign.link_clicked` | first click of a recipient on a link | same keys (no deliveryLogId) + linkKey, url, firstClick |

For CAMPAIGN events the automation context loads `campaign.*` and the recipient's `lead.*` (payload `leadId`, with its customer and owner)
or `contact.*`/`customer.*`, so workflows can e.g. `update_field lead.priority`, `create_task` for `lead.ownerUserId` or send a follow-up.
Note: the workflow per-entity limit `maxRunsPerEntityPerDay` counts per campaign for these events – raise it (≤ 1000) for click workflows.

## API (`/api/v1`) and permissions
| Endpoint | Permission |
|---|---|
| `GET marketing/segments` (search, entityType) · `GET marketing/segments/{id}` · `GET marketing/segments/meta` · `POST marketing/segments/{id}/preview?channel&sampleSize` | campaigns.view |
| `POST/PUT/DELETE marketing/segments` · `POST marketing/segments/preview {entityType, match, rules, channel?, sampleSize?}` | segments.manage |
| `GET marketing/tags` (entityType, search) · `GET marketing/tags/{entityType}/{entityId}` | campaigns.view |
| `POST marketing/tags {entityType, entityIds[], tags[]}` · `POST marketing/tags/remove {…}` | segments.manage |
| `GET marketing/campaigns` (status, channel, ownerUserId, segmentId, search) · `GET marketing/campaigns/{id}` · `GET …/{id}/recipients` (status, variant, search) · `GET …/{id}/stats` | campaigns.view |
| `POST marketing/campaigns` · `PUT …/{id}` · `DELETE …/{id}` · `POST …/{id}/audience` · `POST …/{id}/schedule {sendAt?}` · `…/unschedule` · `…/pause {reason?}` · `…/resume` · `…/cancel {reason}` · `PUT …/{id}/cost {actualCost}` | campaigns.manage |
| `POST marketing/campaigns/{id}/approve {note?}` | campaigns.approve |
| `GET /api/public/m/o/{token}` · `GET /api/public/m/c/{token}` | public |

Campaign lists and every campaign endpoint apply `DataScopeFilter` on `OwnerUserId` (out of scope → 404). Segments and tags are shared
marketing assets (no owner scope). Roles (migration 0600): ADMIN and MARKETING_MANAGER – all four; MARKETING_STAFF – campaigns.view,
campaigns.manage, segments.manage; EXECUTIVE – campaigns.view.

Errors: `400` validation (per-field `errors`), `403`, `404`, `409` rowVersion / duplicate name or code, `422` business rules:
`campaign_not_editable`, `campaign_not_draft`, `invalid_status_transition`, `segment_required`, `audience_not_built`, `audience_empty`,
`audience_too_large`, `approval_required`, `template_unusable`, `undefined_link_placeholder`, `public_base_url_required`,
`campaign_not_deletable`, `campaign_has_sends`, `segment_in_use`.

Audit actions: `segment.created|updated|deleted`, `tags.added|removed`, `campaign.created|updated|deleted|cost_updated|audience_built|approved|
scheduled|unscheduled|paused|resumed|cancelled|sending_started|completed`.

## Configuration
`Marketing:ApprovalThreshold` (500), `Marketing:MaxAudience` (100000), `Marketing:WorkerIntervalSeconds` (15), `Marketing:MaxBatchPerTick` (500),
`Marketing:LeaseMinutes` (5), `Marketing:TrackingSecret` (optional), `Workers:Enabled`. Uses `Messaging:PublicBaseUrl` /
`messaging.email.publicBaseUrl` for tracked links.

## Database (migration `0600_Marketing_Campaigns.sql`)
`mkt.Segments`, `mkt.EntityTags`, `mkt.Campaigns`, `mkt.CampaignVariants`, `mkt.CampaignLinks`, `mkt.CampaignRecipients`
(unique `(CampaignId, Recipient)`), `mkt.CampaignEvents`; adds `crm.Contacts.LastActivityAt` and index `IX_Leads_UtmCampaign`;
permissions and role mapping.

## Shared changes
- `OutboundMessage` gained an optional trailing `SubjectOverride` (EMAIL only), honoured by `MessageService` (A/B subjects).
- `EventTypes.CampaignSent|CampaignLinkClicked` (triggerable), `EntityTypes.Campaign`, automation catalog labels/context roots,
  `EntityContextLoader` CAMPAIGN context.

## Tests (`tests/XFlow.Crm.Tests/Marketing`)
Unit: compiler (parameters only, LIKE escaping, unknown fields/ops, enum whitelist, ranges, entity applicability, ALL/ANY, tags, consent
channel, every catalog field compiles with all its parameters bound), tracking tokens, variant split, UTM link builder, status flow, tracking warnings.
Integration (`MarketingApiFactory`: stub providers, threshold 3): preview counts/samples/eligibility, contact & customer segments with
contract expiry, injection attempts, approval threshold, sending with consent/unsubscribe skips and A/B subjects, throttle + pause/resume +
idempotent resume after a simulated crash, click redirect refusing foreign links and forged tokens + automation task, stats numbers, validation.

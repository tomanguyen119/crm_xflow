# Module: Marketing campaigns & segments (agent 8)

Nurture sequences (multi-step drips per lead) and lead intake enrichment / merge / assignment rules: see `lead-nurture.md`.

Saved, rule-based audiences over leads, contacts and customers; email/SMS campaigns sent through the shared `MessageService`;
open/click tracking; per-campaign statistics with UTM lead attribution.

Code: `Core/Marketing/*` (rule compiler, tokens, codes), `Infrastructure/Marketing/*`, `Infrastructure/Modules/MarketingModule.cs`,
`Api/Controllers/Marketing/*`, migrations `0600_Marketing_Campaigns.sql` and `0610_Campaign_Auto_Tracking.sql`, tests `tests/XFlow.Crm.Tests/Marketing/*`.

## Components
| Component | File | Purpose |
|---|---|---|
| `SegmentRuleCompiler` | `Core/Marketing/SegmentRules.cs` | Whitelisted JSON rules → parameterised SQL (pure, unit-tested) |
| `SegmentService` | `Infrastructure/Marketing/SegmentService.cs` | Segment CRUD, preview (count, sample, channel eligibility), entity tags |
| `AudienceQuery` | `Infrastructure/Marketing/MarketingInfrastructure.cs` | Runs a compiled segment; applies the exclusion rules shared by preview and snapshot |
| `CampaignService` | `Infrastructure/Marketing/CampaignService.cs` | Campaign CRUD, audience snapshot, approval, status flow, recipients, stats |
| `CampaignSender` / `CampaignSendWorker` | `Infrastructure/Marketing/CampaignSender.cs` | Throttled, resumable, idempotent sending through `IMessageDispatcher` |
| `CampaignTrackingService` | `Infrastructure/Marketing/CampaignTrackingService.cs` | Open pixel / click redirect, events, last activity, `campaign.link_clicked` |
| `HtmlLinkRewriter`, `CampaignAutoTracking` | `Core/Marketing/EmailTracking.cs` | Href tokenizer/rewriter, open-pixel injection, auto-tracking rules (pure, unit-tested) |
| `CampaignLinkStore` | `Infrastructure/Marketing/MarketingInfrastructure.cs` | Registers automatically tracked links (`IsAuto`) |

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
(`[{key, url, appendUtm}]`, absolute http(s) only), `autoTracking` (EMAIL, default `true`; omitted on update = unchanged).

Channels: **EMAIL** and **SMS**. **ZALO is refused** (`400`): MessageService only sends TRANSACTIONAL ZNS templates, so every marketing
Zalo message would be blocked with `ZALO_TEMPLATE_REQUIRED`.

### Template placeholders added per recipient
`{{fullName}}`, `{{email}}`, `{{phone}}`, `{{companyName}}`, `{{customerName}}`, `{{leadCode}}`, `{{productName}}`, `{{campaignName}}`,
`{{campaignCode}}`, `{{link.<key>}}` (signed click-tracking URL of the campaign link), `{{openPixelUrl}}` (use as
`<img src="{{openPixelUrl}}" width="1" height="1" alt="">`), plus MessageService's `{{unsubscribeUrl}}`. With automatic tracking (below) the
`link.*` and `openPixelUrl` placeholders are optional. Campaign detail returns `trackingWarnings`; scheduling is refused when the template uses
an undefined link (`422 undefined_link_placeholder`).

### Automatic tracking (EMAIL, `autoTracking = true`, the default)
After MessageService has rendered the template for a recipient (hook `SendOptions.EmailBodyTransformer`, EMAIL only, before the automatic
unsubscribe footer is appended), `CampaignSender` rewrites the HTML:
- **Links.** Every `href` of an `<a>`/`<area>` tag is found by a small tokenizer (double-, single- or unquoted values, `>` inside quoted
  values, comments, `<script>`/`<style>` contents skipped); only the value span is replaced, the rest of the HTML is kept byte for byte.
  An href is rewritten to `{publicBaseUrl}/api/public/m/c/{token}` when it is an absolute http(s) URL (≤ 2000 chars, no user-info) and is not
  the unsubscribe link or any other CRM public URL (`{publicBaseUrl}/api/public/…`, i.e. already tracked `{{link.*}}` URLs). `mailto:`, `tel:`,
  `#anchors` and relative links are left as they are. A second pass changes nothing.
- **Outlook conditional comments.** Inside downlevel-hidden conditional comments (`<!--[if mso]> … <![endif]-->`, read only by Outlook)
  the hrefs of `a`, `area` and VML elements (`v:roundrect`, `v:rect`, `v:oval`, … — the "bulletproof button" pattern) are found and
  rewritten with the same rules and the same link registration, so a VML button and its non-Outlook twin with the same URL map to the
  same stored `auto:` link. Conditionals may nest (`<![endif]-->` markers are balanced); one without a closing `<![endif]-->` is treated as
  an ordinary comment; downlevel-revealed markers (`<!--[if !mso]><!-->` … `<!--<![endif]-->`) are plain comments around normal markup.
  Ordinary comments are never touched, and other elements inside a conditional (e.g. `<link href>`) are not links.
- **Stored targets (no open redirect).** Each rewritten URL is a row of `mkt.CampaignLinks` with `IsAuto = 1`, key `auto:` + 40 hex chars of
  SHA-256(url), `Url` = the href (HTML-decoded) and `TargetUrl` = the href with UTM parameters added before the fragment. Static hrefs of the
  template are registered when the campaign is scheduled; hrefs built from placeholders (e.g. `?email={{email}}`) are registered the first
  time they are rendered, so a personalised link is one row per distinct URL. The click endpoint is unchanged: it only redirects to a link id
  stored for the recipient's campaign. Campaign detail lists them as `autoLinks` (marketer-defined `links` stay separate); stats `links[]`
  carry `isAuto`. The click activity on the lead shows the URL instead of the key; `campaign.link_clicked` carries `autoTracked`.
- **Open pixel.** When the rendered body does not contain the recipient's pixel URL, `<img … width="1" height="1">` is inserted before the last
  `</body>` that is not inside a comment (appended when there is none; after an unterminated trailing comment a `-->` is added first),
  so it is never placed inside a conditional comment. The plain-text part produced by the SMTP provider strips tags, so it has no pixel and no tracked hrefs.
- **Warnings.** With auto-tracking `trackingWarnings` only reports what cannot be tracked: `{{link.x}}` without a campaign link `x`, campaign
  links the template does not use, and hrefs that are not absolute http(s) URLs (relative/malformed). Without it (or for SMS): missing pixel,
  plain hrefs that are not tracked, and URLs in SMS text that are not `{{link.*}}`.

### Status flow
| From | Action | To |
|---|---|---|
| DRAFT | `schedule {sendAt?}` (null = now) | SCHEDULED |
| SCHEDULED | `unschedule` | DRAFT |
| SCHEDULED | worker when `ScheduledAt` ≤ now | SENDING |
| SENDING | worker when no QUEUED recipient remains | COMPLETED |
| SCHEDULED, SENDING | `pause {reason?}` (also automatic on NO_PROVIDER / SMS DAILY_LIMIT / SMS_BUDGET) | PAUSED |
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
- `NO_PROVIDER` / `DAILY_LIMIT` / `SMS_BUDGET` (monthly SMS budget, see automation.md): nothing left the system, so the recipient stays QUEUED (its next attempt uses `…:{n}` as dedupe key) and the
  campaign is PAUSED with the reason.
- The person's current consent is re-read at send time (withdrawn consent → `SKIPPED NO_CONSENT`).
- `MessageService` checks consent again for the address itself (a lead/contact with that email/phone and `MarketingConsent = 1`) and applies the weekly cap per person across channels (all emails/mobiles of the matching leads/contacts). Unsubscribe remains per address and channel.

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
The workflow limit `maxRunsPerEntityPerDay` counts these events **per recipient**, not per campaign: the rate-limit key is the payload
`leadId`, else `contactId`, else `recipientId` (`wf.WorkflowExecutions.RateLimitKey`, migration `0510`). Ten leads clicking the same campaign
run a click workflow ten times; one lead's sixth run in 24 h is cancelled with the default limit of 5.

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

## Campaign builder nodes and replies (migration `1030_Campaign_Nodes_Packages.sql`)
The campaign builder is the automation workflow builder (`/automation/workflows/{id}`); four nodes are added for campaign flows
(`Core/Automation/CampaignNodes.cs`, runner `Infrastructure/Automation/CampaignNodeRunner.cs`). They are validated when a workflow is saved
(`CampaignNodeCatalog.Validate`, mirrored client-side in `frontend/src/lib/campaignNodes.ts`), appear in the palette with a config form
(`automation/meta` → `nodeTypes`) and log one row per visit and recipient in `wf.CampaignNodeOutcomes` (inside the step transaction).
The recipient is the lead of the context, else the contact, else the customer (campaign events load the payload `leadId` / `contactId` / `customerId`).

| Node | Config | Behaviour | Outcomes |
|---|---|---|---|
| `wait_for_reply` (else = no reply) | `days` 0..90, `hours` 0..23 (at least one > 0), `channel` ANY/EMAIL/ZALO/SMS | Registers a `wf.ReplyWaits` row (deadline = now + span; replies count from the last message the execution sent, else the campaign event time) and parks the execution (`WAITING`). A matching reply (lead / contact id, normalised e-mail or phone, or the customer) continues on `next`; at the deadline it continues on `else`. Cancelling the execution cancels the wait. Test runs skip to `else`. | WAITING, REPLIED, TIMED_OUT, NO_RECIPIENT, TEST_RUN |
| `branch_field` (else = false) | `field` lead.score / lead.grade / lead.status / lead.priority / tag; `op` (score: gte gt lte lt eq neq; codes: eq neq in; tag: has not_has); `value` | Compares the lead field, or the tags (`mkt.EntityTags`) of the lead / contact / customer. | TRUE, FALSE |
| `update_opportunity` | `stage` (open stage), `createIfMissing` (true), `onlyForward` (true), `name` (placeholders), `estimatedValue` | Moves the recipient's open opportunity (the one linked to the lead first, else the customer's latest) with `OpportunityService.ChangeStageAsync` (never backwards when `onlyForward`), or creates one with `OpportunityService.CreateAsync` (owner = lead owner, else customer owner; `LeadId` kept). A lead without customer is skipped. | CREATED, MOVED, UNCHANGED, NO_CUSTOMER, NO_OPPORTUNITY |
| `convert_lead` | `createOpportunity`, `opportunityName` | `LeadService.ConvertAsync` (the existing conversion: customer match/creation, contact, optional opportunity). Converted / duplicate / unqualified leads are skipped. Later nodes see the converted lead. | CONVERTED, ALREADY_CONVERTED, NOT_CONVERTIBLE, NO_LEAD |

**Permissions of the record-changing nodes.** They act as the campaign owner when the execution comes from a `campaign.*` event of a campaign with
an owner, otherwise as the user who activated the workflow (`wf.Workflows.ApprovedBy`). That user needs `opportunities.update` (move),
`opportunities.create` (create) or `leads.convert` and the record must be in the user's data scope; otherwise the step fails with the reason.
**Idempotency:** results are recorded in `wf.WorkflowActionResults` (a re-executed node is skipped), an open opportunity is moved instead of
creating a second one, a converted lead is never converted twice.

### Replies
Replies were not captured before; they are now stored in `mkt.MessageReplies` (channel, normalised sender, lead / contact / customer, answered
delivery log and campaign, subject, first 1000 characters, source INTEGRATION / MANUAL) together with a `crm.Activities` row on the lead / customer.
- `POST /api/integration/v1/message-replies` — inbound integration (mail gateway, Zalo OA relay, SMS MO forwarder), signed like every
  integration call (`X-Api-Key` + HMAC, see `docs/INTEGRATION_GUIDE.md` §8b). Body `{channel, from, messageId?, inReplyTo?, receivedAt?, subject?, text?}`.
  `201` new reply / `200` duplicate `messageId` (idempotent per application); response `{replyId, duplicate, channel, sender, leadId, contactId,
  customerId, campaignId, wokenExecutions}`. Waiting executions that match are resumed at once. Audit `REPLY_RECEIVED`.
- `POST /api/v1/reply-waits/{id}/mark-replied {note?}` (`automation.manage`) — manual "replied" (phone call, meeting): records a MANUAL reply and
  resumes the execution on the replied branch. `422 reply_wait_not_waiting` when the wait or the execution is no longer waiting. Audit `REPLY_MARKED`.
- `GET /api/v1/message-replies?leadId&contactId&customerId&campaignId&channel` (`campaigns.view`).

### Per-node statistics
- `GET /api/v1/workflows/{id}/node-stats?from&to&includeTestRuns` (`automation.view`; from/to = Vietnamese days): every node of the current
  definition with executions, visits, step-log statuses `[{code,count}]`, recipient outcomes `[{code,count}]` and recipients waiting now.
- `GET /api/v1/workflows/{id}/node-stats/{nodeId}/recipients?outcome&includeTestRuns&page&pageSize` — recipients with outcome, detail, execution
  and, for waits, `waitId`, `waitStatus`, `waitDeadlineAt`.
- UI: "Thống kê theo bước" panel under the builder (`components/automation/NodeStatsPanel.tsx`); click an outcome to list its recipients and
  mark a waiting recipient as replied.

Tables (1030): `mkt.MessageReplies` (unique `(SourceApplicationId, ExternalMessageId)`), `wf.ReplyWaits`, `wf.CampaignNodeOutcomes`.
Tests: `Automation/CampaignNodeUnitTests.cs` (validation, branch evaluation), `Automation/CampaignNodeTests.cs` (save validation, signed reply wakes
the flow + idempotency + 401/400, manual mark-replied 403/404/400/422, timeout branch and cancel, opportunity create / move / no-backward /
missing permission, tag branch + conversion once, test runs and stats).

## Configuration
`Marketing:ApprovalThreshold` (500), `Marketing:MaxAudience` (100000), `Marketing:WorkerIntervalSeconds` (15), `Marketing:MaxBatchPerTick` (500),
`Marketing:LeaseMinutes` (5), `Marketing:TrackingSecret` (optional), `Workers:Enabled`. Uses `Messaging:PublicBaseUrl` /
`messaging.email.publicBaseUrl` for tracked links.

## Database (migrations `0600_Marketing_Campaigns.sql`, `0610_Campaign_Auto_Tracking.sql`)
`mkt.Segments`, `mkt.EntityTags`, `mkt.Campaigns`, `mkt.CampaignVariants`, `mkt.CampaignLinks`, `mkt.CampaignRecipients`
(unique `(CampaignId, Recipient)`), `mkt.CampaignEvents`; adds `crm.Contacts.LastActivityAt` and index `IX_Leads_UtmCampaign`;
permissions and role mapping. 0610 adds `mkt.Campaigns.AutoTracking` (default 1) and `mkt.CampaignLinks.IsAuto` (default 0).

## Shared changes
- `OutboundMessage` gained an optional trailing `SubjectOverride` (EMAIL only), honoured by `MessageService` (A/B subjects).
- `SendOptions` gained an optional `IEmailBodyTransformer` (EMAIL only, applied after rendering), used for automatic tracking.
- `EventTypes.CampaignSent|CampaignLinkClicked` (triggerable), `EntityTypes.Campaign`, automation catalog labels/context roots,
  `EntityContextLoader` CAMPAIGN context.

## Tests (`tests/XFlow.Crm.Tests/Marketing`)
Unit: compiler (parameters only, LIKE escaping, unknown fields/ops, enum whitelist, ranges, entity applicability, ALL/ANY, tags, consent
channel, every catalog field compiles with all its parameters bound), tracking tokens, variant split, UTM link builder, status flow, tracking warnings,
href rewriter (double/single/unquoted, entities, query strings and fragments, unsubscribe/mailto/tel/relative/own links untouched, Outlook VML
buttons and their HTML twins sharing one link, exclusions inside conditionals, nested/unclosed conditionals, pixel never inside a comment,
warnings for conditional links, comments and
`<style>` skipped, pixel injection, idempotent second pass, auto link keys).
Integration (`MarketingApiFactory`: stub providers, threshold 3): preview counts/samples/eligibility, contact & customer segments with
contract expiry, injection attempts, approval threshold, sending with consent/unsubscribe skips and A/B subjects, throttle + pause/resume +
idempotent resume after a simulated crash, click redirect refusing foreign links and forged tokens + automation task, stats numbers, validation,
auto-tracking of a plain template (links rewritten, pixel injected, redirects to the stored UTM targets incl. a personalised link, unknown link id
refused) and with auto-tracking off, click workflows limited per lead (10 leads → 10 runs; one lead's 6th run cancelled).

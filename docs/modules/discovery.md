# AI Lead Discovery engine

Finds potential customers for a product line from **licensed data sources** and public company homepages, scores them,
removes companies already in the CRM, and hands approved ones to the CRM as leads.

Code: `Core/Discovery` (connector contracts, website analyser, robots.txt policy, fit scoring & pitch),
`Infrastructure/Discovery` (sources, campaigns, runner, dedupe, importer, worker, connectors), `Api/Controllers/Discovery`.
Tables (`discovery` schema, migration 0700): `Sources`, `Campaigns`, `CampaignRuns`, `Results`; migration 1010 adds `SourceRequestLogs`,
`ImportBatches`, source limits (`RateLimitPerMinute`, `DailyQuota`) and registry verification columns on `Results`.
Permissions: `discovery.view` (ADMIN, EXECUTIVE, MARKETING_MANAGER, MARKETING_STAFF, SALES_MANAGER), `discovery.manage` (ADMIN, MARKETING_MANAGER, SALES_MANAGER).

## Compliance rules (enforced in code)
* Only licensed APIs (Google Places API (New), web search APIs, business-register APIs), files the user is allowed to use, and the **public homepage** of companies those APIs return. No logins, no form posts, no CAPTCHA handling, no crawling beyond `/`.
* `robots.txt` is fetched first and honoured for the user agent `xFlowCRM-Discovery` (5xx ⇒ treated as disallow, RFC 9309). 10 s timeout, 1 MB cap, UA `xFlowCRM-Discovery/1.0`, max 3 redirects.
* Social profiles / marketplaces (facebook.com, zalo.me, shopee.vn, ...) are not analysed. Requests to private / loopback / link-local networks are blocked (DNS pre-check + connect-time check, SSRF protection).
* Contact data is **never invented**: phone/email are stored only if published by the source listing or visibly on the homepage (`mailto:`/`tel:` links, or numbers next to a phone label), together with `PhoneSourceUrl` / `EmailSourceUrl`. Tax code only when printed next to "MST / Mã số thuế".
* Raw provider payloads are purged after `Discovery:RawRetentionDays` (default 30) – check your provider's caching terms (Google Maps Platform restricts caching of Places content; place IDs may be kept).
* Discovered companies are not contacted automatically. Leads created from discovery have `MarketingConsent = false`, so marketing messages are blocked by the messaging consent rules until consent is obtained.

## API
| Endpoint | Permission |
|---|---|
| `GET discovery/sources` – connectors, config, masked secrets (`********1234`), `isConfigured`, `configurationIssue` | manage |
| `PUT discovery/sources/{code}` `{ name?, isActive?, config?: {k:v}, secrets?: {k:v} }` – secret omitted = keep, `null`/`""` = remove | manage |
| `GET discovery/campaigns` (paging, `status`, `search`) / `GET discovery/campaigns/{id}` (campaign + stats + recent runs) | view |
| `POST discovery/campaigns` / `PUT discovery/campaigns/{id}` (with `rowVersion`) | manage |
| `POST discovery/campaigns/{id}/run` – starts/resumes the campaign (status RUNNING) and runs one batch now; returns the run | manage |
| `POST discovery/campaigns/{id}/pause` | manage |
| `GET discovery/results` (`campaignId`, `status`, `minScore`, paging, `search`, `sortBy=fitScore|collectedAt|confidence|companyName|province`) / `GET discovery/results/{id}` (incl. `raw`) | view |
| `POST discovery/results/{id}/approve { ownerUserId? }` → `{ leadId, leadCode, ... }` | manage |
| `POST discovery/results/{id}/reject { reason }` | manage |
| `PUT discovery/sources/{code}` also takes `rateLimitPerMinute`, `dailyQuota` (null = keep, 0 = no limit); `GET` returns them with `usedToday`, `canTest`, `searchIssue`, `capabilities` | manage |
| `POST discovery/sources/{code}/test { input?, config?, secrets? }` – real request with stored settings + unsaved edits → `{ success, message, httpStatus, durationMs, billableRequests, sample[] }` (provider errors are returned, not thrown; 422 `source_quota_exceeded` / `source_rate_limited` / `source_not_testable`) | manage |
| `GET discovery/sources/{code}/stats?days=30` – calls, requests, results, errors per Vietnam day, `usedToday`, `remainingToday`, last success / error | manage |
| `GET discovery/sources/{code}/logs?page&pageSize&errorsOnly` – request log (operation SEARCH/ENRICH/LOOKUP/TEST/IMPORT, request text, HTTP status, counts, duration, error, campaign) | manage |
| `POST discovery/imports/preview` (multipart `file`, optional `mapping` JSON `{field: columnIndex}`) → headers, suggested/applied mapping, mapping errors, row validation (codes `required`, `too_long`, `invalid_tax_code`, `invalid_phone`, `invalid_email`, `invalid_website`, `invalid_number`, `invalid_url`), duplicates of the first 50 rows | manage |
| `POST discovery/imports` (multipart `file`, `campaignId`, `mapping?`, `enrichWebsite?`) → import batch (total/valid/invalid rows, new, duplicates, skipped, row errors) | manage |
| `GET discovery/imports?campaignId` – import history | view |

Campaign fields: `name, productLine, sourceCodes[], enrichWebsite, industries[], provinces[], keywords[], companySizeMin/Max, targetCount,
dailyLimit, budget, costPerRequest, scheduleType (MANUAL|INTERVAL|CRON), scheduleCron, scheduleIntervalMinutes (≥15), requireReview,
autoImportMinScore (default 45), defaultOwnerUserId`. Status: DRAFT → RUNNING ⇄ PAUSED → COMPLETED.

## How a run works (`DiscoveryRunner.RunCampaignAsync`)
1. Takes a lease on the campaign (`LockedUntil`, `Discovery:RunLockMinutes`) – a second concurrent run gets 409.
2. Resolves the campaign's search sources. A missing connector, inactive source or missing API key ⇒ the run is recorded as FAILED with
   stop reason `SOURCE_NOT_CONFIGURED`, the campaign is paused, and a manual run returns **422 `source_not_configured`** with an explanation.
3. Builds text queries `keyword × province` (industries when no keywords) and continues from the stored cursor (`NextQueryIndex`, `NextPageToken`).
4. Before every billable request checks: valid results ≥ `targetCount` → `TARGET_REACHED` (campaign COMPLETED); results collected today
   (`Discovery:TimeZone` day) ≥ `dailyLimit` → `DAILY_LIMIT` (stays RUNNING, resumes next day – a partially processed page is fetched again and
   already stored companies are skipped); `costSpent + costPerRequest > budget` → `BUDGET_EXHAUSTED` (campaign PAUSED); no queries left →
   `QUERIES_EXHAUSTED` (COMPLETED). Cost per request = campaign `costPerRequest`, else the source config `costPerRequest`, else 0.
5. For every company: skip if already stored for this campaign, skip if a known employee count is outside `companySizeMin/Max`
   (Places and websites do not publish employee counts – the filter applies to connectors that do), enrich from the homepage,
   de-duplicate, score, store. Provider errors (invalid key, quota) end the run as FAILED with the provider's message.
6. With `requireReview = false`, NEW results with `fitScore ≥ autoImportMinScore` are imported immediately.

**De-duplication** (first match wins; result status DUPLICATE with type/id/reason): tax code (customers, leads) → normalised phone
(customers, contacts, leads) → website domain (customers; leads by website/email domain) → normalised company name **and** province
(customers, leads) → same provider record, phone or domain already found by another campaign.

**Fit score** = the standard `LeadScorer` with `RequestType = DISCOVERY` (comparable with other leads; max ≈ 55 without engagement),
plus explanation lines for campaign industry/province match and website check. Grade HOT ≥ 70, WARM ≥ 45.
**Confidence** (0..1) = 0.4 licensed listing + 0.1 operational + 0.1 address + 0.1 phone + 0.2 reachable website + 0.1 published tax code.
**Industry guess**: Google place type mapping, else website keyword signals, else empty. **Suggested pitch**: template per product line
mentioning only collected facts (no AI call).

**Approve** atomically moves NEW → APPROVED, then calls `ILeadIntakeService` (SourceChannel/RequestType `DISCOVERY`, `utm_source=discovery`,
`utm_medium=<source>`, `utm_campaign=<campaign code>`, `ExternalRef=discovery-result:<id>`, owner = request owner or campaign default owner).
Success → IMPORTED with `leadId`. If intake fails the result stays APPROVED with `importError` and approving again retries.

**Statistics** (`GET campaigns/{id}` → `stats`): found, valid (non-duplicate with phone, website or email), duplicates, verified (website
analysed), pendingReview, approved (APPROVED+IMPORTED), rejected, imported, potential (WARM/HOT, non-duplicate), averageFitScore, requests,
cost, costPerValidCompany, leadsCreated / opportunitiesCreated / opportunitiesWon / wonValue (opportunities whose `LeadId` is an imported
lead) and breakdowns by source, industry and province.

## Scheduling
`DiscoveryWorker` (registered when `Workers:Enabled=true`) checks every `Discovery:WorkerIntervalSeconds` for RUNNING campaigns with
`scheduleType` INTERVAL/CRON whose `NextRunAt` is due and runs them (`triggerType = SCHEDULE`). Cron expressions (5 or 6 fields) are
evaluated in `Discovery:TimeZone` (default Asia/Ho_Chi_Minh). It also purges raw payloads older than the retention period.

## Connectors (migration 1010)
| Code | Role | Connector | Notes |
|---|---|---|---|
| `GOOGLE_PLACES` | SEARCH | `GooglePlacesConnector` | Places API (New) Text Search |
| `SEARCH_ENGINE` | SEARCH | `SearchEngineConnector` | Google Custom Search JSON API / Bing Web Search v7 / Brave Search (`provider`). One candidate per company domain (social networks, marketplaces and `excludeDomains` dropped); name from the page title, `SourceUrl` = result URL. Campaigns using it always run the website analyser on the homepage. The HTTP client has URL logging removed (Google takes the key in the query string). |
| `BUSINESS_REGISTRY` | SEARCH (+ lookup) | `BusinessRegistryConnector` | `VIETQR` (tax-code lookup only – `searchIssue` explains it cannot be a campaign search source) or `GENERIC` JSON API with path templates and field paths (search by keyword/province and lookup). When active and configured (`verifyTaxCodes` ≠ false) every result with a tax code is checked: `RegistryVerified` (1 found / 0 not found / null not checked), `RegistryName`, `RegistryNote`; a missing address is filled from the register. |
| `FILE_IMPORT` | IMPORT | `FileImportConnector` + `DiscoveryFileImportService` | CSV/XLSX lists; rows → `CompanyFileImport.ParseRow` (only values from the file; ExternalId = `tax:<mst>` or `name:<normalised name>\|<province>`), then `DiscoveryRunner.ImportCompaniesAsync` (run with `TriggerType = FILE_IMPORT`, stop reason `FILE_IMPORTED`; campaign status and search cursor unchanged). |
| `WEBSITE_ANALYZER` | ENRICHMENT | `WebsiteAnalyzerConnector` | public homepage |

**Quota & statistics** (`DiscoverySourceUsage`): every external call goes through `TrackAsync` – checks `DailyQuota` (sum of
`RequestCount` for the Vietnam day) and `RateLimitPerMinute` (waits ≤ 5 s, otherwise `DiscoveryQuotaException`), then logs the call in
`discovery.SourceRequestLogs` (secret values scrubbed from error messages). A quota hit ends the run with `SOURCE_QUOTA` /
`SOURCE_RATE_LIMIT` (run COMPLETED, campaign stays RUNNING). Enrichment / registry lookups that hit a quota only mark that company as not
checked. Log rows are purged after `Discovery:RequestLogRetentionDays` (default 180). Provider setup: docs/INTEGRATION_GUIDE.md §12.

**UI**: Sources cards show usage today vs quota, limits, test-connection panel (input + inline result with HTTP status and sample) and the
statistics / request-log dialog (`SourceConnectorPanel.tsx`); the campaign dashboard has **Import from file** (`FileImportDialog.tsx`: file,
column mapping, preview with row errors and duplicates, website-check option, result and import history); the result detail shows the
business-register check.

## Configuring Google Places
1. Google Cloud console: enable **Places API (New)**, create an API key restricted to that API and to the server's egress IP, set a billing budget/alert.
2. CRM: Discovery > Sources > GOOGLE_PLACES: `secrets.apiKey`, optional config `languageCode` (vi), `regionCode` (VN), `pageSize` (≤ 20),
   `costPerRequest` (your Text Search price per request, in the campaign currency), then activate.
Each Text Search call (one page, ≤ 20 places) is one billable request; the field mask requests id, name, address, address components,
phones, website, types, business status and Maps URL (Text Search Pro/Enterprise SKU – check current pricing).

## Adding a connector (business directory, partner data feed)
1. Implement `IDiscoverySearchConnector` (or `IDiscoveryEnrichmentConnector` for an enricher) in `Infrastructure/Discovery/Connectors`:
   `SourceCode`, `Role`, `CheckConfiguration(settings)` (return a reason when keys are missing), and `SearchAsync(query, pageSize, settings, ct)`
   returning `DiscoveredCompany` records with `ExternalId` (stable provider id), `SourceUrl`, and only fields the provider actually returned
   (`EmployeeCount`, `TaxCode`, `Email` are welcome when the provider licenses them). Return `BillableRequests` for cost accounting and a
   `NextPageToken` for paging; throw `DiscoverySourceException` with a readable message for provider errors.
2. Register it in `ReportingModule` (`services.AddSingleton<IDiscoveryConnector, MyConnector>()`, plus a named `HttpClient`).
3. Add a `discovery.Sources` row in a new migration with `SourceType` DIRECTORY/PARTNER, `Role`, default `ConfigJson`, `IsActive = 0`.
4. Confirm the provider's terms allow storing the data in a CRM and contacting the companies; document retention limits.
5. Implement `ITestableDiscoveryConnector` (test-connection button) and, for lookup-only providers, override `CheckSearchConfiguration`.
   Call the provider through `IDiscoverySourceUsage.TrackAsync` if you call it outside the runner (quota + request log).
6. Add tests with a stub `HttpMessageHandler` returning the provider's recorded response shape (see `tests/XFlow.Crm.Tests/Discovery`).

## UI (frontend/src/pages/discovery)
- **Campaigns** (`/discovery/campaigns`): list of `CampaignDto` (found/target, duplicates/imported, cost/budget, schedule + next run, status filter);
  row opens the dashboard. **Campaign form** (`CampaignDialog`, discovery.manage) sends the full `CampaignRequest`: search sources picked
  from `GET discovery/sources` (role SEARCH; disabled/unconfigured sources are flagged), size min/max, target, daily limit, budget, cost per
  request, schedule (manual / interval ≥ 15 min / cron), manual review or auto-import score, default owner, website enrichment. Client
  validation (`campaignForm.ts`) mirrors `DiscoveryCampaignService.ValidateAsync`; server field errors are shown on the same fields.
- **Contract guard**: `campaign-request.contract.json` holds the exact body the form builds (checked by `campaignForm.test.ts`) and the form
  field names; `DiscoveryUiContractTests` posts that body to the real API, checks every field round-trips in `CampaignDto` and that every
  server validation error key is a form field.
- **Campaign dashboard** (`/discovery/campaigns/:id`, `GET discovery/campaigns/{id}`): KPIs (found vs target, valid, duplicates, verified
  websites, potential, review split, cost, cost per valid company, budget use, leads, opportunities, lead→opportunity rate, won value),
  breakdown by source / industry / province, recent runs with stop reasons, configuration, run/pause/edit.
- **Result detail** (results page row): fit score + grade, data confidence, inferred industry (and how), suggested pitch, "why approach"
  (fit reasons with points), website check (verified, title, description, signals, note), phone/e-mail evidence links, duplicate/lead links.


## Lead engine additions (migration 1110)

**Campaign criteria** (`CampaignRequest` / `CampaignDto`, columns `discovery.Campaigns.RegionsJson / BusinessTypesJson / TargetWebsitesJson /
SoftwareNeedsJson / AiResearch`):
- `regions` (NORTH / CENTRAL / SOUTH, `DiscoveryRegions` in `Core/Discovery/LeadEngineCriteria.cs`, current 34 provincial units plus former
  province names for matching): without explicit `provinces` the queries use the provinces of the selected regions; a company whose
  province / address is known to be in another region is skipped. The combination limit (2500) counts the region provinces.
- `businessTypes` (TNHH, CO_PHAN, TU_NHAN, HOP_DANH, HTX, HO_KINH_DOANH): detected from the listed and the registered name
  (`BusinessTypes.Detect`); a company of another detected type is skipped (before paid lookups when the listed name states it). The
  detected type is stored in `discovery.Results.BusinessType` and shown in the result detail.
- `softwareNeeds`: added to web-search queries (`SearchEngineConnector`, an OR group of at most 3 phrases), passed to registry / feed
  URL templates as `{needs}`, and matched (whole words, diacritic-insensitive) on the analysed website text; matches are stored in
  `MatchedNeedsJson`, add `software_need` points and a `campaign_software_need` reason, and are written into the imported lead's needs.
- `targetWebsites` (≤ 200 company domains; social networks / marketplaces refused): each is analysed directly by `WEBSITE_ANALYZER`
  (external id `site:<domain>`, named by its page title) at the start of a run, once per campaign. A campaign with only target websites
  needs no search source; without an active analyser the run stops with `source_not_configured`.
- `aiResearch`: optional AI web research (below) of every verified website.

**AI web research** (`DiscoveryAiResearcher`): an LLM pass (`IAiTextGenerator`) over the visible text the analyser fetched
(`Results.WebsiteText`, ≤ 8000 chars, purged with `RawJson` after `Discovery:RawRetentionDays`). The answer must be JSON with products /
services, industry, company size (only when the text states it), likely needs, fit level HIGH/MEDIUM/LOW with explanation and a pitch;
**every fact must cite the analysed site** (facts citing other URLs are dropped, an answer whose fit has no valid citation is
`INVALID_ANSWER`), e-mails / phone numbers are removed. Status in `AiResearchStatus`: DONE, NOT_CONFIGURED (no AI provider – the
rule-based output stays and the result says so), BUDGET_EXCEEDED (org AI budget), FAILED, NO_CONTENT, INVALID_ANSWER. Every call is
recorded in `ai.UsageLedger` (source `DISCOVERY_RESEARCH`, ref `DISCOVERY_RESULT`) and audited (`discovery.result.ai_research`). The fit
score stays rule-based. `POST /api/v1/discovery/results/{id}/research` (discovery.manage) runs it again for one result.

**Licensed JSON feeds** (`JsonFeedConnector`, sources `RECRUITMENT_FEED`, `ASSOCIATION_FEED`, `FORUM_FEED`, `PARTNER_FEED`, type FEED,
role SEARCH, inactive by default): one generic connector for any API / data feed the organisation is licensed to use. Config: `url`
(https template with `{query} {keyword} {province} {needs} {businessType} {page} {pageSize} {offset} {cursor}`), `method` GET/POST +
`bodyTemplate`, secret `apiKey` sent in `authHeader` (default Authorization) with `authPrefix`, `itemsPath` + `field*` mapping (same names
as the GENERIC business register), `paginationMode` PAGE (`firstPage`) / OFFSET / CURSOR (`nextCursorPath`), `pageSize`,
`maxPagesPerQuery`, `costPerRequest`. Same configure / test / quota / request-log UI as the other sources; the HTTP client has URL
logging removed. Facebook and LinkedIn are **not** sources: their terms forbid automated collection and the connector never logs in or
scrapes pages (see INTEGRATION_GUIDE §16.1).

**Leads keep their campaign**: `crm.Leads.DiscoveryCampaignId` (FK, backfilled from `Results.LeadId` and from `UtmCampaign` = campaign
code) is set by the importer. Campaign statistics count leads, qualified leads, converted leads and the lead conversion rate from it
(`leadsQualified`, `leadsConverted`, `leadConversionRate`).

**Inbound lead company check** (`LeadCompanyCheckService`, outbox handler `leads.company_check` on `lead.created` for channels WEBSITE
and IMPORT, duplicates skipped, idempotent): (1) the lead's website – or its corporate e-mail domain – is analysed by
`WEBSITE_ANALYZER`; (2) the tax code (from the form, or published on the website) is checked in `BUSINESS_REGISTRY`; without a tax code
a register that supports search looks the company name up (exact normalised match only). Empty lead fields (tax code, address, company
name, industry) are filled only from these sources. Every outcome is written to `crm.LeadEnrichmentLogs` (steps `WEBSITE_ANALYSIS`,
`REGISTRY_CHECK`; OldValue = VERIFIED / ANALYSED / NOT_FOUND / NOT_VERIFIED / SKIPPED / ERROR / FILLED) – an inactive source gives
"skipped: not configured", a used-up quota "skipped: quota …"; nothing is simulated. Calls go through `IDiscoverySourceUsage` (quotas,
request log). Audit `lead.company_checked`. `POST /api/v1/leads/{id}/company-check` (leads.update, lead data scope) runs it again; the
lead detail enrichment card shows the lines and the **Check company** button.

**UI**: `frontend/src/pages/leadengine` – `CampaignCriteriaFields` (in the campaign form), `ResultResearchPanel` (result detail: business
type, matched needs, AI research with source links, research button), `LeadEngineEnrichment` (enrichment card lines + company check
button), `feedSources.ts`; i18n namespace `leadEngineX`.

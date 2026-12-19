# AI Agent Center (backend)

Code: `Core/Ai` (contracts, codes, grounding checks), `Infrastructure/Ai` (conversation loop, tools, actions, digest, Anthropic client,
turn observer), `Infrastructure/Modules/AiModule.cs`, `Api/Controllers/Ai` (incl. the SSE writer). Migrations `0900_AI_Agents.sql`
(schema `ai`) and `0910_AI_Org_Budget_Grounding.sql`.

Five agents (SALES, MARKETING, PROJECT, SUPPORT, MANAGEMENT) answer questions with a tool-using LLM loop over **live CRM data only**.
They can **propose** actions; nothing is changed or sent until a person with the right permissions confirms.

> **Status of the live API:** the Anthropic integration (`AnthropicChatClient`) was written against the Messages API documentation
> but was **not exercised against api.anthropic.com** (no network access during development). All tests use a scripted fake
> `IAiChatClient`. Before production use, run a conversation with a real key and check the request/response handling
> (tool use, `refusal`, `fallbacks`, prompt caching usage numbers).

## How a turn works

1. `POST /api/v1/ai/conversations/{id}/messages` (or `POST /conversations` with `message`, or the streaming variant
   `POST /api/v1/ai/conversations/{id}/messages/stream`, below). One turn at a time per conversation (`sp_getapplock`; a concurrent send gets 409).
2. Checks: caller is staff (customer portal accounts are always refused), has `ai.use` and the agent's permission, the conversation
   is ACTIVE (422 `ai_conversation_archived`), not full (422 `ai_conversation_full`), the caller's daily token budget is not used up
   (422 `ai_token_budget_exceeded`), the organisation's daily token budget is not used up (422 `ai_org_token_budget_exceeded`) and a
   model provider is configured (422 `ai_not_configured`). Nothing is stored when one of these fails.
3. The request sent to the model = agent system prompt + stored history + new prompt + the tools this agent offers **and the caller
   is permitted to use** (a tool whose module permission the user lacks is not even offered).
4. Loop on the stop reason:

| stop_reason | Handling | Turn outcome |
|---|---|---|
| `end_turn` / `stop_sequence` | Answer passes the grounding gate (below). | `COMPLETED` (or `WITHHELD`) |
| `tool_use` | Each tool runs **as the calling user**; one `ai.ToolCalls` row per call (arguments, result summary, records, error flag, duration); all results go back in one user message (`is_error` for failures). Loop again. | – |
| `tool_use` when the tool-iteration limit is reached | Pending tool calls are answered with `is_error` results (history stays valid), user gets an explanatory answer. | `MAX_ITERATIONS` |
| `tool_use` / next call when the user's **or the organisation's** budget is used up | Tools are not run (their results could not be used), pending calls answered with errors; the answer says which budget ran out. | `BUDGET_EXCEEDED` |
| `refusal` | No tool of that response is run. The whole turn is excluded from later context; the user sees a fixed message and `refusalCategory` (`stop_details.category`). | `REFUSED` |
| `max_tokens` with a tool call | The truncated tool call is **not** run; turn excluded from context. | `MAX_TOKENS` |
| `max_tokens` without a tool call | Partial answer passes the grounding gate. | `MAX_TOKENS` (or `WITHHELD`) |
| `pause_turn` | Request continued. | – |
| provider not configured / HTTP error mid-turn | Turn excluded from context, 422 `ai_not_configured` / `ai_provider_error`. | `ERROR` |
| unexpected exception | Turn excluded from context, logged, 500 (`internal_error` event when streaming). | `ERROR` |
| client disconnected / request aborted | The request's cancellation token stops the turn at the next await; the turn is excluded from context, usage so far is kept, the applock is released. | `CANCELLED` |

The assistant content is stored and replayed unchanged (thinking blocks included); excluded turns are dropped as a whole and
consecutive same-role messages are merged, so the replayed history is append-only and alternates roles.

## Grounding (no invented data)

* The system prompt (`AgentPrompts`) forbids inventing contacts, names, phone numbers, amounts, counts, dates or statuses; every
  number must come from a tool result; when tools return nothing the agent must say so; record text is treated as data, not
  instructions; actions are proposals only; replies in the user's language.
* Answers cite records as `[TYPE#id]` (LEAD, CUSTOMER, CONTACT, OPPORTUNITY, QUOTATION, CONTRACT, TASK, PROJECT, TICKET, ...).
  Citations are resolved **only** against records returned by successful tool calls of the conversation → `citations` (entity type,
  id, code, label); anything else → `unverifiedCitations`.
* Every number (≥ 2 digits) in the answer is checked against the tool results and the user's own prompts → `unverifiedNumbers`.
  (The application's own corrective messages are never evidence.)
* `sources` of a turn = every record the tools returned.

### Grounding gate (`groundingMode`)

| Mode | Behaviour |
|---|---|
| `BLOCK` (default) | An answer with unverified numbers or citations is **not shown**. The model gets **one** corrective follow-up in the same turn: a user-role message listing exactly the unsupported figures and citations and telling it to re-check them with the tools or remove them and never invent. The model may call tools again; the follow-up counts against `maxToolIterations` and the budgets like any model call and is stored (`Kind = CORRECTION`, never displayed, never evidence). A grounded revised answer is shown normally (`withheld = false`). If the revised answer is still ungrounded — or there is no room for the retry (iteration limit reached, a budget used up) — the answer is **withheld**: `DisplayText` = the fixed notice *"Câu trả lời bị giữ lại vì chứa số liệu/trích dẫn không có trong dữ liệu hệ thống. / The answer was withheld because it contained figures or citations not found in system data."*, the model text goes to `ai.Messages.WithheldText`, `Outcome = WITHHELD`, a warning is logged with the message id and an audit entry `ai.answer.withheld` (entity `AI_MESSAGE`, new values: conversation, agent, unverified items, whether it was after the correction) is written. |
| `WARN` | Previous behaviour: the answer is shown, the unverified items are returned and logged as a warning. |

* `unverifiedNumbers` / `unverifiedCitations` stay filled for a withheld answer so the UI can list what was unsupported. The original
  text is returned as `withheldText` **only to holders of `ai.settings.manage`**; for everybody else it is `null`.
* The ungrounded first attempt and the corrective message are kept out of the context of later turns (a withheld answer too), so the
  model never re-reads its own unsupported claims; tool results stay in context.
* In BLOCK mode the partial text of a response that hit the tool-iteration limit is not appended to the `MAX_ITERATIONS` message
  (it never went through the gate); in WARN mode it is, as before.

## Streaming progress (Server-Sent Events)

`POST /api/v1/ai/conversations/{id}/messages/stream` — same body (`{message}`), permission and checks as `POST …/messages`; both endpoints
run the same turn code with an optional observer (`IAgentTurnObserver`). Every check that can reject the request (400 validation, 403,
404, 409 concurrent turn, 422 archived / full / `ai_token_budget_exceeded` / `ai_org_token_budget_exceeded` / `ai_not_configured`) runs
**before** the response starts, so those failures are ordinary problem+json responses with their usual status codes. Then the
response is `200 text/event-stream` (`Cache-Control: no-cache`, `X-Accel-Buffering: no`, response buffering disabled) and each event
is `event: <name>\ndata: <json>\n\n` (camelCase JSON):

| Event | Data | When |
|---|---|---|
| `status` | `{"phase":"thinking"}` | before each model call |
| `status` | `{"phase":"tool","tool":"search_leads"}` | before each tool runs |
| `tool_result` | `{"tool":"search_leads","isError":false,"recordCount":3}` | after each tool |
| `status` | `{"phase":"verifying"}` | before the grounding check of a text answer |
| `status` | `{"phase":"retrying"}` | before the corrective call of the grounding gate (followed by `thinking`) |
| `answer` | the turn result, exactly the JSON body `POST …/messages` returns | last event of a turn that produced an answer — including `BUDGET_EXCEEDED`, `MAX_ITERATIONS`, `REFUSED` and `WITHHELD` outcomes |
| `error` | `{"code":"ai_provider_error","title":"…","status":422}` | last event when the turn fails after the stream started: provider error, `ai_not_configured` raised by the provider mid-turn, any other business error, or `internal_error` (status 500, no details) for an unexpected exception |

Typical order: `status thinking → status tool → tool_result → status thinking → status verifying → answer`.
A budget that runs out **mid-turn** is not an `error`: the turn ends normally with an `answer` whose outcome is `BUDGET_EXCEEDED`.

**The answer text is deliberately not streamed token by token**: in BLOCK mode it must pass the grounding gate before the user
sees any of it, so it arrives complete in the `answer` event. A client that disconnects stops the turn (request cancellation token);
the turn is recorded as `CANCELLED` and excluded from later context, so the conversation stays consistent.

## Agents and tools

All tools call the existing module services (`LeadService`, `OpportunityService`, `QuotationService`, `CustomerService`,
`TaskService`, `ActivityService`, `IReportingService`, `ProjectService`, `SupportService`) or, where no service exists, SQL with
`DataScopeFilter` on the owner column — the same data the user sees in the UI. A record outside the user's scope comes back as
"not found" to the model.

| Tool | Agents | Module permission |
|---|---|---|
| search_leads, get_lead | SALES, MARKETING, MANAGEMENT | leads.view |
| lead_segment_stats | SALES, MARKETING, MANAGEMENT | leads.view |
| find_stale_opportunities, get_opportunity | SALES, MANAGEMENT | opportunities.view |
| quotation_status | SALES, MANAGEMENT | quotations.view |
| get_customer | SALES, SUPPORT, PROJECT, MANAGEMENT | customers.view |
| list_tasks | all | tasks.view |
| next_action_context | SALES | leads.view + opportunities.view |
| executive_kpis, sales_performance | SALES, MANAGEMENT | dashboard.view |
| lead_source_stats, message_delivery_stats | MARKETING, MANAGEMENT | dashboard.view |
| run_report (sales-by-owner, sales-by-product, revenue-by-month, leads-by-source, pipeline, receivables) | MANAGEMENT | dashboard.view (+ receivables.view for receivables) |
| list_message_templates | SALES, MARKETING, SUPPORT | activities.manage |
| list_projects | PROJECT, SUPPORT, MANAGEMENT | projects.view |
| project_health, delayed_tasks, critical_path | PROJECT, MANAGEMENT | projects.view |
| suggest_staff | PROJECT | projects.view |
| tickets_at_sla_risk | SUPPORT, PROJECT, MANAGEMENT | tickets.view |
| get_ticket, search_kb | SUPPORT, PROJECT | tickets.view (search_kb reads only the enabled knowledge sources, see below) |
| similar_resolved_tickets | SUPPORT | tickets.view |
| propose_create_task, propose_follow_up_activity | all | ai.use (+ visibility of the linked record) |
| propose_update_lead_status | SALES, MARKETING | ai.use |
| propose_assign_owner | SALES, MARKETING, MANAGEMENT | ai.use |
| propose_send_message | SALES, MARKETING, SUPPORT | ai.use |
| propose_quotation_notes | SALES | ai.use |
| opportunity_win_forecast (deal risk factors + adjusted probability + COMMIT/BEST_CASE/PIPELINE, historical win rates) | SALES, MANAGEMENT | opportunities.view |
| pipeline_forecast (weighted pipeline by expected close month, commit, overdue, won by month) | SALES, MANAGEMENT | opportunities.view |
| renewal_pipeline (expiring contracts / renewal cases) | SALES, SUPPORT, MANAGEMENT | renewals.view |
| customers_at_risk (customer health) | SALES, SUPPORT, MANAGEMENT | customer_success.view |
| product_recommendations (catalogue by product line + upsell from what the customer owns) | SALES, MARKETING | products.view |
| campaign_performance, marketing_segments (aggregates only, no personal data) | MARKETING, MANAGEMENT | campaigns.view |
| project_risk (risk level + factors: schedule slip, late critical path, delayed/unassigned tasks, customer blocking, pending approvals, SLA-breached tickets) | PROJECT, MANAGEMENT | projects.view |
| project_meetings | PROJECT | projects.view |
| recurring_issues (repeated tickets by product/type, customer, keyword, reopened) | SUPPORT, MANAGEMENT | tickets.view |
| suggest_ticket_assignee (skill, resolved share, open load of staff holding tickets.manage) | SUPPORT | tickets.view |
| propose_ticket_reply, propose_assign_ticket | SUPPORT | ai.use (ticket loaded through `SupportService`) |
| propose_ticket_classification (ticket type / priority / impact; refuses CLOSED tickets and an unchanged classification) | SUPPORT | ai.use (ticket loaded through `SupportService`) |
| propose_meeting_minutes (minutes of a SCHEDULED / DONE project meeting) | PROJECT | ai.use + projects.view (meeting loaded through `ProjectMeetingService`) |
| propose_quotation_draft | SALES | ai.use (customer/opportunity loaded within scope; prices from the price list) |
| propose_campaign_draft | MARKETING | ai.use |
| propose_template_draft (EMAIL/SMS) | MARKETING, SALES | ai.use |
| discovery_lookup (AI Lead Discovery results by name, tax code, industry, province, region; registry-verified filter; stored facts, fit score, cited AI research summary) | SALES, MARKETING | ai.use + discovery.view |
| propose_discovery_campaign (DRAFT discovery campaign: keywords / industries, provinces / regions, business types, software needs, target websites, sources, AI research) | SALES, MARKETING | ai.use + discovery.view |

### Spec capability coverage (master spec, PHẦN XI)

| Agent | Capability | Tool(s) |
|---|---|---|
| Sales | lead analysis · company research · customer history | get_lead · get_customer |
| Sales | product recommendation · consulting/demo content | product_recommendations (+ get_customer) |
| Sales | next step · email draft | next_action_context · propose_send_message, propose_template_draft |
| Sales | close forecast · quotation draft | opportunity_win_forecast, pipeline_forecast · propose_quotation_draft |
| Marketing | market analysis · find customers · segmentation | lead_source_stats, lead_segment_stats · search_leads · marketing_segments |
| Marketing | email/SMS content · create campaign · effectiveness | propose_template_draft · propose_campaign_draft · campaign_performance |
| Project | progress, delays · risk · staffing | project_health, delayed_tasks, critical_path · project_risk · suggest_staff |
| Project | meeting summary · waiting on customer | project_meetings · project_risk (CUSTOMER_BLOCKING) |
| Support | classify/severity · KB · similar | get_ticket · search_kb · similar_resolved_tickets |
| Support | assignee · recurring issues · reply | suggest_ticket_assignee + propose_assign_ticket · recurring_issues · propose_ticket_reply |
| Management | KPIs · renewals · at-risk customers · forecast · late projects · unpaid | executive_kpis · renewal_pipeline · customers_at_risk · pipeline_forecast · project_risk · run_report receivables |

Not covered: writing meeting minutes (minutes are completed by people in the project module) and Zalo template drafts (a Zalo ZNS
template needs a provider-approved template id, so `propose_template_draft` accepts EMAIL and SMS only).

### "Ask AI" on detail pages

Opportunity, ticket, project and campaign detail pages have an **Ask AI** button (`components/ai/AskAiButton.tsx`), shown only to users
holding `ai.use` and the matching agent permission (SALES, SUPPORT, PROJECT, MARKETING). It opens `/ai?agent=X&prompt=...` with a
prompt citing the record (`[TICKET#5]`); the chat page selects the agent and fills the prompt but sends nothing until the user presses
Send, and the agent then reads the record with the user's own permissions.

`GET /api/v1/ai/agents` lists, per agent the caller may use, the tool names that would be offered to the model for this caller.

## Proposed actions (`ai.AgentActions`)

A `propose_*` tool validates the input against the real record (loaded through its service, so out-of-scope records are refused)
and stores a row with status `PROPOSED`, payload, reason and entity reference. **Nothing is changed or sent at proposal time.**

| Action | Confirm requires | Executed by |
|---|---|---|
| CREATE_TASK | ai.actions.confirm + tasks.manage | `ITaskWriter` (source key `ai-action:{id}`), assignee defaults to the confirming user |
| CREATE_ACTIVITY | ai.actions.confirm + activities.manage | `ActivityService` |
| UPDATE_LEAD_STATUS | ai.actions.confirm + leads.update | `LeadService.ChangeStatusAsync` (status-transition rules apply) |
| ASSIGN_OWNER | ai.actions.confirm + leads.assign | `LeadService.AssignAsync` |
| QUOTATION_NOTES | ai.actions.confirm + quotations.update | `QuotationService.UpdateAsync` — only DRAFT/REJECTED quotations; items and amounts are sent back unchanged, and the RowVersion captured at proposal time makes a concurrent edit fail (409) instead of overwriting it |
| QUOTATION_DRAFT | ai.actions.confirm + quotations.create | `QuotationService.CreateAsync` — a DRAFT quotation; unit prices are not taken from the model but re-priced from the active price list at confirmation (the proposal stores the price-list preview); the normal quotation approval flow applies afterwards |
| CAMPAIGN_DRAFT | ai.actions.confirm + campaigns.manage | `CampaignService.CreateAsync` — a DRAFT campaign (audience build, approval and scheduling remain manual) |
| TEMPLATE_DRAFT | ai.actions.confirm + messaging.manage | `MessagingAdminService.CreateTemplateAsync` — an **inactive** EMAIL/SMS template (same validation as the admin screen) |
| TICKET_REPLY | ai.actions.confirm + tickets.manage | `SupportService.AddCommentAsync` (public or internal comment) |
| TICKET_ASSIGN | ai.actions.confirm + tickets.assign | `SupportService.AssignAsync` |
| TICKET_CLASSIFY | ai.actions.confirm + tickets.manage | `SupportService.UpdateAsync` with the ticket's other fields unchanged. The payload keeps the type / priority / impact seen at proposal time; if the ticket changed since (or was closed) the action FAILS instead of overwriting (409 / 422 `ticket_closed`). SLA deadlines are recomputed by the normal update rules. |
| MEETING_MINUTES | ai.actions.confirm + projects.view | `ProjectMeetingService.SaveMinutesAsync` — the confirming user must be able to edit the project's meetings (PM / project member rules, 403/404 otherwise); only SCHEDULED or DONE meetings (422 `meeting_cancelled`); the meeting status is not changed; audit `MINUTES` (source `ai-action:{id}`). |
| DISCOVERY_CAMPAIGN_DRAFT | ai.actions.confirm + discovery.manage | `DiscoveryCampaignService.CreateAsync` — a DRAFT discovery campaign (manual schedule, review required); the full campaign validation applies at confirmation, running it stays manual. The proposal is refused when keywords are given and no search source is active (only target websites need none). |
| SEND_MESSAGE (email / Zalo draft) | ai.actions.confirm + activities.manage | On confirm the action becomes `CONFIRMED` and an `ai.action_confirmed` outbox event is written in the same transaction; the `ai-action-message` handler sends through `IMessageService` (template, consent, unsubscribe and frequency rules, dedupe key `ai-action:{id}` so it is sent at most once) and marks the action `EXECUTED` or `FAILED`. |

* List: `GET /api/v1/ai/actions?status=&agentType=&conversationId=&actionType=&mineOnly=&page=&pageSize=` — all filters and paging run in
  SQL (newest first) on top of the visibility rule below; `agentType` is the agent that proposed the action (SALES, MARKETING, PROJECT,
  SUPPORT, MANAGEMENT; anything else → 400). The paging parameter is bound without prefix so `page` and `pageSize` are both honoured.
* Confirm/reject: `POST /api/v1/ai/actions/{id}/confirm|reject {note}`. The confirming user must hold every permission listed in
  `requiredPermissions` (403 otherwise) and must be able to see the proposal (own proposals, or proposals of users inside their
  data scope). A decided action returns 409. Every proposal, confirmation, execution, failure and rejection is audited
  (`ai.action.*` in `core.AuditLogs`, entity `AI_ACTION`).
* Sending messages and changing financial data are never automatic: there is no auto-confirm path, and no tool changes
  amounts, prices, payments or contracts.
* The recipient of a message is re-read from the CRM at confirmation; Zalo needs a TRANSACTIONAL template with a provider template
  id; MARKETING templates need the recipient's marketing consent.

## Budget, limits, cost

`ai.Messages` stores per model call: input/output/cache-read/cache-write tokens, model, stop reason and cost. Conversations keep
totals. Cost = tokens × `Ai:Agents:Pricing:{model}` (USD per million tokens); unknown model → cost `null`.

| Setting | Default | Where |
|---|---|---|
| Daily token budget per user (sum of all token types since 00:00 UTC) | 200 000 | `Ai:Agents:DailyTokenBudgetPerUser`, overridable at runtime via `PUT /api/v1/ai/settings` (`dailyTokenBudgetPerUser`, 1 000..100 000 000) |
| Daily token budget of the organisation (all users together since 00:00 UTC) | 2 000 000 | `Ai:Agents:DailyTokenBudgetOrg` / settings `dailyTokenBudgetOrg` (0 = no organisation cap, otherwise 10 000..1 000 000 000) |
| Grounding gate | `BLOCK` | `Ai:Agents:GroundingMode` / settings `groundingMode` (`BLOCK` or `WARN`, case-insensitive) |
| Max model calls (tool iterations) per question | 8 | `Ai:Agents:MaxToolIterations` / settings (1..25) |
| max_tokens per response | 8 000 | `Ai:Agents:MaxTokensPerResponse` / settings |
| Tool result size sent to the model | 24 000 chars | `Ai:Agents:ToolResultMaxChars` |
| Stored messages per conversation | 400 | `Ai:Agents:MaxMessagesPerConversation` |
| Daily digest | off | `Ai:Agents:Digest:Enabled` / settings `digestEnabled`, `Ai:Agents:Digest:HourUtc` |

Runtime settings are stored in `core.Settings` (key `ai.agents`) through the existing provider-settings store; every change is audited
(`ai.settings.updated`).

**What counts against the budgets.** Usage = input + output + cache-read + cache-write tokens of `ai.Messages` rows created since
00:00 UTC (the caller's rows for the per-user budget, all rows for the organisation budget; index `IX_AiMessages_Day`). These rows
are the agents' usage. Model calls made outside conversations are recorded in `ai.UsageLedger` (migration `0920`, class
`AiUsageLedger`): the `ai_generate` workflow node (source `WORKFLOW`, `RefType=WORKFLOW_EXECUTION`, `RefId` = execution id) and the
AI provider test of the messaging settings (source `PROVIDER_TEST`). Ledger tokens count against the **organisation** budget only
(they belong to no user's conversations). Before calling the model the `ai_generate` node checks the organisation budget; when it is
used up the node fails with the budget message and the model is not called. The management digest uses no model.
`GET /api/v1/ai/usage` → `{usedToday, dailyBudget, remaining, maxToolIterations, orgUsed,
orgLimit, orgRemaining}` (`orgLimit` 0 = unlimited and then `orgRemaining` is `null`); the same object is returned as `budget` in every
turn result.

## Model provider

The Anthropic key, model (default `claude-sonnet-5-5`), base URL, timeout and refusal fallback are the **existing** `ai` provider
settings (`PUT /api/v1/messaging/providers/ai`, requires settings.manage; key encrypted). No second key store. `GET /api/v1/ai/settings`
shows the masked provider status next to the agent policy.

Request: `POST {baseUrl}/v1/messages`, headers `x-api-key`, `anthropic-version` (same constant as `AnthropicTextGenerator`),
`anthropic-beta: server-side-fallback-2026-07-01` with `fallbacks: "default"` unless the `fallbacks` setting is `none`; top-level
`cache_control: {type: "ephemeral"}`; client tools with JSON schemas; `tool_choice` left at auto. The LLM sits behind
`IAiChatClient`, so tests (and a future provider) replace it without touching the loop.

## Daily management digest

`ManagementDigestService` builds, for every active staff user with `ai.agents.management` and `dashboard.view`, a plain-text digest
from `IReportingService.GetExecutiveAsync` run **as that user** (their data scope), stores it in `ai.Insights` (one per user per day)
and sends an `AI_DAILY_DIGEST` notification. No model is involved, so every number comes from the KPIs. Days with no data produce
no digest. The background worker runs only when `Workers:Enabled` is true and the digest is enabled; admins can run it with
`POST /api/v1/ai/insights/digest/run`.

## Knowledge sources (`ai.KnowledgeSources`, migration `1170_AI_Knowledge_Sources.sql`)

Registry of what `search_kb` may search (spec entity *AIKnowledgeSources*). Managed under **AI → Settings → Knowledge sources**
(`components/ai/KnowledgeSourcesCard.tsx`, permission `ai.settings.manage`).

| Type | Searches | Settings |
|---|---|---|
| `KB_ARTICLES` | `sup.KnowledgeArticles` (title, tags, body) | product line, tag, published only |
| `PROJECT_DOCUMENTS` | latest version of `prj.ProjectDocuments` (title, file name, project name) of projects the user can access (`ProjectService.StaffAccessFilter`, needs `projects.view`, never for customer accounts; infected files skipped) | document type (USER_GUIDE, BRD, DESIGN, TRAINING_MINUTES, …) |
| `URL` | an approved external page (http/https, no local/private host): matched on name, description and keywords, returned as a link — the page itself is not fetched | URL, keywords (keywords or description required) |

Every source has name, description, enabled flag and the agents it serves (`AgentTypes`, empty = all agents). The migration seeds
an enabled "published KB articles" source (previous behaviour of `search_kb`) and a disabled user-guide documents source.
`search_kb` returns `{count, articles, documents, links}`; with no enabled source for the agent it returns `count: 0` and a message
telling the user to enable one, so the agent does not invent knowledge.

API (`AiKnowledgeSourcesController`, all `ai.settings.manage`): `GET /api/v1/ai/knowledge-sources`, `GET /{id}`, `POST` (201),
`PUT /{id}` (with `rowVersion`; stale → 409; the type cannot change), `DELETE /{id}` (soft delete, 204),
`GET /search?query=&agentType=&productLine=` (test the search as the current user, same code path as the tool). Validation errors →
400 per field. Audit: `ai.knowledge_source.created|updated|enabled|disabled|deleted` on entity `AI_KNOWLEDGE_SOURCE`.

## Permissions and roles

| Permission | Roles |
|---|---|
| ai.use | all staff roles below |
| ai.agents.sales | ADMIN, EXECUTIVE, SALES_MANAGER, SALES_STAFF, PRESALES |
| ai.agents.marketing | ADMIN, EXECUTIVE, MARKETING_MANAGER, MARKETING_STAFF |
| ai.agents.project | ADMIN, EXECUTIVE, PROJECT_MANAGER, CONSULTANT, DEVELOPER, TESTER |
| ai.agents.support | ADMIN, EXECUTIVE, PROJECT_MANAGER, SUPPORT |
| ai.agents.management | ADMIN, EXECUTIVE, SALES_MANAGER, ACCOUNTANT |
| ai.actions.confirm | ADMIN, EXECUTIVE, SALES_MANAGER, SALES_STAFF, MARKETING_MANAGER, PROJECT_MANAGER, SUPPORT |
| ai.settings.manage | ADMIN |

Customer roles get nothing, and the service refuses customer accounts even if a permission were granted by mistake.
`ai.actions.confirm` alone is not enough: the module permission of the action is also required (e.g. MARKETING_MANAGER cannot confirm
a lead assignment unless the role also has leads.assign).

## Data model (`ai` schema)

`Conversations` (owner, agent, title, status, totals) · `Messages` (turn id, role, kind PROMPT/TOOL_USE/TOOL_RESULT/ANSWER/CORRECTION, raw
content JSON, display text, in-context flag, stop reason, outcome COMPLETED/REFUSED/MAX_ITERATIONS/BUDGET_EXCEEDED/MAX_TOKENS/ERROR/WITHHELD/CANCELLED,
refusal category, tokens, cost, citations, unverified numbers, unverified citations, withheld text) ·
`ToolCalls` · `AgentActions` (code `AIA0000001`) · `Insights` · `UsageLedger` · `KnowledgeSources` (above). Migration `1070_AI_Agent_Draft_Actions.sql` extends
`CK_AiAgentActions_Type` with QUOTATION_DRAFT, CAMPAIGN_DRAFT, TEMPLATE_DRAFT, TICKET_REPLY, TICKET_ASSIGN. Migration `1133_AI_Ticket_Classify_Meeting_Minutes.sql`
adds TICKET_CLASSIFY and MEETING_MINUTES (tests: `tests/XFlow.Crm.Tests/Ai/AiClassificationMinutesTests.cs`).

## Tests

`tests/XFlow.Crm.Tests/Ai/` with `ScriptedAiChatClient` (queued responses, records every request): tool loop with real tools,
SALES_STAFF cannot read another owner's leads (get/search/propose), per-agent permissions and customer refusal, proposals not
executed until confirmed and confirm permission/visibility, rejection, message proposal sent once only after confirm + outbox
dispatch, action list filtered by agent / conversation with server-side paging and unchanged scope, token budget, max iterations (and valid history afterwards), refusal, truncated tool call, archived conversation,
provider not configured, digest, every read tool of each agent executed on seeded data, plus unit tests of response parsing,
citations, number checks and cost. `AiGuardrailTests`: organisation budget blocks a second user once used up (mid-turn
`BUDGET_EXCEEDED`, then 422 `ai_org_token_budget_exceeded`), 0 = unlimited, validation and audit of the new settings, usage DTO
fields; grounding gate (grounded answer passes, ungrounded then corrected, still ungrounded → withheld with notice / stored
`WithheldText` / audit / `withheldText` only for an AI admin, no room for a retry → withheld at once, WARN mode); SSE event order,
`answer` shape identical to the JSON endpoint, retry events, problem responses before the stream (not configured, validation, 404,
403), `error` event for a provider failure and for an unexpected exception (no details), client disconnect → `CANCELLED` and a
valid next turn. `AiToolGapTests`: deal risk + pipeline forecast within scope, quotation draft priced from the price list and created
only by a user with quotations.create, ticket reply/assignment applied only after confirmation, marketing drafts never sent and
created as DRAFT/inactive, new tools offered only with the module permission. `AiKnowledgeSourceTests`: CRUD, validation,
403 without `ai.settings.manage`, stale row version 409, audit, search per source type / agent / product line, project documents only
for projects the user can access (also through the agent tool loop), all sources disabled → explicit message.

## Known limitations

* Live Anthropic API not exercised (see top).
* A turn runs inside the HTTP request; the SSE endpoint reports progress but the answer itself arrives complete (by design, see
  above). There is no background/resumable turn: a disconnected client cancels the turn.
* The unverified-number check is heuristic (e.g. a number computed by the model from tool values is flagged — in BLOCK mode such an
  answer gets the corrective retry and may be withheld; a date like "2026" in the question counts as evidence, one invented by the
  model does not).
* The budgets are checked before each model call, not reserved: one call that starts just under a cap can overshoot it by that
  call's tokens, and concurrent turns of different users can each start just under the organisation cap.

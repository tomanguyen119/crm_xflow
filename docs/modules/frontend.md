# Frontend (web app + customer portal)

React 18 + strict TypeScript + Vite single-page app in `frontend/`. It has two areas:

- the staff CRM, at `/`, which uses a sidebar layout;
- the customer portal, at `/portal`, which uses a top-nav layout and is meant for accounts with `userType = CUSTOMER`.

Customer accounts that open a staff route are redirected to `/portal`. Staff accounts that open `/portal` see a notice that links back to the CRM.

**Stack:**
- Tailwind (brand indigo scale with a teal `accent` scale)
- React Router 6, TanStack Query 5
- react-hook-form + zod
- i18next (`vi` is the default, `en` is also supported)
- @dnd-kit (Kanban), recharts (dashboards), @xyflow/react (workflow builder)
- `qrcode` (2FA QR), lucide-react icons

## Run

```bash
cd frontend
npm ci
cp .env.example .env.local        # optional
npm run dev                       # http://localhost:5173, proxies /api -> http://localhost:5080
npm run build                     # tsc -b && vite build -> dist/
npm run preview                   # serves dist/ with the same /api proxy
npm run lint                      # eslint, zero warnings allowed
npm test                          # vitest (unit tests)
npm run e2e                       # Playwright smoke tests (see below)
npm run screenshot:login          # builds nothing; screenshots /login from `vite preview` (run build first)
```

### Environment variables

| Variable | Default | Purpose |
|---|---|---|
| `VITE_API_BASE_URL` | `/api/v1` | API base URL compiled into the bundle |
| `VITE_PROXY_TARGET` | `http://localhost:5080` | Backend used by the dev/preview proxy for `/api` (not shipped to the browser) |
| `E2E_BASE_URL` | `http://localhost:5173` | Frontend URL for Playwright |
| `E2E_EMAIL`, `E2E_PASSWORD` | – | Staff account for the live smoke tests. Without them only the login-page test runs. |
| `E2E_PORTAL_EMAIL`, `E2E_PORTAL_PASSWORD` | – | Optional customer account for the portal smoke test |

### E2E smoke test against a live backend

1. Start the API on :5080.
2. Run `npm run dev`. Alternatively, run `npm run build && npm run preview` and set `E2E_BASE_URL=http://localhost:4173`.
3. Run:

   ```bash
   E2E_EMAIL=admin@example.com E2E_PASSWORD=... npm run e2e
   ```

The tests:
- log in;
- visit every main screen and fail if any page throws or shows an error state;
- check that the Kanban has 12 columns;
- open a project's Gantt chart;
- optionally, log in as a customer and check that the portal dashboard loads.

Playwright is pinned to 1.63.0 to match the browsers installed in the dev container. Do not run `playwright install` there.

## Structure

```
frontend/src
  app/            App.tsx (staff routes + guards), routes-extra.tsx (lazy routes incl. portalRoutes), menu.ts (sidebar), guards.tsx
  lib/            api.ts (HTTP client), sse.ts (event-stream parser), aiStream.ts (streamed AI turn), auth.tsx, permissions.ts, codes.ts (enums), format.ts, quotation.ts (calculator mirror),
                  workflow.ts (builder model + validator mirror), delivery.ts (Gantt layout, SLA clock), hooks.ts, errors.ts, zod.ts, toast.tsx
  i18n/           vi.ts (source dictionary), en.ts (typed to the same shape), i18next.d.ts (typed keys)
  types/          models.ts (CRM/sales), delivery.ts (projects/portal/support), auth.ts
  components/ui   Button, form controls, Modal/Confirm/Prompt, DataTable+Pagination, Tabs, Badge, Card, states
  components/shared  RemoteSelect, pickers, FilesPanel, ActivityTimeline, TasksPanel, SecretReveal, JsonView
  components/delivery GanttChart, CommentsPanel, ApprovalsPanel, DataSubmissionsPanel, SlaClock
  components/layout  Sidebar, GlobalSearch, NotificationsBell, LanguageSwitch, UserMenu, AppLayout
  pages/...       one folder per module (see Screens)
e2e/              playwright.config.ts, smoke.spec.ts
scripts/          screenshot-login.mjs
```

## Conventions

### API client (`lib/api.ts`)

- The access token is kept in memory only. The refresh token is stored in `localStorage` under `xflow.refreshToken`.
- When a request returns 401, the client calls `POST auth/refresh` and retries the request once.
  - The refresh is single-flight: concurrent 401s share one refresh call.
  - If the refresh fails, tokens are cleared and the user is logged out.
- Errors are RFC 7807 `ApiError {status, code, errors}` (`lib/errors.ts`):
  - `errorMessage` turns a backend `code` into a translated sentence (`errors.codes.<code>`, `ai.errors.<code>`); a bilingual "vi / en" title is cut to the UI language; a 403 keeps a specific server explanation (e.g. separation of duties) and falls back to the generic text only for a bare forbidden. Raw codes are never shown.
  - `errorLink` adds an "Open existing record" link to the toast when the problem carries `existingCustomerId` / `existingLeadId` / … (duplicate detection).
  - Field errors land on their inputs: `applyFieldErrors(err, form.setError, Object.keys(form.getValues()))` for react-hook-form (returns true only when every error found a field, so the toast is suppressed only then) and `serverFieldErrors` for plain-state forms. Every `Field` of the CRM forms has its `error` prop wired.
- `components/layout/ErrorBoundary.tsx` wraps the app, the staff layout outlet (reset on navigation) and the portal, so a render error shows a recoverable message instead of a white screen.
- `Accept-Language` follows the UI language.
- `api.stream(path, body, signal)` POSTs with `Accept: text/event-stream` through the same path (bearer token, 401 refresh + one retry, problem+json → `ApiError`) and returns the open `Response`. `lib/sse.ts` parses the body (`SseParser`: chunks split anywhere, several events per chunk, CRLF/LF/CR, CRLF split across chunks, multi-line `data`, comments, BOM; `readSseStream` decodes UTF-8 split inside a character). EventSource is not used because it cannot POST or send the Authorization header.

### Lists and edits

- Lists use `?page&pageSize&search&sortBy&sortDesc` → `{items,total,page,pageSize}`. A bare array is also accepted (`normalizePaged`).
- PUT requests send the `rowVersion` that was received.

### Permissions

- `can(perm)` / `hasPermission` accept the following, matched case-insensitively:
  - a single code;
  - an array, meaning all codes are required;
  - `{anyOf}`;
  - the wildcards `*` and `module.*`.
- Menu items, routes and action buttons are gated. A route that is denied renders the Permission Denied page.
- `visibleMenuGroups` (`app/menu.ts`) drops sidebar groups whose items are all hidden by permissions.
- The sidebar follows spec PHẦN XIV (10 groups: Tổng quan, Tìm kiếm KH, Marketing, Kinh doanh, Sản phẩm & Bán hàng, Triển khai dự án,
  KH & Hỗ trợ, Automation & AI, Báo cáo, Hệ thống). Every entry has a route and a permission (notifications excepted); entries for a
  filtered view carry it in the query string (`/discovery/results?status=NEW`, `/activities?type=CONSULT|DEMO`, `/opportunities?view=kanban`,
  `/tickets?status=CLOSED`, `/tickets?ticketType=BUG`, `/system/users?userType=CUSTOMER`, `/reports?tab=…&report=…`). `activeMenuKey`
  highlights exactly one entry (longest path, then the entry whose query parameters all match). List pages seeded from the URL are wrapped in
  `keyedBySearch` (remount when only the query changes). There are no "coming soon" placeholders.

### Enums and labels

- Enums live in `lib/codes.ts`. They are copied from Codes.cs and the SQL CHECK constraints.
- Ticket transitions are mirrored from `Core/Support/SlaCalculator.cs`.
- Labels come from i18n (`enums.<group>.<CODE>`).
- `en.ts` has the type `Dict<typeof vi>`, and translation keys are typed, so a missing key fails `tsc`.

### Pickers

No form asks for a typed numeric id.
- `components/shared/EntityPicker.tsx` is the shared async picker:
  - Debounced `?search=` over a paged list endpoint.
  - Keyboard navigation: arrows, Enter, Escape and Tab, with combobox/listbox ARIA.
  - An optional second line in each option.
  - Label resolution for an existing id, in this order: the selected item, then `initialLabel`, then a lookup (default `GET {path}/{id}`). It shows "…" while the lookup runs, and `#id` only when the record cannot be resolved.
- `RemoteSelect` is an alias kept for existing callers.
- `components/shared/pickers.tsx` builds on it:
  - `ContractPicker` shows code, title, customer and status.
  - `QuotationPicker` can filter by customer and status.
  - `ProjectPicker` resolves labels through `GET projects/{id}`.
  - `UserPicker` / `UserSelect` / `useUsers` list staff only (`userType=STAFF`); customer portal accounts are never offered as owner/assignee/PM.
  - `RecordPicker` takes the entity type at runtime: lead, customer, contact, opportunity, quotation, contract, payment, task.
- Where they are used:
  - SLA policy contract.
  - Change-request quotation, filtered by the CR's customer.
  - Ticket contract/project.
  - Ticket → project task: project picker, a phase select from the project's phases, and the user select for the assignee.
  - Project contract.
  - Payment contract.
  - Contract wizard quotation.
  - Workflow test-run record.
  - Audit log record filter. This falls back to a number input for entity types without a list endpoint.

### Formatting

- Money: `Intl.NumberFormat('vi-VN')`, VND with 0 decimals.
- Dates: `dd/MM/yyyy` in `Asia/Ho_Chi_Minh`. Backend date-times without an offset are treated as UTC.

### Quotation calculator

- `lib/quotation.ts` mirrors `QuotationCalculator`: round(qty×price) → line discount → header discount on the amount after the line discount → VAT per line.
- Rounding is half away from zero.
- `splitByPercent`: the last installment absorbs rounding.

## Screens

| Area | Routes |
|---|---|
| Dashboards | `/`, `/dashboard/sales`, `/dashboard/marketing` — `lib/dashboard.ts` builds the view from the payload: KPI groups with translated labels (`dashboard.kpi.<group>.<key>`), money in compact VND (`1,3 tỷ ₫` / `1.3B ₫`), percentages and counts, the period line; one single-axis bar chart per dataset with a fixed spec (category, series, value kind, month labels `MM/yyyy`), horizontal when labels are long; unknown datasets fall back to a generic spec |
| Leads | `/leads` (grid, filters, form, import), `/leads/:id` (score reasons, assign/status/convert/duplicates/rescore, activities, tasks, files) |
| Customers | `/customers`, `/customers/:id` (360°: contacts, opportunities, quotations, contracts, activities, tasks, files), `/contacts` |
| Opportunities | `/opportunities` (Kanban of 12 stages with drag & drop, WON/LOST reason prompt, column totals; list view), `/opportunities/:id` (stage history). `lib/opportunities.ts`: a new opportunity can only start in an open stage; leaving WON/LOST needs `opportunities.reopen` and a reason (sent as the note); probability is locked on closed stages; 422 `opportunity_has_contract` is translated |
| Tasks | `/tasks` (my tasks) |
| Products | `/products`, `/products/:id` (modules), `/price-lists`, `/price-lists/:id` (items editor) |
| Quotations | `/quotations`, `/quotations/new`, `/quotations/:id/edit` (live totals), `/quotations/:id` (submit/approve/reject/send/accept/decline/new version/PDF, versions) |
| Contracts | `/contracts`, `/contracts/new` (wizard from a quotation, installments must sum to 100%), `/contracts/:id` (sign, status, payment schedule, renewal; "Open delivery project" → `POST projects/from-contract/{id}` for SIGNED/IN_PROGRESS with `projects.manage`, `deployment_not_ready` explained; an amber banner when `deploymentConditionLostAt` is set — "deployment condition no longer met because of a refund since <date>, the project keeps running, a manager must decide" — linking to the contract's refunds and payments; payment codes link to the payment detail) |
| Payments | `/payments` (record/confirm/reject; the recorder cannot confirm their own payment — `lib/payments.ts` `canConfirmPayment`, button disabled with a hint, column "recorded by"; refunded amount column, REFUNDED status, Refund row action), `/payments/:id` (payment detail with its refunds), `/payments/refunds` (refund requests, below), `/receivables` (contract status per row; "collected" is net of approved refunds) |
| Integration | `/integration/applications[/:id]` (edit, rotate key / callback secret shown once with copy), `/integration/requests`, `/integration/sync-logs` (retry), `/integration/webhook-events` |
| Automation | `/automation/workflows`, `/automation/workflows/:id` (React Flow builder, palette from `automation/meta`, per-node config, validate, save, activate/pause/test-run), `/automation/executions[/:id]` |
| Messaging | `/messaging/templates` (CRUD + preview), `/messaging/logs`, `/messaging/providers` (masked secrets, test send), `/messaging/unsubscribes` |
| Lead discovery | `/discovery/campaigns`, `/discovery/results` (statuses NEW/DUPLICATE/APPROVED/REJECTED/IMPORTED, approve/reject only where the API allows), `/discovery/sources` (active toggle, config, masked secrets, configuration issues) |
| Marketing campaigns | `/marketing/campaigns`, `/marketing/campaigns/:id`; detail described below |
| Segments and tags | `/marketing/segments`, `/marketing/segments/:id` (segment builder), `/marketing/tags` |
| AI Agent | `/ai`, `/ai/c/:id` (chat), `/ai/actions` (proposed actions inbox), `/ai/insights` (management digests), `/ai/settings`; details below |
| Reports | `/reports` (any report from `reports/{name}`, totals row, xlsx download) |
| Projects | `/projects`, `/projects/:id`; detail described below |
| Support | `/tickets`, `/tickets/:id`; detail described below |
| Support setup | `/change-requests` (workflow-aware editor, below), `/sla-policies` (CRUD + scan now), `/kb`, `/kb/:id` |
| System | `/system/users` (staff/customer account type; customer accounts need a customer and only get customer roles; warning when a department-scoped role has no department — `lib/users.ts`), `/system/roles` (permission matrix), `/system/departments`, `/system/holidays` (public holidays, `settings.manage`, below), `/system/skills`, `/system/audit-logs`, `/profile` (change password with errors on the fields, 2FA setup with QR, language) |
| Customer portal | `/portal`, `/portal/projects[/:id]`, `/portal/tickets[/:id]`, `/portal/kb[/:id]`, `/portal/profile`; details below |

**Project detail (`/projects/:id`)** has these tabs:
- Overview with phases.
- WBS tasks: add/edit/progress/delete, plus dependencies.
- Gantt: shows the critical path, baseline ghost bars, delayed tasks, milestones, links and a today line, with day/week/month zoom.
- Members, with staff suggestions by skill.
- Approvals.
- Customer data submissions, with review.
- Comments, which can be internal or public.
- Files.

The page also has actions for status changes and for setting the baseline.

**Public holidays (`/system/holidays`)**: list per year (`GET settings/holidays?year=`), add/edit/delete with `settings.manage`. The page explains that holidays are skipped by the SLA business-hours clock and the project working-day calendar, that saving or deleting a holiday recalculates the SLA deadlines of open business-hours tickets automatically (deadlines already passed are not changed), that project schedules already planned are not recalculated, and that each year must be entered. After a save/delete the toast reports the response's `ticketsRecalculated` ("Đã lưu. Đã tính lại hạn SLA cho N ticket đang mở.", a separate text for 0; the plain saved/deleted text when the field is absent — `lib/holidays.ts` `ticketsRecalculated` / `holidayToastKey`). A duplicate date is shown on the date field (client check against the loaded year and the API's 409); 400 field errors are shown on their fields (`lib/holidays.ts`).

**Change requests (`/change-requests`)**: `lib/changeRequests.ts` mirrors `ChangeRequestWorkflow`. The status select offers only the allowed transitions (APPROVED only with `change_requests.approve`); a reason is required for REJECTED/CANCELLED and for billable → free; the billable flag is editable only in DRAFT/ESTIMATED and towards free only for approvers; billing and quotation are locked once APPROVED/IN_PROGRESS; DONE/CANCELLED requests are read-only. Approval prerequisites (approved quotation / ticket IN_SCOPE) are hinted and the API's codes are translated.

**Refunds** (`lib/refunds.ts`):
- "Hoàn tiền / Refund" on a payment row and on the payment detail, with `payments.record`, only for CONFIRMED payments with something left (`canRefund`; REFUNDED = fully refunded). The dialog loads `GET payments/{id}` and shows amount, refunded, pending refunds and the maximum = amount − `refundedAmount` − pending refunds (`refundableAmount`); fields: amount (`components/ui/MoneyInput.tsx`, VND grouped while typing, "max" hint), method (BANK_TRANSFER/CASH/OFFSET), date, reference, reason. Client checks (`validateRefund`, used as the react-hook-form resolver) mirror the API; 422 `refund_exceeds_payment` lands on the amount field, 400 field errors on their fields (`applyFieldErrors`).
- `/payments/refunds` (tab next to Payments): `GET payments/refunds?status&contractId&page&pageSize`, status filter from the URL (default PENDING_APPROVAL, `status=ALL` for every status), contract filter. Approve (optional note) / reject (note required) with `payments.confirm`; the requester's own refund has a disabled Approve with the separation-of-duties hint (`canApproveRefund`), and the API's 403 `separation_of_duties` is translated.
- Refunds are also listed on the payment detail with the same actions.

**Notifications bell**: the server's `title`/`body` are shown as sent; types that need a label get `topbar.notificationTypes.<TYPE>` (currently `DEPLOYMENT_CONDITION_LOST`, shown in amber). The click target is the relative `link`, else the notification's `entityType`/`entityId` (CONTRACT → `/contracts/{id}`) — `lib/notifications.ts`.

**Workflow builder**: trigger events come from `automation/meta` as objects (`lib/workflow.ts` `normalizeTriggerEvents`), are labelled `automation.events.<code>` (falls back to the API label; includes `payment.refunded` and `contract.deployment_condition_lost`), show their entity type, and the node config panel lists the trigger's context roots as copyable `{{root.}}` variables.

**Ticket detail (`/tickets/:id`)** has:
- A live SLA countdown for first response and resolution. It shows breach flags and pauses while the ticket is waiting for the customer.
- Status transitions, limited to those the backend allows.
- Assign.
- Scope decision.
- Convert to a change request, or to a project task.
- Internal and public comments.
- History and files.

The tickets list has filters, including SLA-risk-only and open-only.

**Segment builder (`/marketing/segments/:id`)**:
- Fields, operators, options and limits all come from `GET marketing/segments/meta`. Nothing is hardcoded. The value editor is chosen from the field kind and operator (`lib/segments.ts`).
- Changing the entity type drops rules that do not apply to the new type.
- The match can be ALL or ANY.
- Live preview is debounced, using `POST marketing/segments/preview` for unsaved rules. It shows the count, a sample, and eligibility for the chosen channel.
- Users without `segments.manage` get a read-only view that uses the saved-segment preview.
- `/marketing/tags` adds and removes tags on leads, contacts and customers, and shows tag counts.

**Campaign detail (`/marketing/campaigns/:id`)**:
- The create/edit dialog covers channel (EMAIL/SMS), template, segment, A/B subject variants (EMAIL only, 2 to 5, splits summing to 100), tracked links, throttle, budget and owner.
- EMAIL campaigns have an `autoTracking` toggle (on by default; help text explains that links are rewritten to tracked links and an open pixel is added). It is sent as `autoTracking` (null for SMS, so the stored value is kept).
- Overview shows whether automatic tracking is on and, separately from the marketer's `links`, the `autoLinks` (URL, UTM target, unique/total clicks matched by key from `GET …/stats`).
- Action buttons follow the `allowedActions` the backend returns, combined with permissions: build audience (the result dialog shows exclusions by reason), approve (only with `campaigns.approve`), schedule (now or a +07:00 time sent as UTC), unschedule, pause, resume, cancel (a reason is required), update cost, and delete.
- `trackingWarnings` are shown in a prominent banner. Known messages are localised (undefined/unused link, no pixel, untrackable href, untracked links with auto-tracking off, SMS URL) and anything else is shown as-is.
- An approval banner shows the threshold and who approved, and says when the campaign is still awaiting approval.
- Tabs:
  - Overview.
  - Recipients: paged, with status and variant filters, and the skip reason for each recipient.
  - Stats: KPI tiles, the funnel, skipped by reason, excluded from the audience, per-variant table and chart, and per-link clicks (automatically tracked links carry an "Auto" badge instead of their `auto:…` key). Stats refresh every 15 seconds while the campaign is SENDING.

**AI Agent Center (`/ai`)**: the menu group is gated by `ai.use`. It is staff only, because customer accounts are redirected to `/portal` by the StaffOnly guard.
- The agent picker shows only the agents returned by `GET ai/agents`, with their tools.
- A usage meter reads `GET ai/usage`, and is updated from the `budget` returned by each turn. When `orgLimit > 0` it also shows the organisation's usage (`orgUsed` / `orgLimit`, `orgRemaining`).
- Sending is disabled when the caller's budget (`remaining <= 0`) or the organisation's (`orgLimit > 0` and `orgRemaining <= 0`) is used up, with a message naming which one (`lib/ai.ts` `budgetBlock`).
- The conversation list shows active or archived conversations, and conversations can be archived and reopened.
- Chat: a turn is streamed through `POST ai/conversations/{id}/messages/stream` (`lib/aiStream.ts` `streamTurn`). A new conversation is first created with `POST ai/conversations {agentType, title}` (title = the first 80 characters of the question), the page moves to `/ai/c/:id` (both chat routes share one component, so the running turn survives the route change) and the turn is streamed.
  - Live progress: `status` events give the phase ("Đang suy nghĩ…", "Đang tra cứu: <tool label>", "Đang kiểm chứng số liệu…", "Đang yêu cầu AI sửa lại…"); `tool`/`tool_result` events build a running list of tool steps with record counts (`reduceProgress`). Tool labels are `ai.toolLabel.<tool>` (falls back to the tool name).
  - `answer` carries the same TurnResult as `POST …/messages` and is handled like it (budget cache, history, actions). `error` events become an `ApiError` with their code, so they are shown like errors returned before the stream. A stream that ends without either is reported as `ai_stream_interrupted`.
  - Stop aborts the request (AbortController); the question is put back in the input and the conversation is reloaded.
- Answers:
  - `[TYPE#id]` citations become links (`lib/ai.ts` `parseAnswer` / `recordRoute`), but only when the backend verified them, meaning they appear in `citations`.
  - Unverified citations and unverified numbers are flagged (WARN grounding mode, or answers that are not withheld).
  - Withheld answers (`withheld: true`, BLOCK grounding mode) get a distinct amber bubble with the notice (the message text), the unsupported figures and citations, and — only when the API sends `withheldText` (admins with `ai.settings.manage`) — a collapsible "Original answer (admins only)".
  - REFUSED, MAX_ITERATIONS, BUDGET_EXCEEDED and MAX_TOKENS outcomes get a notice.
  - API errors 422 `ai_token_budget_exceeded`, `ai_org_token_budget_exceeded`, `ai_conversation_archived`, `ai_conversation_full`, `ai_not_configured`, `ai_provider_error`, and 409 (busy) are shown inline.
- Each turn has a collapsible tool-call trace: tool name, duration, error flag, result summary, arguments and records.
- Proposed actions are shown inline under the answer of their turn, and also in the inbox.
  - Actions carry no turn id, so they are matched to a turn by time.
  - The inbox filters by status, action type, agent (`agentType`, filtered on the server) and "mine only".
- Each action shows a preview of what it will do: current → proposed for a status, owner or quotation-notes change, and the message preview for SEND_MESSAGE.
- Confirm and reject need `ai.actions.confirm`, and confirm also needs `canConfirm`; the missing `requiredPermissions` are listed. Errors 403, 404 and 409 get specific messages. The reject note is optional, as in the API.
- "Run digest now" and the settings page require `ai.settings.manage`, because that is what the API checks.
- Settings: per-user budget, organisation budget `dailyTokenBudgetOrg` (0 = no cap, else 10,000..1,000,000,000), tool iterations, response tokens, grounding mode `groundingMode` (BLOCK default / WARN, with help text per mode) and the digest toggle. Ranges are checked client-side (`validatePolicy`) and 400 field errors from the API are shown on their fields.

**Customer portal (`/portal`)** provides:
- A dashboard with pending approvals, open tickets, tickets waiting for the customer, contracts and amounts due.
- Project detail with progress, phases and tasks, Gantt, approve/reject (a note is required to reject), data upload and discussion.
- Tickets: create, comment, confirm resolution, and rate after closing.
- The knowledge base.

**Future modules** appear in the sidebar only as disabled "Sắp ra mắt / Coming soon" entries. There are currently none left.

## API assumptions (the backend must honour these)

### Auth
- `POST auth/login` returns `{accessToken, refreshToken, user}` or `{requiresTwoFactor:true}`.
- `GET auth/me` returns `{id, email, fullName, userType, customerId, roles[], permissions[], dataScope, preferredLanguage, twoFactorEnabled}`.

### Opportunities
- `GET opportunities/pipeline` returns all 12 stages, each with `items`.

### Users and roles
- Users carry `roleCodes` (or `roles`).
- `GET roles/{id}` returns `permissionCodes`.
- `GET permissions` returns `{code, module, name}`.

### Files
- `POST files` returns `{id, ...}`. The frontend then uses `id` as `fileId` for project data submissions and approvals.
- Approval attachments are uploaded with `entityType=PROJECT, category=APPROVAL`.

### Delivery
- Shapes follow `docs/API_CONTRACT.md`, section "Delivery".
- Dictionary rows are camelCase.
- Comment attachments arrive as `attachmentsJson`.

### Tickets
- `GET tickets/{id}` returns `{ticket, comments, history, changeRequests}`.

### AI Agent Center
- `POST ai/conversations {agentType, title}` without `message` creates the conversation without running a turn (`turn: null`); the turn then runs through `…/messages/stream`.
- Stream events: `status` `{phase: thinking|tool|verifying|retrying, tool?}`, `tool_result` `{tool, isError, recordCount}`, `answer` (TurnResult), `error` `{code, title, status}`. A `tool_result` closes the oldest running step of the same tool. Unknown events are ignored.
- Budgets carry `orgUsed`, `orgLimit` (0 = unlimited) and `orgRemaining` (null when unlimited). Messages and turn answers carry `withheld` and `withheldText` (null unless the caller has `ai.settings.manage`); stored messages may also carry `unverifiedCitations`, otherwise they are recomputed from the text (or from `withheldText`).
- AI settings `policy` has `dailyTokenBudgetOrg` and `groundingMode`; PUT accepts the whole policy and returns 400 `errors` keyed by field name.

### Payments and refunds
- `GET payments/{id}` carries `refundedAmount` (sum of CONFIRMED refunds only) and `refunds[]`; list items carry `refundedAmount`. Payment status `REFUNDED` = fully refunded.
- `POST payments/{id}/refunds {amount, reason, method, refundedAt: yyyy-MM-dd, reference?}` → 201; 422 `refund_exceeds_payment`. Assumed limits: reason ≤ 1000 characters, reference ≤ 100.
- `POST payments/refunds/{id}/approve {note?}` / `…/reject {note}`; 403 code `separation_of_duties` for the requester. No `rowVersion` is sent.
- Contracts carry `deploymentConditionLostAt` (null when the condition holds).
- Holiday POST/PUT/DELETE responses carry `ticketsRecalculated` (DELETE may now answer 200 with a body; 204 still works).
- Notifications carry `entityType`/`entityId`.

### Reports
- `reports/{name}?format=json` returns `{columns[{key,title,type}], rows, totals}`. A bare array also works.

## Tests

- `src/lib/api.test.ts`: refresh and retry, the single-flight refresh, logout when the refresh fails, problem+json field errors.
- `permissions.test.ts`: the permission helper.
- `quotation.test.ts`: the same cases as the backend `SalesRulesTests`, plus rounding and header-discount edge cases.
- `workflow.test.ts`: the workflow builder's validator mirror.
- `delivery.test.ts`: Gantt layout, SLA states, the ticket transition table.
- `segments.test.ts`: the segment rule editor logic (value editor by kind/op, field/op changes, entity filtering, validation against meta limits, normalisation).
- `EntityPicker.test.tsx`: label resolution (selected, then given, then looked up, never a bare number while loading), custom lookup, debounced search (intermediate keystrokes do not hit the API), and keyboard selection.
- `ai.test.ts`: citation parsing and linking (verified vs unverified, edge cases, routes), turn grouping, action previews, budget fraction, organisation budget and send blocking, grounding of withheld answers, AI policy validation, field-error mapping.
- `sse.test.ts`: the event-stream parser (chunks split mid-line at every size, several events per chunk, CRLF/CR and CRLF split across chunks, multi-line data, comments, events without data, BOM, UTF-8 split inside a character, early stop).
- `aiStream.test.ts`: progress reducer; `streamTurn` against a fake fetch (endpoint, auth and Accept headers, answer, `error` event → ApiError, problem+json before the stream, 401 refresh + retry, interrupted stream, abort).
- `AiParts.test.tsx`: withheld answer (original only for admins), live progress labels and steps, organisation usage meter.
- `AiChatPage.test.tsx`: new conversation + streamed progress across the route change + answer, organisation budget error event, Stop, withheld history and send disabled by the organisation budget.
- `menu.test.ts`: empty sidebar groups are hidden, spec group order, keys/labels/permissions of every entry, deep links, `activeMenuKey`.
- `ReportsMenu.test.tsx` (pages/menu): dashboard drill mapping, executive drill and export, `?report=` deep link, discovery `?status=`, the menu list pages, delivery cost / on-time tiles.
- `dashboard.test.ts`: metric kinds, compact VND, labels, month formatting, chart specs and the generic fallback.
- `errors.test.ts`: code → message, bilingual titles, 403 handling, existing-record links, field-error mapping.
- `refunds.test.ts`: refundable amount (confirmed and pending refunds, fallback without `refundedAmount`), refund action visibility, separation of duties, money input parsing/formatting, form validation and body, refunds-page URL filters.
- `notifications.test.ts`: notification link fallback to the entity, type labels in both languages.
- `pages/payments/Refunds.test.tsx` (mocked `api`): refund dialog maximum and client block, request body, 422 and 400 errors inline; refunds page default filter, own refund not approvable, approve/reject calls, URL filters, error state; payment detail amounts and action; contract banner; holidays recalculation toasts.
- `leads.test.ts`, `opportunities.test.ts`, `payments.test.ts`, `users.test.ts`, `holidays.test.ts`, `changeRequests.test.ts`: the business rules the screens enforce before calling the API (convertible leads, stage changes and reopen, own-payment confirmation, user type/roles/department warning, holiday validation, duplicate conflicts and the recalculation toast, change request transitions/reason/billing locks).
- `campaigns.test.ts`: A/B variant validation and even splits, link validation, tracking warning parsing (including the auto-tracking warnings), link clicks by key.

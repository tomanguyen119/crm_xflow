# Analytics reports (marketing, projects, tickets, renewals) and project costs

Spec: Part XIII Dashboard & Reporting — "Tất cả báo cáo hỗ trợ lọc, drill-down và xuất Excel/PDF".
Complements the table reports and dashboards described in [reporting.md](reporting.md).

Code: `Core/Reporting/AnalyticsReports.cs` (models), `Infrastructure/Reporting/AnalyticsReportService*.cs` (one partial per report),
`Infrastructure/Reporting/PdfReportWriter.cs` (QuestPDF), `XlsxReportWriter.Write(ReportBook)` (ClosedXML),
`Infrastructure/Projects/ProjectCostService.cs`, controllers `AnalyticsReportsController`, `ProjectCostsController`.
UI: `/reports` page tabs (`ReportsPage` → `analytics/AnalyticsReportTab`, `analytics/ReportDrillDialog`), project detail tab
"Chi phí" (`ProjectCostsPanel`), marketing dashboard tiles (`MarketingEfficiencyTiles`). i18n namespace `reportsX`.
Migration: `0960_Report_Analytics_Project_Costs.sql`.

Everything is computed live from operational tables; nothing is pre-aggregated or invented.

## Endpoints

| Endpoint | Permission |
|---|---|
| `GET /api/v1/reports/analytics/marketing` · `/marketing/drill` | `dashboard.view` |
| `GET /api/v1/reports/analytics/projects` · `/projects/drill` | `projects.view` |
| `GET /api/v1/reports/analytics/tickets` · `/tickets/drill` | `tickets.view` |
| `GET /api/v1/reports/analytics/renewals` · `/renewals/drill` | `contracts.view` |
| `GET /api/v1/projects/{id}/costs` | `projects.costs.view` |
| `POST /api/v1/projects/{id}/costs` · `PUT .../{costId}` · `DELETE .../{costId}` | `projects.costs.manage` |

Common query: `from`, `to` (dates, `to` inclusive), `ownerUserId`, `productLine`, `customerId`, `format=json|xlsx|pdf`
(anything else → 400). Customer (portal) accounts get 403. Default period: current month to today; renewals default to the current
Vietnam month + the next 11 months.

Report JSON (`ReportBook`): `{ name, title, from, to, kpis: [{key,title,value,type,drill}], sections: [{key,title,columns,rows,totals}], notes }`.
Row dictionaries may carry `_drill` (`column → {kind, params}`) and `_link` (SPA path of the record). Types: `number`, `money`,
`percent`, `days`, `hours`, `date`, `text`, `bool`.

Drill: `GET .../{report}/drill?kind=...&<params>&<same filters>` returns a table (`{name,title,from,to,columns,rows,totals}`),
max 5,000 rows (`totals.count` is always the full count, so the UI can show that the list was cut). The drill re-runs the report query with the same scope and filters and filters the
rows in memory, so the record count always equals the clicked number. Unknown kinds / parameter values → 400.

| Report | Drill kinds and parameters |
|---|---|
| marketing | `leads` (`stage` converted/won, `source`, `utm`), `campaign-leads` (`campaign`, `stage`), `messages` (`channel`, `metric` sent/delivered/opened/clicked/bounced/failed/blocked; ALL scope + `messaging.manage`) |
| projects | `projects` (`status`, `productLine`, `bucket` active/late/completed/ontime/baseline/slipped/overbudget), `overdue-tasks` (`projectId`), `acceptance` (`projectId`, `status`) |
| tickets | `tickets` (`set` created/resolved/met/breached/responded/rated/open/slaoverdue, `type`, `priority`, `productLine`, `customerId`, `aging`) |
| renewals | `contracts` (`month` yyyy-MM, `kind` WARRANTY/MAINTENANCE, `outcome` RENEWED/LOST/PENDING, `within` 90) |

`_NONE` as a parameter value selects records without that attribute (e.g. leads without source).

## Definitions

**Marketing** — leads: created in the period (duplicates excluded), scoped on the lead owner; converted = has an opportunity,
won = one of its opportunities is WON. Campaigns: started (else scheduled, else created) in the period. Campaign cost =
`ActualCost` entered on the campaign + `Cost` of its message delivery logs. CPL = campaign cost / leads whose `utm_campaign`
is the campaign code; cost per won = campaign cost / those leads that are won (same definitions as the campaign statistics page).
Sections: funnel, by source, by UTM campaign, by campaign, messages (email/Zalo/SMS sent, delivered, open, click, bounce, fail,
blocked; rates over delivered). Message statistics have no owner, so they are returned to ALL-scope users only and ignore
owner/product line/customer filters. The marketing dashboard (`dashboard/marketing`) now returns `efficiency`
(`campaignCost, campaignLeads, campaignWonLeads, costPerLead, costPerWon, emailOpenRate, emailClickRate`) shown as tiles.

**Projects** — projects running in the period (started before it ends, not finished before it starts), visible per
`ProjectService` access (ALL, PM or member); owner filter = project manager. Late/active/on-time as in the delivery dashboard.
Schedule variance = forecast end (actual end, else latest task due date, else planned end) − baseline end (days, positive = late),
only for baselined projects. Overdue tasks = open tasks past due. Acceptance pass rate = approved / decided UAT, acceptance and
hand-over approvals answered in the period. Budget vs actual (only with `projects.costs.view`): project budget vs the sum of its
cost entries (project totals, not period-allocated); sections by status, by product line, projects, cost by category.

**Tickets** — tickets visible like the support dashboard (ALL or own assignments); owner = assignee. Created in the period
(by type, priority, product line, customer); SLA compliance = resolved in the period without a response/resolution breach /
resolved in the period; average first response and resolution in hours; CSAT average of tickets closed (else resolved) in the
period; backlog = unresolved now, aged in Vietnam calendar days (0–1, 2–3, 4–7, 8–14, 15–30, 31+).

**Renewals** — each warranty or maintenance end date (in the period) of a contract in SIGNED/IN_PROGRESS/COMPLETED/LIQUIDATED
is one service to renew, scoped on the contract owner. RENEWED = a signed contract of type RENEWAL has it as parent; otherwise
LOST after the end date, PENDING before. Renewal rate = renewed / (renewed + lost). Sections by month and the contract list.
Uses existing contract data only (a separate renewal pipeline may add its own entities later).

## Export
`format=xlsx`: sheet "Tong quan" (title, period, KPIs, notes) + one sheet per section. `format=pdf`: A4 landscape QuestPDF
document (DejaVu Sans, Vietnamese text) with KPI grid, notes, every section table with totals and page numbers. Drill tables
export the same way. Exports are logged.

## Project cost entries (`prj.ProjectCostEntries`)
Columns: `ProjectId, EntryDate (DATE), Category (LABOR, TRAVEL, LICENSE, OUTSOURCING, HARDWARE, OTHER), Amount (> 0), Description,
IsDeleted, Created*/Updated*, RowVersion`. Permissions: `projects.costs.view` (ADMIN, EXECUTIVE, PROJECT_MANAGER),
`projects.costs.manage` (ADMIN, PROJECT_MANAGER). Viewing also requires access to the project; managing requires ALL scope or being
the project's manager. Validation: date required and not in the future (Vietnam date), known category, amount 0 < x ≤ 10^12,
description required ≤ 500. `PUT` needs `rowVersion` (409 on conflict); `DELETE` is a soft delete. All changes are audited
(entity `PROJECT_COST`). Response (`ProjectCostSummary`): `projectId, budget, actualCost, variance, usedPercent, canManage,
byCategory, entries`.

## Dashboards: filters, drill-down and export
Code: `Infrastructure/Reporting/ReportingService.Drill.cs`, `ReportingService.Export.cs`, `Api/Controllers/Reporting/DashboardExportController.cs`;
UI `pages/dashboard/DashboardPage.tsx` (filters, export buttons), `DashboardRenderer.tsx` (clickable KPI tiles and chart bars),
`lib/dashboardDrill.ts` (tile / bar → drill), `ReportDrillDialog` (`path="dashboard/drill"`). i18n namespace `reportsMenuX`.

* Filters on all three dashboards (executive included): period, owner (`users.view`), product line.
* `GET /api/v1/dashboard/drill?kind=…&<params>&<dashboard filters>&format=json|xlsx|pdf` (`dashboard.view`) returns the records behind a
  figure as a report table (max 5,000 rows, `totals.count` = full count, money totals), recomputed with the same filters and data scope.
  Kinds: `leads` (`segment` all/qualified/hot/converted, `inPeriod`, `sourceChannel`, `sourceWebsite`, `requestType`, `lineKey`, `utmSource/Medium/Campaign`),
  `customers` (`segment` active), `opportunities` (`segment` open/won/lost/created, `stage`, `rowOwner`), `contracts` (`segment` signed/pendingSignature,
  `rowOwner`, `month` yyyy-MM, `productId`), `payments` (`rowOwner`, `month`), `quotations` (`segment` awaiting/issued, `status`), `receivables`
  (`receivables.view`), `tasks`, `renewal-terms`, `projects` (`projects.view`), `tickets` (`tickets.view`), `messages` (ALL scope). `_NONE` = attribute
  not set. Unknown kind or parameter value → 400; missing module permission → 403.
* `GET /api/v1/dashboard/{executive|sales|marketing}/export?format=xlsx|pdf` exports the dashboard as a `ReportBook` (KPI sheet/grid + one
  section per chart) with the filter notes; `json` → 400.
* Tabular reports (`reports/{name}`) also export `format=pdf`.

## Delivery dashboard KPIs
* Project dashboard `costs` (only with `projects.costs.view`): projects not COMPLETED/CANCELLED visible to the user → `projects, budgetedProjects,
  budget, actualCost, budgetedActualCost, variance, budgetUsedPercent, overBudgetProjects` (variance and % over the budgeted projects only).
* Support dashboard: `onTimeResolutionRateLast30Days` = tickets resolved in the last 30 days without a resolution SLA breach ÷ tickets
  resolved (`resolvedOnTimeLast30Days`, `resolvedLast30Days`; null rate when nothing was resolved).

## Menu list pages (read models, `MenuPagesService`)
| Endpoint | Permission | Page |
|---|---|---|
| `GET /api/v1/product-modules?productId&productLine&isActive&search&sortBy=name|code|contracts` | `products.view` | `/products/modules` |
| `GET /api/v1/contract-appendices?status&contractId&customerId&from&to&search` (contract-owner data scope) | `contracts.view` | `/contracts/appendices` |
| `GET /api/v1/integration/webhook-subscriptions?applicationId&isActive&search` (pending / failed / sent in 7 days, last delivery) | `integration.manage` | `/integration/webhooks` |
| `GET /api/v1/settings/payments` (configured flags and endpoints, never secrets; bank/proof/payment queues; reminders) | `settings.manage` | `/system/payment-settings` |
| `GET /api/v1/automation/settings` (engine limits, workers, retention, per-workflow runs / skips in 24 h) | `automation.view` | `/automation/settings` |

Customer accounts get 403. Invalid filters (unknown status, from > to) → 400. Changes stay on the owning module's endpoints (audited
there); the payment settings page reuses the reminder form (`PUT settings/reminders`).

## Tests
Backend `Reporting/AnalyticsReportsTests.cs`, `Reporting/ReportingTests*.cs`, `Reporting/MenuPagesTests.cs`; frontend
`src/pages/reports/AnalyticsReports.test.tsx`, `src/pages/menu/ReportsMenu.test.tsx`, `src/app/menu.test.ts`.

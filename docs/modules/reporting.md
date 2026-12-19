# Reporting module (dashboards & reports)

Code: `Core/Reporting`, `Infrastructure/Reporting` (`ReportingService`, `XlsxReportWriter`), `Api/Controllers/Reporting`.
All numbers are computed live from `crm.*`, `sales.*` and `mkt.*` – nothing is cached or pre-aggregated, nothing is invented.

## Endpoints

| Endpoint | Permission | Filters |
|---|---|---|
| `GET /api/v1/dashboard/executive` | `dashboard.view` | `from`, `to`, `ownerUserId`, `productLine` |
| `GET /api/v1/dashboard/sales` | `dashboard.view` | `from`, `to`, `ownerUserId`, `productLine` |
| `GET /api/v1/dashboard/marketing` | `dashboard.view` | `from`, `to`, `ownerUserId`, `productLine` |
| `GET /api/v1/reports/{name}?format=json|xlsx|pdf` | `dashboard.view` | `from`, `to`, `ownerUserId`, `productLine` |
| `GET /api/v1/reports/receivables?format=json|xlsx|pdf` | `receivables.view` | same |
| `GET /api/v1/dashboard/drill?kind=…&format=json|xlsx|pdf` | `dashboard.view` (+ the kind's module permission) | same as the dashboard |
| `GET /api/v1/dashboard/{executive|sales|marketing}/export?format=xlsx|pdf` | `dashboard.view` | same as the dashboard |

Report names: `sales-by-owner`, `sales-by-product`, `revenue-by-month`, `leads-by-source`, `receivables`, `pipeline`.
JSON shape: `{ name, title, from, to, columns: [{key,title,type}], rows: [{...}], totals: {...} }`. `xlsx` returns
`application/vnd.openxmlformats-officedocument.spreadsheetml.sheet` (title, period, header row with auto-filter, totals row); `pdf` an A4
landscape QuestPDF table (`PdfReportWriter`). Drill-down and dashboard export: see [reports.md](reports.md#dashboards-filters-drill-down-and-export).

## Period & filters
* `from`/`to` are dates (UTC). `to` is inclusive when given without a time. Default period: first day of the current month → today.
  Responses return the resolved `period` as `[from, to)` (exclusive end).
* `ownerUserId` narrows to one owner **inside** the caller's data scope (it can never widen it).
* `productLine` (XFLOW, HRONLINE, CONBASE, LANDCORE, CUSTOM, SERVICE): leads by `Leads.ProductLine`, opportunities by their product's line,
  contracts/quotations/receivables when they contain at least one item of that line; `sales-by-product` filters the item rows themselves.

## Data scope
Every query applies `DataScopeFilter` on the owner column of the entity (`Leads/Customers/Opportunities/Contracts/Quotations.OwnerUserId`,
payments and receivables through the contract owner, tasks through `AssigneeUserId`). SALES_STAFF (OWN) see their own numbers,
DEPARTMENT-scoped roles see their department, customer accounts are refused. Message delivery statistics (no owner) are returned only
to ALL-scope users (`messageDelivery: null` otherwise). The executive dashboard includes `receivables` only for users with `receivables.view`.

## Definitions
| KPI | Definition |
|---|---|
| Total / new leads | non-deleted leads / leads with `CreatedAt` in the period |
| Qualified leads | `Status = QUALIFIED` (dashboard); in source effectiveness: QUALIFIED or converted |
| Hot leads | `Grade = HOT` and not CONVERTED / DUPLICATE / UNQUALIFIED |
| Converted lead | `ConvertedOpportunityId` set or `Status = CONVERTED` |
| Open opportunities | stage not WON/LOST; pipeline value = Σ EstimatedValue; weighted = Σ EstimatedValue × Probability / 100 |
| Win / loss rate | opportunities closed (`ClosedAt`) in the period: won ÷ (won + lost) |
| Signed revenue | contracts `SIGNED / IN_PROGRESS / COMPLETED` with `SignedAt` in the period (Σ TotalAmount) |
| Collected revenue | payments `CONFIRMED` with `PaidAt` in the period |
| Receivables | `sales.vReceivables` installments PENDING/PARTIAL: outstanding = Σ remaining, overdue = past due date |
| Quotations awaiting response | `Status = SENT` |
| Contracts awaiting signature | `Status = PENDING_SIGNATURE` |
| Tasks | open = OPEN/IN_PROGRESS; overdue = open with `DueAt` < now |
| Contracts up for renewal | signed contracts (SIGNED / IN_PROGRESS / COMPLETED) with at least one ACTIVE `sales.ServiceTerms` row (license maintenance, hosting, support, warranty, …) ending within the next 90 Vietnam days; `renewalTermsExpiringIn90Days` counts the terms themselves |
| Month buckets | calendar months of the UTC timestamp |

The executive `delivery` group (projects in progress, late projects, open tickets) is returned with `projects.view` / `tickets.view`; owner = project
manager / ticket assignee, product line = the project's / ticket's line.

## Performance
Each dashboard is a single round-trip (multi-statement batch read with `QueryMultiple`). Migration `0700_Reporting_Discovery.sql` adds the
covering indexes used by these queries (`IX_Rpt_*`: leads by CreatedAt, contracts by SignedAt, contract items by contract, payments by
status/PaidAt, quotations by IssueDate, opportunities by LeadId/ClosedAt, delivery logs by CreatedAt).

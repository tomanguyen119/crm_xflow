# Engineering conventions (read before contributing)

## Layout
- `backend/src/XFlow.Crm.Core` – pure domain logic, constants (`Domain/Codes.cs`), cross-module contracts (`Contracts/ModuleContracts.cs`). No DB access.
- `backend/src/XFlow.Crm.Infrastructure` – Dapper data services, providers, background workers.
  - `Database/Migrations/NNNN_Name.sql` – embedded SQL migrations, applied in name order by DbUp at startup (journal `dbo.SchemaVersions`). **Never edit an applied migration; add a new one.**
  - `Modules/<Module>Module.cs` – the single DI registration entry point of each module.
  - `<Module>/...` – the module's services.
- `backend/src/XFlow.Crm.Api` – controllers under `Controllers/<Module>/`, module pipeline hooks under `Modules/`.
- `backend/tests/XFlow.Crm.Tests` – xUnit; `Infrastructure/CrmApiFactory` boots the real API on a fresh SQL Server database.
- `frontend/` – React + TypeScript + Vite + Tailwind.

## Schemas
`sec` identity/RBAC · `core` audit, notifications, files, settings · `crm` products, customers, contacts, leads, opportunities, activities, tasks ·
`sales` quotations, contracts, payments · `intg` integration hub · `wf` automation/outbox · `mkt` messaging/marketing.

## Rules
- Every table: `Id BIGINT IDENTITY`, `CreatedAt/CreatedBy/UpdatedAt/UpdatedBy`, `IsDeleted` soft delete where business data, `RowVersion` for optimistic concurrency on editable aggregates.
- Updates of editable aggregates take `rowVersion` (base64) from the client and fail with 409 on mismatch.
- All writes that change state run in a transaction, write an audit row (`IAuditWriter`) and publish a domain event to the outbox (`IEventPublisher`) in the **same transaction**.
- Never send messages, call webhooks or other side effects inline in a request: publish an event; workers do the side effects.
- Authorization: `[HasPermission(Permissions.X)]` on every endpoint; list queries apply `DataScopeFilter.For(user, "<alias>.OwnerUserId")`.
- Errors: throw `NotFoundException`, `ValidationException`, `ConflictException`, `ForbiddenException`, `BusinessRuleException` – mapped to problem+json.
- JSON: camelCase. Enum-like values are UPPER_SNAKE strings matching the DB CHECK constraints.
- List endpoints: `GET /api/v1/<resource>?page=&pageSize=&search=&sortBy=&sortDesc=` → `{ items, total, page, pageSize }`.
- No fake data, no hardcoded business data, no TODO stubs for required behaviour. Provider integrations that need credentials read them from `core.Settings`/configuration and report a clear "not configured" status.

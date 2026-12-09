# Backend (.NET 10, modular monolith)

Requirements and decisions live in `specs/` (see root `CLAUDE.md`). Design of the skeleton:
`specs/projects/hrm/initiatives/2026-12-platform-architecture/tdd/platform-skeleton.md`.

## Layout

- `Platform/Hrm.Platform` building blocks (entities, outbox/inbox, audit, permissions, toggles, dispatcher). `Platform/Hrm.Platform.Web` composition root: `ModuleCatalog`, auth/BFF, ProblemDetails, OpenAPI, migrations runner.
- `Modules/<M>/Hrm.Modules.<M>` (`Domain/ Application/ Infrastructure/ Endpoints/ Migrations/`) and `Hrm.Modules.<M>.Contracts` (public interfaces, DTOs, integration events).
- `Hosts/Hrm.Web` (BFF + `/api/v1`), `Hrm.Worker` (Hangfire), `Hrm.Migrator` (console). `Configuration/Hrm.Configuration` holds `appsettings.*.json` (no secrets).
- `openapi/hrm.json` is written on every `Hrm.Web` build; the frontend generates its client from it. Commit it together with the API change.

## Add a module

1. Copy `Modules/Recruiting` (the golden module) to `Modules/<New>`, rename projects/namespaces/schema, add both projects to `Hrm.slnx`.
2. Implement `IModule` (derive from `ModuleBase`): schema, `DbContextType`, `Permissions`, `Features`, `AddServices` (`AddHrmDbContext`, `AddHandlersFrom`), `MapEndpoints`.
3. Add one line to `Platform/Hrm.Platform.Web/ModuleCatalog.cs`. The list order is the migration order (`Hrm.Migrator`).
4. Add the DbContext design-time factory and create the migration:
   `dotnet ef migrations add Initial --project Modules/<New>/Hrm.Modules.<New> --startup-project Hosts/Hrm.Migrator --context <New>DbContext --output-dir Migrations`
5. Seed reference data and toggles in the migration with idempotent SQL (`on conflict do nothing`). Grant new permissions to roles in a new Access migration.
6. Add architecture/integration tests; `dotnet test` must stay green.

## Rules (enforced by `Hrm.ArchitectureTests`)

- A module references only `Hrm.Platform*`, its own Contracts and other modules' **Contracts**. Cross-module calls go through Contracts interfaces or integration events (outbox), never another module's tables.
- `Domain` has no EF Core, ASP.NET or Hangfire dependency.
- Every `/api` endpoint calls `.RequirePermission("code")`; the permission must be registered by the module. List endpoints filter by `IDataScope`; foreign records answer 404, not 403.
- Every `FeatureDefinition` has ticket, title and purpose. Toggles are checked on each job tick; endpoints use `.RequireFeature(key)`.
- No `ExecuteUpdate`/`ExecuteDelete` (they bypass the audit interceptor). Raw SQL only parameterized.
- Mark personal/secret fields `[Sensitive]` (value never goes to audit or logs). `audit.change_log` is insert-only.
- Events: raise integration events from entities (`Raise(...)`); they are written to the outbox in the same transaction. Handlers must be idempotent (inbox dedupes per message and handler).
- Time via `TimeProvider`, stored in UTC. Ids via `Guid.CreateVersion7()` (`Entity`). User-facing texts in Ukrainian.
- Licenses: only MIT/Apache/BSD/PostgreSQL or LGPL used as a library. Forbidden: MediatR, AutoMapper, MassTransit, FluentAssertions, QuestPDF, PDFsharp, NetArchTest. Keep `SixLabors.Fonts` pinned to 1.x (Apache-2.0; 2.x+ has a split license) while ClosedXML depends on it.
- Never commit secrets or personal data; only fake data in samples and tests.

## Commands (run from `src/backend`)

- Build: `dotnet build Hrm.slnx -warnaserror`
- Test (Microsoft.Testing.Platform runner, Docker needed for integration tests): `dotnet test --solution Hrm.slnx`; one project: `dotnet test --project Tests/Hrm.UnitTests`
- Regenerate the sample import file: `GENERATE_SAMPLES=1 dotnet test --project Tests/Hrm.IntegrationTests`
- Local stack: `../../build.sh up`, then `dotnet run --project Hosts/Hrm.Web --environment Local` (http://localhost:5080)
- Whole repo check, as in CI: `../../build.sh verify`

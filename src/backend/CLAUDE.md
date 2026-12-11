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
- Events: raise integration events from entities (`Raise(...)`); they are written to the outbox in the same transaction. The event type lives in the source module's Contracts, gets a stable name (`[IntegrationEvent("module.name")]`, default `Type.Name`) and the module registers it with `services.AddIntegrationEvents(contractsAssembly)`; the outbox stores the name, never a CLR type name. Events carry ids and non-personal fields only; a subscriber that needs a name or email asks the source module through a Contracts interface (e.g. `ICandidateContactDirectory`).
- Handlers (`IIntegrationEventHandler<T>`) must be idempotent. The dispatcher claims a batch with a 5-minute lease (`status='processing'`, `next_attempt_at` = lease end), delivers each message and marks it in its own short transaction. For a handler that writes to its module DbContext the inbox row (`platform.inbox_message`) is added by `HrmSaveChangesInterceptor` to the handler's first `SaveChanges`, i.e. in the same transaction as its effects: call `SaveChanges` once, at the end. The inbox row attaches only to a DbContext the handler takes in its constructor (`IdempotencyScope.Owns`): a Contracts command of another module called inside the handler saves its own DbContext without taking the inbox row. A handler without DB writes (pure external I/O) gets an inbox row only after success and must be idempotent on its own.
- Time via `TimeProvider`, stored in UTC. Ids via `Guid.CreateVersion7()` (`Entity`). User-facing texts in Ukrainian.
- Licenses: only MIT/Apache/BSD/PostgreSQL or LGPL used as a library. Forbidden: MediatR, AutoMapper, MassTransit, FluentAssertions, QuestPDF, PDFsharp, NetArchTest. Keep `SixLabors.Fonts` pinned to 1.x (Apache-2.0; 2.x+ has a split license) while ClosedXML depends on it.
- Never commit secrets or personal data; only fake data in samples and tests.

## Security and hosting

- Permissions: `audit.read.all` (journal of all modules), `org.salary.read` (salaries in the staffing table; otherwise `null`). Role assignment: no self-assignment, only roles whose permissions are a subset of the caller's (except permissions marked `Permission.GrantedWithRole`, only `recruiting.psych-conclusion.read`), only a scope not wider than the caller's own `access.assignment.write` scope.
- BFF: Data Protection keys in `platform.data_protection_keys` (application name `Talent OS`); forwarded headers from config section `ForwardedHeaders` (`KnownProxies`, `KnownNetworks` as CIDR; defaults are cleared only when configured); cookie session is absolute 8 h, user re-checked every 15 min; HSTS outside Local/Development; XSRF/antiforgery cookies are `Secure` unless `Auth:CookieSecure=false` (Local).
- Key Vault (ADR-0006): when `KeyVault:Uri` is set (never in Local), secrets `hrm--Section--Key` and `common--Section--Key` become `Section:Key`. `Hrm.Public` loads only `hrm-public--Section--Key` (its own `ConnectionStrings:HrmPublic`, encryption keys and `Public:Files:S3` keys); see `deploy/README.md`.
- Npgsql `Include Error Detail` is on only in Local; logs carry only SqlState and constraint name of database errors.
- Audit grants: the migration of `audit.change_log` grants `select, insert` and revokes `update, delete, truncate` for the single application role `hrm_app` (slice 0) if it exists in the environment. Production connects as `hrm_app`, not as the schema owner. To use another role name, change `hrm_app` in the Audit migration SQL before the first deploy.
- Extensions: `pg_trgm` (duplicate search) is created by the Recruiting migration `WITH SCHEMA public`; its `Down` never drops it (the extension is shared). The migrator role needs `CREATE` on the database (and rights to create extensions: PostgreSQL 13+ allows trusted extensions such as `pg_trgm` to database owners; on Azure Flexible Server allow-list `PG_TRGM` first). The application role (`hrm_app`) does not need it.
- Files: `Files:Storage` is `S3` by default; `Disk` is accepted only in `Local`/`Testing` and needs an explicit `Files:Disk:Root` (checked at startup, directories are created with mode 0700 on Unix). An infected upload is rejected with 422 `file_infected` and not stored. `docx`/`odt` must be real zip containers (`[Content_Types].xml` / `mimetype`).
- File upload rules: a module registers `FileUploadRules(owner module, allowed extensions, RequireScan)`; the effective whitelist is the intersection with Settings `files.allowed-extensions`, and with `RequireScan` an upload without antivirus answers 503 `file_scan_unavailable` outside Local/Test. A host can restrict modules with `Files:AllowedOwnerModules`. `FileStore.Delete` removes the storage object before the row.
- Field encryption (`IFieldProtector`): pass a context (associated data) that binds the ciphertext to its record and field; blind indexes take a purpose (`BlindIndexPurposes`), each with its own HKDF key.
- `hrm_public` (Hrm.Public DB role): grants are not in migrations but in an idempotent `DatabaseGrants` script that `MigrationRunner` executes after migrations on every start (`PublicRoleGrants`). `files.file` has RLS: a permissive `file_all` policy and a restrictive policy limiting `hrm_public` to `owner_module = 'CandidatePortal'`. A new table the public host needs must be added to that script.
- DB roles (ADR-0014): `Hrm.Migrator` uses `ConnectionStrings:HrmMigrator` (schema owner, `UseMigratorConnection`); Web/Worker use `hrm_app` (`ConnectionStrings:Hrm`). `AppRoleGrants` (Platform.Web) grants on an allow-list: schemas of `ModuleCatalog` modules plus `MigrationRunner.ExtraSchemas` (`hangfire`), owned by the migrator role, so a new module needs no grant edits once it is in the catalog; an isolated schema (`IsolatedSchemaRole`, e.g. `psych` with `hrm_psych`) is revoked from `hrm_app`, and `PsychRoleGrants` revokes every other ACL holder in `psych`. Values that only a reviewed PR may change (`AiTasks:CandidatePersonalData` approval, `Psychology:BootstrapLeads`) are read via `ReviewedConfiguration` (JSON files only). The Migrator verifies the role matrix after grants and fails the deploy; Psychology re-checks at runtime (503). Psychology events are `ILocalIntegrationEvent` (own `psych.outbox_message`, never `platform.outbox_message`).
- Access log: `audit.access_log` (insert-only, like `change_log`) is written through `IAccessLog` (Audit.Contracts) on file download; use it for any new view/export of personal data.
- `LocalSeeder` runs only when the environment is `Local` and `LocalSeed:Enabled=true`.

## Commands (run from `src/backend`)

- Build: `dotnet build Hrm.slnx -warnaserror`
- Test (Microsoft.Testing.Platform runner, Docker needed for integration tests): `dotnet test --solution Hrm.slnx`; one project: `dotnet test --project Tests/Hrm.UnitTests`
- Regenerate the sample import file: `GENERATE_SAMPLES=1 dotnet test --project Tests/Hrm.IntegrationTests`
- Local stack: `../../build.sh up`, then `ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local dotnet run --project Hosts/Hrm.Web` (http://localhost:5080)
- Whole repo check, as in CI: `../../build.sh verify`

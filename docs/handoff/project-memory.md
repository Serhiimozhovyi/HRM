# Пам'ять проєкту HRM (копія на 2026-12-12)

Повна копія робочих нотаток попереднього агента з пам'яті проєкту claude.ai (новому обліковому запису недоступна).
Нотатки англійською, як були записані. Це робочий контекст, а не першоджерело: стан коду й документів перевіряй у репо.
Посилання `claude.ai/artifact/...` належать старому обліковому запису й можуть не відкритися. Імена сторонніх людей прибрано.

---

## MEMORY.md (індекс і головні рішення)

- Goal: HRM system per Serhii's spec; must be portable to Serhii's AgriChain Agente platform.
- Team: the only developers are Serhii and Claude (no other devs) — plan accordingly. Later, tasks will be handed to agents (Serhii's agents platform) one by one.
- Decision: fully new standalone HR app ("Talent OS" working name); connects to AI BPMS only to run certain business processes. App talks to its own HRM API; at start the API may run on BPMS tables, later its own DB.
- Stack: .NET + Angular (Serhii's choice, not React).
- Integrations: 1C holds all employees (study how 1C integrates with other apps); Teams may not be connectable.
- Design from scratch per world-class practice; do NOT reuse AI BPMS / «Нива» styling. Desktop only — no mobile apps ever; Telegram bots are the max for mobile.
- All AI actions run via hooks, not API, under Serhii's own account as process owner.
- Existing BPMS HRM template covers ~half the spec; funnel stages hardcoded; its AI uses a local model.
- Docs (old account artifacts): analysis https://claude.ai/artifact/NuqjCDfW8HC8MAYu8obhRT ; BPMS-vs-spec https://claude.ai/artifact/QpkiPZhDWh9hGVrqWczSi1 ; prototype https://claude.ai/artifact/C57bRzq8ZFn4WcKYwbxzLh ; dept-docs mapping https://claude.ai/artifact/5wGPtDaeJxDAudp7Wt54EG ; dev plan https://claude.ai/artifact/1hwH9SdTeREyaQqLi7HsDf ; detailed task plan https://claude.ai/artifact/28JqVGkVgY7x3WizrbG6uG ; architecture diagram (state after PR #32) https://claude.ai/artifact/BKbGNAzeNEBbhcKjowMeie ; open-source HRM comparison https://claude.ai/artifact/D8yZKR6XR2eyghp6s4vFiV
- 8 department TZ docs (recruiting, HR admin, manager cabinet, org dev & rewards, people development, psychologist, veterans) — Serhii: implement everything exactly as described in them.
- Notifications multichannel (Serhii 2026-12-09, ADR-0009): channel adapters; start with email, Telegram, in-app; WhatsApp/Viber/SMS added as adapters only when access is approved (incl. WhatsApp for mobilized employees). DocNet, LMS, 1C stay in plan; access to be requested. Telegram bots also need approval.
- Access timing: LMS access comes fast; 1C and DocNet may be slow — be ready to develop without them (mocks/stubs).
- Serhii writes in Ukrainian.
- Serhii (2026-12-09): build so the product can possibly be sold later (commercial; avoid GPL/AGPL code). No fork of open-source HRM; borrow data model/processes only.
- DECIDED (2026-12-09): own .NET framework from scratch on standard Microsoft libs (NOT ABP), following Harvest/KIT patterns; Hangfire, own roles/audit.
- DECIDED (Serhii, 2026-12-09): DB = PostgreSQL; multi-tenancy like KIT = separate deployment + config per client (no row-level tenant filters); AI stays via hooks (not ai.astarta.ua proxy); auth via Keycloak realm astarta; docs go to agrichain.specs `projects/hrm` (BRD per dept ТЗ, ADRs, TDD).
- HRM repo: github.com/Serhiimozhovyi/hrm (private). `specs/` mirrors agrichain.specs; later `specs/projects/hrm` moves to agrichain.specs. Code in `src/`. No Claude attribution in commits.
- Before development: read AgriChain specs repo https://bitbucket.org/agrichainkyiv/agrichain.specs/src/master/ and follow the architecture of Serhii's other .NET apps (summary below, «AgriChain .NET conventions»; Bitbucket was readable via the Atlassian connector).
- Serhii (2026-12-09 14:30): Claude reviews AND merges PRs himself (Serhii can't do technical review of TDD/code); strict self-review, then merge and continue slice by slice per RFC §11.
- Serhii (2026-12-09): work autonomously; run architecture through LLM council; route subagents by complexity (Haiku/Sonnet/Opus, lower effort where enough).
- Serhii (2026-12-09 22:16): product name = "HRM AgriChain" (replaces "Talent OS"); logo same style as his other AgriChain products.
- Auto mode once blocked Claude's direct PR merge (PR 8); then ask Serhii on a decision card to merge.
- Serhii (2026-12-09 22:48): "просто розробляй на моках і питання всі окремо виписуй" — don't block on open questions/access; develop on mocks and keep all questions in one separate list.
- Serhii (2026-12-10 07:33 / 09:33): don't ask him what to continue with next — just take the next items/slices into work.
- Serhii (2026-12-10 ~19:45): design loop with ChatGPT Codex via repo files, several rounds (see «Brand, Figma, design loop»).
- Serhii (2026-12-10 20:19): the dev thread did backend only; frontend/UI was done in a separate design thread. (In one agent this split no longer matters, but keep the boundary in mind: `src/backend`, specs ADR/TDD vs `src/frontend`, `design/`, `prompts/`.)
- Serhii (2026-12-12): path = finish main blocks → hand to HR staff for testing against their test-requirements doc → HR feedback → more Claude/GPT review rounds (he runs the GPT review loop in another chat with an automated process).
- Serhii (2026-12-12): flow build PR 1–8 (role flows from design rounds 3–6) was run in the design thread.

## hrm-architecture

- Serhii (2026-12-09): "склади архітектуру і каркас, прожени радою і роби все сам" — Claude decides architecture questions himself; follow specs/ rules strictly (branch `<type>/hrm-<slug>`, PR merge = approval, no Claude attribution in commits). Claude self-reviews (independent Opus review per slice) and merges.
- One running list `specs/projects/hrm/open-questions.md`; open questions up to Q-210 on 2026-12-12; next free Q-211.
- Architecture RFC: specs/projects/hrm/initiatives/2026-12-platform-architecture/rfc.md. ADR-0010 modular monolith + hosts (Web/Worker/Migrator/Public), ADR-0011 ports + manual fallback, ADR-0012 allowed licenses (no MediatR/AutoMapper/FluentAssertions8/PDFsharp/QuestPDF/NetArchTest/Angular Material), ADR-0013 BFF cookie + per-task agent tokens, SDR-0001 sensitive data.
- Slice order RFC §11: 0 skeleton (#4), 1 candidates (#5), 2 questionnaire + Hrm.Public (#6), 3 AI tasks/MCP (#7). Slice 4 onboarding (#9), psychology slice 1 (#10, ADR-0014: psych in Web/Worker via role hrm_psych + own keys; Web/Worker run as hrm_app, Migrator via HrmMigrator; AppRoleGrants allow-list). Manager cabinet slice 1 (#11, module ManagerCabinet no tables, IPendingActionSource inbox port), slice 2 (#12). Offboarding (#14, exit case inside Onboarding module, ADR-0015 Access contract IUserAccountLifecycle, hourly job separates at lastDay+1 deactivate-at Kyiv, Platform SmallCellSuppression). Manager requests to HR (#16, ADR-0016: module HrAdmin `hradmin` owns requests, Processes `proc` = IProcessEngine bridge with manual approval + BPMS stub Local/Testing only; restricted types hidden from subject). HR admin slice 1 (#17, ADR-0017: military records in `hradmin`, roles military_clerk/military_lead, hr_admin has no military access; deadlines 30/14/7, nightly 1C data check, all on mocks). CI sped up (#18): 3 parallel jobs, PR + main only; test hook retires test users' roles; full `./build.sh backend` ~6–25 min locally.
- People-development UI draft parked in branch feat/hrm-people-development-ui. #21 development slice 1 (ADR-0018 LMS port, module Development), #25+#26 recruiting UI API (ADR-0019 platform Idempotency-Key; POST candidates/search, saved views, bulk actions + talent reserve, application stage_version, psych names-on-demand, access-log fail-closed 503). Backend API for new recruiting UI per design/ui-v3/NOTES.md (server-side list/filters/counters/bulk by filter, duplicate check 409 + Idempotency-Key, stage move with version/letter/SLA, access-log-before-data for psych/military).
- #27 UI API gaps (SettingCatalog, settings batch, settings.setting.write for HR policy, retention keys not editable). Veterans: ADR-0020 military service feed; #28 (module Veterans, cases/requests/notes), #29 (IMilitaryServiceFeed, suggestions, job with overlap re-read), #30 (AI monitoring task veterans.monitoring with WebDomains, posts with human approval, Telegram manual/stub only, email/in-app via Notifications). HR admin slice 2 (HR metrics): ADR-0021 module Compensation (`comp`, salary ranges/snapshot/stats), ADR-0022 module Reports (monthly snapshots, metrics API with SQL small-cell suppression, metric_alert); #31, #32. Development slice 2 (TDD rules-reserve-idp.md, ADR-0023 placement-diff triggers): #33 programs+rules, #34 talent reserve (nominee never learns; own-position/own-nomination → identical 404; reserve kept out of audit.change_log), #37 ІПР. Assessments deferred (Q-181). Payroll budget/fact + AI analysis deferred until 1С data.
- Repo rule: every endpoint needs RequirePermission — "auth only" endpoints use access.me.read. Integration tests with parallel requests from one ApiClient: call EnsureAntiforgery first.
- Psych slice 2 (TDD psychological-support/tdd/candidate-assessments.md, ADR-0024 port IPsychAssessmentStatusSource = only psych PD leaving `psych`): #41 (candidate assessment cards, psych stats on platform SmallCellSuppression); #43 conclusion in hiring card, offer/hired gate, isolated perm recruiting.psych-conclusion.read with Permission.GrantedWithRole (hr_admin can assign recruiter → controls conclusion access, Q-195).
- HR events slice (TDD hr-admin-automation/tdd/hr-events-orders.md, ADR-0025 journal hradmin.hr_event + internal ports IOneCWriter/IDocNetGateway manual/stub): #45 journal, #49 events from manager requests, #50 packages/adapters/Org reconcile, #57 Onboarding feed + two-way «наказ оформлено» — HR events slice done.
- Lesson: tests touching toggles must save/restore exact state (a `like 'hr-%'` restore broke CI).
- Decisions: questionnaire section IV visible only to Security, not in 1C export (Claude, reversible). AI lawyer gate `AiTasks:CandidatePersonalData` JSON-config only, open only Local/Testing. Onboarding HR powers = `onboarding.case.manage` (hr_admin).
- Org model provisional until real 1C export: person/employment split, key (source, ext_ref), future employee by РНОКПП hash; hash conflict → HR.
- Local run: env `ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local`; ASPNETCORE_WEBROOT absolute; Files__Storage=Disk in sandbox; Keycloak users re-import via deploy/local/keycloak/sync-users.py.
- Demo (2026-12-10, PR #13): `deploy/demo/docker-compose.yml` runs whole app in Docker (one image, Enforce=true AI gate since DB not localhost). Sandbox docker build needs --network host + proxy CA + proxy env; dockerd must be started manually (`sudo dockerd &`). Seed issue: `recruiter` sees no vacancies (scope D-SALES vs vacancies in Полтава depts).
- Sandbox notes (cloud container): dotnet via packages.microsoft.com apt (dotnet-sdk-10.0); quay.io blocked — use docker hub keycloak/keycloak image; MinIO image unavailable.

## hrm-test-stand

- Serhii (2026-12-11): wants the REAL app deployed (roles, logins/passwords handed to him), not the UI prototype; free hosting only. Google Cloud free e2-micro too small → stand runs on Serhii's MacBook in Docker, exposed via free Cloudflare quick tunnels (trycloudflare.com; URL changes on tunnel restart, he accepts; he has a domain but won't use it). He already runs a fuel dashboard the same way.
- Code: `deploy/stand/` (start.sh, docker-compose with profile `tunnel`, stand.py generates secrets once in `.secrets/` + realm with current URLs + users.md), Migrator `StandSeed` (only Local, config StandSeed:Vacancies). PR #35. Clone on Mac: ~/hrm-stand, run via Remote Control in folder Documents/Agents.
- Data: 16 real Astarta vacancies from astartaholding.com/vakansiyi (all posted 01.09.2026, grouped on site by oblast only; org seeded as oblast → location; requisition fields carry direction/business/level). All candidates real, not reviewed (stage «Резюме отримано»): 160 = 5 work.ua + 5 robota.ua per vacancy, public resumes, no contacts (Serhii chose "only visible without login" → none found), each with «Висновок AI» comment + score. Candidates JSON is PII → never committed (gitignored). Other sections = fictional Local seed. Fictional Poltava vacancies are skipped on the stand.
- Real Astarta postings on work.ua/robota.ua not found → publication link = company site page.
- AI gate opened on stand only (Serhii's decision; deploy/stand/ai-approval.json). Live AI = node agent deploy/stand/agent/hrm-agent.mjs running `claude -p` under Serhii's account (started by start.sh); needs Claude login on the Mac (`claude` → /login); it expired once on 2026-12-11 → tasks waited in queue.
- Open idea for UI: vacancy list grouping by region/location/direction/business/level.

## Brand, Figma, design loop (hrm-brand-figma)

- Name: "HRM AgriChain". Wordmark "AgriChain" regular + "HRM" bold.
- Logo pattern from Harvest (`harvesttracker` repo, `src/Harvest/Harvest.Web/ClientApp/src/assets/logo.svg`, product "AgriChain Machinery"): rounded square tile with tiny "AC" top-right and 2-letter product symbol bottom-left. HRM: tile #4F46E5, symbol "Hr". In code: `ui-app-shell` inputs brandOrg/brand/brandMark; mockups `tools/mockups/base.py` BRAND. Technical folder names `talent-os` kept.
- Figma: https://www.figma.com/design/3MAgjBv5fy0npwD3cgdOCF (team Agrichain, pro plan). Pages: 00 Бренд (logo components light/dark, app icon) + 01–08 one per department, 33 screens imported from the HTML mockups via html_to_figma (`.browser` selector, force `.wrap{width:1480px}`). Figma API can't rename files or create projects — Serhii does that in the UI. Cloud env allowlist needs mcp.figma.com.
- UI/UX refinement (2026-12-10): concept liked, components needed polish. Work per skill `ui-ux-design`: Claude designs versions in `design/ui-vN/` (single index.html, tokens.scss, NOTES.md, check.js Playwright 1280–1920, shots/). v1: tokens v2, list row → 640px side panel with URL ?peek, J/K, Esc; hire card = page; rows 48/36; nav 240/56. v2: 27 screens, role-based nav, generic list+peek, kanban, onboarding case, absences calendar, psych booking.
- Loop: OpenAI Codex (GitHub, can open PRs; ChatGPT GitHub connector is read-only) reads `prompts/design-round.md` + root `AGENTS.md`, writes `prompts/ui-ux/NN-*.md` via PR; constant Codex task text "Виконай поточне коло дизайну з prompts/design-round.md за правилами AGENTS.md". Serhii: when giving the Codex task, always include repo (github.com/Serhiimozhovyi/hrm, branch main), key files and target branch. Each round Claude: add «Рішення Claude» to answer, merge, build next version, write next prompt, update design-round.md + its log.
- Rounds: 1 Codex PR 20 → v3 PR 22 (31 routes, 6 roles, min width 960); 2 Codex PR 23 → v4 PR 24 (cursor list, server-sim toggles); then rounds 3–6 on role flows (`design/flows/ROLE-FLOWS.md` + `REFERENCES.md`, Codex may edit only «Пропозиції GPT», backlog rows `пропозиція GPT`, questions, log); round 7 new modules (PR 54 → prototypes `design/flows/proto/`, PR 61); round 8 = GPT review of prototypes (PR 64 open on 2026-12-12).
- Serhii 2026-12-11: GPT review must be about UX + user flow PER ROLE.
- Angular port started 2026-12-11 (Serhii's stand feedback: card opens full page, no recruiter dashboard, AI score unusable): PR 36 — `ui-drawer`, `ApplicationPeek`, board ?peek= + AI score/filter/sort from GET vacancies/{id}/ai/shortlist, `RecruiterHome` on dashboard via candidates/search facets. AI score source: shortlist ranking (score/fit/strengths/gaps/explanation), `aiScore` on BoardCardDto after acceptance.
- Mock-backend Playwright preview trick: route /api,/bff in page (notifications needs {items:[]}, ai/availability {types:[]}).
- API contract: `src/backend/openapi/hrm.json` → client `src/frontend/projects/api` (`npm run generate:api`); front rules in `src/frontend/CLAUDE.md`.

## hrm-project (передісторія)

- AI_BPMS repo: github.com/Serhiimozhovyi/AI_BPMS, on Serhii's Mac at ~/Documents/OpenBP_builder (.NET 10 + Angular, internal name OpenBP). HRM template exists: examples/projects/hrm (gen_bundle.py → bundle.json, 84 workflows). URL seen in docs: https://bpms.agrichain.com.ua (env not verified).
- AgriChain Агенти (target platform for later port): github.com/Serhiimozhovyi/agrichain-agents-platform, Mac ~/Documents/Agents/agrichain-agents-platform — Node server over `claude -p` CLI with owner's account, app → section → thread.
- Rule (2026-12-03): all AI actions (search, mailings, analysis) run via hooks / scheduled jobs under Serhii's own Claude account, NOT via LLM API keys.
- 2026-12-03: first idea was v1 storage on BPMS tables; superseded by own PostgreSQL (ADR-0003). Processes stay in BPMS (ADR-0001, ADR-0016).
- Gap analysis of BPMS hrm template vs ТЗ: of 17 ТЗ sections 3 mostly covered (hiring card, analytics, offboarding), 8 partial, 5 minimal, СБ/психолог absent. Template stages hard-coded; its AI used Ollama — conflicts with hooks rule.
- Integrations: all employees live in 1С (config/version unknown). Plan: 1С via standard OData (8.3.5+) + HTTP-service for hire/fire, fallback EnterpriseData XML; Teams may not be connectable (needs M365 admin) → fallback meeting from owner's calendar or Google Meet.
- Infra survey 2026-12-03 (read-only, Remote Control on a Windows terminal server): 1C client 8.3.17 only; no OData/HTTP publications, no exchanges found; 1C cluster + MS SQL on a separate server; HR base (ЗУП/BAS) location unknown. Next: survey of the 1C server (needs admin).
- Open-source HRM comparison: no .NET HRM worth forking; Frappe HR/Odoo CE/Horilla cover ~45% of ТЗ (classic HR only); none cover 1С/DocNet, військовий облік, ФОП, психолог, ветерани. Borrow only data model/processes.
- Per-BRD prototypes: `specs/projects/hrm/initiatives/*/assets/mockup/index.html`, generated by `tools/mockups/*.py` (edit scripts, not HTML).

## hrm-scope-department-tz

- DECIDED (2026-12-03): "реалізовувати все так, як описано в цих ТЗ" — all 8 department docs are mandatory scope.
- Recruitment doc = the main ТЗ. Other docs add modules beyond hiring: кадрові події (1С/DocNet), військовий облік, контроль ФОП + 10 HR-метрик, кабінет керівника/HRBP, розвиток/резерв/LMS (openLMS), психологічна служба (incl. "Умовно рекомендовано", 3-year retention, view/export audit), ветеранський AI-агент (posts need human approval).
- Roles per ТЗ section 12 (Recruiter, Hiring Manager, HRBP, Security, Candidate, Employee, IT/Admin, HR Admin) + psychologist + finance.
- Psych data must stay out of AI processing; manager sees status only.
- Channels = email, Telegram, in-app (Viber/WhatsApp/SMS only when access approved). DocNet, openLMS and 1С are in the plan.
- NO mobile apps. Max = Telegram bots. Employee self-service (psychologist booking, learning, reminders) via Telegram bot + desktop web app. Telegram bots need security/IT approval and may be refused; fallback = email + web cabinet.
- openLMS access expected fast; 1С and DocNet slow → develop without them: connector stubs, import 1С exports (Excel/XML), export files / manual entry for 1С, manual DocNet upload with status button; switch to real connectors later.

## AgriChain .NET conventions (agrichain-dotnet-conventions)

Read 2026-12-09 via Atlassian connector (Bitbucket workspace `agrichainkyiv`).

- **agrichain.specs** (Bitbucket agrichainkyiv/agrichain.specs, branch master): all BRD/PRD/RFC/ADR/SDR/TDD/post-mortems of all projects, Markdown + YAML front-matter, templates in `templates/`, approval = PR merge into master. Layout `projects/<p>/README.md`, `initiatives/<YYYY-MM>-<slug>/{brd,prd,rfc}.md + tdd/AC-<n>-<slug>.md + assets/mockup/index.html`, `adr/NNNN-*.md`, shared `shared/adr`, `shared/glossary.md`. Ukrainian docs, Kyiv time. Branch `<type>/<project>-<slug>`. No Co-Authored-By / Claude attribution in commits. No secrets/PII. Jira project AC at help.astarta.ua.
- Code repos: `harvesttracker` (Harvest; PR into predProd), `lams-kit` (KIT; trunk prod/astarta), `agrichain.argocd` (GitOps), `scoring` (Kotlin).
- Common stack: .NET 10 ASP.NET Core; EF Core 10 migrations + Dapper for SQL (parameterized only); Hangfire; SignalR; Keycloak OIDC realm `astarta`; Angular SPA (KIT 16 + Akita + Material, Harvest 14), locale uk; Bitbucket Pipelines → Harbor → k8s (AKS prod; predprod on k3s via Argo CD); secrets in Azure Key Vault read at startup; Elasticsearch logs; Prometheus. DB: Harvest = PostgreSQL+PostGIS+Timescale; KIT = SQL Server.
- Feature on/off = DB feature toggle (`EFeature` + `[FeatureToggleInfo("AC-n",…)]`), never env flags; thresholds in `Settings` table with code-constant default; reference data via EF migration (idempotent).
- Migrations: Harvest uses separate Migrator k8s Job; KIT migrates on startup.
- Audit: KIT `CrmAuditSaveChangesInterceptor` — EF interceptor writing audit in same transaction, immutable table.
- Roles: KIT role/endpoint matrix (`RolePermissionHandler`), users/roles synced from external identity.
- Multi-tenant KIT = per-client appsettings/deployments, not row-level.
- Reports builder (pivot over SQL views in `reports` schema) — reusable for HR analytics.
- Thin separate Mobile.Api host pattern. MCP in Harvest.Api: ModelContextProtocol.AspNetCore, personal tokens, tool-call log.
- AI in Harvest goes through backend proxy to ai.astarta.ua — HRM deliberately uses hooks instead (ADR-0007).
- KIT reads 1C data from replica DB `LamsDb` — possible 1C source for HRM.

# Frontend (Talent OS) — Angular 22

Specs: `specs/projects/hrm/initiatives/2026-12-platform-architecture/` (RFC §9, TDD `platform-skeleton.md`, section «Фронтенд»).
Angular 22 workspace: standalone, signals, zoneless, SCSS, Vitest. UI text is Ukrainian only.

## Commands (run in `src/frontend`)
`npm ci` · `npm start` (dev server, proxy to backend :5080) · `npm run lint` · `npm test` (single run) ·
`npm run build` (-> `dist/talent-os`) · `npm run generate:api`.

## Structure
- `projects/talent-os` — the app. `src/app/core` (auth, http interceptors, i18n, notifications, formats),
  `layout` (shell, bell), `modules/<module>` (lazy routes, one folder per backend module). Texts: `public/i18n/uk.json`.
- `projects/ui` — design system on Angular CDK + tokens (`src/styles`). Import as `ui`. Lucide icons via `ui-icon`
  (register new icons in `lib/icon/icons.ts`).
- `projects/candidate-portal` — public candidate questionnaire app (served by `Hrm.Public`, mobile-friendly; the only app exempt from "desktop only").
  `projects/portal-api` — its generated client (from `openapi/public.json`); `projects/questionnaire` — template-driven form/view shared by both apps.
- `projects/api` — generated client (`lib/generated`, committed, do not edit). Import as `api`.
  `generate:api` reads `../backend/openapi/hrm.json`, falling back to `projects/api/openapi.placeholder.json`.

## Add a module route
1. `modules/<module>/<module>.routes.ts` (or `loadComponent` for a single page); use `permissionGuard(PERMISSIONS.x)`.
2. Register in `app/app.routes.ts` under the shell, lazy (`loadChildren`/`loadComponent`).
3. Add the nav item in `layout/nav-model.ts` (menu, Ctrl+K search and hotkeys all read it) (visible only with permission) and texts to `uk.json`.
4. Add a spec next to the component (Vitest); use `provideTestI18n()` / `provideFakeAuth([...])` from `src/testing`.

## Rules
- Server calls only through generated services from `api`. No hand-written HttpClient except BFF `/bff/user|login|logout`.
- `*hasPermission` and guards are UX only; the backend is the authority. Never rely on them for security.
- All user-visible text via Transloco (`uk.json`); dates `DD.MM.YYYY`, Europe/Kyiv (`kyivDate` pipe).
  Date fields: `<ui-date-input [inputId]="f.controlId">` (ISO value, `formControlName` or `[value]`/`(valueChange)`), never `<input type="date">`;
  time fields: `<ui-time-input>` (`HH:mm`), never `<input type="time">`:
  the browser renders that one in its own language (mm/dd/yyyy, AM/PM).
- Use `ui` components; no Angular Material. Desktop only, min width 1280 px.
- Errors: the error interceptor shows a toast with the ProblemDetails `title`; do not duplicate it in components.
- Licences: only MIT/Apache/BSD/ISC/OFL dependencies (the product is sold). Check before `npm i`.
- Do not commit secrets or personal data (especially psychological consultation data) in fixtures.

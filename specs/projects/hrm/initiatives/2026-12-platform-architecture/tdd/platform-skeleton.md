---
type: tdd
title: Каркас рішення Talent OS і перший вертикальний зріз «штатна одиниця → заявка на підбір → вакансія»
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/4]
created: 2026-12-09
updated: 2026-12-09
---

# Каркас рішення і перший зріз — дизайн

Тикета в Jira ще немає, тому файл без `AC-<n>`; коли з'явиться — перейменувати на `AC-<n>-platform-skeleton.md`.
PRD немає: задача технічна, вимоги — з [RFC архітектури](../rfc.md) і BRD
[рекрутингу](../../2026-12-recruiting-ats/brd.md) (БВ-1, БВ-3, БВ-4, БВ-22, БВ-23).

## Мета і критерій успіху

Каркас, на якому кожна наступна задача (зокрема від агента) додає функцію в межах одного модуля, не чіпаючи
платформу. Готово, коли:

1. `./build.sh up` (docker compose з PostgreSQL, Keycloak з тестовим realm і Mailpit, потім `Hrm.Migrator`) піднімає
   з нуля всі схеми з довідниками.
2. `./build.sh verify` (одна команда) збирає бекенд і фронт, проганяє юніт-, архітектурні й інтеграційні тести; у CI
   те саме.
3. Архітектурні тести падають на навмисному порушенні: посилання модуля на чужий модуль (не `Contracts`), ендпоінт
   без дозволу, `ExecuteUpdate/ExecuteDelete` на аудитованій сутності, тогл без опису.
4. Наскрізний сценарій зрізу працює і покритий інтеграційним тестом:
   - кадровик імпортує файл оргструктури й штатного розкладу (Excel) → `org.*`;
   - керівник створює заявку на підбір зі штатної одиниці, HRM підставляє посаду, оклад, підрозділ, керівника (БВ-4);
   - заявка подається → HR Admin погоджує або відхиляє (один крок, ADR-0011) → погоджена заявка відкриває вакансію;
   - кожна зміна — у `audit.change_log`; подання заявки → подія в outbox → повідомлення в застосунку й email
     рекрутерам; повторна доставка події не дублює повідомлення;
   - рекрутер бачить лише заявки свого підрозділу з дочірніми (область `subtree`); чужі — 404.
5. У фронті: вхід через Keycloak (BFF), оболонка Talent OS з бічним меню за прототипом, екрани «Заявки на підбір»
   (список з keyset-пагінацією, створення, погодження), «Імпорт оргструктури», «Тогли».

## Як зараз

До цієї задачі коду не було, лише `specs/`; код каркаса — у PR #4. Прототип екранів — гілка `mockup/hrm-prototypes`
(`tools/mockups/base.py` — дизайн-токени).

## Не цілі

Відкладено до потреби модуля; тригер — у таблиці RFC «Що будуємо зараз і що пізніше»: `Hrm.Public` і
`candidate-portal`, MCP і AI Tasks, SignalR (у зрізі повідомлення в застосунку — опитуванням раз на 60 с), Files і
ClamAV, Calendar, Reports, Processes з BPMS, реальні адаптери 1С/DocNet/LMS/Telegram, партиціювання, Helm-чарт,
модулі крім перелічених нижче. Кандидати й воронка — наступний зріз.

## Рішення

### Розміщення

```
build.sh                      # verify | backend | frontend | up
deploy/local/                 # docker-compose.yml, keycloak/hrm-local-realm.json
src/backend/                  # Hrm.slnx, global.json, Directory.Build.props, Directory.Packages.props
  Platform/Hrm.Platform/  Platform/Hrm.Platform.Web/
  Modules/{Access,Audit,Settings,Org,Notifications,Recruiting}/Hrm.Modules.X[.Contracts]/
  Hosts/{Hrm.Web,Hrm.Worker,Hrm.Migrator}/
  Configuration/Hrm.Configuration/
  Tests/{Hrm.ArchitectureTests,Hrm.UnitTests,Hrm.IntegrationTests}/
src/frontend/                 # Angular 22 workspace: projects/talent-os, projects/ui, projects/api
.github/workflows/ci.yml
```

### Платформа (`Hrm.Platform`)

- `IModule`: `Name`, `Schema`, `AddServices(IServiceCollection, IConfiguration)`, `MapEndpoints(IEndpointRouteBuilder)`,
  `Permissions`, `Features`. Хости знаходять модулі списком у `ModuleCatalog` — один рядок на модуль.
- `Entity`: `Id` (`Guid.CreateVersion7()`), `CreatedAt/By`, `UpdatedAt/By`; список доменних подій. `[Sensitive]` —
  атрибут поля, значення якого не пишеться в аудит і логи.
- `HrmDbContext` (база для модульних контекстів): `snake_case`, схема модуля, `xmin` як concurrency token,
  інтерцептори аудиту й outbox. `OutboxMessage`, `InboxMessage` (`platform.*`) і `AuditEntry` (`audit.change_log`)
  мапляться в кожному контексті з `ExcludeFromMigrations()`; таблиці створюють міграції `PlatformDbContext` і Audit.
  Так подія й аудит пишуться в тій самій транзакції, що й зміна.
- Диспетчер команд і запитів — `ICommandHandler<TCommand,TResult>`, `IQueryHandler<TQuery,TResult>`, реєстрація
  скануванням збірки модуля. MediatR не використовуємо (ADR-0012).
- Інтеграційні події: `IIntegrationEvent` (у `Contracts` модуля-джерела), `IIntegrationEventHandler<T>`. Диспетчер
  outbox: `FOR UPDATE SKIP LOCKED`, пачка 100, до 10 спроб з експоненційною паузою, далі `dead`; ідемпотентність —
  `platform.inbox_message (message_id, handler)`.
- Права: `Permission(code, description)` реєструє модуль; `.RequirePermission("recruiting.requisition.read")` на
  ендпоінті; `ICurrentUser` (user id, employee id, дозволи, області); `IDataScope.DepartmentIds(permission)` —
  ідентифікатори підрозділів, доступні користувачу для дозволу (через `IOrgDirectory.GetSubtree`).
- Тогли: `FeatureDefinition(key, ticket, title, purpose)` реєструє модуль; таблиця `settings.feature_toggle`;
  `IFeatureToggles.IsEnabled(key)`. Налаштування: `ISettings.Get(key, defaultConstant)`, таблиця `settings.setting`.
- Час — `TimeProvider`; усе зберігаємо в UTC, показ — Київ.

### Хости

- `Hrm.Web`: BFF (cookie + OpenID Connect до Keycloak, PKCE; `/bff/login`, `/bff/logout`, `/bff/user`), REST
  `/api/v1/*`, OpenAPI (`/openapi/v1.json`, у Development — Scalar), `/health/live|ready`, статичний SPA з `wwwroot`
  у не-Development. Antiforgery для небезпечних методів (заголовок `X-XSRF-TOKEN`).
- `Hrm.Worker`: Hangfire (PostgreSQL, схема `hangfire`), повторювані джоби: `outbox-dispatch` (щохвилини),
  `email-send` (щохвилини). Кожна перевіряє свій тогл.
- `Hrm.Migrator`: консоль; застосовує міграції в порядку `Platform → Audit → Settings → Access → Org → Notifications
  → Recruiting`, повертає ненульовий код при помилці.

### Модулі зрізу

| Модуль | Таблиці | Ендпоінти | Події |
|---|---|---|---|
| Access | `access.user` (keycloak id, employee id), `access.role`, `access.role_permission`, `access.role_assignment` (роль, область `own/subtree/enterprise/all`, корінь області) | `GET /me`, `GET /access/roles`, `POST /access/assignments` | — |
| Audit | `audit.change_log` (insert-only) | `GET /audit?entity=&id=` | — |
| Settings | `settings.feature_toggle`, `settings.setting` | `GET /settings/toggles`, `PUT /settings/toggles/{key}` | — |
| Org | `org.enterprise`, `org.department` (`path` text, матеріалізований шлях), `org.position`, `org.staffing_unit`, `org.person`, `org.employment` (див. нижче) | `POST /org/import` (xlsx), `GET /org/departments`, `GET /org/staffing-units?departmentId=` | `OrgImported` |
| Notifications | `notify.template`, `notify.inbox_item`, `notify.email_outbox` | `GET /notifications`, `POST /notifications/{id}/read` | підписник `RequisitionSubmitted` |
| Recruiting | `recruit.requisition` (статус, `staffing_unit_id`, `department_id`, знімок посади/окладу, `fields jsonb`), `recruit.vacancy` | `GET/POST /recruiting/requisitions`, `POST …/{id}/submit`, `…/approve`, `…/reject`, `GET /recruiting/vacancies` | `RequisitionSubmitted`, `RequisitionApproved` |

Org за порадою ради:

- `org.person` (фізособа) і `org.employment` (трудові відносини, посада, FTE, дати, оклад, керівник) — окремо, як у ЗУП.
- Зовнішній ключ запису — пара `(source, ext_ref)`, де `source` — база 1С або `file:<назва>`; кілька баз 1С не
  ламають модель.
- «Майбутній працівник»: `org.person` з `source = hrm` створює HRM (з анкети кандидата, наступні зрізи); синхронізація
  з 1С зв'язує його з записом 1С за РНОКПП і переводить у `source = 1c`.
- Схема Org у цьому зрізі **попередня**: до першого реального вивантаження з 1С міграції Org можна змінювати без
  expand/contract (на проді їх ще немає). Формат файлу імпорту — `deploy/local/samples/org-import.xlsx`
  (аркуші `departments`, `positions`, `staffing_units`, `employees`), правила: upsert за `(source, ext_ref)`, рядок з
  помилкою не зупиняє імпорт, звіт про помилки повертається у відповіді й пишеться в аудит.

Базові ролі (сід міграцією Access, ТЗ-Р §12 + психолог і C&B): `recruiter`, `hiring_manager`, `hrbp`, `security`,
`hr_admin`, `it_admin`, `employee`, `psychologist`, `cnb`. Кандидат — не роль, у нього немає входу.

### Тогли зрізу

`org.import`, `recruiting.requisitions`, `notifications.email`, `platform.outbox-dispatch` — увімкнені сідом у Local;
у PredProd/Prod вмикаються вручну.

### Фронтенд

- Angular 22, standalone, сигнали, zoneless; `projects/ui` (токени з `tools/mockups/base.py`: Inter, JetBrains Mono,
  сірі, indigo `#4F46E5`, AI violet `#7C3AED`; компоненти: оболонка з бічним меню, кнопка, таблиця, бейдж статусу,
  поле форми, порожній стан), `projects/api` (генерується `ng-openapi-gen` з `src/backend/openapi/hrm.json`, який бекенд
  пише при збірці), `projects/talent-os` (маршрути `recruiting/requisitions`, `org/import`, `admin/toggles`, лінива загрузка на
  модуль).
- `AuthService` читає `/bff/user`; guard за дозволом; директива `*hasPermission`; HTTP-інтерсептор кладе XSRF-токен.
- Тексти — Transloco, локаль `uk`, формат дат `DD.MM.YYYY`. Мінімальна ширина 1280 px.
- Тести — Vitest (компоненти, guard, директива).

## Розглянуті підходи

- Почати з усіх 11 модулів платформи — відхилено радою: тижні інфраструктури без перевірки меж на реальному сценарії.
- Одна спільна схема БД без модулів — відхилено (RFC, варіант В).

## Де дизайн відходить від RFC

- Повідомлення в застосунку — опитуванням, без SignalR (до модуля, якому потрібен реальний час).
- Шифрування полів і окремі ролі БД на хост — не в цьому зрізі (модуля Psychology ще немає). Поки одна роль
  застосунку `hrm_app` на всі хости; insert-only для `audit.change_log` — для неї. `[Sensitive]` — уже тут.
- MinIO і ClamAV у Local — разом зі зрізом Files.

## Зміни після рев'ю (2026-12-09)

Незалежне рев'ю PR #4 знайшло проблеми, виправлені в тому ж PR:

- Призначення ролей: не собі, не ширше за власні права й область, корінь області перевіряється, дублікати — 409.
- Outbox: запис в inbox — у транзакції обробника; пачка забирається з орендою на 5 хв, кожне повідомлення
  позначається окремо; тип події — стабільна назва з реєстру, а не ім'я CLR-типу.
- Області видимості для `org/departments` і `org/staffing-units`; оклад — лише з дозволом `org.salary.read`;
  журнал аудиту — лише з `audit.read.all`; оклади, ПІБ і email — `[Sensitive]`.
- BFF: ключі Data Protection у `platform.data_protection_keys`, forwarded headers, HSTS, сесія — фіксовані 8 год з
  перевіркою активності користувача кожні 15 хв, Key Vault при `KeyVault:Uri`.
- Автор заявки не може її погодити чи відхилити (409 `self_approval`); область `own` не дає права погоджувати.
- Імпорт оргструктури — одна транзакція; ліміти розміру, кількості рядків і перевірка zip перед ClosedXML.
- Черга листів — `SKIP LOCKED`, повтори з паузою, без паралельних запусків джоби.
- Перший вхід користувача — без гонки (`ON CONFLICT`); помилки унікальності — 409 без ПД у логах.

## Розгортання і відкат

Лише Local і CI. Деплой у predprod — окрема задача при переносі репозиторію в Bitbucket (Helm-чарт, Argo CD).

## Перевірка

- `./build.sh verify` локально й у CI.
- Інтеграційні тести: Testcontainers PostgreSQL + `WebApplicationFactory` з тестовою автентифікацією; Keycloak у
  тестах не потрібен.
- Ручна перевірка: docker compose, вхід тестовими користувачами realm `hrm-local` (`recruiter`, `manager`,
  `hradmin`; паролі — лише в realm-файлі для локального стенду), сценарій з п. 4.

## Ризики й відкриті питання

- Формат реального вивантаження 1С невідомий — Org переробимо після першого файлу (див. «попередня»).
- Дерево підрозділів через матеріалізований шлях; якщо в 1С буде кілька коренів/юросіб з перехресним
  підпорядкуванням — переглянути.

---
type: tdd
title: API для інтерфейсу найму (прототип v3) — серверний список кандидатів з фільтрами, пошуком, видами й лічильниками, масові дії за умовою фільтра, створення без дублів з Idempotency-Key, зміна етапу найму з версією й SLA, розкриття чутливих даних лише після запису в журнал доступу
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/25, https://github.com/Serhiimozhovyi/HRM/pull/26]
created: 2026-12-10
updated: 2026-12-22
---

# API для інтерфейсу найму — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-recruiting-ui-api.md`. PRD немає. Зріз лише
бекендовий: екрани робить команда дизайну й фронтенду (прототип UI v3, `prompts/ui-ux/01-design-v3.md` на гілці
`docs/hrm-design-round-1`). Цей документ описує серверний контракт, на який вони спираються. `src/frontend`, `design/` і
`prompts/` зріз не змінює.

Вимоги взято з [BRD рекрутингу](../brd.md): БВ-9 (дублікати), БВ-10 і БВ-11 (етапи, SLA, історія), БВ-15 (листи на
переході), БВ-23 (журнал дій). П'ять вимог команди дизайну до сервера (2026-12-10):

1. Список кандидатів на тисячі записів: фільтри, пошук (ПІБ, email, цифри телефону, ID), сортування й сторінки на
   сервері. Лічильники для збережених видів і варіантів фільтрів. «Вибрати всі за фільтром» передає умову, а не список
   id. Масова дія повертає результат по кожному запису (частковий успіх).
2. Створення кандидата з перевіркою дубліката за email і телефоном. Збіг видно користувачу — повертаємо id наявного.
   Збіг у недоступній картці — 409 без даних про неї. Автоматичного злиття немає. Повторна відправка форми не створює
   другого кандидата (`Idempotency-Key`).
3. Етап змінюється на наймі (кандидат × вакансія), а не на кандидаті: перевірка версії, вибір «надіслати лист», SLA
   етапу з налаштувань.
4. Ім'я клієнта психолога, нотатки й картка військового обліку віддаються окремим запитом і лише після запису в журнал
   доступу. Не вдалося записати журнал — даних немає.
5. Кожен запис має ID в URL. Неіснуючий запис і запис без прав дають однаковий 404.

Рішення, на які спираємося: [RFC](../../2026-12-platform-architecture/rfc.md) (розділ 5 «Обсяги й продуктивність»:
keyset і `pg_trgm`), ADR-0006, ADR-0010, ADR-0013, ADR-0014, ADR-0017, [SDR-0001](../../../sdr/0001-sensitive-data-protection.md).
Нове рішення — [ADR-0019](../../../adr/0019-platform-idempotency-keys.md): платформна ідемпотентність POST за
заголовком `Idempotency-Key`.

## Мета і критерій успіху

1. **Пошук кандидатів.** `POST /recruiting/candidates/search` приймає типізований фільтр, рядок пошуку, сортування,
   курсор і прапорці `include` (`total`, `facets`). Відповідь: сторінка рядків, `nextCursor`/`prevCursor`, точна
   кількість і лічильники варіантів фільтра. Усе рахується в SQL в області видимості користувача. На 10 000 кандидатів і
   30 000 наймів перша сторінка з кількістю й фасетами вкладається в 500 мс (p95 у тесті продуктивності).
2. **Пошук за ID і контактами.** Рядок пошуку знаходить кандидата за частиною ПІБ (кирилицею чи латиницею), email, від
   5 цифр телефону в будь-якому записі (`067 123`, `+38067123`), номером кандидата (`К-1042`, `1042`) або UUID.
3. **Збережені види.** Користувач зберігає фільтр, сортування й колонки як особистий вид. Є системні види в коді.
   `GET /recruiting/candidate-views?counts=true` повертає кількість записів у кожному виді на зараз. Відносні періоди
   («цей тиждень») рахуються при кожному відкритті за Києвом. Рядок пошуку у вид не зберігається.
4. **Масова дія за умовою.** `POST /recruiting/candidates/bulk` приймає або `ids`, або `filter` + `expectedTotal`.
   Якщо кількість не збігається, сервер не виконує дію: 409 `selection_changed` з новою кількістю. Ліміт — 500 записів
   за запит. Кожен запис обробляється окремою транзакцією з усіма звичайними перевірками. Відповідь 200 з `succeeded`,
   `failed` і рядком на кожен запис (`ok`, `code`, `message`). Дія записується в `recruit.bulk_operation`.
5. **Створення без дублів.** `POST /recruiting/candidates`:
   - точний збіг email чи телефону з видимим кандидатом → 409 `candidate_exists` з `existingCandidateId` і причинами;
   - збіг лише з невидимим → 409 `candidate_possible_duplicate` без даних (як зараз);
   - схожість ПІБ не блокує (її показує `matchCandidates` до збереження);
   - злиття лише вручну (`mergeCandidates`);
   - повтор з тим самим `Idempotency-Key` повертає ту саму відповідь `201` із заголовком `Idempotency-Replayed: true` і
     нічого не створює.
6. **Етап найму.** `POST /recruiting/applications/{id}/move` приймає `version`. Версія застаріла → 409
   `application_version_conflict` з поточним етапом і версією, без повторної спроби на сервері. Відповідь і дошка
   несуть `version`, `slaDays`, `slaDueAt`, `isOverdue`, `overdueDays`, `daysOnStage` і стан листа (`letter`). Інші
   найми кандидата не змінюються.
7. **Журнал доступу до даних.** Читання картки військового обліку, нотаток консультації й імені клієнта психолога
   спершу зберігає рядок журналу доступу, а вже потім розшифровує й віддає дані. Збій журналу дає 503
   `access_log_unavailable` без жодного поля даних. Ім'я клієнта психолога за тоглом `psych.names-on-demand` зникає зі
   списків, розкладу й картки, а повертається окремим `POST /psych/clients/{id}/name/read`.
8. **Однаковий 404.** Для кожного `GET /…/{id}` у Recruiting, `GET /military/records/{id}` і читань Psychology
   відповіді «не існує» і «немає прав» збігаються статусом, `code`, `title` і набором полів. Вирізняється лише
   `traceId`. Це перевіряє тест.
9. Усі перевірки попередніх зрізів лишаються в силі: області, `[Sensitive]`, аудит, граф модулів,
   `./build.sh verify`.

## Як зараз

Код на `main` станом на 2026-12-10 (`306d039`).

| Потреба v3 | Що є | Розрив |
|---|---|---|
| Список на тисячі записів | `GET /recruiting/candidates?search=&cursor=&limit=` (`listCandidates`, `Application/Candidates.cs` `ListCandidatesHandler`): keyset лише за `id desc`, ліміт 100, область через `Visibility.Candidates` | Немає фільтрів, сортування, кількості й фасетів. Рядок пошуку — у URL (ПД у журналах проксі й історії браузера) |
| Пошук ПІБ, email, телефону, ID | Підрядок нормалізованого ПІБ в `candidate_identity` (GIN `gin_trgm_ops`, лише `kind = 'name'`), точний email, точний телефон; плюс `ILIKE` по `candidate.full_name` без індексу | Немає пошуку за частиною телефону чи email і за ID. У кандидата й найму немає людського номера: лише UUID v7 |
| Лічильники видів і фасетів | Немає | Усе нове |
| Збережені види | Немає ні в одному модулі (немає таблиць `saved_view`, `user_preference`) | Нова таблиця |
| Масові дії | Немає. Є одиничні `applyCandidate`, `moveApplication` | Новий ендпоінт і журнал операцій |
| Перевірка дубліката при створенні | `CreateCandidateHandler`: будь-який точний збіг email/телефону → 409 `candidate_possible_duplicate` без даних, і для свого, і для чужого кандидата. Гонку двох створень ловить `ux_candidate_identity_email_phone` → загальний 409 `conflict` | Видимий збіг не повертає id. Гонка дає інший код |
| Idempotency-Key | Немає ніде. Є лише inbox для подій (`IdempotencyScope`) | Платформний механізм ([ADR-0019](../../../adr/0019-platform-idempotency-keys.md)) |
| Етап на наймі | `POST /applications/{id}/move` змінює `application` (найм). Етап інших наймів не чіпає. `Concurrency.Retry` при конфлікті `xmin` перечитує й повторює до 3 разів | Немає версії від клієнта: дві вкладки мовчки перезаписують одна одну. Відповідь не каже, чи пішов лист. На дошці немає версії й номера найму |
| SLA етапу | `pipeline_stage.sla_days` (сід міграцією, 2/3/5/5/5/5/3 — Q-18), `application.sla_due_at` = вхід + календарні дні (`SlaCalculator`), `isOverdue` в `ApplicationDto` і `BoardCardDto` | Немає `daysOnStage` і `overdueDays`. Календарні чи робочі дні — не вирішено (Q-112) |
| Військовий облік | `MilitaryViews.Card` (`GET /military/records/{id}`) пише `audit.access_log` до розшифрування й відповіді. `IAccessLog` зберігає окремим `AuditDbContext`. Група має `Cache-Control: no-store` | Логіка правильна, але збій журналу дає загальний 500 `internal`, і немає тесту «журнал впав → даних немає» |
| Нотатки психолога | `POST /psych/consultations/{id}/notes/read` пише `psych.access_log` у тому самому `SaveChanges`, а потім віддає | Те саме: 500 замість зрозумілого коду, немає тесту |
| Ім'я клієнта психолога | Повертається в `listPsychConsultations`, `getPsychConsultation`, розкладі (`ScheduleBookingDto.ClientName`) і `getPsychClientHistory`. Список логується одним рядком `list` | Прототип v3: «клієнти кодами, ім'я — окремою дією з аудитом». Коду клієнта немає |
| Однаковий 404 | `Visibility` у Recruiting, `ControlAccess.RecordNotFound`, `PsychErrors.NotFound` дають той самий 404 для відсутнього й чужого | Не перевірено тестом на всіх маршрутах. Ендпоінти Recruiting не ставлять `Cache-Control: no-store` |

Інше, що враховуємо:

- `candidate.full_name`, `email`, `phones` зберігаються відкритим текстом із `[Sensitive]` (лише для аудиту й логів).
  Шифрування полів кандидата не вводимо: на ньому тримаються пошук і дублікати (SDR-0001 це дозволяє для Recruiting).
- `pg_trgm` створює міграція Recruiting `WITH SCHEMA public` (див. `src/backend/CLAUDE.md`). `unaccent` (згаданий у RFC) не
  потрібен: нормалізація й транслітерація КМУ 2010 — у коді (`CandidateNormalizer`).
- `application.status` зберігається рядком enum (`Active`, `Hired`, `Rejected`, `Withdrawn`).
- Помилки — ProblemDetails з `code` (`HrmExceptionHandler`). `DbUpdateConcurrencyException` → 409 `concurrency`.
- Psychology має власну схему й роль БД (ADR-0014). Платформні таблиці вона не використовує.

## Не цілі (відкладено)

| Що | Чому й коли |
|---|---|
| Спільні види команди, редагування системних видів | Q-113. У зрізі є особисті й системні види. Таблиця вже має `owner_user_id`, тож спільні додаються колонкою `shared_with` |
| Фонові масові операції з прогресом (понад 500 записів) | Q-114. Синхронний ліміт покриває відомі сценарії. Коли знадобиться більше — Worker-джоба з тією самою таблицею `bulk_operation` |
| Масовий експорт кандидатів у файл | Потребує окремого рішення про журнал доступу й водяні знаки (SDR-0001) |
| Список наймів як окрема черга (`applications/search`, «черга прострочень») | Дошка вакансії й фільтр `overdue` у пошуку кандидатів покривають v3. Окремий ендпоінт — коли з'являться звіти (Reports) |
| Повнотекстовий пошук по резюме й профілю | Зріз AI (профіль) і окремий індекс. Зараз шукаємо лише ПІБ, контакти й номер |
| Робочі дні в SLA, виробничий календар | Q-112. Поки календарні дні, як `SlaCalculator` |
| Перенесення видів у Platform для інших списків (військовий облік, вхідні) | Коли другий список попросить види. Тоді — окремий ADR про спільне сховище |
| Зміна екранів | Робить команда фронтенду за OpenAPI цього зрізу |

## Рішення

### Модель запиту: `POST /search` з тілом, а не фільтри в query string

Список кандидатів читаємо через `POST /api/v1/recruiting/candidates/search`. Причини:

- рядок пошуку — це ПІБ, email чи телефон. У URL він потрапляє в журнали проксі, `access log` вебсервера й історію
  браузера. Так само вчинили з причиною перегляду нотаток психолога (`notes/read`);
- фільтр має масиви (етапи, вакансії, джерела) і відносні періоди. У тілі вони типізуються в OpenAPI, і фронтенд
  отримує згенерований тип;
- той самий об'єкт `CandidateFilter` використовують види й масова дія за умовою. Одна схема — одна валідація.

Стан фільтра в URL сторінки (`?view=<id>&peek=<id>`) — справа фронтенду. Сервер приймає `viewId` як базу, а фільтр
у тілі її перекриває.

`listCandidates` (`GET`) лишається для чинного екрана й позначається в OpenAPI як `deprecated`. Видалимо його, коли
фронтенд перейде на `searchCandidates`.

**Запит** (`CandidateSearchRequest`):

```json
{
  "viewId": "uuid | null",
  "q": "рядок | null",
  "filter": {
    "vacancyIds": ["uuid"], "stages": ["screening"], "applicationStatuses": ["active"],
    "sources": ["work.ua"], "recruiterIds": ["uuid | me"], "overdue": true,
    "hasActiveApplication": true, "shortlisted": true, "cities": ["Київ"],
    "created": { "from": "2026-12-01", "to": "2026-12-10" } | { "relative": "this_week" }
  },
  "sort": { "field": "createdAt | fullName | nextDueAt | number", "dir": "asc | desc" },
  "cursor": "рядок | null",
  "limit": 50,
  "include": ["total", "facets"]
}
```

- **Фільтри рівня найму** (`vacancyIds`, `stages`, `applicationStatuses`, `recruiterIds`, `overdue`, `shortlisted`)
  застосовуються разом до **одного** видимого найму кандидата: «є найм на вакансії X на етапі Y». Кандидат з наймом на
  X на скринінгу й наймом на Z на співбесіді не потрапляє у фільтр «X + співбесіда».
- Усередині одного поля — «або», між полями — «і».
- `me` у `recruiterIds` і відносні періоди (`today`, `this_week`, `last_7_days`, `this_month`, `last_30_days`)
  обчислюються на сервері в момент запиту за Києвом (`TimeProvider`). Межі `from`/`to` включні.
- `vacancyIds` поза областю користувача тихо відкидаються: результат порожній, помилки немає. Так фільтром не можна
  перевірити, чи існує чужа вакансія.
- Невідомий код етапу чи джерела → 400 `validation`. Масив — до 50 значень. `limit` — 1…100 (за замовчуванням 50).
- Об'єднані кандидати (`merged_into_id is not null`) у пошук не потрапляють ніколи.

**Рядок пошуку `q`.** Обрізаємо пробіли й визначаємо, що це:

| Вигляд `q` | Що шукаємо | Як |
|---|---|---|
| UUID | `candidate.id` або `application.id` (тоді кандидат цього найму) | точний збіг |
| `К-1042`, `к1042`, `#1042`, `1042` (1–7 цифр із необов'язковим префіксом) | `candidate.number` або `application.number` (`Н-`) | точний збіг |
| ≥ 5 цифр після вилучення `+ ( ) - пробілів` | будь-який телефон кандидата | підрядок у нормалізованому `380…` (`candidate_identity.kind = 'phone'`), GIN trigram |
| містить `@` | email | підрядок у нижньому регістрі (`kind = 'email'`), GIN trigram |
| інше, ≥ 3 символи | ПІБ | `CandidateNormalizer.Name(q)` (нижній регістр, транслітерація КМУ 2010) як підрядок ключів `kind = 'name'`, GIN trigram. Кирилиця й латиниця знаходять одне одного |

`q` коротше 3 символів, якщо це не номер, → 400 `search_too_short`. `q` не пишеться в журнали застосунку, у
`bulk_operation` і у види.

Нечіткий пошук (схожість ПІБ ≥ 0,6) лишається в `matchCandidates`, а не в списку. Список шукає передбачувано —
підрядок, і рекрутер бачить, чому рядок знайшовся.

### Сторінки: keyset з точною кількістю

Беремо keyset, а не offset:

- нові кандидати додаються щохвилини, і offset зсуває сторінки: рядок повторюється чи губиться. Прототип v3 вимагає
  J/K-гортання й повернення до того самого рядка;
- глибокий offset на PostgreSQL читає й відкидає всі попередні рядки;
- RFC (розділ 5) уже обрав keyset для списків.

Ціна: немає переходу «на сторінку 37». Інтерфейс показує «1–50 з 3 412», «Далі» й «Назад».

- **Курсор** — base64url JSON `{f, d, v, id, h}`: поле й напрям сортування, значення сортування останнього рядка,
  його `id` і `h` — SHA-256 (перші 16 байт) нормалізованого запиту без курсора. Курсор з іншим запитом → 400
  `cursor_invalid`. При сортуванні за ПІБ курсор містить ПІБ — він ходить лише в тілі POST, не в URL.
- **Порядок завжди повний**: `(<поле>, id)`. Рівні значення впорядковуються за `id` (UUID v7, тобто за часом
  створення), як просить v3 («рівні значення впорядкувати за ID»). `null` у `nextDueAt` — наприкінці при `asc` і на
  початку при `desc`.
- **`prevCursor`** — запит у зворотному порядку з тим самим ключем, результат розвертається на сервері.
- **`total`** — точний `count(*)` по тому самому відфільтрованому набору кандидатів. Рахуємо лише якщо
  `include` має `total`. Фронтенд просить його на першій сторінці й при зміні фільтра, а не на кожному «Далі».
- **Сортування:**
  - `createdAt` (за замовчуванням `desc`) — збігається з порядком `id`;
  - `number`;
  - `fullName` — колацією ICU `uk-UA-x-icu`, щоб «Є, І, Ї» стояли на своїх місцях. Якщо колації в кластері немає,
    міграція створює індекс з `und-x-icu`;
  - `nextDueAt` — найближчий `sla_due_at` серед **видимих** активних наймів кандидата. Рахується підзапитом в області
    користувача. Денормалізувати в `candidate` не можна: агрегат з наймів чужого підрозділу показав би, що такі найми є.

**Рядок списку** (`CandidateRowDto`): `id`, `number`, `fullName`, `email`, `phones`, `city`, `source`, `createdAt`,
`activeApplications` (кількість видимих), `nextDueAt` і `primaryApplication`. `primaryApplication` — видимий активний
найм з найближчим строком, а без строку — найновіший: `id`, `number`, `vacancyId`, `vacancyTitle`, `stage`,
`stageName`, `stageEnteredAt`, `slaDueAt`, `isOverdue`, `version`.

### Лічильники фасетів

`include: ["facets"]` повертає `facets: [{ field, options: [{ value, label, count, selected }] }]` для полів `stage`,
`vacancy`, `source`, `recruiter`, `overdue`.

- **Логіка «диз'юнктивних» фасетів.** Лічильник варіанта поля рахується з усіма фільтрами, крім фільтра цього самого
  поля. Вибраний етап «Скринінг» не обнуляє лічильники інших етапів, і видно, скільки дасть додавання ще одного.
- **Одиниця — кандидат.** Кандидат з двома наймами на одному етапі рахується один раз. Сума по етапах може бути більша
  за `total`, бо кандидат буває на кількох етапах різних вакансій. Це сказано в описі поля OpenAPI.
- **Варіантів — до 50** на поле (`recruiting.facet-options-max`), за спаданням лічильника. Вибрані варіанти
  повертаються завжди, навіть з нулем.
- **Підписи** — назви етапів і джерел, назви вакансій, імена рекрутерів з `IAccessDirectory.GetUsers`. Лише видимі
  вакансії.
- **Запити.** Один `count` на поле по CTE з відфільтрованими кандидатами без фільтра цього поля, `group by`. Разом з
  `total` це 6 запитів по 10 000 рядків. Бюджет — у тесті продуктивності.

### Збережені види (`recruit.saved_view`)

Види зберігає Recruiting, а не Platform:

- зміст виду — `CandidateFilter`, сортування й колонки списку кандидатів. Перевірити їх може лише Recruiting;
- інших списків з видами ще немає. Коли з'являться (військовий облік, вхідні), таблицю з тими самими колонками
  перенесемо в Platform окремим ADR. Колонка `list_key` уже є, щоб перенесення було механічним.

| Колонка | Що |
|---|---|
| `id` | UUID v7; в URL `?view=<id>` |
| `owner_user_id` | власник; чужий вид → 404 |
| `list_key` | `candidates` |
| `name` | ≤ 100 символів, унікальна в межах власника й `list_key` |
| `filter` | `jsonb`, серіалізований `CandidateFilter`. Без `q`: пошуковий текст — це ПД, у вид він не потрапляє |
| `sort` | `jsonb` `{field, dir}` |
| `columns` | `jsonb`, список ключів колонок з білого списку (`number`, `fullName`, `contacts`, `city`, `source`, `stage`, `vacancy`, `nextDueAt`, `createdAt`, `recruiter`). Обов'язкова ідентифікаційна колонка (`fullName` або `number`) не прибирається: 400 |
| `is_default`, `sort_order` | вид за замовчуванням (один на власника) і порядок вкладок |
| `created_at`, `updated_at`, `xmin` | `version` у DTO; `PUT` з застарілою версією → 409 `concurrency` |

- Ліміт — 30 видів на користувача (`recruiting.views-max-per-user`). Понад нього — 422 `views_limit`.
- **Системні види** визначені в коді з фіксованими UUID (`md5('recruit.saved_view:system:<код>')::uuid`):
  - «Усі»;
  - «Мої» (`recruiterIds: [me]`);
  - «Прострочені» (`overdue: true`);
  - «Нові за тиждень» (`created.relative: this_week`);
  - «Без найму» (`hasActiveApplication: false`).

  Їх не можна змінити чи видалити (409 `view_read_only`). `POST …/{id}/copy` робить з системного виду особистий.
- **Лічильники.** `GET /candidate-views?counts=true` для кожного виду рахує `total` тим самим кодом, що й пошук, в області
  користувача: до 35 запитів `count`. Кожен лічильник має бюджет 300 мс (`SET LOCAL statement_timeout`). Якщо не
  вклався — `count: null` і `countTimedOut: true`, а інтерфейс показує «—».

### Створення кандидата: дублікати й ідемпотентність

`POST /api/v1/recruiting/candidates` (`createCandidate`). Тіло те саме, додається необов'язковий заголовок
`Idempotency-Key`. Порядок:

1. **Ідемпотентність (ADR-0019).** Платформний фільтр бронює ключ. Повтор з тим самим ключем і тілом віддає збережену
   відповідь, і обробник не запускається.
2. **Нормалізація** email і телефонів (`CandidateNormalizer`).
3. **Точні збіги.** Кандидати з тим самим нормалізованим email чи телефоном (`candidate_identity`, `kind in ('email',
   'phone')`).
4. **Видимість.** Збіги перевіряються через `Visibility.Candidates(CandidateRead)`.
   - Є видимі → 409 `candidate_exists`, у розширеннях ProblemDetails `existingCandidateId` (перший видимий: спершу збіг
     за email, потім за телефоном), `existingCandidateNumber` і `reasons` (`email`, `phone` — лише для видимого).
     Інтерфейс відкриває наявну картку за id.
   - Лише невидимі → 409 `candidate_possible_duplicate` без жодних даних, як зараз. Дія «Додати на вакансію за
     контактом» (`applyCandidateByContact`) лишається.
   - Змішаний випадок (email збігся з видимим, телефон — з невидимим) → лише `candidate_exists` про видимого. Про
     невидимого нічого не кажемо.
5. **Схожість ПІБ створення не блокує.** Інтерфейс показує її до збереження через `matchCandidates`, як зараз.
6. **Гонка.** Два одночасні створення з тим самим email ловить `ux_candidate_identity_email_phone`. Обробник
   перехоплює порушення унікальності саме цього індексу, очищає контекст і повторює кроки 3–4. Другий запит отримує ту
   саму відповідь, що й послідовний: `candidate_exists` з id першого, бо автор бачить кандидата, якого щойно створив
   (`Visibility`: автор без заявок). Загального 409 `conflict` тут більше немає.
7. **Створення** → `201 Created`, `Location: /api/v1/recruiting/candidates/{id}`, тіло `CandidateDto` з `number`.

Автоматичного злиття немає ніде: `mergeCandidates` лишається явною дією з правом `recruiting.candidate.merge`.

**Чому 409 з id, а не 200 з наявним кандидатом.** `200` на `POST` створення читався б як «створено». Клієнт, що не
перевірить прапорець, покаже «Кандидата додано» і відкриє чужу (хоч і видиму) картку. 409 з кодом
`candidate_exists` змушує інтерфейс показати «Такий кандидат уже є» з дією «Відкрити наявну картку» (прототип v3).

**Ідемпотентність і без ключа.** Кандидата без email і телефону створити не можна (валідатор). Тому друга відправка
тієї самої форми без ключа однаково дає `candidate_exists`, а не другого кандидата. Ключ потрібен, щоб повтор після
обриву мережі повернув саме `201` з тим самим id і інтерфейс не показав помилку. Для `createCandidate` ключ
необов'язковий, бо чинний екран його не шле. Для масової дії він обов'язковий.

### Платформна ідемпотентність (ADR-0019)

- **Таблиця `platform.idempotency_key`** (міграція Platform `IdempotencyKeys`):
  - `id`;
  - `actor` (`user:<uuid>` або `agent:<clientId>`, як `audit.access_log.user_id`);
  - `key` (1–64 символи `[A-Za-z0-9_-]`, інакше 400 `idempotency_key_invalid`);
  - `operation` (ім'я ендпоінта, напр. `createCandidate`);
  - `request_hash` (HMAC-SHA256 методу, шаблону маршруту, значень маршруту й тіла; ключ — новий
    `BlindIndexPurposes.Idempotency`, бо тіло містить ПД, а простий SHA-256 короткої форми підбирається);
  - `status` (`in_progress`, `completed`), `locked_until`;
  - `response_status`, `response_protected` (тіло відповіді, зашифроване `IFieldProtector` з контекстом
    `platform.idempotency_key:{id}:response`, до 256 КБ), `location`;
  - `created_at`, `expires_at`.

  Унікальний індекс `(actor, key)`, індекс за `expires_at`. Таблиця технічна й не є `Entity`: в `audit.change_log` не
  потрапляє.
- **Фільтр ендпоінта** `.WithIdempotency(required: bool)` (`Hrm.Platform.Web`):
  1. Немає заголовка: при `required` → 400 `idempotency_key_required`, інакше запит іде як звичайно.
  2. Окремою короткою транзакцією вставляє рядок `in_progress` з `locked_until = now + 60 с`.
  3. Конфлікт за `(actor, key)`:
     - інша `operation` чи `request_hash` → 422 `idempotency_key_reused`;
     - `completed` → віддає збережені статус, `Location` і розшифроване тіло з `Idempotency-Replayed: true`;
     - `in_progress` і `locked_until` у майбутньому → 409 `idempotency_in_progress` (клієнт повторює через секунду);
     - `in_progress` з минулим `locked_until` (процес упав) → забирає бронь і виконує запит.
  4. Після обробника: результати `2xx` і `AppException` зі статусом 409/422 зберігаються (`completed`). Валідація
     (400), 404, 5xx і будь-яке інше виключення видаляють бронь: побічних ефектів не було або їх треба повторити.
- **Вікно між комітом обробника й `completed`.** Обробник зберігає свій модуль, фільтр — Platform. Це дві транзакції.
  Якщо процес упаде між ними, бронь звільниться після `locked_until`, і повтор виконає обробник ще раз. Для
  ендпоінтів цього зрізу це безпечно, бо кожен має власний природний захист:
  - створення — унікальність email/телефону (`candidate_exists`);
  - етап — версія;
  - масова дія — кожен запис перевіряє стан (`application_exists`, `application_same_stage`).

  Новий ендпоінт з `.WithIdempotency` мусить мати такий захист: це пункт рев'ю в ADR-0019.
- **Строк життя** — `platform.idempotency-ttl-hours` (24). Джоба Worker `platform-idempotency-purge` щогодини видаляє
  прострочені рядки пакетами по 1000 через відстежувані сутності (правило «без `ExecuteDelete`»).
- **Обмеження** (архітектурний тест):
  - `.WithIdempotency` лише на `POST`;
  - не в Psychology: відповіді служби не мають потрапляти в схему `platform` (ADR-0014);
  - не на ендпоінтах, що віддають файли.

### Масова дія за умовою (`POST /recruiting/candidates/bulk`)

`runCandidateBulkAction`, тогл `recruiting.bulk`, `Idempotency-Key` обов'язковий.

```json
{
  "action": "add_to_vacancy | move_stage",
  "selection": { "ids": ["uuid"] }
             | { "viewId": "uuid|null", "q": "…", "filter": { … }, "expectedTotal": 137, "excludeIds": ["uuid"] },
  "params": { "vacancyId": "uuid", "stage": "rejected", "rejectReason": "…", "comment": "…", "sendLetter": true }
}
```

**Дії зрізу:**

- `add_to_vacancy` — кожного кандидата на вакансію `params.vacancyId`. Логіка `ApplicationStarter`; дозвіл
  `recruiting.candidate.write`.
- `move_stage` — найм кожного кандидата на вакансії `params.vacancyId` переходить на етап `params.stage`. Логіка
  `MoveApplicationHandler` без перевірки версії; дозвіл `recruiting.application.move`. Відмова — це `stage =
  rejected` з обов'язковою `rejectReason`.

Набір дій — «припущення — підтвердити» (Q-114).

**Виконання** — синхронне, з лімітом:

1. **Вибірка.** `ids` перевіряються на видимість. Невидимі й неіснуючі id не відкидаються мовчки: вони дають рядок
   результату `ok: false, code: not_found`, так само для чужого й відсутнього. `filter` перетворюється на id тим самим
   запитом, що й пошук (без `cursor`), в області користувача, мінус `excludeIds`, у порядку `id`.
2. **Звірка кількості.** Для `filter` кількість має дорівнювати `expectedTotal`. Інакше 409 `selection_changed` з
   розширенням `total`, і нічого не змінюється. Користувач бачить нову кількість і підтверджує ще раз (v3: «перед дією
   назвати кількість і наслідок»).
3. **Ліміт.** Понад `recruiting.bulk-max` (500) записів → 422 `bulk_too_large` з `total`: «Звузьте вибірку».
4. **Обробка.** Кожен запис обробляється окремою транзакцією з тими самими перевірками, що й одинична дія (вакансія
   відкрита, кандидат не об'єднаний, найм уже є, той самий етап, найм закритий, область). Помилка одного запису не
   зупиняє інших.
5. **Листи.** `sendLetter` діє на кожен запис з урахуванням тогла `recruiting.letters`. Листи йдуть через outbox, як
   при одиничному переході, тож HTTP-запит їх не чекає.

**Відповідь 200** (`BulkResultDto`):

```json
{ "operationId": "uuid", "total": 137, "succeeded": 131, "failed": 6,
  "items": [{ "id": "uuid", "ok": false, "code": "application_exists" }],
  "messages": { "application_exists": "Кандидат уже доданий на цю вакансію." } }
```

Тексти кодів — у `messages`, один раз на код, а не в кожному рядку: так відповідь на 500 записів вміщується в 256 КБ
збереженої відповіді `Idempotency-Key` (змінено після рев'ю PR 2, п. 8).

- Статус 200 навіть при частковому успіху, не 207. Згенерований клієнт Angular працює з 207 незграбно, а ознака успіху
  є в кожному рядку.
- `items` містить усі записи, щоб інтерфейс лишив вибраними лише невдалі id (v3: «повтор стосується їх»).
- У результаті немає ПІБ і контактів, лише id і коди. Тому його можна зберегти в `idempotency_key` і повторити.

**Чому синхронно.** Відомі сценарії — «відмовити решті кандидатів закритої вакансії», «додати short list на вакансію» —
це десятки чи сотні записів. Один запис — 10–30 мс, тож 500 записів — до 15 с у найгіршому випадку. Фонова джоба
потребує таблиці результатів, опитування прогресу, скасування й екрана. Її вартість окупиться, коли метрики
`recruiting.bulk.total` покажуть потребу понад 500 (Q-114). Таблиця `bulk_operation` уже готова для фонового режиму:
поле `status` (зараз завжди `done`).

**Аудит.**

- **`recruit.bulk_operation`**: `id`, `action`, `by_user_id`, `at`, `finished_at`, `selection_kind` (`ids`/`filter`),
  `filter` (`jsonb` без `q`; лише ознака `has_query`), `params` (`jsonb` без `comment` і `rejectReason`: вони
  зберігаються в переходах), `total`, `succeeded`, `failed`, `status`. Рядок пишеться до обробки (`running`) і
  оновлюється в кінці (`done`).
- **`stage_transition.bulk_operation_id`** і **`application.bulk_operation_id`** зв'язують кожну зміну з операцією.
  Кожна зміна, як і раніше, потрапляє в `audit.change_log` через інтерцептор.

### Етап найму: версія, лист, SLA

`POST /api/v1/recruiting/applications/{id}/move` (`moveApplication`). Тіло `{stage, comment, sendLetter, rejectReason,
version}`.

- **Версія** — `application.stage_version` (ціле число). Росте лише при зміні етапу чи статусу (`MoveTo`, `Withdraw`).
  Службові зміни рядка (позначка прострочення SLA, short list, AI-оцінка, перенесення при злитті) її не змінюють і не дають
  хибного 409. `xmin` лишається токеном конкурентності рядка й ловить справжні гонки. Спершу версією був `xmin` — змінено
  після рев'ю PR 2 (див. «Зміни після рев'ю PR 2», п. 1).
- **З `version`:**
  - обробник порівнює її з `stage_version` завантаженого найму. Не збігається → одразу 409 `application_version_conflict`
    з розширеннями `currentStage`, `currentStageName`, `currentStatus`, `version`, `changedById`, `changedAt` (останній
    перехід етапу);
  - конфлікт `xmin` при `SaveChanges`: обробник перечитує найм. Версія етапу змінилась — той самий 409. Не змінилась (рядок
    зачепила службова зміна чи найм на тій самій вакансії) — один повтор, після другого конфлікту 409 `concurrent_update`;
  - зміни етапу сервер не повторює: така зміна означає, що користувач дивиться на застарілий стан.
- **Без `version`** — поведінка як зараз (повтор до 3 разів). Чинний екран не шле версію, а фронтенд v3 мусить. Коли
  старий екран перейде на нове поле, зробимо його обов'язковим окремою зміною.
- **Версія в заголовку чи в тілі.** Версія в тілі, як `UpdateConsultationRequest.Version` у Psychology, а не
  `If-Match`/`ETag`:
  - BFF і згенерований клієнт Angular працюють з полем DTO без ручних заголовків;
  - `ETag` на `GET` карти найму змусив би рахувати його по складеному DTO (кандидат, оцінки, рішення), а версія
    стосується лише рядка найму.
- **Відповідь** (`ApplicationDto`), нові поля:
  - `number`, `version`;
  - `slaDays` — SLA етапу з довідника `pipeline_stage.sla_days`;
  - `slaDueAt`, `isOverdue`, `overdueDays` — цілі доби за Києвом, `null`, якщо не прострочено;
  - `daysOnStage` — цілі доби за Києвом від `stageEnteredAt`;
  - `transitionId`;
  - `letter` — `{ requested, status }`, де `status` — `queued`, `toggle_off`, `no_template`, `no_email` або
    `not_requested`. Прототип v3 показує перехід і лист двома окремими подіями стрічки, тож інтерфейс має знати, чи
    лист справді поставлено в чергу.

  «Прострочено» рахує сервер у момент відповіді, а не клієнт за своїм годинником.
- **SLA «з налаштувань».** Джерело — довідник `pipeline_stage.sla_days`. Це налаштування етапу, як вимагає БВ-10.
  `sla_due_at` фіксується при вході на етап, тож зміна довідника діє на наступні переходи й не переписує поточні строки.
  Календарні чи робочі дні — Q-112, у зрізі календарні.
- **Інші найми кандидата не змінюються.** Тест: два найми одного кандидата, перехід одного не змінює `version`,
  `stage` і `slaDueAt` другого.
- **Дошка** (`getVacancyBoard`): `BoardCardDto` отримує `number`, `version`, `daysOnStage` і `overdueDays`.
  Перетягування й кнопка «Змінити етап» шлють той самий `moveApplication` з `version` картки. Після 409 інтерфейс
  повертає картку на старий етап.
- **Карта найму** (`getApplication`) теж отримує `version`.

### Номери записів

Прототип показує «ID найму» на картках і шукає за ID. UUID для цього задовгий, тому додаємо номери:

- `candidate.number` — `bigint`, послідовність `recruit.candidate_number`, унікальний;
- `application.number` — послідовність `recruit.application_number`.

Міграція заповнює наявні рядки в порядку `created_at, id`. Шаблон `HasSequence` як у `hr_request.number`.

- Префікси показу (`К-`, `Н-`) — справа фронтенду. API віддає число, а пошук приймає і число, і префікс (кирилицею,
  латиницею чи `#`). Формат — Q-116.
- В URL лишається UUID (`/recruiting/candidates/{id}`). Номер не замінює id: його можна перебрати, а UUID v7 —
  практично ні. Обидва ведуть на однаковий 404 для чужого запису.

### Журнал доступу перед даними (fail-closed)

**Правило.** Ендпоінт, що віддає чутливі дані (SDR-0001: військовий облік, нотатки й ім'я клієнта психолога), робить
кроки в такому порядку:

1. перевірка прав і області (інакше 404);
2. **збереження** рядка журналу доступу (`IAccessLog` чи `PsychAccessLogger.Write`) з `await`;
3. лише потім розшифрування й побудова DTO з чутливими полями;
4. відповідь з `Cache-Control: no-store`.

Якщо крок 2 кинув виключення, відповідь не містить жодного поля даних.

- **Однакова транзакція не потрібна.** Читання нічого не змінює в даних. Гарантія — порядок: спершу коміт журналу,
  потім дані. Якщо журнал записано, а відповідь не дійшла (обрив), у журналі є зайвий перегляд. Це безпечний бік.
  Psychology вже пише журнал у тому самому `PsychDbContext`, а HR Admin — через окремий `AuditDbContext`. Обидва варіанти
  відповідають правилу.
- **Код помилки.**
  - `AccessLog.RecordMany` (Audit) перехоплює `DbUpdateException`, `NpgsqlException` і `TimeoutException` і кидає
    `AppException("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.",
    503)`.
  - `PsychAccessLogger.Write` робить так само.

  Інтерфейс показує закриту секцію з повтором (v3: «при помилці журналу закрита секція лишається закритою»).
- **Військовий облік** (`getMilitaryRecord`). Порядок у `MilitaryViews.Card` уже правильний. Змінюється лише код
  помилки, плюс тест. Списки військового обліку теж пишуть журнал до відповіді. Склад полів списку (v3: «тільки тип
  документа й строки») — окреме рішення HR Admin, у зріз не входить.
- **Нотатки консультації** (`readPsychConsultationNotes`) — уже правильно. Код помилки й тест.
- **Ім'я клієнта психолога.** Зміни Psychology, за тоглом `psych.names-on-demand` (вимкнено; у Local вмикає LocalSeeder):
  - **код клієнта:** `psych.client.code` — `bigint` з послідовністю `psych.client_code`, заповнюється міграцією;
    `ClientView.Code` (показ `П-0042`). Код не несе ПД і не зв'язується з особою без ключа модуля;
  - **з тоглом:** `ClientView.FullName`, `ConsultationListItemDto.ClientName`, `ScheduleBookingDto.ClientName` і
    `getPsychClientHistory` віддають `null`, а інтерфейс показує код. Посада й підрозділ знімка Org теж `null`: разом
    вони впізнають людину;
  - **`POST /api/v1/psych/clients/{id}/name/read`** (`readPsychClientName`): `{ fullName, enterprise, department,
    position }`. Відкрити може психолог, у якого з клієнтом є запис чи консультація, і головний психолог. Іншим — 404.
    Рядок `psych.access_log`: дія `view_name` (нова константа `AccessActions.ViewName` у Psychology), `entity_type =
    client`. Журнал зберігається до розшифрування `name_protected`. POST, бо дія має побічний ефект (журнал) і не
    кешується;
  - хто саме може розкривати ім'я — Q-115;
  - **без тогла** — поведінка як зараз. Фронтенд вмикає тогл, коли перейде на коди. Це дозволяє випустити бекенд
    першим.

### Однаковий 404 і ID в URL

- Кожен запис доступний за `/{id:guid}`. Не-UUID у маршруті не збігається з шаблоном → 404 маршрутизатора. Його тіло
  ProblemDetails вирівнюємо з `not_found` у `UseStatusCodePages`, щоб воно не відрізнялося від 404 обробника.
- Відсутній і чужий запис дають той самий `NotFoundException` з тим самим кодом (`candidate_not_found`,
  `application_not_found`, `vacancy_not_found`, `view_not_found`). Перевірка прав іде **до** будь-якої перевірки стану
  (`application_not_active`, `vacancy_closed`), щоб 409 не виказав існування чужого запису.
- Валідація тіла (400) не залежить від запису і нічого про нього не каже.
- Відомі винятки, свідомо прийняті раніше: 409 `candidate_possible_duplicate` і `applyCandidateByContact` (TDD
  зрізу 1, «Зміни після рев'ю»). Вони кажуть «щось із такими контактами є», але не дають ні id, ні підрозділу.
- Група `/api/v1/recruiting` отримує `Cache-Control: no-store`, як HR Admin і Psychology.

### Дані (міграції)

| Модуль, міграція | Що |
|---|---|
| Platform `IdempotencyKeys` | `platform.idempotency_key` (див. вище) |
| Recruiting `CandidateSearch` (PR 1) | `candidate.number`, `application.number` (послідовності, заповнення, унікальні індекси); `recruit.saved_view`; індекси пошуку (нижче) |
| Recruiting `BulkOperations` (PR 2) | `recruit.bulk_operation`; `stage_transition.bulk_operation_id`, `application.bulk_operation_id` (nullable, FK `restrict`) |
| Psychology `ClientCode` (PR 2) | `psych.client.code` з послідовністю, заповнення, унікальний індекс |
| Settings (PR 1 і PR 2) | тогли й налаштування з таблиці нижче, `on conflict do nothing` |

**Індекси пошуку** (`CandidateSearch`):

- `ix_candidate_identity_contact_trgm` — GIN `value gin_trgm_ops` `where kind in ('email', 'phone')`. Пошук за частиною
  телефону й email. Для ПІБ індекс `ix_candidate_identity_name_trgm` уже є;
- `ix_candidate_live_id` — `(id desc) where merged_into_id is null`. Сортування за замовчуванням;
- `ix_candidate_live_name` — `(full_name collate "uk-UA-x-icu", id) where merged_into_id is null`;
- `ix_candidate_live_number` — `(number) where merged_into_id is null`;
- `ix_application_candidate_active` — `(candidate_id, sla_due_at) where status = 'Active'`. `nextDueAt`, фільтри рівня
  найму;
- `ix_application_department_candidate` — `(department_id, candidate_id)`. Область видимості;
- `ix_application_recruiter` — `(recruiter_id) where status = 'Active'`.

Нічого не видаляємо. Фільтр `ILIKE` по `candidate.full_name` прибираємо з пошуку: ключі ПІБ у `candidate_identity`
покривають і повні, і переставлені форми.

### Ендпоінти й назви OpenAPI

Усі під `/api/v1`, тогл модуля, `.RequirePermission`. Назви операцій — camelCase, як наявні (`listCandidates`,
`moveApplication`).

| Метод і шлях | `operationId` | Дозвіл | Тогл | PR |
|---|---|---|---|---|
| `POST /recruiting/candidates/search` | `searchCandidates` | `recruiting.candidate.read` | `recruiting.candidates` | 1 |
| `GET /recruiting/candidates` | `listCandidates` (deprecated) | те саме | те саме | — |
| `POST /recruiting/candidates` | `createCandidate` (+ `Idempotency-Key`, коди 409) | `recruiting.candidate.write` | те саме | 1 |
| `GET /recruiting/candidate-views?counts=` | `listCandidateViews` | `recruiting.candidate.read` | те саме | 1 |
| `POST /recruiting/candidate-views` | `createCandidateView` | те саме | те саме | 1 |
| `PUT /recruiting/candidate-views/{id}` | `updateCandidateView` | те саме | те саме | 1 |
| `DELETE /recruiting/candidate-views/{id}` | `deleteCandidateView` | те саме | те саме | 1 |
| `POST /recruiting/candidate-views/{id}/copy` | `copyCandidateView` | те саме | те саме | 1 |
| `POST /recruiting/candidates/bulk` | `runCandidateBulkAction` (`Idempotency-Key` обов'язковий) | за дією | `recruiting.candidates` + `recruiting.bulk` | 2 |
| `GET /recruiting/bulk-operations/{id}` | `getCandidateBulkOperation` (підсумок без `items`) | автор операції або `audit.read.all` | те саме | 2 |
| `POST /recruiting/applications/{id}/move` | `moveApplication` (+ `version`, нові поля) | `recruiting.application.move` | `recruiting.candidates` | 2 |
| `GET /recruiting/vacancies/{id}/board` | `getVacancyBoard` (+ `number`, `version`) | `recruiting.candidate.read` | те саме | 2 |
| `GET /recruiting/applications/{id}` | `getApplication` (+ `version`) | те саме | те саме | 2 |
| `GET /military/records/{id}` | `getMilitaryRecord` (+ 503 `access_log_unavailable`) | `hradmin.military.read` (без змін) | без змін | 2 |
| `POST /psych/consultations/{id}/notes/read` | `readPsychConsultationNotes` (+ 503) | без змін | `psych` | 2 |
| `POST /psych/clients/{id}/name/read` | `readPsychClientName` | психолог служби (`PsychGate`) | `psych` + `psych.names-on-demand` | 2 |

**Схеми** (імена в `openapi/hrm.json`):

- пошук: `CandidateSearchRequest`, `CandidateFilter`, `DateRangeFilter`, `CandidateSort`, `CandidateSearchResult`,
  `CandidateRowDto`, `PrimaryApplicationDto`, `FacetDto`, `FacetOptionDto`;
- види: `CandidateViewDto`, `CandidateViewRequest`;
- масові дії: `CandidateBulkRequest`, `BulkSelection`, `BulkParams`, `BulkResultDto`, `BulkItemResultDto`;
- найм: `ApplicationDto` (розширено), `LetterStatusDto`, `BoardCardDto` (розширено);
- Psychology: `PsychClientNameDto`.

Коди помилок (`code` у ProblemDetails) перелічені в описі кожної операції:

`candidate_exists`, `candidate_possible_duplicate`, `idempotency_key_required`, `idempotency_key_invalid`,
`idempotency_key_reused`, `idempotency_in_progress`, `search_too_short`, `cursor_invalid`, `selection_changed`,
`bulk_too_large`, `views_limit`, `view_read_only`, `application_version_conflict`, `access_log_unavailable`.

`openapi/hrm.json` комітиться в тому самому PR, що й зміна API (`src/backend/CLAUDE.md`).

### Права

Нових дозволів немає, усе на наявних:

- пошук, фасети й види — `recruiting.candidate.read`. Вид завжди особистий, область рахується для того, хто дивиться;
- створення — `recruiting.candidate.write`;
- масова дія — дозвіл одиничної дії, перевіряється на кожному записі: `add_to_vacancy` →
  `recruiting.candidate.write`, `move_stage` → `recruiting.application.move`. Ендпоінт вимагає
  `recruiting.candidate.read`, а дозвіл дії перевіряє обробник (403 `forbidden` до будь-якої обробки);
- Psychology і HR Admin — без змін.

### Тогли й налаштування (ADR-0006)

| Ключ | Тип | За замовчуванням | Навіщо |
|---|---|---|---|
| `recruiting.bulk` | тогл | вимкнено (Local — увімкнено) | Масові дії: ризикована операція, вмикаємо після перевірки на стенді |
| `psych.names-on-demand` | тогл | вимкнено (Local — увімкнено) | Ім'я клієнта лише окремою дією. Вмикається разом з фронтендом v3 |
| `recruiting.bulk-max` | налаштування | 500 | Ліміт записів масової дії |
| `recruiting.facet-options-max` | налаштування | 50 | Варіантів у фасеті |
| `recruiting.views-max-per-user` | налаштування | 30 | Особистих видів |
| `recruiting.search-max-limit` | налаштування | 100 | Максимальний `limit` |
| `platform.idempotency-ttl-hours` | налаштування | 24 | Строк зберігання ключів |

Пошук, види й ідемпотентність окремих тоглів не мають: вони розширюють `recruiting.candidates`.

## Розглянуті підходи

| Підхід | Чому ні |
|---|---|
| Фільтри в query string (`GET /candidates?stage=…&q=…`) | Пошуковий текст (ПІБ, email, телефон) у URL і журналах. Масиви й відносні періоди без типів в OpenAPI |
| Загальний DSL фільтра (`{field, op, value}`) | Не перевіряється статично. Відкриває фільтрацію за полями, які не мали б бути фільтрами (наприклад, `email like`). Типізований `CandidateFilter` достатній для v3 |
| Offset-сторінки з номерами | Нестабільні при вставках, дорогі на глибоких сторінках. Суперечать RFC. Перехід на N-ту сторінку v3 не вимагає |
| Наближена кількість (`pg_class.reltuples`, `EXPLAIN`) | Не враховує область і фільтри. На 10⁴ рядків точний `count` дешевий |
| Elasticsearch/OpenSearch для пошуку | Зайва інфраструктура на 10⁴–10⁵ кандидатів. Відкинуто ще в зрізі 1. `pg_trgm` покриває підрядки ПІБ, email і телефону |
| Колонка `tsvector` з повнотекстовим пошуком | Морфологія не допомагає з іменами й номерами. Транслітерація вже в ключах `candidate_identity` |
| Денормалізовані `next_due_at`, `stage_codes` у `candidate` | Агрегат по всіх наймах розкрив би найми з чужих підрозділів у сортуванні й фасетах |
| Види в `localStorage` фронтенду | Не переносяться між браузерами, лічильників на сервері не порахувати |
| Види в Platform одразу | Перевірка фільтра — знання Recruiting. Другого споживача ще немає (див. «Збережені види») |
| Масова дія фоновою джобою з прогресом | Див. «Чому синхронно». Відкладено до Q-114 |
| Масова дія однією транзакцією «все або нічого» | Один закритий найм зупинив би дію над сотнями. v3 вимагає часткового успіху з повтором невдалих |
| Ідемпотентність лише в Recruiting (своя таблиця) | Ключ потрібен і масовим діям, і майбутнім формам (запити HR, анкети). Один механізм з одним тестом краще ніж кілька. Див. ADR-0019 |
| Ідемпотентність без збереження відповіді (лише «ключ уже бачили» → 409) | Повтор після обриву мережі мав би отримати той самий успіх, а не помилку |
| `If-Match`/`ETag` для версії найму | Див. «Етап найму» |
| Журнал доступу в тій самій транзакції, що й читання даних | Для HR Admin це потребувало б спільного з'єднання `AuditDbContext` і `HrAdminDbContext`. Порядок «спершу коміт журналу» дає ту саму гарантію простіше |
| 207 Multi-Status для масової дії | Погано підтримується згенерованим клієнтом. Ознака успіху є в кожному рядку |

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **TDD зрізу 1:** «Створення кандидата не розкриває, чи є він у чужій області: 409 `candidate_possible_duplicate`
  без даних». Залишається для чужих. Для видимих тепер окремий `candidate_exists` з id. Видимий запис користувач і так
  може відкрити, тож нового розкриття немає.
- **RFC, розділ 5:** «`pg_trgm` + `unaccent`». `unaccent` не потрібен, нормалізація в коді (`CandidateNormalizer`).
- **SLA «з налаштувань».** Джерело — довідник етапів, а не модуль Settings. Окреме налаштування продублювало б довідник.
  Редагування довідника в інтерфейсі в цей зріз не входить.
- **Прототип v3, «Вибрати всі N результатів».** Сервер приймає вибірку за фільтром до 500 записів, а не будь-яку N
  (Q-114).

## Відхилення в реалізації PR 1

Записано 2026-12-10 після реалізації. Поведінка для користувача не змінилась, відрізняється розміщення й дрібниці.

- **`.WithIdempotency` у `Hrm.Platform`** (простір імен `Hrm.Platform.Idempotency`), а не в `Hrm.Platform.Web`: модулі посилаються
  лише на `Hrm.Platform*`, а фільтр потрібен ендпоінтам модулів. Сховище, джоба очищення й міграція теж у `Hrm.Platform`.
- **Колонки `platform.idempotency_key`.** `locked_until` допускає null (завершений ключ не має броні), окремої колонки
  типу вмісту немає: тіло зберігається як є, тип виводиться зі статусу. Тіло 409/422 пише той самий
  `IProblemDetailsService`, що й обробник винятків, тож повтор віддає ті самі байти. `Retry-After` для
  `idempotency_in_progress` задає `AppException.RetryAfterSeconds`.
- **Джоба `platform-idempotency-purge`** без тогла: це службове очищення, вимкнення лише накопичувало б прострочені ключі.
  Cron `20 * * * *`.
- **Рядок пошуку з 5–7 цифр** шукає і за номером, і за телефоном (`#` чи `К-`/`Н-` звужують до номера). Початковий
  національний `0` у цифрах телефону відкидається (`050…` знаходить `38050…`).
- **Колація `uk-UA-x-icu`.** Міграція створює її в схемі `public`, якщо її немає, замість повернення до `und-x-icu`.
- **Нові коди помилок видів.** `view_name_exists` (409) для повтору назви; `view_read_only` (409) для системного виду.
- **`CandidateDto.number`.** Додано номер кандидата й до відповіді створення та картки, не лише до рядка списку.
- **Фасети** впорядковані за кількістю за спаданням; обране значення з нульовою кількістю лишається в списку.
- **`sortOrder` видів.** Системні займають перші позиції, особисті зсунуті на кількість системних.
- **Маршрутизатор.** Тіло 404 маршрутизатора (не-UUID у `{id:guid}`) вирівняно з обробником: `code: not_found`, `status: 404`.
  Заголовок `no-store` для таких відповідей не ставиться, бо маршрут не збігся й група Recruiting не виконується.
- **`GET /recruiting/candidates`** позначено `deprecated` в OpenAPI (перехідний засіб `Obsolete` у метаданих + трансформер
  операцій у `AddOpenApi`), поведінку не змінено.
- **Продуктивність (2026-12-10, локальний Docker, 10 000 кандидатів, 30 000 наймів).** p95 для рекрутера з областю одного
  підрозділу / для області «все», мс: 1 — 170 / 113; 2 — 51 / 43; 3 — 39 / 13; 4 — 21 / 11; 5 (`nextDueAt`) — 72 / 28;
  5 (`fullName`) — 19 / 11; 6 (10 видів) — 159 / 81. Межі 500 мс і 1 с із запасом.

## Відхилення в реалізації PR 2

Записано 2026-12-10 після реалізації. Зміни контракту для фронтенду позначено **API**.

- **Кадровий резерв раніше не існував** (Q-117). Змодельовано мінімально: `recruit.candidate.reserve_since` (позначка й час входу) і
  журнал `recruit.reserve_entry` (кандидат, дія `added`/`applications_closed`, режим, кількість закритих наймів, `bulk_operation_id`).
  **API:** рядок списку й картка кандидата віддають `reserveSince`.
  Допис 2026-12-22 (Q-120, робоче рішення Claude): вихід — `POST …/candidates/{id}/reserve/leave` і масова дія `leave_reserve` з необов'язковою
  причиною (її бачить лише той, хто має `recruiting.candidate.write`); фільтр `inReserve`, системний вид «Резерв», `reserveDays`. Права ті самі, що й на внесення.
  Позначка колишнього працівника (Q-72) — `GET …/candidates/{id}/former-employee`, тогл `recruiting.former-employee`: збіг лише за email, бо телефону
  в Org немає; посилання на справу звільнення дає порт `IExitCaseLinks`, який реалізує Onboarding.
- **Масова дія «у резерв»** `move_to_reserve` з обов'язковим `params.reserveMode`: `close_applications` або `keep_applications`.
  Режиму за замовчуванням немає, відсутній чи невідомий режим — 400. `close_applications` знімає (`withdrawn`, причина «Кандидата
  переведено в кадровий резерв») лише видимі користувачу активні найми, які він має право рухати; решту не чіпає й не лічить (Q-121).
  У результаті по кандидату — `closedApplications`; повторний вхід у резерв дає `ok` з кодом `already_in_reserve`.
- **Таблиця `recruit.bulk_operation`** замість поля `at` використовує `created_at`/`created_by` сутності, додає `by_user_id`, `has_query`
  (чи був пошуковий рядок; сам рядок `q`, коментар і причина відмови не зберігаються), `params` без коментаря й причини. Найми й
  переходи мають `bulk_operation_id`. Міграція `BulkOperations`.
- **API:** `POST /recruiting/candidates/bulk` (`runCandidateBulkAction`; `Idempotency-Key` обов'язковий; тогли `recruiting.candidates`
  і `recruiting.bulk`), `GET /recruiting/bulk-operations/{id}` (`getCandidateBulkOperation`; автор або `audit.read.all`, інакше 404 як для
  неіснуючої). Ліміт — налаштування `recruiting.bulk-max` (500): 422 `bulk_too_large` з `total`; вибір за умовою з `expectedTotal`, що не
  збігся, — 409 `selection_changed` з `total`, нічого не змінюється. Помилка по кандидату — рядок результату (`not_found` однаковий для
  чужого й неіснуючого, `application_exists`, `application_not_found`, `application_not_active`, `concurrent_update` тощо), інші
  записи обробляються далі; кожен запис — окрема транзакція.
- **API:** `moveApplication` приймає `version`; застаріла версія — 409 `application_version_conflict` з `currentStage`,
  `currentStageName`, `currentStatus`, `version`, `changedById`, `changedByName`, `changedAt` (Q-123; після рев'ю `version` — це `stage_version`, а `changedByName` прибрано, див. «Зміни після рев'ю PR 2»). Без `version` поведінка стара
  (повтор при конкуренції). Відповідь і картка найму: `number`, `version`, `slaDays`, `overdueDays`, `daysOnStage`, `transitionId`,
  `letter { requested, status }` (`queued`, `toggle_off`, `no_template`, `no_email`, `not_requested`). Картка дошки: `number`,
  `version`, `daysOnStage`, `overdueDays`.
- **SLA за календарними днями Києва.** `daysOnStage` і `overdueDays` — різниця київських календарних дат; прострочення в межах тієї ж
  київської доби дає `0`, без прострочення — `null`.
- **Журнал доступу fail-closed.** Збій запису в `audit.access_log` і `psych.access_log` дає 503 `access_log_unavailable` без даних.
  Картка військового обліку пише журнал до розшифрування; психологія — до розшифрування імен і нотаток (картка, список, розклад,
  історія, нотатки). Рядок журналу комітиться до розшифрування; спільна транзакція з читанням не потрібна, бо читання нічого не
  змінює (виправлено після рев'ю PR 2, п. 9).
- **Психологія.** Тогл `psych.names-on-demand` (вимкнений): імена клієнтів приховані, віддається `code`/`clientCode` (послідовність
  `psych.client_code`, міграція `ClientCode` заповнює наявних). Ім'я — окремий `POST /psych/clients/{id}/name/read`
  (`readPsychClientName`) із записом `view_name` до розшифрування; доступ має психолог зі зв'язком із клієнтом і головний, решта — 404.
  З тоглом список і розклад — лише власні, чужа картка за посиланням і історія — 404 (головний — виняток); назва підприємства
  лишається видимою (Q-122). **API:** `fullName`/`clientName` у `ClientView`, `ConsultationListItemDto`, `ScheduleBookingDto` стали
  nullable.
- **Тогли й налаштування.** Міграція Settings `BulkAndNamesToggles`: тогли `recruiting.bulk`, `psych.names-on-demand` (вимкнені, у
  Local вмикає сидер) і налаштування `recruiting.bulk-max`. У тестовому харнесі `psych.names-on-demand` не входить до
  `EnableAllToggles` (як `portal.auto-send`).
- **Тести.** Архітектурний тест заборонених викликів тепер розгортає асинхронні кореневі методи (стейт-машини) через
  `Implementations`.

## Зміни після рев'ю PR 1

Записано 2026-12-10. Зміни контракту для фронтенду позначено **API**.

| № | Що знайшло рев'ю | Що змінено |
|---|---|---|
| 1 | Клієнт обірвав з'єднання після коміту обробника: побудова відповіді падала з `OperationCanceledException`, фільтр знімав бронь, і повтор з тим самим ключем отримував 409 `candidate_exists` (і зберігав його на добу) | Фільтр ідемпотентності підміняє токен скасування обробника (аргумент і `HttpContext.RequestAborted`) на токен зупинки застосунку: обрив з'єднання обробник не перериває, відповідь зберігається, повтор отримує 201 з `Idempotency-Replayed: true`. Скасування, яке все ж дійшло до обробника, бронь не знімає: її забирає повтор після `locked_until` (ADR-0019, п. 4). `createCandidate` будує картку після коміту без токена запиту. Тест: обрив у момент побудови картки → ключ `completed` → повтор 201, кандидат один |
| 2 | Область «своє»: фільтр `vacancyIds` і підписи фасета брали лише вакансії підрозділів, тож вакансія власного найму в чужому підрозділі відкидалась | Вакансії пошуку = вакансії підрозділів дозволу + вакансії видимих наймів (для «свого» — власних). Тест на рекрутера з областю «своє» |
| 3 | Немає бюджету часу на `total` і фасети; keyset розписаний через `OR`; лічильники видів без загального бюджету | **API:** `total` (1 с) і `facets` (2 с разом) рахуються у власній транзакції з `statement_timeout` = залишок бюджету перед кожним оператором; не вклались — поле `null`, `totalTimedOut`/`facetsTimedOut: true`, рядки сторінки є завжди. Лічильники видів: 300 мс на вид і 2 с на всі; після вичерпання решта видів — `countTimedOut: true` без запиту. Курсор за `number` і `fullName` — порівняння рядкових значень `(поле, id) > (v, id)`, у плані це `Index Cond` на `ix_candidate_live_name`. Бюджети — `SearchBudgets` (DI, тести підміняють) |
| 4 | Ключі агента в одному просторі `agent:<clientId>` для задач різних користувачів | Виконавець агента — `agent:<clientId>:task:<aiTaskId>` |
| 5 | `\d` у розборі номера збігається з цифрами інших письмен (500 замість 400); курсор з нечисловим номером — 500; дата курсора зі зсувом — 500 (Npgsql приймає лише UTC) | `[0-9]`; значення курсора розбирає `CandidateCursor` (`TryParse` → 400 `cursor_invalid`, дата → `ToUniversalTime`) |
| 6 | `sort.dir` обов'язковий у схемі, а без нього сервер мовчки брав `asc` | **API:** `dir` необов'язковий: `createdAt` і `number` — `desc`, `fullName` і `nextDueAt` — `asc`. Види зберігають і віддають явний напрям |
| 7 | Фасет рекрутера підписував ім'ям будь-який id з фільтра (перелік користувачів) | Підпис — лише рекрутерам видимих наймів і самому користувачу; інший вибраний id у фасет не потрапляє (як невидима вакансія) |
| 8 | Гонка створення й копії видів (ліміт, `sort_order`, вид за замовчуванням); обрізання назви копії після перевірки унікальності; унікальність назви в БД з урахуванням регістру | `pg_advisory_xact_lock` на власника в створенні, зміні й копії; обрізається основа назви копії, суфікс «(копія) N» лишається; міграція `SavedViewNameIgnoreCase`: індекс `ux_saved_view_owner_list_lower_name` на `(owner_user_id, list_key, lower(name))`, порушення → 409 `view_name_exists` |
| 9 | Лічильник виду ловив `QueryCanceled` і при скасуванні запиту клієнтом | Скасування запиту летить далі; таймаутом вважається лише `57014` без скасованого токена |
| 10 | Наслідки міграцій для експлуатації | Див. «Розгортання і відкат» |
| 11 | Тести | Архітектурний тест справді виконує конвеєр ендпоінтів пошуку й видів і перевіряє `Cache-Control: no-store`; пошук чужого кандидата перевіряє й номер; гонка створення відтворюється детерміновано (незакомічена вставка конкурента, запит чекає на індексі); тест продуктивності знімає `EXPLAIN (ANALYZE, BUFFERS)` із SQL, який згенерував EF (подія діагностики `CommandExecuted`), передає `dir` і прибирає свої види |
| v4-a | Прототип v4: прив'язка до вакансії — окремий запит після `createCandidate`, і повторюється лише вона | **API:** `.WithIdempotency(required: false)` на `applyCandidate` і `applyCandidateByContact` (заголовок `Idempotency-Key` в OpenAPI). Природний захист — унікальний індекс `(candidate_id, vacancy_id)`: 409 `application_exists`, другого найму й листа немає. Вакансія «продовжити за контактом» — у шляху, тож обов'язкова |
| v4-b | Прототип v4: `phones[]`, `consentGivenOn`, порожнє місто | Уже було: до 5 телефонів, дата згоди обов'язкова, порожнє місто зберігається як `null`. Додано інтеграційний тест |

**Продуктивність після змін** (2026-12-10, локальний Docker, 10 000 кандидатів, 30 000 наймів), p95 для рекрутера з областю одного
підрозділу / для області «все», мс: 1 — 194 / 178; 2 — 61 / 46; 3 — 28 / 20; 4 — 15 / 18; 5 (`nextDueAt`) — 54 / 41; 5 (`fullName`) —
15 / 11; 6 (10 видів) — 118 / 72. Межі 500 мс і 1 с із запасом.

## Зміни після рев'ю PR 2

Записано 2026-12-11. Зміни контракту для фронтенду позначено **API**; повний перелік — нижче таблиці.

| № | Що знайшло рев'ю | Що змінено |
|---|---|---|
| 1 | `version` найму — це `xmin`. Його міняє будь-який запис рядка: денна задача SLA (`sla_notified_at`), short list, AI-оцінка, `Touch`. Картка, відкрита до такого запису, отримувала хибний 409 `application_version_conflict` | Нова колонка `recruit.application.stage_version` (міграція `ApplicationStageVersion`, наявні найми — кількість переходів). Росте лише в `MoveTo` і `Withdraw` (перехід, найм, відмова, зняття при закритті вакансії й при переведенні в резерв). **API:** `version` у `ApplicationDto`, `BoardCardDto` і `primaryApplication` — це `stage_version`, ціле `int32` (було `uint32`). `xmin` лишився токеном конкурентності рядка: справжня гонка (два запити з тією самою версією) дає програвшому 409 через `DbUpdateConcurrencyException`. `changedById`/`changedAt` у 409 — з останнього `stage_transition`, а не з `updated_by` рядка. Тести: задача SLA й short list після читання версії не дають 409; детермінована гонка двох переходів |
| 2 | `expectedTotal` звірявся з `count`, а id читались окремим запитом: між ними вибірка могла змінитись, і дія зачепила б кандидата, якого користувач не бачив | Підрахунок і читання id — одна транзакція `REPEATABLE READ` (один знімок) |
| 3 | `excludeIds` без межі; виключення віднімались у пам'яті після читання всіх id вибірки | `excludeIds` — до 500 (`BulkRequestRules`, 400 `selection.excludeIds`). Виключення — у SQL (`not in`) перед лімітом; id читаються не більше `bulk-max + 1`. `expectedTotal` — як і раніше повна кількість за умовою (без виключень) |
| 4 | З `psych.names-on-demand` головний психолог у списку консультацій бачив лише свої, хоча за посиланням, у розкладі й історії бачить усе (Q-122) | Обмеження «лише власні» в списку — для звичайного психолога; головний бачить усі, імена однаково приховані. Тест |
| 5 | Конфлікт рядка вакансії (паралельний найм) при переході з `version` давав одразу 409 `concurrent_update` | Конфлікт `xmin`, після якого `stage_version` той самий, повторюється один раз (див. п. 1) |
| 6 | `daysOnStage` і `slaDays` віддавались і для закритого найму, по-різному в картці, дошці й відповіді переходу | **API:** `slaDays`, `daysOnStage`, `overdueDays` — лише для `status = active`, інакше `null`; `daysOnStage` став nullable. Однаково в карті найму, на дошці й у відповіді `moveApplication` (спільний `Sla.Of`) |
| 7 | `changedByName` у розширеннях 409 порушує правило платформи: розширення ProblemDetails несуть лише id, коди й числа (`AppException.Extensions`) | **API:** `changedByName` прибрано; інтерфейс показує ім'я за `changedById` (довідник користувачів). Q-123 закрито цим рішенням |
| 8 | Масова дія на 500 записів з текстом у кожному рядку може перевищити 256 КБ, і `Idempotency-Key` не зберігає відповідь (повтор виконав би дію вдруге, хоч і без шкоди) | `recruiting.bulk-max` обрізається до 500 при читанні (ендпоінта зміни налаштувань немає, тож валідувати ніде). **API:** `items[].message` прибрано; тексти — один раз на код у `messages: {code: текст}` (без `ok`). Тест: 500 рядків з помилкою зберігаються, повтор віддає ті самі байти |
| 9 | TDD і коментар у `Schedule.cs` казали «журнал тією ж транзакцією», а гарантія — коміт журналу до розшифрування | Формулювання виправлено: рядок журналу комітиться до розшифрування, окрема транзакція з читанням не потрібна |
| 10 | Тести | Перехід із листом перевіряє `stage_transition.letter_sent` і `notify.email_outbox`; переходи без листа (`no_email`, `no_template`, `toggle_off`) — що прапорець знятий і листа в черзі немає. Fail-closed для списку консультацій, розкладу й історії клієнта. Головний психолог під тоглом. Хибний 409 після задачі SLA. Ліміт `excludeIds` (модульний), виключення в SQL і обрізання `bulk-max` (інтеграційні) |

**Зміни API для фронтенду (після рев'ю PR 2):**

1. `version` найму (`ApplicationDto.version`, `BoardCardDto.version`, `PrimaryApplicationDto.version`, тіло `moveApplication`) —
   ціле `int32` (версія етапу), а не `uint32` (`xmin`). Значення змінюється лише при зміні етапу чи статусу; після short list чи
   позначки SLA картку перечитувати не треба. Старі значення (`xmin`) недійсні — після розгортання дошку й картку перечитати.
2. 409 `application_version_conflict`: поля `currentStage`, `currentStageName`, `currentStatus`, `version`, `changedById`,
   `changedAt`. `changedByName` більше немає — ім'я за `changedById`.
3. 409 `concurrent_update` при переході з `version` тепер лише після повтору: рядок двічі поспіль змінили паралельно без зміни
   етапу. Дія — повторити.
4. `ApplicationDto.slaDays`, `ApplicationDto.daysOnStage`, `BoardCardDto.daysOnStage` — `null` для закритого найму (`hired`,
   `rejected`, `withdrawn`); `daysOnStage` у схемі nullable.
5. `runCandidateBulkAction`: у `items[]` немає `message`; тексти — у `messages` (`{"not_found": "Кандидата не знайдено.", …}`).
   `selection.excludeIds` — до 500 id (інакше 400). Ліміт — не більше 500 за будь-якого налаштування.

## Розподіл на PR

Зріз великий. Ділимо на два незалежні PR, кожен з `openapi/hrm.json`, тестами й `./build.sh verify`:

**PR 1 — «Пошук і створення».**

- ADR-0019;
- `platform.idempotency_key`, фільтр `.WithIdempotency`, джоба очищення;
- номери кандидата й найму, індекси;
- `searchCandidates` (фільтри, `q`, сортування, keyset, `total`, фасети);
- `recruit.saved_view` і CRUD видів з лічильниками;
- `createCandidate` з `candidate_exists` і ключем;
- `no-store` для Recruiting, вирівнювання 404 маршрутизатора;
- тест продуктивності й тест однакового 404 для Recruiting.

**PR 2 — «Дії й чутливі дані».**

- `moveApplication` з версією, SLA-полями й станом листа; `version` і `number` на дошці й карті найму;
- `runCandidateBulkAction` і `recruit.bulk_operation`;
- `access_log_unavailable` (Audit і Psychology);
- код клієнта, `readPsychClientName` і тогл `psych.names-on-demand`;
- тести fail-closed для військового обліку, нотаток та імені.

PR 2 залежить від PR 1 лише через `CandidateFilter` (масова дія за умовою) і `.WithIdempotency`.

## Розгортання і відкат

Local і CI.

- **Міграції лише додають.** Номери заповнюються в тій самій міграції: на 10⁴ рядків це секунди. `CREATE INDEX` у
  міграції без `CONCURRENTLY`, бо продакшн-даних ще немає. Перед першим продом із даними індекси для великих таблиць
  створюємо `CONCURRENTLY` окремим кроком (`deploy/README.md`).
- **ICU-колація.** Офіційні образи PostgreSQL 16 і Azure Flexible Server мають ICU. Міграція перевіряє `pg_collation` і
  в разі відсутності `uk-UA-x-icu` створює її в схемі `public` (див. «Відхилення в реалізації PR 1»).
- **Блокування під час міграцій (для експлуатації).** `CandidateSearch` додає `candidate.number` і `application.number` з
  `DEFAULT nextval(...)`: волатильне значення за замовчуванням змушує PostgreSQL переписати таблицю під `ACCESS EXCLUSIVE`
  (читання й запис таблиці чекають до кінця міграції). Індекси пошуку й `SavedViewNameIgnoreCase` будуються без `CONCURRENTLY`
  і тримають `SHARE` (запис чекає). На поточних обсягах це секунди. Для бази з даними міграцію запускаємо у вікні обслуговування
  або індекси попередньо створюємо `CREATE INDEX CONCURRENTLY` вручну з тими самими іменами.
- **Оновлення ICU.** Порядок `ix_candidate_live_name` залежить від версії бібліотеки ICU. Після оновлення PostgreSQL чи образу ОС
  зі зміною версії ICU (попередження `collation version mismatch`) виконати `REINDEX INDEX CONCURRENTLY recruit.ix_candidate_live_name;`
  і `ALTER COLLATION "uk-UA-x-icu" REFRESH VERSION;` (у схемі, де колація є: `pg_catalog` чи `public`). Без цього keyset за ПІБ може пропускати чи повторювати рядки.
- **Права.** `hrm_app` отримує права на `platform` і `recruit` через `AppRoleGrants` без змін. `psych.client.code` —
  у межах `PsychRoleGrants`.
- **Сумісність контракту.** Нові поля DTO лише додаються. `listCandidates` лишається. `version` у `moveApplication`
  необов'язкова. Ім'я клієнта зникає лише з тоглом. Чинний фронтенд працює без змін.
- **LocalSeeder:**
  - вмикає `recruiting.bulk` і `psych.names-on-demand`;
  - сідить 300 вигаданих кандидатів з наймами на трьох вакансіях у двох підрозділах, щоб у Local були видні фасети,
    сторінки й прострочення.

  Лише вигадані дані.
- **Відкат:**
  - вимкнути `recruiting.bulk` → масова дія 404;
  - вимкнути `psych.names-on-demand` → імена повертаються в списки;
  - пошук і види вимикаються разом з `recruiting.candidates`;
  - таблиці лишаються, видаляти їх не треба.

## Перевірка

- **Юніт:**
  - класифікація `q` (UUID, номер з префіксами `К-`/`K-`/`#`, телефон з `+38 (067)`, email, ПІБ; коротше 3 → помилка);
  - кодування й перевірка курсора, підробка `h` → `cursor_invalid`;
  - відносні періоди на межах київської доби й тижня (`FakeTimeProvider`, 23:59/00:01, перехід на літній час);
  - `daysOnStage` і `overdueDays` на межах доби;
  - HMAC запиту ідемпотентності: порядок полів JSON не змінює хеш, інше тіло — змінює;
  - валідатор `CandidateFilter` і колонок виду.
- **Інтеграційні (Testcontainers):**
  - **Пошук.** Кожен фільтр окремо й разом. Фільтри рівня найму застосовуються до одного найму. Кирилиця знаходить
    латинське написання й навпаки. `067123` знаходить `+380671234567`. Номер і UUID найму знаходять кандидата. Чужа
    вакансія у фільтрі → порожньо, а не 404. Об'єднаних немає.
  - **Сторінки.** Прохід усіх сторінок `nextCursor` дає кожен рядок рівно раз при кожному сортуванні, також із рівними
    значеннями ПІБ і `null` у `nextDueAt`. Вставка кандидата між сторінками не дублює й не губить рядків. `prevCursor`
    повертає попередню сторінку.
  - **Кількість і фасети.** `total` збігається з кількістю рядків усіх сторінок. Лічильник фасета збігається з `total`
    запиту, де вибрано лише цей варіант. Вибраний варіант з нулем повертається. Рекрутер підрозділу А не бачить у
    фасетах вакансій і кандидатів підрозділу Б.
  - **Види.** CRUD. Чужий вид → 404. Системний не змінюється (409), але копіюється. Ліміт 30. `q` не зберігається.
    `counts=true` збігається з пошуком по виду. Застаріла версія → 409.
  - **Створення:**
    - видимий збіг email → 409 `candidate_exists` з id;
    - невидимий → 409 `candidate_possible_duplicate`, і в тілі немає id, номера, ПІБ;
    - змішаний → лише видимий;
    - схожий ПІБ → 201;
    - два паралельні створення → 201 і 409 `candidate_exists` з id першого;
    - повтор з тим самим ключем → 201, той самий id, `Idempotency-Replayed: true`, кандидатів 1;
    - той самий ключ з іншим тілом → 422;
    - паралельний повтор з ключем → 409 `idempotency_in_progress`;
    - прострочена бронь забирається.
  - **Ідемпотентність.** Збережена відповідь у БД — шифр `v1:`, без ПІБ відкритим текстом. Джоба очищення видаляє
    прострочені ключі.
  - **Етап:**
    - правильна версія → 200 з новою версією;
    - застаріла → 409 `application_version_conflict` з поточним етапом, нічого не змінено, листа немає;
    - без версії → як раніше;
    - другий найм того самого кандидата не змінився;
    - `letter.status` для `toggle_off`, `no_email`, `no_template`, `queued`;
    - `slaDueAt` = вхід + `sla_days`.
  - **Масова дія:**
    - 10 id, з них 2 закриті й 1 чужий → `succeeded: 7`, `failed: 3`, чужий і неіснуючий мають той самий `not_found`;
    - за фільтром з невірним `expectedTotal` → 409 `selection_changed`, нічого не змінено;
    - 501 запис → 422;
    - повтор з тим самим ключем → та сама відповідь, без нових переходів;
    - `bulk_operation` і `bulk_operation_id` на переходах;
    - листи для кожного успішного запису один раз;
    - тогл вимкнено → 404.
  - **Fail-closed.** Для `getMilitaryRecord`, `readPsychConsultationNotes` і `readPsychClientName` тест підміняє
    `IAccessLog` чи з'єднання журналу так, що збереження падає. Відповідь 503 `access_log_unavailable`, тіло не містить
    ПІБ, ТЦК, номера бронювання, тексту нотаток (перевірка підрядком вигаданих значень). Рядка журналу немає. Без збою
    рядок журналу з'являється до відповіді (час `occurred_at` ≤ часу відповіді).
  - **Psychology з тоглом.** Список, розклад, картка й історія не містять імені й знімка Org. `readPsychClientName`
    автором → ім'я і `view_name` в `psych.access_log`. Інший психолог без запису → 404, головний → 200.
  - **Однаковий 404.** Для кожного маршруту `GET /api/v1/recruiting/**/{id}`, перелічених з `EndpointDataSource`, і
    для військового обліку й Psychology: запит з випадковим UUID і з id запису чужого підрозділу. Статус, `code`, `title`
    і набір ключів ProblemDetails збігаються, а `no-store` стоїть.
- **Продуктивність** (`Category=Performance`, у звичайному прогоні CI):
  - **Сід.** Параметризований SQL з `generate_series`: 10 000 кандидатів, 30 000 наймів на 40 вакансіях у 4
    підрозділах, ключі `candidate_identity`, приблизно 15 с.
  - **Сценарії** для рекрутера з областю одного підрозділу й для області «все», по 20 повторів після прогріву:
    1. перша сторінка з `total` і фасетами без фільтрів;
    2. фільтр етап + вакансія;
    3. `q` з 3 літер ПІБ;
    4. `q` з 6 цифр телефону;
    5. сортування `nextDueAt` і `fullName` зі сторінкою 20;
    6. `listCandidateViews?counts=true` з 10 видами.
  - **Межі p95:** 500 мс для 1–5 і 1 с для 6. Межі свідомо широкі для спільних раннерів CI. Тест також пише
    `EXPLAIN (ANALYZE, BUFFERS)` у вивід, щоб регресію плану було видно в журналі.
  - **Масова дія** на 500 записів (`add_to_vacancy`) — до 20 с.
- **Архітектурні:**
  - `.WithIdempotency` лише на `POST` і не в Psychology;
  - кожен новий ендпоінт має дозвіл і тогл;
  - у `CandidateSearchRequest`/`BulkSelection` немає полів, що потрапляють у журнали застосунку (`q` позначено
    `[Sensitive]`);
  - немає `ExecuteUpdate`/`ExecuteDelete`;
  - `IdempotencyKey`, `SavedView`, `BulkOperation` поза Psychology;
  - граф модулів без нових ребер.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | 10 000 кандидатів, рекрутер з областю одного підрозділу | `searchCandidates` з `include: [total, facets]` | p95 ≤ 500 мс; `total` і фасети лише з його області |
| 2 | Кандидат з телефоном `+38 (067) 123-45-67` | пошук `067 123` | кандидат знайдений |
| 3 | Кандидат `Олена Ковальчук` | пошук `kovalch` | кандидат знайдений |
| 4 | Список відсортовано за ПІБ, між сторінками додано кандидата | прохід усіх сторінок | кожен рядок рівно раз |
| 5 | Вибрано етап «Скринінг» | фасети | лічильники інших етапів не нульові, «Скринінг» `selected: true` |
| 6 | Особистий вид «Мої прострочені» | `listCandidateViews?counts=true` | `count` дорівнює `total` пошуку з цим видом |
| 7 | Видимий кандидат з `a@x.ua` | `createCandidate` з `A@X.UA` | 409 `candidate_exists`, `existingCandidateId` = його id |
| 8 | Кандидат з `a@x.ua` лише в чужому підрозділі | `createCandidate` з `a@x.ua` | 409 `candidate_possible_duplicate`, у тілі немає id, ПІБ, номера |
| 9 | Створення відправлено двічі з тим самим `Idempotency-Key` | друга відповідь | 201 з тим самим id, `Idempotency-Replayed: true`, кандидат один |
| 10 | Найм відкрито у двох вкладках | друга вкладка міняє етап зі старою `version` | 409 `application_version_conflict`, етап першої вкладки збережено, листа немає |
| 11 | У кандидата два найми | перехід першого | `version`, етап і `slaDueAt` другого не змінились |
| 12 | Вибрано «усі 137 за фільтром», тим часом додано ще кандидата | масова дія з `expectedTotal: 137` | 409 `selection_changed`, `total: 138`, змін немає |
| 13 | 10 вибраних, 3 з них уже на вакансії | `add_to_vacancy` | 200, `succeeded: 7`, `failed: 3` з кодом `application_exists` |
| 14 | Журнал доступу недоступний | `getMilitaryRecord` | 503 `access_log_unavailable`, у тілі немає даних картки |
| 15 | Тогл `psych.names-on-demand` увімкнено | `listPsychConsultations` | імен клієнтів немає, є коди; `readPsychClientName` повертає ім'я і пише `view_name` |
| 16 | Кандидат іншого підрозділу і неіснуючий UUID | `getCandidate` | обидва 404 з однаковим `code`, `title` і набором полів |

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md#api-для-інтерфейсу-найму)):

1. **Q-112.** SLA етапів: календарні чи робочі дні, чи враховувати державні свята й воєнні обмеження, з якого моменту
   рахувати (вхід на етап чи наступний робочий день). Пов'язане з Q-18.
2. **Q-113.** Чи потрібні спільні види (команда рекрутингу, керівник рекрутингу) і хто може змінювати системні.
3. **Q-114.** Які масові дії потрібні рекрутингу (додати на вакансію, перевести, відмовити, лист, призначити
   рекрутера) і скільки записів за раз. Чи достатньо 500 синхронно.
4. **Q-115.** Хто може розкрити ім'я клієнта психолога: лише психолог, що веде клієнта, будь-який психолог служби чи
   головний з причиною. Чи показувати ім'я в розкладі самого психолога.
5. **Q-116.** Формат людських номерів кандидата й найму (`К-1042`, `Н-…`) і чи показувати номер кандидату в листах.
   З PR 2: **Q-120** (вихід із резерву), **Q-121** (найми поза областю при закритті), **Q-122** (межі тогла імен), **Q-123** (ім'я в 409; закрито після рев'ю PR 2: лише `changedById`).
6. Пов'язані: Q-18 (SLA), Q-40 (що рекрутер бачить про психодіагностику), Q-98 (журнал списків військового обліку).

**Технічні ризики.**

- **Фасети на області «все» зі зростанням бази.** На 10⁵ кандидатів шість `count` по CTE можуть вийти за 500 мс.
  План:
  - метрика `recruiting.search.duration` з тегом `include`;
  - за потреби фасети окремим запитом `POST …/search/facets`, щоб перша сторінка не чекала лічильників.
- **Вікно між комітом обробника й `completed` ключа** (ADR-0019) — безпечне лише для ендпоінтів з природним захистом.
  Тримаємо як правило рев'ю й тест на кожен такий ендпоінт.
- **Синхронна масова дія до 15 с** тримає з'єднання БД пулу на весь час. Обробка іде послідовно одним `DbContext`,
  тож забирає одне з'єднання. Ліміт 500 — запобіжник.
- **ICU-колація** може відрізнятися між Local і Azure. Порядок ПІБ — косметика, а не коректність: keyset лишається
  повним завдяки `id`.
- **Розмір зрізу.** Два PR. Якщо PR 2 виявиться великим, зміни Psychology (код клієнта, `readPsychClientName`) ідуть
  третім PR: вони не залежать від Recruiting.

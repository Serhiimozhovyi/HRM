---
type: tdd
title: Розвиток персоналу, зріз 3 — цикл обов'язкового навчання (ТЗ 8) — види й періодичність, річна потреба, навчальні групи, статуси, нагадування, факт, інструктажі, щомісячний звіт, дашборд
project: hrm
status: draft
owners: [Serhii Mozhovyi]
prd:
brd: ../brd-tz8-mandatory-training.md
jira: []
pr: []
created: 2026-12-14
updated: 2026-12-14
---

# Розвиток персоналу, зріз 3: цикл обов'язкового навчання — дизайн

Вимоги — [доповнення до BRD](../brd-tz8-mandatory-training.md), БВ-9 … БВ-22. Будуємо поверх зрізу 1
([learning-assignments.md](learning-assignments.md)): модуль `Development`, схема `develop`, `course`, `completion`,
Notifications, outbox, Hangfire. Нових модулів, бібліотек і ADR не потрібно (ADR-0010, ADR-0012); заходи — частина
Development, як і LMS-порт (ADR-0018).

## Мета і критерій успіху

Інтеграційний сценарій на стенді (аудит §5 п. 5): вид з періодичністю 12 міс → потреба на 2027 за підприємством →
група з учасниками двох підрозділів → нагадування 7 д / 1 д / 1 год → перенесення (повторні нагадування) → факт з
відсутнім і незапланованим учасником → інструктаж начальника зміни → звіт 1-го числа, де «люди» ≠ «участі».

## Як зараз (2026-12-14, `main` fa17c58)

- `Development`: каталог (`course`), призначення, `completion`, нагадування по призначеннях; масове призначення за Org.
- Немає: періодичності, потреби, заходу/групи, циклу статусів заходу, інструктажів, автозвіту, дашборда за ТЗ 8.
- Org не має кластера підприємства. Категорія персоналу й функція є на посаді (`org.position.category`, `org.position.function`, рядки з 1С,
  можуть бути порожні) — перевірено в PR 1. Рішення Q-291 (рішення Сергія, 2026-12-14): кластер і категорію згодом імпортуємо з 1С разом з
  оргструктурою, до того їх веде HR у довіднику HRM (див. «Довідник кластерів і категорій»).
- Notifications доставляє in-app і email через outbox (`Hrm.Platform/Messaging/OutboxMessage.cs`), дедуплікація ключем.

## Не цілі

LMS-обмін для заходів, живий 1С, месенджери, мобільний, рейтинг тренінгу, редагування звіту вручну.

## Рішення

### Дані (схема `develop`, міграція `MandatoryTraining`)

| Таблиця | Ключове |
|---|---|
| `course` (+колонки) | `is_mandatory bool`, `periodicity_months int?` (null — одноразово, 1…120), `default_duration_hours numeric(6,2)?`, охоплення — `coverage_position_ids uuid[]`, `coverage_categories text[]`, `coverage_functions text[]`, `coverage_enterprise_ids uuid[]` (лише id і коди Org; порожньо — усі). PR 1: масиви замість `jsonb`, як `assignment_rule` зрізу 2 — типізовано й без розбору JSON |
| `need_calc` | `id`, `year`, `course_id?` (null — усі), `calculated_at`, `by_user_id`, `status` (`running`, `done`, `failed`) |
| `need_row` | `calc_id`, `course_id`, `enterprise_id`, `people_count`, `covered_count`, `valid_count`. Унікальний `(calc_id, course_id, enterprise_id)` |
| `need_person` | `calc_id`, `course_id`, `person_id`, `enterprise_id`, `department_id`, `valid_until?` — розгортка поіменно |
| `training_event` | `id`, `course_id`, `title?`, `starts_at timestamptz`, `ends_at`, `duration_hours`, `location?` (≤ 300), `online_link_text?` (≤ 500, лише текст, без перевірки), `responsible_person_id`, `responsible_user_id?`, `capacity int`, `enterprise_id?`, `status` (`planned`, `in_progress`, `done`, `cancelled`), `reschedule_count`, `cancel_reason?`, `actual_date?`, `actual_duration_hours?`, `fact_by_user_id?`, `fact_at?`, `created_by_user_id`, `created_at`, `updated_at`, `xmin`. Індекси `(status, starts_at)`, `(course_id, starts_at)` |
| `training_event_reschedule` | `event_id`, `old_starts_at`, `old_ends_at`, `new_starts_at`, `new_ends_at`, `reason?`, `by_user_id`, `at` |
| `training_participant` | `event_id`, `person_id`, `department_id` (знімок), `enterprise_id` (знімок), `user_id?`, `planned bool`, `attended bool?` (null — факт не внесено), `added_by_user_id`, `added_at`. Унікальний `(event_id, person_id)` |
| `briefing` | `id`, `department_id`, `course_id?`, `topic` (≤ 300), `held_on date`, `duration_hours`, `participants_count int`, `by_user_id`, `created_at`, `xmin` |
| `briefing_participant` | `briefing_id`, `person_id`. Інструктаж фіксуємо поіменно; `participants_count` більший за кількість рядків лише на людей, яких немає в системі (Q-294, рішення Сергія, 2026-12-14) |
| `event_reminder` | `event_id`, `person_id`, `step` (`d7`, `d1`, `h1`, `rescheduled`, `cancelled`), `version` (= `reschedule_count`), `status`, `at`. Унікальний `(event_id, person_id, step, version)` |
| `monthly_report` | `id`, `month` (`YYYY-MM`), `version`, `generated_at`, `by_job bool`, `file_key` (сховище файлів), `totals jsonb` (лише кількості). Унікальний `(month, version)` |

- Статус «перенесено» не окремий стан у БД: це подія `training_event_reschedule` + `reschedule_count > 0`; захід
  лишається `planned`. В UI і звіті показуємо «перенесено» як ознаку (БВ-15). Так не треба повертати стан руками.
- ПІБ у `develop` не зберігаємо — з Org за `person_id`.
- Усі нові таблиці успадковують `Entity` (`id`, `created_at`, `created_by`, `updated_at`, `updated_by`, `xmin`): поля `created_by_user_id`/`created_at`
  з таблиці вище — це `created_by`/`created_at` базового класу (PR 1).

### Довідник кластерів і категорій (Q-291)

Рішення (рішення Сергія, 2026-12-14): поки 1С не передає кластер і категорію, їх веде HR у довіднику HRM; імпорт 1С згодом заповнить ті самі
поля. Дані належать Org, не `develop`:

| Де | Поле |
|---|---|
| `org.enterprise` | `cluster varchar(100)?`, `cluster_source` (`hrm` / `1c`) |
| `org.position` | наявна `category`; + `category_source` (`hrm` / `1c`) — HR задає категорію, якщо 1С її не дала |

Правило імпорту: значення з 1С перезаписує ручне (`*_source = '1c'`), порожнє з 1С ручне не стирає. Ведення — екран довідника Org
(дозвіл Org на запис довідника, HR). Читання для звіту й дашборда — через `IMetricFacts` (`MetricEnterprise` + кластер). Робиться окремим PR
в Org перед PR 6 (звіт і дашборд); до нього кластер у звіті — «не визначено». PR 1 лише бере категорії й функції з посад для охоплення.
- Факт для присутніх створює рядки `completion` (`source = 'event'`, `ext_ref = event_id`) — унікальний ключ зрізу 1
  дає ідемпотентність повторної фіксації.

### Машина станів

```
planned --(час starts_at, джоба)--> in_progress --(факт)--> done
planned --(факт до початку, дата ≤ сьогодні)--> done
planned --(reschedule: нові дати)--> planned (reschedule_count+1)
planned | in_progress --(cancel, причина)--> cancelled
```

| Перехід | Хто |
|---|---|
| створити, змінити поля, перенести, скасувати | `development.events.manage` |
| `planned → in_progress` | джоба `development-events` |
| внести факт | відповідальний заходу; `development.events.fact` в області учасників; `development.events.manage` |

`done` і `cancelled` кінцеві; виправлення факту — тим самим ендпоінтом до кінця наступного місяця (після звіту — нова
версія звіту з позначкою «виправлено», Q-295, рішення Сергія, 2026-12-14). Конкурентність — `xmin`, 409 на розбіжність.

### Лічильники (БВ-17)

- `planned_people` = `count(distinct person_id) where planned`, `planned_participations` = `count(*) where planned`.
- `actual_people` = `count(distinct person_id) where attended`, `actual_participations` = `count(*) where attended`.
- Інструктажі: `participations += participants_count`; `people` — лише за поіменними, анонімні йдуть окремою колонкою
  «без ПІБ» і в `distinct` не входять. Інструктаж не створює `completion`, тож не дублюється у фактах.

### Потреба (БВ-10)

`NeedCalculator`: для кожного `course where is_mandatory` бере з Org активних працівників за `coverage`
(`IOrgDirectory`, keyset по 500), для кожного — останній `completion`; потребує, якщо факту немає або
`completed_on + periodicity_months ≤ 31.12.year`. Одноразові — лише без факту. Результат — новий `need_calc`
(старі зберігаються, 3 останні на рік). Запуск — фоновий (`development-need`), статус опитується.

### Ендпоінти (`/api/v1/development`, `.RequireFeature("development.events")`)

| Метод | Шлях | Дозвіл |
|---|---|---|
| GET/PUT | `/courses/{id}/mandatory` | `development.catalog.manage` |
| POST | `/needs` (`year`, `courseId?`) → 202 | `development.events.manage` |
| GET | `/needs/{calcId}`, `/needs/{calcId}/people?courseId&enterpriseId` | `development.events.manage`, `development.events.report` (кількості) |
| GET/POST | `/events`, `/events/{id}` | читання — `development.events.read` в області; запис — `manage` |
| PUT | `/events/{id}` | `manage` |
| POST | `/events/{id}/reschedule`, `/events/{id}/cancel` | `manage` |
| GET | `/events/{id}/reschedules` — історія перенесень | `events.read` |
| GET | `/my-events`, `/my-events/{id}` — заходи, за які відповідає користувач | вхід у систему; лише свої, інакше 404 |
| POST/DELETE | `/events/{id}/participants` (масово: підрозділ, піддерево, посада, id; `fromNeed`) | `manage`; `hiring_manager` — сам додає людей свого піддерева в межах вільних місць (Q-293, рішення Сергія, 2026-12-14) |
| GET | `/events/{id}/fill` — по підрозділах | `events.read` |
| GET/PUT | `/events/{id}/fact` (`actualDate`, `actualDurationHours`, `attended[]`, `extra[]`, `version`); GET `/events/{id}/fact/people?q` | відповідальний / `events.fact` / `manage`, в області яких усі учасники |
| GET | `/calendar?from&to&courseId&enterpriseId` | `events.read` |
| GET/POST/DELETE | `/briefings`, `/briefings/{id}`, `/briefings/{id}/people`, `/briefings/options`, `/briefings/people` | `development.briefing.record` (свій підрозділ і піддерево) |
| GET | `/dashboard?enterpriseId&function&category&month&quarter&courseId` | `development.events.report` |
| GET | `/reports/monthly`, `/reports/monthly/{month}/{version}/file`, POST `/reports/monthly/{month}` (перегенерувати) | `development.events.report`; перегенерація — `manage` |
| GET | `/me/learning` (розширення: `mandatory[]` з `validUntil`, `nextEvent`) | `development.learning.self` |
| GET | `/team/mandatory` | `development.team.read` |

### Права (міграція Access `DevelopmentEventsGrants`, PR 1)

| Дозвіл | Ролі | Область |
|---|---|---|
| `development.events.read` | `learning_admin`, `hiring_manager`, `hrbp`, `hr_admin` | підрозділ |
| `development.events.manage` | `learning_admin` | підрозділ |
| `development.events.fact` | `learning_admin`, `hiring_manager` | підрозділ |
| `development.events.report` | `learning_admin`, `hrbp`, `hr_admin` | підрозділ |
| `development.briefing.record` | `hiring_manager` — право в ролі керівника, окремої ролі немає (Q-292, рішення Сергія, 2026-12-14) | підрозділ |

Відповідальний заходу без дозволу `fact` перевіряється за `responsible_user_id == currentUser` — лише для свого заходу.

### Фонова робота (Hangfire, `RecurringJobsRegistrar`, Київ)

| Джоба | Коли | Що |
|---|---|---|
| `development-events` | кожні 5 хв | `planned → in_progress` при `starts_at ≤ now`; кроки `d7` (за 7 діб), `d1` (за 1 добу), `h1` (за 1 год) — з наздоганянням: прострочені кроки пропускаються (`skipped_late`), надсилається лише найближчий |
| `development-need` | за запитом (enqueue) | Розрахунок потреби |
| `development-monthly-report` | 1-го числа, 08:00 | Звіт за попередній місяць, версія +1, подія `development.monthly-report-ready` |
| `development-retention` (наявна) | 04:30 | + `event_reminder` старше 13 міс |

Ідемпотентність — унікальний ключ `event_reminder`; перенесення збільшує `version`, тому нагадування надсилаються
заново. Кожен захід — у власному DI-scope.

### Повідомлення (outbox → Notifications)

| Подія | Шаблон | Кому | Канали |
|---|---|---|---|
| `development.event-reminder` (`EventId`, `PersonId`, `Step`) | `development.event-reminder` | учасник і відповідальний | in-app, email |
| `development.event-rescheduled` (`EventId`) | `development.event-rescheduled` | учасники, відповідальний | in-app, email |
| `development.event-cancelled` (`EventId`) | `development.event-cancelled` | учасники, відповідальний | in-app, email |
| `development.event-fact-due` (`EventId`) | — (вхідна дія `development.event-fact`) | відповідальний, через 1 добу після `ends_at` без факту | in-app |
| `development.monthly-report-ready` (`Month`, `Version`) | `development.monthly-report` | `FindUsersByPermission("development.events.report")` | in-app, email |

Модель шаблону — білий список (`course`, `date`, `time`, `place`, `link_text`, `count`, `link`); без ПІБ інших людей.
Дедуплікація `development:event:{eventId}:{personId}:{step}:{version}`. Тогл `development.reminders` вимикає надсилання.
Учасники без пошти й облікового запису нагадування не отримують; замість них його отримує відповідальний — одним повідомленням на крок
зі списком цих людей (Q-296, рішення Сергія, 2026-12-14); ПІБ — лише у вхідній дії відповідального в HRM, не в листі.

### Звіт (БВ-19)

`MonthlyReportBuilder` → xlsx (наявна бібліотека експорту зрізу 1): вкладки «Заходи», «Учасники», «Інструктажі»,
«Підсумки» (статус × підприємство × кластер × функція × категорія; люди / участі / години). Кластер, функція й
категорія — з Org на дату формування (знімок у файлі). Файл — сховище файлів платформи; `totals` — для дашборда.

### Тогли й налаштування

Тогл `development.events` (потребує `development`; вимкнено, Local — увімкнено). Settings:
`development.events.reminder-steps` (`7d,1d,1h`), `development.events.fact-due-hours` 24,
`development.events.monthly-report-hour` 8, `development.events.participants-max` 500.

### Аудит

`audit.change_log` на `training_event`, `training_participant`, `briefing`, `course` (mandatory); журнал доступу — на
завантаження звіту й поіменної потреби.

### Фронтенд (`modules/development`)

Нові екрани: «Види й періодичність» (в каталозі), «Потреба», «Заходи» (список + календар), картка заходу (учасники,
наповнення, перенесення, факт), «Інструктажі», «Звіти», «Дашборд»; розширення «Моє навчання» й «Команда». Десктоп.

## Розглянуті підходи

- Окремий модуль `Training` — відхилено: дублював би каталог і факти Development (ADR-0010).
- Стан `rescheduled` як окремий статус — відхилено: захід після перенесення знову чекає проведення; ознака + історія
  простіше для звіту.
- Звіт на льоту замість файлу — відхилено: ТЗ вимагає зріз «на 1-ше число», оргдані змінюються.

## Де дизайн відходить від BRD

- «Перенесено» — ознака, не кінцевий стан (див. вище).
- Відповідальний без ролі може внести факт лише свого заходу.

## Розгортання і відкат

Міграції адитивні; тогл `development.events` вимкнено в усіх середовищах, крім Local. Відкат — вимкнути тогл (джоби
перевіряють його й нічого не роблять).

## Перевірка

- Юніт: `NeedCalculator` (періодичність, одноразові, межа року), машина станів (усі дозволені й заборонені переходи),
  лічильники (людина у двох заходах = 1/2; інструктаж без ПІБ), кроки нагадувань з наздоганянням і версією.
- Інтеграційні (Testcontainers, лише змінені класи локально, повне — CI): права й області для кожного ендпоінта (403
  поза піддеревом), ідемпотентність факту й нагадувань, перенесення → повторні нагадування, звіт 1-го числа (фіксований
  `TimeProvider`), відсутність ПІБ у листах.
- E2E (Playwright): приймальний сценарій з «Мети».

## План PR (по порядку)

1. **Дані й види.** Міграція `MandatoryTraining` (усі таблиці), поля обов'язковості й періодичності курсу, тогл,
   дозволи Access, екран «Види й періодичність». Перевірити категорію/кластер в Org.
2. **Річна потреба.** `NeedCalculator`, джоба `development-need`, ендпоінти й екран «Потреба» з розгорткою.
3. **Заходи й учасники.** CRUD заходу, масовий запис з оргструктури й з потреби, наповнення за підрозділами,
   календар.
4. **Статуси, нагадування, повідомлення.** Машина станів, перенесення/скасування, джоба `development-events`,
   шаблони й події outbox, вхідна дія «внести факт».
5. **Факт і інструктажі.** Ендпоінт факту (+`completion`), екран інструктажів, лічильники людей/участей.
6. **Звіт і дашборд.** `MonthlyReportBuilder`, джоба 1-го числа, сховище, дашборд HR з фільтрами.
7. **Працівник і керівник.** «Моє навчання» (обов'язкові + наступна подія), аналітика піддерева, E2E сценарій.

## Ризики й відкриті питання

Q-290 … Q-296 закрито (рішення Сергія, 2026-12-14), рішення внесено в цей документ і BRD. Нові питання — з Q-297.

## Що зроблено в PR 1 (2026-12-14)

- Міграції: Development `MandatoryTraining` (колонки курсу й усі таблиці зрізу), Settings `DevelopmentEventsSettings` (тогл
  `development.events` вимкнено, налаштування), Access `DevelopmentEventsGrants` (права з таблиці «Права»).
- Ендпоінти (`development.catalog.manage`, тогл `development.events`): GET/PUT `/courses/{id}/mandatory`, а також GET `/training-types`
  (список активних курсів з ознакою; фільтри `q`, `mandatory`, `periodicity`, `direction`; `mandatoryCount`) і GET `/training-types/options`
  (посади, категорії, функції, підприємства з Org через `IMetricFacts`) — потрібні екрану, у плані їх не було.
- Екран «Види навчання» `/development/training-types` (посилання з «Розвиток і навчання»): список, фільтри, бічна панель редагування,
  порожні стани з поясненням, що робити.

## Що зроблено в PR 2 (2026-12-14)

- `NeedCalculator` (Development): обов'язкові активні види × активні працівники Org (основне місце, одна особа — один раз за видом, сторінки по 500);
  потреба за `NeedRules` (немає факту; одноразовий з фактом — ні; періодичний — `дата останнього факту + періодичність ≤ 31.12 року`).
  Результат: `need_row` (потрібно / охоплено / з чинним строком) і розгортка `need_person` (`valid_until`, причина `never` / `expired` / `expiring` виводиться
  при читанні). Старі розрахунки: лишається 3 останніх на рік і область (усі види або один вид). `need_row` і `need_person` не пишуться в `audit.change_log`
  (десятки тисяч службових рядків).
- Фоновість: Web не тримає клієнта Hangfire, тому `POST /needs` лише ставить `need_calc` зі статусом `running` (202), а повторювана джоба `development-need`
  (щохвилини, `IDevelopmentJobs.RunNeed`) бере розрахунки з черги, кожен у власному scope; збій — `failed` без часткових рядків. Запит на ту саму пару
  «рік × вид», що вже чекає, повертає наявний.
- Ендпоінти: POST `/needs`, GET `/needs?year` (у плані не було — потрібен екрану), GET `/needs/{calcId}`, GET `/needs/{calcId}/people`. Кількості —
  `events.manage` і `events.report`; область вужча за «все» — рядки лише з розгортки в підрозділах області (`partial`, без охоплених і чинних).
  Поіменна розгортка (ПІБ, підрозділ, посада) — лише `events.manage` в області, кожен перегляд — у журнал доступу (`need_person`, кількість без ПІБ).
- Кластер: `cluster` у рядку завжди `null`, екран показує «не визначено» (Q-291; довідник кластерів — окремий PR Org перед PR 6).
- Екран «Потреба на рік» `/development/needs`: рік, «Розрахувати / Перерахувати», статус з опитуванням, таблиця, розгортка в бічній панелі.
- Зауваження до PR 1: екран «Види навчання» не зберігає без `version`; опис `PUT /courses/{id}/mandatory` пояснює повну заміну (пропущений список охоплення = «усі»);
  `defaultDurationHours` у відповіді більше не підміняється годинами курсу.
- Надійність черги (після рев'ю): `need_calc.attempts`, `started_at`, `fail_reason`; після 3 спроб або понад 1 год роботи розрахунок стає `failed` з причиною
  (`attempts_exceeded`, `timeout`, `error`). Унікальні часткові індекси `(year, course_id)` і `(year)` для «усіх видів» `where status = 'running'`: паралельний
  запит отримує наявний розрахунок. Джоба `development-need` не чекає на блокування (тайм-аут 0, запуск пропускається й видаляється без повтору).
- Майбутній рік (до 5 років уперед) рахується за поточним складом працівників і поточними фактами проходження: майбутніх прийомів, звільнень і переведень
  система не передбачає; такий розрахунок — оцінка, його варто перераховувати ближче до року.

## Що зроблено в PR 3 (2026-12-14)

- Без міграцій: таблиці `training_event` і `training_participant` створено в PR 1 (перевірено пробною міграцією — порожня).
- Ендпоінти (тогл `development.events`): GET `/events` і `/calendar` (період `from…to` за Києвом, до 400 днів, до 500 заходів), GET/POST `/events`, PUT `/events/{id}`
  (повна заміна полів запланованого заходу, `version` = xmin, 409 на розбіжність), GET `/events/{id}/participants`, POST `/events/{id}/participants`,
  DELETE `/events/{id}/participants/{personId}`, GET `/events/{id}/fill`. Додано (у плані не було, потрібні екрану): GET `/events/departments` — підрозділи
  області запису для вибору піддерева; GET `/events/people?q` — пошук людей за ПІБ в області запису (відповідальний і окремі учасники).
- Область заходу: заходи без підприємства бачать усі з `events.read`; з підприємством — ролі, в області яких є підрозділи цього підприємства (інакше 404).
  Адміністратор навчання з областю вужчою за «все» має вказати підприємство заходу.
- Запис учасників: підрозділи з піддеревом (посади — фільтр), окремі особи, потреба року (`fromNeed`, лише `events.manage`; люди з розгортки за курсом
  заходу в області). Особа — за основним чинним місцем роботи, один раз на захід (унікальний ключ); наявні пропускаються, без чинних відносин — пропуск,
  явно вказана особа поза областю — 404. Усе або нічого: нових більше за вільні місця — 409 `capacity_exceeded` (`free`, `requested`); рядок заходу
  блокується (`for update`) на час запису. Максимум місць і людей за раз — налаштування `development.events.participants-max` (500).
- Керівник (Q-293): право запису — `development.events.fact` в області (окремого дозволу немає, міграцій Access не треба); записує й прибирає лише людей
  свого піддерева, з потреби — ні. Адміністратор — `development.events.manage`.
- Поіменний список учасників — лише з підрозділів області читача, кожен перегляд — у журнал доступу (`training_participant`, `event=…;count=…`).
  Наповнення — підрозділи області з назвами, решта одним числом `otherCount`. У `change_log` учасника — лише id.
- Дати заходу в PR 3 змінюються через PUT; з PR 4 (перенесення з повідомленнями) зміну дат заходу з учасниками перенесемо в `/reschedule`.
- Екран «Заходи» `/development/events`: календар місяця (пн–нд, час за Києвом), бічна панель створення/зміни, картка заходу з наповненням,
  вибором підрозділів (дерево з відступами), пошуком людей, записом з потреби й списком учасників.
- Відкрите питання Q-310: чи має підприємство учасника збігатися з підприємством заходу. Зараз збіг не перевіряється; поведінку не змінюємо до рішення.
- Зміна заходу (PUT) бере той самий замок рядка заходу (`for update`), що й запис учасників, перед перевіркою `capacity_below_participants`.

## Що зроблено в PR 4 (2026-12-22)

- Міграцій Development немає (таблиці з PR 1); у Notifications — міграція шаблонів `TrainingEventTemplates`.
- **Перенесення** — лише запланованого заходу й лише на майбутній час; рядок в історії, `reschedule_count + 1`. PUT більше не змінює дат заходу, у якого
  вже є учасники або надіслані нагадування (409 `dates_locked`). **Скасування** — запланованого чи розпочатого, причина обов'язкова.
  Причина не потрапляє в листи й сповіщення: це вільний текст, у ньому можуть бути персональні дані. Обидві дії беруть замок рядка заходу й звіряють `version`.
- **Джоба `development-events`** (кожні 5 хв): початок заходу за часом і нагадування за кроками з налаштування `development.events.reminder-steps`.
  Надсилається лише найближчий досягнутий крок, решта — `skipped_late`. Після перенесення кроки, час яких уже настав, теж `skipped_late`: їх замінює
  повідомлення про перенесення. З вимкненим тоглом `development.reminders` крок записується як `skipped_toggle` і згодом не надсилається.
- **Окремий шаблон відповідального** (`event-reminder-lead`): у листі — лише кількість людей, яких HRM не сповістить; ПІБ — на сторінці заходу.
  «Не сповістить» = немає **активного** облікового запису HRM, навіть якщо в Org є пошта: повідомлення адресуються користувачу, а не адресі. Кілька записів
  в однієї особи — беремо активний. Людей без чинних відносин не сповіщаємо й не просимо попередити. Правило одне для джоби, листів і сторінки (`LearningPeople.Reach`).
- **Захід усієї компанії** (без підприємства) переносить і скасовує лише адміністратор з областю «вся компанія» (403 іншим, Q-321); бачать його всі, як і раніше.
- Запис і вилучення учасників звіряють статус заходу під замком рядка: у щойно скасований захід людину не записати.
- Причини перенесення й скасування позначено `[Sensitive]`: у `change_log` їх немає. На картці їх бачать усі, хто бачить захід; підказка просить не писати ПІБ і стан здоров'я.
- **Сторінка відповідального** `/development/my-events/{id}` (у плані не було): відповідальний може не мати жодної ролі навчання, але мусить бачити учасників,
  щоб їх попередити (Q-296). Доступ — лише `responsible_user_id == currentUser`, чужий захід — 404, перегляд списку — в журнал доступу.
  Обліковий запис відповідального, створений пізніше за захід, підхоплює джоба.
- Вхідна дія `development.event-notify` — відповідальному, поки є люди без облікового запису. Дія «внести факт» — у PR 5, разом із формою факту:
  без форми вона вела б у нікуди.
- Події outbox містять лише id, крок і версію. `event_reminder` не пишеться в `change_log` (службові рядки джоби), строк зберігання — 13 місяців.
- Видалення даних особи (`PurgePerson`) охоплює участь у заходах та інструктажах.

## Що зроблено в PR 5 (2026-12-22)

- Без міграцій. **Факт** — `GET/PUT /events/{id}/fact` і сторінка `/development/events/{id}/fact`. Повна заміна: дата, тривалість, присутні, незаплановані.
- **Хто вносить:** відповідальний (лише свій захід); адміністратор навчання й керівник — якщо **всі** учасники в їхній області. Форма показує людей поіменно й змінює
  проходження кожного, тож часткової області замало: 403 з поясненням. Керівник не вносить факт заходу без запланованих учасників.
- **Дата** — не пізніше сьогодні й не раніше 31 дня до планового початку. Без присутніх факт не приймається: такий захід скасовують.
- **Виправлення** — до кінця місяця, наступного за фактичною датою (Q-295), для всіх ролей; далі 409 `fact_locked`. Перший факт за давній захід внести можна.
- **Проходження:** присутньому — `completion` із джерелом `event` і `ext_ref` = id заходу; якщо на цю дату вже є запис з іншого джерела, другий не створюється. Виправлення
  вилучає власні зайві записи й знову відкриває призначення, які вони закрили; якщо курс за цей час призначили ще раз, старе призначення — `cancelled/replaced`.
  Запис, підтверджений LMS, виправлення факту не вилучає.
- **Лічильники:** `participantsCount` і наповнення — лише заплановані, `attendedCount` — присутні разом із незапланованими. Місткість незапланованих не обмежує.
- Вхідна дія `development.event-fact` — через `development.events.fact-due-hours` (24) після кінця заходу: відповідальному, а якщо в нього немає активного облікового запису —
  адміністраторам навчання, які керують цим заходом.
- **Інструктажі** `/development/briefings`: поіменно — люди області, кількістю — лише ті, кого немає в системі. `participants_count` = усі разом. Проходження не створюють.
  Записати й вилучити можна поточний і попередній місяць. Повтор того самого запису (підрозділ, день, тема, тривалість, люди) — 409 `briefing_duplicate`.
  Адміністратор навчання інструктажів не веде (Q-292); у звіт вони потраплять з PR 6.


---
type: tdd
title: Психологія, зріз 3 — сеанси БСТ, тренінги й вебінари як групові заняття з місткістю, листом очікування, запис працівника, відвідування й анонімна анкета 1–5
project: hrm
status: draft
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: []
created: 2026-12-12
updated: 2026-12-12
---

# Психологія, зріз 3: групові заняття (БСТ, тренінги, вебінари) — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-group-sessions.md`. PRD немає. Зріз лише
бекендовий, як і зріз 2: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI».
Обсяг — три PR приблизно по дню для команди з двох людей.

Вимоги взято з [BRD психологічної підтримки](../brd.md) і з [прототипу](../assets/mockup/index.html): екран 01 (KPI
«Сеансів БСТ / тренінгів», розклад «БСТ · груповий · 6 з 8 місць»), екран 04 (вкладки «Сеанс БСТ» і «Вебінари й
зустрічі», «3 місця», «Лист очікування»), екран 05 (правила БВ-5, БВ-6, БВ-11; самі звіти — зріз 4):

- **БВ-5.** Картка сеансу БСТ: дата, психолог, формат (індивідуальний чи груповий), кількість учасників,
  підприємство/підрозділ;
- **БВ-6.** Картка тренінгу: назва, дата, ведучий, цільова аудиторія, підприємство/підрозділ, формат, кількість і список
  учасників, мета, зворотний зв'язок;
- **БВ-11.** Анкета після тренінгу (оцінка 1–5);
- **БВ-14.** Запис на БСТ: формат, найближчі сеанси, лише доступні місця, скасування, нагадування, лист очікування з
  повідомленням про звільнене місце (без «додавання в календар», див. «Не цілі»);
- **БВ-15.** Анонси вебінарів, групових зустрічей і лекцій, реєстрація, підтвердження, нагадування, оцінка після заходу;
- **БВ-1, БВ-8, БВ-9** — у частині розділів «Сеанси БСТ» і «Тренінги», розкладу, нагадувань, доступу, журналу й ретенції.

**Що таке БСТ.** Ні BRD, ні прототип абревіатуру не розшифровують, а джерела ТЗ-П у репозиторії немає. За БВ-5 і
прототипом БСТ — це **сеанс** (індивідуальний або груповий, з місцями й записом), а не бальний скринінг чи тестування:
у ньому немає балів, шкал і результатів. Тому в зрізі БСТ — вид заняття `bst` без жодних результатів учасника.
Розшифровку й те, чи потрібні перед сеансом скринінг чи протипоказання, питаємо в психологів (Q-211). Якщо БСТ виявиться
тестуванням з балами, це буде окремий зріз зі своїм шифрованим зберіганням результатів, а модель заняття не зміниться.

Зріз продовжує [зріз 1](psych-consultations.md) і [зріз 2](candidate-assessments.md): у їхніх «Відкладено» й «Не цілі»
БСТ, групові заняття з листом очікування, тренінги, вебінари й анкета 1–5 віднесено до зрізу 3, звіти й експорт — до
зрізу 4. Власник продукту 2026-12-10 сказав «розробляй на моках, питання виписуй окремо». Усі дані в сідах і тестах
вигадані.

Рішення, на які спираємося: ADR-0005, ADR-0006, ADR-0007, ADR-0009, ADR-0010, ADR-0011,
[ADR-0014](../../../adr/0014-psychology-isolation-in-process.md), [ADR-0018](../../../adr/0018-lms-port-in-development.md),
ADR-0019, [ADR-0024](../../../adr/0024-psych-candidate-conclusion-port.md),
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Нове:
[ADR-0026](../../../adr/0026-psych-group-sessions-participation-stays-in-psych.md) — окрема модель «заняття +
реєстрація» в `psych`, участь не виходить зі схеми, оцінки анонімні.

## Мета і критерій успіху

1. **Заняття (БВ-1, БВ-5, БВ-6).** Психолог служби створює заняття одного з видів: сеанс БСТ (`bst`), тренінг
   (`training`), вебінар (`webinar`), групова зустріч (`group_meeting`), лекція (`lecture`). У занятті: назва, опис і
   мета (анонс), відповідальний психолог, ведучий (психолог служби або зовнішній — лише ім'я текстом), початок і кінець
   за Києвом, формат (`in_person`/`online`), місце (для очного), посилання на зустріч (для онлайн, шифроване), місткість,
   цільова аудиторія (підприємства; порожньо — усі), підприємство проведення, «лише за запрошенням», анкета після заходу
   так/ні. Індивідуальний сеанс БСТ — заняття з місткістю 1. Стани: `draft → published → held`, або `cancelled`.
2. **Каталог і запис працівника (БВ-14, БВ-15).** Працівник у кабінеті бачить опубліковані заняття своєї аудиторії на
   `psych.group.horizon-days` уперед: вид, назву, опис, мету, ведучого, час, формат, місце й доступність (`available`,
   `few` з кількістю вільних місць, коли їх не більше `psych.group.seats-shown-below`, `full`). Місткості й кількості
   записаних він не бачить. Записується з тією самою згодою, що й на консультацію (`psych.consent-version`). Якщо місць
   немає, стає в лист очікування. Бачить свої реєстрації, скасовує їх до початку. Посилання на онлайн-зустріч бачить
   лише записаний учасник.
3. **Лист очікування (БВ-14).** Коли місце звільняється (скасування учасником чи психологом, збільшення місткості), перший
   у листі автоматично стає учасником й отримує повідомлення «звільнилося місце, вас записано», якщо до початку більше
   `psych.group.promotion-cutoff-hours` (3). Пізніше лист заморожується. Двох учасників на одне місце не буває навіть
   за паралельних запитів (тест).
4. **Учасники, відвідування й підсумок (БВ-5, БВ-6).** Психолог бачить список учасників і лист очікування (кожен показ —
   рядок у `psych.access_log` до віддачі), додає учасника сам (працівник з Org, наявний клієнт або вручну, зокрема без
   облікового запису HRM), скасовує участь. Після заняття позначає «не прийшли», додає кількість учасників без
   реєстрації (`extraParticipants`) і підсумок ведучого (шифрований) і завершує заняття. Кількість учасників у картці =
   відвідали + без реєстрації.
5. **Повідомлення (БВ-8, БВ-14, БВ-15).** Підтвердження, «ви в листі очікування», «звільнилося місце», скасування,
   перенесення часу, нагадування за 1 день і за 2 години, запрошення оцінити захід — email і в застосунку, лише через
   шаблони `care.*` зі змінними `date`, `time`, `format`. Без назви, виду заходу, імені ведучого й слів «психолог» і «БСТ».
6. **Анкета 1–5 (БВ-11).** Учасник, якого позначено «відвідав», протягом `psych.group.feedback-days` (14) після заходу
   ставить оцінку 1–5 і за бажанням коментар. Оцінка анонімна в даних (ADR-0026): рядок без зв'язку з реєстрацією,
   клієнтом і часом. Психологи бачать кількість відповідей, середнє, розподіл і коментарі лише тоді, коли відповідей
   не менше `psych.group.feedback-min-responses` (3, нижня межа 3).
7. **Нікому поза службою.** Ні учасників, ні кількостей, ні оцінок не бачать HR, керівники, адміністратор, рекрутери, AI.
   Нових ребер графа модулів, типів у `Psychology.Contracts` і дозволів немає. Участь не потрапляє в Development/LMS,
   Calendar, `.ics`, `audit`, `platform.outbox_message`, Reports (тест). `/psych/stats` не змінюється.
8. **Ретенція (БВ-9).** Заняття старші `psych.retention.years` (від дати проведення за Києвом) видаляються разом із
   реєстраціями й оцінками. Скасовані заняття й реєстрації — через `psych.cancelled-booking-retention-days` (90).
   Клієнт, у якого лишились групові реєстрації, не видаляється. Головний психолог бачить заняття в списку «до видалення
   за 30 днів».
9. Перевірки попередніх зрізів лишаються зеленими: ізоляція ролей БД, однаковий 404, журнал fail-closed, заборона
   ідемпотентності для `/api/v1/psych`, тести консультацій і кандидатів без змін очікувань, `./build.sh verify`.

## Як зараз

Гілка `main`, `06b10a2`, перевірено 2026-12-12:

- **Psychology** (`Modules/Psychology/Hrm.Modules.Psychology`): консультації, слоти, записи, клієнти, склад служби,
  статистика, ретенція, картки кандидатів і порт висновку для Recruiting. Тогли (8): `psych`, `psych.self-booking`,
  `psych.reminders`, `psych.stats`, `psych.retention`, `psych.names-on-demand`, `psych.assessments`,
  `psych.assessments.adaptation-notes` (`PsychologyModule.Features`). Дозволи: `psych.workspace`, `psych.staff.manage`
  (ізольовані), `psych.booking.self` (`employee`), `psych.stats.read`. Ролі психологів призначає лише модуль.
- **Слоти й записи** (`Domain/Entities.cs`): `Slot` (`staff_id`, `starts_at`, `ends_at`, `formats`, `status`) і `Booking`
  (`slot_id`, `staff_id`, `client_id`, `starts_at`, `format`, `status`, `request_protected`, `meeting_link_protected`,
  `reminded_day_at`, `reminded_2h_at`). Інваріант «один слот — один активний запис» тримають частковий унікальний індекс,
  409 `slot_booked` при видаленні слота, створення картки консультації із запису, ретенція (`no_show` через
  `psych.booking.auto-no-show-days`) і ліміт `psych.booking.max-active` по всіх `booking` клієнта.
- **Клієнт** (`psych.client`): HMAC `user_hash`/`person_hash`, шифровані ідентичність, ім'я, знімок Org, відкритий
  `enterprise_id`, згода (`consent_version`, `consent_at`, `consent_source`), код `П-0042`. `ClientService.EnsureForUser`
  створює клієнта при самозаписі; психолог заводить клієнта за особою Org чи вручну.
- **Журнал** — `PsychAccessLogger.Add/Write`: рядок у тій самій транзакції або окремим комітом до відповіді; збій дає 503
  `access_log_unavailable`. Дії клієнта пишуться без `user_id` і IP, з HMAC `psych-user` (`ClientKind`). `access_log.action`
  — `varchar(32)`, `entity_type` — `varchar(50)`, без check-обмежень.
- **Повідомлення** (`Application/Notifications.cs`): обробники подій `psych.outbox_message` викликають
  `IUserNotifications.Send` з моделлю `date`, `time`, `format` і ключем дедуплікації `PsychCrypto.NotifyKey(id, kind,
  recipient)`. Шаблони `care.booking-confirmed`, `care.booking-cancelled`, `care.booking-rescheduled`, `care.reminder`,
  `care.staff-new-booking`, `care.staff-booking-cancelled` (міграція Notifications `UserNotifications`); посилання —
  `UserNotifications`, усі `care.*` клієнта ведуть на `/care/bookings`. `CareTemplateCodes.AllowedModelKeys` =
  `date`, `time`, `format`. Telegram-каналу в Notifications немає; Telegram є лише у Veterans (заглушка й ручний режим).
- **Джоби Worker** (`Hosts/Hrm.Worker/RecurringJobsRegistrar.cs`): `psych-outbox-dispatch` (щохвилини),
  `psych-reminders` (кожні 5 хв, тогл `psych.reminders`, `PsychJobs.RunReminders` лише по `Booking`), `psych-retention`
  (02:30 Київ). Ретенція видаляє клієнта без консультацій і записів (`!Consultations.Any && !Bookings.Any`); FK на клієнта
  — `Restrict`.
- **Org.** `IEmployeeDirectory.GetCard(personId)` → `EmployeeCard(PersonId, FullName, EnterpriseId, EnterpriseName,
  DepartmentName, PositionName)`: id підрозділу контракт не віддає.
- **Development** (ADR-0018): «курси психологів і тренінги БСТ лишаються в Psychology; Development на Psychology не
  посилається» (тест).
- **Архітектурні тести:** `PsychologyRules` (посилання Psychology — лише Access, Notifications, Org і
  `Recruiting.Contracts`; на Psychology ніхто не посилається; `Psychology.Contracts` — лише маркер),
  `IdempotencyRules.Idempotency_is_only_on_post_outside_psychology_…` (жоден `/api/v1/psych` не має `WithIdempotency`),
  `PsychMiscTests` (кількість тоглів `psych*`).
- **LocalSeeder** вмикає всі тогли модулів у Local (`SeedToggles`) і сідить склад служби, слоти й кандидатів
  (`PsychCandidatesSeed`).

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Звіти «Сеанси БСТ», «Тренінги та заходи», зведений звіт служби, Excel і PDF, журнал експорту | БВ-7, БВ-9 (експорт), БВ-12 | Зріз 4. Дані для них (`kind`, `format`, `enterprise_id`, дата, кількості, оцінки) зріз 3 зберігає відкритими кодами |
| Агрегати груп для HR і керівництва | БВ-9 | Зріз 4 на `SmallCellSuppression` з порогом `psych.stats.min-group`. До того HR не бачить про групові заняття нічого, навіть кількостей: так безпечніше, ніж поспіхом додавати розрізи в `/stats` |
| «Додати в календар» (`.ics`), Teams, перенесення зустрічі одним натисканням | БВ-8, БВ-14 | `.ics` поклав би «Сеанс БСТ» у корпоративний календар Exchange, який бачать делегати й асистенти. Немає Calendar і доступу до Teams (ADR-0011). Q-217 |
| Аудиторія за підрозділом | БВ-6 | `EmployeeCard` не віддає id підрозділу, а таргетинг на малий підрозділ майже називає учасників. У зрізі — лише підприємства й «за запрошенням». Q-215 |
| Тренінги служби в історії навчання Development і LMS | БВ-6 | ADR-0018 і ADR-0026: участь не виходить з `psych`. Q-216 |
| Доступ зовнішнього ведучого до списку учасників | БВ-6 | Ведучий — лише текст у анонсі; список передає психолог. Q-219 |
| Повторювані заняття (шаблон «щочетверга») | БВ-5 | Психолог створює заняття копією (`copyFrom`); шаблон — коли попросять психологи |
| Пропозиція місця з підтвердженням і строком | БВ-14 | У зрізі — автоматичний запис першого в листі (ADR-0026). Q-212 |
| Повідомлення психологу про кожен запис на заняття | — | Шум: психолог бачить список. Повідомлення про скасування учасником теж немає |
| Бальний скринінг, тести, результати учасників | — | Немає в BRD для БСТ (див. вище); Q-211 |
| Бібліотека матеріалів | БВ-16 | Окремий невеликий зріз без чутливих даних; зміст погоджують психологи й комунікації (питання 4 BRD) |
| Telegram | БВ-13–15 | Канал не погоджено ІТ/СБ (Q-52); Notifications Telegram не має. Коли з'явиться, лише ручний режим чи заглушка й лише шаблони `care.*`. Зовнішній доступ до модуля — тригер окремого хоста (ADR-0014) |
| Медичні діагнози, ветерани без облікового запису | БВ-3, БВ-13 | Без змін (Q-44, Q-52). Психолог може додати такого учасника вручну, повідомлень він не отримує |
| AI над заняттями, учасниками, оцінками й коментарями | — | Ніколи (ADR-0007, SDR-0001 п. 9) |

## Рішення

### Модулі й граф

- Усе — у **Psychology**. Нових ребер графа немає: Org (`IEmployeeDirectory` — пошук і картка особи, як у
  консультаціях), Access (імена психологів), Notifications (`IUserNotifications`) уже є. `Psychology.Contracts`
  лишається з одним `AssemblyMarker`. На Psychology не посилається ніхто.
- **Notifications** отримує міграцію з трьома новими шаблонами `care.*` і посиланнями для них. Контракт не змінюється.
- **Settings** — міграція з тоглами й налаштуваннями. **Access** не змінюється: нових дозволів немає (працівник —
  `psych.booking.self`, психолог — `psych.workspace` + `PsychGate`).
- Development, Reports, ManagerCabinet, Recruiting не змінюються.

### Дані (схема `psych`, міграція `GroupSessions`, PR 1; `GroupFeedback`, PR 3)

Шифровані поля — `text` з шифротекстом `IFieldProtector["psych"]`, позначені `[Sensitive]`, AAD
`psych.<таблиця>:<id>:<поле>`.

**`group_session`** (`Entity`, `xmin`):

| Колонка | Що |
|---|---|
| `id`, `created_*`, `updated_*` | базовий `Entity`; `*_by` — id психолога (`StaffActor`) |
| `code` | `bigint` з послідовності `psych.group_session_code`, унікальний; показ `Г-0012` |
| `kind` | `bst` / `training` / `webinar` / `group_meeting` / `lecture` (`GroupKinds`) |
| `title` | `varchar(200)`; для `bst` за замовчуванням «Сеанс БСТ». Анонс: без персональних даних (підказка в API-описі) |
| `description`, `goal` | `varchar(4000)`, `varchar(1000)`, необов'язкові; анонс і мета (БВ-6) |
| `staff_id` | відповідальний психолог служби (FK `staff`, `Restrict`) |
| `host_staff_id`, `host_name` | ведучий: психолог служби або зовнішній (`varchar(200)`); рівно одне з двох може бути `null`, обидва `null` — веде відповідальний |
| `starts_at`, `ends_at` | `timestamptz`; тривалість 15 хв … 8 год |
| `format` | `in_person` / `online` (телефон для груп не пропонуємо) |
| `location` | `varchar(300)`, для `in_person` обов'язкове |
| `meeting_link_protected` | `[Sensitive]`, для `online`; бачать психологи й записані учасники |
| `capacity` | 1…`psych.group.max-capacity`; 1 — індивідуальний (у DTO `mode = individual`, інакше `group`) |
| `seats_taken` | кількість учасників `registered`; змінюється лише разом з реєстрацією (перевірка `xmin`) |
| `waitlist_enabled` | так за замовчуванням |
| `audience_enterprise_ids` | `uuid[]`, порожній — усі працівники |
| `invite_only` | не показується в каталозі; учасників додає психолог |
| `enterprise_id` | де проводиться, відкрито — для звітів зрізу 4; необов'язкове |
| `feedback_enabled` | за замовчуванням так для всіх видів, крім `bst` |
| `status` | `draft` / `published` / `cancelled` / `held` (`GroupSessionStatuses`) |
| `published_at`, `cancelled_at`, `held_at` | моменти переходів |
| `extra_participants` | учасники без реєстрації (очно на виробництві), 0…500, заповнюється при завершенні |
| `summary_protected` | `[Sensitive]`, підсумок ведучого (БВ-6 «зворотний зв'язок» з боку служби) |

Індекси: `(starts_at)`, `(status, starts_at)`, `(staff_id, starts_at)`.

**`group_registration`** (`Entity`, `xmin`):

| Колонка | Що |
|---|---|
| `session_id` | FK `group_session` (`Cascade`: видалення заняття ретенцією забирає реєстрації) |
| `client_id` | FK `client` (`Restrict`) |
| `status` | `registered` / `waitlisted` / `cancelled_by_client` / `cancelled_by_staff` / `session_cancelled` / `attended` / `no_show` / `unmarked` (`GroupRegistrationStatuses`) |
| `waitlist_seq` | `bigint` з послідовності `psych.group_waitlist_seq` для `waitlisted`; порядок листа |
| `source` | `self` / `staff` |
| `promoted_at`, `cancelled_at` | автоматичний запис із листа; скасування |
| `reminded_day_at`, `reminded_2h_at` | як у `booking` |
| `feedback_requested_at`, `feedback_given` | запрошення оцінити; ознака, що оцінку вже поставлено (без моменту) |

Індекси: частковий унікальний `(session_id, client_id) where status in ('registered','waitlisted')`; `(session_id,
status, waitlist_seq)`; `(client_id)`.

**`group_feedback`** (PR 3; **не** `Entity`: не потрапляє в `change_log`, немає `created_at`/`*_by`):

| Колонка | Що |
|---|---|
| `id` | `uuid`, `Guid.NewGuid()` (версія 4): у версії 7 був би час створення |
| `session_id` | FK `group_session` (`Cascade`) |
| `rating` | `smallint`, check `1..5` |
| `comment_protected` | `[Sensitive]`, до 1000 символів, AAD `psych.group_feedback:<id>:comment` |
| `submitted_on` | `date` за Києвом, без часу |

Ні `registration_id`, ні `client_id`, ні мітки часу в рядку немає (архітектурний тест на колонки).

- **Словник (`Domain/Vocabulary.cs`).** Нові `GroupKinds`, `GroupFormats` (`in_person`, `online`; підмножина `Formats`),
  `GroupSessionStatuses`, `GroupRegistrationStatuses`, `GroupAvailability` (`available`, `few`, `full`, `closed`).
  `AccessEntityTypes` + `GroupSession = "group_session"`, `GroupRegistration = "group_registration"`,
  `GroupFeedback = "group_feedback"`. `AccessActions` + `Publish = "publish"`, `Register = "register"`,
  `Attendance = "attendance"`, `ViewFeedback = "view_feedback"`, `Feedback = "feedback"`, `Promote = "promote"`. Наявні
  `list`, `view`, `view_name`, `create`, `update`, `cancel`, `finalize`, `delete`, `purge` пишуться з новими типами.
  Усі значення вміщаються у `varchar(32)`/`varchar(50)`.
- **`PsychRoleGrants`** не змінюється: нові таблиці й послідовності в `psych` отримують права за наявним правилом.
- Відкритими лишаються коди, дати, місткість, кількості, `enterprise_id`, назва й опис анонсу. Імена учасників — лише в
  `client.name_protected`; зв'язок «реєстрація → людина» — лише через `client` (HMAC).

### Правила заняття й запису (домен, PR 1–2)

Чисті правила — у `Domain/GroupRules.cs` (без БД), стани — методи `GroupSession` і `GroupRegistration`.

- **Створення й зміна** (`draft`, `published`): `starts_at` у майбутньому; `capacity` ≥ 1 і ≤ `max-capacity`; для
  опублікованого заняття `capacity` не менше `seats_taken` (409 `capacity_below_taken`). Збільшення місткості просуває
  лист очікування (нижче). Зміна `starts_at`/`ends_at`/`format`/`location` опублікованого заняття з учасниками
  скидає позначки нагадувань учасників і піднімає подію `GroupSessionRescheduled` в тій самій транзакції.
  Зміна `kind` після публікації — 409 `kind_locked` (вид визначає звіти).
- **Публікація** (`publish`): лише `draft`; для `online` без посилання — дозволено (посилання можна додати пізніше).
  Заняття `invite_only` теж публікується, але в каталог не потрапляє.
- **Скасування заняття** (`cancel`): `draft` чи `published`, до кінця заняття. Усі `registered` і `waitlisted` →
  `session_cancelled`, подія `GroupSessionCancelled`. Чернетку без реєстрацій можна видалити (`DELETE`).
- **Запис працівника** (`register`), одна транзакція з `xmin` заняття і до 3 повторів на `DbUpdateConcurrencyException`
  (`Concurrency.Retry`), далі 409 `concurrency`:
  1. заняття `published`, не `invite_only`, у аудиторії працівника (`audience_enterprise_ids` містить `EnterpriseId` з
     `GetCard(user.EmployeeId)` або порожній), `starts_at` − now ≥ `psych.group.registration-closes-minutes` (30) і в
     межах `horizon-days`; інакше 404 `not_found` (не в аудиторії, чернетка, за запрошенням) чи 422
     `registration_closed`;
  2. згода: `consentVersion` дорівнює поточній, інакше 422 `consent_required`; клієнт — `ClientService.EnsureForUser`
     (той самий, що в консультаціях; клієнт, заведений психологом за особою Org, прив'язується);
  3. уже є активна реєстрація цього клієнта на заняття — 409 `already_registered` (і унікальний індекс);
  4. активних реєстрацій (`registered` + `waitlisted` на майбутні заняття) не менше `psych.group.max-active` (3) —
     429 `too_many_active`. Записи на консультації не рахуються, як і групові — у ліміті консультацій;
  5. `seats_taken < capacity` → `registered`, `seats_taken + 1`, подія `GroupRegistered`; інакше, якщо `waitlist_enabled`
     і в листі менше `psych.group.waitlist-max` (20) → `waitlisted` з `waitlist_seq`, подія `GroupWaitlisted`; інакше 409
     `session_full`.
- **Скасування учасником** — до `starts_at`, без межі в годинах (місце може отримати лист очікування; пізнє скасування
  нікому не шкодить). Скасування психологом — до кінця заняття. Обидва звільняють місце, якщо реєстрація була
  `registered`.
- **Просування листа очікування.** У тій самій транзакції, де звільнилося місце чи зросла місткість: якщо
  `starts_at − now > psych.group.promotion-cutoff-hours`, перші за `waitlist_seq` `waitlisted` стають `registered`
  (`promoted_at`, подія `GroupSeatConfirmed`), `seats_taken` не зменшується; інакше `seats_taken − 1`, лист не
  рухається. Ліміт `max-active` при просуванні не перевіряється: працівник уже в ньому врахований.
- **Додавання психологом** (`source = staff`): клієнт за `clientId`, `personId` (Org) чи `manualClient` (як у
  консультаціях, згода `consent_source = psychologist`); без вільного місця — 409 `session_full`, якщо не передано
  `allowOverCapacity: true` (тоді `seats_taken` може перевищити `capacity`); `invite_only` і аудиторія не перевіряються.
  Подія `GroupRegistered`: клієнт з обліковим записом отримує підтвердження, без нього — нічого.
- **Відвідування й завершення.** Після `starts_at` психолог ставить `attended`/`no_show` окремим учасникам. Завершення
  (`finalize`, після `ends_at`): `noShowRegistrationIds[]` → `no_show`, решта `registered` → `attended`, `waitlisted` лишаються
  як є (у DTO — «місце не звільнилося»), `extraParticipants`, `summary`; заняття → `held`. Для `attended` з
  `feedback_enabled` і тоглом `psych.groups.feedback` — `feedback_requested_at` і подія `GroupFeedbackRequested`.
- **Незавершене заняття.** Опубліковане заняття, що закінчилося понад `psych.booking.auto-no-show-days` (7) тому, нічна
  ретенція переводить у `held`, його `registered` — в `unmarked` (без запрошення оцінити). Інакше реєстрації жили б
  безстроково.

### Анкета після заходу (PR 3, БВ-11)

- `POST /my/group-registrations/{id}/feedback {rating, comment?}`: реєстрація своя (інакше 404), `attended`, заняття з
  `feedback_enabled`, `held_at` + `feedback-days` не минуло (422 `feedback_closed`), `feedback_given = false` (409
  `feedback_given`). Одна транзакція: рядок `group_feedback` (id версії 4, `submitted_on`), `feedback_given = true`, рядок
  журналу `feedback` з `entity_type = group_session` і **id заняття** (не реєстрації), `ClientKind`.
- `GET /groups/{id}/feedback` для психологів: `responses`, і лише за `responses ≥ min-responses` — `average`,
  `distribution[1..5]` і `comments[]` у випадковому порядку (розшифрування після рядка журналу `view_feedback`). Менше —
  `suppressed: true` без розподілу й коментарів. Поріг — `max(3, Settings)`.
- Психологи не мають жодного ендпоінта, що повертає оцінку поруч з учасником, і ніде немає поля «оцінив о …».
- Коментар — вільний текст працівника: API-опис і інтерфейс попереджають «не пишіть імен». Коментар ніколи не йде в AI.

### Каталог для працівника (PR 2)

- Доступність: `full`, якщо `seats_taken ≥ capacity`; `few` з `seatsLeft`, якщо вільних ≤ `psych.group.seats-shown-below`
  (3); інакше `available` без числа; `closed`, якщо запис закрито за часом. Плюс `waitlistOpen`. Відповідає прототипу:
  «3 місця», «місць немає / Лист очікування».
- Каталог віддає `myRegistration` (статус, позиція в листі очікування) для свого клієнта. Чужих учасників не віддає ні в
  якому вигляді.
- Каталог — це анонси, а не дані клієнтів: журнал не пишеться (як `listPsychStaffPublic` і `listPsychFreeSlots`).
  Запис, скасування й оцінка пишуться з `ClientKind`, як самозапис на консультацію.

### Ендпоінти й назви OpenAPI

Усі ендпоінти лежать у `/api/v1/psych`, мають `.RequirePsych(...)` (тогл `psych` + свої, 503 за недоступності,
`Cache-Control: no-store`) і `.RequirePermission(...)`. **Без `WithIdempotency`** (тест `IdempotencyRules`): дублі
відсікають унікальний індекс, `xmin`, стани й ознака `feedback_given`. PUT і дії психолога приймають `version` (`xmin`),
конфлікт — 409 `concurrency`. Порядок перевірок: дозвіл (403) → тогл (404) → доступність (503) → `PsychGate`/свій клієнт
і область (404).

**Працівник** — `psych.booking.self`, тогли `psych`, `psych.groups`, `psych.groups.self-registration`:

| Метод і шлях | `operationId` | Що | PR |
|---|---|---|---|
| `GET /my/groups?kind=&from=&to=` | `listPsychGroupSessionsForMe` | каталог аудиторії | 2 |
| `GET /my/groups/{id}` | `getPsychGroupSessionForMe` | анонс; посилання на зустріч — лише записаному | 2 |
| `POST /my/groups/{id}/registrations` `{consentVersion}` | `registerForPsychGroupSession` | 201 `registered`/`waitlisted`; 409 `already_registered`, `session_full`, `concurrency`; 422 `consent_required`, `registration_closed`; 429 `too_many_active` | 2 |
| `GET /my/group-registrations` | `listMyPsychGroupRegistrations` | свої реєстрації: заняття, статус, позиція в листі, посилання, `canGiveFeedback` | 2 |
| `POST /my/group-registrations/{id}/cancel` | `cancelMyPsychGroupRegistration` | 204; 422 `too_late_to_change` після початку | 2 |
| `POST /my/group-registrations/{id}/feedback` `{rating, comment?}` | `submitPsychGroupFeedback` | 204; + тогл `psych.groups.feedback`; 409 `feedback_given`; 422 `feedback_closed`, `validation` | 3 |

**Психолог** — `psych.workspace`, `PsychGate`, тогли `psych`, `psych.groups`:

| Метод і шлях | `operationId` | Хто | Журнал | PR |
|---|---|---|---|---|
| `GET /groups?from=&to=&kind=&status=&staffId=&cursor=` | `listPsychGroupSessions` | психологи служби | — (без імен; лише лічильники) | 1 |
| `POST /groups` `{kind, title?, description?, goal?, hostStaffId?, hostName?, startsAt, endsAt, format, location?, meetingLink?, capacity, waitlistEnabled?, audienceEnterpriseIds?, inviteOnly?, enterpriseId?, feedbackEnabled?, copyFrom?}` | `createPsychGroupSession` | психологи служби (стає відповідальним) | `create` | 1 |
| `GET /groups/{id}` | `getPsychGroupSession` | психологи служби | `view` (лише коли повертає посилання чи підсумок) | 1 |
| `PUT /groups/{id}` (часткова, `version`) | `updatePsychGroupSession` | відповідальний, ведучий-психолог, головний | `update` | 1 |
| `POST /groups/{id}/publish` `{version}` | `publishPsychGroupSession` | те саме | `publish` | 1 |
| `POST /groups/{id}/cancel` `{version}` | `cancelPsychGroupSession` | те саме | `cancel` | 1 |
| `DELETE /groups/{id}?version=` | `deletePsychGroupSession` | те саме; лише чернетка без реєстрацій | `delete` | 1 |
| `POST /groups/{id}/finalize` `{version, noShowRegistrationIds[], extraParticipants, summary?}` | `finalizePsychGroupSession` | те саме | `finalize` | 1 |
| `GET /groups/{id}/participants` | `listPsychGroupParticipants` | психологи служби | `list` з id реєстрацій і клієнтів, до відповіді | 1 |
| `POST /groups/{id}/participants` `{clientId \| personId \| manualClient, consent?, allowOverCapacity?}` | `addPsychGroupParticipant` | те саме, що зміна | `create` | 1 |
| `POST /groups/{id}/participants/{registrationId}/cancel` | `cancelPsychGroupParticipant` | те саме | `cancel` | 1 |
| `PUT /groups/{id}/participants/{registrationId}/attendance` `{attended}` | `setPsychGroupAttendance` | те саме; після `starts_at` | `attendance` | 1 |
| `GET /groups/{id}/feedback` | `getPsychGroupFeedback` | психологи служби; + тогл `psych.groups.feedback` | `view_feedback` до розшифрування | 3 |
| `GET /dashboard` (наявний) | `getPsychDashboard` | + `groups { bstThisMonth, eventsThisMonth, upcoming }`, у `today` — заняття (`kind`, час, `seatsTaken`/`capacity`, без імен) | — | 1 |
| `GET /schedule` (наявний) | `getPsychSchedule` | + `groups[]` у відповіді (заняття періоду з лічильниками, без імен) | — | 1 |
| `GET /retention/pending` (наявний) | `listPsychRetentionPending` | + `kind = group_session`, `code` | `list` | 1 |
| `GET /access-log` (наявний) | `listPsychAccessLog` | + `entityType` `group_session`, `group_registration`, `group_feedback` | — | 1 |

- Список учасників повертає код клієнта, ім'я (з тоглом `psych.names-on-demand` — `null`, ім'я — наявним
  `readPsychClientName` з рядком `view_name`), статус, джерело, позицію в листі, «оцінку поставлено» — **ні**
  (`feedback_given` назовні не віддається взагалі).
- Хто змінює заняття: відповідальний, ведучий-психолог служби й головний. Інші психологи бачать заняття й учасників
  (припущення Q-43 «колеги бачать розклад одне одного», для груп — Q-213). Чуже заняття для зміни — 404.
- DTO з префіксом `Psych`: `PsychGroupSessionDto`, `PsychGroupSessionListItemDto`, `PsychGroupSessionPageDto`,
  `PsychGroupCatalogItemDto`, `MyPsychGroupRegistrationDto`, `PsychGroupParticipantDto`, `PsychGroupFeedbackDto`,
  `CreatePsychGroupSessionRequest`, `UpdatePsychGroupSessionRequest`, `FinalizePsychGroupSessionRequest`,
  `AddPsychGroupParticipantRequest`, `PsychGroupRegistrationRequest`, `PsychGroupFeedbackRequest`. Запити й відповіді з
  ПІБ, підсумком, посиланням і коментарями — `[Sensitive]`.
- Помилки: 404 `not_found` (однаковий для відсутнього, чужого, поза аудиторією, чернетки, за запрошенням); 409
  `already_registered`, `session_full`, `capacity_below_taken`, `kind_locked`, `session_not_draft`, `session_cancelled`,
  `session_held`, `feedback_given`, `concurrency`; 422 `consent_required`, `registration_closed`, `too_late_to_change`,
  `not_started`, `not_ended`, `feedback_closed`, `location_required`, `validation`; 429 `too_many_active`; 503
  `psych_unavailable`, `psych_isolation_broken`, `access_log_unavailable`.

### Права

Нових дозволів і грантів немає.

| Хто | Дозвіл | Що бачить |
|---|---|---|
| Працівник | `psych.booking.self` (`employee`) | каталог своєї аудиторії, свої реєстрації, своя анкета |
| Психолог служби | `psych.workspace` + активний рядок `staff` | усі заняття й учасників служби; змінює свої (відповідальний чи ведучий) |
| Головний психолог | + `kind = lead` | змінює будь-яке заняття |
| HR, керівник, адміністратор, рекрутер, СБ | — | нічого; керівник як працівник бачить лише каталог і свої реєстрації |

Керівник не дізнається, хто з його підлеглих записався: каталог не віддає учасників, повідомлень керівнику немає,
кабінет керівника (ManagerCabinet) Psychology не читає (тест `No_other_module_references_psychology`).

### Тогли й налаштування (ADR-0006, міграція Settings `PsychGroups`)

| Ключ | Тип | За замовчуванням | Навіщо | PR |
|---|---|---|---|---|
| `psych.groups` | тогл (потребує `psych`) | вимкнено; Local — увімкнено | Заняття в робочому просторі психолога. Вимкнено: `/groups*` і `/my/groups*`, `/my/group-registrations*` → 404, заняття не з'являються в розкладі й на головній, нагадування груп не створюються. Ретенція працює | 1 |
| `psych.groups.self-registration` | тогл | вимкнено; Local — увімкнено | Каталог і запис працівника. Вимкнено: `/my/groups*`, `/my/group-registrations*` → 404; психолог додає учасників сам | 2 |
| `psych.groups.feedback` | тогл | вимкнено; Local — увімкнено | Анкета 1–5. Вимкнено: запрошень немає, `submitPsychGroupFeedback` і `getPsychGroupFeedback` → 404 | 3 |
| `psych.group.max-capacity` | налаштування | 30 (1…200) | Межа місткості | 1 |
| `psych.group.horizon-days` | налаштування | 60 (7…365) | Як далеко вперед працівник бачить каталог | 2 |
| `psych.group.registration-closes-minutes` | налаштування | 30 (0…1440) | Коли закривається запис | 2 |
| `psych.group.max-active` | налаштування | 3 (1…10) | Активні реєстрації працівника | 2 |
| `psych.group.waitlist-max` | налаштування | 20 (0…200) | Довжина листа очікування | 2 |
| `psych.group.promotion-cutoff-hours` | налаштування | 3 (0…72) | Після цього часу до початку лист не рухається | 2 |
| `psych.group.seats-shown-below` | налаштування | 3 (0…10) | Коли показувати число вільних місць | 2 |
| `psych.group.feedback-days` | налаштування | 14 (1…60) | Вікно анкети | 3 |
| `psych.group.feedback-min-responses` | налаштування | 3 (нижня межа 3) | Поріг показу оцінок | 3 |

- Значення читаються в `PsychSettings` на момент використання з типовими значеннями в коді. Поза межами —
  типове значення з попередженням у журналі застосунку. Нижня межа порогу анкети — жорстка в коді (Settings пише
  `hrm_app`, послабити захист значенням у БД не можна; як `psych.stats.min-group`).
- Наявні налаштування, що діють і для груп: `psych.consent-version`, `psych.reminder.offsets-minutes`,
  `psych.retention.years`, `psych.retention.notice-days`, `psych.cancelled-booking-retention-days`,
  `psych.booking.auto-no-show-days`, `notify.care-retention-days`.
- `PsychFeatureGuard` уже не дає ввімкнути `psych*`, поки модуль недоступний. LocalSeeder вмикає нові тогли в Local
  (`SeedToggles`). Тоглів `psych*` стає 11 (`PsychMiscTests`).

### Події, джоби й повідомлення (PR 2, PR 3)

- **Події** (`ILocalIntegrationEvent`, лише `psych.outbox_message`, payload — id і вид): `psych.group-registered`
  (`RegistrationId`), `psych.group-waitlisted`, `psych.group-seat-confirmed`, `psych.group-registration-cancelled`
  (`RegistrationId`, `By = client|staff|session`), `psych.group-session-cancelled` (`SessionId`),
  `psych.group-session-rescheduled` (`SessionId`, `StartsAt`), `psych.group-reminder-due` (`RegistrationId`, `Kind`),
  `psych.group-feedback-requested` (`RegistrationId`). У PR 1 події піднімаються, а обробників ще немає: `OutboxDispatcher`
  для події без зареєстрованих обробників нічого не викликає й позначає повідомлення доставленим
  (`Platform/Hrm.Platform/Messaging/OutboxDispatcher.cs`, цикл по `handlers`; перевірено 2026-12-12). Отже, учасники,
  яких психолог додав у PR 1, повідомлень не отримують — як і має бути до PR 2.
- **Обробники** (`Application/GroupNotifications.cs`) беруть `PsychDbContext`, читають реєстрацію й заняття, розшифровують
  ідентичність клієнта й викликають `IUserNotifications.Send` з моделлю `date`, `time`, `format` (з заняття) і ключем
  `PsychCrypto.NotifyKey(registrationId, kind, "client")`. Для перенесення `kind = rescheduled-<StartsAt у тиках>`, щоб
  друге перенесення не загубилося в дедуплікації. Заняттєві події (`cancelled`, `rescheduled`) розгортаються по
  реєстраціях усередині обробника; повтор обробника нічого не дублює (ключ на кожного одержувача). Підтвердження,
  нагадування й «звільнилося місце» надсилаються лише для реєстрації, що досі `registered`; скасування — завжди.
  Клієнт без облікового запису (доданий вручну) повідомлень не отримує. Психологу повідомлень немає.

| Подія | Шаблон | Новий? |
|---|---|---|
| `group-registered` | `care.booking-confirmed` «Запис на {date} о {time} ({format}) підтверджено» | ні |
| `group-waitlisted` | `care.waitlisted` «Ви в листі очікування на {date} о {time}. Якщо місце звільниться, ми вас запишемо й повідомимо» | так |
| `group-seat-confirmed` | `care.seat-confirmed` «Звільнилося місце: ваш запис на {date} о {time} ({format}) підтверджено» | так |
| `group-registration-cancelled` (`staff`) та `group-session-cancelled` | `care.booking-cancelled` | ні |
| `group-session-rescheduled` | `care.booking-rescheduled` | ні |
| `group-reminder-due` | `care.reminder` | ні |
| `group-feedback-requested` | `care.feedback-request` «Оцініть, будь ласка, захід {date}. Це анонімно» | так |

- Міграція Notifications `CareGroupTemplates`: три шаблони × `inapp` і `email`, тексти без «психолог», «БСТ», назви
  заходу й імен; посилання в `UserNotifications` — `/care/bookings` (сторінка «Мої записи», яку фронтенд розширює
  реєстраціями). `CareTemplateCodes` + `Waitlisted`, `SeatConfirmed`, `FeedbackRequest`; `AllowedModelKeys` не змінюється.
  Тексти погодити з психологами й комунікаціями (питання 4 BRD).
- **Джоби.** Нових джоб немає.
  - `psych-reminders` (`PsychJobs.RunReminders`): друга гілка по `group_registration` (`registered`, заняття `published`,
    тогл `psych.groups`), ті самі зміщення й правила «запізнілого» нагадування, позначка й подія `GroupReminderDue` в
    одній транзакції; конфлікт `xmin` паралельного прогону — пропуск, як для записів.
  - `psych-retention` — див. нижче.

### Ретенція (БВ-9, PR 1)

- Заняття з датою проведення (`starts_at` за Києвом) старшою за `psych.retention.years` — фізично, через відстеження EF
  (у `psych.change_log`), разом із реєстраціями й оцінками (каскад у БД; оцінки — не `Entity`, видаляються каскадом).
- Скасовані заняття й реєстрації `cancelled_*`/`session_cancelled` — через `psych.cancelled-booking-retention-days`
  (90, нижня межа 90) від `cancelled_at`. Чернетки, що так і не були опубліковані, — через 90 днів після `starts_at`.
- Незавершені заняття → `held`/`unmarked` (див. «Правила»).
- **Виправлення наявної умови:** клієнт видаляється лише якщо немає консультацій, записів **і групових реєстрацій**
  (FK `Restrict` інакше зірвав би нічну джобу). Тест.
- Підсумковий рядок `purge` з `entity_type = group_session`, кількостями й id; `GET /retention/pending` показує заняття
  (`code`, дата, без імен).

### Безпека й персональні дані (SDR-0001)

| SDR-0001 | Як виконано |
|---|---|
| п. 1 Ролі БД | Усе в `psych` (лише `hrm_psych`); `PsychRoleGrants` без змін |
| п. 2 Шифрування | Посилання на зустріч, підсумок ведучого, коментарі анкети — AES-GCM ключем Psychology з AAD `psych.<таблиця>:<id>:<поле>`; учасник — через `client` (HMAC, шифровані ім'я й ідентичність) |
| п. 3 Ізоляція | Назовні лише сигнали `care.*` (одержувач, дата, час, формат). Без нових ребер, контрактів, подій поза `psych`; без Development/LMS, Calendar, `.ics`, Reports (ADR-0026) |
| п. 4 Логи | Тіла `/api/v1/psych` не логуються; у логах лише id і коди; `change_log` без значень (`AuditValues = false`) |
| п. 5 Журнал доступу | Список учасників, перегляд посилання й підсумку, оцінки, зміни, скасування, відвідування, завершення, ретенція → `psych.access_log` до віддачі даних, fail-closed (503). Запис, скасування й оцінка працівника — з `ClientKind` (HMAC, без `user_id` і IP); оцінка — з id заняття, не реєстрації |
| п. 6 Область | Працівник — лише заняття своєї аудиторії й свої реєстрації; психологи — служба; HR і керівники — нічого. Чуже → однаковий 404 |
| п. 8 Ретенція | 3 роки від заняття; скасоване — 90 днів |
| п. 9 AI | Psychology ↛ AiTasks (тест без змін); коментарі анкети ніде не обробляються автоматично |

- **Залишкові ризики:**
  - Анонс з назвою на кшталт «Група підтримки для родин загиблих» бачать усі працівники аудиторії. Для таких — `invite_only`
    (підказка в API-описі; Q-215).
  - `few` з числом вільних місць у малій аудиторії разом із відомою місткістю (психолог може назвати її в описі) дає
    кількість записаних. Ім'я — ні.
  - Анонімність оцінок — структурна (ADR-0026): за 1–2 відповідей читач БД з `hrm_psych` міг би зіставити фізичний
    порядок рядків з `change_log` реєстрацій. Інтерфейс нижче порогу нічого не показує. Коментар може сам розкривати автора.
  - Метадані сигналів у `notify` (факт «запису» на дату й час) — як у зрізі 1, з 30-денною ретенцією.
  - Компрометація `Hrm.Web`/`Worker` — ризик ADR-0014.

## Розглянуті підходи

- **Розширити `slot`/`booking` місткістю** (намір TDD зрізів 1–2). Відхилено в ADR-0026: ламає інваріант «слот — один
  запис», на якому стоять індекс, картка консультації, `no_show` і ліміт активних записів. Спільними лишилися клієнт,
  згода, журнал, нотифікатор, нагадування й ретенція — дублювання немає там, де семантика однакова.
- **Блокування рядка (`select … for update`) замість `xmin` і лічильника.** Потребує сирого SQL у кожному місці зміни
  місць; `xmin` + `Concurrency.Retry` уже є в модулі й перевірені тестами зрізів 1–2.
- **Лічильник місць через `count(*)` без колонки** — дві паралельні транзакції обидві бачать вільне місце; без
  серіалізованої ізоляції не працює.
- **Пропозиція місця з підтвердженням і строком.** Відкладено (Q-212): нова джоба й стан; автоматичний запис простіший,
  а скасувати можна одним кліком.
- **Показувати працівникам «N з M місць»** — розкриває кількість колег у малій аудиторії (ADR-0026).
- **Оцінка, прив'язана до реєстрації** — психолог і будь-хто з `hrm_psych` бачили б автора (ADR-0026).
- **Тренінги як курси Development** — участь у `develop`, яку читають `hrm_app`, керівник і HR (ADR-0018, ADR-0026).
- **Агрегати груп у `/stats` уже зараз** — розрізи БВ-7 робимо один раз у зрізі 4 на `SmallCellSuppression`.

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **TDD зрізів 1 і 2:** «та сама модель слотів з місткістю > 1» / «розширити модель записів» → окремі таблиці зі спільною
  інфраструктурою (ADR-0026).
- **БВ-5:** «підприємство/підрозділ» — лише підприємство (`enterprise_id`) і текстове місце; підрозділу немає (Q-215).
- **БВ-6:** «ведучий» поза службою — лише текст, без доступу; «список учасників» — лише психологам; «зворотний зв'язок» —
  підсумок ведучого + анонімна анкета; цільова аудиторія — підприємства.
- **БВ-11:** анкета анонімна й показується з порогом 3 — у ТЗ анонімність не згадано (припущення — підтвердити, Q-214).
- **БВ-14:** без «додавання в календар» (Q-217); «повідомлення про звільнене місце» — автоматичний запис, а не пропозиція
  (Q-212); «лише доступні місця» — доступність без місткості.
- **БВ-8:** нагадування email і в застосунку; без Teams і Telegram.
- **Прототип, екран 01:** «6 з 8 місць» бачить лише психолог; працівнику (екран 04) — «3 місця» лише коли їх ≤ 3.

## Розподіл на PR

Кожен PR містить `openapi/hrm.json`, тести, зелений `./build.sh verify` і запис у цьому TDD про відхилення.

**PR 1 — «Групові заняття в службі»** (робочий простір психолога; працівник ще нічого не бачить).

- ADR-0026 і цей TDD (окремим комітом до коду — цей коміт);
- Psychology: міграція `GroupSessions` (дві таблиці, дві послідовності, індекси), словник, `GroupSession`,
  `GroupRegistration`, `GroupRules`, `GroupSessionService` (створення з `copyFrom`, зміна, публікація, скасування,
  видалення, завершення), учасники від психолога (`source = staff`, без самозапису), відвідування, журнал, головна й
  розклад, ретенція (зокрема виправлення умови видалення клієнта), `retention/pending`, події без обробників;
- Settings: `psych.groups`, `psych.group.max-capacity`;
- архітектурні тести: нові ендпоінти з дозволом і тоглами `psych` + `psych.groups`; нові текстові поля `[Sensitive]`;
  граф і `Psychology.Contracts` без змін;
- LocalSeeder (`PsychGroupsSeed`): вигадані заняття «Сеанс БСТ» (груповий, онлайн, 8 місць), «Сеанс БСТ» (індивідуальний,
  очно, «Вінниця, каб. 12»), тренінг «Стрес-менеджмент для керівників» і вебінар «Сон і відновлення» з вигаданими
  учасниками-клієнтами.

**PR 2 — «Запис працівника й лист очікування»** (після PR 1).

- Каталог, запис, скасування, «мої реєстрації», лист очікування й просування, ліміти, повторні спроби `xmin`;
- обробники подій, міграція Notifications `CareGroupTemplates` (`care.waitlisted`, `care.seat-confirmed`), посилання в
  `UserNotifications`, `CareTemplateCodes`;
- нагадування груп у `psych-reminders`;
- Settings: `psych.groups.self-registration` і налаштування PR 2;
- наскрізний API-тест `PsychSlice3EndToEnd` (без анкети).

**PR 3 — «Анкета після заходу»** (після PR 2; найменший, можна злити з PR 2, якщо PR 2 вийде меншим за день).

- Міграція `GroupFeedback`, подія й шаблон `care.feedback-request`, ендпоінти анкети, поріг, архітектурний тест колонок
  `group_feedback`, Settings `psych.groups.feedback` і налаштування PR 3, доповнення наскрізного тесту.

## Розгортання і відкат

- **Local і CI.** Міграції лише додають (Psychology, Settings, Notifications). LocalSeeder вмикає тогли й сідить заняття.
- **PredProd/Prod.** Нових ролей БД, секретів і дозволів немає. Тогли вимкнені. Порядок: (1) PR 1–3 задеплоєні;
  (2) `psych.groups` — коли психологи погодять види занять і тексти (Q-211, Q-213); психологи заводять заняття й
  учасників самі; (3) `psych.groups.self-registration` — після погодження текстів повідомлень і Q-212, Q-215;
  (4) `psych.groups.feedback` — після Q-214.
- **Відкат.** Вимкнення тогла дає 404 на відповідні ендпоінти й зупиняє нагадування й запрошення; дані лишаються й ідуть
  під ретенцію. Відкат коду PR 3 лишає таблицю `group_feedback` (міграції лише додають); після відкату PR 2 події груп
  доставляються без обробників (повідомлень немає), доставлені повідомлення outbox видаляються через 30 днів. Відкат PR 1 вимагає й відкату виправлення ретенції клієнтів лише якщо таблиці видаляються —
  міграції `Down` у проді не виконуємо.

## Перевірка

- **Юніт** (`GroupRulesTests`):
  - доступність: місткість 8, зайнято 4/5/7/8 при порозі 3 → `available`/`few 3`/`few 1`/`full`; поріг 0 → без числа;
  - просування: звільнення за 3 год + 1 хв до початку → перший у листі `registered`, `seats_taken` без змін; за 2 год 59 хв
    → лист стоїть, `seats_taken − 1`; збільшення місткості на 2 при трьох у листі → двоє просунуто за `waitlist_seq`;
  - стани заняття й реєстрації: недопустимі переходи (завершити до кінця, відвідування до початку, `kind` після публікації,
    місткість нижче зайнятих) → коди помилок;
  - час за Києвом: «дата проведення» заняття о 00:30 за Києвом (22:30 UTC попереднього дня) — правильний день; межі
    закриття запису; перехід на літній час;
  - поріг анкети: `Settings = 1` → 3; розподіл і середнє; нижче порогу — `suppressed`.
- **Інтеграційні** (Testcontainers, Web під `hrm_app` + `hrm_psych`, `GroupSessionTests`, `GroupRegistrationTests`,
  `GroupFeedbackTests`):
  1. **Цикл психолога (PR 1):** створити чернетку → у каталозі працівника немає (404 на `getPsychGroupSessionForMe`, тіло
     побайтово як для неіснуючого id, крім `traceId`) → опублікувати → змінити час → скасувати; кожна дія — рядок
     журналу; `copyFrom` копіює анонс без учасників.
  2. **Сирі значення в БД:** посилання, підсумок, коментар — шифротекст; AAD іншого рядка не розшифровує; у колонках
     `group_*` немає відкритих `UserId` і `org.person.id` (наявний перебір колонок `psych` поширюється на нові таблиці).
  3. **Права:** `hr_admin`, `hrbp`, `it_admin`, `hiring_manager`, `recruiter`, `security` на `/groups*` → 403/404; психолог
     без рядка `staff` → 404; інший психолог: перегляд і список учасників 200, зміна, скасування, завершення → 404;
     головний — 200.
  4. **Журнал fail-closed:** підмінений `PsychAccessLogger` падає → 503 `access_log_unavailable` на списку учасників,
     `getPsychGroupSession` з посиланням, `getPsychGroupFeedback`, завершенні; без даних у відповіді.
  5. **Каталог і аудиторія (PR 2):** працівник підприємства А бачить заняття для А і для всіх, не бачить для Б і
     `invite_only` (404 однаковий); у відповіді немає `capacity`, `seatsTaken`, учасників; `few` з числом лише нижче порогу.
  6. **Гонка за останнє місце:** місткість 1, 10 паралельних `registerForPsychGroupSession` від різних працівників →
     рівно один `registered`, решта `waitlisted` (у порядку `waitlist_seq` без дірок у статусах), `seats_taken = 1`;
     місткість 1, лист вимкнено → один 201, решта 409 `session_full`.
  7. **Лист очікування:** учасник скасовує за 5 год → перший у листі `registered`, повідомлення `care.seat-confirmed`
     рівно одне; скасування за 1 год → ніхто не просунутий; психолог збільшує місткість → просування; повторний запис
     того самого клієнта → 409 `already_registered`; ліміт `max-active` → 429.
  8. **Повідомлення:** підтвердження, лист очікування, скасування заняття (і `registered`, і `waitlisted` отримують
     `care.booking-cancelled`), перенесення (двічі — два повідомлення), нагадування рівно одне кожного виду, жодного для
     `waitlisted` і скасованих; тексти й моделі в `notify` не містять назви, виду заходу, «БСТ», «психолог», імені
     ведучого (перевірка рядків `notify.*` після сценарію); повтор обробника нічого не дублює.
  9. **Завершення:** `noShowRegistrationIds` → `no_show`, решта `attended`, `extraParticipants = 4` → у картці
     `participantsTotal = attended + 4`; запрошення оцінити лише `attended` і лише з `feedback_enabled`; незавершене
     заняття через 7 днів → `held`/`unmarked` без запрошень.
  10. **Анкета (PR 3):** чужа реєстрація → 404; `no_show` → 404; повтор → 409 `feedback_given`; після 14 днів → 422; дві
      відповіді → `suppressed: true` без розподілу й коментарів; три → середнє, розподіл, коментарі; у `group_feedback`
      немає колонок `registration_id`, `client_id`, `created_at`, а `id` — версії 4 (перевірка байта версії); рядок
      журналу `feedback` містить id заняття, а не реєстрації.
  11. **Ізоляція:** після сценаріїв 1–10 у `audit.*`, `platform.outbox_message`, `develop.*`, `reports.*`, `notify.*`
      немає назв занять, id занять і реєстрацій (у `notify` — лише непрозорі ключі дедуплікації); `/psych/stats` для HR не
      змінився (порівняння зі знімком `PsychStatsEquivalenceTests`).
  12. **Ретенція:** заняття з датою 3 роки й 1 день тому видалене з реєстраціями й оцінками; свіже — ні; скасоване 91 день
      тому — видалене; клієнт лише з груповою реєстрацією не видаляється, а нічна джоба не падає (регресія FK); рядок
      `purge`; `retention/pending` показує заняття.
  13. **Ідемпотентність:** `Idempotency-Key` на `registerForPsychGroupSession` нічого не зберігає в
      `platform.idempotency_key` (як для інших `/psych`).
- **Архітектурні:** граф Psychology без змін; `Psychology.Contracts` — лише маркер; `IdempotencyRules` без змін (жоден
  `/api/v1/psych` з `WithIdempotency`); усі нові ендпоінти з дозволом і тоглом `psych.groups` (працівник — ще
  `psych.groups.self-registration`, анкета — `psych.groups.feedback`); нові текстові поля з ПД і посиланнями — `[Sensitive]`;
  `group_feedback` не `Entity` і без колонок зв'язку з учасником; шаблони `care.*` лише зі змінними `date`, `time`,
  `format`; `PsychMiscTests` — 11 тоглів.
- **Наскрізно (API).** `PsychSlice3EndToEnd`: психолог публікує груповий сеанс БСТ на 2 місця → три працівники
  записуються (двоє учасників, один у листі) → один скасовує → третій записаний автоматично й отримав повідомлення →
  нагадування → заняття відбулося, один не прийшов → (PR 3) учасник оцінює → психолог бачить `suppressed` → ще дві оцінки
  на іншому занятті → розподіл → журнал психолога показує список учасників, завершення й перегляд оцінок; HR бачить ту
  саму статистику, що й до сценарію.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Психолог створив чернетку сеансу БСТ на 8 місць | працівник відкриває каталог | заняття немає; `getPsychGroupSessionForMe` → 404, як для неіснуючого |
| 2 | Опубліковане заняття для підприємства А, вільно 2 з 8 | працівник підприємства А відкриває каталог | `availability = few`, `seatsLeft = 2`, без місткості й учасників |
| 3 | Те саме заняття | працівник підприємства Б | заняття в каталозі немає, `getPsychGroupSessionForMe` → 404 |
| 4 | Заняття на 1 місце з листом очікування | 10 працівників записуються одночасно | один `registered`, дев'ять `waitlisted`, `seats_taken = 1` |
| 5 | Учасник і троє в листі, до початку 5 год | учасник скасовує | перший у листі `registered`, отримав «Звільнилося місце…» з датою, часом і форматом, без назви |
| 6 | Те саме, до початку 2 год | учасник скасовує | ніхто не просунутий, вільне місце в каталозі |
| 7 | Працівник має 3 активні реєстрації | реєструється на четверте заняття | 429 `too_many_active` |
| 8 | Психолог відкриває список учасників | — | список з кодами (і іменами без `names-on-demand`), рядок `list` у журналі до відповіді; журнал недоступний → 503 |
| 9 | `hr_admin`, `hiring_manager`, керівник підлеглого-учасника | будь-який `/groups*`, каталог | 403/404 на `/groups*`; у каталозі — лише анонс без учасників; у кабінеті керівника нічого |
| 10 | Заняття завершено, 5 відвідали, 1 не прийшов, 4 без реєстрації | психолог дивиться картку | `participantsTotal = 9`; запрошення оцінити отримали 5 |
| 11 | Дві оцінки | психолог відкриває анкету | `responses = 2`, `suppressed = true`, без розподілу й коментарів |
| 12 | Третя оцінка | психолог відкриває анкету | середнє, розподіл, коментарі; рядок `view_feedback`; у БД рядки оцінок без зв'язку з учасниками |
| 13 | Скасування заняття з учасниками й листом | — | усі отримали «Запис … скасовано»; нагадувань більше немає |
| 14 | Будь-які сценарії вище | перевірка `audit`, `platform`, `develop`, `reports`, `notify` | слідів назв, видів, учасників і оцінок немає |
| 15 | Заняття 3-річної давності; клієнт лише з груповою реєстрацією свіжого заняття | нічна ретенція | старе заняття видалене з реєстраціями й оцінками; клієнт лишився; джоба успішна; рядок `purge` |
| 16 | Тогл `psych.groups.self-registration` вимкнено | працівник відкриває каталог | 404; психолог додає учасника сам — 201 |

## Ризики й відкриті питання

Питання винесено в [спільний список](../../../open-questions.md#психологічна-підтримка-зріз-3) (Q-211–Q-219). Пов'язані
наявні: Q-43 (колеги-психологи), Q-44 (згода), Q-45 (ретенція), Q-46 (поріг агрегатів), Q-47 (чи бачить HR факт
запису), Q-52 (Telegram).

1. **Q-211.** Що означає «БСТ», чи є в сеансах результати чи бали учасника і чи потрібні перед груповим сеансом скринінг,
   протипоказання чи індивідуальна консультація. Зараз — сеанс без результатів.
2. **Q-212.** Звільнене місце: автоматичний запис першого в листі (зараз) чи пропозиція з підтвердженням і строком; поріг
   3 год до початку.
3. **Q-213.** Хто з психологів бачить учасників групових занять: усі психологи служби (зараз) чи лише відповідальний,
   ведучий і головний.
4. **Q-214.** Анкета після заходу: анонімна (зараз) чи іменна; поріг показу 3 відповіді; чи потрібен коментар; чи
   оцінюють сеанси БСТ (зараз за замовчуванням — ні).
5. **Q-215.** Аудиторія: чи потрібна аудиторія за підрозділом, посадою чи категорією (ветерани), і які заходи робити лише
   «за запрошенням» (групи підтримки, ветеранські групи).
6. **Q-216.** Чи мають тренінги служби (наприклад, стрес-менеджмент для керівників) рахуватися як навчання в Development
   і LMS. Зараз — ні (ADR-0026).
7. **Q-217.** Чи потрібне «додати в календар» (`.ics`, Outlook) з нейтральною назвою, попри видимість календаря
   делегатам. Зараз — ні.
8. **Q-218.** Ліміти: 3 активні реєстрації, місткість до 30, лист до 20, каталог на 60 днів, запис закривається за 30 хв,
   число вільних місць — коли їх не більше 3.
9. **Q-219.** Зовнішні ведучі: чи потрібен їм доступ до списку учасників чи відвідування (зараз — ні, лише через психолога).

- **Ризик розміру PR 1.** Якщо перевищить день, ретенція й головна/розклад ідуть окремим PR 1b: вони не потрібні для
  PR 2, а тогл вимкнено.
- **Ризик регресії ретенції клієнтів.** Закрито тестом 12 у PR 1.

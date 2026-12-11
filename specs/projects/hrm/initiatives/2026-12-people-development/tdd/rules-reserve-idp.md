---
type: tdd
title: Розвиток персоналу, зріз 2 — програми й правила автопризначення за кадровими подіями, кадровий резерв на ключові посади з наступниками, готовністю й наставниками, індивідуальні плани розвитку з циклом перегляду
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: []
created: 2026-12-11
updated: 2026-12-11
---

# Розвиток персоналу, зріз 2: правила автопризначення, кадровий резерв і ІПР — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-rules-reserve-idp.md`. PRD немає. Зріз лише
бекендовий: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI». Обсяг
розраховано на команду з двох людей і три PR.

Вимоги взято з [BRD розвитку працівників](../brd.md) і [прототипу](../assets/mockup/index.html), екран 02 (таблиця
правил) і блок «Наступники на ключові посади» екрана 03:

- **БВ-4**: правила автопризначення — прийом, переведення, кадровий резерв, наставник, керівник, з дедлайнами й
  повідомленням;
- **БВ-1**, частина «програми»: працівник бачить свої програми;
- **БВ-8** без оціночних сесій: ключові посади, наступники, наставники, ІПР, успіхи в навчанні, готовність (готовий /
  через рік / понад рік);
- **БВ-6**, частина «розвиток»: кількість резервістів і наставників.

Оціночні сесії (компетенції, 360, оцінка керівника), заходи, дашборд підприємства й Telegram відкладено (див. «Не
цілі»).

Цей зріз продовжує [зріз 1](learning-assignments.md) і закриває його борги з «Не цілей»: правила (БВ-4), програми й
резерв. Власник продукту 2026-12-10: «розробляй на моках, питання виписуй окремо». Усі дані в сідах і тестах вигадані.

Рішення, на які спираємося: ADR-0005, ADR-0006, ADR-0009, ADR-0010, ADR-0016, ADR-0018, ADR-0019,
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Нове:
[ADR-0023](../../../adr/0023-learning-triggers-from-org-placement-diff.md) — тригери `hire`, `transfer`, `manager`
Development визначає щоденною звіркою власного знімка основного місця роботи з Org.

## Мета і критерій успіху

1. **Програми (БВ-1, БВ-4).** Адміністратор навчання складає програму з курсів каталогу (до 30), для кожного — вид
   (обов'язковий чи рекомендований) і строк у днях від старту. Запис на програму створює призначення всіх її курсів
   одним рішенням. Працівник у «Моєму навчанні» бачить свої програми з прогресом «пройдено N з M».
2. **Правила (БВ-4).** Адміністратор створює правило «тригер → курс або програма» з фільтром підрозділів (з піддеревом)
   і посад. Тригери: `hire`, `transfer`, `manager` (PR 1), `reserve`, `mentor` (PR 2). Кожна подія застосовує кожне
   правило рівно один раз, навіть після простою джоби чи повторного імпорту 1С. Правило діє лише на події з дати
   активації. Якщо одне правило за прохід дає понад `development.rules.confirm-above` (50) призначень, вони чекають
   підтвердження адміністратора у вхідних.
3. **Повідомлення.** Працівник отримує один лист і одне повідомлення в застосунку на програму, а не по листу на кожен
   курс. Призначення курсу правилом іде звичайним шляхом зрізу 1 (`development.assigned`).
4. **Кадровий резерв (БВ-8).** HRBP і адміністратор навчання ведуть ключові посади (посада в підрозділі) і наступників
   на них: готовність `ready_now` / `one_year` / `over_one_year`, наставник, обґрунтування, перегляди готовності з
   датою наступного. Список наступників показує прогрес навчання (програми резерву) і ІПР (`8/10`).
5. **Резерв — чутливі дані.** Працівник не бачить, що він у резерві. Керівник бачить резервістів зі своєї команди і
   наступників на ключові посади своєї області, крім посади, яку обіймає сам. Ніхто не бачить себе в резерві через
   ендпоінти резерву. Читання наступників пишеться в `audit.access_log` до відповіді (fail-closed: збій — 503).
   Обґрунтування й коментарі зашифровані.
6. **ІПР (БВ-8).** Керівник, HRBP чи адміністратор навчання складає для працівника своєї області план: цілі й дії
   (курс, програма, завдання, наставництво, проєкт), строки. Після активації працівник бачить план, підтверджує
   ознайомлення й позначає свої завдання виконаними. Курс у плані — звичайне призначення, і його проходження закриває
   дію. Перегляд кожні `development.idp.review-months` (3) місяці нагадується власнику плану.
7. **Тогли.** `development.rules`, `development.reserve`, `development.idp` за замовчуванням вимкнені, у Local їх
   вмикає LocalSeeder. Вимкнено — ендпоінти 404, вхідних немає, джоби нічого не роблять.
8. Перевірки попередніх зрізів лишаються в силі: області (чужий підрозділ — 404), `[Sensitive]`, аудит, граф модулів
   (нових ребер немає), ідемпотентність POST (ADR-0019), `./build.sh verify`.

## Як зараз

Код на `main` станом на 2026-12-11 (`be8de9f`, злиті PR 21–32).

- **Development** (зріз 1, `Modules/Development`): `course`, `assignment` (`source`: `manual`, `bulk`, `team`,
  `hr_request`; значення `rule` зарезервовано), `completion`, `reminder_step`, `learner_link`, `learning_request`,
  `assignment_batch`, `lms_exchange`. Програм, правил, резерву й ІПР немає. `AssignmentRules.ClosesAssignment`
  закриває лише призначення, створене не пізніше проходження. Ендпоінти — `Endpoints/DevelopmentEndpoints.cs`, жоден
  не має `.WithIdempotency` (білий список `Tests/Hrm.ArchitectureTests/IdempotencyRules.cs`).
- **Джоби Development** (`Application/Jobs.cs`): `development-daily` 07:30 (звірка з Org, нагадування),
  `development-sync` кожні 15 хв, `development-lms-pull`, `development-weekly`, `development-retention` 04:30.
  Кожна сутність — у власному DI-scope, keyset-сторінки по 200.
- **Org** (`Org.Contracts/EmploymentFacts.cs`):
  - `ListNewHires(from, to)` → `NewHire(EmploymentId, PersonId, DepartmentId, StartDate)`: відносини, що почались у
    вікні, коли інших активних не було;
  - `ListActiveEmployments(departmentIds, positionIds?, …)` → `ActiveEmployment(…, PositionId)`; потребує підрозділів;
  - `ListEmploymentFacts` має `IsDepartmentHead`, але не має посади;
  - `Position.Category` — довільний рядок з 1С; історії посад немає (`Employment.Update`).
- **Подій переведення немає.** `hr_event` HR Admin не реалізовано (ADR-0008, етап 2). `onboarding.newcomer-started`
  є лише для справ адаптації. Див. ADR-0023.
- **HR Admin.** Види запитів `reserve` (`ReserveForm(TargetPositionId, TargetPositionText, Readiness,
  Justification)`, готовність `ready_now`, `one_year`, `over_one_year`) і `mentor` (`MentorForm(MentorPersonId,
  PeriodFrom, PeriodTo, Goal)`) виконуються вручну (`fulfilment = manual`).
- **Recruiting** має «резерв кандидатів» (`Candidate.ReserveSince`): це зовнішні кандидати, не кадровий резерв
  працівників. Зріз його не торкається.
- **Onboarding.** Наставник новачка — `onboarding_case.mentor_user_id` (користувач, не особа).
- **Access.** Ролі `employee`, `hiring_manager`, `hrbp`, `hr_admin`, `learning_admin` (зріз 1) та інші.
  `IAccessDirectory.FindUserByEmployee`, `FindUsersByEmployees`, `FindUsersByPermission(permission, departmentIds)`.
  `ICurrentUser.EmployeeId` здебільшого порожній (Q-33).
- **Audit.** `IAccessLog.Record` / `RecordMany(entityType, ids, action, details)`. Fail-closed з кодом 503
  `access_log_unavailable` уже роблять Veterans і Psychology.
- **Вхідні.** `IPendingActionSource` реалізує `DevelopmentActionSource` (`development.request`,
  `development.lms-attention`).

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Оціночні сесії: компетенції, 360, оцінка керівника, «характеристики з оціночних сесій» | БВ-8 | Немає джерела й власника (питання прототипу «хто веде оціночні сесії?», Q-181). Модель компетенцій невідома. 360 вимагає анонімності й порогів малих груп. Найспекулятивніша модель даних зрізу. Частково закриває коментар перегляду готовності резервіста. Окремий зріз після Q-181 |
| Наставники адаптації (Onboarding) як тригер `mentor` | БВ-4 | Наставник там — користувач, а не особа (Q-33), і потрібне ребро Development → Onboarding. Тригер `mentor` спрацьовує на наставника резервіста. Q-179 |
| Передача погоджених запитів HR `reserve` і `mentor` у Development | БВ-8 | Повторює механізм `training` зрізу 1 (подія, порт, повтори, повернення) і подвоїв би PR 2. Поле `nomination.source` має зарезервоване `hr_request`. Q-182 |
| Застосування правила до тих, хто вже відповідає умові | БВ-4 | Масові призначення в день увімкнення. Для цього є масове призначення зрізу 1 з переглядом (ADR-0023) |
| Послідовність курсів у програмі (наступний відкривається після попереднього) | БВ-1 | Потрібна підтримка LMS і питання Q-177. Програма — набір курсів зі строками від старту |
| Заходи, присутність, рейтинг, «Наступний захід» | БВ-1–3, БВ-5 | Окремий зріз разом з Calendar (зріз 1) |
| Дашборд розвитку по підприємству, звіт за напрямами, порівняння підприємств | БВ-6, БВ-7 | Окремий зріз через Reports (ADR-0022). Тут лише лічильники резерву `getReserveSummary` |
| Плитка резерву в кабінеті керівника | БВ-6 | Інтерфейс може викликати `getReserveSummary` напряму; зміна ManagerCabinet не дає нової цінності зараз |
| Погодження ІПР через `IProcessEngine` (ADR-0016) | — | У BRD немає багатокрокового погодження. Досить ознайомлення працівника. Q-180 |
| AI-рекомендації курсів чи цілей ІПР | — | У BRD для цих функцій AI немає. Тексти ІПР — чутливі |
| Telegram | БВ-5 | ADR-0009, Q-13, Q-14 |

## Рішення

### Модулі й граф

Усе живе в Development (схема `develop`): RFC (розділи 2 і 5) уже відносить туди `program`, `assignment_rule`,
`talent_pool`, `successor`, `idp`.

| Дані | Модуль | Чому |
|---|---|---|
| Програми, правила, події тригерів, застосування, знімок місця роботи | Development | RFC; ADR-0023 |
| Ключові посади, номінації, перегляди готовності, ІПР | Development | RFC, розділ 5 |
| Особа, основне місце, посада, категорія посади, керівник підрозділу | Org | Копія 1С; новий метод `ListMainPlacements` |
| Листи й повідомлення | Notifications | Підписка на події Development, як у зрізі 1 |

**Нових ребер немає**: Development → Org, Access, Audit, HrAdmin і Notifications → Development уже є. Тест графа не
змінюється. Development, як і раніше, не посилається на Onboarding, Recruiting, Psychology, AiTasks, ManagerCabinet.

### Дані (схема `develop`)

**PR 1, міграція `ProgramsAndRules`:**

| Таблиця | Ключове |
|---|---|
| `program` | `id`, `title` (≤ 300), `description?` (≤ 2000), `status` (`active`, `archived`), `created_by_user_id`, `created_at`, `updated_at`, `xmin`. Індекс `(status, title)` |
| `program_course` | `program_id`, `course_id`, `position` (порядок показу), `kind` (`mandatory`, `recommended`), `due_days?` (1…730). PK `(program_id, course_id)`. До 30 рядків на програму |
| `program_enrolment` | `id`, `program_id`, `person_id`, `department_id` (знімок для області; оновлює `development-daily`), `source` (`manual`, `rule`), `source_ref?` (id правила), `started_on`, `status` (`active`, `completed`, `cancelled`), `completed_on?`, `cancelled_at?`, `cancel_reason?` (`by_admin`, `employment_ended`, `nomination_closed`), `by_user_id?`, `created_at`, `xmin`. Частковий унікальний `(program_id, person_id) where status = 'active'` |
| `assignment` (зміна) | `program_enrolment_id?` (FK); нові значення `source`: `rule`, `program`, `idp`; нове `cancel_reason`: `program_cancelled`, `idp_removed` |
| `assignment_rule` | `id`, `title` (≤ 200), `trigger` (`hire`, `transfer`, `manager`, `reserve`, `mentor`), `target` (`course`, `program`), `course_id?`, `program_id?`, `kind` (для курсу), `due_days?`, `department_ids uuid[]` (порожньо — усі; з піддеревом), `position_ids uuid[]` (порожньо — усі), `skip_if_completed` (за замовчуванням `true`), `status` (`draft`, `active`, `paused`, `archived`), `activated_on?` (київська дата першої активації), `created_by_user_id`, `updated_at`, `xmin`. Check: рівно одне з `course_id`/`program_id` |
| `placement_seen` | `person_id` PK, `employment_id`, `department_id`, `position_id`, `is_manager`, `seen_on`. Лише id (ADR-0023) |
| `trigger_event` | `id`, `trigger`, `source_ref` (унікальний), `person_id`, `employment_id?`, `department_id`, `position_id?`, `subject_id?` (номінація для `reserve`/`mentor`), `occurred_on`, `detected_at`, `processed_at?`. Індекс `(processed_at) where processed_at is null` |
| `rule_application` | `rule_id`, `trigger_event_id`, `outcome` (`assigned`, `enrolled`, `skipped_existing`, `skipped_completed`, `skipped_inactive`, `skipped_target_archived`, `held`, `discarded`), `assignment_id?`, `program_enrolment_id?`, `hold_id?`, `at`. PK `(rule_id, trigger_event_id)` — ідемпотентність |
| `rule_hold` | `id`, `rule_id`, `created_on`, `count`, `status` (`held`, `confirmed`, `discarded`), `decided_by_user_id?`, `decided_at?`, `xmin` |

**PR 2, міграція `TalentReserve`:**

| Таблиця | Ключове |
|---|---|
| `key_position` | `id`, `position_id`, `department_id` (Org), `status` (`active`, `archived`), `note?` (≤ 500, без ПД), `created_by_user_id`, `created_at`, `xmin`. Частковий унікальний `(position_id, department_id) where status = 'active'` |
| `nomination` | `id`, `key_position_id`, `person_id`, `department_id` (знімок основного підрозділу резервіста; оновлює `development-daily`), `readiness` (`ready_now`, `one_year`, `over_one_year` — коди `ReserveForm`), `mentor_person_id?`, `justification` (`[Sensitive]`, шифр, контекст `develop.nomination:{id}:justification`, ≤ 2000), `source` (`manual`; зарезервовано `hr_request`), `status` (`active`, `appointed`, `removed`), `closed_reason?` (`by_hr`, `employment_ended`, `appointed`, `key_position_archived`), `nominated_by_user_id`, `nominated_at`, `last_review_on`, `next_review_on`, `closed_at?`, `xmin`. Частковий унікальний `(key_position_id, person_id) where status = 'active'`. Індекси `(department_id, status)`, `(status, next_review_on)`, `(mentor_person_id) where status = 'active'` |
| `nomination_review` | `id`, `nomination_id`, `reviewed_on`, `readiness`, `comment` (`[Sensitive]`, шифр), `by_user_id`, `created_at`. Перший рядок пише номінація |

**PR 3, міграція `DevelopmentPlans`:**

| Таблиця | Ключове |
|---|---|
| `idp` | `id`, `person_id`, `department_id` (знімок), `nomination_id?`, `title` (≤ 200, без ПД, напр. «План розвитку 2027»), `period_from`, `period_to` (≤ 24 міс.), `status` (`draft`, `active`, `closed`, `cancelled`), `owner_user_id`, `activated_at?`, `acknowledged_at?`, `next_review_on?`, `closed_at?`, `outcome?` (`achieved`, `partially`, `not_achieved`; `[Sensitive]`), `xmin`. Частковий унікальний `(person_id) where status in ('draft','active')` |
| `idp_goal` | `id`, `idp_id`, `position`, `title` (`[Sensitive]`, шифр, ≤ 500), `due_on?`, `status` (`open`, `done`, `dropped`) |
| `idp_action` | `id`, `goal_id`, `position`, `kind` (`course`, `program`, `task`, `mentoring`, `project`), `title?` (`[Sensitive]`, шифр, ≤ 500; для `task`, `mentoring`, `project`), `course_id?`, `program_id?`, `assignment_id?`, `program_enrolment_id?`, `due_on?`, `status` (`open`, `done`, `dropped`), `done_on?`, `done_by` (`employee`, `owner`, `learning`) |
| `idp_review` | `id`, `idp_id`, `reviewed_on`, `kind` (`interim`, `final`), `comment` (`[Sensitive]`, шифр, ≤ 4000), `done_actions`, `total_actions`, `by_user_id`, `created_at` |

- Імен і посад у `develop` не зберігаємо: екрани беруть їх з Org (`GetCards`, назви посад і підрозділів).
- `[Sensitive]` поля потрапляють в `audit.change_log` лише назвою поля. Шифр — `IFieldProtector` (`v1:`), як
  `assignment.note`.
- Прогрес програми й ІПР не зберігається, а рахується: пройдені обов'язкові / усі обов'язкові призначення запису;
  виконані / не скасовані дії плану. Виняток — `program_enrolment.status = completed`: його ставить
  `development-daily`, щоб рахувати пройдені програми без перерахунку.

### Програми (PR 1)

- Програму веде `development.program.manage`. Курс LMS чи HRM — будь-який `active` курс каталогу. Архівований курс у
  програмі лишається, але нові записи його пропускають (`skipped_target_archived` у звіті запису).
- **Запис на програму** (`enrolLearningProgram`, до 100 осіб, `development.assignment.manage`, область — підрозділ
  кожної особи): для кожної особи один `program_enrolment` і призначення кожного курсу з `source = program`,
  `program_enrolment_id`, дедлайном `started_on + due_days` (далі `course.default_due_days`, далі
  `development.default-due-days`). Курс, уже активно призначений особі, не дублюється: наявне призначення лишається
  поза програмою й рахується в прогресі програми за `course_id`. Відповідь: створено, уже в програмі, неактивні,
  пропущені курси.
- **Скасування запису** скасовує незавершені призначення запису (`program_cancelled`). Пройдене лишається.
- **Завершення.** `development-daily` ставить `completed`, коли всі обов'язкові курси програми пройдено (призначенням
  запису або іншим, що закрилось після `started_on`).
- **Зміна складу програми** діє лише на нові записи. Чинні записи не перебудовуються (Q-177).
- **Нагадування.** Для призначень із `program_enrolment_id` крок `assigned` пишеться зі статусом `program` (нова
  константа `ReminderStatuses.Program`), і подія `development.assigned` не публікується. Замість неї — одна
  `development.program-assigned(ProgramEnrolmentId)`. Кроки `due_soon` і `overdue` працюють для кожного курсу, як у
  зрізі 1.
- **«Моє навчання».** `getMyLearning` отримує групу `programs[]`: `enrolmentId`, `title`, `startedOn`, `status`,
  `mandatoryDone`, `mandatoryTotal`, `courses[]` (id призначень). Поле додається, наявні не змінюються.

### Правила й тригери (PR 1, ADR-0023)

**Визначення тригерів** — джоба `development-triggers` (07:00, перед `development-daily`):

1. `hire`: `ListNewHires(today − development.rules.hire-lookback-days, today)`. Подія `hire:{employmentId}`,
   `occurred_on` = дата початку. Майбутній прийом (дата початку після сьогодні) з'явиться в день виходу.
2. Новий метод Org `IEmploymentFacts.ListMainPlacements(afterPersonId, take, today)` →
   `MainPlacement(PersonId, EmploymentId, DepartmentId, PositionId, PositionCategory?, IsDepartmentHead, StartDate)`:
   основне активне місце (найпізніший початок, як `GetPlacements`), keyset за `person_id`, сторінки по 500.
3. `is_manager` = `IsDepartmentHead` або `PositionCategory` (без регістру) у `development.rules.manager-categories`.
4. Для кожної особи сторінки:
   - запису в `placement_seen` немає → створити. Якщо прийом у вікні lookback і `is_manager` — ще подія
     `manager:{employmentId}`;
   - посада змінилась → `transfer:{employmentId}:{positionId}`, `occurred_on` = сьогодні;
   - `is_manager` став `true` → `manager:{employmentId}`; став `false` — лише оновити знімок;
   - лише підрозділ змінився — оновити знімок без події (Q-176);
   - особи, якої немає серед активних, видаляються з `placement_seen` (повторний прийом — знову `hire`).
5. **Перший прохід** (`placement_seen` порожня) лише заповнює знімок: подій `transfer` і `manager` немає. `hire` —
   так, але правила відсіють події до своєї активації.

Подія вставляється `insert … on conflict (source_ref) do nothing`.

**Застосування** — `development-sync` (кожні 15 хв) бере `trigger_event` з `processed_at is null` сторінками по 200;
кожна подія — власний DI-scope і транзакція:

1. Активні правила з тим самим `trigger` і `activated_on <= occurred_on`.
2. Фільтр: підрозділ події в піддереві `department_ids` (піддерева кешуються на прохід), посада події в
   `position_ids`. Для `reserve` посада — посада ключової посади, підрозділ — резервіста; для `mentor` — посада й
   підрозділ наставника.
3. Особа неактивна (`GetPlacements`) → `skipped_inactive`. Ціль архівована → `skipped_target_archived`. Курс уже
   активно призначено або програма вже активна → `skipped_existing`. `skip_if_completed` і є проходження курсу (для
   програми — `completed` запис) → `skipped_completed`.
4. Інакше — призначення (`source = rule`, `source_ref` = id правила, вид і строк з правила, строк від сьогодні) або
   запис на програму (`source = rule`). Рядок `rule_application` з тим самим PK — у тій самій транзакції.
5. `processed_at` ставиться, коли кожне підхоже правило має рядок.

**Захист від масового спрацювання.** До створення призначень прохід рахує нові застосування кожного правила. Якщо
їх більше за `development.rules.confirm-above` (50), створюється `rule_hold`, а застосування пишуться з `held` і
`hold_id`. Вхідна дія `development.rules-hold` показує «Правило <назва>: N призначень чекають підтвердження».
`confirmLearningRuleHold` переводить їх у чергу (наступний прохід створює призначення), `discardLearningRuleHold` —
у `discarded`. Призначення з `held` не створюються, доки немає рішення.

**Життєвий цикл правила.** `draft → active ⇄ paused → archived`. `activated_on` ставиться при першій активації й не
змінюється. Після активації `trigger` і ціль незмінні (422 `rule_locked`): потрібне інше правило. Фільтр, строк, вид
і `skip_if_completed` змінюються з версією (`xmin`) і діють на ще не застосовані події. Пауза й архів не скасовують
створених призначень. Тригери `reserve` і `mentor` до PR 2 дають 422 `rule_trigger_unavailable`.

**Область.** Правило з порожнім `department_ids` створює лише адміністратор з областю «все». Інакше кожен підрозділ
фільтра має бути в області `development.rule.manage`, інакше 404 `department_not_found`.

### Кадровий резерв (PR 2)

- **Ключова посада** — пара (посада Org, підрозділ Org). Створення: посада має хоч одну штатну одиницю в підрозділі
  (`IOrgOverview.GetStaffing`), інакше 422 `key_position_invalid`. Обіймає її той, у кого основне активне місце з
  цією посадою в цьому підрозділі (`ListActiveEmployments([dept], [position])`); таких може бути кілька або нуль.
- **Номінація.** Резервіст — активний працівник підприємства ключової посади (`GetEnterpriseDepartments`), не той,
  хто її обіймає, не більше `development.reserve.max-successors` (5) активних на посаду (422
  `reserve_successors_limit`). Обов'язкові `readiness` і `justification`. `next_review_on` =
  сьогодні + `development.reserve.review-months` (12). У тій самій транзакції — `nomination_review` і подія тригера
  `reserve:{nominationId}`.
- **Пошук резервіста** — `searchReserveCandidates?keyPositionId=&q=` (від 3 символів, до 20 рядків, `SearchInDepartments`
  у підрозділах підприємства).
- **Наставник** — активний працівник, не сам резервіст. Встановлення чи зміна дає подію тригера
  `mentor:{nominationId}:{mentorPersonId}` для наставника. Наставників рахує `getReserveSummary`.
- **Перегляд готовності** (`reviewReserveNomination`): нова готовність, коментар, `next_review_on` (за замовчуванням
  +12 міс.). Рядок `nomination_review`.
- **Закриття.** Вручну (`by_hr`); `development-daily`: відносини закінчились → `employment_ended`; основне місце
  резервіста збіглося з ключовою посадою → `appointed` (статус `appointed`); архів ключової посади →
  `key_position_archived`. Закриття номінації не скасовує навчання: записи на програми лишаються, адміністратор може
  їх скасувати (`cancelLearningProgramEnrolment`, причина `nomination_closed`).
- **Прогрес у списку наступників:** `learning` — пройдено / усього обов'язкових у записах на програми, створених
  правилами `reserve` для цієї номінації (`trigger_event.subject_id`); `idp` — виконано / усього дій активного ІПР
  резервіста (PR 3; до нього `null`).

### ІПР (PR 3)

- **Створення** (`createDevelopmentPlan`): особа в області `development.idp.manage`, не сам автор (422
  `idp_self_forbidden`). Один `draft`/`active` план на особу: інакше 409 `idp_already_open` з `idpId`.
  `nominationId` — необов'язковий, лише номінація цієї особи в області автора.
- **Зміст** (`updateDevelopmentPlan`): уся структура цілей і дій одним PUT з `version`. До `development.idp.max-goals`
  (10) цілей і `development.idp.max-actions-per-goal` (10) дій. Елемент без `id` створюється, відсутній у тілі — у
  `draft` видаляється, в `active` стає `dropped`. Дія `course`/`program` має `courseId`/`programId` з каталогу.
- **Активація** (`activateDevelopmentPlan`): ≥ 1 ціль і ≥ 1 дія; `next_review_on` = сьогодні +
  `development.idp.review-months` (3). Дії `course` створюють призначення (`source = idp`, `kind = mandatory`,
  строк — `due_on` дії або період плану), дії `program` — запис на програму. Нова дія курсу в активному плані — те
  саме одразу. Подія `development.idp-activated`.
- **Виконання дій.** `course`/`program` закриваються автоматично: призначення `completed` чи запис `completed`
  (`done_by = learning`, `development-daily`). `task`, `mentoring`, `project` позначає працівник
  (`completeMyDevelopmentAction`) або власник (`owner`). Вилучена дія курсу скасовує незавершене призначення
  (`idp_removed`).
- **Ознайомлення** (`acknowledgeMyDevelopmentPlan`): `acknowledged_at`. Без нього план працює (Q-180).
- **Перегляд** (`reviewDevelopmentPlan`): коментар, `next_review_on` (за замовчуванням + 3 міс.), знімок прогресу.
  **Закриття** (`closeDevelopmentPlan`): `outcome`, підсумковий перегляд `final`. **Скасування** — лише з `draft` або з
  причиною в коментарі перегляду.
- **Власник** — автор плану. Якщо його обліковий запис неактивний або підрозділ плану вийшов з його області,
  нагадування й вхідна дія переходять до власників `development.idp.manage` у підрозділі плану
  (`FindUsersByPermission`), а `transferDevelopmentPlan` дозволяє взяти план собі.
- Звільнення → `development-daily` ставить `cancelled`, призначення скасовуються правилом зрізу 1.

### Видимість і журнал доступу

| Хто | Що бачить | Перевірка |
|---|---|---|
| Працівник (`development.learning.self`) | Свої програми; свій активний і закриті ІПР з цілями, діями, переглядами й підсумком (Q-180). Резерву — ні: немає ендпоінта, `nominationId` у `/me/idp` не віддається | `person_id = ICurrentUser.EmployeeId`; без зв'язку (Q-33) — порожньо |
| Керівник (`hiring_manager`: `development.reserve.read`, `development.idp.manage`) | Номінації, де резервіст у його області або ключова посада в його області, **крім посад, які обіймає сам**. Без `justification` і коментарів переглядів. ІПР своєї області з текстами | `IDataScope.DepartmentIds` за `nomination.department_id` / `key_position.department_id` / `idp.department_id` |
| HRBP, адміністратор навчання (`development.reserve.manage`, `development.idp.manage`) | Ключові посади й номінації області з обґрунтуванням і переглядами; ІПР області | Область ролі за `key_position.department_id`; номінація з резервістом поза областю видна через ключову посаду |
| Будь-хто | Себе в резерві не бачить і свою номінацію не змінює; свій ІПР — лише через `/me` | Фільтр `person_id <> EmployeeId` у SQL; прямий запит — 404 |
| Колеги, інші | Нічого | 404, не 403 |

**Журнал доступу** (`IAccessLog`, рядок пишеться до формування відповіді, збій — 503 `access_log_unavailable` без
даних):

| Ендпоінт | `entityType`, `action` | Коли |
|---|---|---|
| `getReserveKeyPosition`, `listReserveNominations` | `develop.nomination`, `reserve_list` (`RecordMany` id номінацій сторінки, у `details` — фільтр і кількість) | Завжди, якщо є рядки |
| `getReserveNomination` | `develop.nomination`, `reserve_view` | Завжди |
| `getDevelopmentPlan` | `develop.idp`, `idp_view` | Якщо дивиться не сам працівник |

Списки ключових посад (`listReserveKeyPositions`: ПІБ лише тих, хто обіймає посаду, кількості наступників і найкраща
готовність), лічильники `getReserveSummary` і список ІПР без текстів журнал не пишуть. Відповіді з ПІБ, готовністю чи
текстами мають `Cache-Control: no-store` (фільтр групи `/development` уже ставить його всім).

### Права й ролі (міграції Access, «припущення — підтвердити», Q-178, Q-180)

| Дозвіл | Ролі | Область | PR |
|---|---|---|---|
| `development.program.manage` | `learning_admin` | — (програми без ПД) | 1 |
| `development.rule.manage` | `learning_admin` | підрозділ або «все» | 1 |
| `development.reserve.read` | `hiring_manager` | підрозділ | 2 |
| `development.reserve.manage` | `hrbp`, `learning_admin` | підрозділ | 2 |
| `development.idp.manage` | `hiring_manager`, `hrbp`, `learning_admin` | підрозділ | 3 |

Програми читаються з `development.catalog.read`, запис на програму — `development.assignment.manage` (зріз 1). Свій ІПР
— `development.learning.self`. `hr_admin` резерву й ІПР не бачить (Q-178).

### Події, вхідні й повідомлення

Події `Development.Contracts` несуть лише id і коди:

| Подія | Шаблон | Кому | Канали | PR |
|---|---|---|---|---|
| `development.program-assigned(ProgramEnrolmentId)` | `development.program-assigned` | працівник | email, in-app | 1 |
| `development.idp-activated(IdpId)` | `development.idp-activated` | працівник | email, in-app | 3 |
| `development.idp-review-due(IdpId, UserId)` | `development.idp-review-due` | власник плану | email, in-app | 3 |
| `development.plans-purged(IdpIds)` | — | Notifications видаляє повідомлення | — | 3 |

- `ILearningNoticeDirectory` отримує `Program(enrolmentId)` → назва програми, кількість курсів, найближчий строк,
  підрозділ, користувач (`IsActive`) і `Plan(idpId)` → назва плану, період, дата перегляду, підрозділ, користувачі
  працівника й власника. Без цілей, дій, ПІБ і зв'язку з резервом.
- Білий список ключів моделі `development.*` доповнюється `program`, `plan`. Лист власнику ІПР без ПІБ: «Перегляд
  плану розвитку · <підрозділ> · до <дата>» з посиланням.
- Резерв повідомлень не надсилає: ні резервісту, ні керівнику (листи — канал витоку, SDR-0001).
- Дедуплікація: `development:program:{enrolmentId}`, `development:idp:{idpId}:activated`,
  `development:idp:{idpId}:review:{next_review_on}`.

**Вхідні** (`DevelopmentActionSource`, заголовки без ПІБ):

| Kind | Кому | Строк | Заголовок | PR |
|---|---|---|---|---|
| `development.rules-hold` | `development.rule.manage`, чия область покриває фільтр правила | `created_on` + `development.request-days` | «Правило <назва>: N призначень чекають підтвердження» | 1 |
| `development.reserve-review` | `development.reserve.manage` в області ключової посади; одна дія на ключову посаду | мін. `next_review_on` | «Перегляд резерву: <посада> · <підрозділ>», «наступників: N» | 2 |
| `development.idp-review` | власник плану (або запасні, див. «Власник») | `next_review_on` | «Перегляд ІПР · <підрозділ>» | 3 |

Дії `reserve-review` і `idp-review` з'являються за `development.reserve.review-notice-days` (14) і
`development.idp.review-notice-days` (7) днів до строку. Тест реалізацій `IPendingActionSource` не змінюється.

### Тогли й налаштування (ADR-0006)

| Ключ | Тип | За замовчуванням | Навіщо | PR |
|---|---|---|---|---|
| `development.rules` | тогл (потребує `development`) | вимкнено; Local — увімкнено | Програми, правила, `development-triggers`, застосування в `development-sync` | 1 |
| `development.reserve` | тогл (потребує `development`) | вимкнено; Local — увімкнено | Ключові посади, номінації, тригери `reserve`/`mentor`, вхідні перегляду | 2 |
| `development.idp` | тогл (потребує `development`) | вимкнено; Local — увімкнено | ІПР, `/me/idp`, повідомлення й вхідні ІПР | 3 |
| `development.rules.hire-lookback-days` | налаштування | 14 (1…60) | Вікно прийомів для `hire` | 1 |
| `development.rules.confirm-above` | налаштування | 50 (1…5000) | Поріг підтвердження застосувань правила за прохід | 1 |
| `development.rules.manager-categories` | налаштування (кадрова політика) | `""` (кодів категорій через кому) | Ознака «керівник» крім керівника підрозділу | 1 |
| `development.reserve.max-successors` | налаштування | 5 (1…20) | Активні наступники на ключову посаду | 2 |
| `development.reserve.review-months` | налаштування | 12 (1…36) | Строк наступного перегляду готовності | 2 |
| `development.reserve.review-notice-days` | налаштування | 14 | Коли з'являється вхідна дія | 2 |
| `development.idp.review-months` | налаштування | 3 (1…12) | Цикл перегляду ІПР | 3 |
| `development.idp.review-notice-days` | налаштування | 7 | Вхідна дія й лист власнику | 3 |
| `development.idp.max-goals`, `development.idp.max-actions-per-goal` | налаштування | 10, 10 | Межі плану | 3 |

Значення за замовчуванням — у коді й у міграції Settings (`on conflict do nothing`). Некоректне значення — значення за
замовчуванням і попередження в журнал з ключем. Вимкнений `development.reserve` вимикає й тригери `reserve`/`mentor`:
їхні правила не застосовуються, події лишаються непрочитаними до ввімкнення. Вимкнений `development.rules` залишає
події тригерів у черзі: після ввімкнення вони застосуються, якщо прийом ще в межах lookback.

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Коли | Тогл | Що | PR |
|---|---|---|---|---|
| `development-triggers` (нова) | 07:00 | `development` + `development.rules` | Звірка `placement_seen` з Org, події `hire`/`transfer`/`manager` | 1 |
| `development-sync` (наявна) | кожні 15 хв | + `development.rules` | Застосування подій тригерів і підтверджених `rule_hold` | 1 |
| `development-daily` (наявна) | 07:30 | `development` | + завершення записів на програми й підрозділ запису (PR 1); закриття номінацій і підрозділ резервіста (PR 2); дії ІПР з навчання, скасування ІПР звільнених, крок `idp-review-due` (PR 3) | 1–3 |
| `development-retention` (наявна) | 04:30 | завжди | + строки нижче | 1–3 |

Кожна особа, подія, номінація й план — у власному DI-scope; keyset-сторінки до кінця. Логи — лише id, коди й
кількості.

### Ретенція (припущення — підтвердити, Q-183)

- `trigger_event` і `rule_application` — 365 днів після обробки; `rule_hold` — 365 днів після рішення;
  `placement_seen` — поки особа активна.
- Записи на програми — як призначення зрізу 1: `development.retention-years-after-exit` (3) роки після звільнення.
- Номінації й перегляди: закриті — 3 роки після `closed_at`; усе — 3 роки після звільнення.
- ІПР з цілями, діями й переглядами: 3 роки після звільнення; подія `development.plans-purged`.

### Ендпоінти й назви OpenAPI

Усі в `/api/v1/development` з `.RequireFeature("development")`, `.RequirePermission`, `no-store`. Створювальні POST мають
`.WithIdempotency(required: false)` (ADR-0019) і природний захист (частковий унікальний індекс чи перевірка стану);
білий список `IdempotencyRules` доповнюється. PUT і дії зі станом приймають `version` (`xmin`); конфлікт — 409
`concurrency`.

**PR 1 — програми й правила** (тогл `development.rules`, крім читання програм у `getMyLearning`):

| Метод і шлях | `operationId` | Дозвіл | Ідемп. |
|---|---|---|---|
| `GET /programs?q=&status=&cursor=` | `listLearningPrograms` | `development.catalog.read` | — |
| `GET /programs/{id}` | `getLearningProgram` | `development.catalog.read` | — |
| `POST /programs` | `createLearningProgram` | `development.program.manage` | так |
| `PUT /programs/{id}` | `updateLearningProgram` | `development.program.manage` | — |
| `POST /programs/{id}/archive` · `/restore` | `archiveLearningProgram` · `restoreLearningProgram` | `development.program.manage` | — |
| `POST /programs/{id}/enrolments` `{personIds[], startedOn?}` | `enrolLearningProgram` | `development.assignment.manage` | так |
| `GET /program-enrolments?programId=&departmentId=&status=&cursor=` | `listLearningProgramEnrolments` | `development.assignment.manage` | — |
| `POST /program-enrolments/{id}/cancel` | `cancelLearningProgramEnrolment` | `development.assignment.manage` | — |
| `GET /rules?trigger=&status=&cursor=` | `listLearningRules` | `development.rule.manage` | — |
| `GET /rules/{id}` | `getLearningRule` | `development.rule.manage` | — |
| `POST /rules` | `createLearningRule` | `development.rule.manage` | так |
| `PUT /rules/{id}` | `updateLearningRule` | `development.rule.manage` | — |
| `POST /rules/{id}/activate` · `/pause` · `/archive` | `activateLearningRule` · `pauseLearningRule` · `archiveLearningRule` | `development.rule.manage` | — |
| `GET /rules/{id}/applications?outcome=&cursor=` | `listLearningRuleApplications` | `development.rule.manage` | — |
| `GET /rule-holds?status=` | `listLearningRuleHolds` | `development.rule.manage` | — |
| `POST /rule-holds/{id}/confirm` · `/discard` | `confirmLearningRuleHold` · `discardLearningRuleHold` | `development.rule.manage` | — |
| `GET /me` (наявний) | `getMyLearning` | `development.learning.self` | — |

**PR 2 — резерв** (тогл `development.reserve`):

| Метод і шлях | `operationId` | Дозвіл | Ідемп. |
|---|---|---|---|
| `GET /reserve/summary?departmentId=` | `getReserveSummary` | `reserve.read` або `reserve.manage` | — |
| `GET /reserve/key-positions?departmentId=&coverage=none\|not_ready\|ready&cursor=` | `listReserveKeyPositions` | `reserve.read` або `reserve.manage` | — |
| `GET /reserve/key-positions/{id}` | `getReserveKeyPosition` | `reserve.read` або `reserve.manage` (`access_log`) | — |
| `POST /reserve/key-positions` `{positionId, departmentId, note?}` | `createReserveKeyPosition` | `reserve.manage` | так |
| `POST /reserve/key-positions/{id}/archive` | `archiveReserveKeyPosition` | `reserve.manage` | — |
| `GET /reserve/candidates?keyPositionId=&q=` | `searchReserveCandidates` | `reserve.manage` | — |
| `GET /reserve/nominations?departmentId=&readiness=&reviewDue=&cursor=` | `listReserveNominations` | `reserve.read` або `reserve.manage` (`access_log`) | — |
| `GET /reserve/nominations/{id}` | `getReserveNomination` | `reserve.read` або `reserve.manage` (`access_log`) | — |
| `POST /reserve/nominations` `{keyPositionId, personId, readiness, justification, mentorPersonId?}` | `createReserveNomination` | `reserve.manage` | так |
| `PUT /reserve/nominations/{id}/mentor` `{mentorPersonId?, version}` | `setReserveNominationMentor` | `reserve.manage` | — |
| `POST /reserve/nominations/{id}/reviews` `{readiness, comment, nextReviewOn?, version}` | `reviewReserveNomination` | `reserve.manage` | так |
| `POST /reserve/nominations/{id}/close` `{comment?, version}` | `closeReserveNomination` | `reserve.manage` | — |

**PR 3 — ІПР** (тогл `development.idp`):

| Метод і шлях | `operationId` | Дозвіл | Ідемп. |
|---|---|---|---|
| `GET /idps?departmentId=&status=&reviewDue=&cursor=` | `listDevelopmentPlans` | `development.idp.manage` | — |
| `GET /idps/{id}` | `getDevelopmentPlan` | `development.idp.manage` (`access_log`) | — |
| `POST /idps` `{personId, title, periodFrom, periodTo, nominationId?}` | `createDevelopmentPlan` | `development.idp.manage` | так |
| `PUT /idps/{id}` `{title, periodFrom, periodTo, goals[], version}` | `updateDevelopmentPlan` | `development.idp.manage` | — |
| `POST /idps/{id}/activate` · `/cancel` · `/transfer` | `activateDevelopmentPlan` · `cancelDevelopmentPlan` · `transferDevelopmentPlan` | `development.idp.manage` | — |
| `POST /idps/{id}/actions/{actionId}/complete` | `completeDevelopmentAction` | `development.idp.manage` | — |
| `POST /idps/{id}/reviews` `{comment, nextReviewOn?, version}` | `reviewDevelopmentPlan` | `development.idp.manage` | так |
| `POST /idps/{id}/close` `{outcome, comment, version}` | `closeDevelopmentPlan` | `development.idp.manage` | так |
| `GET /me/idp` | `getMyDevelopmentPlan` | `development.learning.self` | — |
| `POST /me/idp/acknowledge` | `acknowledgeMyDevelopmentPlan` | `development.learning.self` | — |
| `POST /me/idp/actions/{actionId}/complete` | `completeMyDevelopmentAction` | `development.learning.self` | — |

**Схеми:** `LearningProgramDto` (`id`, `title`, `description`, `status`, `courses[]` (`courseId`, `title`, `kind`,
`dueDays`, `archived`), `version`), `LearningProgramPage`, `LearningProgramBody`, `LearningProgramEnrolBody`,
`LearningProgramEnrolResultDto` (`created`, `alreadyEnrolled`, `inactive`, `skippedCourses`),
`LearningProgramEnrolmentDto`, `LearningProgramEnrolmentPage`, `MyLearningProgramDto`, `LearningRuleDto`,
`LearningRuleBody`, `LearningRulePage`, `LearningRuleApplicationDto` (`person` (`id`, `fullName`, `department`),
`trigger`, `occurredOn`, `outcome`, `assignmentId`, `programEnrolmentId`), `LearningRuleApplicationPage`,
`LearningRuleHoldDto`; `ReserveSummaryDto` (`keyPositions`, `covered`, `readyNow`, `withoutSuccessors`, `nominees`,
`mentors`, `reviewOverdue`), `ReserveKeyPositionDto` (`id`, `position`, `department`, `holders[]`, `successors`,
`bestReadiness`, `status`, `version`), `ReserveKeyPositionPage`, `ReserveKeyPositionDetailDto` (+ `successors[]`:
`ReserveSuccessorDto` — `nominationId`, `person`, `readiness`, `mentor`, `learning` (`done`, `total`), `idp` (`done`,
`total`) або `null`, `nextReviewOn`), `ReserveNominationDto` (+ `justification` і `reviews[]` лише для
`reserve.manage`), `ReserveNominationPage`, `ReserveNominationBody`, `ReserveReviewBody`, `ReserveCandidateDto`;
`DevelopmentPlanDto` (`id`, `person`, `title`, `period`, `status`, `owner`, `acknowledgedAt`, `nextReviewOn`,
`progress`, `outcome`, `goals[]` → `DevelopmentGoalDto` → `actions[]` → `DevelopmentActionDto`, `reviews[]`,
`version`), `DevelopmentPlanPage`, `DevelopmentPlanBody`, `DevelopmentPlanReviewBody`, `DevelopmentPlanCloseBody`,
`MyDevelopmentPlanDto` (без `nominationId`, `owner` — лише ім'я).

**Коди помилок:**

| Код | Статус | Де |
|---|---|---|
| `program_not_found`, `rule_not_found`, `rule_hold_not_found`, `key_position_not_found`, `nomination_not_found`, `idp_not_found`, `person_not_found`, `department_not_found` | 404 | чужа область і відсутній об'єкт — однаково |
| `program_title_invalid`, `program_courses_invalid` (0 або > 30, дублі, неактивний курс), `due_days_invalid` | 422 | програми |
| `program_archived`, `program_already_enrolled` (з `enrolmentId`) | 409 | запис на програму |
| `people_required`, `people_too_many` (> 100) | 422 | запис на програму |
| `rule_trigger_invalid`, `rule_trigger_unavailable`, `rule_target_invalid`, `rule_filter_invalid`, `rule_locked`, `rule_status_invalid` | 422 | правила |
| `rule_hold_decided` | 409 | повторне рішення |
| `key_position_invalid`, `key_position_exists` (409, з `keyPositionId`) | 422/409 | ключові посади |
| `reserve_successors_limit`, `reserve_person_invalid` (неактивний, власник посади, поза підприємством), `reserve_mentor_invalid`, `readiness_invalid`, `justification_required` | 422 | номінації |
| `nomination_exists` (з `nominationId`), `nomination_closed` | 409 | номінації |
| `idp_self_forbidden`, `idp_period_invalid`, `idp_too_many_goals`, `idp_too_many_actions`, `idp_action_invalid`, `idp_empty`, `outcome_invalid`, `comment_required` | 422 | ІПР |
| `idp_already_open` (з `idpId`), `idp_status_invalid`, `idp_action_not_completable` | 409 | ІПР |
| `concurrency` | 409 | версія |
| `access_log_unavailable` | 503 | журнал доступу |
| `idempotency_*` | 409/422 | ADR-0019 |

**Для інтерфейсу:** прогрес — «N з M»; готовність — «готовий», «через рік», «понад рік»; `holders` порожній —
«вакантна»; `idp: null` — «немає ІПР». У списку наступників керівника немає обґрунтування — це не помилка.

### Безпека й персональні дані (SDR-0001)

- **Резерв.** Готовність і обґрунтування — кадрова оцінка. Обґрунтування й коментарі зашифровані, читання — з
  журналом доступу fail-closed, без листів, без вхідних з ПІБ, без подій з іменами. Працівник себе в резерві не бачить.
- **ІПР.** Цілі, дії, коментарі — шифр. Чужий план — з журналом доступу. Тексти не потрапляють у події, повідомлення,
  логи й AI-задачі. У ІПР не пишемо даних психологічних консультацій: Development на Psychology не посилається, у
  полях немає категорії «психологія», підказка інтерфейсу попереджає.
- **Знімок місця роботи** — лише id. Події тригерів — без ПІБ.
- **Публічний хост** `hrm_public` не має доступу до `develop` (як і раніше).

## Розглянуті підходи

- **Тригери з подій Org, HR Admin чи Onboarding.** Відхилено в ADR-0023: подій переведення немає, `hr_event` не
  реалізовано, `newcomer-started` не покриває всіх прийомів.
- **Правило з довільною умовою (вираз, JSON-логіка).** Відхилено: фільтр «підрозділи + посади» покриває прототип
  (екран 02). Вираз ускладнює валідацію й перегляд.
- **Застосовувати правила одразу при виявленні в `development-triggers`.** Відхилено: тригери `reserve` і `mentor`
  народжуються в API. Одна черга `trigger_event` і один обробник у `development-sync` дають ту саму ідемпотентність
  для всіх тригерів.
- **Програма як шаблон, що розгортається в окремі призначення без запису.** Відхилено: працівнику потрібен прогрес
  програми (БВ-1), правилам — «уже в програмі».
- **Резерв як прапорець «у резерві» на особі** (як `ReserveSince` у Recruiting). Відхилено: БВ-8 вимагає наступників
  на конкретні посади з готовністю.
- **Зберігати резерв в HR Admin поруч із запитами `reserve`.** Відхилено: RFC відносить `talent_pool` і `successor`
  до Development; навчальна програма наступників — правило Development.
- **ІПР як дерево окремих ендпоінтів CRUD для цілей і дій.** Відхилено: один PUT з версією плану простіший для
  конкурентних змін двох авторів і для інтерфейсу.
- **Оцінка компетенцій у ІПР.** Відхилено разом з оціночними сесіями (Не цілі).
- **Журнал доступу на список ключових посад.** Відхилено: там лише ті, хто обіймає посаду (довідкові дані Org), і
  лічильники. Журнал — там, де видно резервістів.

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **БВ-4.** Тригер «наставник» — лише наставник резервіста, не наставник адаптації (Q-179). Дата переведення — день
  виявлення (ADR-0023).
- **БВ-8.** Немає «характеристик з оціночних сесій». Куратор не моделюється (Q-179).
- **БВ-6.** Лише лічильники резерву через `getReserveSummary`; плитки кабінету й дашборда немає.
- **RFC, розділ 2.** «Кандидата прийнято → Development призначає курси адаптації» — замість події прийом виявляє
  звірка з Org (ADR-0023).
- **RFC, розділ 5.** `course_assignment` → `assignment` (зріз 1); `talent_pool` → `key_position` + `nomination`;
  `successor` → `nomination`; додано `program_course`, `program_enrolment`, `placement_seen`, `trigger_event`,
  `rule_application`, `rule_hold`, `nomination_review`, `idp_goal`, `idp_action`, `idp_review`.
- **Зріз 1.** `assignment.source` отримує `rule`, `program`, `idp`; крок нагадування `assigned` для програм має
  статус `program`. Решта контрактів зрізу 1 не змінюється.

## Розподіл на PR

Кожен PR містить `openapi/hrm.json`, тести, зелений `./build.sh verify` і запис у цьому TDD про відхилення.

**PR 1 — «Програми й правила»** (найбільша цінність на моках: БВ-4 для прийому, переведення й керівника).

- ADR-0023 і цей TDD (окремим комітом до коду);
- Org: `IEmploymentFacts.ListMainPlacements` і `MainPlacement`;
- Development: міграція `ProgramsAndRules`; програми, запис і скасування; правила, `placement_seen`, `trigger_event`,
  `rule_application`, `rule_hold`; джоба `development-triggers`; застосування в `development-sync`; завершення записів
  у `development-daily`; `programs[]` у `getMyLearning`; вхідні `development.rules-hold`;
- подія й шаблон `development.program-assigned`, `ILearningNoticeDirectory.Program`;
- Access: `development.program.manage`, `development.rule.manage`; Settings: тогл `development.rules` і
  `development.rules.*`; білий список `IdempotencyRules`;
- LocalSeeder: програма «Адаптація механізатора (вигадана)» і активні правила `hire` і `transfer` на зразок
  оргструктури; зразок Org з одним вигаданим переведенням між двома імпортами.

**PR 2 — «Кадровий резерв»** (залежить від PR 1: тригери `reserve`, `mentor`).

- міграція `TalentReserve`; ключові посади, номінації, перегляди, наставник, закриття, пошук резервістів;
- видимість з виключенням себе й власника посади, журнал доступу fail-closed;
- тригери `reserve`/`mentor` у правилах (знімається `rule_trigger_unavailable`); прогрес навчання наступника;
- `development-daily`: закриття номінацій і підрозділ резервіста; вхідні `development.reserve-review`;
- Access: `development.reserve.*`; Settings: тогл `development.reserve`, `development.reserve.*`;
- LocalSeeder: три ключові посади (одна без наступників), чотири номінації з різною готовністю.

**PR 3 — «ІПР»** (залежить від PR 1; з PR 2 — лише поле `idp` у списку наступників, яке до PR 2 не показується).

- міграція `DevelopmentPlans`; план, цілі, дії, активація, перегляди, закриття, передача власника; `/me/idp`;
- дії `course`/`program` через призначення й записи PR 1; закриття дій з навчання в `development-daily`;
- події `development.idp-activated`, `development.idp-review-due`, `development.plans-purged`, шаблони,
  `ILearningNoticeDirectory.Plan`; вхідні `development.idp-review`;
- Access: `development.idp.manage`; Settings: тогл `development.idp`, `development.idp.*`; ретенція;
- LocalSeeder: активний ІПР резервіста з трьома цілями й діями всіх видів.

## Розгортання і відкат

- **Local і CI.** Міграції лише додають: Development (три міграції, нові колонки `assignment` з `null`), Access
  (дозволи), Settings (тогли й налаштування, `on conflict do nothing`), Notifications (шаблони). LocalSeeder вмикає
  тогли й заповнює вигадані дані.
- **PredProd/Prod.** Тогли вимкнені. Порядок: (1) `development.rules`, спершу правила в `draft`; перший прохід
  `development-triggers` заповнює знімок без подій; далі активація правил; (2) `development.reserve` після відповіді
  на Q-178; (3) `development.idp` після Q-180.
- **Відкат.** Вимкнути тогл: ендпоінти 404, джоби нічого не роблять, вхідні порожні. Дані лишаються. Після
  ввімкнення `development-triggers` наздоганяє: прийоми — у межах lookback, переведення й керівники — за різницею
  знімка; події не дублюються (унікальний `source_ref`, PK застосування). Відкат коду PR 1 безпечний: код зрізу 1
  читає `assignment.source` як рядок, а нова колонка `program_enrolment_id` допускає `null`.

## Перевірка

- **Юніт.**
  - Детектор тригерів на таблицях-прикладах: перший прохід без подій; зміна посади → `transfer`; лише підрозділ — без
    події; стала керівником підрозділу → `manager`; категорія з налаштування без регістру; звільнення → рядок
    знімка видалено; повторний прийом → `hire`.
  - Фільтр правила: піддерево, порожні фільтри, посада ключової посади для `reserve`, наставника для `mentor`.
  - Результати застосування: усі `skipped_*`, `activated_on` пізніше події, поріг `confirm-above` (рівно 50 — без
    утримання, 51 — з ним).
  - Переходи станів правила, номінації, ІПР; дедлайни програми на межах Києва (`FakeTimeProvider`).
  - Прогрес програми й ІПР, зокрема з курсом, призначеним поза програмою.
  - Білий список ключів шаблонів `development.*`.
- **Інтеграційні (Testcontainers).**
  1. Два імпорти Org з переведенням між ними → один `transfer`, одне призначення правила; третій прохід нічого не
     додає. Повтор `development-sync` → без дублів.
  2. Прийом із датою до активації правила → без призначення; після → призначення з `source = rule`.
  3. Правило з 60 застосуваннями → `rule_hold`, вхідна дія, призначень немає; `confirm` → 60 призначень; повторний
     `confirm` → 409 `rule_hold_decided`.
  4. Запис на програму з трьох курсів, один уже призначено → два нових призначення, одна подія
     `development.program-assigned`, жодної `development.assigned`; проходження всіх обов'язкових → `completed`.
  5. Номінація → подія `reserve` → правило з програмою наступників → запис; наставник → правило `mentor` → курс
     наставнику; прогрес у `getReserveKeyPosition`.
  6. Керівник, що обіймає ключову посаду, не бачить її наступників (404 на картку, немає в списку); бачить свого
     підлеглого в резерві на іншу посаду без обґрунтування; HRBP бачить обґрунтування.
  7. Працівник-резервіст: `listReserveNominations` і `getReserveNomination` власної номінації → порожньо / 404;
     `getMyDevelopmentPlan` без `nominationId`.
  8. Збій `IAccessLog` → 503 `access_log_unavailable` на `getReserveKeyPosition`, `getReserveNomination`,
     `getDevelopmentPlan`; дані не віддано.
  9. Призначення резервіста на ключову посаду в Org → `appointed`; звільнення → `employment_ended` і `cancelled` ІПР.
  10. ІПР: активація створює призначення курсу; проходження закриває дію; працівник позначає `task`, а `course` → 409
      `idp_action_not_completable`; `development-daily` у день `next_review_on − 7` → одна вхідна дія й один лист
      власнику без ПІБ; власник неактивний → дія в HRBP підрозділу.
  11. Повтор `createReserveNomination` з тим самим `Idempotency-Key` → та сама відповідь; без ключа → 409
      `nomination_exists`.
  12. Тогли вимкнено → 404, порожні вхідні, джоби повертають 0. `development.reserve` вимкнено → правила `reserve`
      не застосовуються, події чекають.
  13. Ретенція: номінація, закрита 3 роки тому, і ІПР звільненого 3 роки тому видалені; `plans-purged` чистить
      повідомлення.
- **Архітектурні.** Нових ребер немає. `Justification`, `Comment`, `Title` цілей і дій, `Outcome` — `[Sensitive]`.
  Події без рядків, крім кодів. Кожен ендпоінт має дозвіл і тогл. `.WithIdempotency` — лише на ендпоінтах з таблиці.
  У збірці немає рядків `psych`.
- **Наскрізно (API).** Тест `DevelopmentSlice2EndToEnd`: імпорт Org з новим працівником → `development-triggers` →
  `development-sync` → програма адаптації в `getMyLearning`; номінація з програмою наступників і ІПР → рядок
  наступника з `learning` і `idp`.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Активне правило `hire` → програма «Адаптація» для підрозділу А, працівник прийнятий у підрозділ А вчора | `development-triggers`, потім `development-sync` | один запис на програму, призначення всіх курсів, один лист `program-assigned`; повторний запуск нічого не додає |
| 2 | Правило `transfer` для посади «Агроном» | у 1С працівника переведено з «Помічника агронома» на «Агронома» | наступного дня призначено курс правила з `source = rule` |
| 3 | `placement_seen` порожня, у Org 3 000 працівників | перший прохід `development-triggers` | 3 000 рядків знімка, жодної події `transfer` чи `manager` |
| 4 | 1С перейменувала посаду 200 працівникам | прохід правила `transfer` | `rule_hold` на 200, вхідна дія адміністратору, призначень немає |
| 5 | Правило активоване 2026-12-15 | прийом з датою 2026-12-10 | `hire` подія є, застосування немає |
| 6 | Ключова посада «Головний агроном» у підрозділі Б, 5 активних наступників | шоста номінація | 422 `reserve_successors_limit` |
| 7 | Керівник обіймає ключову посаду | `getReserveKeyPosition` своєї посади | 404 |
| 8 | Працівник у резерві | будь-який ендпоінт `/reserve/*` про себе | 404 або порожньо; лист про номінацію не надсилається |
| 9 | Журнал доступу недоступний | `getReserveNomination` | 503 `access_log_unavailable`, даних немає |
| 10 | Активний ІПР з `next_review_on` через 7 днів | `development-daily` двічі | одна вхідна дія й один лист власнику без ПІБ |
| 11 | Дія ІПР «курс» | працівник проходить курс | дія `done`, `done_by = learning`; прогрес плану й рядка наступника зростає |
| 12 | Керівник створює ІПР для себе | `createDevelopmentPlan` | 422 `idp_self_forbidden` |
| 13 | Тогл `development.rules` вимкнено | `GET /development/rules` | 404; `development-triggers` повертає 0 |

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md), розділ «Розвиток персоналу,
зріз 2»):

1. **Q-176.** Які правила потрібні; що таке «переведення» (зміна посади чи й підрозділу) і «керівник» (керівник
   підрозділу, які категорії посад 1С); чи призначати тим, хто прийшов до активації правила.
2. **Q-177.** Програми: чи потрібна послідовність курсів, чи перебудовувати чинні записи після зміни складу, коли
   програма вважається пройденою.
3. **Q-178.** Кадровий резерв: хто веде (HRBP, відділ розвитку, `hr_admin`), що таке ключова посада, скільки
   наступників, як часто переглядати готовність, чи бачить працівник себе в резерві, чи бачить власник посади своїх
   наступників.
4. **Q-179.** Наставники й куратори: хто такий «куратор» у БВ-8; чи мають наставники адаптації отримувати
   «Майстерність наставника» автоматично.
5. **Q-180.** ІПР: хто створює й погоджує, чи потрібне ознайомлення чи підпис працівника, цикл перегляду, чи бачить
   працівник коментарі переглядів і підсумок.
6. **Q-181.** Оціночні сесії: чи існують, хто веде, модель компетенцій, де зараз результати, чи потрібне 360 з
   анонімністю.
7. **Q-182.** Запити HR `reserve` і `mentor`: передавати в Development чи лишити ручними.
8. **Q-183.** Строки зберігання номінацій і ІПР після закриття та після звільнення.
9. Пов'язані: Q-33, Q-80, Q-100, Q-104.

**Технічні ризики.**

- **Без зв'язку користувача з особою (Q-33)** працівник не бачить програм і ІПР, а `idp_self_forbidden` і виключення
  себе з резерву не спрацюють для такого користувача. Обхід: для користувача без `EmployeeId` ендпоінти резерву й ІПР
  перевіряють лише область; ризик записано для Q-33.
- **Якість категорій посад 1С.** Порожні чи різні коди — тригер `manager` спрацює лише для керівників підрозділів.
- **Перейменування посад у 1С** виглядатиме як масове переведення. Захищає `rule_hold`.
- **Розмір PR 1.** Найбільший з трьох. Якщо не вміщується в день, програми й запис ідуть першим PR, правила — другим
  (PR 2 і PR 3 зсуваються).

---
type: tdd
title: Розвиток персоналу, зріз 2 — програми й правила автопризначення за кадровими подіями, кадровий резерв на ключові посади з наступниками й готовністю, індивідуальні плани розвитку з циклом перегляду
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/33, https://github.com/Serhiimozhovyi/HRM/pull/34, https://github.com/Serhiimozhovyi/HRM/pull/37]
created: 2026-12-11
updated: 2026-12-11
---

# Розвиток персоналу, зріз 2: правила автопризначення, кадровий резерв і ІПР — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-rules-reserve-idp.md`. PRD немає. Зріз лише
бекендовий: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI». Обсяг
розраховано на команду з двох людей і три PR.

Вимоги взято з [BRD розвитку працівників](../brd.md) і [прототипу](../assets/mockup/index.html), екран 02 (таблиця
правил) і блок «Наступники на ключові посади» екрана 03:

- **БВ-4**: правила автопризначення — прийом, переведення, керівник, з дедлайнами й повідомленням. Тригери «кадровий
  резерв» і «наставник» відкладено (див. «Не цілі»);
- **БВ-1**, частина «програми»: працівник бачить свої програми;
- **БВ-8** без оціночних сесій: ключові посади, наступники, наставник як запис, ІПР, успіхи в навчанні, готовність
  (готовий / через рік / понад рік);
- **БВ-6**, частина «розвиток»: кількість резервістів і наставників.

Цей зріз продовжує [зріз 1](learning-assignments.md) і закриває його борги з «Не цілей»: правила, програми, резерв.
Власник продукту 2026-12-10: «розробляй на моках, питання виписуй окремо». Усі дані в сідах і тестах вигадані.

Рішення, на які спираємося: ADR-0005, ADR-0006, ADR-0009, ADR-0010, ADR-0016, ADR-0018, ADR-0019,
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Нове:
[ADR-0023](../../../adr/0023-learning-triggers-from-org-placement-diff.md) — тригери `hire`, `transfer`, `manager`
Development визначає звіркою власного знімка основного місця роботи з Org.

## Мета і критерій успіху

1. **Програми (БВ-1, БВ-4).** Адміністратор навчання складає програму з курсів каталогу (до 30), для кожного — вид
   (обов'язковий чи рекомендований) і строк у днях від старту. Запис на програму створює призначення всіх її курсів
   одним рішенням. Працівник у «Моєму навчанні» бачить свої програми з прогресом «пройдено N з M».
2. **Правила (БВ-4).** Адміністратор створює правило «тригер → курс або програма» з фільтром підрозділів (з піддеревом)
   і посад. Тригери: `hire`, `transfer`, `manager`. Кожна подія застосовує кожне правило не більше одного разу, навіть
   після простою джоби чи повторного імпорту 1С. Правило діє лише на події, виявлені після його активації. Якщо один
   прохід виявлення дає понад `development.rules.confirm-above` (50) подій `transfer` і `manager`, увесь прохід чекає
   підтвердження адміністратора у вхідних. Прийоми не чекають ніколи.
3. **Повідомлення.** Працівник отримує один лист і одне повідомлення в застосунку на програму, а не по листу на кожен
   курс. Призначення курсу правилом іде звичайним шляхом зрізу 1 (`development.assigned`).
4. **Кадровий резерв (БВ-8).** HRBP і адміністратор навчання ведуть ключові посади (посада в підрозділі) і наступників
   на них: готовність `ready_now` / `one_year` / `over_one_year`, наставник (запис для HR), обґрунтування, перегляди
   готовності з датою наступного. Список наступників показує навчання (пройдено за рік, прострочено) і ІПР (`8/10`).
5. **Резерв — чутливі дані.** Працівник ніяк не дізнається з HRM, що він у резерві: немає ендпоінта, листа,
   повідомлення, вхідної дії, автопризначення чи посилання з ІПР. Ніхто, з будь-якою роллю, не бачить себе в резерві й
   наступників на посаду, яку обіймає сам. Користувач без зв'язку з особою (Q-33) резерву не бачить, крім ролей
   `development.reserve.manage`. Читання наступників пишеться в `audit.access_log` до відповіді (збій — 503).
   Обґрунтування й коментарі зашифровані.
6. **ІПР (БВ-8).** Керівник, HRBP чи адміністратор навчання складає для працівника своєї області план: цілі й дії
   (курс, програма, завдання, наставництво, проєкт), строки. Після активації працівник бачить план і підтверджує
   ознайомлення, після зміни змісту — знову. Курс у плані — звичайне призначення, його проходження закриває дію.
   Решту дій позначає виконаними той, хто веде план. Перегляд кожні `development.idp.review-months` (3) місяці
   нагадується власнику плану.
7. **Тогли.** `development.rules`, `development.reserve`, `development.idp` за замовчуванням вимкнені, у Local їх
   вмикає LocalSeeder. Вимкнено — ендпоінти 404, вхідних немає, джоби подій не пишуть.
8. Перевірки попередніх зрізів лишаються в силі: області (чужий підрозділ — 404), `[Sensitive]`, аудит, граф модулів
   (нових ребер немає), ідемпотентність POST (ADR-0019), `./build.sh verify`.

## Як зараз

Код на `main` станом на 2026-12-11 (`be8de9f`, злиті PR 21–32).

- **Development** (зріз 1): `course`, `assignment` (`source`: `manual`, `bulk`, `team`, `hr_request`), `completion`,
  `reminder_step`, `learner_link`, `learning_request`, `assignment_batch`, `lms_exchange`. Програм, правил, резерву й
  ІПР немає. Ендпоінти — `Endpoints/DevelopmentEndpoints.cs`, жоден не має `.WithIdempotency` (білий список
  `Tests/Hrm.ArchitectureTests/IdempotencyRules.cs`). `listLearningTeam` (`GET /team?q=`, `development.team.read`:
  `hiring_manager`, `hrbp`, `learning_admin`) шукає активних працівників області через `IOrgOverview.ListEmployees` і
  віддає `personId`, ПІБ, посаду й лічильники навчання (`CompletedYear`, `Overdue`).
- **Джоби Development:** `development-daily` 07:30, `development-sync` кожні 15 хв, `development-retention` 04:30.
- **Org** (`Org.Contracts/EmploymentFacts.cs`, `Infrastructure/EmploymentFacts.cs`, `Domain/OrgEntities.cs`):
  - `ListNewHires(from, to)` → `NewHire(EmploymentId, PersonId, DepartmentId, StartDate)`, **без посади**; відносини,
    що почались у вікні, коли попередні закінчились раніше ніж за день до початку. Викликає HR Admin (`DeadlineJobs`);
  - `GetPlacements` і `ListActiveEmployments` беруть основним місцем найпізніший початок, потім менший id;
  - `Employment.EmploymentType` (`main`, `internal_part_time`, `external_part_time`, `seasonal`, `other`; `null` —
    невідомо) є, але основне місце за ним не визначається;
  - посада відносин — через штатну одиницю: `StaffingUnit.Update(departmentId, positionId, …)` змінює посаду всім
    відносинам на одиниці без сліду. Історії посад і датованих змін немає;
  - імпорт (`OrgImport`) зіставляє рядки за `(Source, ExtRef)`. Відносин, яких немає у файлі, не закриває й не
    видаляє: вони лишаються активними. Інші ext_ref чи інше `Source` дають нові id особи, відносин, посад;
  - `org.imported(ImportId, Source, Processed, Failed)` публікується через outbox у транзакції імпорту. Reports уже
    підписаний (`OrgImportedSnapshotHandler`) і бере `pg_try_advisory_lock`. Масове видалення строкових умов імпорт
    зупиняє 409 до повтору з `ConfirmDeletes`.
- **Подій переведення немає.** `hr_event` HR Admin не реалізовано (ADR-0008, етап 2). Див. ADR-0023.
- **HR Admin:** запити `reserve` (готовність `ready_now`, `one_year`, `over_one_year`) і `mentor` — вручну.
  **Access:** `ICurrentUser.EmployeeId` здебільшого порожній (Q-33). **Audit:** fail-closed 503 через `IAccessLog`
  уже роблять Veterans і Psychology.

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Тригери `reserve` (включення в резерв) і `mentor` (призначення наставником) | БВ-4 | Призначення курсу «програма наступників» чи «майстерність наставника» надсилає лист і показує курс у «Моєму навчанні» — працівник дізнається про номінацію, а наставник — про резервіста. Повернемось після відповіді на Q-178 «чи знає резервіст». Уточнення 2026-12-22: такі правила є, але лише пропонують навчання координатору ([доповнення](#доповнення-2026-12-22-правила-для-резерву-й-наставників-бв-4)) |
| Оціночні сесії: компетенції, 360, оцінка керівника | БВ-8 | Немає джерела й власника (Q-181). Окремий зріз |
| Наставники адаптації (Onboarding) | БВ-4 | Наставник там — користувач, а не особа (Q-33), потрібне ребро Development → Onboarding. Q-179 |
| Передача погоджених запитів HR `reserve` і `mentor` у Development | БВ-8 | Повторює механізм `training` зрізу 1. `nomination.source` має зарезервоване `hr_request`. Q-182 |
| Застосування правила до тих, хто вже відповідає умові | БВ-4 | Масові призначення в день увімкнення. Для цього є масове призначення зрізу 1 з переглядом |
| Послідовність курсів у програмі | БВ-1 | Потрібна підтримка LMS і Q-177. Відхилення від зрізу 1 записано там |
| Заходи, дашборд, звіт за напрямами, плитка резерву в кабінеті, Telegram, AI-рекомендації | БВ-1–3, БВ-5–7 | Окремі зрізи (Calendar, Reports); ADR-0009. Тут лише `getReserveSummary` |
| Погодження ІПР через `IProcessEngine`, підсумкова оцінка, передача плану, самопозначення дій працівником | БВ-8 | Скорочено на рев'ю дизайну. Q-180 |

## Рішення

### Модулі й граф

Усе живе в Development (схема `develop`): RFC (розділи 2 і 5) уже відносить туди `program`, `assignment_rule`,
`talent_pool`, `successor`, `idp`. Org отримує новий метод `IEmploymentFacts.ListMainPlacements`. Notifications
підписується на нові події Development, як у зрізі 1. **Нових ребер немає**: Development → Org, Access, Audit і
Notifications → Development уже є. Development підписується на `org.imported` (контракт Org, ребро є).

### Дані (схема `develop`)

**PR 1, міграція `ProgramsAndRules`:**

| Таблиця | Ключове |
|---|---|
| `program` | `id`, `title` (≤ 300), `description?` (≤ 2000), `status` (`active`, `archived`), `created_by_user_id`, `created_at`, `updated_at`, `xmin` |
| `program_course` | `program_id`, `course_id`, `position`, `kind` (`mandatory`, `recommended`), `due_days?` (1…730). PK `(program_id, course_id)`. До 30 рядків |
| `program_enrolment` | `id`, `program_id`, `person_id`, `department_id` (знімок для області), `source` (`manual`, `rule`), `source_ref?` (id правила), `started_on`, `status` (`active`, `completed`, `cancelled`), `completed_on?`, `cancelled_at?`, `cancel_reason?` (`by_admin`, `employment_ended`), `by_user_id?`, `created_at`, `xmin`. Частковий унікальний `(program_id, person_id) where status = 'active'` |
| `assignment` (зміна) | `program_enrolment_id?` (FK); нові `source`: `rule`, `program`, `idp`; нові `cancel_reason`: `program_cancelled`, `idp_removed` |
| `assignment_rule` | `id`, `title` (≤ 200), `trigger` (`hire`, `transfer`, `manager`; `reserve`, `mentor` дають лише пропозицію), `target` (`course`, `program`), `course_id?`, `program_id?`, `kind`, `due_days?`, `department_ids uuid[]`, `position_ids uuid[]`, `skip_if_completed` (`true`), `status` (`draft`, `active`, `paused`, `archived`), `first_activated_at?`, `activated_at?` (остання активація), `created_by_user_id`, `updated_at`, `xmin`. Check: рівно одне з `course_id`/`program_id` |
| `placement_seen` | `person_id` PK, `employment_id`, `department_id`, `position_id`, `is_manager`, `seen_at`. Індекс `(position_id, department_id)`. Лише id |
| `trigger_run` | `id`, `reason` (`schedule`, `org_imported`), `started_at`, `finished_at?`, `status` (`running`, `finished`, `held`, `confirmed`, `discarded`, `failed`), `hires`, `transfers`, `managers`, `decided_by_user_id?`, `decided_at?`, `xmin`. Індекс `(status)` |
| `trigger_event` | `id`, `run_id`, `trigger`, `source_ref` (унікальний), `person_id`, `employment_id`, `department_id`, `position_id`, `prev_position_id?`, `occurred_on`, `detected_at`, `processed_at?`. Індекс `(run_id, processed_at)` |
| `rule_application` | `rule_id`, `trigger_event_id`, `outcome` (`assigned`, `enrolled`, `skipped_existing`, `skipped_completed`, `skipped_inactive`, `skipped_stale`, `skipped_target_archived`), `assignment_id?`, `program_enrolment_id?`, `at`. PK `(rule_id, trigger_event_id)` |

**PR 2, міграція `TalentReserve`:**

| Таблиця | Ключове |
|---|---|
| `key_position` | `id`, `position_id`, `department_id`, `status` (`active`, `archived`), `note?` (≤ 500, без ПД), `created_by_user_id`, `created_at`, `xmin`. Частковий унікальний `(position_id, department_id) where status = 'active'` |
| `nomination` | `id`, `key_position_id`, `person_id`, `department_id` (знімок підрозділу резервіста), `readiness` (`ready_now`, `one_year`, `over_one_year`), `mentor_person_id?`, `justification` (`[Sensitive]`, шифр, ≤ 2000), `source` (`manual`; зарезервовано `hr_request`), `status` (`active`, `appointed`, `removed`), `closed_reason?` (`by_hr`, `employment_ended`, `appointed`, `key_position_archived`), `nominated_by_user_id`, `nominated_at`, `last_review_on`, `next_review_on`, `closed_at?`, `xmin`. Частковий унікальний `(key_position_id, person_id) where status = 'active'`. Індекси `(department_id, status)`, `(status, next_review_on)` |
| `nomination_review` | `id`, `nomination_id`, `reviewed_on`, `readiness`, `comment` (`[Sensitive]`, шифр), `by_user_id`, `created_at`. Перший рядок пише номінація |

**PR 3, міграція `DevelopmentPlans`:**

| Таблиця | Ключове |
|---|---|
| `idp` | `id`, `person_id`, `department_id` (знімок), `nomination_id?`, `title` (≤ 200, без ПД), `period_from`, `period_to` (≤ 24 міс.), `status` (`draft`, `active`, `closed`, `cancelled`), `owner_user_id`, `activated_at?`, `content_changed_at?`, `acknowledged_at?`, `next_review_on?`, `closed_at?`, `xmin`. Частковий унікальний `(person_id) where status in ('draft','active')` |
| `idp_goal` | `id`, `idp_id`, `position`, `title` (`[Sensitive]`, шифр, ≤ 500), `due_on?`, `status` (`open`, `done`, `dropped`) |
| `idp_action` | `id`, `goal_id`, `position`, `kind` (`course`, `program`, `task`, `mentoring`, `project`), `title?` (`[Sensitive]`, шифр, ≤ 500), `course_id?`, `program_id?`, `assignment_id?`, `program_enrolment_id?`, `due_on?`, `status` (`open`, `done`, `dropped`), `done_on?`, `done_by` (`user`, `learning`), `done_by_user_id?` |
| `idp_review` | `id`, `idp_id`, `reviewed_on`, `closing` (bool), `comment` (`[Sensitive]`, шифр, ≤ 4000), `done_actions`, `total_actions`, `by_user_id`, `created_at` |

- Імен і посад у `develop` не зберігаємо: екрани беруть їх з Org.
- `[Sensitive]` поля в `audit.change_log` — лише назвою поля. Шифр — `IFieldProtector` (`v1:`), як `assignment.note`.
- Прогрес програми й ІПР рахується, а не зберігається. Виняток — `program_enrolment.status = completed`.

### Програми (PR 1)

- Програму веде `development.program.manage`. Курс — будь-який `active` курс каталогу. Архівований курс у програмі
  лишається, але нові записи його пропускають.
- **Запис на програму** (`enrolLearningProgram`, до 100 осіб, `development.assignment.manage`, область — підрозділ
  кожної особи): один `program_enrolment` і призначення кожного курсу з `source = program`, дедлайн
  `started_on + due_days` (далі `course.default_due_days`, далі `development.default-due-days`). Курс, уже активно
  призначений особі, не дублюється й рахується в прогресі програми за `course_id`. Відповідь: створено, уже в
  програмі, неактивні, пропущені курси.
- **Скасування запису** скасовує незавершені призначення запису (`program_cancelled`). Пройдене лишається.
- **Завершення.** `development-daily` ставить `completed`, коли всі обов'язкові курси пройдено (призначенням запису або
  іншим, що закрилось після `started_on`).
- **Зміна складу програми** діє лише на нові записи (Q-177).
- **Нагадування.** Для призначень із `program_enrolment_id` крок `assigned` пишеться зі статусом `program` (нова
  константа `ReminderStatuses.Program`) без `development.assigned`. Замість неї — одна
  `development.program-assigned(ProgramEnrolmentId)`. Кроки `due_soon` і `overdue` — для кожного курсу, як у зрізі 1.
- **«Моє навчання».** `getMyLearning` отримує `programs[]`: `enrolmentId`, `title`, `startedOn`, `status`,
  `mandatoryDone`, `mandatoryTotal`, `courses[]`. Поле додається, наявні не змінюються.
- Назва програми потрапляє в лист працівнику. Підказка інтерфейсу: не називати програми «резерв», «наступники».

### Правила й тригери (PR 1, ADR-0023)

**Виявлення** — `TriggerDetector`. Запускає джоба `development-triggers` о 07:00 і обробник `org.imported` (outbox):
після імпорту правила спрацьовують того ж дня. Обидва беруть `pg_try_advisory_lock(develop.triggers)`; зайнято —
пропуск (наступний запуск наздожене). Рядок `running`, старший за 30 хв, наступний запуск ставить у `failed`.

1. Тогл `development` вимкнено — нічого. Інакше створити `trigger_run` (`running`). Знімок оновлюється завжди, події
   пишуться лише з увімкненим `development.rules` (`emit`). Вимкнено — знімок свіжий, і після ввімкнення не буде
   масових «переведень» за час вимкнення.
2. Прийоми: `ListNewHires(today − development.rules.hire-lookback-days (60), today)` у словник за `PersonId`. Контракт
   `NewHire` не змінюється: посаду й підрозділ прийому бере той самий прохід з `MainPlacement` особи.
3. Новий метод Org `IEmploymentFacts.ListMainPlacements(afterPersonId, take, today)` →
   `MainPlacement(PersonId, EmploymentId, DepartmentId, PositionId, PositionCategory?, IsDepartmentHead, StartDate)`.
   Основне місце серед активних сьогодні відносин: спершу `EmploymentType = main`, далі найпізніший початок, далі
   менший id. Keyset за `person_id`, сторінки по 500. Тип зайнятості невідомий — правило `GetPlacements`.
4. `is_manager` = `IsDepartmentHead` або категорія посади (без регістру) у `development.rules.manager-categories`.
   За замовчуванням налаштування порожнє: у v1 «керівник» — лише керівник підрозділу.
5. Для кожної особи сторінки (`emit` — лише з увімкненим `development.rules`):
   - є в словнику прийомів → подія `hire:{employmentId}`, `occurred_on` = дата початку, посада й підрозділ — з
     основного місця. Прийом особи, якої немає серед активних, події не дає;
   - рядка в `placement_seen` немає → створити; якщо є прийом у вікні й `is_manager` — ще `manager:{employmentId}`;
   - посада змінилась → `transfer:{employmentId}:{positionId}` з `prev_position_id`, `occurred_on` = сьогодні;
   - `is_manager` став `true` → `manager:{employmentId}`; став `false` — лише оновити знімок;
   - лише підрозділ чи `employment_id` змінились — оновити знімок без події (Q-176).
6. **Видалення неактивних під keyset.** Після кожної сторінки з межами `(prev, last]` (для першої `prev` = мінімальний
   uuid) — `delete from placement_seen where person_id > prev and person_id <= last and person_id <> all(сторінки)`.
   Після останньої сторінки — `delete … where person_id > last`. Порожня перша сторінка при непорожньому знімку —
   помилка проходу (`failed`), знімок не чіпаємо: порожня відповідь Org не стирає знімок. Імпорт посеред проходу може
   пропустити особу: її рядок зникне й наступного дня з'явиться як новий, без події (`hire` не дублюється —
   `source_ref`).
7. **Перший прохід** (`placement_seen` порожня) лише заповнює знімок: `transfer` і `manager` немає, `hire` — так.
8. **Запобіжник проходу** (дзеркало `ConfirmDeletes` імпорту Org). Якщо `transfers + managers` проходу більше за
   `development.rules.confirm-above` (50) і є хоч одне активне правило `transfer` чи `manager`, прохід завершується
   зі статусом `held` замість `finished`. Знімок оновлено, події записано, але `transfer` і `manager` цього проходу
   не застосовуються до рішення. Одна вхідна дія `development.rules-run-held`. `confirmLearningTriggerRun` →
   `confirmed`; `discardLearningTriggerRun` → `discarded`, подіям `transfer`/`manager` проходу ставиться
   `processed_at` без застосувань. Прийоми проходу не утримуються ніколи. Кожен утриманий прохід — окреме рішення:
   наступні проходи йдуть своїм шляхом, а пізнє підтвердження захищає повторна перевірка (`skipped_stale`).
9. Кінець: `finished_at`, лічильники, статус. Подія вставляється `insert … on conflict (source_ref) do nothing`.

**Застосування** — `development-sync` (кожні 15 хв, `development.rules`) бере події з `processed_at is null`, чий
прохід має `finished_at`, і статус `finished` чи `confirmed` (для `hire` — будь-який завершений), сторінками по 200.
Кожна подія — власний DI-scope і транзакція:

1. Правила зі статусом `active` на момент застосування, з тим самим `trigger` і `activated_at <= detected_at`.
2. Фільтр: підрозділ події в піддереві `department_ids` (кеш на прохід), посада події в `position_ids`.
3. Повторна перевірка на момент застосування (затримка після утримання чи паузи): особа неактивна (`GetPlacements`) →
   `skipped_inactive`; поточний рядок `placement_seen` уже інший (для `transfer` — інша посада, для `manager` —
   `is_manager = false`) → `skipped_stale`. Ціль архівована → `skipped_target_archived`. Курс уже активно
   призначено або програма активна → `skipped_existing`. `skip_if_completed` і є проходження → `skipped_completed`.
4. Інакше — призначення (`source = rule`, `source_ref` = id правила, вид і строк з правила від сьогодні) або запис на
   програму. Рядок `rule_application` — у тій самій транзакції.
5. `processed_at` ставиться, коли кожне підхоже правило має рядок.

**Життєвий цикл правила.** `draft → active ⇄ paused → archived`. `first_activated_at` ставиться раз; `activated_at` —
при кожній активації. Після першої активації `trigger` і ціль незмінні (422 `rule_locked`). Фільтр, строк, вид і
`skip_if_completed` змінюються з версією (`xmin`) і діють на ще не застосовані події. **Пауза:** події, оброблені
під час паузи, для цього правила втрачені назавжди; після відновлення правило бере лише події, виявлені після
`activated_at`. Пауза й архів не скасовують створених призначень.

**Область.** Правило з порожнім `department_ids` створює лише адміністратор з областю «все». Інакше кожен підрозділ
фільтра — в області `development.rule.manage`, інакше 404 `department_not_found`. Рішення щодо проходу — лише
область «все».

### Кадровий резерв (PR 2)

- **Ключова посада** — пара (посада Org, підрозділ Org). Посада має хоч одну штатну одиницю в підрозділі
  (`IOrgOverview.GetStaffing`), інакше 422 `key_position_invalid`. **Обіймає** — особа, чий рядок `placement_seen` має
  цю посаду й підрозділ (те саме основне місце, що й у тригерах; стан на останній прохід). Таких 0…N.
- **Номінація.** Резервіст — активна особа в області `development.reserve.manage` автора, на підприємстві ключової
  посади, не той, хто її обіймає, не сам автор; не більше `development.reserve.max-successors` (5) активних (422
  `reserve_successors_limit`). Обов'язкові `readiness` і `justification`. `next_review_on` = сьогодні +
  `development.reserve.review-months` (12). Перший `nomination_review` — у тій самій транзакції. Жодних подій,
  повідомлень, призначень.
- **Вибір резервіста й наставника** — наявний `listLearningTeam?q=&departmentId=` (`development.team.read` мають
  `hrbp` і `learning_admin`). Окремого пошуку не робимо; сервер перевіряє правила номінації сам.
- **Наставник** — активний працівник, не сам резервіст; лише запис для HR і лічильник `getReserveSummary`. HRM
  наставнику нічого не надсилає й доступу до номінації не дає: повідомлення наставнику розкриває номінацію (Q-178).
- **Перегляд готовності** (`reviewReserveNomination`): нова готовність, коментар, `next_review_on` (+12 міс.).
- **Закриття.** Вручну (`by_hr`); `development-daily`: відносини закінчились → `employment_ended`; рядок
  `placement_seen` резервіста збігся з ключовою посадою → `appointed`; архів ключової посади → `key_position_archived`.
- **Прогрес у списку наступників:** `learning` — `completedYear` і `overdue` за правилами `listLearningTeam`;
  `idp` — виконано / усього дій активного ІПР особи (PR 3; до нього `null`).

### ІПР (PR 3)

- **Створення** (`createDevelopmentPlan`): особа в області `development.idp.manage`, не сам автор (422
  `idp_self_forbidden`). Автор без зв'язку з особою — 422 `person_link_required`. Один `draft`/`active` план на особу:
  інакше 409 `idp_already_open` з `idpId`. `nominationId` — лише номінація цієї особи, видима автору.
- **Зміст** (`updateDevelopmentPlan`): уся структура одним PUT з `version`. До `development.idp.max-goals` (10) цілей і
  `development.idp.max-actions-per-goal` (10) дій. Елемент без `id` створюється, відсутній — у `draft` видаляється, в
  `active` стає `dropped`. Дія `course`/`program` — з каталогу.
- **Не розкривати резерв.** Назва плану, тексти цілей і дій, коментарі переглядів і підсумок закриття чи скасування видні
  працівнику. Якщо назва, ціль, дія чи коментар містить слова зі списку (`резерв`, `наступник`, `ключова посада`, `кадровий резерв`; без регістру), відповідь PUT/POST має
  `warnings: ["idp_text_mentions_reserve"]` (не блокує). Інтерфейс показує підказку на формі. `nominationId` і
  ключова посада працівнику не віддаються ніде.
- **Активація** (`activateDevelopmentPlan`): ≥ 1 ціль і ≥ 1 дія; `next_review_on` = сьогодні + 3 міс. Дії `course` —
  призначення (`source = idp`, `kind = mandatory`, строк — `due_on` дії або кінець періоду), `program` — запис.
  Нова дія курсу в активному плані — те саме одразу. Подія `development.idp-activated`.
- **Повторне ознайомлення.** Зміна активного плану (назва, період, додані чи вилучені цілі й дії, строки) ставить
  `content_changed_at` і скидає `acknowledged_at`. Працівник бачить «План змінено» й підтверджує знову
  (`acknowledgeMyDevelopmentPlan`). Подія `development.idp-updated` — лише в застосунку, не частіше разу на день.
  Без ознайомлення план працює (Q-180).
- **Виконання дій.** `course`/`program` закриваються автоматично (`done_by = learning`, `development-daily`). `task`,
  `mentoring`, `project` позначає будь-хто з `development.idp.manage` в області плану (`completeDevelopmentAction`,
  `done_by = user`). Помилково позначену дію повертає `reopenDevelopmentAction` (лише `done_by = user`, план
  `active`; інакше 409 `idp_action_not_reopenable`). Вилучена дія курсу скасовує незавершене призначення
  (`idp_removed`).
- **Перегляд** (`reviewDevelopmentPlan`): коментар, `next_review_on` (+3 міс.), знімок прогресу. Переглянути може
  будь-хто з `development.idp.manage` в області плану; хто провів перегляд, стає власником (`owner_user_id`) і
  отримує наступні нагадування. Окремої передачі плану й запасних власників немає.
- **Закриття** (`closeDevelopmentPlan`): обов'язковий коментар → `idp_review` з `closing = true`, статус `closed`.
  Підсумкової оцінки немає. **Скасування** — з `draft` або з коментарем.
- Звільнення → `development-daily` ставить `cancelled`, призначення скасовуються правилом зрізу 1.

### Видимість і журнал доступу

Спільне для всіх ролей і всіх ендпоінтів резерву (`get*`, `list*`, `getReserveSummary`, вхідні `reserve-review`):

- **Себе не бачить ніхто:** номінації з `person_id = EmployeeId` відфільтровуються в SQL, прямий запит — 404.
- **Свої посади не бачить ніхто:** ключові посади, які обіймає глядач (`placement_seen` з `EmployeeId`), випадають зі
  списку, лічильників (`keyPositions`, `covered`, `readyNow`, `nominees`, `bestReadiness`), вхідних і пошуку номінацій;
  картка — 404. Це стосується керівника, HRBP і адміністратора навчання однаково.
- **Без зв'язку з особою (fail-closed, Q-33):** `development.reserve.read` → списки порожні, картки 404;
  `development.idp.manage` → створення 422 `person_link_required`; список, картка, дії плану (редагування, перегляд,
  закриття, скасування, дії) і черга «ІПР на перегляд» на головній — за областю права (рішення 2026-12-14, Q-311).
  Ролі з `development.reserve.manage` і `development.idp.manage` зберігають доступ без зв'язку; для ІПР виключення себе
  без зв'язку — за робочим email особи, що збігається з підтвердженим email токена; інакше не працює — ризик Q-311.

| Хто | Що бачить | Перевірка |
|---|---|---|
| Працівник (свої програми — `development.learning.self`; свій ІПР — будь-яка роль, `access.me.read`) | Свої програми; свій активний і закриті ІПР з цілями, діями й переглядами (Q-180). Резерву — ні | `person_id = EmployeeId`; без зв'язку — порожньо |
| Керівник (`hiring_manager`: `development.reserve.read`, `development.idp.manage`) | Номінації, де резервіст або ключова посада в його області, без `justification` і коментарів; ІПР своєї області | `IDataScope` за `nomination.department_id` / `key_position.department_id` / `idp.department_id` |
| HRBP, адміністратор навчання (`development.reserve.manage`, `development.idp.manage`) | Ключові посади й номінації області з обґрунтуванням і переглядами; ІПР області | Область ролі за `key_position.department_id` |
| Колеги, наставник, інші | Нічого | 404, не 403 |

**Журнал доступу** (`IAccessLog`, до формування відповіді, збій — 503 `access_log_unavailable` без даних):

| Ендпоінт | `entityType`, `action` | Коли |
|---|---|---|
| `getReserveKeyPosition`, `listReserveNominations` | `develop.nomination`, `reserve_list` (`RecordMany` id сторінки) | Якщо є рядки |
| `getReserveNomination` | `develop.nomination`, `reserve_view` | Завжди |
| `getDevelopmentPlan` | `develop.idp`, `idp_view` | Завжди (це не `/me`) |

Списки ключових посад, лічильники й список ІПР без текстів журнал не пишуть. Усе з `Cache-Control: no-store`.

### Права й ролі (міграції Access, «припущення — підтвердити», Q-178, Q-180)

| Дозвіл | Ролі | Область | PR |
|---|---|---|---|
| `development.program.manage` | `learning_admin` | — | 1 |
| `development.rule.manage` | `learning_admin` | підрозділ або «все» | 1 |
| `development.reserve.read` | `hiring_manager` | підрозділ | 2 |
| `development.reserve.manage` | `hrbp`, `learning_admin` | підрозділ | 2 |
| `development.idp.manage` | `hiring_manager`, `hrbp`, `learning_admin` | підрозділ | 3 |

Програми читаються з `development.catalog.read`, запис — `development.assignment.manage` (зріз 1). Свій ІПР —
`access.me.read` (є в кожної ролі) і зв'язок з особою; до рев'ю PR 3 — `development.learning.self` (Q-194 закрито).
`hr_admin` резерву й ІПР не бачить (Q-178).

### Події, вхідні й повідомлення

| Подія | Шаблон | Кому | Канали | PR |
|---|---|---|---|---|
| `development.program-assigned(ProgramEnrolmentId)` | `development.program-assigned` | працівник | email, in-app | 1 |
| `development.idp-activated(IdpId)` | `development.idp-activated` | працівник | email, in-app | 3 |
| `development.idp-updated(IdpId)` | `development.idp-updated` | працівник | in-app | 3 |
| `development.idp-review-due(IdpId, UserId)` | `development.idp-review-due` | власник плану | email, in-app | 3 |
| `development.plans-purged(IdpIds)` | — | Notifications видаляє повідомлення | — | 3 |

- `ILearningNoticeDirectory` отримує `Program(enrolmentId)` і `Plan(idpId)` — назва програми; для плану — період, строки,
  підрозділ, користувачі (без назви плану — після рев'ю PR 3). Без цілей, дій, ПІБ і зв'язку з резервом. Білий список
  ключів доповнюється `program`.
- **Резерв не надсилає нічого:** ні резервісту, ні наставнику, ні керівнику (SDR-0001). Подій резерву немає.
- Дедуплікація: `development:program:{enrolmentId}`, `development:idp:{idpId}:activated`,
  `development:idp:{idpId}:updated:{дата}`, `development:idp:{idpId}:review:{next_review_on}`.

**Вхідні** (`DevelopmentActionSource`, заголовки без ПІБ):

| Kind | Кому | Строк | Заголовок | PR |
|---|---|---|---|---|
| `development.rules-run-held` | `development.rule.manage` з областю «все» | `started_at` + `development.request-days` | «Автопризначення: N переведень і M керівників чекають підтвердження» | 1 |
| `development.reserve-review` | `development.reserve.manage` в області ключової посади, крім тих, хто її обіймає | мін. `next_review_on` | «Перегляд резерву: <посада> · <підрозділ>» | 2 |
| `development.idp-review` | власник плану | `next_review_on` | «Перегляд ІПР · <підрозділ>» | 3 |

Дії `reserve-review` і `idp-review` з'являються за 14 і 7 днів до строку (налаштування нижче).

### Тогли й налаштування (ADR-0006)

| Ключ | Тип | За замовчуванням | Навіщо | PR |
|---|---|---|---|---|
| `development.rules` | тогл (потребує `development`) | вимкнено; Local — увімкнено | Програми, правила, події тригерів, застосування | 1 |
| `development.reserve` | тогл | вимкнено; Local — увімкнено | Ключові посади, номінації, вхідні перегляду | 2 |
| `development.idp` | тогл | вимкнено; Local — увімкнено | ІПР, `/me/idp`, повідомлення й вхідні ІПР | 3 |
| `development.rules.hire-lookback-days` | налаштування | 60 (1…120) | Вікно прийомів: пізнє внесення прийому в 1С | 1 |
| `development.rules.confirm-above` | налаштування | 50 (1…5000) | Поріг `transfer` + `manager` за прохід | 1 |
| `development.rules.manager-categories` | налаштування | `""` | Категорії посад «керівник» понад керівника підрозділу; у v1 порожньо | 1 |
| `development.reserve.max-successors` | налаштування | 5 (1…20) | Активні наступники на посаду | 2 |
| `development.reserve.review-months`, `…review-notice-days` | налаштування | 12 (1…36), 14 | Перегляд готовності | 2 |
| `development.idp.review-months`, `…review-notice-days` | налаштування | 3 (1…12), 7 | Цикл перегляду ІПР | 3 |
| `development.idp.max-goals`, `…max-actions-per-goal` | налаштування | 10, 10 | Межі плану | 3 |

Некоректне значення — значення за замовчуванням і попередження в журнал. **Вимкнений `development.rules`:**
ендпоінти 404; `development-triggers` оновлює знімок, але подій не пише; `development-sync` нічого не застосовує.
Події, записані до вимкнення, лишаються в черзі й застосуються після ввімкнення до правил з `activated_at <=
detected_at`. Прийоми за час вимкнення виявляться після ввімкнення, якщо ще в межах lookback.

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Коли | Тогл | Що | PR |
|---|---|---|---|---|
| `development-triggers` (нова) + обробник `org.imported` | 07:00 і після імпорту | `development` (події — `development.rules`) | Прохід виявлення, знімок, запобіжник | 1 |
| `development-sync` (наявна) | кожні 15 хв | + `development.rules` | Застосування подій завершених проходів | 1 |
| `development-daily` (наявна) | 07:30 | `development` | + завершення записів на програми (PR 1); закриття номінацій (PR 2); дії ІПР з навчання, скасування ІПР звільнених, `idp-review-due` (PR 3) | 1–3 |
| `development-retention` (наявна) | 04:30 | завжди | + строки нижче | 1–3 |

Кожна особа, подія, номінація й план — у власному DI-scope. Логи — лише id, коди й кількості.

### Ретенція (припущення — підтвердити, Q-183)

- `trigger_run`, `trigger_event`, `rule_application` — 365 днів після завершення / обробки; `placement_seen` — поки
  особа активна.
- Записи на програми — як призначення зрізу 1 (`development.retention-years-after-exit`, 3 роки після звільнення).
- Номінації й перегляди: закриті — 3 роки після `closed_at`; усе — 3 роки після звільнення.
- ІПР з цілями, діями й переглядами: 3 роки після звільнення; подія `development.plans-purged`. Закриті й скасовані
  плани працівника, який ще працює, окремого строку не мають і лежать до цієї межі (Q-183).

### Відомі обмеження

- **Немає датованих змін місця роботи.** Org зберігає лише поточний стан: дата переведення — день виявлення;
  переведення заднім числом видно в день імпорту; майбутнє — в день, коли імпорт його відобразить; два переведення
  між проходами — одне.
- **«Примарні» активні відносини.** Імпорт не закриває відносин, яких немає у файлі. Такі відносини лишаються
  активними: особа може мати два активних місця, а звільнена — лишатися «активною». Пріоритет `EmploymentType = main`
  зменшує, але не прибирає вплив. Q-184.
- **Знімок підрозділу резервіста** (`nomination.department_id`) оновлює `development-daily`: до доби після переведення область керівника
  (`reserve.read`) рахується за старим підрозділом (див. «Зміни після рев'ю PR 2»).
- **Зміна джерела чи ext_ref** дає нові id (див. «Масові випадки» в ADR-0023): історія навчання за старим id не
  переноситься, прийоми в межах lookback спрацюють повторно для нових id. Q-184.

### Ендпоінти й назви OpenAPI

Усі в `/api/v1/development` з `.RequireFeature("development")`, `.RequirePermission`, `no-store`. Створювальні POST —
`.WithIdempotency(required: false)` (ADR-0019) і природний захист; білий список `IdempotencyRules` доповнюється. PUT і
дії зі станом приймають `version` (`xmin`); конфлікт — 409 `concurrency`.

**PR 1 — програми й правила** (тогл `development.rules`, крім `getMyLearning`):

| Метод і шлях | `operationId` | Дозвіл | Ідемп. |
|---|---|---|---|
| `GET /programs?q=&status=&cursor=` · `GET /programs/{id}` | `listLearningPrograms` · `getLearningProgram` | `development.catalog.read` | — |
| `POST /programs` | `createLearningProgram` | `development.program.manage` | так |
| `PUT /programs/{id}` | `updateLearningProgram` | `development.program.manage` | — |
| `POST /programs/{id}/archive` · `/restore` | `archiveLearningProgram` · `restoreLearningProgram` | `development.program.manage` | — |
| `POST /programs/{id}/enrolments` `{personIds[], startedOn?}` | `enrolLearningProgram` | `development.assignment.manage` | так |
| `GET /program-enrolments?programId=&departmentId=&status=&cursor=` | `listLearningProgramEnrolments` | `development.assignment.manage` | — |
| `POST /program-enrolments/{id}/cancel` | `cancelLearningProgramEnrolment` | `development.assignment.manage` | — |
| `GET /rules?trigger=&status=&cursor=` · `GET /rules/{id}` | `listLearningRules` · `getLearningRule` | `development.rule.manage` | — |
| `POST /rules` | `createLearningRule` | `development.rule.manage` | так |
| `PUT /rules/{id}` | `updateLearningRule` | `development.rule.manage` | — |
| `POST /rules/{id}/activate` · `/pause` · `/archive` | `activateLearningRule` · `pauseLearningRule` · `archiveLearningRule` | `development.rule.manage` | — |
| `GET /rules/{id}/applications?outcome=&cursor=` | `listLearningRuleApplications` | `development.rule.manage` | — |
| `GET /trigger-runs?status=&cursor=` | `listLearningTriggerRuns` | `development.rule.manage` («все») | — |
| `GET /trigger-runs/{id}/events?trigger=&cursor=` | `listLearningTriggerRunEvents` | `development.rule.manage` («все») | — |
| `POST /trigger-runs/{id}/confirm` · `/discard` `{version}` | `confirmLearningTriggerRun` · `discardLearningTriggerRun` | `development.rule.manage` («все») | — |
| `GET /me` (наявний) | `getMyLearning` | `development.learning.self` | — |

**PR 2 — резерв** (тогл `development.reserve`):

| Метод і шлях | `operationId` | Дозвіл | Ідемп. |
|---|---|---|---|
| `GET /reserve/summary?departmentId=` | `getReserveSummary` | `reserve.read` або `reserve.manage` | — |
| `GET /reserve/key-positions?departmentId=&coverage=none\|not_ready\|ready&cursor=` | `listReserveKeyPositions` | `reserve.read` або `reserve.manage` | — |
| `GET /reserve/key-positions/{id}` | `getReserveKeyPosition` | `reserve.read` або `reserve.manage` (журнал) | — |
| `POST /reserve/key-positions` `{positionId, departmentId, note?}` | `createReserveKeyPosition` | `reserve.manage` | так |
| `POST /reserve/key-positions/{id}/archive` | `archiveReserveKeyPosition` | `reserve.manage` | — |
| `GET /reserve/nominations?departmentId=&readiness=&reviewDue=&cursor=` | `listReserveNominations` | `reserve.read` або `reserve.manage` (журнал) | — |
| `GET /reserve/nominations/{id}` | `getReserveNomination` | `reserve.read` або `reserve.manage` (журнал) | — |
| `POST /reserve/nominations` `{keyPositionId, personId, readiness, justification, mentorPersonId?}` | `createReserveNomination` | `reserve.manage` | так |
| `PUT /reserve/nominations/{id}/mentor` `{mentorPersonId?, version}` | `setReserveNominationMentor` | `reserve.manage` | — |
| `POST /reserve/nominations/{id}/reviews` `{readiness, comment, nextReviewOn?, version}` | `reviewReserveNomination` | `reserve.manage` | так |
| `POST /reserve/nominations/{id}/close` `{comment?, version}` | `closeReserveNomination` | `reserve.manage` | — |

Резервіста й наставника інтерфейс шукає через наявний `listLearningTeam` (`GET /team?q=`).

**PR 3 — ІПР** (тогл `development.idp`):

| Метод і шлях | `operationId` | Дозвіл | Ідемп. |
|---|---|---|---|
| `GET /idps?departmentId=&status=&reviewDue=&cursor=` | `listDevelopmentPlans` | `development.idp.manage` | — |
| `GET /idps/{id}` | `getDevelopmentPlan` | `development.idp.manage` (журнал) | — |
| `POST /idps` `{personId, title, periodFrom, periodTo, nominationId?}` | `createDevelopmentPlan` | `development.idp.manage` | так |
| `PUT /idps/{id}` `{title, periodFrom, periodTo, goals[], version}` | `updateDevelopmentPlan` | `development.idp.manage` | — |
| `POST /idps/{id}/activate` · `/cancel` | `activateDevelopmentPlan` · `cancelDevelopmentPlan` | `development.idp.manage` | — |
| `POST /idps/{id}/actions/{actionId}/complete` · `/reopen` | `completeDevelopmentAction` · `reopenDevelopmentAction` | `development.idp.manage` | — |
| `POST /idps/{id}/reviews` `{comment, nextReviewOn?, version}` | `reviewDevelopmentPlan` | `development.idp.manage` | так |
| `POST /idps/{id}/close` `{comment, version}` | `closeDevelopmentPlan` | `development.idp.manage` | — |
| `GET /me/idp` · `POST /me/idp/acknowledge` | `getMyDevelopmentPlan` · `acknowledgeMyDevelopmentPlan` | `access.me.read` + зв'язок з особою (після рев'ю PR 3; було `development.learning.self`) | — |

**Схеми:** `LearningProgram*` (`Dto`, `Page`, `Body`, `EnrolBody`,
`EnrolResultDto`, `EnrolmentDto`, `EnrolmentPage`), `MyLearningProgramDto`; `LearningRule*` (`Dto` з `firstActivatedAt`,
`activatedAt`; `Body`, `Page`, `ApplicationDto`, `ApplicationPage`); `LearningTriggerRunDto` (`id`, `reason`,
`startedAt`, `finishedAt`, `status`, `hires`, `transfers`, `managers`, `activeRules`, `version`),
`LearningTriggerEventDto` (`person`, `department`, `trigger`, `position`, `previousPosition`) і сторінки;
`ReserveSummaryDto` (`keyPositions`, `covered`, `readyNow`, `withoutSuccessors`, `nominees`, `mentors`,
`reviewOverdue`), `ReserveKeyPositionDto`/`DetailDto` (`successors[]` → `ReserveSuccessorDto`: `nominationId`,
`person`, `readiness`, `mentor`, `learning` (`completedYear`, `overdue`), `idp` (`done`, `total`) або `null`,
`nextReviewOn`), `ReserveNominationDto` (`justification`, `reviews[]` лише для `reserve.manage`), тіла й сторінки;
`DevelopmentPlanDto` (`acknowledgedAt`, `contentChangedAt`, `progress`, `goals[]` → `actions[]`, `reviews[]`,
`warnings[]`, `version`; без `outcome`), `MyDevelopmentPlanDto` (без `nominationId`; `changedSinceAcknowledged`).

**Коди помилок:**

| Код | Статус | Де |
|---|---|---|
| `program_not_found`, `rule_not_found`, `trigger_run_not_found`, `key_position_not_found`, `nomination_not_found`, `idp_not_found`, `person_not_found`, `department_not_found` | 404 | чужа область і відсутній об'єкт — однаково |
| `program_title_invalid`, `program_courses_invalid`, `due_days_invalid`, `people_required`, `people_too_many` | 422 | програми |
| `program_archived`, `program_already_enrolled` (з `enrolmentId`) | 409 | запис на програму |
| `rule_trigger_invalid`, `rule_target_invalid`, `rule_filter_invalid`, `rule_locked`, `rule_status_invalid` | 422 | правила |
| `trigger_run_decided` | 409 | повторне рішення щодо проходу |
| `key_position_invalid`, `key_position_exists` (409, з `keyPositionId`) | 422/409 | ключові посади |
| `reserve_successors_limit`, `reserve_person_invalid`, `reserve_mentor_invalid`, `readiness_invalid`, `justification_required` | 422 | номінації |
| `nomination_exists` (з `nominationId`), `nomination_closed` | 409 | номінації |
| `idp_self_forbidden`, `person_link_required`, `idp_period_invalid`, `idp_too_many_goals`, `idp_too_many_actions`, `idp_action_invalid`, `idp_empty`, `comment_required` | 422 | ІПР |
| `idp_already_open` (з `idpId`), `idp_status_invalid`, `idp_action_not_completable`, `idp_action_not_reopenable` | 409 | ІПР |
| `concurrency` · `access_log_unavailable` · `idempotency_*` | 409 · 503 · 409/422 | загальні |

### Безпека й персональні дані (SDR-0001)

- **Резерв.** Готовність і обґрунтування — кадрова оцінка. Обґрунтування й коментарі зашифровані, читання — з
  журналом доступу fail-closed. Канали, якими номінація могла б дійти до працівника, закрито: повідомлень, подій,
  вхідних з ПІБ і автопризначень немає; ІПР не віддає `nominationId`, а тексти з «резерв»/«наступник» дають
  попередження. Ризик, що лишається: керівник чи HR скаже сам — поза системою.
- **ІПР.** Цілі, дії, коментарі — шифр. Чужий план — з журналом доступу. Тексти не потрапляють у події,
  повідомлення, логи й AI-задачі. Даних психологічних консультацій у ІПР не пишемо: Development на Psychology не
  посилається, підказка інтерфейсу попереджає.
- **Знімок і події тригерів** — лише id. `hrm_public` до `develop` доступу не має.

## Розглянуті підходи

- **Тригери з подій Org, HR Admin чи Onboarding.** Відхилено в ADR-0023.
- **Утримання на рівні правила** (`rule_hold`, три ендпоінти). Відхилено на рев'ю: масова зміна в Org зачіпає всі
  правила одразу, а одне рішення щодо проходу простіше й дзеркалить `ConfirmDeletes` імпорту.
- **Тригери `reserve` і `mentor` зараз.** Відкладено: автопризначення розкриває номінацію працівнику й наставнику.
- **Правило з довільною умовою; застосування одразу при виявленні; посада в `NewHire`; окремий пошук резервістів;
  резерв як прапорець на особі чи в HR Admin; CRUD цілей і дій окремими ендпоінтами.** Відхилено: фільтр «підрозділи
  + посади» покриває прототип; окрема черга дає повтори, паузу й утримання; посаду дає той самий прохід;
  `listLearningTeam?q=` уже шукає; БВ-8 і RFC вимагають наступників у Development; один PUT з версією простіший.

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **БВ-4.** Тригери «кадровий резерв» і «наставник» відкладено (Q-178). «Керівник» у v1 — керівник підрозділу. Дата
  переведення — день виявлення (ADR-0023).
- **БВ-8.** Немає «характеристик з оціночних сесій» і куратора (Q-179, Q-181). Наставник — запис без повідомлень.
- **БВ-6.** Лише лічильники резерву через `getReserveSummary`.
- **RFC, розділ 2.** Прийом виявляє звірка з Org, а не подія (ADR-0023).
- **RFC, розділ 5.** `talent_pool` → `key_position` + `nomination`; `successor` → `nomination`; додано
  `program_course`, `program_enrolment`, `placement_seen`, `trigger_run`, `trigger_event`, `rule_application`,
  `nomination_review`, `idp_goal`, `idp_action`, `idp_review`.
- **Зріз 1.** «Програми (набір курсів із послідовністю)» — без послідовності (відмітку додано в зріз 1).
  `assignment.source` отримує `rule`, `program`, `idp`; крок `assigned` для програм має статус `program`.

## Розподіл на PR

Кожен PR містить `openapi/hrm.json`, тести, зелений `./build.sh verify` і запис у цьому TDD про відхилення.

**PR 1 — «Програми й правила»** (БВ-4 для прийому, переведення й керівника підрозділу).

- ADR-0023 і цей TDD (окремим комітом до коду);
- Org: `IEmploymentFacts.ListMainPlacements` і `MainPlacement` (пріоритет `EmploymentType = main`);
- Development: міграція `ProgramsAndRules`; програми, запис, скасування; правила; `TriggerDetector` (джоба
  `development-triggers` і обробник `org.imported`, замок, видалення під keyset, запобіжник проходу);
  застосування в `development-sync`; завершення записів у `development-daily`; `programs[]` у `getMyLearning`;
  вхідні `development.rules-run-held`; ендпоінти проходів;
- подія й шаблон `development.program-assigned`, `ILearningNoticeDirectory.Program`;
- Access: `development.program.manage`, `development.rule.manage`; Settings: `development.rules`, `development.rules.*`;
- LocalSeeder: програма «Адаптація механізатора (вигадана)», активні правила `hire` і `transfer`; зразок Org з одним
  вигаданим переведенням між двома імпортами.

**PR 2 — «Кадровий резерв»** (не залежить від PR 1, можна паралельно).

- міграція `TalentReserve`; ключові посади, номінації, перегляди, наставник, закриття;
- видимість: виключення себе й своїх посад для всіх ролей, fail-closed без `EmployeeId`, журнал доступу;
- `learning` наступника з призначень зрізу 1; `development-daily`: закриття номінацій; вхідні `reserve-review`;
- Access: `development.reserve.*`; Settings: `development.reserve`, `development.reserve.*`;
- LocalSeeder: три ключові посади (одна без наступників), чотири номінації з різною готовністю.

**PR 3 — «ІПР»** (після PR 1 і PR 2: дії `program`, `nominationId`, поле `idp` у списку наступників).

- міграція `DevelopmentPlans`; план, цілі, дії, активація, повторне ознайомлення, перегляди, закриття, `reopen`;
  `/me/idp`; попередження `idp_text_mentions_reserve`;
- дії `course`/`program` через призначення й записи PR 1; закриття дій з навчання в `development-daily`;
- події `idp-activated`, `idp-updated`, `idp-review-due`, `plans-purged`, шаблони, `ILearningNoticeDirectory.Plan`;
  вхідні `development.idp-review`;
- Access: `development.idp.manage`; Settings: `development.idp`, `development.idp.*`; ретенція;
- LocalSeeder: активний ІПР резервіста з трьома цілями й діями всіх видів.

## Розгортання і відкат

- **Local і CI.** Міграції лише додають (Development, Access, Settings, Notifications). LocalSeeder вмикає тогли.
- **PredProd/Prod.** Тогли вимкнені. Знімок `placement_seen` заповнюється з тоглом `development` ще до
  `development.rules`. Порядок: (1) `development.rules`, правила спершу в `draft`, далі активація; (2)
  `development.reserve` після Q-178; (3) `development.idp` після Q-180. Перед зміною джерела Org (файл → API 1С) —
  вимкнути `development.rules` до відповіді на Q-184.
- **Відкат.** Вимкнути тогл: ендпоінти 404, подій немає, вхідні порожні, дані лишаються. Відкат коду PR 1 безпечний:
  код зрізу 1 читає `assignment.source` як рядок, `program_enrolment_id` допускає `null`.

## Перевірка

- **Юніт.**
  - Детектор на таблицях-прикладах: перший прохід без `transfer`/`manager`; зміна посади → `transfer` з
    `prev_position_id`; лише підрозділ чи `employment_id` — без події; керівник підрозділу → `manager`; категорія з
    налаштування без регістру; прийом бере посаду з `MainPlacement`; прийом неактивної особи — без події.
  - `ListMainPlacements`: `main` перемагає пізніший початок; без типу — правило `GetPlacements`.
  - Видалення під keyset: особа між сторінками, після останньої, порожня перша сторінка → `failed` без видалень.
  - Запобіжник: 50 подій — `finished`, 51 — `held`; 51 без активних правил `transfer`/`manager` — `finished`; прийоми
    утриманого проходу застосовуються.
  - Застосування: усі `skipped_*`, зокрема `skipped_stale`; `activated_at` після `detected_at`; пауза → відновлення.
  - Переходи станів правила, проходу, номінації, ІПР; дедлайни на межах Києва (`FakeTimeProvider`).
  - Попередження ІПР за словами списку; скидання `acknowledged_at` після зміни змісту.
- **Інтеграційні (Testcontainers).**
  1. Два імпорти Org з переведенням між ними → `org.imported` → прохід → один `transfer`, одне призначення; повтор
     проходу й `development-sync` → без дублів. Паралельні cron і обробник → один прохід (замок).
  2. Імпорт, що міняє посаду в 60 штатних одиницях (`StaffingUnit.Update`) → прохід `held`, одна вхідна дія, призначень
     немає; новий прийом того ж проходу — призначено; `discard` → події оброблені без застосувань, наступний прохід
     нічого не виявляє; повторне рішення → 409 `trigger_run_decided`.
  3. Те саме з `confirm`, а одного працівника між проходом і підтвердженням знову переведено → `skipped_stale`.
  4. Тогл `development.rules` вимкнено на час переведення → знімок оновлено, подій немає; після ввімкнення —
     переведення не спрацьовує, прийом у межах 60 днів — спрацьовує.
  5. Запис на програму з трьох курсів, один уже призначено → два нових призначення, одна `program-assigned`, жодної
     `development.assigned`; проходження всіх обов'язкових → `completed`.
  6. HRBP і керівник, що обіймають ключову посаду, не бачать її в списку, лічильниках, вхідних; картка — 404.
  7. Користувач з `reserve.read` без `EmployeeId` → порожні списки, 404; з `idp.manage` → 422 `person_link_required`.
  8. Працівник-резервіст: усі `/reserve/*` про себе → порожньо / 404; жодного повідомлення чи призначення після
     номінації й зміни наставника; `getMyDevelopmentPlan` без `nominationId`.
  9. Збій `IAccessLog` → 503 на `getReserveKeyPosition`, `getReserveNomination`, `getDevelopmentPlan`.
  10. Резервіст став на ключову посаду в Org → `appointed`; звільнення → `employment_ended` і `cancelled` ІПР.
  11. ІПР: активація створює призначення; проходження закриває дію; `task` позначає HRBP, `reopen` повертає; `course` →
      409 `idp_action_not_completable`; зміна плану → `idp-updated` і повторне ознайомлення; перегляд іншим
      користувачем робить його власником; `next_review_on − 7` → одна вхідна дія й один лист власнику.
  12. Повтор `createReserveNomination` з тим самим `Idempotency-Key` → та сама відповідь; без ключа → 409.
  13. Ретенція: номінація, закрита 3 роки тому, і ІПР звільненого — видалені; `plans-purged` чистить повідомлення.
- **Архітектурні.** Нових ребер немає. `Justification`, `Comment`, тексти цілей і дій — `[Sensitive]`. Події — без
  рядків, крім кодів. Кожен ендпоінт має дозвіл і тогл. `.WithIdempotency` — лише з таблиці. Немає рядків `psych`.
- **Наскрізно (API).** `DevelopmentSlice2EndToEnd`: імпорт Org з новим працівником → `org.imported` → прохід →
  `development-sync` → програма адаптації в `getMyLearning`; номінація й ІПР → рядок наступника з `learning` і `idp`.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Активне правило `hire` → програма «Адаптація» для підрозділу А; працівника прийнято в А вчора | імпорт Org, прохід, `development-sync` | один запис на програму, один лист `program-assigned`; повтор нічого не додає |
| 2 | Правило `transfer` для посади «Агроном» | у 1С працівника переведено з «Помічника агронома» на «Агронома» | того ж дня після імпорту призначено курс з `source = rule` |
| 3 | `placement_seen` порожня, у Org 3 000 працівників | перший прохід | 3 000 рядків знімка, жодної події `transfer` чи `manager` |
| 4 | Активне правило `transfer`; 1С змінила посаду в штатних одиницях 200 працівникам, перегенерувала ext_ref посад або змінила джерело | прохід | прохід `held`, одна вхідна дія; жодного призначення за переведеннями до `confirm`; `discard` — подій не застосовано, знімок актуальний; прийоми застосовано |
| 5 | Правило активоване 2026-12-15 08:00 | подію прийому виявлено 2026-12-15 07:00 | подія є, застосування немає |
| 6 | Правило на паузі з 2026-12-16 по 2026-12-18 | переведення виявлено й оброблено 2026-12-17 | після відновлення 2026-12-18 правило його не застосовує |
| 7 | Користувач без зв'язку з особою з роллю `hiring_manager`; HRBP, що обіймає ключову посаду | `listReserveNominations`, `getReserveKeyPosition` своєї посади | порожньо й 404; посада не входить у `getReserveSummary` і вхідні |
| 8 | Ключова посада, 5 активних наступників | шоста номінація | 422 `reserve_successors_limit` |
| 9 | Працівника номіновано в резерв і призначено наставника | будь-який ендпоінт `/reserve/*`, листи, «Моє навчання» | працівник і наставник нічого не отримують; про себе — 404 або порожньо |
| 10 | Журнал доступу недоступний | `getReserveNomination` | 503 `access_log_unavailable`, даних немає |
| 11 | Назва ІПР «Підготовка до кадрового резерву» | `createDevelopmentPlan` | план створено з `warnings: ["idp_text_mentions_reserve"]` |
| 12 | Працівник підтвердив активний ІПР | власник додає ціль | `acknowledged_at` скинуто, працівник бачить «План змінено» |
| 13 | Тогл `development.rules` вимкнено | `GET /development/rules`; прохід | 404; знімок оновлено, подій немає |

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md), розділ «Розвиток персоналу,
зріз 2»):

- **Q-176** правила, «переведення», «керівник»; **Q-177** програми; **Q-178** резерв — хто веде, чи знають
  резервіст і наставник (від цього залежать тригери `reserve`/`mentor`); **Q-179** наставники адаптації; **Q-180**
  ІПР; **Q-181** оціночні сесії; **Q-182** запити HR; **Q-183** строки зберігання; **Q-184** Org: «примарні»
  відносини й id осіб при зміні джерела. Після PR 1: **Q-185** події невдалого проходу; **Q-186**
  повідомлення програм у ретенції; **Q-187** дата старту програми. Після PR 2: **Q-188** чи бачить керівник наставника;
  **Q-189** хто веде посади, які обіймає HRBP чи адміністратор навчання; **Q-190** сумісництво як «обіймає» для виключення. Після PR 3:
  **Q-191** що працівник бачить у своєму плані; **Q-192** навчання плану при скасуванні й закритті; **Q-193** повідомлення про
  курси плану й список слів резерву; ~~Q-194~~ `/me/idp` для ролей без `development.learning.self` — закрито рев'ю PR 3. Пов'язані: Q-33, Q-80, Q-100, Q-104.

**Технічні ризики.**

- **Без зв'язку з особою (Q-33)** працівник не бачить програм і ІПР; керівник без зв'язку не бачить резерву й не
  створює ІПР. Ролі `reserve.manage` без зв'язку можуть побачити власну номінацію — прийнято до Q-33.
- **Якість даних 1С.** «Примарні» відносини й перегенеровані ext_ref (див. «Відомі обмеження»). Запобіжник проходу
  ловить масові переведення, але не масові нові id у прийомах.
- **Розмір PR 1.** Найбільший. Якщо не вміщується, програми й запис ідуть першим PR, правила — другим.

## Зміни після рев'ю дизайну

Незалежне архітектурне рев'ю 2026-12-11; рішення — делегованого архітектора.

- **Резерв не розкривається:** тригери `reserve`/`mentor` відкладено до Q-178, наставнику нічого не надсилається,
  ІПР попереджає про тексти з «резерв» і не віддає `nominationId`. Без `EmployeeId` — fail-closed, крім
  `reserve.manage`. Свої посади не бачить жодна роль, ні в списках, ні в лічильниках, ні у вхідних.
- **Тригери:** посада прийому з `MainPlacement` того ж проходу (`NewHire` без змін); `trigger_run`; запобіжник
  проходу з `confirm`/`discard` замість `rule_hold` (прийоми не утримуються); пріоритет `EmploymentType = main`;
  запуск і після `org.imported`; `detected_at >= activated_at`, пауза втрачає події, знімок оновлюється й з вимкненим
  тоглом; lookback 60 днів; видалення під keyset; `skipped_stale`; відомі обмеження й масові випадки (ADR-0023).
- **ІПР:** повторне ознайомлення, `reopen`. Прибрано `transferDevelopmentPlan` і запасних власників, `outcome` і
  перегляд `final`, `completeMyDevelopmentAction`.
- **Прибрано `searchReserveCandidates`** (є `listLearningTeam?q=`). «Керівник» у v1 — лише керівник підрозділу.

## Відхилення в реалізації PR 1

Реалізовано 2026-12-11. Що зроблено інакше, ніж у розділах вище:

| # | Дизайн | Реалізація й причина |
|---|---|---|
| 1 | Склад програми береться з `program_course` | `program_enrolment` додатково зберігає знімок `course_ids uuid[]` і `mandatory_course_ids uuid[]` на момент запису. Інакше зміна складу програми (Q-177: діє лише на нові записи) змінила б прогрес і завершення чинних записів |
| 2 | «Кожна особа — у власному DI-scope» (детектор) | Детектор обробляє сторінку з 500 осіб в одній явній транзакції: знімок, `insert … on conflict (source_ref) do nothing` і видалення під keyset разом. Збій сторінки не лишає знімка без подій. Застосування подій — як у дизайні: подія — власний scope і транзакція |
| 3 | `trigger_event` — звичайна сутність | `trigger_event` не пишеться в `audit.change_log` (технічний журнал, сотні рядків за прохід). `placement_seen`, `program_course`, `rule_application` — прості таблиці без `xmin` і аудиту |
| 4 | Ретенція подій тригерів — 365 днів | Строк винесено в налаштування `development.rules.trigger-retention-days` (365, межі 30…3650, поза межами — 365 і попередження в журнал; міграція Settings); чистить `development-retention`. Крім оброблених подій, чистить і необроблені події проходів `failed`/`discarded`, завершених раніше за строк (рішення так і не ухвалили, прийом не вдалося застосувати), разом із застосуваннями й самими проходами; `held` не чиститься |
| 5 | Коди помилок з таблиці | Додатково: 422 `rule_title_invalid` (назва 1…200), 422 `started_on_invalid` (`startedOn` від сьогодні − 30 до сьогодні + 365 днів, Q-187), 409 `enrolment_status_invalid` (скасування завершеного чи скасованого запису). Запис не знайдено — 404 `program_not_found` |
| 6 | 409 `program_already_enrolled` з `enrolmentId` | З `enrolmentId` — лише коли в запиті одна особа і вона вже в програмі. У пакеті такі особи йдуть в `alreadyEnrolled`. Паралельний запис (конфлікт унікального індексу) — 409 без `enrolmentId`, повтор запиту дає `alreadyEnrolled` |
| 7 | `getMyLearning` отримує `programs[]` | `programs` заповнюється лише з увімкненим `development.rules`; вимкнено — порожній масив |
| 8 | `person_not_found` у записі | Якщо хоч однієї особи немає чи вона поза областю — 404 на весь запит, нічого не створюється. Неактивні особи — в `inactive`, без помилки |
| 9 | Невдалий прохід (`failed`) | Прийоми з невдалого проходу застосовуються (як із будь-якого завершеного). Якщо прохід до збою записав `transfer`/`manager`, він обробляється як утриманий: одна вхідна дія `development.rules-run-held` (заголовок «Автопризначення: прохід завершився помилкою, N переведень і M керівників чекають підтвердження»), `confirm` → `confirmed` (застосування з повторною перевіркою, `skipped_stale`), `discard` → `discarded`. Якщо активних правил `transfer`/`manager` у момент збою немає, ці події одразу позначаються обробленими (правило, увімкнене пізніше, їх однаково не отримає: `activated_at > detected_at`). Без рішення — видаляються ретенцією (#4). Те саме — для рядків `running`, які наступний прохід закриває як `failed` (#15). Q-185 |
| 10 | `GET /trigger-runs…` з областю не «все» | 403, а не порожній список (як рішення щодо проходу) |
| 11 | LocalSeeder: «одне вигадане переведення між двома імпортами» | Сід запускає детектор, змінює штатну одиницю одного вигаданого відношення напряму в Org (`Employment.Update`) і запускає детектор ще раз, потім `development-sync`. Двох файлів імпорту в сіді немає; результат той самий — подія `transfer` і призначення за правилом |
| 12 | Ретенція записів на програми | Записи видаляються разом з призначеннями особи (3 роки після звільнення). Події на кшталт `plans-purged` для повідомлень `development.program-assigned` немає: повідомлення лишаються за ретенцією Notifications (Q-186) |
| 13 | Прогрес програми | Курс зараховано, якщо є проходження чи пройдене призначення з `completed_on >= started_on` запису; рахуються лише обов'язкові курси знімка (#1) |
| 14 | `source_ref` подій: `transfer:{employmentId}:{positionId}`, `manager:{employmentId}` (ADR-0023, п. 3) | `transfer:{employmentId}:{positionId}:{дата виявлення за Києвом}`, `manager:{employmentId}:{дата}`; `hire:{employmentId}` без змін. Інакше повторне A→B→A→B чи повторне «став керівником» у межах ретенції подій не дало б (унікальний `source_ref`). Дублі в межах доби (імпорт і 07:00) відкидає той самий унікальний індекс. Уточнення формату з ADR-0023 |
| 15 | Рядок `running`, старший за 30 хв, наступний запуск ставить у `failed` | Замок наш — отже, будь-який інший рядок `running` мертвий: закривається як `failed` одразу, без порогу 30 хв. Скасування проходу (зупинка процесу) теж позначає прохід `failed` (з `CancellationToken.None`), після чого скасування прокидається далі |
| 16 | `org.imported` при зайнятому замку — пропуск до 07:00 | Обробник спершу пише запит повтору в `develop.trigger_rerun_request` (один рядок, `key = triggers`), потім пробує замок. Власник замка видаляє запит на початку проходу, а після звільнення замка перевіряє, чи з'явився новий: так — ще один прохід (причина `org_imported`), до 3 проходів за виклик. Порядок «запит → замок» і «звільнення → перевірка» не лишає вікна, у якому імпорт губиться |
| 17 | Повторна перевірка: «особа неактивна (`GetPlacements`)»; призначення й запис — на основне місце `GetPlacements` (найпізніший початок) | Основне місце в Development скрізь — за правилом `MainPlacement` (спершу `EmploymentType = main`): новий метод Org `IEmploymentFacts.GetMainPlacements` (той самий `MainPlacementRules`, що й `ListMainPlacements`) для запису на програму, призначень, нічної звірки призначень і записів (`SetDepartment`), ретенції. Інакше детектор бачив основне місце, а застосування й звірка — пізніше сумісництво. `RuleApplier` додатково бере відносини й підрозділ події (`employment_id`, `department_id`), поки ці відносини активні (`PersonPlacement.ActiveEmploymentIds`): правило відібрало подію саме за ними; далі нічна звірка веде призначення за основним місцем |
| 18 | `ListMainPlacements` повертає список `MainPlacement` | Повертає `MainPlacementPage(Items, SkippedPersonIds, LastPersonId)`: курсор — остання вибрана особа сторінки, а не останнє зібране місце. Особа, для якої місце не зібралося (відносини закінчились між двома запитами Org), не вважається звільненою: її рядок знімка не видаляється, а сторінка, де пропущено всіх, не обриває прохід |
| 19 | Строк вхідної дії `development.rules-run-held` — `started_at` + `development.request-days` | `started_at` + 3 дні (константа `DevelopmentActionSource.HeldRunDueDays`): строк запитів HR тут ні до чого |
| 20 | Ретенція: архівні курси без призначень | Курс, на який посилається `program_course` чи `assignment_rule` (навіть архівних), не видаляється. Кожна категорія ретенції (обміни, запити HR, курси, тригери) — окремий `SaveChanges`: збій однієї не зупиняє решту |

Контракти: `IEmploymentFacts.ListMainPlacements` → `MainPlacementPage`, `MainPlacement`, `IEmploymentFacts.GetMainPlacements`,
`IEmploymentFacts.GetPositionNames`, `PersonPlacement.ActiveEmploymentIds` (`init`) (Org.Contracts); `ILearningNoticeDirectory.Program`,
`LearningProgramNotice`, подія `LearningProgramAssigned`, `IDevelopmentJobs.RunTriggers` (Development.Contracts).

## Зміни API для фронтенду (PR 1)

| Що | Зміна |
|---|---|
| `/programs`, `/program-enrolments`, `/rules`, `/trigger-runs` | Нові 21 ендпоінт за таблицею «PR 1 — програми й правила». Без тогла `development.rules` — 404 |
| `GET /me` (`getMyLearning`) | Нове поле `programs[]` (`MyLearningProgramDto`: `enrolmentId`, `title`, `startedOn`, `status`, `mandatoryDone`, `mandatoryTotal`, `courses[]` з `courseId`, `title`, `kind`, `done`, `assignmentId?`, `status?`, `dueOn?`). Порожнє з вимкненим `development.rules` |
| `POST /programs/{id}/enrolments` | Відповідь `LearningProgramEnrolResultDto { created, enrolmentIds[], alreadyEnrolled, inactive, skippedCourses, existingAssignments }` (лічильники). Коди — див. відхилення 5, 6, 8 |
| `LearningRuleDto` | `firstActivatedAt`, `activatedAt`, `version`; після першої активації `trigger` і ціль незмінні (422 `rule_locked`) |
| `LearningTriggerRunDto` | `activeRules` (кількість активних правил `transfer`/`manager` зараз), `decidedAt`, `version`, `awaitingDecision` (прохід чекає `confirm`/`discard`: `held` або `failed` з необробленими `transfer`/`manager`). Кнопки рішення показувати за `awaitingDecision`, а не за `status = held` |
| `confirm`/`discard` проходу | Діють і для `failed` з `awaitingDecision = true` (відхилення 9); інакше 409 `trigger_run_decided` |
| Вхідні | Нова дія `development.rules-run-held` з посиланням `/development/trigger-runs/{id}`; і для невдалого проходу, що чекає рішення (інший заголовок), строк — `started_at` + 3 дні |
| Повідомлення | Новий шаблон `development.program-assigned` (email, in-app): одне на запис замість листа на кожен курс |
| `assignment.source` | Нові значення `rule`, `program`; `cancelReason` — `program_cancelled` |

## Зміни після рев'ю PR 1

Незалежне рев'ю коду PR 1, 2026-12-11. Виправлено (тести — unit `DevelopmentTriggerTests`, інтеграційні
`DevelopmentRulesTests`):

- **Події невдалого проходу не губляться:** невдалий прохід з `transfer`/`manager` чекає рішення, як утриманий;
  ретенція чистить необроблені події `failed`/`discarded` проходів (відхилення 4, 9; Q-185).
- **Одне основне місце:** `GetMainPlacements` для застосування, запису й звірки; `RuleApplier` — на відносини події,
  поки вони активні (відхилення 17).
- **Ретенція:** курси програм і правил не видаляються; категорії чистяться незалежно (відхилення 20); межі
  `trigger-retention-days` (відхилення 4).
- **Детектор:** інші `running` після взяття замка — `failed` одразу, скасування теж `failed` (15); дата виявлення в
  `source_ref` (14); курсор сторінки Org окремо від зібраних місць (18); запит повтору для `org.imported` при
  зайнятому замку (16).
- **Інше:** строк вхідної дії — власна константа (19); назви посад подій — одним запитом
  (`IEmploymentFacts.GetPositionNames`) замість запиту на кожну посаду.
- **Тести:** перевірки — за власними особами й проходами з часу початку тесту, без «останнього проходу»; тест першого
  проходу зберігає й відновлює знімок інших осіб; прибирання відкидає лише проходи свого тесту.
- Міграція Development `TriggerRerunRequest` (таблиця `develop.trigger_rerun_request`).

## Відхилення в реалізації PR 2

Реалізовано 2026-12-11. Що зроблено інакше, ніж у розділах вище:

| # | Дизайн | Реалізація й причина |
|---|---|---|
| 1 | «Свої посади» глядача — рядок `placement_seen` з `EmployeeId` | Для виключення глядача (списки, картки, лічильники, вхідні, зміни) — рядок знімка **або будь-які трудові відносини** особи в Org (`IEmploymentFacts.GetHeldPositions`), зокрема сумісництво, «примарні» (Q-184) і майбутні (дата початку пізніше за сьогодні). Суворіше за дизайн: власна посада випадає й тоді, коли прохід виявлення ще не бачив переведення. Перевірка резервіста — те саме правило (сумісник на ключовій посаді — 422 `reserve_person_invalid`); автозакриття `appointed` — знімок або чинні відносини Org (без майбутніх). «Хто обіймає» в картці посади — лише за `placement_seen`, як у дизайні. Q-190 |
| 2 | Керівник бачить номінації без `justification` і коментарів | Керівник (`reserve.read`) не бачить і наставника: `mentor` — null у списку, картці й наступниках. Наставник — «запис для HR» (Q-188) |
| 3 | Ключову посаду створює `reserve.manage` в області | Посаду, яку обіймає сам автор (п. 1), створити не можна: 422 `key_position_invalid`. Інакше автор вів би власних наступників. Хто веде такі посади — Q-189 |
| 4 | `closeReserveNomination {comment?}` — місце коментаря не визначено | Нова колонка `nomination.close_comment` (`[Sensitive]`, шифр, контекст `develop.nomination:{id}:close_comment`), показується лише `reserve.manage` у картці |
| 5 | Коди помилок з таблиці | Додатково: 422 `next_review_invalid` (`nextReviewOn` — від завтра до +36 міс.), 422 `comment_invalid` (коментар понад 2000), 422 `validation` (невідомий `coverage`), 422 `key_position_invalid` для архіву вже архівованої посади. Резервіст поза областю ведення (за основним місцем) — 404 `person_not_found`; неактивний, з іншого підприємства, той, хто обіймає посаду, сам автор — 422 `reserve_person_invalid` |
| 6 | Наставник — активний працівник | Активний працівник **в області `reserve.manage` автора** і не сам резервіст, інакше 422 `reserve_mentor_invalid`: id довільної особи не стає оракулом «чи працює» |
| 7 | Журнал доступу: `entityType = develop.nomination`, дії `reserve_list`, `reserve_view` | Дії додано в `AccessActions` (Audit.Contracts) і білий список `AccessLog`. `details` — лише `key_position;count=N` чи `nominations;count=N`. Відповіді змін (створення, перегляд, наставник, закриття) — картка номінації з обґрунтуванням, тому теж пишуть `reserve_view`, **до** `SaveChanges`: збій журналу — 503 і нічого не збережено. Повтор за `Idempotency-Key` спершу знову перевіряє видимість (404, як у першого запиту) і пише журнал (`reserve_view` для номінації, `reserve_list` для наступників у картці посади), лише потім віддає збережену відповідь |
| 8 | `listReserveNominations` | Лише активні номінації, без `justification`, `closeComment`, `reviews` (null навіть для `reserve.manage`: тексти — лише в картці, з `reserve_view`). Порядок — `nextReviewOn`, id; сторінка 50 |
| 9 | Лічильники `getReserveSummary` | Рахуються за видимими ключовими посадами: `readyNow` — посади з хоч одним наступником `ready_now`; `nominees` і `mentors` — різні особи серед наступників цих посад; `reviewOverdue` — номінації з `nextReviewOn` < сьогодні. Член команди керівника, номінований на посаду поза його областю, видно в списку номінацій, але не в лічильниках |
| 10 | Ліміт `reserve.max-successors` | Номінація торкається версії (`xmin`) ключової посади: паралельні номінації не перевищують ліміт (одна з них — 409 `concurrency`) |
| 11 | `development-daily`: закриття номінацій | Лише з увімкненим `development.reserve`. Без даних Org про особу номінація не закривається. Якщо закривати нічого, оновлюється підрозділ-знімок резервіста (`department_id`, область керівника), як у записах на програми. Закриття архівом посади — одразу в `archiveReserveKeyPosition`, джоба лише довершує |
| 12 | Статус закритої номінації | `appointed` — для причини `appointed`; решта причин (`by_hr`, `employment_ended`, `key_position_archived`) — `removed` |
| 13 | Ретенція номінацій — PR 3 | Зроблено в PR 2 (`development-retention`): закриті номінації з переглядами — 3 роки після `closed_at` (константа, Q-183); особа — 3 роки після звільнення (`development.retention-years-after-exit`) разом з номінаціями; звільнений наставник понад строк стирається із запису. Особи з номінаціями чи записом «наставник» додано до обходу ретенції |
| 14 | Межі налаштувань | `max-successors` 1…20, `review-months` 1…36, `review-notice-days` 0…90; поза межами — значення за замовчуванням і попередження в журнал |
| 15 | `listReserveKeyPositions` | Лише активні посади; сортування — назва підрозділу, назва посади, id; сторінка 50 (обсяг ключових посад малий, фільтр `coverage` — після підрахунку). Керівнику — посади, чий підрозділ у його області |
| 16 | Вхідні `development.reserve-review` | Тема «Кадровий резерв», посилання `/development/reserve/key-positions/{id}`; посади, на які користувач сам номінований, не показуються (відхилення 18); прострочені рахуються. Без зв'язку з особою (`reserve.manage`) — усі посади області |
| 17 | Зміни резерву — у загальному `audit.change_log` (SDR-0001: `[Sensitive]` лише назвою поля) | `key_position`, `nomination`, `nomination_review` у `audit.change_log` **не пишуться** (`ShouldAudit`, як `care.*` у Notifications): журнал змін читають ролі з `audit.read.all` без області й без виключення себе та своєї посади, зберігається він без строку, а id резервіста й посади там розкривали б, хто чий наступник. Слід змін — власні поля модуля, лише id і дати: `nominated_by_user_id`/`nominated_at`, `nomination_review` (хто, коли, готовність), `mentor_set_by_user_id`/`mentor_set_at` (остання зміна наставника), `closed_by_user_id`/`closed_at` (null — автоматично), `key_position.archived_by_user_id`/`archived_at`, `updated_by`/`updated_at`. Видаляються ретенцією резерву. API для читання сліду в PR 2 немає (лише БД, для розслідування); якщо знадобиться — лише `reserve.manage` в області з тими самими виключеннями |
| 18 | Виключення глядача — себе й посади, які він обіймає | Ще й **посади, на які глядач сам має активну номінацію**: прихована цілком — список, картка, лічильники, вхідні, наступники, і зміни (номінація, архів, перегляд, наставник, закриття) — однаковий 404. Інакше HRBP-резервіст дізнався б з ліміту, архіву чи версії посади про інших наступників. Повторне створення такої пари — 409 `key_position_exists` без `keyPositionId` |
| 19 | `version?` у перегляді й наставнику | `reviewReserveNomination` і `setReserveNominationMentor` вимагають `version`: без неї — 422 `version_required`, застаріла — 409 `concurrency` (паралельний перегляд не перезапише чужу оцінку) |
| 20 | Наставник — активний працівник | `development-daily` стирає запис про наставника, який звільнився (дані Org є, активних відносин немає); номінація лишається активною. Дані Org для сторінки номінацій — одним запитом (місця резервістів і наставників, посади резервістів) |
| 21 | `getReserveSummary.mentors` | Рахується лише за посадами, які глядач веде (`reserve.manage`); керівнику (лише `reserve.read`) — 0 (наставник — запис для HR, Q-188) |

## Зміни після рев'ю PR 2

Незалежне рев'ю коду PR 2, 2026-12-11. Виправлено (тести — unit `DevelopmentReserveTests`, архітектурні `DevelopmentReserveRules`, інтеграційні
`DevelopmentReserveTests`):

- **Журнал змін не розкриває резерв** (відхилення 17): сутності резерву виключено з `audit.change_log`; власний слід — поля модуля
  (міграція Development `ReserveChangeTrail`). Тест: після номінації, перегляду, наставника, закриття й архіву в `audit.change_log` немає ні рядків
  резерву, ні id резервістів і наставника.
- **HRBP-резервіст** (відхилення 18): посада, на яку глядач сам номінований, — 404 для читання й змін; повідомлення про ліміт — без кількості
  наступників.
- **«Обіймає»** (відхилення 1): одне правило для глядача й резервіста — знімок або будь-які відносини Org (сумісництво, майбутні);
  автозакриття `appointed` — і за сумісництвом. Тести: глядач лише з застарілим знімком, зі справжнім сумісництвом і з майбутніми відносинами.
- **Журнал доступу змін** (відхилення 7): `reserve_view` — до `SaveChanges`, збій — 503 без збережених змін.
- **Повтор за `Idempotency-Key`** (відхилення 7): видимість і журнал — до повтору збереженої відповіді (як `LogSuggestionBeforeReplay` у Veterans).
- **Версія** обов'язкова для перегляду й наставника (відхилення 19); звільнений наставник стирається джобою (відхилення 20); `mentors` для
  керівника — 0 (відхилення 21).
- **Джоба**: дані Org для звірки номінацій — одним запитом на сторінку (новий `IEmploymentFacts.GetHeldPositions`).
- **Міграція Access** `DevelopmentReserveGrants.Down` видаляє лише видані нею гранти.
- **Відоме обмеження — область керівника після переведення.** `nomination.department_id` — знімок підрозділу резервіста, його оновлює
  `development-daily`. До найближчого проходу (до доби) після переведення резервіста старий керівник ще бачить номінацію (без обґрунтування й
  наставника), а новий — ще ні; ключова посада в області керівника видна обом за підрозділом посади. Так само, як записи на програми.

## Зміни API для фронтенду (PR 2)

| Що | Зміна |
|---|---|
| `/reserve/*` | 11 ендпоінтів за таблицею «PR 2 — резерв». Без тогла `development.reserve` — 404; без `reserve.read`/`reserve.manage` — 403; змінює лише `reserve.manage` |
| `ReserveKeyPositionDto` | `id`, `positionId`, `positionName`, `departmentId`, `departmentName`, `status`, `note`, `successors` (кількість), `readyNow`, `bestReadiness`, `coverage` (`none`, `not_ready`, `ready`), `nextReviewOn` (найближчий перегляд), `canManage`, `createdAt`, `version` |
| `ReserveKeyPositionDetailDto` | Ті самі поля, плюс `holders[]` (`ReservePersonDto`: хто обіймає за знімком основного місця) і `successorList[]` (`ReserveSuccessorDto`: `nominationId`, `person`, `readiness`, `mentor` (лише `reserve.manage`), `learning` (`completedYear`, `overdue`), `idp` (null до PR 3), `lastReviewOn`, `nextReviewOn`, `reviewOverdue`). Відповідь `createReserveKeyPosition` і `archiveReserveKeyPosition` |
| `ReserveNominationDto` | `keyPositionId`, `positionName`, `keyPositionDepartmentId`/`Name`, `person`, `readiness`, `mentor`, `source`, `status`, `closedReason`, `nominatedAt`, `lastReviewOn`, `nextReviewOn`, `reviewOverdue`, `closedAt`, `learning`, `idp`, `canManage`, `justification`, `closeComment`, `reviews[]` (`id`, `reviewedOn`, `readiness`, `comment`, `byUserName`, `createdAt`), `version`. Тексти й `mentor` — лише `reserve.manage`, тексти — лише в картці. Відповідь усіх змін номінації |
| `ReserveSummaryDto` | `keyPositions`, `covered`, `readyNow`, `withoutSuccessors`, `nominees`, `mentors`, `reviewOverdue` (див. відхилення 9) |
| Тіла | `ReserveKeyPositionBody {positionId, departmentId, note?}`; `ReserveNominationBody {keyPositionId, personId, readiness, justification, mentorPersonId?}`; `ReserveMentorBody {mentorPersonId?, version?}`; `ReserveReviewBody {readiness, comment?, nextReviewOn?, version?}`; `ReserveCloseBody {comment?, version?}`; архів — `LearningVersionBody {version?}` |
| Коди | Див. відхилення 5; `key_position_exists` — з `keyPositionId`, `nomination_exists` — з `nominationId` |
| Вхідні | Нова дія `development.reserve-review` («Перегляд резерву: <посада> · <підрозділ>») за 14 днів до найближчого перегляду |
| Резервіст і наставник | Шукати через наявний `listLearningTeam?q=&departmentId=`. Підказка: не показувати керівнику блок наставника (поле null) |
| Після рев'ю PR 2 | `reviewReserveNomination`, `setReserveNominationMentor`: `version` обов'язкова (422 `version_required`). Посада, на яку користувач сам номінований, — 404 скрізь (і для змін), як посада, яку він обіймає. `key_position_exists` може прийти без `keyPositionId` (посада прихована). `getReserveSummary.mentors` для керівника — 0. Зміни номінації можуть відповісти 503 `access_log_unavailable` — тоді нічого не збережено, можна повторити. Повтор за `Idempotency-Key` після втрати видимості — 404 |

## Відхилення в реалізації PR 3

Реалізовано 2026-12-11. Що зроблено інакше, ніж у розділах вище (враховано уроки рев'ю PR 2):

| # | Дизайн | Реалізація й причина |
|---|---|---|
| 1 | Зміни ІПР — у загальному `audit.change_log` (`[Sensitive]` лише назвою поля) | `idp`, `idp_goal`, `idp_action`, `idp_review` у `audit.change_log` **не пишуться** (`ShouldAudit`), як резерв (відхилення 17 PR 2): `idp.nomination_id` пов'язує план із номінацією, а журнал змін читають ролі `audit.read.all` без області й без строку зберігання. Слід змін — поля модуля, лише id і дати: `created_by`/`updated_by`, `owner_user_id`, `activated_at`, `closed_by_user_id`/`closed_at`, `cancel_reason`, `done_by_user_id`/`done_on` дій, рядки `idp_review` (хто, коли, знімок прогресу). Видаляються ретенцією |
| 2 | Журнал доступу — картка | Рядок `idp_view` (`entityType = develop.idp`, нова дія в `AccessActions` і білому списку `AccessLog`) пише картка до читання й розшифрування, а **всі зміни** (створення, PUT, активація, скасування, закриття, перегляд, позначення й повернення дії) — до `SaveChanges`, бо відповідь — картка з текстами: збій журналу — 503 `access_log_unavailable`, нічого не збережено. Список і `/me/idp` журналу не пишуть (список — без текстів; свій план — дані самого працівника) |
| 3 | Повтор за `Idempotency-Key` | `createDevelopmentPlan` і `reviewDevelopmentPlan` перед повтором збереженої відповіді знову перевіряють видимість плану (втрачена область, власний план — 404 `idp_not_found`) і пишуть `idp_view`. Для збереженої 409 `idp_already_open` перевіряється план з `idpId` |
| 4 | `version` у PUT | `version` обов'язкова для `updateDevelopmentPlan`, `reviewDevelopmentPlan`, `closeDevelopmentPlan`, `cancelDevelopmentPlan` і (після рев'ю) `acknowledgeMyDevelopmentPlan` (422 `version_required`); для активації, позначення й повернення дії — необов'язкова (з нею застаріла — 409 `concurrency`) |
| 5 | Коди помилок з таблиці | Додатково: 422 `idp_title_invalid` (назва 1…200), `idp_goal_invalid` (порожня ціль понад 500, чужа чи повторна ціль), `version_required`, `next_review_invalid` (від завтра до +12 міс.), `comment_invalid` (понад 4000), `validation` (невідомий `status` списку); 409 `concurrency` і при паралельному призначенні того самого курсу (унікальний індекс). Особа поза областю, невідома **чи неактивна** — 404 `person_not_found` (як відсутня); номінація чужої особи, неактивна, невидима автору чи з вимкненим тоглом резерву — 404 `nomination_not_found` |
| 6 | `nominationId` у картці | `DevelopmentPlanDto.nominationId` — лише якщо глядач сам бачить номінацію в резерві (тогл, область, без своєї посади й номінації), інакше null. Працівнику — ніде (`MyDevelopmentPlanDto` без поля, перевірено архітектурним тестом) |
| 7 | Колонки таблиць | Додано: `idp.review_notified_for` (на яку дату вже надіслано `idp-review-due`), `idp.update_notified_on` (раз на день для `idp-updated`), `idp.closed_by_user_id`, `idp.cancel_reason` (`by_user`, `employment_ended`), `idp_action.idp_id` (денормалізовано для запитів і каскаду) |
| 8 | Скасування активного плану | Коментар скасування зберігається підсумковим `idp_review` (`closing = true`). Скасування **скасовує незавершене навчання, створене планом** (`source = idp`, `source_ref` — id плану; призначення — `idp_removed`, запис на програму — `idp_removed` і його курси `program_cancelled`); закриття навчання не чіпає. Призначення й записи, що існували до плану, не чіпаються ніколи. Q-192 |
| 9 | Дії курсу й програми | Курс, уже активно призначений особі, не дублюється: дія посилається на наявне призначення. Програма — наявний активний запис або новий запис `source = idp` (нове значення `EnrolmentSources.Idp`, причина скасування `EnrolmentCancelReasons.IdpRemoved`). Вид, курс і програму наявної дії змінити не можна (422 `idp_action_invalid`): іншу ціль — нова дія. Курс — лише активний; програма — активна з хоч одним активним курсом. Працівник отримує звичайні повідомлення PR 1 (`development.assigned`, `development.program-assigned`) з назвою курсу чи програми. Q-193 |
| 10 | Вилучені елементи | Вилучена (`dropped`) ціль чи дія незмінна: її повторна передача в PUT ігнорується, повернути не можна. Статус цілі — похідний: `done`, коли всі невилучені дії виконано, інакше `open` |
| 11 | Повторне ознайомлення — «назва, період, цілі й дії, строки» | Зміст порівнюється відбитком (назва, період, тексти, строки, вид і курс/програма невилучених цілей і дій): редагування тексту теж скидає ознайомлення; PUT без змін — ні. Позначення дії, перегляд і закриття зміст не змінюють. `idp-updated` — раз на день (`update_notified_on` у сутності, дедуплікація з датою) |
| 12 | `development.idp-review-due(IdpId, UserId)` | Подія несе й `NextReviewOn` (дата): обробник надсилає лише якщо отримувач досі власник, дата та сама, власник — не працівник плану й досі має `development.idp.manage` з областю, що охоплює підрозділ плану (`IAccessDirectory.FindUsersByPermission`; після рев'ю). Інакше план «без власника»: лист не йде, дію `development.idp-review` бачать усі тримачі `idp.manage` області. Лист і повідомлення — підрозділ і дата, без назви плану й ПІБ. Надсилається раз на дату (`review_notified_for`) за `development.idp.review-notice-days` до строку |
| 13 | `/me/idp` | Доступ — `access.me.read` (будь-яка роль) і зв'язок з особою, а не `development.learning.self` (після рев'ю, Q-194). Відповідь `{linked, current, closed[]}`: активний план і закриті (до 20), без чернеток і скасованих; без `nominationId`, `warnings`, підрозділу й вилучених цілей та дій. Працівник бачить коментарі переглядів і підсумок закриття (припущення Q-180, Q-191). Без зв'язку з особою — `linked = false` |
| 14 | `listDevelopmentPlans` | `status` за замовчуванням `open` (чернетки й активні); також `draft`, `active`, `closed`, `cancelled`, `all`. `reviewDue=true` — активні з `next_review_on` ≤ сьогодні + notice (зокрема прострочені). `departmentId` поза областю — 404 `department_not_found`. Сторінка 50, курсор за id. Без зв'язку з особою — порожньо |
| 15 | Межі налаштувань | `review-months` 1…12, `review-notice-days` 0…90, `max-goals` і `max-actions-per-goal` 1…50; поза межами — значення за замовчуванням і попередження в журнал |
| 16 | Вхідні `development.idp-review` | Лише зі зв'язком з особою (fail-closed) і в області `idp.manage`; власний план не показується навіть власнику; посилання `/development/idps/{id}`, тема «План розвитку»; прострочені рахуються. Після рев'ю: план, власник якого втратив доступ (див. 12), показується всім тримачам `idp.manage` області |
| 17 | Поле `idp` у резерві | `ReserveSuccessorDto.idp` і `ReserveNominationDto.idp` тепер заповнені: виконано / усього дій активного ІПР особи (без вилучених); тогл `development.idp` вимкнено — null. **Перетин областей (відхилення):** прогрес ІПР бачить кожен, хто бачить номінацію в резерві (`development.reserve.read`/`manage`), навіть без `development.idp.manage` чи поза областю ІПР. Віддаються лише два числа — без назви, цілей, дій і коментарів; прийнято свідомо, бо прогрес розвитку — частина оцінки готовності наступника |
| 18 | Звільнення | `development-daily` ставить `cancelled` з `cancel_reason = employment_ended` (і чернетці); незавершені призначення скасовує правило зрізу 1. Ретенція: ІПР особи — разом з нею (3 роки після звільнення, `development.retention-years-after-exit`), подія `development.plans-purged` прибирає повідомлення й листи з ключами `development:idp:{id}:…`. Курси, на які посилаються дії ІПР, ретенція курсів не видаляє |
| 19 | Список слів резерву | Константа `IdpRules.ReserveWords`: «резерв», «наступник», «ключова посада», «ключову посаду», «ключової посади», «кадровий резерв» (без регістру, підрядок). Хто веде список — Q-193. Після рев'ю перевіряються й коментарі переглядів та закриття |
| 20 | Повідомлення працівнику | Після рев'ю: `development.idp-activated` і `development.idp-updated` — без назви плану (вільний текст): загальне формулювання, кінець періоду, посилання `/me/idp`. Міграція Notifications `IdpTemplatesWithoutTitle` перезаписує шаблони; `plan` прибрано з білого списку, `LearningPlanNotice` назви не має |
| 21 | Строки дій | Після рев'ю: строк дії — у межах періоду плану, нової дії — ще й не в минулому (422 `idp_action_invalid`). Зміна строку дії чи кінця періоду переносить строк активних призначень, створених планом (`source = idp`, `source_ref` — id плану); наявні до плану призначення й курси записів на програму не чіпаються (строки програм — за налаштуванням програми) |
| 22 | Заблоковані дії | Після рев'ю: відкрита дія курсу чи програми, чиє призначення чи запис скасовано або курс чи програму архівовано до проходження, має `blocked = true` (картка й `/me/idp`). Обчислюється під час читання (`IdpRules.Blocked`), а не позначкою щоденної задачі: відповідь завжди актуальна, без затримки до доби й без нової колонки; щоденна задача такі дії не закриває. Дію треба вилучити й додати нову |

## Зміни API для фронтенду (PR 3)

| Що | Зміна |
|---|---|
| `/idps/*`, `/me/idp/*` | 12 ендпоінтів за таблицею «PR 3 — ІПР». Без тогла `development.idp` — 404; без `development.idp.manage` (`/idps`) — 403. `/me/idp` після рев'ю доступний будь-якій ролі (`access.me.read`), без зв'язку з особою — `linked = false` |
| `DevelopmentPlanDto` | `id`, `person` (`personId`, `fullName`, `positionName`, `departmentName`), `departmentId`, `departmentName`, `nominationId` (див. відхилення 6), `title`, `periodFrom`, `periodTo`, `status`, `ownerUserId`, `ownerName`, `isOwner`, `activatedAt`, `contentChangedAt`, `acknowledgedAt`, `changedSinceAcknowledged`, `nextReviewOn`, `reviewDue`, `closedAt`, `cancelReason`, `progress` (`done`, `total`), `goals[]` (`id`, `position`, `title`, `dueOn`, `status`, `actions[]`: `id`, `position`, `kind`, `title`, `courseId`, `courseTitle`, `programId`, `programTitle`, `assignmentId`, `assignmentStatus`, `programEnrolmentId`, `enrolmentStatus`, `dueOn`, `status`, `doneOn`, `doneBy`, `doneByUserName`, `blocked` — після рев'ю), `reviews[]` (`id`, `reviewedOn`, `closing`, `comment`, `doneActions`, `totalActions`, `byUserName`, `createdAt`), `warnings[]`, `createdAt`, `version`. Відповідь усіх змін |
| `DevelopmentPlanPageDto` | `items[]` (`DevelopmentPlanSummaryDto`: без цілей, дій і коментарів; `isOwner`, `reviewDue`, `changedSinceAcknowledged`, `progress`, `version`), `nextCursor` |
| `MyDevelopmentPlansDto` | `linked`, `current` (`MyDevelopmentPlanDto` або null), `closed[]`. Відповідь і `acknowledgeMyDevelopmentPlan` |
| Тіла | `DevelopmentPlanBody {personId, title, periodFrom, periodTo, nominationId?}`; `DevelopmentPlanUpdateBody {title, periodFrom, periodTo, goals[{id?, title, dueOn?, actions[{id?, kind, title?, courseId?, programId?, dueOn?}]}], version}`; `DevelopmentPlanReviewBody {comment, nextReviewOn?, version}`; `DevelopmentPlanCommentBody {comment?, version}` (закриття, скасування); активація, дії, ознайомлення — `LearningVersionBody {version?}` |
| Коди | Див. відхилення 5; `idp_already_open` — з `idpId`. Зміни можуть відповісти 503 `access_log_unavailable` — нічого не збережено, можна повторити |
| Підказки | `warnings: ["idp_text_mentions_reserve"]` — показати підказку на формі, не блокувати. Для дій курсу й програми не показувати кнопку «Виконано» (409 `idp_action_not_completable`); «Повернути» — лише для `doneBy = user`. Після PUT дія курсу в активному плані вже має `assignmentId` |
| Вхідні | Нова дія `development.idp-review` («Перегляд ІПР · <підрозділ>») за 7 днів до перегляду |
| Резерв | `idp` у наступниках і номінаціях тепер заповнено (див. відхилення 17) |
| Після рев'ю PR 3 | `acknowledgeMyDevelopmentPlan`: `version` обов'язкова (422 `version_required`, застаріла — 409 `concurrency`). `warnings` відповіді `reviewDevelopmentPlan`, `closeDevelopmentPlan`, `cancelDevelopmentPlan` і картки враховують коментарі. Дія з `blocked = true` — показати «Навчання скасовано або в архіві: замініть дію», кнопок немає. PUT: строк дії поза періодом чи (для нової) у минулому — 422 `idp_action_invalid`; після зміни строку дії чи періоду `assignmentStatus`/строк призначення оновлено. Повтор `createDevelopmentPlan`/`reviewDevelopmentPlan` за `Idempotency-Key` віддає поточну картку (заголовок `Idempotency-Replayed`), а не збережену. `LearningProgramEnrolmentDto.ruleId` — лише для `source = rule` (для запису ІПР — null). Лист і повідомлення працівнику — без назви плану |

## Зміни після рев'ю PR 3

Незалежне рев'ю коду PR 3, 2026-12-11. Виправлено (тести — unit `DevelopmentPlanTests`, архітектурні `DevelopmentPlanRules`, інтеграційні
`DevelopmentPlanTests`):

1. **Коментарі перегляду й закриття** (бачить працівник у `/me/idp`) перевіряються на слова резерву: `warnings` картки й відповідей перегляду,
   закриття й скасування.
2. **Назва плану не йде в повідомлення** (відхилення 20): шаблони `idp-activated` і `idp-updated` — загальне формулювання, кінець періоду й
   посилання (міграція Notifications `IdpTemplatesWithoutTitle`); `LearningPlanNotice` без назви, `plan` прибрано з білого списку.
3. **Перенесення курсу чи програми в іншу ціль**: нові дії зв'язуються до звільнення вилучених, тож нова дія лишається за наявним активним
   призначенням чи записом (раніше — за щойно скасованим); курс запису, на який посилається дія «курс», не скасовується разом із записом.
4. **Нагадування власнику, який утратив доступ** (відхилення 12, 16): лист не йде; дію перегляду бачать тримачі області.
5. **`/me/idp`** — `access.me.read` і зв'язок з особою замість `development.learning.self`; тогл лишається. Q-194 закрито.
6. **Строки** (відхилення 21): новий період застосовується до нових призначень у тому самому PUT; перевірка строку дії; зміна строку дії чи
   періоду переносить строк призначень плану.
7. **Заблоковані дії** (відхилення 22): `blocked` у картці й `/me/idp`.
8. **`ruleId` запису на програму** — лише для `source = rule`.
9. **Повтор за `Idempotency-Key`**: замість збереженої картки — поточна (з `nominationId` за поточною видимістю резерву).
10. **Ознайомлення** вимагає `version` (відхилення 4).
11. **Тести**: прибирання за власними id (призначення, записи, повідомлення й листи `development:idp:*`, події outbox), перевірки після
    `RunDaily` — за власними id, `WithToggle` — upsert з відновленням і відсутнього рядка.
12. **Документи**: ретенція закритих і скасованих планів — у Q-183 і розділі «Ретенція»; перетин областей поля `idp` у резерві — відхилення 17.

## Доповнення 2026-12-22: правила для резерву й наставників (БВ-4)

**Рішення.** Тригери `reserve` (людину внесено до резерву) і `mentor` (людина стала наставником наступника) доступні в правилах, але
самі нічого не призначають. HRM показує координатору пропозицію, а призначає людина. Автоматичний курс прийшов би листом
і став би видимий у «Моєму навчанні», тобто розкрив би номінацію (Q-178).

- **Звідки пропозиції.** Їх обчислюємо щоразу: активні правила × активні номінації. `reserve`: `nominated_at` не раніше активації
  правила, навчання для наступника. `mentor`: `mentor_set_at` (або `nominated_at`) не раніше активації, навчання для наставника. Фільтри
  підрозділів і посад беремо за місцем роботи того, кому призначаємо. Немає пропозиції, якщо навчання вже призначене, пройдене
  (коли ввімкнено «не призначати тим, хто пройшов»), в архіві або людина не працює.
- **Пауза правила.** Як і для інших тригерів, правило діє лише вперед: після відновлення старі пропозиції не повертаються.
- **Що зберігаємо.** Лише рішення: `reserve_proposal_decision` (`rule_id`, `nomination_id`, `person_id`, `decision` `accepted`/`dismissed`, хто, коли).
  Рядок зникає разом із номінацією, у `change_log` не потрапляє, посилання на призначення немає.
- **Подій тригерів і `rule_application` немає.** Журнал правила бачать ролі з `development.rule.manage` без права на резерв.
- **Хто бачить.** Той, хто веде резерв цієї ключової посади (`development.reserve.manage`) і може призначати навчання цій людині
  (`development.assignment.manage`). Про себе не бачить ніхто, ні як про наступника, ні як про наставника. Нових прав немає. Список пише журнал
  доступу до відповіді, без журналу 503.
- **Погодження.** Звичайне ручне призначення або запис на програму від імені координатора, без згадки правила чи резерву. Рішення й
  призначення зберігаються разом; повтор дає 409 `proposal_decided`. Екран нагадує, що сама назва курсу видна людині й не має видавати резерв.
- **Вхідна дія** `development.reserve-proposal`: одна на всіх, лише кількість.
- **Тогл** `development.reserve-proposals`, увімкнено міграцією; потребує `development.rules` і `development.reserve`.
- **Екрани.** `/development/reserve?tab=proposals`; форма правила пояснює, що це лише пропозиція.
- Відкрите питання: Q-368.

### Наставник новачка (Q-179, робоче рішення Claude, 2026-12-22)

Подія правила `newcomer_mentor`: щоденний прохід бере наставників чинних справ адаптації через порт `IMentorAssignments` (Platform; реалізація в
Onboarding, ребра Development → Onboarding немає) і призначає навчання саме, бо людина й так знає, що вона наставник. Одна подія на справу й
наставника. Наставник без прив'язки до особи події не дає. Правило створює адміністратор навчання, готового немає.

| Метод і шлях | `operationId` | Дозвіл |
|---|---|---|
| `GET /reserve/proposals` | `listReserveProposals` | `reserve.manage` (журнал) |
| `POST /reserve/proposals/accept` `{ruleId, nominationId, personId}` | `acceptReserveProposal` | `reserve.manage` і область `assignment.manage` |
| `POST /reserve/proposals/dismiss` `{ruleId, nominationId, personId}` | `dismissReserveProposal` | `reserve.manage` і область `assignment.manage` |

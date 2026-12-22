---
type: tdd
title: HR Admin, зріз 3 — кадрові події (прийом, переведення, зміна окладу, звільнення) як журнал обробки наказу з кроками 1С → DocNet → копія 1С; входи з запитів HR і справ Onboarding, ручний адаптер «пакет + позначка», звірка з Org
project: hrm
status: done
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: ["https://github.com/Serhiimozhovyi/HRM/pull/45", "https://github.com/Serhiimozhovyi/HRM/pull/49", "https://github.com/Serhiimozhovyi/HRM/pull/50", "https://github.com/Serhiimozhovyi/HRM/pull/57"]
created: 2026-12-12
updated: 2026-12-12
---

# HR Admin, зріз 3: кадрові події й обробка наказів з 1С і DocNet — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-hr-events-orders.md`. PRD немає. Зріз лише
бекендовий: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI». Обсяг
розраховано на команду з двох людей і чотири PR приблизно по дню.

Вимоги взято з [BRD кадрової автоматизації](../brd.md) і [прототипу](../assets/mockup/index.html), екран 01 «Кадрові
події і контроль бюджету» (список подій із кроком і терміном, плитки якості):

- **БВ-1** прийом: «… → 1С → DocNet → …» — частина «наказ у 1С і DocNet». Збір даних, анкета, доступи й адаптація вже
  є в Candidate Portal і Onboarding;
- **БВ-2** переведення: «заявка керівника → перевірка вакансії/ШР → C&B → погодження → 1С → наказ → …» — заявка й
  погодження C&B уже є в запитах HR, зріз додає перевірку штатної одиниці, 1С і наказ;
- **БВ-3** зміна окладу — лише «передача в 1С». Контроль бюджету й діапазону, маршрут погодження відкладено;
- **БВ-4** звільнення: «… → наказ → …» — частина «наказ у 1С і DocNet». Заява, погодження керівника, розрахунок і
  обхідний лист уже є в справі звільнення Onboarding;
- **БВ-6** — плитки «незавершені процеси», «прострочені кроки», «бракує документів», «чекає передачі в 1С».

Власник продукту 2026-12-10: «розробляй на моках, питання виписуй окремо». Доступу до 1С і DocNet немає (Q-11). Усі
дані в сідах і тестах вигадані.

Рішення, на які спираємося: ADR-0001, ADR-0005, ADR-0006, ADR-0008, ADR-0009, ADR-0010, ADR-0011, ADR-0016, ADR-0019,
ADR-0021, [SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Нове:
[ADR-0025](../../../adr/0025-hr-events-journal-onec-docnet-ports.md) — кадрова подія як журнал обробки наказу без
власних погоджень, pull-стрічка справ Onboarding, внутрішні порти `IOneCWriter` і `IDocNetGateway` з ручним
адаптером, підтвердження звіркою з копією Org.

## Мета і критерій успіху

1. **Один журнал (БВ-1–4).** Кожен прийом, переведення, зміна окладу й звільнення, що проходить через HRM, має рівно
   одну кадрову подію `HE-000123` з кроками `prepare` → `onec` → `docnet` (→ `confirm`), виконавцем і терміном кроку.
   Подія відкривається сама:
   - погоджений запит HR на переведення чи зміну окладу — у `RequestWorkflow.Apply`, тобто в тій самій транзакції,
     що й застосування рішення, для всіх трьох шляхів погодження (ручне рішення, подія BPMS, звірка джобою);
   - справа адаптації з датою виходу — прийом;
   - справа звільнення (з будь-якого джерела: вручну, з ВТ, з запиту) — звільнення.

   Справи Onboarding потрапляють у журнал не пізніше ніж за 15 хвилин. Повтор джоби чи рішення не створює другої
   події. Кадровик може відкрити подію вручну для особи з Org; якщо пізніше прийде справа Onboarding для тієї самої
   особи, виду й дати (±30 днів), стрічка приєднає її до ручної події, а не створить другу.
2. **Жодного повторного погодження.** У події немає кроку «погодити». Погодження лишаються в запиті HR (ADR-0016) і в
   справі звільнення. Переведення, погоджене C&B, одразу йде в обробку.
3. **1С і DocNet без доступу (ADR-0008, ADR-0011).** На кроці `onec` кадровик вивантажує пакет наказу (`.xlsx` або
   `.json`, один чи до 200 подій разом) і позначає «внесено в 1С» з номером і датою наказу — по одній події чи
   пакетом. На кроці `docnet` — пакет картки документа й «підписано в DocNet». Кожен експорт і кожна позначка пишуться
   в журнал обмінів. З адаптером `stub` (лише Local, CI, Testing) обидва кроки проходять самі.
4. **Підтвердження з копії 1С.** Обробник `org.imported` і нічна джоба `hr-events-nightly` закривають крок `confirm`,
   якщо копія показує зміну:
   - прийом — трудові відносини особи з датою початку = дата події;
   - переведення — місце роботи в цільовому підрозділі й на посаді з датою = дата події;
   - звільнення — `end_date` трудових відносин = останній день. Дату Onboarding уже знімає в
     `exit_case.org_end_date`; стрічка віддає її, і HR Admin не читає Org удруге.

   Інша дата дає позначку «розбіжність» з кодом, без автоматичного закриття. Зміна окладу кроку `confirm` за
   замовчуванням не має: подія закривається після `docnet` (окладів HR Admin не читає, ADR-0021).
5. **Зв'язок з джерелами без дублів.**
   - Подія переведення чи зміни окладу виконана — запит HR стає `done` (`HrRequest.CompleteByHrEvent`, керівник
     отримує наявне повідомлення `hr-requests.done`).
   - Наказ, внесений через подію, ставить «наказ оформлено» в справі звільнення і закриває пункти справи адаптації
     кроку 4 («Внесення в 1С»); підписання в DocNet закриває пункти кроку 5.
   - «Наказ оформлено», поставлений у справі, закриває крок `onec` події з джерела, один раз і без зворотного сигналу.
   - Поки подія відкрита, «Оформити наказ про звільнення» й «Дата звільнення в Org розходиться» веде подія: вхідні
     Onboarding ці пункти для такої справи не показують.
6. **Якість процесів (БВ-6).** `GET /hr-events/summary` дає плитки в області користувача: незавершені, прострочені
   кроки, бракує документів (прострочений `prepare`), чекає передачі в 1С (активний `onec`), розбіжності з 1С. Плитку
   «незавершені процеси» на загальному екрані веде `/hr-control/summary` (див. «Плитки БВ-6»). Прострочений крок один
   раз повідомляє виконавця (або кадровиків підрозділу) листом і в застосунку й дає вхідну дію; події, відкриті
   наздоганянням, не повідомляють.
7. **Безпека.** У `hr_event` немає ПІБ і сум. Новий оклад є лише в пакеті для 1С, лише з `hradmin.hr-event.pay`, з
   записом у `audit.access_log` до видачі. Те саме правило — у картці запиту HR (`getHrRequest`, проміжне рішення Q-210):
   `newSalary` у `form` бачить ініціатор або власник `pay`, область якого містить підрозділ запиту (показ — рядок
   `audit.access_log`, `details = salary`); решті ключа немає. Списки, «Вхідні» й сповіщення окладу не несуть. Примітки зашифровані. Події outbox несуть лише id і коди.
   AI у зрізі немає.
8. **Тогли.** `hr-events` і три дочірні за замовчуванням вимкнені, у Local їх вмикає LocalSeeder. Вимкнено
   `hr-events` — ендпоінти 404, джоби нічого не роблять, запити й справи працюють як до зрізу (ручне «Виконано»,
   ручне «наказ оформлено», вхідні Onboarding як раніше).
9. Усі перевірки попередніх зрізів у силі: області (чужий підрозділ — 404), `[Sensitive]`, аудит, граф модулів (нових
   ребер немає), `./build.sh verify`.

## Як зараз

Код на `main` станом на 2026-12-12 (`38bf5c4`).

- **Запити HR** (`Modules/HrAdmin`, TDD [manager-requests](../../2026-12-manager-cabinet/tdd/manager-requests.md)).
  - Види `transfer`, `salary_change`, `dismissal` (`HrAdminContracts.cs`, `HrRequestTypes`).
  - Форми зашифровані цілком: `TransferForm` (цільові підрозділ і посада, дата, `NewSalary`, `TemporaryUntil`),
    `SalaryChangeForm` (`NewSalary`, дата) — `Domain/RequestForms.cs:10-14`. `getHrRequest` розшифровує форму для
    кожного, хто бачить картку (`Application/RequestQueries.cs:56`), окремого дозволу на суму немає.
  - Погодження — один крок `IProcessEngine`. Результат застосовує `RequestWorkflow.Apply` (синхронний, без
    збереження) з трьох місць: `DecideRequestHandler` (ручний рушій, `RequestDecisions.cs:101`),
    `ProcessCompletedHandler` (подія `processes.completed`, `RequestEvents.cs:29`) і `RequestWorkflow.Reconcile`
    (джоба `hr-requests-sync`, `RequestWorkflow.cs:224`). Кожен передає заздалегідь обчислений
    `await workflow.HandoverOn(type, ct)`.
  - Передачу виконання позначає `HrRequest.Handover` (зараз лише `development`): `ApplyOutcome(..., toDevelopment)`,
    `CompleteByDevelopment` (`Domain/RequestEntities.cs:315`) — системне закриття, false без змін, якщо запит уже не
    переданий.
  - Погоджений запит кадровик закриває вручну «Виконано» (`DoneRequestHandler`, `MarkDone`).
  - Звільнення одразу стає `done` і подією `hr-requests.dismissal-approved` створює справу в Onboarding
    (`ExitFromRequest.cs:22`).
- **Прийом.**
  - Recruiting `hired` → Onboarding створює справу адаптації (`Onboarding/Application/Cases.cs:39-79`). Статуси —
    `preboarding`, `probation`, `extended` (активні), `completed`, `terminated`, `cancelled` (`CaseStatuses`).
  - Пункти шаблону мають стабільний ключ кроку процесу `process_step`: «Внести фізособу й наказ у 1С» — крок 4,
    «Підписання в DocNet» — крок 5 (міграція `Initial`, сід шаблону `default`). Картка справи будує 8 кроків з них
    (`CaseViews.Steps`: «4 — Внесення в 1С», «5 — Підписання в DocNet»).
  - Пакет особового листка для 1С і «Внесено в 1С» уже є в Candidate Portal
    ([candidate-questionnaire](../../2026-12-candidate-questionnaire/tdd/candidate-questionnaire.md), «Пакет для 1С»).
  - Рішення по ВТ ставить кадровику задачу «Оформити наказ за рішенням по випробувальному терміну»
    (`Probation.cs:89-97`), закриває її `AcknowledgeDecisionHandler`. Справа звільнення з ВТ створюється лише після
    цього (`ExitCases.cs:255`, `exit_source_not_acked`), тобто наказ про звільнення з ВТ уже оформлено.
- **Звільнення.**
  - `onboard.exit_case`, статуси `in_progress`, `separated` (активні), `closed`, `cancelled`; джерела `manual`,
    `probation`, `hradmin`. Зміни закритої справи кидають 409 `case_closed` (`EnsureActive`).
  - Ручні позначки `OrderAckAt` («наказ оформлено», вимагає категорію) і `SettlementAckAt`, ендпоінт
    `POST /offboarding/cases/{id}/order-ack`.
  - Звірка з Org уже є: `ExitCaseWorker.Daily` знімає `OrgEndDate` з `GetEmployment` (тогл
    `offboarding.org-reconcile`, `ExitJobs.cs:182`).
  - Вхідна дія кадровика `offboarding.hr-attention` (`OnboardingActionSource.ExitHrAttention`) показує, серед іншого,
    «Дата звільнення в Org розходиться з останнім днем» і «Оформити наказ про звільнення» (за ≤ 3 дні до останнього
    дня без `OrderAckAt`).
- **Processes** — однокроковий ручний рушій і BPMS на заглушці (ADR-0016). Кроків «внесено в 1С» немає.
- **Контроль даних** (зріз 1). `control_task`, правила `maternity-return`, `demobilized-return`. Плитки
  `/hr-control/summary` рахують свої задачі й прострочені запити HR (БВ-6).
- **Org.** Без запису в 1С (ADR-0008, етап 1). Для звірки є `IOrgDirectory.GetStaffingUnit`,
  `IOrgOverview.GetStaffing`, `IEmployeeDirectory.GetEmployments` / `GetEmployment`, `IEmploymentFacts.GetHeldPositions`,
  подія `org.imported`.
- **Audit.** `IAccessLog.Record(entityType, entityId, action)` і `RecordMany(entityType, ids, action[, details])`.
- **Граф** (`Tests/Hrm.ArchitectureTests/ModuleGraphRules.cs`): HrAdmin → Org, Access, Files, Processes, Audit;
  Onboarding → HrAdmin; Notifications → HrAdmin; HrAdmin → Onboarding і HrAdmin → Compensation заборонені.
- **Worker** (`Hosts/Hrm.Worker/RecurringJobsRegistrar.cs`): `hr-requests-sync` кожні 5 хв, `hr-requests-daily`,
  `onboarding-daily`, `development-triggers` о 07:00; нічні ретенції й перевірки займають 03:00, 03:15, 03:30, 03:40,
  03:45, 03:50.

Отже, погодження всіх чотирьох подій уже є, частина «наказних» позначок і звірка дати звільнення — теж. Не вистачає
обробки наказу після погодження, портів 1С/DocNet і одного журналу. Зріз будує саме це, а наявне в Onboarding
використовує й не дублює (див. «Що бере на себе подія в Onboarding»).

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Контроль бюджету ФОП і діапазону грейду в зміні окладу, маршрут «керівник → C&B → фін. директор» | БВ-3 | Бюджету ФОП немає (БВ-9 відкладено, Q-55, Q-82). Діапазони в Compensation, а ребро HrAdmin → Compensation суперечить ADR-0021. Маршрут — BPMS (Q-81). Окремий зріз з новим ADR (Q-207) |
| Перевірка вакансії/ШР як блокування | БВ-2 | Лише попередження `checks` (див. «Перевірки»). Блокувати без реального ШР з 1С ризиковано |
| Реальні адаптери `onec` (HTTP-сервіс/OData, ADR-0008 етап 2) і `docnet` | БВ-1–4 | Немає доступу й контракту (Q-11, Q-206). Імена зарезервовано, старт із ними падає |
| Збір даних і документів кандидата, ІТ-доступи, посадова інструкція, адаптація | БВ-1 | Уже є: Candidate Portal (анкета, пакет особового листка) і Onboarding |
| Розрахунок і обхідний лист | БВ-4 | Уже є в справі звільнення (`SettlementAckAt`, чек-лист). Подія бере лише наказ |
| Накази за рішеннями по ВТ «пройшов» і «продовжити» | БВ-5 | Не входять у БВ-1–4. Лишаються задачею «Оформити наказ» у справі адаптації. Дострокове завершення дає справу звільнення вже з оформленим наказом — подія не вимагає його вдруге |
| Наказ про повернення з тимчасового переведення (`temporary_until`) | БВ-2 | Окрема кадрова подія за датою закінчення. Поки дата лише в пакеті й картці. Додамо видом каталогу після Q-205 |
| Надбавка, суміщення, відпустки, декрет, мобілізація як кадрові події | — | Немає в БВ-1–4. Каталог видів розширюється кодом без зміни схеми. Правила `maternity-return`, `demobilized-return` лишаються задачами контролю |
| Зміна доступів при переведенні | БВ-2 | Порту доступів немає (Q-71). Самі доступи ІТ змінює вручну; задачу для ІТ додано 2026-12-22, див. «Крок C&B і зміна доступів» |
| AI-перевірка документів і пакета | — | Немає вимоги. Будь-яка AI-дія — лише AI-задачею через MCP без ПД (ADR-0007), окремим рішенням |
| Telegram | — | Адаптера немає (ADR-0009). Канали — email і in-app |
| Екран налаштування кроків і SLA | — | Settings (ADR-0006). Свій екран — після Q-205 |
| Багатокрокові маршрути й повернення на доопрацювання всередині події | — | ADR-0001, ADR-0016: лише BPMS |

## Рішення

### Модулі й граф

| Що | Модуль | Чому |
|---|---|---|
| Подія, кроки, історія, журнал обмінів, пакети, звірка | HR Admin (`hradmin`) | RFC, розділ 5; ADR-0025 |
| Стрічка справ прийому й звільнення (`IHrEventSourceFeed`) | Реалізує Onboarding, контракт у `HrAdmin.Contracts` | Як `IDismissalCaseLookup`: HR Admin не знає Onboarding |
| Реакції на `hr-events.*` (наказ оформлено, пункти кроків 4/5, позначка «подію веде HR Admin») | Onboarding (підписник) | Ребро Onboarding → HrAdmin уже є |
| Листи й повідомлення в застосунку | Notifications (підписник подій HR Admin) | Як у запитах і контролі |

Нових ребер графа немає. Новий архітектурний тест `Hr_event_ports_are_internal_to_hr_admin`: `IOneCWriter` і
`IDocNetGateway` не з'являються в жодній Contracts-збірці.

### Дані (схема `hradmin`, міграції `HrEvents` у PR 1, `HrEventRequests` у PR 2, `HrEventExchange` у PR 3, `HrEventFeed` у PR 4)

| Таблиця | Ключове |
|---|---|
| `hr_event` | `id`; `number` (послідовність `hr_event_number_seq`, показ `HE-000123`); `kind` (`hire`, `transfer`, `salary_change`, `dismissal`); `origin` (`request`, `onboarding`, `offboarding`, `manual`); `source_ref` (`hradmin.hr_request:{id}`, `onboard.onboarding_case:{id}`, `onboard.exit_case:{id}`; null для ручних, доки стрічка не приєднала справу), частковий унікальний `(source_ref) where source_ref is not null`; `request_id?`; `person_id?` (для прийому до реєстрації особи — null); `employment_id?`; `department_id` (область: поточний підрозділ, для прийому — цільовий); `target_department_id?`, `target_position_id?`, `staffing_unit_id?`; `effective_date`; `temporary_until?`; `status` (`open`, `in_progress`, `awaiting_confirmation`, `done`, `cancelled`); `current_step?`; `handler_user_id?`; `checks text[]` (коди попереджень); `mismatch_code?` (`date_differs`, `position_differs`, `not_found_after_days`); `backfilled bool` (відкрито наздоганянням, див. «Терміни»); `created_by?`, `created_at`, `updated_at`, `done_at?`, `cancelled_at?`, `purged_at?`, `xmin`; `note` і `cancel_reason` (`[Sensitive]`, шифр, контекст `hradmin.hr_event:{id}:…`). PR 4 додає: `source_status?` (`active`, `finished`, `cancelled`, `missing`), `source_synced_at?`, `source_order_ack_seen_at?`, `source_attached_at?`. Індекси `(status, department_id)`, `(handler_user_id, status)`, `(kind, effective_date)`, `(person_id, kind) where status in (open, in_progress, awaiting_confirmation)` |
| `hr_event_step` | `id`, `event_id`, `code` (`prepare`, `onec`, `docnet`, `confirm`), `seq`, `status` (`pending`, `active`, `done`, `skipped`, `waiting_adapter`, `failed`), `activated_at?`, `due_on?`, `done_at?`, `done_by?`, `done_origin?` (`manual`, `adapter`, `reconcile`, `source`), `reference?`, `reference_date?`, `external_ref?` (id в 1С/DocNet), `note` (`[Sensitive]`, шифр, контекст `…:step:{code}:note`), `skip_reason` (`[Sensitive]`, шифр), `overdue_notified_on?`, `xmin`. Унікальний `(event_id, code)`. Інваріанти (check-обмеження й доменні тести): `status = done` ⇒ `done_origin` і `done_at` не null; `code = onec and status = done` ⇒ `reference_date` не null, а `reference` не null, крім `done_origin = source`; `done_origin = source` лише для `prepare` (зі статусом `skipped`) і `onec` (`done`) |
| `hr_event_log` | `id`, `event_id`, `at`, `by?`, `kind` (`created`, `claimed`, `step_done`, `step_skipped`, `step_reopened`, `adapter_submitted`, `adapter_failed`, `reconciled`, `mismatch`, `source_attached`, `source_changed`, `source_missing`, `cancelled`, `done`, `purged`), `step?`, `data jsonb` (лише коди, дати й id) |
| `hr_event_exchange` (PR 3) | Журнал обмінів (ADR-0011): `id`, `event_id?` (null для пакетних дій), `event_ids uuid[]`, `system` (`onec`, `docnet`), `adapter` (`manual`, `stub`, `onec`, `docnet`), `operation` (`export`, `submit`, `poll`, `mark`), `format?` (`xlsx`, `json`), `status` (`ok`, `failed`), `error_code?`, `external_ref?`, `by?`, `at` |

Імен і сум у таблицях немає. Список і картка беруть ПІБ і посаду з `IEmployeeDirectory.GetCards`. Для прийому без
`person_id` ім'я дає стрічка Onboarding наживо (`IHrEventSourceFeed.GetDisplayNames`, PR 4), без збереження; до PR 4
таких подій немає.

**Валідатор `reference`** (номер наказу чи документа DocNet): 1–64 символи; дозволені літери (латиниця й кирилиця,
включно з «ї», «є», «ґ», «і»), цифри, пробіл, `№`, `/`, `-`, `.`; принаймні одна цифра. Приймає «15-ос»,
«№ 12/в», «К-0042.1»; відхиляє рядок без цифр (так ПІБ у поле не потрапить) і будь-які інші символи (`422 validation`).

### Каталог видів і кроків (код + Settings)

| `kind` | Кроки за замовчуванням | Звідки | `confirm` |
|---|---|---|---|
| `hire` | `prepare`, `onec`, `docnet`, `confirm` | справа адаптації з `StartDate` (PR 4); вручну | відносини особи з `StartDate` = дата |
| `transfer` | `prepare`, `onec`, `docnet`, `confirm` | погоджений запит `transfer` (PR 2); вручну | місце в `target_department_id` (і `target_position_id`, якщо вказано) з `StartDate` = дата |
| `salary_change` | `prepare`, `onec`, `docnet` | погоджений запит `salary_change` (PR 2); вручну | немає за замовчуванням: подія `done` після `docnet`. Якщо вид додано в `hr-events.confirm-kinds`, `confirm` лише ручний (окладів HR Admin не читає, ADR-0021) |
| `dismissal` | `prepare`, `onec`, `docnet`, `confirm` | справа звільнення, будь-яке джерело (PR 4); вручну | `EndDate` трудових відносин = останній день |

Що означають кроки:

- `prepare` — «дані й документи перевірено». Кадровик дивиться анкету й справу за посиланням і позначає крок.
- `onec` — «наказ внесено в 1С» з номером і датою.
- `docnet` — «підписано в DocNet».
- `confirm` — «зміна видна в копії 1С».

Кроки йдуть послідовно; активний один. `docnet` можна пропустити з причиною (накази, що не йдуть через DocNet). Набір
кроків фіксується при відкритті події з Settings `hr-events.docnet-kinds` і `hr-events.confirm-kinds`
(«припущення — підтвердити», Q-205). Порядок «1С → DocNet» узято з БВ-2 («1С → наказ»).

### Входи

1. **Запит HR (PR 2).** Шлях той самий, що в передачі навчання (`HandoverOn`):
   - `RequestWorkflow.HrEventOn(type, ct)` = тип `transfer` чи `salary_change` і ввімкнено `hr-events` та
     `hr-events.requests`. Усі три викликачі `Apply` (`DecideRequestHandler`, `ProcessCompletedHandler`,
     `RequestWorkflow.Reconcile`) обчислюють його заздалегідь і передають параметром `toHrEvent`; `Apply` лишається
     синхронним.
   - `HrRequest.ApplyOutcome(..., toHrEvent)` для погодженого запиту ставить `Handover = hr_event`, `HandoverAt`.
     Окремого `fulfilment` у типі запиту не вводимо: `transfer` і `salary_change` лишаються `manual`, а передачу видно
     з `Handover`, як для `development`.
   - Там само `Apply` викликає `HrEventOpener.FromRequest(r)` — додає `hr_event` і кроки в той самий
     `HrAdminDbContext`; викликач робить єдиний `SaveChanges`. Повтор рішення: `ApplyOutcome` повертає false, події не
     буде; унікальний `source_ref` — другий запобіжник.
   - `DoneRequestHandler` для `Handover = hr_event` повертає 409 `use_hr_event`, поки ввімкнено `hr-events.requests`.
     Вимкнули тогл — ручне «Виконано» знову працює (подія лишається й закриє запит лише якщо він ще `approved`).
   - Подія `done` → `HrRequest.CompleteByHrEvent(now)` у тій самій транзакції: лише для `approved` з
     `Handover = hr_event`, системний виконавець (`DoneBy = null`), `DoneNote` порожній, подія `hr-requests.done`;
     якщо запит уже `done` чи скасований — false без змін.
   - Скасування погодженого запиту скасовує подію, якщо крок `onec` ще не виконано, інакше 409
     `hr_event_registered`.
   - **Наздоганяння.** Фаза `requests` джоби `hr-events-sync` відкриває події для погоджених запитів без `Handover`
     (тогл увімкнули пізніше), ставить їм `Handover = hr_event` і `backfilled = true`, якщо запит погоджено понад 24
     години тому.
   - Карта запиту отримує поле `hrEvent { id, number, status, currentStep }`. Керівник бачить його в межах прав на запит.
2. **Стрічка Onboarding (PR 4).** Контракт у `HrAdmin.Contracts`:

   ```
   public interface IHrEventSourceFeed           // реалізує Onboarding
   {
       Task<HrEventSourcePage> ListActive(string kind, Guid? afterCaseId, int take, CancellationToken ct = default);
       Task<IReadOnlyList<HrEventSourceState>> Get(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default);
       Task<IReadOnlyDictionary<string, string>> GetDisplayNames(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default);
   }
   public static class HrEventSourceStatuses { Active = "active"; Finished = "finished"; Cancelled = "cancelled"; Missing = "missing"; }
   HrEventSourceState(string SourceRef, string Kind, string Status, Guid? PersonId, Guid? EmploymentId, Guid DepartmentId,
       Guid? StaffingUnitId, Guid? PositionId, DateOnly? EffectiveDate, Guid? RequestId, DateTimeOffset CreatedAt,
       DateTimeOffset? OrderAckAt, DateOnly? OrgEndDate)
   ```

   - **Статус джерела.**

     | `Status` | Справа адаптації | Справа звільнення |
     |---|---|---|
     | `active` | `preboarding`, `probation`, `extended` | `in_progress`, `separated` |
     | `finished` | `completed`, `terminated` | `closed` |
     | `cancelled` | `cancelled` | `cancelled` |
     | `missing` | `Get` не знайшов справу (видалено, знеособлено ретенцією) | те саме |

     Лише `cancelled` скасовує подію чи дає «скасуйте наказ у 1С». `finished` нічого не змінює в події: наказ
     лишається потрібним (справа адаптації `completed` чи `terminated` означає, що людину прийнято). `missing` не
     скасовує: подія отримує лог `source_missing`, позначку в картці й пункт у вхідних «джерело події не знайдено»;
     кадровик вирішує сам.
   - **`OrderAckAt`.** Справа звільнення — `exit_case.order_ack_at`; для джерела `probation` — час
     `AcknowledgeDecision` рішення «завершити достроково», бо справа з ВТ створюється лише після оформленого наказу.
     Справа адаптації — `done_at` найпізнішого закритого пункту кроку 4, якщо всі пункти кроку 4 закриті (`done` чи
     `not_needed`), інакше null.
   - **Що віддає `ListActive`.** Лише `active` з датою не раніше `today − hr-events.sync-lookback-days` (90). Без ПІБ,
     причин, оцінок; `GetDisplayNames` — лише для показу в списку.
   - **Обробка (фаза `feed` джоби `hr-events-sync`, тогл `hr-events.onboarding`).**
     1. Нова справа: якщо подія з цим `source_ref` є — оновлення (нижче). Інакше шукаємо відкриту ручну подію без
        `source_ref` з тими самими `person_id` і `kind` і датою в межах ±30 днів (найближча дата, далі найраніше
        створена). Знайшли — приєднуємо: `source_ref`, `request_id`, `source_attached_at`, лог `source_attached`,
        `origin` лишається `manual`, кроки не змінюються. Не знайшли — нова подія (`origin = onboarding` /
        `offboarding`, `backfilled = true`, якщо справу створено понад 24 години тому).
     2. Для відкритих подій оновлюються `person_id`, дата, підрозділ, посада, `source_status`, `source_synced_at`.
        Зміна дати після виконаного `onec` дає `mismatch_code = date_differs` і лог `source_changed`: наказ треба
        змінити, сама подія цього не робить.
     3. `cancelled`: до виконаного `onec` подія скасовується (`cancel_reason` = код `source_cancelled`); після —
        вхідна дія «скасуйте наказ у 1С».
     4. `OrderAckAt` не null і відрізняється від `source_order_ack_seen_at` → «закриття з джерела» (нижче), потім
        `source_order_ack_seen_at = OrderAckAt`.
     5. Подія `dismissal`: `OrgEndDate` зі стрічки — вхід звірки (див. «Звірка»).
   - **Якщо Onboarding вимкнено.** DI не знаходить реалізації або тогли Onboarding вимкнені: фаза нічого не робить, і
     це видно в `check_run` (`job = hr-events-sync`).
3. **Вручну (PR 1).** `createHrEvent`: вид, `personId` (обов'язково, особа з Org), `employmentId` (для переведення,
   зміни окладу, звільнення), дата, для переведення — цільові підрозділ і посада, примітка.
   - Якщо для тієї ж особи й виду є відкрита подія з датою ±30 днів — 409 `hr_event_duplicate`; з `force = true`
     подію можна створити.
   - Область — підрозділ трудових відносин (для прийому — цільовий).

### Закриття `onec` з джерела й відсутність петлі (PR 4)

Коли стрічка бачить новий `OrderAckAt` (п. 4 вище), в одній транзакції:

- `onec` уже `done` (будь-яким шляхом) — лише `source_order_ack_seen_at`, без логу й подій.
- `onec` ще не `done`: усі попередні кроки, що не `done`/`skipped` (на практиці `prepare`), стають `skipped` з
  `done_origin = source` і без причини; `onec` → `done`, `done_origin = source`, `reference = null`,
  `reference_date` = дата `OrderAckAt` за Києвом; якщо `onec` чекав адаптер (`waiting_adapter`/`failed`), подальший
  `Poll` не виконується. Далі активується наступний крок як зазвичай.
- `hr-events.order-registered` **не** публікується.
- `reopenHrEventStep` для `onec` з `done_origin = source` — 409 `step_closed_by_source`. Наказ оформлено в
  джерелі; виправлення — там.

Петлі немає, бо кожен напрям спрацьовує не більше разу:

1. Подія → джерело: `order-registered` публікується лише при `onec` → `done` з `done_origin` ∈ {`manual`, `adapter`}.
   Onboarding ставить `OrderAckAt` ідемпотентно (уже є — нічого).
2. Джерело → подія: стрічка бачить `OrderAckAt`, але `onec` уже `done` — записує лише `source_order_ack_seen_at`.
3. Закриття з джерела (`done_origin = source`) нічого не публікує назовні, а `source_order_ack_seen_at` не дає
   повторити перехід на наступних запусках.
4. `onec`, закритий з джерела, не відкривається; `onec`, закритий у події, відкривається лише поки джерело не
   поставило «наказ оформлено» з цієї події (`order_already_propagated`).

### Що бере на себе подія в Onboarding (PR 4)

Поки ввімкнено `hr-events` і `hr-events.onboarding`, власник наказу й дати з Org — подія. Onboarding дізнається про
це з подій HR Admin і тримає в справі `hr_event_id?` (міграція Onboarding `HrEventLink`):

| Що в Onboarding | Зараз | Коли справа має відкриту подію |
|---|---|---|
| Вхідна «Оформити наказ про звільнення» (`ExitHrAttention`) | за ≤ 3 дні без `OrderAckAt` | не показується: прострочений `onec` повідомляє подія |
| Вхідна «Дата звільнення в Org розходиться з останнім днем» | `offboarding.org-reconcile` і `OrgEndDate != LastDay` | не показується: звірка події дає `date_differs` і вхідну HR Admin. `OrgEndDate` Onboarding і далі знімає — це джерело для звірки |
| Пункти справи адаптації кроку 4 «Внесення в 1С» | ручні | `order-registered(kind = hire)` закриває відкриті пункти `process_step = 4` (`Complete`, системний виконавець, коментар `HE-…`) |
| Пункти кроку 5 «Підписання в DocNet» | ручні | `order-signed(kind = hire)` закриває пункти `process_step = 5`; пропуск `docnet` у події — `Skip` (`not_needed`) |
| «Наказ оформлено» у справі звільнення | ручне | `order-registered(kind = dismissal)` → `AckOrderFromHrEvent` |
| Задача «Оформити наказ» за рішенням по ВТ | ручна | без змін (не кадрова подія). Справа звільнення з ВТ дає подію з `onec`, закритим з джерела, — наказ не вимагається вдруге |

- `hr_event_id` ставить обробник `hr-events.opened` (для `source_ref` своєї справи), знімає — `hr-events.closed` зі
  статусом `cancelled`. Подія `done` посилання не знімає: наказ виконано, пункти не повертаються.
- Вимкнули `hr-events.onboarding` — вхідні Onboarding читають тогл і поводяться як до зрізу, незалежно від
  `hr_event_id`.
- **Закриті справи.** Усі обробники Onboarding перевіряють `IsActive`/статус справи до змін: для `closed`/`cancelled`
  справи звільнення й `completed`/`terminated`/`cancelled` справи адаптації — no-op з логом (не 409 і не повтор
  outbox). Пункти справи адаптації закриваються лише в статусах `open`/`pending_approval`.
- `ExitCase.AckOrderFromHrEvent(eventId, now)` ідемпотентний: якщо `OrderAckAt` уже є — нічого. Якщо немає категорії
  звільнення, позначку не ставить, пише в історію «наказ зареєстровано (HE-…), вкажіть категорію» і лишає вхідну
  `offboarding.hr-attention` з текстом «Вкажіть категорію звільнення» (це не дубль: подія категорії не веде).

### Перевірки (`checks`, попередження, PR 1)

Рахуються при відкритті й при кожному оновленні з джерела. Нічого не блокують і показуються в картці й списку.

- `staffing_unit_missing` — для прийому чи переведення немає штатної одиниці.
- `staffing_unit_occupied` — одиниця зайнята на дату (`IOrgOverview.GetStaffing`).
- `position_not_in_department` — цільова посада не має одиниць у цільовому підрозділі.
- `person_not_registered` — прийом без особи в Org.
- `employment_ended` — трудові відносини вже закінчилися.
- `effective_date_past` — дата раніше за сьогодні більш ніж на `hr-requests.backdate-days`.

### Кроки й обробка (PR 1 — вручну, PR 3 — адаптери й пакетні позначки)

- **Хто виконує.** `claimHrEvent` робить користувача виконавцем події. Без виконавця кроки видно всім з
  `hradmin.hr-event.handle` в області.
- **Ручне виконання.** `completeHrEventStep` закриває активний крок.
  - `onec` вимагає `reference` і `referenceDate` (номер і дата наказу), `docnet` — `reference`.
  - `confirm` вручну вимагає примітку, якщо звірка не знайшла зміну.
- **Пакетна позначка (PR 3).** `completeHrEventSteps` — «внесено в 1С» чи «підписано в DocNet» для до
  `hr-events.batch-max` подій одним запитом: `{ code, items: [{ id, version, reference, referenceDate? }] }`. Кожен
  елемент — окрема транзакція з тими самими правилами; відповідь — результат по кожному (`ok` чи код помилки). Один
  рядок `hr_event_exchange` (`operation = mark`, `event_ids` успішних). Типовий шлях: вивантажити пакет, внести в
  1С, вставити номери й позначити разом.
- **Пропуск і відкат.** `skipHrEventStep` пропускає `docnet` (лише його) з причиною. `reopenHrEventStep` повертає
  останній виконаний крок, поки подія не `done`. Обмеження для `onec`:
  - `done_origin = source` — 409 `step_closed_by_source`;
  - джерело вже має «наказ оформлено» з цієї події — 409 `order_already_propagated`.
- **Статуси.** Після `onec` — `in_progress` → … → `awaiting_confirmation` (активний `confirm`) → `done`. Без
  `confirm` (зміна окладу) — `done` після `docnet`. `cancelHrEvent` (лише `origin = manual` без `source_ref`, з
  причиною) → `cancelled`.
- **Терміни кроків.** Крок, що став активним у день `A`:

  `due_on = max(A, min(A + N(code) робочих днів, effective_date − M(code) робочих днів))`

  - `N` — Settings `hr-events.sla-days`, у коді за замовчуванням `{"prepare":2,"onec":3,"docnet":3,"confirm":14}`.
  - `M` — Settings `hr-events.lead-days`, у коді за замовчуванням `{"prepare":5,"onec":3,"docnet":1}`: наказ має
    бути до дати події. Для `confirm` `M` немає, а `A` — `max(активація, дата події)`.
  - `max(A, …)` — щоб подія з датою в минулому не народжувалася простроченою «вчора»; вона прострочиться наступного
    робочого дня.
  - Прострочений `confirm` дає `mismatch_code = not_found_after_days`.
  - Обидва ключі «припущення — підтвердити» (Q-205). Відсутній чи зіпсований ключ Settings — значення з коду.
- **Наздоганяння (`backfilled = true`).** Подія, відкрита джобою для джерела, старшого за 24 години:
  - якщо джерело вже має наказ (запит — ні; справа звільнення — `OrderAckAt`; справа адаптації — закритий крок 4),
    відкривається одразу з `prepare` `skipped(source)` і `onec` `done(source)` за правилами закриття з джерела;
  - прострочені кроки видно в списку й плитках, але подія `hr-events.step-overdue` не публікується.
- **Оптимістична конкуренція.** Тіла дій мають `version` (`xmin`): 409 `version_conflict`.

### Порти 1С і DocNet (PR 3, ADR-0025)

Внутрішні інтерфейси `HrAdmin/Application/HrEvents/Exchange.cs`:

```
internal interface IOneCWriter
{
    string Name { get; }                                   // manual, stub, onec
    Task<ExchangeResult> Submit(HrOrderPackage package, string idempotencyKey, CancellationToken ct);
    Task<ExchangeResult> Poll(string externalRef, CancellationToken ct);
}
internal interface IDocNetGateway { /* те саме: manual, stub, docnet */ }
ExchangeResult(string Status /* manual_required, accepted, registered, rejected, failed */, string? ExternalRef,
               string? Reference, DateOnly? ReferenceDate, string? ErrorCode)
```

- **Як вибирається адаптер.** Лише конфігурацією: `HrAdmin:HrEvents:OneCAdapter` і `DocNetAdapter`, `manual` за
  замовчуванням. Окремих тоглів напрямів немає.
- **Замки.** `HrEventAdapterStartupCheck` (логіка `MilitaryAdapterStartupCheck`) не дає хосту стартувати з `stub` поза
  Local, CI, Testing і з `onec`/`docnet`, доки їх не реалізовано («адаптер ще не реалізовано»). `HrEventFeatureGuard`
  (`IFeatureGuard`, як `MilitaryFeatureGuard`) не дає ввімкнути `hr-events` (409 `hr_event_adapter_unavailable`), якщо
  налаштований адаптер не зареєстрований у процесі Web.
- **`manual`.** `Submit` повертає `manual_required`. Крок чекає ручної позначки, пакет вивантажує кадровик.
- **`stub`.** `Submit` → `accepted` з `STUB-{number}`, перший `Poll` → `registered` з номером `{number}-к` і датою
  сьогодні. Реєструється лише з `HrAdmin:HrEvents:AllowStub=true` (є в `appsettings.Local.json` і тестовому хості).
  Передачі дедуплікує за ключем (`HrEventStubLedger`, singleton процесу).
- **Ідемпотентність `Submit` (рев'ю PR 3).** Ключ — `{eventId}:{step}:{activated_at, тіки UTC}:{повернень кроку з цієї
  активації}`. Збій збереження після успішної передачі (конфлікт версії, збій БД) дає наступній спробі той самий ключ.
  **Кожен адаптер зобов'язаний дедуплікувати за ключем**: повернути результат першої передачі, а не створити другий
  наказ чи картку. `retry` і `reopen` дають новий ключ. Це уточнення контракту порту ADR-0025 (сам ADR не
  переписуємо): справжні `onec` / `docnet` без дедуплікації не реалізуються.
- **Цикл.** Коли крок `onec`/`docnet` стає активним і адаптер не `manual`, фаза `adapters` джоби `hr-events-sync`
  викликає `Submit` (крок → `waiting_adapter`), далі `Poll` до `registered` (крок `done`, `done_origin = adapter`) або
  `rejected` / `failed`. Після `hr-events.adapter-max-attempts` (5) крок стає `failed` з вхідною дією кадровику.
  `accepted` без `ExternalRef` — одразу `failed` (`adapter_no_ref`); `accepted` на опитування («ще обробляється») довше за
  `hr-events.adapter-wait-days` (5 календарних днів від останньої передачі) — `failed` (`adapter_wait_timeout`).
  Кадровик завжди може закрити крок вручну (запасний шлях ADR-0011); крок `waiting_adapter` — лише з приміткою.
- **Журнал.** Кожен `Submit`/`Poll`/експорт/позначка — рядок `hr_event_exchange`. Рядок виклику адаптера пишеться
  окремим збереженням до змін події: виклик відбувся, навіть якщо подію зберегти не вдалося.

**Пакет наказу** (`HrOrderPackage`, той самий DTO для файлу й адаптерів). Поля:

- `number`, `kind`, дата;
- особа: `ext_ref`, `source` і ПІБ з Org (для прийому без особи — ПІБ зі стрічки й `person_registered = false`);
- поточні й цільові підрозділ, посада, штатна одиниця (`ext_ref`), `temporary_until`;
- для звільнення — останній день (причини й підстави немає: вони лише в Onboarding, Q-206);
- `new_salary` — лише для `transfer` / `salary_change` і лише з `hradmin.hr-event.pay`. Інакше колонки немає й
  `salary_hidden = true`. Сума розшифровується з форми запиту в момент експорту.

Формат колонок — наш, з назвами, близькими до реквізитів наказів ЗУП («припущення — підтвердити», Q-206). Пакетний
експорт — до 200 подій з активним кроком, один `.xlsx` (ClosedXML) або `.json`.

### Звірка з копією 1С (PR 3)

Обробник `OrgImported` і нічна джоба `hr-events-nightly` (тогл `hr-events.reconcile`) проходять події з активним
`confirm` (keyset, сторінки по 200) по черзі — під session-level advisory lock `hradmin.hr-events-reconcile` (запуск,
що прийшов під час іншого, чекає, а не пропускає: після імпорту має бути звірка зі свіжою копією):

- `hire` — `IEmployeeDirectory.GetEmployments(person_id)`: є відносини з `StartDate == effective_date` (і в підрозділі
  події, якщо він відомий). Інша дата в межах 60 днів — `date_differs`.
- `transfer` — `IEmploymentFacts.GetHeldPositions([person_id])`: місце з `DepartmentId == target_department_id` (і
  `PositionId == target_position_id`, якщо вказано) і `StartDate == effective_date`. Місце, що було до події
  (трудові відносини-джерело події, початі раніше за дату, чи місце, що закінчилось до дати), не рахується: переведення
  в межах свого підрозділу не дає хибних розбіжностей. Місце з датою події на іншій посаді — `position_differs`; на
  цільовій посаді з іншою датою в межах 60 днів — `date_differs`; інші і посада, і дата — не результат події (чекаємо).
- `dismissal` — `GetEmployment(employment_id).EndDate == effective_date`. З PR 4 для подій зі справою звільнення
  джерело дати — `OrgEndDate` зі стрічки (Onboarding уже знімає його щодня), прямий виклик — лише для ручних подій
  без джерела. Інша дата — `date_differs`.

Збіг — крок `done` з `done_origin = reconcile`, подія `done`. Розбіжність — `mismatch_code` і подія
`hr-events.mismatch` (раз на код). Розбіжність знімається наступною звіркою або ручним `confirm` з приміткою.

### Плитки БВ-6

- `GET /hr-events/summary` — плитки журналу (незавершені, прострочені кроки, бракує документів, чекає передачі в 1С,
  розбіжності) в області `hradmin.hr-event.read`.
- `/hr-control/summary` (зріз 1) — єдиний власник загальної плитки «незавершені процеси». Рахує кожен процес один
  раз: відкриті кадрові події + відкриті задачі контролю + погоджені й не виконані запити HR **без**
  `Handover = hr_event` (їх уже пораховано як події). Те саме для «прострочені»: прострочений запит з
  `Handover = hr_event` не рахується, рахується прострочений крок його події. Лічильник подій — той самий запит, що в
  `getHrEventsSummary`, викликаний усередині HR Admin.

### Події, вхідні й повідомлення

Події (`HrAdmin.Contracts`, лише id, коди й дати):

| Подія | Коли | Хто слухає | PR |
|---|---|---|---|
| `hr-events.opened(EventId, Kind, DepartmentId, SourceRef?)` | подію відкрито чи стрічка приєднала джерело | Notifications: кадровикам області (`hradmin.hr-event.handle`), in-app (крім `backfilled`); Onboarding: `hr_event_id` у справі | 1 (Onboarding — 4) |
| `hr-events.step-overdue(EventId, Step, DepartmentId, HandlerUserId?)` | крок прострочено (раз на крок і день активації; не для `backfilled`) | Notifications: виконавцю або кадровикам області, email + in-app | 1 |
| `hr-events.closed(EventId, SourceRef?, Status)` | подія `done` чи `cancelled` | Onboarding: зняти `hr_event_id` для `cancelled` | 4 |
| `hr-events.mismatch(EventId, Code, DepartmentId, HandlerUserId?)` | розбіжність з копією | Notifications: як вище | 3 |
| `hr-events.order-registered(EventId, Kind, SourceRef?, ReferenceDate)` | `onec` → `done` з `done_origin` ∈ {`manual`, `adapter`} | Onboarding: `AckOrderFromHrEvent` (звільнення), пункти кроку 4 (прийом) | 4 |
| `hr-events.order-signed(EventId, Kind, SourceRef?, Skipped)` | `docnet` → `done` чи `skipped` | Onboarding: пункти кроку 5 (прийом) | 4 |
| `hr-events.purged(EventId)` | ретенція | Notifications: видалити inbox події | 4 |

- **Тексти повідомлень.** Беруться через `IHrEventNoticeDirectory.Get(eventId)`: номер, назва виду, назва кроку,
  підрозділ, термін. Без ПІБ працівника, сум і приміток, як у запитах HR. Шаблони `hr-events.*` (email, in-app)
  сідить міграція Notifications у PR, що вводить подію.
- **Вхідні** (`HrAdminActionSource`, вид `hradmin.hr-event`):
  - активні кроки, де я виконавець;
  - активні кроки подій без виконавця в моїй області з `handle`;
  - `failed`-кроки адаптера (PR 3), розбіжності (PR 3), «скасуйте наказ у 1С» і «джерело події не знайдено» (PR 4).

### Права й ролі (міграція Access `HrEventGrants`, «припущення — підтвердити», Q-204)

| Дозвіл | Ролі | Що дає |
|---|---|---|
| `hradmin.hr-event.read` | `hr_admin`, `hrbp`, `cnb` | Журнал, картка, історія, плитки в області |
| `hradmin.hr-event.handle` | `hr_admin` | Створення вручну, взяти, кроки, пакетні позначки, пропуск, відкат, скасування, пакети, «Оновити зараз», журнал обмінів |
| `hradmin.hr-event.pay` | `hr_admin`, `cnb` | Колонка `new_salary` у пакеті для 1С (одиночному й пакетному); кожен експорт з окладом — `audit.access_log` |

- **Що `pay` закриває, а що ні.** Дозвіл керує лише пакетом експорту (і записом у журнал доступу). Картка події суми
  не показує взагалі. Картка запиту HR (`getHrRequest`) показує форму з `NewSalary` кожному, хто бачить запит
  (ініціатор, кадровики й погоджувачі області), — це поведінка зрізу запитів, і цей зріз її не змінює. Чи закривати
  суму в `getHrRequest` дозволом `pay` (чи наявним тоглом `hr-requests.pay`) — Q-210. ADR-0021 не змінюється: оклад
  читається з форми запиту HR Admin, не з Org.
- **Області.** Усі дозволи — з областю (`IDataScope`): чужа подія — 404.
- **Переведення.** Подія видна в областях і поточного, і цільового підрозділу.
- **Керівник.** Не отримує доступу до журналу. Стан події бачить у своєму запиті (поле `hrEvent`).

### Тогли й налаштування (ADR-0006)

| Тогл | Що вмикає | PR |
|---|---|---|
| `hr-events` | Журнал, ендпоінти `/hr-events`, ручні події, кроки, пакети, джоби. Вимкнено — 404, джоби порожні, запити й справи працюють як раніше | 1 |
| `hr-events.requests` | Подію з погодженого запиту `transfer` / `salary_change`, `Handover = hr_event`, 409 `use_hr_event`, фазу `requests` | 2 |
| `hr-events.reconcile` | Автоматичне закриття `confirm` звіркою з Org і розбіжності | 3 |
| `hr-events.onboarding` | Фазу стрічки Onboarding, реакції Onboarding на `hr-events.*`, приглушення дублів у вхідних Onboarding | 4 |

Кожен `FeatureDefinition` має ticket «—», назву й призначення. Адаптери 1С і DocNet вибирає конфігурація (див.
«Порти»), не тогл.

Settings (код містить ті самі значення як запасні):

| Ключ | За замовчуванням | PR |
|---|---|---|
| `hr-events.sla-days` (`N`) | `{"prepare":2,"onec":3,"docnet":3,"confirm":14}` | 1 |
| `hr-events.lead-days` (`M`) | `{"prepare":5,"onec":3,"docnet":1}` | 1 |
| `hr-events.docnet-kinds` | `["hire","transfer","salary_change","dismissal"]` | 1 |
| `hr-events.confirm-kinds` | `["hire","transfer","dismissal"]` | 1 |
| `hr-events.batch-max` | `200` | 1 |
| `hr-events.adapter-max-attempts` | `5` | 3 |
| `hr-events.adapter-wait-days` | `5` (межі 1–60) | 3 |
| `hr-events.sync-lookback-days` | `90` | 4 |
| `hr-events.retention-days` | `1095` (Q-208) | 4 |

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Розклад | PR | Що робить |
|---|---|---|---|
| `hr-events-daily` | `20 7 * * *` | 1 | Прострочені кроки (подія раз на крок, крім `backfilled`), прострочені `confirm` → `not_found_after_days`. Не о 07:00, де вже `hr-requests-daily`, `onboarding-daily`, `development-triggers` |
| `hr-events-sync` | `*/15 * * * *` | 2 | Фази: `requests` (PR 2) → `adapters` (PR 3) → `feed` (PR 4). Кожна фаза під своїм тоглом, кожна подія у власному DI-scope (як `HrRequestJobs`), keyset-сторінки, `check_run` |
| `hr-events-nightly` | `25 3 * * *` | 3 | Фази: `reconcile` (PR 3, тогл `hr-events.reconcile`) → `retention` (PR 4). 03:25 — вільне вікно між `hr-data-check-nightly` (03:15) і `ai-retention` (03:30) |
| обробник `OrgImported` | подія | 3 | Звірка одразу після імпорту |

Усі фази ідемпотентні: upsert за `source_ref`, `(event_id, code)`, позначки `overdue_notified_on`,
`source_order_ack_seen_at`.

### Ретенція (припущення — підтвердити, Q-208)

Події `done` чи `cancelled`, старші за `hr-events.retention-days` (3 роки), знеособлюються фазою `retention`:

- примітки, причини скасування й пропуску стираються, `person_id`/`employment_id` лишаються;
- журнал обмінів і лог лишаються без змін (у них немає ПД);
- `hr_event_exchange` росте без межі: рядок на кожен експорт, позначку й **кожне опитування** адаптера (раз на 15 хв на
  крок, що чекає, — до ~480 рядків за 5 днів очікування). PR 4 додає до фази `retention` видалення рядків журналу
  обмінів старших за `hr-events.retention-days` (і рядків `poll` зі статусом `ok` — раніше, напр. через 90 днів), щоб
  таблиця й GIN-індекс `event_ids` не росли безмежно;
- подія `hr-events.purged`.

Номер і дати наказу лишаються: це не ПД.

### Ендпоінти й назви OpenAPI (`/api/v1/hr-events`, тег `HrEvents`)

Група має `.RequireFeature("hr-events")`. Кожен ендпоінт — `.RequirePermission(...)`.

| Метод і шлях | `operationId` | Дозвіл | PR |
|---|---|---|---|
| `GET /hr-events/summary` | `getHrEventsSummary` | `read` | 1 |
| `GET /hr-events?kind&status&step&departmentId&overdue&mismatch&missingDocuments&mine&cursor&limit` | `listHrEvents` | `read` | 1 |
| `GET /hr-events/{id}` (кроки, перевірки, історія; без сум) | `getHrEvent` | `read` | 1 |
| `POST /hr-events` (`Idempotency-Key` обов'язковий, ADR-0019) | `createHrEvent` | `handle` | 1 |
| `POST /hr-events/{id}/claim` `{version}` | `claimHrEvent` | `handle` | 1 |
| `POST /hr-events/{id}/steps/{code}/complete` `{version, reference?, referenceDate?, note?}` | `completeHrEventStep` | `handle` | 1 |
| `POST /hr-events/{id}/steps/{code}/skip` `{version, reason}` | `skipHrEventStep` | `handle` | 1 |
| `POST /hr-events/{id}/steps/{code}/reopen` `{version}` | `reopenHrEventStep` | `handle` | 1 |
| `POST /hr-events/{id}/cancel` `{version, reason}` | `cancelHrEvent` | `handle` | 1 |
| `POST /hr-events/sync` («Оновити зараз», раз на 60 с) | `runHrEventsSync` | `handle` | 2 |
| `POST /hr-events/steps/complete-batch` `{code, items[]}` | `completeHrEventSteps` | `handle` | 3 |
| `GET /hr-events/{id}/package?system=onec\|docnet&format=xlsx\|json` | `exportHrEventPackage` | `handle` (+ `pay` для окладу) | 3 |
| `GET /hr-events/packages?system&format&kind&departmentId` | `exportHrEventPackages` | `handle` (+ `pay`) | 3 |
| `GET /hr-events/{id}/exchanges` | `listHrEventExchanges` | `handle` | 3 |
| `POST /hr-events/{id}/steps/{code}/retry` `{version}` | `retryHrEventStep` | `handle` | 3 |

Коди помилок:

- 422 — `validation`, `reference_required`, `reason_required`, `note_required`.
- 409 — `version_conflict`, `invalid_step`, `hr_event_duplicate`, `hr_event_closed`, `order_already_propagated`,
  `step_closed_by_source`, `not_manual_origin`, `hr_event_adapter_unavailable` (увімкнення тоглу).
- 404 — поза областю й при вимкненому тоглі.

У запитах HR (PR 2):

- `getHrRequest` отримує `hrEvent`;
- `completeHrRequest` повертає 409 `use_hr_event` для `Handover = hr_event` з увімкненим `hr-events.requests`;
- `cancelHrRequest` повертає 409 `hr_event_registered`, якщо `onec` події виконано.

Onboarding (PR 4): `ExitCaseDto.orderAck` отримує `fromHrEventNumber?`; `ExitCaseDto` і `CaseCardDto` — `hrEvent
{ id, number, status }`, якщо подія є.

### Безпека й персональні дані (SDR-0001)

- **Що не зберігаємо в журналі.** ПІБ, сум, причин звільнення й коментарів запиту. `[Sensitive]` + `IFieldProtector` з
  контекстом запису — на примітках і причинах. `reference` проходить валідатор (див. «Дані»).
- **Журнал доступу.** До видачі даних, при кожному експорті пакета: одиночний — `IAccessLog.Record("hr_event", id,
  "hr_event_package_export")`; пакетний — `IAccessLog.RecordMany("hr_event", ids, "hr_event_package_export",
  details)`, де `details` — лише коди (`system=onec;format=xlsx;salary=1;count=37`). Без запису в журнал дані не
  віддаються (збій журналу → 503).
- **Події й процеси.** Події outbox і `check_run` — лише id і коди. `ProcessStart` у зрізі не використовується.
- **Пакети.** Файли пакетів не зберігаються: генеруються в пам'яті, `Content-Disposition: attachment`,
  `Cache-Control: no-store`.
- **AI і військові дані.** AI-задач немає. Військових даних подія не читає й не показує.
- **Логи.** Лише id подій і коди помилок адаптерів.

## Розглянуті підходи

- **Подія як процес `IProcessEngine` з кроками.** Відхилено: ручний рушій однокроковий, а «внесено в 1С» — виконання,
  не погодження (ADR-0016).
- **Пуш з Onboarding (`IHrEventIntake`) замість стрічки.** Відхилено: однаково потрібна звірка для пропущених і змінених
  справ, тобто два механізми. Ціна pull — до 15 хвилин затримки.
- **Окрема таблиця погоджень події (C&B, фін. директор).** Відхилено: дубль запитів HR і BPMS (ADR-0001).
- **Зберігати пакети як файли в `files`.** Відхилено: копія ПД і сум без потреби. Пакет детерміновано відтворюється з
  даних.
- **Перевірку вакансії/ШР робити блоком.** Відхилено: копія ШР з 1С неточна до реального обміну (Q-11). Попередження
  достатньо.
- **Події зі звільнення лише за запитом HR.** Відхилено: більшість справ звільнення створює кадровик вручну або ВТ.
  Журнал мусить бачити всі.
- **Окремий `fulfilment = hr_event` у типі запиту.** Відхилено: передача залежить від тоглу в момент рішення, а не
  від типу. `Handover` уже моделює саме це для навчання.
- **Вхідні «Оформити наказ» і «Дата в Org розходиться» лишити в Onboarding, а подію не повідомляти.** Відхилено: тоді
  журнал і плитки БВ-6 не знають про прострочення. Власник один — подія, поки тогли ввімкнено.
- **Тогли напрямів `hr-events.onec`, `hr-events.docnet`.** Відхилено: адаптер і так вибирає конфігурація, а замки
  старту й `IFeatureGuard` не дають увімкнути незареєстрований. Другий перемикач нічого не додає.

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **БВ-1–4 «погоджується один раз».** Погодження лишаються там, де вже є. Подія лише обробляє наказ.
- **БВ-2 «перевірка вакансії/ШР».** Лише попередження. **БВ-2 «зміна доступів»** — поза зрізом.
- **БВ-3.** Без контролю бюджету й діапазону (Q-207) і без підтвердження з копії.
- **RFC, розділ 2 («анкету перевірено → кадрова подія "прийом"»).** Подію прийому відкриває справа адаптації з датою
  виходу, бо дата й штатна одиниця живуть там. Анкета лишається своїм пакетом особового листка в Candidate Portal.
- **RFC, розділ 6.** `IOneCWriter` і `IDocNetGateway` — у HR Admin, не в `integ` (ADR-0025).
- **Запити HR.** «Виконано» для `transfer` / `salary_change` з увімкненими тоглами ставить подія, не кадровик.
- **Onboarding.** «Наказ оформлено» і пункти кроків 4/5 справи адаптації може закрити подія; вхідні про наказ і дату
  з Org для справ з подією веде HR Admin.

## Розподіл на PR

Кожен PR реєструє свої тогли, Settings, шаблони Notifications і джоби; тести PR спираються лише на те, що зареєстровано
в ньому чи раніше.

1. **PR 1 — журнал і ручна обробка (≈1 день).**
   - Міграція `HrEvents` (`hr_event`, `hr_event_step`, `hr_event_log`, послідовність).
   - Домен, каталог, кроки й терміни (`N`, `M`), перевірки, валідатор `reference`, ендпоінти PR 1, ручні події.
   - Тогл `hr-events`, Settings PR 1, Access `HrEventGrants` (усі три дозволи; `pay` поки нічого не відкриває),
     події `opened`, `step-overdue`, шаблони Notifications, вхідні, `hr-events-daily`, LocalSeeder.
   - Тести 1–9 з переліку «Перевірка».
2. **PR 2 — події з запитів HR (≈1 день).**
   - Міграція `HrEventRequests` (значення `hr_event` у `Handover`, нічого більше в схемі HR Admin).
   - `HrEventOn`, параметр `toHrEvent` у `Apply` для трьох шляхів, `HrEventOpener.FromRequest`,
     `CompleteByHrEvent`, 409 `use_hr_event`, `hr_event_registered`, поле `hrEvent` у картці запиту.
   - Тогл `hr-events.requests`, джоба `hr-events-sync` з фазою `requests` (наздоганяння), `runHrEventsSync`.
   - Плитки `/hr-control/summary` без подвійного рахунку.
   - Тести 10–16.
3. **PR 3 — 1С, DocNet, пакети й звірка (≈1 день).**
   - Міграція `HrEventExchange`.
   - Порти, адаптери `manual` і `stub`, `HrEventAdapterStartupCheck`, `HrEventFeatureGuard`.
   - Пакети `.xlsx`/`.json` з журналом доступу, пакетна позначка, `retry`, журнал обмінів, фаза `adapters`.
   - Звірка (`OrgImported` + `hr-events-nightly` фаза `reconcile`), `mismatch`, тогл `hr-events.reconcile`, Settings
     `adapter-max-attempts`.
   - Тести 17–25.
4. **PR 4 — Onboarding (≈1 день).**
   - Міграції `HrEventFeed` (поля джерела в `hr_event`) і Onboarding `HrEventLink` (`hr_event_id`).
   - `IHrEventSourceFeed` у Contracts і реалізація в Onboarding, фаза `feed`, приєднання до ручної події, закриття
     `onec` з джерела, `GetDisplayNames`.
   - Події `closed`, `order-registered`, `order-signed`, `purged`; обробники Onboarding (`AckOrderFromHrEvent`,
     пункти кроків 4/5, `hr_event_id`), толерантні до закритих справ; приглушення дублів у `ExitHrAttention`.
   - Тогл `hr-events.onboarding`, Settings PR 4, фаза `retention` у `hr-events-nightly`.
   - Тести 26–38.

Кожен PR оновлює `openapi/hrm.json` і розділ «Зміни API для фронтенду» цього TDD.

## Розгортання і відкат

- **Міграції лише додають.** Нові таблиці, колонки, послідовність, тогли й Settings (`on conflict do nothing`), гранти
  Access, шаблони Notifications. Нових схем і ролей БД немає.
- **Порядок увімкнення в середовищі.**
  1. `hr-events`, потім `hr-events.requests` → перевірити на одному погодженому запиті.
  2. `hr-events.reconcile` — після першого імпорту Org.
  3. `hr-events.onboarding` — стрічка підтягне справи за 90 днів. Події зі справ, де наказ уже оформлено, відкриються
     з `onec`, закритим з джерела, і без повідомлень про прострочення.
  4. Адаптери `onec`/`docnet` у конфігурації поза Local не з'являються, доки немає реалізації (замок старту).
- **Відкат тоглом.**
  - Вимкнути `hr-events` → API 404, джоби порожні.
  - Запити з `Handover = hr_event` знову закриваються вручну: перевірка `use_hr_event` діє лише з увімкненим
    `hr-events.requests`.
  - Вимкнути `hr-events.onboarding` → вхідні Onboarding як до зрізу, «наказ оформлено» й пункти — вручну.
  - Дані подій лишаються.
- **Відкат коду.** `Down` міграцій видаляє таблиці й колонки (лише Local/CI). На predprod — лише тоглом.

## Перевірка

Модульні (`Hrm.UnitTests`):

- Каталог кроків за видом, `docnet-kinds`, `confirm-kinds`.
- Переходи статусів і заборонені переходи; інваріанти кроку `onec` (`reference` null лише з `done_origin = source`).
- `due_on`: `min(A + N, дата − M)`, нижня межа `A`, робочі дні, запасні значення з коду.
- Правила перевірок (`checks`).
- Правила звірки для трьох видів (збіг, `date_differs`, `position_differs`).
- Валідатор `reference`: «15-ос», «№ 12/в», «К-0042.1» проходять; «Іваненко Петро», «12<script>», 65 символів — ні.
- Мапінг пакета з окладом і без (`salary_hidden`).
- Мапінг статусів справ у `SourceStatus` (зокрема `extended` → `active`, `completed`/`terminated` → `finished`).

Архітектурні:

- граф без нових ребер;
- `Hr_event_ports_are_internal_to_hr_admin`;
- кожен ендпоінт `/hr-events` має `RequirePermission` і `RequireFeature`;
- події `hr-events.*` без полів типу string, крім кодів (наявний тест подій без ПД).

Інтеграційні (`Hrm.IntegrationTests`, Testcontainers PostgreSQL), за PR:

PR 1:

1. `Manual_hr_event_requires_idempotency_key_and_replays_same_response` (ADR-0019) і `Duplicate_open_event_returns_409_unless_force`.
2. `Steps_run_in_order_onec_requires_reference_docnet_can_be_skipped_with_reason`.
3. `Salary_change_event_is_done_after_docnet_without_confirm`.
4. `Due_date_is_capped_by_effective_date_minus_lead_days`.
5. `Foreign_department_event_is_404_and_transfer_is_visible_in_target_scope`.
6. `Checks_flag_occupied_staffing_unit_and_missing_person`.
7. `Overdue_step_raises_event_once_and_appears_in_inbox`.
8. `Feature_off_returns_404_and_jobs_do_nothing`.
9. `Notification_texts_for_hr_events_contain_no_person_name_or_salary`.

PR 2:

10. `Manually_approved_transfer_opens_one_hr_event_in_same_transaction` (повтор рішення — одна подія).
11. `Bpms_approval_event_opens_hr_event` (`processes.completed`).
12. `Reconcile_job_approval_opens_hr_event` (результат запуску, що не дійшов подією).
13. `Hr_event_done_completes_request_by_hr_event_and_raises_request_done`; `Complete_by_hr_event_is_noop_for_done_request`.
14. `Request_with_hr_event_cannot_be_completed_manually` (409 `use_hr_event`; вимкнений `hr-events.requests` — ручне «Виконано» працює).
15. `Sync_backfills_approved_requests_when_toggle_enabled_later_without_overdue_notifications`.
16. `Hr_control_summary_counts_request_with_hr_event_once`.

PR 3:

17. `Package_export_writes_access_log_before_data_and_hides_salary_without_pay_permission`.
18. `Package_export_fails_with_503_when_access_log_unavailable`.
19. `Batch_package_exports_only_events_with_active_step_in_scope_and_respects_batch_max`.
20. `Batch_onec_marking_completes_valid_items_and_reports_errors_per_item`.
21. `Stub_adapter_registers_order_and_logs_exchange`; `Stub_adapter_is_rejected_outside_local_ci_testing` (старт хоста).
22. `Feature_guard_refuses_hr_events_when_configured_adapter_is_unavailable`.
23. `Adapter_failures_after_max_attempts_mark_step_failed_and_manual_completion_still_works`.
24. `Reconcile_closes_confirm_for_hire_transfer_dismissal_after_org_import_and_nightly`.
25. `Reconcile_flags_date_mismatch_and_does_not_close`.

PR 4:

26. `Onboarding_feed_opens_hire_and_dismissal_events_idempotently` (дві джоби поспіль — одна подія; `extended` — активна).
27. `Completed_hire_case_does_not_cancel_event`.
28. `Cancelled_exit_case_cancels_event_before_onec_and_flags_after`; `Missing_source_flags_event_without_cancel`.
29. `Manual_event_and_feed_for_same_person_attach_instead_of_duplicate`.
30. `Order_registered_sets_exit_case_order_ack_once`; `Order_registered_for_closed_exit_case_is_noop`.
31. `Exit_case_order_ack_closes_onec_from_source_once_and_skips_prepare` (без `order-registered`, повтор джоби — без змін).
32. `Source_closed_onec_reopen_returns_409`.
33. `Order_ack_not_set_without_reason_category_and_hr_attention_raised`.
34. `Hire_order_registered_closes_process_step_4_tasks_and_signed_closes_step_5`.
35. `Exit_inbox_hides_order_and_org_date_items_while_hr_event_open` (вимкнений `hr-events.onboarding` — пункти повертаються).
36. `Backfilled_exit_case_with_order_ack_opens_with_onec_closed_and_no_overdue`.
37. `Feed_disabled_when_onboarding_toggles_off_records_check_run`.
38. `Retention_wipes_notes_and_raises_purged`.

Наскрізний сценарій у Local (браузер чи HTTP-файл):

1. Керівник подає переведення, C&B погоджує → подія `HE-…` у кадровика.
2. Кадровик вивантажує пакет, позначає «внесено в 1С» і «підписано в DocNet».
3. Імпорт Org з новим місцем → подія `done`, запит `done`, керівник отримує лист.

Другий сценарій: справа звільнення → подія через ≤15 хв → `stub` проводить 1С і DocNet → у справі «наказ оформлено»,
вхідної «Оформити наказ про звільнення» немає.

## Критерії приймання

1. Погоджений запит переведення чи зміни окладу з увімкненими тоглами має рівно одну подію незалежно від шляху
   погодження (ручний рушій, BPMS, звірка джобою). Подія `done` закриває запит. Ручне «Виконано» на ньому — 409.
2. Кожна активна справа адаптації з датою виходу й кожна справа звільнення за останні 90 днів має рівно одну подію
   не пізніше ніж за 15 хвилин; ручна подія на ту саму особу й вид приєднується, а не дублюється. Скасування справи
   скасовує подію до наказу й позначає після; завершення справи адаптації подію не скасовує.
3. Крок `onec` не закривається вручну без номера й дати наказу. `docnet` пропускається лише з причиною. Порядок кроків
   не порушується; `onec`, закритий з джерела, не відкривається.
4. Пакет для 1С вивантажується одиночно й до 200 подій; «внесено в 1С» ставиться одиночно й пакетом. Кожен експорт —
   рядок у журналі обмінів і в `audit.access_log`. Оклад у пакеті є лише з `hradmin.hr-event.pay`.
5. Після імпорту Org з відповідною зміною (або вночі) крок `confirm` прийому, переведення й звільнення закривається
   сам. Розбіжність дат дає `mismatch` і повідомлення, а не закриття.
6. Наказ про звільнення, внесений через подію, ставить «наказ оформлено» в справі; наказ про прийом закриває пункти
   кроку 4 справи адаптації. Позначка в справі закриває `onec` події без зворотного сигналу. Подвійної позначки й
   подвійних вхідних про наказ немає.
7. Плитки `summary` збігаються з даними списку в тій самій області; `/hr-control/summary` рахує кожен процес один раз.
8. Прострочений крок дає одне повідомлення й вхідну дію; події наздоганяння не повідомляють. Тексти без ПІБ і сум.
9. Адаптер `stub` поза Local, CI, Testing не дає хосту стартувати. `onec`/`docnet` — теж, доки не реалізовані.
10. Вимкнений `hr-events` — 404 і поведінка запитів і справ як до зрізу. Граф модулів незмінний. `./build.sh verify`
    зелений.

## Ризики й відкриті питання

Технічні ризики:

- **Розбіжні позначки «наказ».** Подія й справа звільнення можуть розійтися на час до 15 хвилин. Закривають стрічка,
  `source_order_ack_seen_at` і ідемпотентний обробник; тести 30–31.
- **Неточна звірка.** Звірка спирається на дати з імпорту Org. Якщо 1С датує наказ інакше (дата підписання проти
  дати набрання чинності), буде багато `date_differs` (Q-205). Тому розбіжність не блокує, а ручний `confirm` можливий.
- **Прийом без особи.** Подія прийому без `person_id` не звіряється й не приєднується до ручної, доки синхронізація не
  зв'яже майбутнього працівника з 1С (blind index). Лишається ручний `confirm`.
- **Оклад у картці запиту.** `pay` не закриває суму в `getHrRequest` (Q-210).

Відкриті питання (додано в [open-questions.md](../../../open-questions.md#кадрові-події)):

- **Q-204** — ролі й права: хто веде події, хто бачить журнал, хто бачить оклад у пакеті.
- **Q-205** — кроки й порядок за видами: чи всі накази йдуть через DocNet, 1С до чи після DocNet, SLA й випередження
  до дати, чи потрібне підтвердження зміни окладу, яка дата звіряється.
- **Q-206** — формат пакета наказу для 1С і картки DocNet, реквізити, причина звільнення в наказі. Пов'язане з Q-11.
- **Q-207** — контроль бюджету й діапазону та маршрут зміни окладу (БВ-3): джерело бюджету, хто погоджує, де
  перевірка (Compensation).
- **Q-208** — ретенція кадрових подій і приміток.
- **Q-209** — чи погоджується HR, що наказ із події прийому сам закриває пункти кроків 4 і 5 справи адаптації.
- **Q-210** — чи закривати новий оклад у картці запиту HR (`getHrRequest`) дозволом `hradmin.hr-event.pay` чи тоглом
  `hr-requests.pay`.

## Зміни після рев'ю дизайну

Рев'ю 2026-12-12. Код перевірено на `38bf5c4`.

| # | Зауваження | Що змінено |
|---|---|---|
| B1 | `bool Active` у стрічці не розрізняв скасовану, завершену й зниклу справу; `extended` не входив у прийом | `SourceStatus` (`active`, `finished`, `cancelled`, `missing`) з таблицею статусів. Скасування й «скасуйте наказ у 1С» — лише для `cancelled`; `missing` — позначка й вхідна дія без скасування; `extended` — активна |
| B2 | Закриття `onec` з джерела порушувало порядок кроків і обов'язковість номера, могло дати петлю | Розділ «Закриття `onec` з джерела й відсутність петлі»: попередні кроки → `skipped(source)`, `reference` може бути null лише з `done_origin = source`, дата — з `OrderAckAt`; `order-registered` не публікується; відкат — 409 `step_closed_by_source`; `source_order_ack_seen_at` |
| M3 | Дубль з Onboarding: пункти кроків 4/5, `OrgEndDate`, вхідні «Оформити наказ…», «Дата в Org розходиться», задача ВТ «Оформити наказ»; хибна передумова Q-209 | Розділ «Що бере на себе подія в Onboarding»: пункти кроків 4/5 за `process_step`, `OrgEndDate` — через стрічку, вхідні Onboarding приглушуються для справ з подією (`hr_event_id`), справа з ВТ відкривається з `onec`, закритим з джерела. Q-209 переписано |
| M4 | Ручна подія й справа Onboarding на ту саму людину давали дві події | Фаза `feed` приєднує справу до відкритої ручної події (особа, вид, дата ±30 днів) |
| M5 | Подія з запиту відкривалася лише в ручному рішенні, через новий `fulfilment` | `HrEventOn` за зразком `HandoverOn`, у `Apply` для трьох шляхів; `Handover = hr_event`; `CompleteByHrEvent`; тести 10–13 |
| M6 | Обіцянка «оклад лише з `pay`» не відповідала `getHrRequest` | Чесне формулювання в «Права й ролі» й «Мета» п. 7; Q-210; ADR-0021 без змін |
| M7 | Термін ігнорував дату події; наздоганяння засипало б повідомленнями | `due_on = max(A, min(A + N, дата − M))`, Settings `lead-days`; `backfilled`, наказ з джерела закриває `onec`, без `step-overdue` |
| M8 | Три PR із залежностями тестів від пізніших тоглів | Чотири PR, тогли, Settings, джоби й тести розкладено за PR |
| m1 | `IAccessLog.Write` не існує | `Record` / `RecordMany` з `details` |
| m2 | Мета 4 обіцяла нічну звірку без джоби | `hr-events-nightly` 03:25 (звірка, ретенція) |
| m3 | `hr-events-daily` о 07:00 разом з `hr-requests-daily` | 07:20 |
| m4 | Валідатор `reference` відхиляв би реальні номери | Довжина + дозволені символи + хоча б одна цифра |
| m5 | Тогли `hr-events.onec`, `.docnet` дублювали конфігурацію | Чотири тогли; адаптер — конфігурація, `HrEventFeatureGuard` і замок старту |
| m6 | `confirm` для зміни окладу завжди ручний | За замовчуванням немає (`confirm-kinds`), подія `done` після `docnet` |
| m7 | Хто веде «незавершені процеси» БВ-6 | `/hr-control/summary`, запит з подією рахується один раз |
| m8 | Немає пакетної позначки | `completeHrEventSteps` |
| m9 | Повернення з тимчасового переведення | У «Не цілі» |
| m10 | Бракувало тестів | 27, 29–32, 11–12 і ін. у «Перевірка» |

## Відхилення в реалізації PR 1

Реалізація 2026-12-12, гілка `feat/hrm-hr-processes`.

| # | Що в дизайні | Що зроблено й чому |
|---|---|---|
| 1 | `hr_event_log.by` | Колонка `by_user_id`: `by` — зарезервоване слово SQL |
| 2 | «Робочі дні» в `due_on` | Понеділок–п'ятниця без свят: календаря свят у платформі немає (припущення, Q-205) |
| 3 | `person_not_registered` у тесті 6 | Ручна подія вимагає особу з Org, тож через API ця перевірка в PR 1 не виникає. Правило покрите модульним тестом; тест 6 перевіряє 404 `hr_event_person_not_found` для неіснуючої особи, `staffing_unit_occupied` і `staffing_unit_missing` |
| 4 | Тіло `createHrEvent` | Додано необов'язкові `staffingUnitId` (цільові підрозділ і посада беруться з одиниці, розбіжність — 422) і `temporaryUntil` (лише переведення). Для прийому `targetDepartmentId` (або одиниця) обов'язковий — це область. Посада для переведення необов'язкова. Особа чи трудові відносини поза областю `handle` — 404 `hr_event_person_not_found` (новий код) |
| 5 | `staffing_unit_occupied` | Рахується з `IOrgOverview.GetStaffing` за підрозділом і посадою одиниці (вільна ставка ≤ 0): контракт Org не дає зайнятості окремої одиниці |
| 6 | `IHrEventNoticeDirectory.Get` | `HrEventNotice` несе всі кроки з назвами й термінами (щоб `step-overdue` назвав саме прострочений крок) і адресатів, яких рахує HR Admin: виконавця й кадровиків з `handle` в обох областях переведення |
| 7 | `hr-events.opened` | Не отримує той, хто подію відкрив. Пропуск подій наздоганяння — за `Backfilled` у довіднику, а не полем події (сигнатура події як у дизайні) |
| 8 | `claimHrEvent`, `version` | Взяти можна й подію іншого виконавця (як задачі контролю). ~~`version` у тілах необов'язковий~~ — після рев'ю PR 1 `version` обов'язковий у кожній дії, як у дизайні (див. «Зміни після рев'ю PR 1», m1) |
| 9 | «`confirm` вручну вимагає примітку, якщо звірка не знайшла зміну» | У PR 1 — коли в події є `mismatch_code` (поки лише `not_found_after_days` від джоби) |
| 10 | `hr-events-daily` | Пише рядок `check_run` (`job = hr-events-daily`) для моніторингу |
| 11 | Архітектурні тести | `Hr_event_ports_are_internal_to_hr_admin` — у PR 3 разом з портами. У наявному тесті подій HR Admin до дозволених рядкових полів додано коди `Step` і `SourceRef` |
| 12 | Settings | JSON-значення `sla-days`/`lead-days` розбираються поштучно: невідомий крок чи значення поза 0..120 ігнорується, решта береться з коду |
| 13 | LocalSeeder | Три вигадані ручні події для працівників зразка: переведення (крок «Дані й документи»), зміна окладу з наказом у 1С, звільнення |
| 14 | Історія | Записи однієї дії отримують строго зростаючий `at` (крок 1 мкс), бо історія сортується за `at`, а UUIDv7 в межах мілісекунди не впорядкований; окремої колонки порядку немає |
| 15 | Вхідні: вид `hradmin.hr-event` | Вид дії — `hr-events.step` (ключ `hr-events.step:{eventId}`), за зразком наявних видів HR Admin (`hr-requests.*`, `hr-deadlines.task`, `hr-military.task`): префікс — напрям, а не модуль. Пізніші дії подій (PR 3–4: `failed`-кроки, розбіжності, «скасуйте наказ у 1С») отримають свої види `hr-events.*` |

## Відхилення в реалізації PR 2

Реалізація 2026-12-12, гілка `feat/hrm-hr-events-requests` (поверх PR 1).

| # | Що в дизайні | Що зроблено й чому |
|---|---|---|
| 1 | Міграція HR Admin `HrEventRequests` (значення `hr_event` у `Handover`) | Не потрібна: `handover` — `varchar(16)` без check-обмеження, нове значення схеми не змінює. Тогл `hr-events.requests` сідить міграція Settings `HrEventRequestsSettings` (вимкнено) |
| 2 | Параметр `toHrEvent` (bool) у `Apply` | `HrEventSeed?`, обчислений заздалегідь `RequestWorkflow.HrEventOn(r, type, outcome)`: попередження потребують Org і Settings (async), тож усе асинхронне — до `Apply`, а `Apply` лишається синхронним і лише додає подію в той самий контекст. Null — події не буде |
| 3 | Поля події з запиту | Область — підрозділ запиту (знімок трудових відносин на момент створення); цільові підрозділ і посада, дата й `temporary_until` — з форми; штатної одиниці у формі немає, тож переведення отримує попередження `staffing_unit_missing`. Автор — система (`created_by = null`), виконавця немає: `hr-events.opened` отримують усі кадровики області. Оклад у подію не переноситься |
| 4 | Скасування запиту → скасування події | Причина скасування запиту в подію не копіюється (`cancel_reason` порожній), в історії — `cancelled` з кодом `request_cancelled`. 409 `hr_event_registered` перевіряється до змін запиту й не залежить від тоглів (наказ уже в 1С) |
| 5 | `use_hr_event` «поки ввімкнено `hr-events.requests`» | Поки ввімкнено обидва тогли — `hr-events` і `hr-events.requests` (узгоджено з «Відкат тоглом»: вимкнений `hr-events` повертає ручне «Виконано»). Так само картка (`canDone = false`) і вхідні: запит з `Handover = hr_event` повертається у вхідну `hr-requests.fulfil`, коли тогли вимкнено |
| 6 | Плитки `/hr-control/summary` | Нові поля `unfinishedProcesses` (живі події в області `hr-event.read` + відкриті задачі контролю + погоджені й не виконані запити без передачі в подію) і `overdueProcesses` (події з простроченим кроком + прострочені задачі + `overdueRequests`). `overdueRequests` не рахує запити з `Handover = hr_event`, поки ввімкнено `hr-events`. Запити, передані в розвиток, рахуються як незавершені запити |
| 7 | `runHrEventsSync` | Як «Перевірити зараз» контролю даних: синхронізація в запиті (Web без Hangfire) під advisory lock, спільним з джобою; частіше ніж раз на 60 с — 429 `hr_events_sync_too_soon`, паралельний запуск — 409 `hr_events_sync_running`. Потрібен `handle` у будь-якій області; рядок `check_run` (`job = hr-events-sync`, `manual`) |
| 8 | Наздоганяння | «Погоджено понад 24 години тому» — за `decided_at` (якщо його немає — `created_at`). Подія отримує в історії запиту запис `handed_to_hr_event` з `backfilled`. Запиту справа ще не має наказу, тож `onec` не закривається (як у дизайні) |
| 9 | Інші використання `Handover` | Повтор і повернення передачі в розвиток (`RetryTrainingHandover`, `ReturnHandover`, джоба `hr-requests-sync`) звужено до `Handover = development`: передачу в подію вони не чіпають |
| 10 | Тести | Тест 13 — два окремі тести. Додано `Cancelled_request_cancels_hr_event_before_onec_and_is_refused_after`. Інтеграційний хост вмикає всі тогли, крім `hr-events.requests`: він змінює виконання погоджених переведень і змін окладу в тестах попередніх зрізів; тести PR 2 вмикають його самі й повертають |

## Відхилення в реалізації PR 3

Реалізація 2026-12-12, гілка `feat/hrm-hr-events-onec` (поверх PR 2).

| # | Що в дизайні | Що зроблено й чому |
|---|---|---|
| 1 | Журнал доступу з дією `hr_event_package_export` | Колонка `audit.access_log.action` — `varchar(16)`: дія `export`, деталі `package;system=onec;format=xlsx;salary=0\|1;count=N`. Рядок пишеться до побудови пакета для всіх подій пакета; збій журналу — 503 `access_log_unavailable`, файлу й рядка обміну немає |
| 2 | Адаптер отримує той самий пакет, що й файл | Адаптер (фаза `adapters`) отримує пакет **без окладу** (`salary_hidden = true`): у фоні немає користувача з `hradmin.hr-event.pay`, а формат реквізитів окладу в ЗУП не підтверджено (Q-206) |
| 3 | `stub` у Local | Stub-адаптери реєструються лише з `HrAdmin:HrEvents:AllowStub=true`; у `appsettings.Local.json` адаптери лишаються `manual` (прапорець є, щоб перемкнути без зміни коду). Тестовий хост вмикає прапорець, тести підміняють адаптер через `WithWebHostBuilder`. Для тестів збою stub повертає `failed` (`stub_unavailable`) на `Poll` для `ExternalRef` з префіксом `STUB-FAIL`, невідомий `ExternalRef` — `rejected` |
| 4 | `rejected` / `failed` | `rejected` — крок одразу `failed` (кінцева відмова системи); `failed` — повтор на наступному запуску, після `hr-events.adapter-max-attempts` (5, межі 1–100) — `failed`. Лічильник — нова колонка `hr_event_step.adapter_attempts` (міграція `HrEventExchange`); скидається повтором, поверненням і деактивацією кроку |
| 5 | Повтор кроку адаптера | Новий ендпоінт `POST /{id}/steps/{code}/retry` (`retryHrEventStep`, `handle`): лише для кроку `failed` (інакше 409 `invalid_step`), крок знову `active`, історія `step_reopened` з `data.retry = true` |
| 6 | Вхідні дії кроків адаптера | Види `hr-events.adapter-failed` (крок `failed`) і `hr-events.mismatch` (розбіжність звірки) з ключем `{вид}:{eventId}`; подія з кроком `waiting_adapter` у вхідні не потрапляє (чекає системи, а не людини) |
| 7 | Пакет: `ext_ref` підрозділу, посади, штатної одиниці | Org не віддає `ext_ref` для підрозділів, посад і одиниць через контракти: у пакеті — id HRM і назви. `ext_ref` і `source` особи — з `IEmployeeDirectory.GetContacts`. Окремий контракт Org — до реального адаптера (Q-206) |
| 8 | Порожній пакетний експорт | 409 `hr_event_package_empty`; кількість подій, що підходять, — заголовок `X-Total-Count` (файл містить до `hr-events.batch-max`) |
| 9 | Пакетна позначка «внесено в 1С» | `POST /steps/complete-batch` (`completeHrEventSteps`): `Idempotency-Key` необов'язковий (позначка ідемпотентна за `version` кожної події); кожна подія — окремо, з тим самим кодом помилки, що й одиночна дія; один рядок обміну `mark` на запит (`failed` з `no_items_completed`, якщо не закрито жодної) |
| 10 | Звірка | Вікно ±60 днів. Збіг — історія `step_done` з `done_origin = reconcile`; зняття розбіжності — запис `reconciled`. `hr-events.mismatch` раз на код; `not_found_after_days` (від `hr-events-daily`) події не дає й звіркою не знімається. `salary_change` не звіряється (копія 1С окладу не містить) — лише ручне `confirm`. Переведення: `GetHeldPositions` з датою від `min(дата − 60, сьогодні)` |
| 11 | `check_run` звірки | `hr-events-nightly` пише рядок завжди (коли обидва тогли ввімкнено); обробник `OrgImported` — лише якщо були події з активним `confirm` чи збій (рядок `hr-events-nightly` з `manual = false`). Запуски — по черзі під advisory lock (рев'ю PR 3) |
| 12 | Картка | Нові поля `actions.canRetry` і `steps[].externalRef` |

## Відхилення в реалізації PR 4

Реалізація 2026-12-12, гілка `feat/hrm-hr-events-onboarding` (поверх PR 3).

| # | Що в дизайні | Що зроблено й чому |
|---|---|---|
| 1 | `IHrEventSourceFeed` — три методи | Додано `Enabled(ct)`: реалізація Onboarding сама каже, чи ввімкнено її тогли (`onboarding`, для звільнень — `offboarding`). HR Admin не читає тогли чужого модуля. HR Admin шукає порт як `IEnumerable<IHrEventSourceFeed>` з DI (як `IDismissalCaseLookup`), посилання HR Admin → Onboarding немає. Немає реалізації чи `Enabled = false` — фаза `feed` нічого не робить, а `check_run` `hr-events-sync` отримує `error = feed_unavailable` |
| 2 | `source_synced_at` оновлюється кожним запуском | Лише коли стрічка щось змінила в події. Інакше раз на 15 хв на кожну відкриту подію був би рядок аудиту й новий `xmin` (конфлікти версії в кадровика). Лічильник `found` у `check_run` — теж лише змінені події й збої |
| 3 | Скасування джерелом: `cancel_reason` = `source_cancelled` | `cancel_reason` лишається порожнім (поле шифроване й призначене для тексту людини), код `source_cancelled` — у `data.reason` запису `cancelled` історії, як `request_cancelled` у PR 2 |
| 4 | `cancelHrEvent` лише для ручних подій | Також для подій, джерело яких `cancelled` (після `onec`) чи `missing`: інакше кадровик не міг би закрити подію, коли наказ скасовано в 1С чи справу видалено |
| 5 | `OrderAckAt` справи адаптації — коли всі пункти кроку 4 закриті | І хоча б один із них `done`: справа, де всі пункти кроку 4 `not_needed`, наказу не підтверджує |
| 6 | Звірка звільнення бере `OrgEndDate` зі стрічки | Так; якщо `OrgEndDate` ще немає (Onboarding не знімав дату), звірка бере дату з Org, як для ручної події |
| 7 | `order-registered` / `order-signed` — для подій Onboarding | Публікуються для всіх подій; обробники Onboarding ігнорують `source_ref`, що не належить Onboarding (`onboard.onboarding_case:` / `onboard.exit_case:`) |
| 8 | Приєднання джерела | Подія знову публікує `hr-events.opened` з `source_ref`, щоб Onboarding поставив `hr_event_id`; Notifications дедуплікує за id події, другого повідомлення немає |
| 9 | «Наказ оформлено» без категорії звільнення | Справа запам'ятовує подію в новій колонці `exit_case.order_ack_hr_event_id`. Коли кадровик вказує категорію (`PUT …/reason`), позначка ставиться автоматично (історія `order_acked`). До того — вхідна `offboarding.hr-attention` «Вкажіть категорію звільнення» |
| 10 | Картка справи звільнення: `ExitCaseDto` | DTO називається `ExitCardDto`; поля `hrEvent { id, number, status }` і окреме `orderAckFromHrEventNumber`. Справа адаптації — `CaseCardDto.hrEvent` |
| 11 | Вхідні «скасуйте наказ у 1С» і «джерело не знайдено» | Види `hr-events.source-cancelled` і `hr-events.source-missing` з ключем `{вид}:{eventId}`: виконавцю події чи кадровикам області без виконавця |
| 12 | Ретенція — фаза `hr-events-nightly` | Окремий рядок `check_run` з `job = hr-events-retention` (лише коли щось знеособлено, видалено чи збій), під тоглом `hr-events` (а не `hr-events.reconcile`). `retention-days` має межі 30–36500. Рядки обміну видаляються пакетами по 1000 через `RemoveRange` (аудит, без `ExecuteDelete`); `poll` зі статусом `ok` — старші за `min(retention-days, 90)` |
| 13 | Тестовий хост вмикає всі тогли | Крім `hr-events.onboarding`: з ним кожен запуск `hr-events-sync` у будь-якому тесті відкривав би події для справ інших тестів. Тести PR 4 вмикають його самі й повертають точний стан |
| 14 | `reopenHrEventStep` для `onec` після «наказ оформлено» в справі | 409 `order_already_propagated`, поки подія має `source_order_ack_seen_at`; для `onec`, закритого з джерела, — 409 `step_closed_by_source` |

## Зміни API для фронтенду

PR 1 (тег `HrEvents`, усе за тоглом `hr-events`, відповіді `Cache-Control: no-store`):

- `GET /api/v1/hr-events/summary` → `{ unfinished, overdueSteps, missingDocuments, awaitingOneC, mismatches }`.
- `GET /api/v1/hr-events?kind&status&step&departmentId&overdue&mismatch&missingDocuments&mine&cursor&limit` → `{ items: HrEventItemDto[], nextCursor }`. `status`: `live` (за
  замовчуванням), `all` чи конкретний. Елемент: `id`, `number` (`HE-000123`), `kind`/`kindName`, `origin`, `status`, `currentStep`/`currentStepName`/
  `currentStepDueOn`, `overdue`, особа (`personId`, `personName`, `positionName`), підрозділи й цільова посада з назвами, `effectiveDate`, виконавець
  (`handlerUserId`, `handlerName`, `mine`), `checks[]`, `mismatchCode`, `backfilled`, `createdAt`.
  `missingDocuments=true` — лише живі події з простроченим активним кроком `prepare` (`due_on` < сьогодні за Києвом; «сьогодні» ще не прострочено): той самий предикат і скоуп `read`, що плитка `summary.missingDocuments`, тож довжина відфільтрованого списку збігається з плиткою.
  `mismatch=true` — лише живі події з розбіжністю з копією 1С (`mismatch_code` не порожній): той самий предикат і скоуп `read`, що плитка `summary.mismatches`; закрита подія не потрапляє навіть при `status=all`. У журналі всі п'ять плиток — взаємовиключні фільтри-кнопки.
- `GET /api/v1/hr-events/{id}` → `HrEventCardDto`: `event` (як елемент списку), `sourceRef`, `requestId`, `employmentId`, `staffingUnitId`, `temporaryUntil`,
  `note`, `cancelReason`, `doneAt`, `cancelledAt`, `steps[]` (`code`, `name`, `seq`, `status`, `activatedAt`, `dueOn`, `overdue`, `doneAt`, `doneByName`,
  `doneOrigin`, `reference`, `referenceDate`, `note`, `skipReason`), `history[]` (`kind`, `step`, `byName`, `at`, `data`), `actions` (`canClaim`,
  `canComplete`, `canSkip`, `reopenStep`, `canCancel`, `referenceRequired`, `referenceDateRequired`, `noteRequired`), `version`.
- `POST /api/v1/hr-events` (заголовок `Idempotency-Key` обов'язковий) `{ kind, personId, employmentId?, effectiveDate, targetDepartmentId?, targetPositionId?,
  staffingUnitId?, temporaryUntil?, note?, force? }` → 201 з карткою.
- `POST /{id}/claim` `{ version }`; `POST /{id}/steps/{code}/complete` `{ version, reference?, referenceDate?, note? }`;
  `POST /{id}/steps/{code}/skip` `{ version, reason }`; `POST /{id}/steps/{code}/reopen` `{ version }`; `POST /{id}/cancel` `{ version, reason }` — усі
  повертають оновлену картку. `version` обов'язковий (без нього — 422 `validation`; тіло обов'язкове). Повторний `claim` власної події — та сама картка й версія.
  `referenceDate` — у межах `[effectiveDate − 1 рік, сьогодні + 1 рік]`, інакше 422 `validation`. Для `cancelled`/`done` `currentStepDueOn` — `null`,
  `overdue` — `false`, усі прапорці `actions` — `false`/`null`.
- Вхідні: дія `hr-events.step` з ключем `hr-events.step:{eventId}`, посилання `/hr-events/{id}`.

PR 2:

- `GET /api/v1/hr-requests/{id}` (`HrRequestCardDto`): нове поле `hrEvent` — `{ id, number, status, currentStep }` або `null`, якщо запит не передано в
  подію. Видно всім, хто бачить картку запиту (керівник журналу подій не бачить). Поки ввімкнено `hr-events` і `hr-events.requests`, у такого запиту
  `actions.canDone = false`. В історії запиту — подія `handed_to_hr_event` (`data.eventId`, `data.backfilled`); виконання подією — `done` з
  `data.handedOver = "hr_event"` і без виконавця.
- `POST /api/v1/hr-requests/{id}/done` — 409 `use_hr_event` для запиту, переданого в подію (з увімкненими тоглами).
- `POST /api/v1/hr-requests/{id}/cancel` — 409 `hr_event_registered`, якщо наказ події вже внесено в 1С; інакше подія скасовується разом із запитом
  (у її історії `cancelled` з `data.reason = "request_cancelled"`).
- `POST /api/v1/hr-events/sync` (`runHrEventsSync`, `handle`) → `{ opened, at }`; 429 `hr_events_sync_too_soon`, 409 `hr_events_sync_running`.
- `GET /api/v1/hr-control/summary`: нові поля `unfinishedProcesses`, `overdueProcesses`; `overdueRequests` без запитів, переданих у подію (поки ввімкнено
  обидва тогли й користувач має `hradmin.hr-event.read`, див. «Зміни після рев'ю PR 2»).
- `POST /api/v1/hr-requests/{id}/done` з вимкненими тоглами скасовує живу подію запиту до наказу в 1С (`data.reason = "request_done"`).
- Події з запитів мають `origin = "request"`, `sourceRef = "hradmin.hr_request:{id}"`, `requestId`; `cancelHrEvent` для них — 409 `not_manual_origin`.

PR 3:

- `GET /api/v1/hr-events/{id}/package?system=onec|docnet&format=xlsx|json` (`exportHrEventPackage`, `handle`; за замовчуванням `onec`, `xlsx`) — файл
  (`Content-Disposition: attachment`, `no-store`). JSON — `snake_case`: `system`, `exported_at`, `count`, `salary_hidden`, `items[]` (`event_id`, `number`, `kind`,
  `kind_name`, `effective_date`, `temporary_until`, `last_day`, `person` {`person_id`, `source`, `ext_ref`, `full_name`, `person_registered`}, `current`
  {`employment_id`, `department_id`, `department`, `position`}, `target` {`department_id`, `department`, `position_id`, `position`, `staffing_unit_id`},
  `order` {`number`, `date`}); `items[].new_salary` — лише з `hradmin.hr-event.pay`, інакше `salary_hidden = true` і колонки «Новий оклад» у `.xlsx` немає. 503
  `access_log_unavailable`, якщо журнал доступу недоступний; 422 `validation` для невідомої системи чи формату. Лише для живої події з активним кроком
  системи (`onec` / `docnet`), інакше 409 `hr_event_package_not_applicable` (рев'ю PR 3). У `.xlsx` — колонка «Оклад приховано» (так/ні).
- `GET /api/v1/hr-events/packages?system&format&kind&departmentId` (`exportHrEventPackages`) — пакет подій з активним кроком системи (до
  `hr-events.batch-max`), заголовок `X-Total-Count`; немає подій — 409 `hr_event_package_empty`.
- `POST /api/v1/hr-events/steps/complete-batch` (`completeHrEventSteps`, `Idempotency-Key` необов'язковий) `{ code: "onec"|"docnet", items: [{ id, version,
  reference?, referenceDate?, note? }] }` → `{ completed, failed, items: [{ id, status: "ok"|"error", code, version }] }`; до `batch-max` елементів, без
  повторів id (інакше 422 `validation`).
- `POST /api/v1/hr-events/{id}/steps/{code}/retry` (`retryHrEventStep`) `{ version }` — крок `failed` знову `active`; інакше 409 `invalid_step`.
- `GET /api/v1/hr-events/{id}/exchanges` (`listHrEventExchanges`) → `[{ id, system, adapter, operation (export|submit|poll|mark), format, status,
  errorCode, externalRef, eventCount, byUserId, byName, at }]`, до 200 останніх. `eventCount` — `int?`: рядок однієї події — 1; пакетний рядок — кількість
  подій лише автору пакета, іншим `null` (рев'ю PR 3).
- `completeHrEventStep` і елементи `completeHrEventSteps`: крок `waiting_adapter` — лише з `note`, інакше 422 `note_required` (рев'ю PR 3).
- Картка: `actions.canRetry`, `steps[].externalRef`; статуси кроку `waiting_adapter` і `failed`; `doneOrigin` — також `adapter` і `reconcile`.
- Вхідні: нові дії `hr-events.adapter-failed` і `hr-events.mismatch` (посилання `/hr-events/{id}`); крок `waiting_adapter` у вхідних не показується.
- Тогл `hr-events` не вмикається (409 `hr_event_adapter_unavailable`), якщо налаштований адаптер не зареєстровано. Новий тогл `hr-events.reconcile`.

PR 4:

- `GET /api/v1/hr-events/{id}` (`HrEventCardDto`): нові поля `sourceStatus` (`active`/`finished`/`cancelled`/`missing` або `null`),
  `sourceSyncedAt`, `sourceAttachedAt` (подію приєднано до справи). `event.origin` — також `onboarding` і `offboarding`; для прийому без особи
  `personName` — ім'я з справи адаптації.
- `steps[].doneOrigin` — також `source`; кроки до `onec` при закритті з джерела — `skipped` без причини, у `onec` `reference = null`.
- `actions.canCancel` — також для подій, джерело яких `cancelled` чи `missing`.
- `reopenHrEventStep` для `onec`: 409 `step_closed_by_source` (закрито з джерела) чи `order_already_propagated` (справа вже має «наказ оформлено» з
  події).
- Історія: нові записи `source_attached`, `source_changed`, `source_missing`, `purged`; `cancelled` з `data.reason = "source_cancelled"`.
- Вхідні: нові дії `hr-events.source-cancelled` («скасуйте наказ у 1С») і `hr-events.source-missing` (посилання `/hr-events/{id}`).
- `GET /api/v1/offboarding/cases/{id}` (`ExitCardDto`): `hrEvent { id, number, status }` або `null`, `orderAckFromHrEventNumber` (номер події, що
  поставила «наказ оформлено»). Вхідна `offboarding.hr-attention` має новий текст «Вкажіть категорію звільнення»; «Оформити наказ» і «Дата звільнення
  в Org розходиться» не показуються, поки справа має подію (тогли `hr-events` і `hr-events.onboarding`).
- `GET /api/v1/onboarding/cases/{id}` (`CaseCardDto`): `hrEvent { id, number, status }` або `null`. Пункти кроків 4 і 5 закриває подія (системний
  виконавець, коментар з номером `HE-…`).
- Новий тогл `hr-events.onboarding`, Settings `hr-events.sync-lookback-days`, `hr-events.retention-days`.

## Зміни після рев'ю PR 1

Рев'ю коду 2026-12-12, гілка `feat/hrm-hr-processes`.

| # | Зауваження | Що змінено |
|---|---|---|
| M1 | Скасування лишало поточний крок активним: термін і прострочення жили далі, прапорці дій не залежали від статусу | `Cancel` деактивує поточний крок (`pending`, без `activated_at`, `due_on`, `overdue_notified_on`). Усі прапорці `actions` вимагають живу подію; список і картка не показують `currentStepDueOn`/`overdue` закритої події; фільтр `overdue=true` — лише живі події |
| M2 | Повернутий крок зберігав номер, дату й примітку попереднього закриття; `Complete` без примітки лишав стару; повернення до `confirm` лишало розбіжність | `Reopen` очищає `reference`, `reference_date`, `note`; `Complete` записує примітку завжди (порожню, якщо її немає). `ReopenStep`, деактивуючи `confirm`, знімає `mismatch_code` |
| m1 | `version` був необов'язковим (відхилення 8) | `version` обов'язковий у всіх діях: без нього 422 `validation` (після перевірки області — чужа подія лишається 404). Тіла `claim` і `reopen` обов'язкові в OpenAPI |
| m2 | 409 `hr_event_duplicate` розкривав подію поза областю | Дубль шукається серед подій, видимих користувачу (`hradmin.hr-event.read`) |
| m3 | Частина валідації (штатна одиниця, посада, підрозділ) йшла до перевірки області | Перевірка області — одразу після визначення трудових відносин і цільового підрозділу; до неї — лише перевірки самого тіла. Чужа особа дає однаковий 404 `hr_event_person_not_found` |
| m4 | Повторний `claim` своєї події писав історію й міняв `xmin` | Нічого не змінює: картка з тією самою версією, без запису `claimed` |
| m5 | Ключ `step-overdue` (подія, крок, термін) збігався для повторної активації з тим самим терміном | Подія `hr-events.step-overdue` несе `ActivatedAt` (необов'язкове поле, сумісне зі старими повідомленнями outbox); ключ — подія, крок, момент активації (тіки UTC) і термін |
| m6 | Прострочення йшло виконавцю, навіть якщо він уже не має прав | Notifications бере поточного виконавця з `IHrEventNoticeDirectory` і шле йому, лише якщо він серед кадровиків з `hradmin.hr-event.handle` в області події (поточній чи цільовій); інакше — кадровикам області |
| m7 | Вид вхідної дії відрізнявся від дизайну без запису | Рядок 15 у «Відхилення в реалізації PR 1» |
| m9 | LocalSeeder рахував «сьогодні» вручну | `Kyiv.Today(time)` HR Admin |
| m11 | Дата наказу без меж | `referenceDate` у межах `[effective_date − 1 рік, сьогодні + 1 рік]` (крім закриття з джерела): ловить описку в році, не забороняючи наказів «заднім числом» до року; інакше 422 `validation` |

## Зміни після рев'ю PR 2

Рев'ю коду 2026-12-12, гілка `feat/hrm-hr-events-requests`. Контракти API не змінилися (OpenAPI той самий).

| # | Зауваження | Що змінено |
|---|---|---|
| 1 | Гонка рішення в HRM, події `processes.completed` і звірки: друга вставка події падала на унікальному `ix_hr_event_source_ref` (500 чи повтор обробника), а не на `xmin` запиту | `DecisionRules.TrySave` обробляє порушення саме цього індексу як конфлікт паралельності (`ChangeTracker.Clear()`, false — картка перечитується). `ProcessCompletedHandler`, `RequestWorkflow.Reconcile` і наздоганяння `HrEventWorker.OpenFromRequest` вважають його «уже застосовано». Тест `Hr_event_already_opened_by_parallel_path_is_treated_as_applied` (подія з тим самим `source_ref` уже є) |
| 2 | Підготовка події (Org, Settings, форма) йшла після `IManualApprovals.Decide`: збій лишав завершений запуск і незастосоване рішення; збій підготовки валив рішення; підготовка виконувалась і для вже застосованого результату | Для ручного рішення все асинхронне (`HandoverOn`, `HrEventOn`) обчислюється до `Decide`. `HrEventOpener.Prepare` м'який: збій (крім скасування) — у журнал без ПД (id запиту, тип винятку), null — запит погоджується з `Handover = null`, подію пізніше відкриє фаза `requests` джоби `hr-events-sync`. Запит не в `submitted`/`in_approval` — `Prepare` одразу null (подія рушія чи звірка для вже вирішеного запиту не ходить в Org). Тест `Failed_hr_event_preparation_approves_request_without_handover_and_sync_opens_it_later` |
| 3 | Звірка (`hr-requests-sync`) відкривала подію як звичайну навіть для давнього рішення | `Reconcile` передає `backfilled = decidedAt < now − 24 год` (як наздоганяння): без повідомлень про прострочення. Тест 12 перевіряє обидва випадки |
| 4 | Ручне «Виконано» запиту з `Handover = hr_event` (тогли вимкнено) лишало живу подію | Жива подія скасовується в тій самій транзакції з кодом `request_done` в історії, поки `onec` не виконано. Наказ уже в 1С — подія лишається: кадровик доводить її кроки, її завершення запиту вже не змінює. Тести `Manual_done_with_toggles_off_cancels_live_hr_event_before_onec` і `Complete_by_hr_event_is_noop_for_done_request` |
| 5 | Плитки й вхідні по-різному визначали, хто веде процес: `/hr-control/summary` виключав передані запити за самим `hr-events`, а вхідні — за обома тоглами; подія з запиту давала `hr-events.step` і з вимкненим `hr-events.requests` | Одне правило: процес з запиту веде подія, лише поки ввімкнено `hr-events` і `hr-events.requests`. Вхідні: тоді є лише `hr-events.step`, інакше лише `hr-requests.fulfil` (кроки подій з `origin = request` не показуються) — ніколи обидві. Плитки: запит виключається, лише коли ввімкнено обидва тогли **і** користувач має `hradmin.hr-event.read` (інакше подію він не бачить і процес загубився б); з вимкненим `hr-events.requests` події з запитів не рахуються, рахується запит |
| 6 | `hr-requests-daily` не позначав простроченим запит з `Handover = hr_event` і з вимкненими тоглами | Фільтр `Handover == null \|\| (!eventsOn && Handover == hr_event)`: поки тогли ввімкнено, прострочення веде подія (`hr-events-daily`) |
| 7 | `hr-events-sync` (раз на 15 хв) писав рядок `check_run` і з вимкненою фазою, і з порожнім результатом | Вимкнена фаза `requests` — ні роботи, ні рядка. Плановий запуск пише рядок, лише якщо щось знайдено чи збій; ручний — завжди (на ньому тримається пауза 60 с). Ретенція `check_run` лишається запобіжником |
| 8 | Тести | Додано: 409 `hr_events_sync_running` (advisory lock тримає окреме з'єднання); плановий запуск без рядка; прострочення запиту з подією за тоглами; регресія передачі в розвиток з увімкненими тоглами подій (`handed_to_development`, жодної події). Тест плиток рахує приріст від стану до тесту й перевіряє вимкнений `hr-events.requests`. У тесті наздоганяння пояснено, що фаза `requests` зачіпає запити інших тестів і що це прибирає `DisposeAsync` |

## Зміни після рев'ю PR 3

Рев'ю коду 2026-12-12, гілка `feat/hrm-hr-events-onec`. Зміни API — у «Зміни API для фронтенду», PR 3.

| # | Зауваження | Що змінено |
|---|---|---|
| 1 | Подвійна передача: адаптер прийняв пакет, а збереження події впало (конфлікт версії, збій БД) — наступний запуск передав би ще раз | `IHrEventAdapter.Submit(package, idempotencyKey, ct)`; ключ — `HrEventAdapterRules.SubmitKey` (подія, крок, `activated_at`, повернення кроку з активації). Адаптери зобов'язані дедуплікувати (розділ «Порти»); `stub` — через `HrEventStubLedger`. Рядок обміну — окремим збереженням до змін події. `DbUpdateConcurrencyException` після успішного виклику — подія перечитується, і відповідь застосовується знову, якщо крок, статус, `external_ref` і ключ ті самі. Тест `Adapter_submit_is_idempotent_and_survives_failed_or_concurrent_save` (тимчасові тригери БД лише на подію тесту) і юніт-тест дедуплікації |
| 2 | Крок міг застрягти в `waiting_adapter`: `accepted` без `ExternalRef` і нескінченне «ще обробляється» | `accepted` без id — `failed` (`adapter_no_ref`), так само крок `waiting_adapter` без `external_ref`. «Ще обробляється» довше за `hr-events.adapter-wait-days` (5, межі 1–60; від останнього `adapter_submitted`) — `failed` (`adapter_wait_timeout`) і вхідна дія `hr-events.adapter-failed`. Розбір відповіді — чиста функція `HrEventAdapterRules.Classify` (юніт-тест); інтеграційний тест обох шляхів (`STUB-WAIT` — «ще обробляється» заглушки) |
| 3 | N+1: пакетна позначка будувала повну картку на кожен елемент; пакетний експорт читав трудові відносини по одному | `CompleteCore` повертає нову версію без картки; область і налаштування — раз на пакет. Новий метод Org `IEmployeeDirectory.GetEmploymentsByIds` — один запит на пакет |
| 4 | Не перевірено, що текст з `=`, `@`, `+`, `-` на початку не стає формулою в `.xlsx` | Юніт-тест `Xlsx_stores_formula_like_text_as_text`: клітинка — текст, без формули (значення пишуться як `XLCellValue`, не `FormulaA1`) |
| 5 | Пакетний рядок журналу обмінів показував кількість подій усім, хто бачить одну з них | Обрано «лише автору»: `eventCount` пакетного рядка — автору, іншим `null` (пакет міг містити події поза їхньою областю); рядок однієї події — 1 |
| 6 | `EventIds.Contains(id)` дає `= any(event_ids)` без GIN-індексу | `FromSql(... where event_ids @> array[{id}]::uuid[])`; рядок однієї події теж має `event_ids = [id]`, окремої умови на `event_id` не треба |
| 7 | Звірка без блокування: нічна джоба й кілька `OrgImported` паралельно; відхилення 11 розходилось з кодом | Session-level advisory lock `hradmin.hr-events-reconcile` (чекає, а не пропускає). Відхилення 11 виправлено: рядок `check_run` після імпорту — якщо були події з активним `confirm` чи збій |
| 8 | Переведення в межах підрозділу давало хибні `date_differs` / `position_differs` від старого місця | Старе місце (відносини-джерело, початі до дати, чи місце, що закінчилось до дати) не рахується; `position_differs` — лише для місця з датою події. Тести: юніт (той самий підрозділ, `position_differs`, межа вікна 60/61 день), інтеграційний (`salary_change` не звіряється, `position_differs`, повторний `OrgImported` не змінює закриту подію) |
| 9 | Одиночний експорт пакета для будь-якої події (закритої, на `prepare`) | Лише жива подія з активним кроком системи, інакше 409 `hr_event_package_not_applicable` |
| 10 | У `.xlsx` не видно, що оклад приховано | Колонка «Оклад приховано» (так/ні), завжди |
| 11 | Ручне закриття кроку, що чекає адаптера | Лише з приміткою (422 `note_required`), і в пакетній позначці. Ризик: система ще може зареєструвати документ — тоді в 1С два накази; примітка фіксує, що кадровик перевірив систему. Опитування після ручного закриття не буде (крок уже `done`) |
| 12 | Тести залежали від інших подій у БД (результат `RunNightly`) | Перевірки — лише на id подій тесту; `RunNightly()` = 0 перевіряється лише з вимкненим тоглом. Прибирання рядків обміну — і за `event_ids` подій тесту |
| 13 | Ріст журналу обмінів | Записано в «Ретенція» для PR 4 |

## Зміни після рев'ю PR 4

Рев'ю коду 2026-12-12, гілка `feat/hrm-hr-events-onboarding`. Міграції PR 4 (`HrAdmin.HrEventFeed`, `Onboarding.HrEventLink`) ще не злиті — перегенеровано з новими колонками, окремих міграцій немає. OpenAPI не змінився; для фронтенду змінилось лише те, що `actions.reopenStep` для `onec` події зі справою Onboarding тепер завжди `null`.

| # | Зауваження | Що змінено |
|---|---|---|
| 1 | Загублений «наказ оформлено»: приєднання справи до ручної події з уже виконаним `onec`, тогл `hr-events.onboarding` вимкнений під час кроку, те саме для «підписано» | `HrEvent.PropagateToSource` у `HrEventFeedWorker.Apply` (і для живої, і для виконаної події; справа-джерело `active`): `onec` виконано вручну чи адаптером, а `OrderAckAt` справи порожній — ще раз `hr-events.order-registered`; прийом з закритим `docnet`, а в справі є відкриті пункти кроку 5 (нове поле стрічки `HrEventSourceState.SignPending`) — ще раз `hr-events.order-signed`. Кожне — раз на подію: колонки `hr_event.order_propagated_at` і `signed_propagated_at`. Обробники Onboarding ідемпотентні, тож дубль у звичайному потоці (стрічка встигла раніше за outbox) нешкідливий; якщо справа однаково не прийняла (закрита, немає категорії) — це видно в справі, раз на 15 хв сигнал не повторюється. Тести: юніт (приєднання, пропуски, виконана подія прийому) й інтеграційні (`Manual_onec_before_attach_…`, `Order_registered_while_onboarding_toggle_off_…`, `Signed_while_onboarding_toggle_off_…`) |
| 2 | Гонка повернення `onec`: кадровик повернув крок, поки стрічка ще не побачила позначку справи, поставлену цією ж подією, — стрічка закрила б крок «з джерела» | Обрано відмову, а не `OrderAckHrEventId` у стрічці (простіше: стрічці не треба знати, хто поставив позначку, а справа адаптації такого поля й не має). Повернення `onec` події з посиланням на справу Onboarding — завжди 409 (`step_closed_by_source` для закритого з джерела, інакше `order_already_propagated`), кнопки `reopenStep` немає. Ручна подія без джерела повертається як раніше. Замінює відхилення 14 PR 4. Тести: юніт і `Manual_onec_of_onboarding_event_cannot_be_reopened_before_feed_sees_ack` |
| 3 | Приглушення вхідних Onboarding трималося й після завершення події | Нова колонка `exit_case.hr_event_done_at`: обробник `hr-events.closed` для `done` її ставить (посилання `hr_event_id` лишається для картки), для `cancelled` — знімає посилання, як і раніше. «Оформити наказ…» і «Дата звільнення в Org розходиться…» приглушуються лише поки `hr_event_id` є, а `hr_event_done_at` порожня. Справа адаптації вхідних не приглушує — для неї `done` нічого не змінює. Тест `Done_event_no_longer_suppresses_exit_inbox` |
| 4 | `SyncFromSource` стирав посаду й штатну одиницю події, якщо в справі їх немає | Беруться лише непорожні значення джерела. Юніт-тест |
| 5 | Звірка звільнення віддавала перевагу знімку Onboarding | Відомі трудові відносини — дата з Org наживо; `OrgEndDate` стрічки — лише запасний варіант (відносин немає чи Org їх не знайшов). Замінює відхилення 6 PR 4. Тест `Dismissal_reconcile_prefers_org_over_stale_case_snapshot` |
| 6 | Ретенція паралельно зі звіркою; рядки обмінів живих подій могли видалитись | Ретенція — під тим самим advisory lock `hradmin.hr-events-reconcile`; `DbUpdateConcurrencyException` при знеособленні — не збій (наступна ретенція повторить). Рядок журналу обмінів, у `event_ids` якого є жива подія, не видаляється за жодним строком. Тест — у `Retention_wipes_notes_and_raises_purged` |
| 7 | `feed_unavailable` давав рядок `check_run` кожні 15 хвилин; оновлення подій рахувались як `closed` | Плановий запуск без знахідок пише рядок лише при зміні доступності стрічки (попередній рядок `hr-events-sync` мав чи не мав `feed_unavailable`) — і коли стала недоступною, і коли знову працює; ручний запуск — завжди. Оновлення стрічкою — окремий лічильник (`Tally.Updated`), у `check_run` входять лише в `found`; `closed` — закриті адаптерами кроки. Тест `Feed_disabled_when_onboarding_toggles_off_records_check_run_only_on_state_change` |
| 8 | Вхідні `hr-events.source-cancelled` / `source-missing` при вимкненій стрічці | Лише при ввімкненому `hr-events.onboarding`. Тест `Source_inbox_items_hidden_when_onboarding_toggle_off` |
| 9 | Обробники Onboarding жорстко залежали від `IHrEventLinks` | `IEnumerable<IHrEventLinks>`: без HR Admin у складі хоста коментар пунктів — без номера події |
| 10 | Тести | Прибирання `HrEventFeedTests` за часом спирається на послідовну колекцію `hrm` — записано в коментарі. Уточнено коментар `DevelopmentRulesTests` («хоча б одна особа з меншим id») |

## Крок C&B і зміна доступів (2026-12-22, БВ-2)

Повний шлях переведення: заявка керівника → перевірка штатної одиниці (`checks`, лише попередження) → C&B перевіряє оклад → погодження → подія з
наказом у 1С → ІТ змінює доступи.

**Перевірка окладу.** Запит на переведення з новим окладом під час надсилання отримує `pay_review = pending`. Поки C&B не підтвердить оклад, рішення
«погодити» дає 409 `pay_review_required`; якщо C&B не погодився — `pay_review_declined`. Погодити має інша людина, не та, що підтвердила оклад
(`pay_review_same_person`). Відхилити запит можна завжди.

- `POST /hr-requests/{id}/pay-review` (`confirm`, `comment`). Дозвіл — `hradmin.data-check.pay` (лише C&B, Q-363) в області підрозділу.
- Пояснення C&B зберігається шифром, ретенція його стирає. Керівник бачить лише стан.
- Вхідна дія C&B — `hr-requests.pay-review`. Якщо перевірити нікому, кадровик бачить «Немає кому перевірити оклад у запиті».
- Запити, надіслані до появи кроку, його не мають. Запити, що погоджуються в BPMS, теж: там маршрут задає BPMS (Q-81).
- Тогл `hr-requests.pay-review`, увімкнено.

**Зміна доступів.** Коли в події переведення закрито крок `onec` (вручну, пакетом чи адаптером), подія отримує `access_status = open` і строк: дата
переведення або день реєстрації, що пізніше, плюс `hr-events.access-days` робочих днів (1). Повернення кроку чи скасування події прибирає незакриту задачу.
Закрита задача знову не відкривається.

- `GET /access-changes`, `POST /access-changes/{id}/done` (окремо від `/hr-events`: журнал подій лишається лише за `hradmin.hr-event.*`). Дозвіл — `access.assignment.write` (Q-364) в області підрозділу, з якого чи
  в який переводять. Чужа задача — 404. У відповіді немає окладу, номера наказу й приміток.
- Екран `/hr-events/access`; вхідна дія ІТ `hr-events.access-change`. Кадровик бачить стан у картці події й окремої дії не отримує.
- Тогл `hr-events.access-changes`, увімкнено; працює лише разом із `hr-events`. Для наказів, зареєстрованих раніше, задачі не створюються.

## Перевірка нового окладу (2026-12-22, БВ-3)

Кадровик і C&B бачать у запиті на зміну окладу, поки він чекає рішення, чи новий оклад у межах діапазону посади й чи вміститься він у бюджет ФОП
підрозділу. Перевірка лише попереджає (Q-207). Рішення про залежність модулів — [ADR-0033](../../../adr/0033-salary-check-hradmin-to-compensation.md).

- `GET /hr-requests/{id}/salary-check`: `range` (`within`, `below`, `above`, `unknown`), `budget` (`within`, `over`, `unknown`), `budgetMonth`,
  `budgetTestData`. Чисел немає. Перегляд пишеться в журнал доступу.
- Бачить той, хто вирішує чи виконує запит і має `hradmin.hr-event.pay` в області підрозділу. Ініціаторові й HRBP — 403.
- Діапазон — чинний на дату зміни; свій для підприємства раніше за загальний; межі включно.
- Бюджет — останній місяць, де є і бюджет, і нарахування: факт підрозділу + (новий оклад − поточний) × ставка. Інші підвищення, які ще не дійшли до
  нарахувань, не враховано. Немає даних чи підрозділ замалий — `unknown`.
- Тогл `hr-requests.salary-check`, увімкнено. Без `comp.salary` діапазон невідомий, без `comp.payroll` невідомий бюджет.

## Пошук у формі «Нова подія» (2026-12-22, Q-230)

- `GET /hr-events/people?search=` (від 3 символів, до 20) і `GET /hr-events/departments` — дозвіл `hradmin.hr-event.handle`, лише його область. Поля: ПІБ,
  підрозділ, посада, id трудових відносин. Окладу немає. Себе кадровик не знаходить (Q-80).
- Людину без чинного призначення кадровик з обмеженою областю не побачить. Для неї лишається введення ідентифікатора.

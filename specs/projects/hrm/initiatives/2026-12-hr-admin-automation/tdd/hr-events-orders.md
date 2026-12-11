---
type: tdd
title: HR Admin, зріз 3 — кадрові події (прийом, переведення, зміна окладу, звільнення) як журнал обробки наказу з кроками 1С → DocNet → копія 1С; входи з запитів HR і справ Onboarding, ручний адаптер «пакет + позначка», звірка з Org
project: hrm
status: draft
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: []
created: 2026-12-12
updated: 2026-12-12
---

# HR Admin, зріз 3: кадрові події й обробка наказів з 1С і DocNet — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-hr-events-orders.md`. PRD немає. Зріз лише
бекендовий: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI». Обсяг
розраховано на команду з двох людей і три PR приблизно по дню.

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
   одну кадрову подію `HE-000123` з кроками `prepare` → `onec` → `docnet` → `confirm`, виконавцем і терміном кроку.
   Подія відкривається сама:
   - погоджений запит HR на переведення чи зміну окладу — в тій самій транзакції, що й рішення;
   - справа адаптації з датою виходу — прийом;
   - справа звільнення (з будь-якого джерела: вручну, з ВТ, з запиту) — звільнення.

   Справи Onboarding потрапляють у журнал не пізніше ніж за 15 хвилин. Повтор джоби чи рішення не створює другої
   події. Кадровик може відкрити подію вручну для особи з Org.
2. **Жодного повторного погодження.** У події немає кроку «погодити». Погодження лишаються в запиті HR (ADR-0016) і в
   справі звільнення. Переведення, погоджене C&B, одразу йде в обробку.
3. **1С і DocNet без доступу (ADR-0008, ADR-0011).** На кроці `onec` кадровик вивантажує пакет наказу (`.xlsx` або
   `.json`, один чи до 200 подій разом) і позначає «внесено в 1С» з номером і датою наказу. На кроці `docnet` —
   пакет картки документа й «підписано в DocNet». Кожен експорт і кожна позначка пишуться в журнал обмінів. З
   адаптером `stub` (лише Local, CI, Testing) обидва кроки проходять самі.
4. **Підтвердження з копії 1С.** Після імпорту Org (`org.imported`) і щоночі крок `confirm` закривається сам, якщо
   копія показує зміну:
   - прийом — трудові відносини особи з датою початку = дата події;
   - переведення — місце роботи в цільовому підрозділі й на посаді з датою = дата події;
   - звільнення — `end_date` трудових відносин = останній день.

   Інша дата дає позначку «розбіжність» з кодом, без автоматичного закриття. Зміну окладу підтверджує кадровик.
5. **Зв'язок з джерелами.**
   - Подія переведення чи зміни окладу виконана — запит HR стає `done` (керівник отримує наявне повідомлення
     `hr-requests.done`).
   - Наказ про звільнення внесено в 1С — у справі звільнення з'являється «наказ оформлено», якщо його ще не було.
   - «Наказ оформлено», поставлений у справі, закриває крок `onec` події.
6. **Якість процесів (БВ-6).** `GET /hr-events/summary` дає плитки в області користувача: незавершені, прострочені кроки,
   бракує документів (прострочений `prepare`), чекає передачі в 1С (активний `onec`), розбіжності з 1С. Прострочений
   крок один раз повідомляє виконавця (або кадровиків підрозділу) листом і в застосунку й дає вхідну дію.
7. **Безпека.** У `hr_event` немає ПІБ і сум. Новий оклад є лише в пакеті для 1С, лише з `hradmin.hr-event.pay`, з
   записом у `audit.access_log` до видачі. Примітки зашифровані. Події outbox несуть лише id і коди. AI у зрізі немає.
8. **Тогли.** `hr-events` і п'ять дочірніх за замовчуванням вимкнені, у Local їх вмикає LocalSeeder. Вимкнено
   `hr-events` — ендпоінти 404, джоби нічого не роблять, запити й справи працюють як до зрізу (ручне «Виконано»,
   ручне «наказ оформлено»).
9. Усі перевірки попередніх зрізів у силі: області (чужий підрозділ — 404), `[Sensitive]`, аудит, граф модулів (нових
   ребер немає), `./build.sh verify`.

## Як зараз

Код на `main` станом на 2026-12-12 (`38bf5c4`).

- **Запити HR** (`Modules/HrAdmin`, TDD [manager-requests](../../2026-12-manager-cabinet/tdd/manager-requests.md)).
  - Види `transfer`, `salary_change`, `dismissal` (`HrAdminContracts.cs`, `HrRequestTypes`).
  - Форми зашифровані цілком: `TransferForm` (цільові підрозділ і посада, дата, `NewSalary`, `TemporaryUntil`),
    `SalaryChangeForm` (`NewSalary`, дата) — `Domain/RequestForms.cs:10-14`.
  - Погодження — один крок `IProcessEngine`.
  - Погоджений запит кадровик закриває вручну «Виконано» (`Application/RequestDecisions.cs:121`, `MarkDone`).
  - Звільнення одразу стає `done` і подією `hr-requests.dismissal-approved` створює справу в Onboarding
    (`RequestWorkflow.cs:207-215`, `Onboarding/Application/ExitFromRequest.cs:22`).
  - Тексти TDD запитів прямо кажуть: «`hr_event`, передача в 1С і DocNet, наказ — БВ-1–4 HR Admin… Поки що
    «Виконано» ставиться вручну» і «подія виконання стане входом для `hr_event`».
- **Прийом.**
  - Recruiting `hired` → Onboarding створює справу адаптації (`Onboarding/Application/Cases.cs:39-79`). У справі є
    `PersonId?`, `DepartmentId`, `StaffingUnitId?`, `PositionId?`, `StartDate?`.
  - Пункти шаблону «Внести фізособу й наказ у 1С», «Підписання в DocNet» — звичайні ручні задачі кадровика
    ([onboarding-plan](../../2026-12-onboarding-offboarding/tdd/onboarding-plan.md), шаблон preboarding).
  - Пакет особового листка для 1С і «Внесено в 1С» уже є в Candidate Portal
    ([candidate-questionnaire](../../2026-12-candidate-questionnaire/tdd/candidate-questionnaire.md), «Пакет для 1С»).
    Майбутній працівник — `org.person` з `source = hrm`.
- **Звільнення.**
  - `onboard.exit_case` з джерелами `manual`, `probation`, `hradmin` (`Domain/ExitEntities.cs:7-15`).
  - Ручні позначки `OrderAckAt` («наказ оформлено», вимагає категорію) і `SettlementAckAt` (`ExitEntities.cs:237-252`),
    ендпоінт `POST /offboarding/cases/{id}/order-ack`.
  - TDD [offboarding](../../2026-12-onboarding-offboarding/tdd/offboarding.md) відкладає «наказ, передача в 1С / DocNet» у
    `hradmin.hr_event`.
- **Processes** — однокроковий ручний рушій і BPMS на заглушці (ADR-0016). Кроків «внесено в 1С» немає.
- **Контроль даних** (зріз 1).
  - `control_task`, правила `maternity-return`, `demobilized-return` («оформити») — `Application/Control/ControlLogic.cs:87-110`.
  - Плитки зрізу 1 рахують лише свої задачі й прострочені запити.
- **Org.** Без запису в 1С (ADR-0008, етап 1). Для звірки є:
  - `IOrgDirectory.GetStaffingUnit`, `IOrgOverview.GetStaffing`;
  - `IEmployeeDirectory.GetEmployments(personId)` / `GetEmployment(id)` з `StartDate`, `EndDate`, підрозділом і посадою;
  - `IEmploymentFacts.GetHeldPositions`;
  - подія `org.imported` (`Org.Contracts/OrgContracts.cs:41`).
- **Граф** (`Tests/Hrm.ArchitectureTests/ModuleGraphRules.cs`):
  - HrAdmin → Org, Access, Files, Processes, Audit;
  - Onboarding → HrAdmin (подія й `IHrRequestNoticeDirectory`);
  - Notifications → HrAdmin;
  - HrAdmin → Onboarding заборонене (цикл), HrAdmin → Compensation — теж (ADR-0021).
- **Worker** — `hr-requests-sync` кожні 5 хв, `hr-requests-daily` о 07:00 (`Hosts/Hrm.Worker/RecurringJobsRegistrar.cs:41-48`).

Отже, погодження всіх чотирьох подій уже є. Не вистачає обробки наказу після погодження, портів 1С/DocNet і одного
журналу. Цей зріз будує саме це і нічого з наявного не дублює.

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Контроль бюджету ФОП і діапазону грейду в зміні окладу, маршрут «керівник → C&B → фін. директор» | БВ-3 | Бюджету ФОП немає (БВ-9 відкладено, Q-55, Q-82). Діапазони в Compensation, а ребро HrAdmin → Compensation суперечить ADR-0021. Маршрут — BPMS (Q-81). Окремий зріз з новим ADR (Q-207) |
| Перевірка вакансії/ШР як блокування | БВ-2 | Лише попередження `checks` (див. «Перевірки»). Блокувати без реального ШР з 1С ризиковано |
| Реальні адаптери `onec` (HTTP-сервіс/OData, ADR-0008 етап 2) і `docnet` | БВ-1–4 | Немає доступу й контракту (Q-11, Q-206). Імена зарезервовано, старт із ними падає |
| Збір даних і документів кандидата, ІТ-доступи, посадова інструкція, адаптація | БВ-1 | Уже є: Candidate Portal (анкета, пакет особового листка) і Onboarding |
| Розрахунок і обхідний лист | БВ-4 | Уже є в справі звільнення (`SettlementAckAt`, чек-лист). Подія бере лише наказ |
| Автозакриття пунктів шаблону адаптації «наказ у 1С», «DocNet» з події прийому | БВ-1 | У пунктів шаблону немає стабільного коду. Потрібна зміна шаблонів Onboarding (Q-209) |
| Надбавка, суміщення, відпустки, декрет, мобілізація як кадрові події | — | Немає в БВ-1–4. Каталог видів розширюється кодом без зміни схеми. Правила `maternity-return`, `demobilized-return` лишаються задачами контролю |
| Зміна доступів при переведенні | БВ-2 | Порту доступів немає (Q-71). Лишається ручним |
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
| «Наказ оформлено» за подією `hr-events.order-registered` | Onboarding (підписник) | Ребро Onboarding → HrAdmin уже є |
| Листи й повідомлення в застосунку | Notifications (підписник подій HR Admin) | Як у запитах і контролі |

Нових ребер графа немає. Новий архітектурний тест `Hr_event_ports_are_internal_to_hr_admin`: `IOneCWriter` і
`IDocNetGateway` не з'являються в жодній Contracts-збірці.

### Дані (схема `hradmin`, міграції `HrEvents` у PR 1 і `HrEventExchange` у PR 2)

| Таблиця | Ключове |
|---|---|
| `hr_event` | `id`; `number` (послідовність `hr_event_number_seq`, показ `HE-000123`); `kind` (`hire`, `transfer`, `salary_change`, `dismissal`); `origin` (`request`, `onboarding`, `offboarding`, `manual`); `source_ref` (`hradmin.hr_request:{id}`, `onboard.onboarding_case:{id}`, `onboard.exit_case:{id}`; null для ручних), частковий унікальний `(source_ref) where source_ref is not null`; `request_id?`; `person_id?` (для прийому до реєстрації особи — null); `employment_id?`; `department_id` (область: поточний підрозділ, для прийому — цільовий); `target_department_id?`, `target_position_id?`, `staffing_unit_id?`; `effective_date`; `temporary_until?`; `status` (`open`, `in_progress`, `awaiting_confirmation`, `done`, `cancelled`); `current_step?`; `handler_user_id?`; `checks text[]` (коди попереджень); `mismatch_code?` (`date_differs`, `position_differs`, `not_found_after_days`); `source_state` (`active`, `cancelled`, `missing`), `source_synced_at?`; `note` (`[Sensitive]`, шифр, контекст `hradmin.hr_event:{id}:note`); `cancel_reason` (`[Sensitive]`, шифр); `created_by?`, `created_at`, `updated_at`, `done_at?`, `cancelled_at?`, `purged_at?`, `xmin`. Індекси `(status, department_id)`, `(handler_user_id, status)`, `(kind, effective_date)` |
| `hr_event_step` | `id`, `event_id`, `code` (`prepare`, `onec`, `docnet`, `confirm`), `seq`, `status` (`pending`, `active`, `done`, `skipped`, `waiting_adapter`, `failed`), `activated_at?`, `due_on?`, `done_at?`, `done_by?`, `done_origin?` (`manual`, `adapter`, `reconcile`, `source`), `reference?` (номер наказу чи документа DocNet, до 64 символів, без ПІБ — валідатор відхиляє кирилицю поза «№», «к», «-»), `reference_date?`, `external_ref?` (id в 1С/DocNet), `note` (`[Sensitive]`, шифр, контекст `…:step:{code}:note`), `skip_reason` (`[Sensitive]`, шифр), `overdue_notified_on?`, `xmin`. Унікальний `(event_id, code)` |
| `hr_event_log` | `id`, `event_id`, `at`, `by?`, `kind` (`created`, `claimed`, `step_done`, `step_skipped`, `step_reopened`, `adapter_submitted`, `adapter_failed`, `reconciled`, `mismatch`, `source_changed`, `cancelled`, `done`, `purged`), `step?`, `data jsonb` (лише коди, дати й id) |
| `hr_event_exchange` (PR 2) | Журнал обмінів (ADR-0011): `id`, `event_id?` (null для пакетного експорту), `event_ids uuid[]`, `system` (`onec`, `docnet`), `adapter` (`manual`, `stub`, `onec`, `docnet`), `operation` (`export`, `submit`, `poll`, `mark`), `format?` (`xlsx`, `json`), `status` (`ok`, `failed`), `error_code?`, `external_ref?`, `by?`, `at` |

Імен і сум у таблицях немає. Список і картка беруть ПІБ і посаду з `IEmployeeDirectory.GetCards`. Для прийому без
`person_id` ім'я дає стрічка Onboarding наживо (`IHrEventSourceFeed.GetDisplayNames`), без збереження.

### Каталог видів і кроків (код + Settings)

| `kind` | Кроки за замовчуванням | Звідки | `confirm` |
|---|---|---|---|
| `hire` | `prepare`, `onec`, `docnet`, `confirm` | справа адаптації з `StartDate`; вручну | відносини особи з `StartDate` = дата |
| `transfer` | `prepare`, `onec`, `docnet`, `confirm` | погоджений запит `transfer`; вручну | місце в `target_department_id` (і `target_position_id`, якщо вказано) з `StartDate` = дата |
| `salary_change` | `prepare`, `onec`, `docnet`, `confirm` (лише вручну) | погоджений запит `salary_change`; вручну | кадровик. Окладів HR Admin не читає (ADR-0021) |
| `dismissal` | `prepare`, `onec`, `docnet`, `confirm` | справа звільнення (будь-яке джерело); вручну | `EndDate` трудових відносин = останній день |

Що означають кроки:

- `prepare` — «дані й документи перевірено». Кадровик дивиться анкету й справу за посиланням і позначає крок.
- `onec` — «наказ внесено в 1С» з номером і датою.
- `docnet` — «підписано в DocNet».
- `confirm` — «зміна видна в копії 1С».

Кроки йдуть послідовно; активний один. `docnet` можна пропустити з причиною (накази, що не йдуть через DocNet). Види,
для яких `docnet` стоїть за замовчуванням, задає Settings `hr-events.docnet-kinds` (усі чотири — «припущення —
підтвердити», Q-205). Порядок «1С → DocNet» узято з БВ-2 («1С → наказ»).

### Входи

1. **Запит HR (PR 1).** У `RequestWorkflow` після рішення `approved` для `transfer` і `salary_change` подія
   відкривається в тій самій транзакції, якщо ввімкнено `hr-events` і `hr-events.requests`. Запит отримує
   `fulfilment = hr_event`, а «Виконано» на ньому повертає 409 `use_hr_event`. Подія `done` ставить запиту `done` у
   тій самій транзакції (`MarkDone(system)`, примітка «виконано кадровою подією HE-…», подія `hr-requests.done`).
   Скасування погодженого запиту скасовує подію (якщо крок `onec` ще не виконано, інакше 409 `hr_event_registered`).

   Наздоганяння (тогл увімкнули пізніше): `hr-events-sync` відкриває події для погоджених, ще не виконаних запитів.
   Карта запиту отримує поле `hrEvent { id, number, status, currentStep }`. Керівник бачить його в межах прав на запит.
2. **Стрічка Onboarding (PR 3).** Контракт у `HrAdmin.Contracts`:

   ```
   public interface IHrEventSourceFeed           // реалізує Onboarding
   {
       Task<HrEventSourcePage> ListActive(string kind, Guid? afterCaseId, int take, CancellationToken ct = default);
       Task<IReadOnlyList<HrEventSourceState>> Get(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default);
       Task<IReadOnlyDictionary<string, string>> GetDisplayNames(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default);
   }
   HrEventSourceState(string SourceRef, string Kind, bool Active, Guid? PersonId, Guid? EmploymentId, Guid DepartmentId,
       Guid? StaffingUnitId, Guid? PositionId, DateOnly? EffectiveDate, Guid? RequestId, bool OrderAcknowledged)
   ```

   - **Що віддає.** `hire` — справи адаптації `preboarding` / `probation` з `StartDate`. `dismissal` — справи
     звільнення `in_progress` / `separated`. Обидва — лише з датою не раніше `today − hr-events.sync-lookback-days`
     (90). Без ПІБ, причин, оцінок; `GetDisplayNames` — лише для показу в списку.
   - **Обробка (`hr-events-sync`, кожні 15 хв, тогл `hr-events.onboarding`).** Нові справи стають подіями (upsert за
     `source_ref`). Для відкритих подій стрічка оновлює `person_id`, дату, підрозділ, посаду.
     - Зміна дати після виконаного `onec` дає `mismatch_code = date_differs` і лог `source_changed`: наказ треба
       змінити, сама подія цього не робить.
     - Справу скасовано — подію скасовано, якщо `onec` ще не виконано. Інакше `source_state = cancelled` і вхідна
       дія «скасуйте наказ у 1С».
     - `OrderAcknowledged = true` закриває крок `onec` з `done_origin = source`, якщо він ще не виконаний.
   - **Якщо Onboarding вимкнено.** DI не знаходить реалізації або тогли Onboarding вимкнені: фаза нічого не робить, і
     це видно в `check_run` (`job = hr-events-sync`).
3. **Вручну (PR 1).** `createHrEvent`: вид, `personId` (обов'язково, особа з Org), `employmentId` (для переведення,
   зміни окладу, звільнення), дата, для переведення — цільові підрозділ і посада, примітка.
   - Якщо для тієї ж особи й виду є відкрита подія з датою ±30 днів — 409 `hr_event_duplicate`; з `force = true`
     подію можна створити.
   - Область — підрозділ трудових відносин (для прийому — цільовий).

### Перевірки (`checks`, попередження, PR 1)

Рахуються при відкритті й при кожному оновленні з джерела. Нічого не блокують і показуються в картці й списку.

- `staffing_unit_missing` — для прийому чи переведення немає штатної одиниці.
- `staffing_unit_occupied` — одиниця зайнята на дату (`IOrgOverview.GetStaffing`).
- `position_not_in_department` — цільова посада не має одиниць у цільовому підрозділі.
- `person_not_registered` — прийом без особи в Org.
- `employment_ended` — трудові відносини вже закінчилися.
- `effective_date_past` — дата раніше за сьогодні більш ніж на `hr-requests.backdate-days`.

### Кроки й обробка (PR 1 — вручну, PR 2 — адаптери)

- **Хто виконує.** `claimHrEvent` робить користувача виконавцем події. Без виконавця кроки видно всім з
  `hradmin.hr-event.handle` в області.
- **Ручне виконання.** `completeHrEventStep` закриває активний крок.
  - `onec` вимагає `reference` і `referenceDate` (номер і дата наказу), `docnet` — `reference`.
  - `confirm` вручну вимагає примітку, якщо звірка не знайшла зміну.
- **Пропуск і відкат.** `skipHrEventStep` пропускає `docnet` (лише його) з причиною. `reopenHrEventStep` повертає
  останній виконаний крок, поки подія не `done`. `onec` повернути не можна, якщо на нього вже зреагувало джерело:
  справа звільнення вже має «наказ оформлено» з цієї події — 409 `order_already_propagated`.
- **Статуси.** Після `onec` — `in_progress` → … → `awaiting_confirmation` (активний `confirm`) → `done`.
  `cancelHrEvent` (лише `origin = manual`, з причиною) → `cancelled`.
- **Терміни кроків.** Settings `hr-events.sla-days` = `{"prepare":2,"onec":3,"docnet":3,"confirm":14}` у робочих днях
  від активації кроку. Для `confirm` — від `max(активація, дата події)`. Прострочений `confirm` дає `mismatch_code =
  not_found_after_days`.
- **Оптимістична конкуренція.** Тіла дій мають `version` (`xmin`): 409 `version_conflict`.

### Порти 1С і DocNet (PR 2, ADR-0025)

Внутрішні інтерфейси `HrAdmin/Application/HrEvents/Exchange.cs`:

```
internal interface IOneCWriter
{
    string Name { get; }                                   // manual, stub, onec
    Task<ExchangeResult> Submit(HrOrderPackage package, CancellationToken ct);
    Task<ExchangeResult> Poll(string externalRef, CancellationToken ct);
}
internal interface IDocNetGateway { /* те саме: manual, stub, docnet */ }
ExchangeResult(string Status /* manual_required, accepted, registered, rejected, failed */, string? ExternalRef,
               string? Reference, DateOnly? ReferenceDate, string? ErrorCode)
```

- **Як вибирається адаптер.** `HrAdmin:HrEvents:OneCAdapter` і `DocNetAdapter` (`manual` за замовчуванням), тогли
  `hr-events.onec` і `hr-events.docnet`. Коли тогл вимкнено, завжди працює `manual`.
- **`manual`.** `Submit` повертає `manual_required`. Крок чекає ручної позначки, пакет вивантажує кадровик.
- **`stub`.** `Submit` → `accepted` з `STUB-{number}`, перший `Poll` → `registered` з номером `{number}-к` і датою
  сьогодні. Реєструється лише з `HrAdmin:HrEvents:AllowStub=true` (є в `appsettings.Local.json` і тестовому хості).
  `HrEventAdapterStartupCheck` не дає хосту стартувати з ним поза Local, CI, Testing (логіка
  `MilitaryAdapterStartupCheck`).
- **`onec`, `docnet`.** Імена приймаються конфігурацією, але реалізації немає: старт падає з текстом «адаптер ще не
  реалізовано».
- **Цикл.** Коли крок `onec`/`docnet` стає активним і адаптер не `manual`, `hr-events-sync` викликає `Submit`
  (крок → `waiting_adapter`), далі `Poll` до `registered` (крок `done`, `done_origin = adapter`) або `rejected` /
  `failed`. Після `hr-events.adapter-max-attempts` (5) крок стає `failed` з вхідною дією кадровику. Кадровик завжди
  може закрити крок вручну (запасний шлях ADR-0011).
- **Журнал.** Кожен `Submit`/`Poll`/експорт/позначка — рядок `hr_event_exchange`.

**Пакет наказу** (`HrOrderPackage`, той самий DTO для файлу й адаптерів). Поля:

- `number`, `kind`, дата;
- особа: `ext_ref`, `source` і ПІБ з Org (для прийому без особи — ПІБ зі стрічки й `person_registered = false`);
- поточні й цільові підрозділ, посада, штатна одиниця (`ext_ref`), `temporary_until`;
- для звільнення — останній день (причини й підстави немає: вони лише в Onboarding, Q-206);
- `new_salary` — лише для `transfer` / `salary_change` і лише з `hradmin.hr-event.pay`. Інакше колонки немає й
  `salary_hidden = true`. Сума розшифровується з форми запиту в момент експорту.

Формат колонок — наш, з назвами, близькими до реквізитів наказів ЗУП («припущення — підтвердити», Q-206). Пакетний
експорт — до 200 подій з активним кроком, один `.xlsx` (ClosedXML) або `.json`.

### Звірка з копією 1С (PR 2)

Обробник `OrgImported` і фаза `hr-events-sync` (тогл `hr-events.reconcile`) проходять події з активним `confirm`
(keyset, сторінки по 200):

- `hire` — `IEmployeeDirectory.GetEmployments(person_id)`: є відносини з `StartDate == effective_date` (і в підрозділі
  події, якщо він відомий). Інша дата в межах 60 днів — `date_differs`.
- `transfer` — `IEmploymentFacts.GetHeldPositions([person_id])`: місце з `DepartmentId == target_department_id` (і
  `PositionId == target_position_id`, якщо вказано) і `StartDate == effective_date`. Інша посада — `position_differs`.
- `dismissal` — `GetEmployment(employment_id).EndDate == effective_date`. Інша дата — `date_differs`.

Збіг — крок `done` з `done_origin = reconcile`, подія `done`. Розбіжність — `mismatch_code` і подія
`hr-events.mismatch` (раз на код). Розбіжність знімається наступною звіркою або ручним `confirm` з приміткою.

### Події, вхідні й повідомлення

Події (`HrAdmin.Contracts`, лише id, коди й дати):

| Подія | Коли | Хто слухає |
|---|---|---|
| `hr-events.opened(EventId, Kind, DepartmentId)` | подію відкрито | Notifications: кадровикам області (`hradmin.hr-event.handle`), in-app; email — дайджестом не робимо |
| `hr-events.step-overdue(EventId, Step, DepartmentId, HandlerUserId?)` | крок прострочено (раз на крок і день активації) | Notifications: виконавцю або кадровикам області, email + in-app |
| `hr-events.mismatch(EventId, Code, DepartmentId, HandlerUserId?)` | розбіжність з копією | Notifications: як вище |
| `hr-events.order-registered(EventId, Kind, SourceRef?, ReferenceDate)` | крок `onec` виконано | Onboarding: для `onboard.exit_case:{id}` — `AckOrderFromHrEvent` |
| `hr-events.purged(EventId)` | ретенція | Notifications: видалити inbox події |

- **Тексти повідомлень.** Беруться через `IHrEventNoticeDirectory.Get(eventId)`: номер, назва виду, назва кроку,
  підрозділ, термін. Без ПІБ працівника, сум і приміток, як у запитах HR. Шаблони `hr-events.*` (email, in-app)
  сідить міграція Notifications.
- **Onboarding.** Новий метод `ExitCase.AckOrderFromHrEvent(eventId, now)` ідемпотентний: якщо `OrderAckAt` уже є —
  нічого. Якщо немає категорії звільнення, позначку не ставить. Тоді пише в історію справи «наказ зареєстровано
  (HE-…), вкажіть категорію» і дає наявну вхідну дію кадровика `offboarding.hr-attention`. Обробник пише у свій
  DbContext — inbox у тій самій транзакції.
- **Вхідні** (`HrAdminActionSource`, вид `hradmin.hr-event`):
  - активні кроки, де я виконавець;
  - активні кроки подій без виконавця в моїй області з `handle`;
  - `failed`-кроки адаптера, розбіжності, «скасуйте наказ у 1С».

### Права й ролі (міграція Access `HrEventGrants`, «припущення — підтвердити», Q-204)

| Дозвіл | Ролі | Що дає |
|---|---|---|
| `hradmin.hr-event.read` | `hr_admin`, `hrbp`, `cnb` | Журнал, картка, історія, плитки в області |
| `hradmin.hr-event.handle` | `hr_admin` | Створення вручну, взяти, кроки, пропуск, відкат, скасування, пакети, «Оновити зараз», журнал обмінів |
| `hradmin.hr-event.pay` | `hr_admin`, `cnb` | Новий оклад у пакеті для 1С і в картці (`newSalary`); кожен показ — `audit.access_log` |

- **Області.** Усі дозволи — з областю (`IDataScope`): чужа подія — 404.
- **Переведення.** Подія видна в областях і поточного, і цільового підрозділу.
- **Керівник.** Не отримує доступу до журналу. Стан події бачить у своєму запиті (поле `hrEvent`).

### Тогли й налаштування (ADR-0006)

| Тогл | Що вмикає |
|---|---|
| `hr-events` | Журнал, ендпоінти `/hr-events`, ручні події, кроки, пакети, джоби. Вимкнено — 404, джоби порожні, запити й справи працюють як раніше |
| `hr-events.requests` | Подію з погодженого запиту `transfer` / `salary_change` і `fulfilment = hr_event` |
| `hr-events.onboarding` | Фазу стрічки Onboarding (прийом і звільнення) і реакцію Onboarding на `order-registered` |
| `hr-events.onec` | Адаптер 1С з конфігурації замість ручного (етап 2 ADR-0008; зараз має сенс лише зі `stub`) |
| `hr-events.docnet` | Адаптер DocNet з конфігурації замість ручного |
| `hr-events.reconcile` | Автоматичне закриття `confirm` звіркою з Org і розбіжності |

Кожен `FeatureDefinition` має ticket «—», назву й призначення. `IFeatureGuard` не дає ввімкнути `hr-events.onec`
чи `hr-events.docnet`, коли адаптер `onec`/`docnet` не зареєстровано.

Settings:

| Ключ | За замовчуванням |
|---|---|
| `hr-events.sla-days` | `{"prepare":2,"onec":3,"docnet":3,"confirm":14}` |
| `hr-events.docnet-kinds` | `["hire","transfer","salary_change","dismissal"]` |
| `hr-events.sync-lookback-days` | `90` |
| `hr-events.adapter-max-attempts` | `5` |
| `hr-events.batch-max` | `200` |
| `hr-events.retention-days` | `1095` (Q-208) |

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Розклад | Тогл | Що робить |
|---|---|---|---|
| `hr-events-sync` | `*/15 * * * *` | `hr-events` + дочірні фази | Фази: запити без подій → стрічка Onboarding → адаптери (`Submit`/`Poll`) → звірка. Кожна подія у власному DI-scope (як `HrRequestJobs`), keyset-сторінки, `check_run` |
| `hr-events-daily` | `0 7 * * *` | `hr-events` | Прострочені кроки (подія раз на крок), прострочені `confirm` → `not_found_after_days`, ретенція |
| обробник `OrgImported` | подія | `hr-events.reconcile` | Звірка одразу після імпорту |

Усі фази ідемпотентні: upsert за `source_ref`, `(event_id, code)`, позначки `overdue_notified_on`.

### Ретенція (припущення — підтвердити, Q-208)

Події `done` чи `cancelled`, старші за `hr-events.retention-days` (3 роки), знеособлюються:

- примітки, причини скасування й пропуску стираються, `person_id`/`employment_id` лишаються;
- журнал обмінів і лог лишаються без змін (у них немає ПД);
- подія `hr-events.purged`.

Номер і дати наказу лишаються: це не ПД.

### Ендпоінти й назви OpenAPI (`/api/v1/hr-events`, тег `HrEvents`)

Група має `.RequireFeature("hr-events")`. Кожен ендпоінт — `.RequirePermission(...)`.

| Метод і шлях | `operationId` | Дозвіл | PR |
|---|---|---|---|
| `GET /hr-events/summary` | `getHrEventsSummary` | `read` | 1 |
| `GET /hr-events?kind&status&step&departmentId&overdue&mismatch&mine&cursor&limit` | `listHrEvents` | `read` | 1 |
| `GET /hr-events/{id}` (кроки, перевірки, історія; `newSalary` лише з `pay` + журнал доступу) | `getHrEvent` | `read` | 1 |
| `POST /hr-events` (`Idempotency-Key` обов'язковий, ADR-0019) | `createHrEvent` | `handle` | 1 |
| `POST /hr-events/{id}/claim` `{version}` | `claimHrEvent` | `handle` | 1 |
| `POST /hr-events/{id}/steps/{code}/complete` `{version, reference?, referenceDate?, note?}` | `completeHrEventStep` | `handle` | 1 |
| `POST /hr-events/{id}/steps/{code}/skip` `{version, reason}` | `skipHrEventStep` | `handle` | 1 |
| `POST /hr-events/{id}/steps/{code}/reopen` `{version}` | `reopenHrEventStep` | `handle` | 1 |
| `POST /hr-events/{id}/cancel` `{version, reason}` | `cancelHrEvent` | `handle` | 1 |
| `GET /hr-events/{id}/package?system=onec\|docnet&format=xlsx\|json` | `exportHrEventPackage` | `handle` | 2 |
| `GET /hr-events/packages?system&format&kind&departmentId` | `exportHrEventPackages` | `handle` | 2 |
| `GET /hr-events/{id}/exchanges` | `listHrEventExchanges` | `handle` | 2 |
| `POST /hr-events/{id}/steps/{code}/retry` `{version}` | `retryHrEventStep` | `handle` | 2 |
| `POST /hr-events/sync` («Оновити зараз», раз на 60 с) | `runHrEventsSync` | `handle` | 3 |

Коди помилок:

- 422 — `validation`, `reference_required`, `reason_required`, `note_required`.
- 409 — `version_conflict`, `invalid_step`, `hr_event_duplicate`, `hr_event_closed`, `order_already_propagated`,
  `not_manual_origin`.
- 404 — поза областю й при вимкненому тоглі.

У запитах HR:

- `getHrRequest` отримує `hrEvent`;
- `completeHrRequest` повертає 409 `use_hr_event` для `fulfilment = hr_event`.

Onboarding: `ExitCaseDto.orderAck` отримує `fromHrEventNumber?`.

### Безпека й персональні дані (SDR-0001)

- **Що не зберігаємо в журналі.** ПІБ, сум, причин звільнення й коментарів запиту. `[Sensitive]` + `IFieldProtector` з
  контекстом запису — на примітках і причинах. `reference` валідується (номер, без тексту).
- **Журнал доступу.** `IAccessLog.Write` іде **до** видачі даних, при кожному:
  - експорті пакета (одиночному й пакетному: id подій, система, формат, чи був оклад);
  - показі `newSalary` у картці.

  Без запису в журнал дані не віддаються (збій журналу → 503).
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

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **БВ-1–4 «погоджується один раз».** Погодження лишаються там, де вже є. Подія лише обробляє наказ.
- **БВ-2 «перевірка вакансії/ШР».** Лише попередження. **БВ-2 «зміна доступів»** — поза зрізом.
- **БВ-3.** Без контролю бюджету й діапазону (Q-207).
- **RFC, розділ 2 («анкету перевірено → кадрова подія "прийом"»).** Подію прийому відкриває справа адаптації з датою
  виходу, бо дата й штатна одиниця живуть там. Анкета лишається своїм пакетом особового листка в Candidate Portal.
- **RFC, розділ 6.** `IOneCWriter` і `IDocNetGateway` — у HR Admin, не в `integ` (ADR-0025).
- **Запити HR.** «Виконано» для `transfer` / `salary_change` з увімкненими тоглами ставить подія, не кадровик.
- **Offboarding.** «Наказ оформлено» може поставити подія.

## Розподіл на PR

1. **PR 1 — журнал і ручна обробка (≈1 день).**
   - Міграція `HrEvents` (`hr_event`, `hr_event_step`, `hr_event_log`, послідовність).
   - Домен і кроки, перевірки, ендпоінти PR 1, вхід із запитів HR (`fulfilment = hr_event`, `hrEvent` у картці, 409
     `use_hr_event`).
   - Тогли `hr-events`, `hr-events.requests`, Settings, Access `HrEventGrants`, події `opened`, `step-overdue`,
     шаблони Notifications, вхідні, `hr-events-daily`, LocalSeeder.
2. **PR 2 — 1С, DocNet і звірка (≈1 день).**
   - Міграція `HrEventExchange`.
   - Порти, адаптери `manual` і `stub`, перевірка старту, `IFeatureGuard`.
   - Пакети `.xlsx`/`.json` з журналом доступу, `retry`, журнал обмінів.
   - Звірка (`OrgImported` + фаза джоби), `mismatch`, тогли `hr-events.onec`, `hr-events.docnet`, `hr-events.reconcile`,
     `hr-events-sync` (фази адаптерів і звірки).
3. **PR 3 — Onboarding (≈1 день).**
   - `IHrEventSourceFeed` у Contracts і реалізація в Onboarding.
   - Фаза стрічки, скасування й зміни дат, `order-registered` → `AckOrderFromHrEvent`, `OrderAcknowledged` → крок `onec`.
   - Тогл `hr-events.onboarding`, `runHrEventsSync`, `GetDisplayNames`, ретенція й `purged`.

Кожен PR оновлює `openapi/hrm.json` і розділ «Зміни API для фронтенду» цього TDD.

## Розгортання і відкат

- **Міграції лише додають.** Нові таблиці, послідовність, тогли й Settings (`on conflict do nothing`), гранти Access,
  шаблони Notifications, значення `hr_event` у переліку `fulfilment` запитів. Нових схем і ролей БД немає.
- **Порядок увімкнення в середовищі.**
  1. `hr-events`, потім `hr-events.requests` → перевірити на одному погодженому запиті.
  2. `hr-events.onboarding` — стрічка підтягне справи за 90 днів.
  3. `hr-events.reconcile` — після першого імпорту Org.
  4. `hr-events.onec` і `hr-events.docnet` поза Local не вмикаються, доки немає реального адаптера.
- **Відкат тоглом.**
  - Вимкнути `hr-events` → API 404, джоби порожні.
  - Запити з `fulfilment = hr_event` знову закриваються вручну: перевірка `use_hr_event` діє лише з увімкненим
    `hr-events.requests`.
  - Справи звільнення працюють з ручним «наказ оформлено».
  - Дані подій лишаються.
- **Відкат коду.** `Down` міграцій видаляє таблиці (лише Local/CI). На predprod — лише тоглом.

## Перевірка

Модульні (`Hrm.UnitTests`):

- Каталог кроків за видом і `docnet-kinds`.
- Переходи статусів і заборонені переходи.
- Обчислення термінів у робочих днях.
- Правила перевірок (`checks`).
- Правила звірки для трьох видів (збіг, `date_differs`, `position_differs`).
- Валідатор `reference`.
- Мапінг пакета з окладом і без (`salary_hidden`).

Архітектурні:

- граф без нових ребер;
- `Hr_event_ports_are_internal_to_hr_admin`;
- кожен ендпоінт `/hr-events` має `RequirePermission` і `RequireFeature`;
- події `hr-events.*` без полів типу string, крім кодів (наявний тест подій без ПД).

Інтеграційні (`Hrm.IntegrationTests`, Testcontainers PostgreSQL):

1. `Approved_transfer_request_opens_one_hr_event_in_same_transaction` (повтор рішення — одна подія).
2. `Hr_event_done_marks_request_done_and_raises_request_done`.
3. `Request_with_hr_event_cannot_be_completed_manually` (409 `use_hr_event`; вимкнений `hr-events.requests` — ручне
   «Виконано» працює).
4. `Sync_backfills_approved_requests_when_toggle_enabled_later`.
5. `Manual_hr_event_requires_idempotency_key_and_replays_same_response` (ADR-0019) і `Duplicate_open_event_returns_409_unless_force`.
6. `Steps_run_in_order_onec_requires_reference_docnet_can_be_skipped_with_reason`.
7. `Foreign_department_event_is_404_and_transfer_is_visible_in_target_scope`.
8. `Checks_flag_occupied_staffing_unit_and_missing_person`.
9. `Overdue_step_raises_event_once_and_appears_in_inbox`.
10. `Feature_off_returns_404_and_jobs_do_nothing`.
11. `Package_export_writes_access_log_before_data_and_hides_salary_without_pay_permission`.
12. `Package_export_fails_with_503_when_access_log_unavailable`.
13. `Batch_package_exports_only_events_with_active_step_in_scope_and_respects_batch_max`.
14. `Stub_adapter_registers_order_and_logs_exchange`; `Stub_adapter_is_rejected_outside_local_ci_testing` (старт хоста).
15. `Adapter_failures_after_max_attempts_mark_step_failed_and_manual_completion_still_works`.
16. `Reconcile_closes_confirm_for_hire_transfer_dismissal_after_org_import`.
17. `Reconcile_flags_date_mismatch_and_does_not_close`; `Salary_change_confirm_is_manual_only`.
18. `Onboarding_feed_opens_hire_and_dismissal_events_idempotently` (дві джоби поспіль — одна подія).
19. `Cancelled_exit_case_cancels_event_before_onec_and_flags_after`.
20. `Order_registered_sets_exit_case_order_ack_once`; `Exit_case_order_ack_closes_onec_step_from_source`.
21. `Order_ack_not_set_without_reason_category_and_hr_attention_raised`.
22. `Feed_disabled_when_onboarding_toggles_off_records_check_run`.
23. `Retention_wipes_notes_and_raises_purged`.
24. `Notification_texts_for_hr_events_contain_no_person_name_or_salary`.

Наскрізний сценарій у Local (браузер чи HTTP-файл):

1. Керівник подає переведення, C&B погоджує → подія `HE-…` у кадровика.
2. Кадровик вивантажує пакет, позначає «внесено в 1С» і «підписано в DocNet».
3. Імпорт Org з новим місцем → подія `done`, запит `done`, керівник отримує лист.

Другий сценарій: справа звільнення → подія через ≤15 хв → `stub` проводить 1С і DocNet → у справі «наказ оформлено».

## Критерії приймання

1. Погоджений запит переведення чи зміни окладу з увімкненими тоглами має рівно одну подію. Подія `done` закриває
   запит. Ручне «Виконано» на ньому — 409.
2. Кожна активна справа адаптації з датою виходу й кожна справа звільнення за останні 90 днів має рівно одну подію
   не пізніше ніж за 15 хвилин. Скасування справи скасовує подію до наказу й позначає після.
3. Крок `onec` не закривається без номера й дати наказу. `docnet` пропускається лише з причиною. Порядок кроків не
   порушується.
4. Пакет для 1С вивантажується одиночно й до 200 подій. Кожен експорт — рядок у журналі обмінів і в
   `audit.access_log`. Оклад є лише з `hradmin.hr-event.pay`.
5. Після імпорту Org з відповідною зміною крок `confirm` прийому, переведення й звільнення закривається сам.
   Розбіжність дат дає `mismatch` і повідомлення, а не закриття.
6. Наказ про звільнення, внесений через подію, ставить «наказ оформлено» в справі. Позначка в справі закриває `onec`
   події. Подвійної позначки немає.
7. Плитки `summary` збігаються з даними списку в тій самій області.
8. Прострочений крок дає одне повідомлення й вхідну дію. Тексти без ПІБ і сум.
9. Адаптер `stub` поза Local, CI, Testing не дає хосту стартувати. `onec`/`docnet` — теж, доки не реалізовані.
10. Вимкнений `hr-events` — 404 і поведінка запитів і справ як до зрізу. Граф модулів незмінний. `./build.sh verify`
    зелений.

## Ризики й відкриті питання

Технічні ризики:

- **Розбіжні позначки «наказ».** Подія й справа звільнення можуть розійтися на час до 15 хвилин. Закривають стрічка й
  ідемпотентний обробник; тести 20–21.
- **Неточна звірка.** Звірка спирається на дати з імпорту Org. Якщо 1С датує наказ інакше (дата підписання проти
  дати набрання чинності), буде багато `date_differs` (Q-205). Тому розбіжність не блокує, а ручний `confirm` можливий.
- **Прийом без особи.** Подія прийому без `person_id` не звіряється, доки синхронізація не зв'яже майбутнього
  працівника з 1С (blind index). Лишається ручний `confirm`.

Відкриті питання (додано в [open-questions.md](../../../open-questions.md#кадрові-події)):

- **Q-204** — ролі й права: хто веде події, хто бачить журнал, хто бачить оклад у пакеті.
- **Q-205** — кроки й порядок за видами: чи всі накази йдуть через DocNet, 1С до чи після DocNet, SLA, яка дата
  звіряється.
- **Q-206** — формат пакета наказу для 1С і картки DocNet, реквізити, причина звільнення в наказі. Пов'язане з Q-11.
- **Q-207** — контроль бюджету й діапазону та маршрут зміни окладу (БВ-3): джерело бюджету, хто погоджує, де
  перевірка (Compensation).
- **Q-208** — ретенція кадрових подій і приміток.
- **Q-209** — чи закривати пункти адаптації «наказ у 1С» і «DocNet» з події прийому (потрібні коди пунктів шаблону).

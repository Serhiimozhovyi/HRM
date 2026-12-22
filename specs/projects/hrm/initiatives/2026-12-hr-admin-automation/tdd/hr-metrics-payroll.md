---
type: tdd
title: HR Admin, зріз 2 — HR-метрики з розрізами й правилами розрахунку над щомісячними знімками, чотири алерти на пороги; зарплатні діапазони, знімок і статистика окладів (модулі Reports і Compensation)
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/31, https://github.com/Serhiimozhovyi/HRM/pull/32]
created: 2026-12-11
updated: 2026-12-11
---

# HR Admin, зріз 2: HR-метрики, правила розрахунку, алерти й оклади — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-hr-metrics-payroll.md`. PRD немає. Зріз лише
бекендовий: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI». Обсяг
розраховано на команду з двох людей і два PR. Що змінилося після рев'ю дизайну — у розділі
[«Зміни після рев'ю дизайну»](#зміни-після-ревю-дизайну).

Вимоги взято з [BRD кадрової автоматизації](../brd.md) і [прототипу](../assets/mockup/index.html), екран 05 «HR-метрики
й алерти» і частина екрана 04 (діапазони):

- **БВ-12**: метрики з розрізами — чисельність і FTE, укомплектованість за штатним розписом, вакансії, плинність
  (загальна, добровільна, недобровільна) і причини, відсутності, військовий облік, оклад за посадою;
- **БВ-13**: формули укомплектованості й плинності;
- **БВ-14**: алерти — укомплектованість критичної функції < 85 %, рання плинність вище порогу, плинність підрозділу
  вища за середню, працівники нижче мінімуму діапазону.

Бюджет ФОП, нарахування й контроль ФОП (БВ-9), решта алертів БВ-14 і AI-аналіз відкладено (див. «Не цілі»).

Рішення, на які спираємося: ADR-0006, ADR-0008, ADR-0010, ADR-0011, ADR-0017, ADR-0019,
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Нові:

- [ADR-0021](../../../adr/0021-compensation-module-payroll-data.md): дані оплати праці — модуль Compensation (`comp`);
- [ADR-0022](../../../adr/0022-hr-metrics-monthly-snapshots-in-reports.md): метрики — модуль Reports над щомісячними
  знімками в `reports`, заповненими через контракти.

Цей зріз продовжує [зріз 1](hr-deadlines-military.md). Власник продукту 2026-12-10: «розробляй на моках, питання
виписуй окремо». Доступу до 1С немає. Діапазони приходять з файлу C&B або з детермінованої заглушки з вигаданими даними
(лише Local, CI, Testing). Справжніх сум і осіб у репозиторії, тестах і сідах немає.

## Мета і критерій успіху

1. **Метрики (БВ-12, БВ-13).** HR, HRBP і керівник у межах своєї області отримують через API метрики з розділу
   «Визначення метрик»: період (`month`, `quarter`, `year`), розріз, фільтри, формулу для іконки «i», давність даних.
   Відповідь на рік за підприємство з 10 тис. працівників — ≤ 500 мс (p95 на CI-стенді, вигадані дані, 3 роки).
2. **Історія стабільна й повна.** Після закриття місяця заморожено те, чого Org не відновить: прив'язку штатних
   одиниць, дерево підрозділів, атрибути посад і підприємств, FTE й штатну одиницю відносин, оклади, військові
   лічильники. Датовані факти (прийом, звільнення, вид звільнення, відсутності) перераховуються щоночі для всіх
   збережених місяців, тож пізні виправлення 1С не губляться. Історію до ввімкнення позначено `approximate`.
3. **Приховування малих груп.** Чутливі показники (поділ плинності, причини, відсутності, військові лічильники,
   оклади) менших за `platform.analytics-min-group` (5) груп приходять як `suppressed`, з додатковим приховуванням,
   доповненням і відніманням періодів. Розрізи й фільтри чутливих метрик обмежено (розділ «Приховування»).
4. **Алерти (БВ-14).** Щоночі після знімка чотири правила відкривають, оновлюють і закривають `metric_alert`. Одна жива
   тривога на умову. Адресати — власники дозволу в області алерту, зокрема для алертів рівня підприємства. Кожен
   отримує одне повідомлення в застосунку й один елемент вхідних. «Узято до відома» зупиняє повтори.
5. **Гроші не витікають.** Поіменні оклади живуть лише в `comp` і показуються лише в списку «нижче мінімуму діапазону»
   з дозволом `comp.salary.read` і записом в `audit.access_log` (fail-closed). Їх немає в `reports`, подіях, текстах
   повідомлень, `PendingAction`, логах і контрактах для інших модулів.
6. **Тогли.** За замовчуванням вимкнені, у Local їх вмикає LocalSeeder. Вимкнено — ендпоінти дають 404, джоби нічого
   не роблять.
7. Перевірки попередніх зрізів лишаються в силі: області (чужий підрозділ — 404), `[Sensitive]`, аудит, граф модулів,
   `./build.sh verify`.

## Як зараз

Код на `main` станом на 2026-12-11 (`532004c`).

- **Org** (`Modules/Org/Hrm.Modules.Org/Domain/OrgEntities.cs`):
  - `Enterprise` (назва, ЄДРПОУ); `Department` (`Path`, `HeadPersonId`); `Position` (`Category`);
  - `StaffingUnit` (`DepartmentId`, `Rate`, `[Sensitive] Salary`);
  - `Employment` (`StaffingUnitId`, `Fte`, `StartDate`, `EndDate`, `[Sensitive] Salary`). `Employment.Update` може
    змінити штатну одиницю, FTE й оклад без історії. Підрозділ відносин — через штатну одиницю.

  Сегмента, функції, типу зайнятості й підстави звільнення з 1С немає. Історії штатного розпису й атрибутів немає.
  Чисті функції кабінету (`Domain/OrgMetrics.cs`): `IsActive`, `FilledFte`, `AverageHeadcount` (середнє на кінець
  місяців, Q-56), `IsLeaving`, `RealHires`, `EarlyTurnover`.
- **Подія імпорту вже є.** `OrgImported(ImportId, Source, Processed, Failed)` (`org.imported`,
  `Org.Contracts/OrgContracts.cs`) публікується в транзакції імпорту (`Application/OrgImport.cs`). Поза Org її ще ніхто
  не слухає.
- **Кабінет керівника** (`manager-home.md`): укомплектованість за ставками, плинність за 12 місяців, рання плинність
  (`manager-cabinet.early-leave-days` 183). Тогл `manager-cabinet.turnover` вимкнено (Q-53).
- **Onboarding.** Справа звільнення: `ReasonCategory`, `[Sensitive] ReasonCode`, `[Sensitive] LegalBasis`. Аналітика
  причин ховає малі групи за `offboarding.analytics-min-group` (5, нижня межа `MinGroupFloor` = 5,
  `Application/ExitAccess.cs`). Справа є не на кожне звільнення.
- **Recruiting.** `Vacancy` (`Domain/Requisition.cs`): `DepartmentId`, `Openings`, `HiredCount`, `Status`, `OpenedAt`,
  `ClosedAt` і `[Sensitive] Salary`.
- **HR Admin** (зріз 1): військовий облік у `hradmin.military_record` (ADR-0017), лише поточний стан без історії.
- **Access** (`Access.Contracts/AccessContracts.cs`): `FindUsersByRole(role, departmentId)`,
  `FindUsersByPermission(permission, departmentId)` і пакетний варіант, `FindUsersByPermissionInAllScope`. Методу «хто
  має область на все підприємство» немає. Області — `ScopeKind { Own, Subtree, Enterprise, All }`
  (`Platform/Security/CurrentUser.cs`); `Enterprise` зберігає корінь-підрозділ і охоплює всі підрозділи його
  підприємства. Підприємство з його підрозділами дає `IEmployeeDirectory.ListEnterprises`.
- **Platform.** `SmallCellSuppression<TRow>` (`Platform/Analytics`) рахує різних суб'єктів по рядках у пам'яті:
  поріг, додаткове приховування, доповнення, `undisclosed`, віднімання підперіодів. Варіанта для готових лічильників
  немає. Налаштування рівня платформи вже є (`platform.idempotency-ttl-hours`). Записи сутностей з
  `ShouldAudit = true` потрапляють в `audit.change_log` через перехоплювач.
- **Reports і Compensation немає.** RFC називає `org.payroll_fact`, `hradmin.payroll_check`, `metric_alert` (див.
  ADR-0021, ADR-0022).

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Бюджет ФОП, нарахування, контроль ФОП бюджет/факт із чинниками, перегляд і публікація звіту, роль `finance` | БВ-9 | Немає реальних форматів (Q-156, Q-157), а обсяг не вміщується у два PR. Окремий зріз Compensation. Планова чисельність у цьому зрізі — ставки штатного розпису |
| AI-аналіз відхилень ФОП | БВ-9 | Потрібен контроль ФОП і юридичний висновок (Q-163) |
| Алерт «ФОП вище бюджету» | БВ-14 | Разом з бюджетом і нарахуваннями |
| Алерт «вакансія > 60/90 днів» у реєстрі алертів | БВ-14 | Recruiting уже надсилає повідомлення (`recruiting.vacancy-age-threshold`). Reports показує кількість старих вакансій у метриці `vacancies` |
| Алерт «закінчується строк бронювання» | БВ-14 | Ланцюжок 60/30/14/7 зрізу 1. Інакше військові дані вийшли б за межі HR Admin |
| «Відхилити» алерт і заглушення умови (`alert_mute`), email-дайджест | БВ-14 | Для чотирьох правил вистачає «узято до відома» й повідомлення в застосунку |
| Період `r12` в API | — | Лише внутрішньо для алертів. Ковзні вікна множать варіанти віднімання періодів |
| Подання `reports.v_*` і конструктор звітів | — | Окремий зріз RFC. Таблиці знімків уже придатні для подань |
| Відсутності за видами (лікарняний, декрет, без збереження) | БВ-12 | Дані про здоров'я й сім'ю. Показуємо загальний рівень і «довгі відсутності» (Q-169) |
| Періодична синхронізація діапазонів (`comp-sync`) і адаптер 1С | — | Немає доступу (Q-11, Q-158). Діапазони — завантаженням файлу |
| «Ваша загальна винагорода» | БВ-10 | Дані пільг поза BRD, зв'язок працівника з обліковим записом (Q-33) |
| Кадрові події й контроль бюджету в заявці | БВ-1–4 | Окремий зріз HR Admin (`hr_event`, ADR-0008, етап 2) |
| Метрики кабінету керівника з `reports` | — | Кабінет лишається на своїх контрактах (Q-162) |
| Екран налаштування порогів, eNPS, Telegram | — | Пороги — Settings (ADR-0006); eNPS немає в БВ-12; адаптера Telegram немає (ADR-0009) |

**Правило для майбутнього зрізу ФОП** (записуємо, щоб не загубити): суму чинника відхилення показуємо лише тоді, коли
його власна кількість різних осіб ≥ мінімальної групи; рядок «інші» має містити щонайменше дві клітинки; ті самі
правила — для входу AI-задачі.

## Рішення

### Модулі й власники

| Дані | Модуль | Чому |
|---|---|---|
| Сегмент підприємства, функція посади, тип зайнятості, підстава звільнення з 1С | Org (нові колонки й колонки імпорту) | Атрибути копії 1С |
| Діапазони, щомісячний знімок окладів, статистика окладів, список нижче діапазону | Compensation (`comp`), новий | ADR-0021 |
| Знімки, метрики, алерти БВ-14 | Reports (`reports`), новий | ADR-0022 |
| Категорія й причина звільнення | Onboarding, контракт `IExitFacts` | Справа звільнення — його дані |
| Вакансії | Recruiting, контракт `IVacancyFacts` | — |
| Військові лічильники за підприємством | HR Admin, контракт `IMilitaryAggregates` | ADR-0017: лише агрегати |
| Повідомлення в застосунку | Notifications (подія Reports) | Як у попередніх зрізах |

**Нові ребра графа** (`ModuleGraphRules` і RFC тим самим PR):

| Ребро | Навіщо | PR |
|---|---|---|
| Reports → Org, Access, Audit | факти й дерево; адресати; журнал доступу до військових агрегатів | 1 |
| Reports → Onboarding, Recruiting, HrAdmin | контракти фактів | 1 |
| Compensation → Org, Audit | `ISalaryFacts`, `IEmployeeDirectory`; журнал доступу | 2 |
| Reports → Compensation | `ICompensationSignals.BelowRangeCounts` | 2 |
| Notifications → Reports | `IMetricAlertDirectory` | 2 |

Reports не посилається на Psychology, Veterans, ManagerCabinet, Notifications, AiTasks. Compensation не посилається на
HrAdmin, AiTasks і Reports. HrAdmin, як і раніше, не посилається на AiTasks.

### Дані Org (міграція `MetricDimensions`, PR 1)

Колонки лише додаються, у файлі імпорту вони необов'язкові. Порожнє значення в розрізі — група `unknown`.

| Таблиця | Колонка | Колонка імпорту |
|---|---|---|
| `enterprise` | `segment text(64)?` | `segment` в аркуші `departments`. Різні значення для одного підприємства — помилка рядка `segment_conflict` |
| `position` | `function text(64)?` | `function` в аркуші `positions` |
| `employment` | `employment_type text(32)?` | `employment_type` в аркуші `employees`: `main`, `internal_part_time`, `external_part_time`, `seasonal`, `other` (Q-165) |
| `employment` | `exit_basis text(32)?` | `exit_basis` (нормалізований код підстави 1С), лише при `end_date` |

### Знімки Reports (схема `reports`, PR 1)

Що заморожується, а що перераховується, визначає правило «Пізні виправлення» нижче.

| Таблиця | Ключове | Заморожено після закриття |
|---|---|---|
| `enterprise_month` | PK `(month, enterprise_id)`; `name`, `segment?` | усе |
| `department_month` | PK `(month, department_id)`; `parent_id?`, `path`, `depth` (від кореня підприємства, корінь = 0), `name`, `enterprise_id` | усе |
| `position_month` | PK `(month, position_id)`; `name`, `category?`, `function?` | усе |
| `staffing_month` | PK `(month, staffing_unit_id)`; `department_id`, `position_id`, `rate`; `filled_fte` | усе, крім `filled_fte` |
| `employment_month` | PK `(month, employment_id)`; заморожені `staffing_unit_id`, `fte`, `employment_type?`; похідні від заморожених довідників `department_id`, `enterprise_id`, `position_id`, `segment?`, `function?`, `category?`; датовані `person_id`, `active_from`, `active_to` (дні місяця), `active_end`, `hired_on?`, `tenure_start`, `left_on?`, `exit_kind?`, `exit_reason?` `[Sensitive]`, `absent_days`, `long_absence_end`, `late_mapped bool`. Індекс `(month, department_id)` | перші три колонки |
| `vacancy_month` | PK `(month, vacancy_id)`; `department_id`, `enterprise_id`, `openings`, `hired`, `opened_on`, `closed_on?`, `open_end`, `age_days_end?` | ні (дані HRM) |
| `military_month` | PK `(month, enterprise_id)`; `liable`, `reserved`, `reserved_ending_60`, `mobilized`, `demobilized_active` | усе (історії в HR Admin немає) |
| `snapshot_run` | `id`, `month`, `status` (`building`, `open`, `closed`, `failed`), `approximate text[]` (`structure`, `military_no_history`), `facts_hash`, `late_mapped int`, `started_at`, `finished_at?`, `rows jsonb`, `sources jsonb` (давність імпорту Org, відсутностей), `trigger` (`nightly`, `org_imported`, `backfill`, `manual`), `by_user_id?`, `reason?`, `error_code?` | — |
| `metric_alert` (PR 2) | див. «Алерти» | — |

Ім'я, ПІБ і суми в `reports` не зберігаються. `ShouldAudit = false` для всіх `*_month`; `snapshot_run` аудитується.

### Побудова знімка (`SnapshotBuilder`, PR 1)

**Пізні виправлення** (правило діє до відповіді на Q-167):

1. Закриття місяця (`platform.analytics-month-close-day`, 5-те число наступного) заморожує лише те, чого Org не
   відновить за датами: `enterprise_month`, `department_month`, `position_month`, прив'язку й ставку `staffing_month`,
   у `employment_month` — `staffing_unit_id`, `fte`, `employment_type`; `military_month`.
2. Датовані факти — склад відносин місяця, `active_*`, прийом, звільнення, вид і причина звільнення, відсутності,
   `filled_fte`, вакансії — щоночі перераховуються для **всіх збережених місяців** з поточних даних Org, Onboarding і
   Recruiting над замороженими довідниками. Звільнення чи прийом, внесені в 1С після закриття, потрапляють у свій
   місяць.
3. Відносини, яких не було в замороженому місяці (пізній прийом), беруть FTE й тип з поточного Org. Якщо їхньої
   штатної одиниці немає в `staffing_month` місяця, прив'язка береться з поточного Org, рядок отримує
   `late_mapped = true`, а `snapshot_run.late_mapped` — лічильник для `sources`.
4. Перерахунок закритого місяця «з нуля» (знову заморозити довідники з поточного Org) — лише вручну з причиною
   (`rebuildHrMetricSnapshot`). Рядок `snapshot_run` з `trigger = manual`, `by_user_id` і `reason` аудитується, тож
   запис у `audit.change_log` з'являється автоматично.

**Кроки:**

1. **Замок** `pg_try_advisory_lock(reports.snapshot)`. Зайнятий: ручний запуск — 409 `hr_snapshot_running`, нічний чи
   від події — пропуск (наступний запуск підхопить).
2. **Коли.** Нічна джоба `reports-snapshot` (04:40 Київ) — повний прохід. Подія `org.imported` (`OrgImported`) ставить
   разову перебудову лише відкритих місяців: поточного й попереднього до дня закриття. Перший запуск будує
   `reports.backfill-months` (24) місяців з `approximate = {structure, military_no_history}`: довідники поточні,
   військових лічильників немає (`military: null`).
3. **Відкриті місяці** будуються повністю: довідники й заморожувані колонки беруться з поточного Org. У день закриття
   попередній місяць після перебудови стає `closed`.
4. **Закриті місяці** — лише датовані факти за правилом вище. Перед записом рахується `facts_hash` рядків місяця.
   Якщо він збігся зі збереженим, запису немає.
5. **Факти** (keyset-сторінки по 2000, один прохід на всі місяці вікна):
   - `IMetricFacts.ListSpans(from, to, afterPersonId, take)` (Org): сторінка — за `person_id`, з усіма відносинами
     особи, що перетинають вікно. Так `IsLeaving` і `RealHires` бачать усі відносини особи на одній сторінці;
   - `IMetricFacts.ListStaffingUnits`, `ListDepartments`, `ListPositions`, `ListEnterprises` — для відкритих місяців;
   - `IAbsenceFacts.ListAbsenceDays(from, to, afterEmploymentId, take)` (Org): дні підтверджених відсутностей за
     відносинами й місяцями, загалом і «довга на кінець місяця», без видів і дат;
   - `IExitFacts.ListSeparations(from, to)` (Onboarding): `EmploymentId`, `LastDay`, `Category`, `ReasonCode?`,
     `LegalBasis?`;
   - `IVacancyFacts.List(from, to)` (Recruiting): без `Salary` (контрактний тест на властивості DTO);
   - `IMilitaryAggregates.CountsByEnterprise(asOf)` — лише для відкритих місяців, якщо тогли `hr-military` і
     `reports.military`. Кожен виклик пише `audit.access_log` (`military_aggregate_read`, системний актор).
6. **Розрахунок** — чиста функція `SnapshotCalculator` (юніт-тести) з `OrgMetrics.IsActive`, `IsLeaving`,
   `RealHires`, `FilledFte`. Для поточного місяця кінцем вважається сьогодні.
7. **Запис** — `SnapshotWriter`: параметризований `delete` місяця й `COPY` в одній транзакції на місяць, потім
   `snapshot_run`. Далі подія `reports.snapshot-built(Months[])`.

**Вартість нічного проходу.** 50 тис. відносин × 60 місяців ретенції — до 3 млн рядків `employment_month`.
Відносини читаються один раз (до 100 тис. записів, ~20 МБ), місяці рахуються по одному. Розрахунок — секунди на місяць.
Запис потрібен лише місяцям зі зміненим `facts_hash`, зазвичай двом-трьом; повний перезапис 3 млн рядків через `COPY` —
кілька хвилин. Оцінка: звичайна ніч ≤ 5 хв, найгірша ≤ 15 хв. Інтеграційний тест міряє 10 тис. × 36 місяців.
Якщо поріг перевищено, нічний прохід обмежимо налаштуванням глибини (новий ADR не потрібен, змінюємо TDD).

### Визначення метрик (БВ-12, БВ-13)

Позначення: `P` — місяці періоду (`month` — один, `quarter` і `year` — календарні); `A` — кінець останнього місяця `P`,
для поточного місяця — сьогодні; `D(P)` — кількість днів `P` до `A`; `C` — клітинка розрізу в межах фільтрів і області.

| Код | Метрика | Формула |
|---|---|---|
| `headcount` | Чисельність | Різні `person_id` з `active_end` у `C` на `A`. Особа з відносинами у двох клітинках рахується в кожній; «разом» — різні особи |
| `fte` | FTE | `Σ fte` рядків з `active_end` у `C` на `A` |
| `headcount_avg` | Середня чисельність | `Σ_особи |∪ днів активності особи в C| / D(P)`. Дні особи об'єднуються (`range_agg` над `daterange(active_from, active_to)`), тож сумісництво в тій самій клітинці не подвоює. Це не статистична ССЧ (Q-168) і не середнє на кінець місяців кабінету (Q-56) |
| `staffing_rate` | Укомплектованість, % | `Σ filled_fte / Σ rate × 100` у `C` на `A`; `filled_fte` = `min(rate, Σ fte активних відносин одиниці)`. Декрет займає ставку (Q-56). `Σ rate` — планова чисельність у ставках. План 0 → `null`. Для `employment_type` — `null` |
| `vacancies` | Вакансії | Відкриті на `A`, ставок до закриття `Σ(openings − hired)`, середній вік, кількість з віком ≥ 60 і ≥ 90 днів |
| `turnover` | Плинність, % | `exits(P) / headcount_avg(P) × 100`. `exits(P)` — різні пари `(person_id, left_on)` у `P`: звільнення за `IsLeaving`, не переведення. Звільнення рахується в клітинці відносин, що закінчились. Складові: `total`, `voluntary`, `involuntary`, `unknown` |
| `early_turnover` | Рання плинність, % | Когорта — особи зі справжнім прийомом (`hired_on`) у `[A − E − 12 міс, A − E]`, `E` = `reports.early-leave-days` (90). Частка тих, хто вибув (`IsLeaving`) не пізніше `E` днів від прийому. Особа належить клітинці відносин прийому, навіть якщо потім перевелась і звільнилась з іншого підрозділу |
| `exit_reasons` | Причини звільнення | Розподіл `exits(P)` за `exit_reason`. Невідома причина — група `undisclosed`: рахується, але не показується. Плюс частка звільнень з відомою причиною |
| `absence` | Відсутності | `rate` = `Σ absent_days / Σ active_days × 100`; `long` — різні особи з `long_absence_end` (≥ `reports.long-absence-days` 30 або декрет) на `A` |
| `military` | Військовий облік | З `military_month` на `A`: військовозобов'язані, заброньовані, бронь ≤ 60 днів, мобілізовані, демобілізовані й працюють (Q-159) |

Оклади рахує Compensation (розділ «Оклади»). Періоди відкритих місяців позначено `monthStatus = open`.

**Вид звільнення** (`exit_kind`), за пріоритетом: (1) категорія справи Onboarding за мапою `reports.exit-category-map`
(`voluntary`, `mutual` → `voluntary`; `involuntary`, `probation_failed`, `fixed_term_end` → `involuntary`; `other` →
`unknown`); (2) `LegalBasis` справи або `employment.exit_basis` за `reports.exit-basis-map` (`kzpp-38`, `kzpp-39`,
`kzpp-36-1` → `voluntary`; `kzpp-36-2`, `kzpp-40-*`, `kzpp-41`, `kzpp-28` → `involuntary`); (3) `unknown`. Мапи —
«припущення — підтвердити» (Q-159).

**Розрізи й фільтри нечутливих метрик** (`headcount`, `fte`, `headcount_avg`, `staffing_rate`, `vacancies`,
`turnover.total`): `cut` ∈ `segment`, `enterprise`, `function`, `department`, `position`, `category`,
`employment_type`, `none`; фільтри `departmentId` (піддерево), `enterpriseId`, `segment`, `function`, `positionId`,
`category`, `employmentType`. Для `department` клітинки — прямі дочірні вузли `departmentId` (або корені області) за
`department_month` місяця `A`. Понад `reports.max-cells` (300) клітинок — 400 `hr_metric_too_many_cells`.

**Область.** `IDataScope.DepartmentIds(<дозвіл метрики>)` фільтрує рядки за `department_id` **за поточним деревом
Org**: історія підрозділу видна тому, чия область охоплює його зараз. Підрозділ закритого місяця, якого вже немає в Org,
бачить лише область «все». Розріз групує за деревом місяця. Явно запитаний підрозділ поза областю — 404. Показники
рівня підприємства (`military`, оклади, алерти підприємства) бачить лише той, у кого є призначення з областю `All` або
`Enterprise` цього підприємства (`ICurrentUser.Grants`). Область `Subtree`, навіть з кореня підприємства, їх не дає.

### Приховування

**Поріг один на платформу.** `platform.analytics-min-group` (5, не менше 5) читає `AnalyticsSettings.ReadMinGroup` у
`Hrm.Platform.Analytics`. Міграція Settings копіює в нього значення `offboarding.analytics-min-group`, Onboarding
переходить на новий ключ тим самим PR, старий ключ видаляється. Так аналітика звільнень і метрики Reports над тими
самими звільненнями не дають різних порогів, з яких можна відняти одне від одного.

**Рахує SQL.** Рядки знімка в пам'ять не читаються. Запит метрики повертає значення клітинок і, для чутливих
складових, кількість різних осіб рядків чисельника: `count(distinct person_id)` з `GROUPING SETS` за `(клітинка,
місяць)`, `(клітинка, квартал)` (для `year`), `(клітинка)` і так само для доповнення (область мінус фільтр). Platform
отримує перевантаження над лічильниками:

```
public sealed record SubjectCounts(int Period, IReadOnlyDictionary<DateOnly, int> Months, IReadOnlyDictionary<DateOnly, int> Quarters);

public static IReadOnlySet<string> SmallCellSuppression.HiddenCells(
    string period, DateOnly start, int min,
    IReadOnlyDictionary<string, SubjectCounts> cells,
    IReadOnlyDictionary<string, SubjectCounts>? complement = null,
    IReadOnlySet<string>? undisclosed = null);
```

Правила ті самі, що в `SmallCellSuppression<TRow>`. Єдина відмінність: кількість осіб в об'єднанні кількох прихованих
місяців з лічильників не відома, тому таке об'єднання вважається малим (обережний бік). Тест-властивість: на тих самих
даних перевантаження ховає не менше клітинок, ніж рядкова версія.

**Що з чим рахується:**

| Метрика | Набір рядків для порогу (різні особи) | Додаткове приховування |
|---|---|---|
| нечутливі, `turnover.total` | не ховаються | — |
| `turnover` (види) | звільнення клітинки × виду | між видами клітинки (загальна видима) і між клітинками |
| `early_turnover` | когорта клітинки | між клітинками |
| `exit_reasons` | звільнення клітинки × причини; `undisclosed` | між причинами |
| `absence.rate` | особи з `absent_days > 0` у клітинці | між клітинками |
| `absence.long` | особи з `long_absence_end` | між клітинками; 1…4 → прихована |
| `military` | сам лічильник (0 показується, 1…4 — ні) | між підприємствами сегмента й щодо «разом» |
| оклади | `n` осіб клітинки | не потрібне: «разом» немає |

**Обмеження чутливих метрик** (`turnover` з видами, `early_turnover`, `exit_reasons`, `absence`): `cut` ∈ `none`,
`enterprise`, `department`; з фільтрів — лише `departmentId`. Підрозділ фільтра й клітинки розрізу `department` — лише
вузли глибин `reports.sensitive-depths` (`1,2`). Клітинки розрізу — нащадки фільтра на найближчій дозволеній глибині.
Так «піддерево мінус дочірнє піддерево» не складається з довільних вузлів. Інше — 400 `hr_metric_filter_not_allowed`.

**Військові лічильники** — лише рівень підприємства: `cut` ∈ `none`, `segment`, `enterprise`, без фільтра підрозділу.
Якщо в сегменті прихований рівно один лічильник підприємства, а сегмент видимий, ховається й наступне найменше
підприємство; так само «разом» відносно сегментів.

**Відсутності за видами не публікуються.** Обрано загальний рівень і «довгі відсутності» замість приховування за
різними відсутніми особами кожного виду. Причини: (1) вид (лікарняний, декрет) — дані про здоров'я й сім'ю, і навіть
група з п'яти людей розкриває багато в малому підрозділі; (2) рівень у днях домінує одна людина з довгим лікарняним,
тож поріг за особами не захищає значення; (3) схема простіша: `absent_days` — одне число. Поділ за видами — Q-169.

Прихована клітинка приходить як `{ "value": null, "suppressed": true }`.

### Оклади (БВ-12, Compensation, PR 2)

**Діапазони.** Порт `ISalaryRangeSource` з адаптерами `file` (C&B завантажує `.xlsx` чи `.json`) і `stub` (вигадані
дані, лише Local, CI, Testing; `CompensationAdapterStartupCheck` не дає хосту стартувати із заглушкою деінде, як
`AbsenceAdapters.Validate`). Адаптер `onec` з'явиться з доступом до 1С; доти завантаження файлу і є шляхом за
замовчуванням. Поля: `position_ext_ref` або `grade`, `enterprise_ext_ref?`, `valid_from`, `min`, `mid?`, `max`.
Валідація: `0 < min ≤ mid ≤ max < 10⁹`, посада й підприємство є в Org того самого джерела (новий
`IEmployeeDirectory.FindByExtRef(source, kind, extRefs)`). Помилки — з номером рядка, `ext_ref` і кодом, без сум.
Файл повністю замінює діапазони джерела в одній транзакції; є `dryRun`; втрата понад `comp.delete-max-percent` (20 %)
діапазонів потребує `confirmDeletes`, інакше 409 `confirmation_required`. Журнал — `comp.import_run`.

**Таблиці `comp`:**

| Таблиця | Ключове |
|---|---|
| `salary_range` | `id`, `source`, `position_id?`, `grade?`, `enterprise_id?`, `valid_from`, `min`, `mid?`, `max` (`[Sensitive]`), `import_id`. Унікальний `(source, coalesce(position_id::text, grade), enterprise_id, valid_from)` |
| `salary_month` | PK `(month, employment_id)`; заморожені `person_id`, `department_id`, `enterprise_id`, `position_id`, `fte`, `salary_full_rate` `[Sensitive]`; перераховувані `range_min?` `[Sensitive]`, `below_range bool`; `built_at` |
| `import_run` | `id`, `adapter`, `source`, `started_at`, `finished_at?`, `by_user_id?`, `dry_run`, `inserted`, `replaced`, `rejected`, `warnings jsonb`, `errors jsonb` (рядок, код) |

`ShouldAudit = false` для `SalaryMonth`; решта аудитується, назви полів з `[Sensitive]` без значень.

**Знімок окладів** (`comp-salary-snapshot`, 04:10). Для відкритих місяців: рядок на відносини, активні на кінець місяця
(для поточного — на сьогодні), `salary_full_rate = employment.salary ?? staffing_unit.salary` (Q-155) з
`ISalaryFacts.List(asOf, afterEmploymentId, take)`. Цей контракт Org дозволено лише Compensation (архітектурний
тест). Оклад без історії в Org, тому після `platform.analytics-month-close-day` рядки місяця заморожуються. `range_min`
і `below_range` місяця пишуться в тій самій транзакції, що й його рядки, а щоночі перераховуються набором для всіх
збережених місяців: діапазон за посадою, спершу підприємства, потім загальний, з найпізнішою `valid_from` ≤ кінця
місяця. Так пізній файл діапазонів діє і на минулі місяці.

**Статистика** `getSalaryStats(asOf, cut, enterpriseId | positionId)`:

- лише для `cnb`, яка й так читає поіменні оклади (`comp.salary.read`, `org.salary.read`). Приховування тут — гігієна
  для знімків екрана й вивантажень, а не захист від самої ролі;
- клітинка — посада × підприємство: `cut=position` з обов'язковим `enterpriseId` або `cut=enterprise` з обов'язковим
  `positionId`. Інших фільтрів і рядка «разом» немає;
- область — `All` або `Enterprise` цього підприємства;
- у клітинці `n` (різні особи), `mean`, `median` (`percentile_cont(0.5)`), `min`, `max` за `salary_full_rate`,
  округлені SQL-ом до 100 грн (`round(x / 100) * 100`), і `belowRange`. Клітинка з `n < min-group` ховається повністю.
  Окремого порога для `min` і `max` немає: роль, яка бачить ці числа, бачить і поіменний список;
- відкритий місяць (поточний і попередній до дня закриття) перебудовується щоночі з поточного Org. Тому дві
  відповіді того самого місяця за сусідні дні можна відняти одну від одної: якщо за ніч у клітинці додалась чи
  зникла одна особа або змінився один оклад, різниця `mean` × `n` показує цей оклад з точністю до округлення.
  Приховування малих груп від такого віднімання не захищає. Ризик прийнято: статистику бачить лише `cnb`, яка й так
  читає поіменні оклади, а кожен запит пише журнал доступу (`comp_aggregate` з місяцем і фільтром). Якщо статистику
  колись відкриють іншим ролям, для них треба віддавати лише закриті місяці.

**Нижче діапазону** `listBelowSalaryRange` — ПІБ, посада, підрозділ, оклад за повну ставку, мінімум діапазону,
різниця. Кожен запит пише `audit.access_log` (`comp_below_range`, фільтр і кількість) до відповіді, fail-closed.

### Алерти (БВ-14, Reports, PR 2)

**`reports.metric_alert`:** `id`, `code`, `subject_key`, `enterprise_id` (завжди), `department_id?` (для алертів
підрозділу), `month`, `value numeric`, `threshold numeric`, `details jsonb` (коди й числа без імен і сум), `status`
(`open`, `acknowledged`, `closed`), `closed_reason?` (`condition_cleared`, `rule_disabled`), `first_seen_on`,
`last_seen_on`, `acknowledged_by?`, `acknowledged_at?`, `closed_at?`, `xmin`. Частковий унікальний індекс `(code,
subject_key) where status <> 'closed'`.

| `code` | Рівень | Умова (Settings, за замовчуванням) | `subject_key` | Дозвіл перегляду |
|---|---|---|---|---|
| `staffing-critical` | підприємство | Функція з `reports.critical-functions` (порожньо → правило вимкнено, Q-161): `staffing_rate < reports.alert.staffing-min-pct` (85) і `Σ rate ≥ reports.alert.staffing-min-rate` (5) | `enterprise:{id}:function:{code}` | `reports.alert.read` |
| `early-turnover` | підприємство | `early_turnover` за 12 місяців (внутрішнє `r12`) > `reports.alert.early-turnover-pct` (5) і когорта ≥ min-group | `enterprise:{id}` | `reports.alert.read` |
| `turnover-above-avg` | підрозділ | Підрозділ глибини `reports.alert.department-depth` (2) з середньою чисельністю ≥ `reports.alert.turnover-min-headcount` (10): `turnover(r12) − turnover(r12, підприємство) ≥ reports.alert.turnover-delta-pp` (5 п. п., Q-160) | `department:{id}` | `reports.alert.read` |
| `below-salary-range` | підрозділ | `ICompensationSignals.BelowRangeCounts(month)` > 0 | `department:{id}` (кількість у `value`) | `reports.alert.pay` |

**Життєвий цикл.** `AlertEvaluator` працює після `reports.snapshot-built` над поточним місяцем. Кожне правило — чиста
функція над агрегатами; збій одного не закриває його алертів. Умова вперше → `open` і подія `reports.alert-opened`.
Умова триває → оновлюються `value` і `last_seen_on`, без повідомлень. Умова зникла → `closed` (`condition_cleared`).
Правило вимкнено (`reports.alert.disabled`) → `closed` (`rule_disabled`). «Узято до відома» (`acknowledged`) лишає
алерт видимим, без повторів, доки умова не зникне.

**Видимість і адресати:**

- алерт підрозділу бачить і отримує власник дозволу, чия область охоплює `department_id` за поточним деревом:
  `IAccessDirectory.FindUsersByPermission(permission, departmentIds)` (наявний пакетний метод);
- алерт підприємства бачить і отримує лише власник дозволу з областю `All` або `Enterprise` цього підприємства. Новий
  метод Access:

  ```
  /// Активні користувачі з дозволом в області «все» або з областю Enterprise, корінь якої належить підприємству.
  /// Subtree не враховується, навіть з кореня підприємства.
  Task<IReadOnlyList<UserRef>> FindUsersByPermissionForEnterprise(string permission, Guid enterpriseId, CancellationToken ct = default);
  ```

  Реалізація в `AccessDirectory` — як `FindUsersByPermission`: `PermissionHolders(permission)`, далі фільтр
  `Scope == All || (Scope == Enterprise && RootDepartmentId ∈ підрозділи підприємства)`; підрозділи — з
  `IEmployeeDirectory.ListEnterprises`. HRBP з областю піддерева алертів підприємства не бачить і не отримує;
- у списку `listHrMetricAlerts` той самий фільтр: алерти підрозділів — за `IDataScope`, алерти підприємств — за
  `ICurrentUser.Grants`.

**Повідомлення.** На відкритий алерт — одне повідомлення в застосунку кожному адресату (дедуплікація
`reports.alert:{id}`). Подія `reports.alert-closed` прибирає непрочитане. Тексти без ПІБ і сум («Укомплектованість
функції «Механізатори» на <підприємство>: 81 % (поріг 85 %)», «У підрозділі <назва> 3 оклади нижче мінімуму
діапазону»). Ключі моделі шаблонів `reports.*` — білий список (`title`, `department`, `enterprise`, `function`, `value`,
`threshold`, `month`, `count`, `link`), як `CareTemplateCodes`.

**Вхідні.** `ReportsAlertActionSource : IPendingActionSource`, вид `reports.alert`: відкриті алерти, які користувач
бачить за правилами вище. Строк — `first_seen_on + reports.alert.fix-days` (14). Посилання
`/reports/hr-metrics/alerts/{id}`.

### Події й контракти

| Подія | Поля | Хто слухає | PR |
|---|---|---|---|
| `org.imported` (наявна) | `ImportId`, `Source`, `Processed`, `Failed` | Reports: перебудова відкритих місяців | 1 |
| `reports.snapshot-built` | `Months[]` | Reports (алерти) | 1 |
| `reports.alert-opened` | `AlertId`, `Code`, `EnterpriseId`, `DepartmentId?` | Notifications (`IMetricAlertDirectory.Get(alertId)`: адресати, назва, числа, посилання) | 2 |
| `reports.alert-closed` | `AlertId` | Notifications | 2 |

Нові контракти віддають лише ідентифікатори, коди, дати й лічильники:

- `IMetricFacts` (Org): відносини з вимірами (keyset за `person_id`), штатні одиниці, довідники;
- `IAbsenceFacts` (Org): дні відсутностей без видів і дат;
- `ISalaryFacts` (Org): лише для Compensation;
- `IExitFacts` (Onboarding); `IVacancyFacts` (Recruiting, без `Salary`);
- `IMilitaryAggregates` (HR Admin): лічильники за підприємством, із записом у журнал доступу;
- `ICompensationSignals` (Compensation): `BelowRangeCounts(month)` → `(DepartmentId, EnterpriseId, Count)`;
- `IAccessDirectory.FindUsersByPermissionForEnterprise` (Access).

### Права й ролі (міграції Access, «припущення — підтвердити», Q-162)

| Дозвіл | Ролі | Область | PR |
|---|---|---|---|
| `reports.metrics.read` | `hr_admin`, `hrbp`, `cnb`, `hiring_manager` | підрозділ | 1 |
| `reports.metrics.exits` (види, причини, рання плинність) | `hr_admin`, `hrbp` | підрозділ | 1 |
| `reports.metrics.absence` | `hr_admin`, `hrbp` | підрозділ | 1 |
| `reports.metrics.military` | `military_lead` | `All` або `Enterprise` | 1 |
| `reports.snapshot.manage` | `hr_admin` | лише «все» | 1 |
| `reports.alert.read` · `reports.alert.handle` | `hr_admin`, `hrbp` | підрозділ або підприємство | 2 |
| `reports.alert.pay` (алерт нижче діапазону) | `cnb` | підрозділ | 2 |
| `comp.import` | `cnb` | «все» або підприємство | 2 |
| `comp.salary.stats` · `comp.salary.read` | `cnb` | `All` або `Enterprise` · підрозділ | 2 |

`hiring_manager` має `org.salary.read`, але жодного `comp.*` не отримує (Q-55). Секція без дозволу приходить у
`getHrMetricSummary` як `null`; окремий запит метрики без дозволу — 403 `hr_metric_forbidden`.

### Тогли й налаштування (ADR-0006)

| Ключ | Тип | За замовчуванням | Навіщо | PR |
|---|---|---|---|---|
| `reports`, `reports.hr-metrics` | тогли | вимкнено (Local — увімкнено) | Модуль Reports, знімки й API метрик | 1 |
| `reports.military` | тогл | вимкнено (Local — увімкнено) | Військові лічильники; без `hr-military` секція порожня | 1 |
| `reports.alerts` | тогл | вимкнено (Local — увімкнено) | Алерти, вхідні, повідомлення | 2 |
| `comp`, `comp.salary` | тогли | вимкнено (Local — увімкнено) | Модуль Compensation, діапазони, оклади | 2 |
| `platform.analytics-min-group` | налаштування (кадрова політика) | 5 (не менше 5) | Поріг малих груп для Reports, Compensation і аналітики звільнень; замінює `offboarding.analytics-min-group` | 1 |
| `platform.analytics-month-close-day` | налаштування | 5 (1…28) | Закриття місяця для знімків Reports і окладів Compensation | 1 |
| `reports.backfill-months` | налаштування | 24 (0…60) | Історія під час першої побудови | 1 |
| `reports.snapshot-retention-months` | налаштування | 60 | Ретенція знімків і глибина нічного перерахунку | 1 |
| `reports.early-leave-days` | налаштування (кадрова політика) | 90 (1…365) | Рання плинність (кабінет — 183, Q-160) | 1 |
| `reports.long-absence-days` | налаштування | 30 | Довга відсутність | 1 |
| `reports.exit-category-map`, `reports.exit-basis-map` | налаштування (кадрова політика) | див. «Вид звільнення» | Добровільна/недобровільна | 1 |
| `reports.sensitive-depths` | налаштування (кадрова політика) | `1,2` | Глибини підрозділів для чутливих метрик | 1 |
| `reports.max-cells` | налаштування | 300 | Межа клітинок | 1 |
| `reports.critical-functions` | налаштування (кадрова політика) | `""` | Критичні функції | 2 |
| `reports.alert.staffing-min-pct`, `.staffing-min-rate` | налаштування | 85, 5 | `staffing-critical` | 2 |
| `reports.alert.early-turnover-pct` | налаштування | 5 | `early-turnover` | 2 |
| `reports.alert.turnover-delta-pp`, `.turnover-min-headcount`, `.department-depth` | налаштування | 5, 10, 2 | `turnover-above-avg` | 2 |
| `reports.alert.disabled`, `reports.alert.fix-days` | налаштування | `""`, 14 | Вимкнені правила, строк у вхідних | 2 |
| `comp.delete-max-percent` | налаштування | 20 | Захист від масової заміни діапазонів | 2 |
| `comp.salary-retention-months` | налаштування | 60 | Ретенція знімків окладів (Q-164) | 2 |

Значення за замовчуванням є в коді й у міграції Settings (`on conflict do nothing`). Некоректне значення — значення за
замовчуванням і попередження в журнал з ключем (як `ThresholdParser` зрізу 1). Конфігурація:
`Compensation:Adapter` (`file`/`stub`), `Compensation:Source`, `Compensation:AllowStub`.

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Коли | Тогл | Що | PR |
|---|---|---|---|---|
| `reports-snapshot` | 04:40 і на `org.imported` (лише відкриті місяці) | `reports` + `reports.hr-metrics` | Знімок, закриття, перерахунок датованих фактів, бекфіл; далі `reports.snapshot-built` | 1 |
| `reports-retention` | 05:30 | завжди | Місяці старші за ретенцію, закриті алерти старші за 1095 днів, `snapshot_run` старші за 365 днів | 1 |
| `comp-salary-snapshot` | 04:10 | `comp` + `comp.salary` | Знімок окладів і перерахунок `below_range` | 2 |
| `comp-retention` | 05:30 | завжди | Місяці `salary_month` старші за ретенцію, `import_run` старші за 365 днів | 2 |

Джоби реєструються завжди й перевіряють тогли на кожному тіку. Метрика Prometheus `hrm_reports_snapshot_age_hours` дає
тривогу моніторингу після 36 год.

### Ендпоінти й назви OpenAPI

Усі ендпоінти мають `.RequirePermission`, тогл і `Cache-Control: no-store`. POST запуску й імпорту мають
`.WithIdempotency` (ADR-0019). `period` = `month|quarter|year`, `anchor` = `YYYY-MM` (без нього — поточний місяць).

**Reports** (`/api/v1/reports/hr-metrics`, тогли `reports` + `reports.hr-metrics`):

| Метод і шлях | `operationId` | Дозвіл | PR |
|---|---|---|---|
| `GET /catalog` | `getHrMetricCatalog` | будь-який `reports.metrics.*` | 1 |
| `GET /summary?period=&anchor=&departmentId=&enterpriseId=` | `getHrMetricSummary` | `reports.metrics.read` (секції — за своїми дозволами) | 1 |
| `GET /values?metric=&period=&anchor=&cut=&<фільтри>` | `getHrMetricValues` | дозвіл метрики; `military` — ще тогл `reports.military` | 1 |
| `GET /series?metric=&from=&to=&<фільтри>` | `getHrMetricSeries` | те саме | 1 |
| `GET /dimensions?kind=&q=` | `listHrMetricDimensionValues` | будь-який `reports.metrics.*` | 1 |
| `GET /snapshots?cursor=` | `listHrMetricSnapshots` | `reports.snapshot.manage` | 1 |
| `POST /snapshots/{month}/rebuild` | `rebuildHrMetricSnapshot` | `reports.snapshot.manage` | 1 |
| `GET /alerts?status=&code=&enterpriseId=&departmentId=&cursor=` | `listHrMetricAlerts` | `reports.alert.read` або `reports.alert.pay` (+ тогл `reports.alerts`) | 2 |
| `GET /alerts/{id}` | `getHrMetricAlert` | те саме | 2 |
| `POST /alerts/{id}/acknowledge` | `acknowledgeHrMetricAlert` | `reports.alert.handle` / `reports.alert.pay` | 2 |

- `getHrMetricCatalog`: метрики (`code`, `title`, `formula`, `components[]`, `cuts[]`, `filters[]`, `periods[]`,
  `sensitive`, `available`), `minGroup`, `earlyLeaveDays`, `sensitiveDepths`.
- `getHrMetricSummary`: плитки прототипу, `builtAt`, `monthStatus`, `approximate[]`, `sources` (давність імпорту Org і
  відсутностей, `lateMapped`). Секції без дозволу — `null`.
- `getHrMetricValues` — **одна метрика на запит**. Відповідь `HrMetricValuesResult`: `metric`, `period`, `anchor`,
  `cells[]` (`key`, `label`, `values`) і `total` (`values`). `values` — словник складових цієї метрики з
  `components[]` каталогу (`turnover`: `total`, `voluntary`, `involuntary`, `unknown`; `absence`: `rate`, `long`)
  → `{value, suppressed}`. `military` пише `audit.access_log` (`reports_military`) до відповіді; збій журналу — 503
  `access_log_unavailable`.
- `rebuildHrMetricSnapshot`: тіло `{reason}` (обов'язкове для закритого місяця), 202 з `runId`. Майбутній місяць — 400
  `hr_snapshot_month_invalid`, триває інша побудова — 409 `hr_snapshot_running`.

**Compensation** (`/api/v1/compensation`, тогли `comp` + `comp.salary`, PR 2):

| Метод і шлях | `operationId` | Дозвіл |
|---|---|---|
| `POST /salary-ranges/imports?source=&dryRun=&confirmDeletes=` (multipart `.xlsx`/`.json`, ≤ 20 МБ) | `importSalaryRanges` | `comp.import` |
| `GET /salary-ranges/imports?cursor=` | `listSalaryRangeImports` | `comp.import` |
| `GET /salary-ranges/imports/template` | `getSalaryRangeImportTemplate` | `comp.import` |
| `GET /salary-ranges?positionId=&cursor=` | `listSalaryRanges` | `comp.salary.read` |
| `GET /salary/stats?asOf=&cut=&enterpriseId=&positionId=` | `getSalaryStats` | `comp.salary.stats` |
| `GET /salary/below-range?departmentId=&positionId=&cursor=` | `listBelowSalaryRange` | `comp.salary.read` |

`getSalaryStats` і `listBelowSalaryRange` пишуть `audit.access_log` (`comp_aggregate`, `comp_below_range`) до
відповіді, fail-closed.

**Схеми:** `HrMetricCatalogDto`, `HrMetricDefinitionDto`, `HrMetricSummaryDto`, `HrMetricValuesResult`,
`HrMetricCellDto`, `SuppressedValueDto`, `HrMetricSeriesResult`, `HrMetricSeriesPointDto`, `HrMetricDimensionValueDto`,
`HrMetricSourcesDto`, `HrSnapshotRunDto`, `HrSnapshotRunPage`, `HrSnapshotRebuildRequest`, `HrMetricAlertDto`
(`id`, `code`, `title`, `subject` (`kind`, `id`, `label`), `month`, `value`, `threshold`, `status`, `firstSeenOn`,
`lastSeenOn`, `link`, `version`), `HrMetricAlertPage`, `HrMetricAlertAcknowledgeRequest`, `SalaryRangeImportReportDto`,
`SalaryRangeImportRunDto`, `SalaryRangeImportRunPage`, `SalaryRangeDto`, `SalaryRangePage`, `SalaryStatsResult`,
`SalaryStatsCellDto`, `BelowSalaryRangeRowDto`, `BelowSalaryRangePage`.

**Коди помилок:** `hr_metric_unknown`, `hr_metric_cut_invalid`, `hr_metric_filter_not_allowed`,
`hr_metric_period_invalid`, `hr_metric_forbidden`, `hr_metric_too_many_cells`, `hr_snapshot_month_invalid`,
`hr_snapshot_running`, `hr_snapshot_reason_required`, `hr_alert_not_found`, `hr_alert_version_conflict`,
`hr_alert_closed`, `comp_import_bad_file`, `confirmation_required`, `access_log_unavailable`, коди ADR-0019.

**Для інтерфейсу:** суми — гривні, округлені до 100; відсотки — один знак. Прихована клітинка — «< 5» з підказкою
«мала група». `approximate` — банер «Історія до <місяць> наближена». `monthStatus = open` — «дані ще уточнюються до
5-го числа»; закритий місяць може змінитись через пізні виправлення 1С, `sources` показує останній перерахунок.

### Ретенція (припущення — підтвердити, Q-164)

- **Reports.** Знімки — `reports.snapshot-retention-months` (60). Закриті алерти — 1095 днів. `snapshot_run` — 365 днів.
  Рядки звільнених зберігаються до ретенції місяця, інакше зміниться історія плинності. Імені в знімку немає.
- **Compensation.** Знімки окладів — `comp.salary-retention-months` (60). Діапазони — поки замінені новими плюс
  60 місяців. `import_run` — 365 днів.

### Безпека й персональні дані (SDR-0001)

- **Гроші.** Поіменні оклади — лише в `comp` з `[Sensitive]`, назовні — один ендпоінт з журналом доступу. Контракти
  Compensation не мають `decimal`-властивостей із сумами (архітектурний тест за назвами `Amount`, `Salary`, `Range`,
  `Min`, `Max`). У `reports` немає колонок `numeric` із сумами (тест на модель EF). `IVacancyFacts` не віддає
  `Vacancy.Salary` (контрактний тест).
- **Військові дані.** Лише лічильники за підприємством, без `person_id`, з журналом доступу на читання й показ.
- **Звільнення й відсутності.** `exit_reason` — `[Sensitive]`; види відсутностей у знімок не потрапляють.
- **Логи.** Імпорт не логує рядків файлу й сум. Джоби логують лише лічильники.
- **Публічний хост.** `hrm_public` не має доступу до `comp` і `reports`.
- **Психологія.** Не торкаємося.

## Розглянуті підходи

- **Рахувати на льоту з Org, як кабінет.** Відхилено в ADR-0022: немає історії штатного розпису й атрибутів.
- **SQL-подання над схемами модулів з окремою роллю БД (RFC, правило 2).** Відхилено в ADR-0022: роль бачила б
  військові дані й гроші.
- **Заморожувати закритий місяць повністю.** Так було в першій редакції. Відхилено після рев'ю: звільнення, внесені в
  1С після 5-го числа, губилися б назавжди. Заморожуємо лише те, чого Org не відновить.
- **Приховування в пам'яті над рядками знімка.** Рік за підприємство з 10 тис. людей — сотні тисяч рядків на запит.
  SQL повертає лічильники, Platform отримує перевантаження над ними.
- **Поріг приховування для відсутностей за видами.** Розглянуто: різні відсутні особи кожного виду ≥ 5. Відхилено на
  користь загального рівня (див. «Приховування»).
- **Метрики й алерти в HR Admin, як у RFC.** Цикл графа Reports ↔ HR Admin.
- **Алерт на кожного працівника нижче діапазону.** Лист з поіменним окладом — канал витоку. Алерт рахує кількість.
- **Задачі `control_task` HR Admin для алертів.** HR Admin залежав би від Reports.
- **Адресати за ролями з налаштувань.** Відхилено: адресат — власник дозволу перегляду в області алерту, тоді
  видимість і адресати не розходяться.

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **RFC, розділи 2 і 5; SDR-0001.** Нарахувань у цьому зрізі немає; коли з'являться — у `comp`, а не `org.payroll_fact`
  (ADR-0021). `metric_alert` — у `reports`. Reports не читає чужих схем (ADR-0022).
- **RFC: «HR Admin відповідає за правила розрахунку й алерти».** Правила записано тут, виконують Reports і Compensation.
- **БВ-9, БВ-14 (ФОП вище бюджету, вакансія > 60/90, строк бронювання).** Відкладено або покрито наявними механізмами
  (див. «Не цілі»).
- **БВ-12, «планова чисельність».** Ставки штатного розпису (`Σ rate`), не бюджет ФОП.
- **БВ-12, «ССЧ».** Середня чисельність за днями, не статистична методика (Q-168).
- **БВ-12, «відсутності», «військовий облік».** Без поділу відсутностей за видами (Q-169); військові лічильники — лише
  за підприємством.
- **БВ-14, «плинність підрозділу на 5 % вища за середню».** 5 процентних пунктів проти підприємства за 12 місяців, лише
  підрозділи із середньою чисельністю ≥ 10 (Q-160).
- **БВ-12, «середня зарплата».** Оклад за повну ставку, округлений до 100 грн, лише посада × підприємство (Q-155).
- **Прототип, причина «Мобілізація 21 %».** Такої причини в довіднику Onboarding немає навмисно (Q-159).
- **Кабінет керівника.** Рання плинність — 90 днів замість 183; середня чисельність за днями замість середнього на
  кінець місяців (Q-56, Q-160, Q-168).
- **Аналітика звільнень.** Поріг переїжджає з `offboarding.analytics-min-group` у `platform.analytics-min-group`.

## Розподіл на PR

Кожен PR містить `openapi/hrm.json`, тести й зелений `./build.sh verify`.

**PR 1 — «Знімки й метрики».**

- ADR-0021, ADR-0022 і цей TDD;
- Org: міграція `MetricDimensions`, колонки імпорту, `IMetricFacts`, `IAbsenceFacts`; зразок імпорту з новими
  колонками;
- Platform: `SmallCellSuppression.HiddenCells`, `AnalyticsSettings`; Settings: `platform.analytics-*`, перенесення
  порога Onboarding;
- Onboarding `IExitFacts`, Recruiting `IVacancyFacts`, HR Admin `IMilitaryAggregates`;
- модуль Reports: таблиці знімків, `SnapshotBuilder`, `SnapshotCalculator`, `SnapshotWriter`, обробник `org.imported`,
  API метрик із приховуванням;
- дозволи `reports.metrics.*`, `reports.snapshot.manage`; тогли `reports`, `reports.hr-metrics`, `reports.military`;
  джоби `reports-snapshot`, `reports-retention`; ребра графа PR 1.

**PR 2 — «Оклади й алерти»** (залежить від PR 1).

- модуль Compensation: схема `comp`, порт `ISalaryRangeSource` (`file`, `stub`), імпорт діапазонів, `ISalaryFacts`,
  `IEmployeeDirectory.FindByExtRef`, знімок окладів, `getSalaryStats`, `listBelowSalaryRange`, `listSalaryRanges`,
  `ICompensationSignals.BelowRangeCounts`;
- `metric_alert`, `AlertEvaluator` з чотирма правилами, `acknowledge`, вхідні `reports.alert`;
- Access `FindUsersByPermissionForEnterprise`; події й шаблони Notifications (лише в застосунку);
- дозволи `reports.alert.*`, `comp.*`; тогли `reports.alerts`, `comp`, `comp.salary`; джоби `comp-*`; ребра PR 2.

## Розгортання і відкат

- **Local і CI.** Міграції лише додають (Org — колонки; Reports і Compensation — схеми; Settings — тогли й
  налаштування, `on conflict do nothing`; Access — дозволи; Notifications — шаблони `reports.*`). Виняток — ключ
  `offboarding.analytics-min-group`: міграція спершу копіює його значення в `platform.analytics-min-group`, потім
  видаляє. LocalSeeder вмикає тогли, завантажує діапазони із заглушки, ставить `reports.critical-functions = mech` і
  запускає бекфіл. Зразок оргструктури (`GENERATE_SAMPLES=1`) отримує сегменти, функції, типи зайнятості й звільнених з
  `exit_basis` за 24 місяці. Усі дані вигадані.
- **PredProd/Prod.** Тогли вимкнені. Порядок: (1) `reports` + `reports.hr-metrics` (історія наближена); (2) `comp` +
  `comp.salary` після першого файлу діапазонів; (3) `reports.alerts` після налаштування критичних функцій і порогів;
  (4) `reports.military` лише разом з `hr-military`.
- **Відкат.** Вимкнути тогл: ендпоінти дають 404, джоби нічого не роблять, вхідні порожні. Дані лишаються. Після
  ввімкнення знімок наздоганяє, алерти перевіряються наново без дублів (частковий унікальний індекс). Відкат PR 1 з
  поверненням коду Onboarding потребує повернути ключ `offboarding.analytics-min-group` (міграція `Down` копіює назад).

## Перевірка

- **Юніт:**
  - `SnapshotCalculator`: прийом проти переведення; звільнення й переведення того самого дня; два звільнення особи в
    один день — одне; сумісництво у двох клітинках і в одній (середня чисельність без подвоєння); межі Києва
    (`FakeTimeProvider`); відсутності на межі місяця; пізній прийом у закритому місяці (`late_mapped`);
  - формули на таблицях-прикладах: середня чисельність за кварталом, плинність з поділом, рання плинність з
    переведенням між підрозділами (клітинка прийому), укомплектованість з перезаповненою одиницею;
  - мапи виду звільнення: пріоритет справи над підставою 1С;
  - `SmallCellSuppression.HiddenCells`: збіг з рядковою версією на випадкових даних (ховає не менше), доповнення,
    віднімання кварталу з місяців; військова ієрархія підприємство → сегмент → разом;
  - валідатори: недозволений фільтр чи глибина для чутливої метрики → `hr_metric_filter_not_allowed`;
  - правила алертів: межі порогів (рівно 85 %), мінімальні ставки, середня чисельність < 10;
  - валідатори рядків діапазонів; детермінованість заглушки; білий список ключів шаблонів `reports.*`.
- **Інтеграційні (Testcontainers):**
  1. Імпорт Org з новими колонками → `IMetricFacts` віддає виміри. Конфлікт сегмента → помилка рядка.
  2. Бекфіл 24 місяців → закриті місяці з `approximate`, `military: null`. Повторний імпорт Org зі зміненим штатним
     розписом не змінює `staffing_rate` закритого місяця, а змінює відкритий.
  3. Звільнення з датою в закритому місяці, внесене після закриття → наступна ніч змінює `turnover` того місяця;
     заморожена прив'язка штатних одиниць лишається.
  4. `org.imported` → перебудова лише відкритих місяців; одночасна ручна → 409.
  5. `turnover`, `cut=department`: числа збігаються з `OrgMetrics` на тих самих даних. Мала клітинка поділу —
     `suppressed`, і друга найменша теж. `cut=position` для `exit_reasons` → 400.
  6. Аналітика звільнень Onboarding і `exit_reasons` Reports використовують той самий поріг після зміни
     `platform.analytics-min-group`.
  7. `hrbp` без `reports.metrics.military` → `military: null`, `metric=military` → 403. `military_lead` з областю
     підприємства → лічильники й запис `access_log`; з областю піддерева → 404.
  8. Продуктивність: 10 тис. працівників × 36 місяців — `getHrMetricValues` за рік з розрізом за підрозділом p95 ≤
     500 мс; нічний прохід з повним перезаписом ≤ 3 хв.
  9. Діапазони: `.xlsx` і `.json` дають той самий результат; `dryRun` нічого не змінює; втрата > 20 % без
     `confirmDeletes` → 409. Пізній файл з `valid_from` у минулому змінює `below_range` закритого місяця.
  10. `listBelowSalaryRange` пише `access_log` до відповіді; збій журналу → 503 без даних.
  11. Алерти: два нічні запуски → один алерт і одне повідомлення. Умова зникла → `closed`. `acknowledged` не дає
      повторних повідомлень.
  12. `staffing-critical`: `hr_admin` з областю «все» й `hrbp` з областю `Enterprise` підприємства отримують
      повідомлення й вхідну дію; `hrbp` з областю піддерева — ні, і в `listHrMetricAlerts` алерту не бачить.
  13. Тогли вимкнено → 404, порожні вхідні, джоби повертають 0. Заглушка Compensation у `Production` → хост не
      стартує.
- **Архітектурні:** нові ребра лише з таблиці; HrAdmin не посилається на AiTasks і Reports; `ISalaryFacts` — лише
  Compensation, `IMilitaryAggregates` — лише Reports; у `reports` немає сум; контракти Compensation і `IVacancyFacts`
  без сум; `[Sensitive]` на сумах `comp` і `exit_reason`; сирий SQL `delete`/`COPY` лише в `SnapshotWriter` і
  `CompBulkWriter`; кожен ендпоінт має дозвіл і тогл; події з `[IntegrationEvent]` без сум та імен.
- **Наскрізно (API).** У Local сценарій «зразки → бекфіл → `getHrMetricSummary` → алерт `staffing-critical` у вхідних
  `hr_admin` → `getSalaryStats`» проходить у тесті `HrMetricsEndToEnd`.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Підрозділ: ставок 10, зайнято 8,5 FTE | `getHrMetricValues?metric=staffing_rate` | `85.0` |
| 2 | Середня чисельність за рік 200, звільнень 30 (18 за власним бажанням, 9 за ініціативою роботодавця, 3 невідомо) | `metric=turnover&period=year` | `total 15.0`, `voluntary 9.0`, `involuntary 4.5`, `unknown 1.5` |
| 3 | Працівника перевели в інший підрозділ | знімок місяця | звільнення немає |
| 4 | Клітинка «підрозділ А», 3 звільнення за власним бажанням | `metric=turnover&cut=department` | `voluntary: {value: null, suppressed: true}`, і ще одна найменша складова теж прихована |
| 5 | Місяць 2026-11 закрито 2026-12-05 | 2026-12-10 імпорт Org зі зміненим штатом і звільненням з датою 2026-11-20 | `staffing_rate` 2026-11 не змінився; `turnover` 2026-11 враховує звільнення; `monthStatus: closed` |
| 6 | Функцію `mech` налаштовано критичною, укомплектованість на підприємстві 81 % | нічна джоба | один алерт `staffing-critical` з `enterprise_id`; повідомлення й вхідну дію отримують `hr_admin` з областю «все» й `hrbp` з областю цього підприємства, а `hrbp` з областю піддерева — ні; другий запуск нічого не додає |
| 7 | 3 оклади нижче мінімуму в підрозділі | нічна джоба | алерт `below-salary-range` з `value: 3` для `cnb`; у тексті немає ПІБ і сум |
| 8 | `cnb` відкриває список нижче діапазону | `listBelowSalaryRange` | ПІБ і оклади; рядок `access_log` записано раніше відповіді |
| 9 | Журнал доступу недоступний | `getSalaryStats` | 503 `access_log_unavailable`, даних немає |
| 10 | `hiring_manager` з `org.salary.read` | `getSalaryStats` | 403 |
| 11 | Посада з 7 працівниками на підприємстві | `getSalaryStats?cut=position&enterpriseId=` | `n: 7`, `mean`, `median`, `min`, `max` кратні 100; посада з 4 — `suppressed` |
| 12 | `hrbp` без військового дозволу | `getHrMetricSummary` | `military: null` |
| 13 | Запит `exit_reasons` з `cut=position` | `getHrMetricValues` | 400 `hr_metric_filter_not_allowed` |

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md), розділ «HR-метрики й ФОП»):

1. **Q-155.** «Зарплата» в метриці за посадою: оклад за повну ставку чи нарахування.
2. **Q-158.** Зарплатні діапазони: де ведуться, за посадою чи грейдом, по підприємствах.
3. **Q-159.** Добровільна й недобровільна плинність; причина «мобілізація»; хто «ветеран».
4. **Q-160.** Рання плинність: вікно й поріг; «на 5 % вища за середню».
5. **Q-161.** Критичні функції.
6. **Q-162.** Хто бачить які метрики й алерти, зокрема рівня підприємства.
7. **Q-164.** Ретенція знімків окладів; шифрування сум або окрема роль БД для `comp`.
8. **Q-165.** Сегмент, функція й тип зайнятості в 1С.
9. **Q-166.** Історія штатного розпису за минулі місяці.
10. **Q-167.** До якого числа 1С виправляє попередній місяць; до відповіді діє правило «Пізні виправлення».
11. **Q-168.** Середня чисельність за днями чи статистична ССЧ.
12. **Q-169.** Чи потрібні відсутності за видами і військові лічильники нижче рівня підприємства.
13. Відкладено разом з ФОП: Q-156, Q-157, Q-163. Пов'язані: Q-11, Q-33, Q-53, Q-55, Q-56, Q-82, Q-89, Q-143.

**Технічні ризики.**

- **Імпорт Org без звільнених і без `exit_basis`.** Плинність занижена, поділ — «невідомо». `sources` і частка
  `unknown` показують це явно.
- **Нічний перерахунок усіх місяців.** Оцінка в «Побудова знімка»; тест продуктивності міряє його на CI.
- **Розмір знімків.** До 3 млн рядків `employment_month` на 50 тис. працівників і 60 місяців. Ключі готові до
  партиціювання за правилом RFC (5 млн).

## Зміни після рев'ю дизайну

Незалежне архітектурне рев'ю 2026-12-11; усі зауваження прийнято.

- **Пізні виправлення 1С (блокер).** Закриття місяця заморожує лише довідники, FTE й штатну одиницю відносин, оклади й
  військові лічильники. Датовані факти перераховуються щоночі для всіх збережених місяців; є оцінка вартості й
  `facts_hash`. Правило записано до відповіді на Q-167.
- **Адресати алертів підприємства (блокер).** `metric_alert.enterprise_id`; новий
  `IAccessDirectory.FindUsersByPermissionForEnterprise`; HRBP з областю піддерева алертів підприємства не бачить.
  Адресати — власники дозволу перегляду, налаштування `reports.alert.recipients.*` прибрано. Критерій 6 виправлено.
- **Приховування в SQL.** Перевантаження `SmallCellSuppression.HiddenCells` над лічильниками; для кожної метрики
  вказано набір рядків. Період `r12` в API прибрано.
- **Віднімання.** Чутливі метрики — один розріз, лише фільтр підрозділу на фіксованих глибинах. Військові лічильники —
  лише за підприємством з перевіркою ієрархії. Відсутності без видів. Оклади округлено до 100 грн, лише посада ×
  підприємство, без «разом» і без окремого порога для мінімуму й максимуму.
- **Формули.** Середня чисельність за днями з об'єднанням днів особи; звільнення — різні `(person_id, left_on)`; рання
  плинність — у клітинці прийому.
- **`OrgImported` уже є.** Reports слухає `org.imported` і перебудовує відкриті місяці; хибне твердження про
  `OrgSynced` прибрано.
- **Обсяг на двох людей і два PR.** Відкладено бюджет, нарахування, контроль ФОП, публікацію, AI-аналіз, роль
  `finance`, алерти «ФОП вище бюджету» й «вакансія > 60/90», `comp-sync`, `reports.v_*`, «відхилити» й
  `alert_mute`, email-дайджест, `r12` в API. Правило чинників для майбутнього зрізу ФОП записано в «Не цілях».
  ADR-0021 звужено.
- **Дрібні.** Спільні `platform.analytics-min-group` (замість `offboarding.analytics-min-group`) і
  `platform.analytics-month-close-day`; область — за поточним деревом; `ListSpans` — keyset за `person_id`; бекфіл
  без військових лічильників; `IVacancyFacts` без `Salary` з тестом; ручна перебудова закритого місяця — аудитований
  `snapshot_run` (ADR-0022 узгоджено); `getHrMetricValues` — одна метрика, словник складових.

## Відхилення в реалізації PR 1

Реалізація PR 1 «Знімки й метрики» (2026-12-11). Що зроблено інакше, ніж описано вище, і чому.

**Знімки.**

- **Стан місяця — останній успішний рядок `snapshot_run`** (`open` чи `closed`) з хешем фактів і позначками
  наближеності; окремої таблиці стану немає. Тому ретенція журналу побудов (365 днів) не видаляє останній успішний
  рядок кожного збереженого місяця.
- **Нова колонка `snapshot_run.military_counted`.** Військові лічильники місяця можуть бути відсутні не лише в бекфілі
  (тогл `reports.military` чи шлюз `hr-military` вимкнено). Тоді API віддає `military: null` без позначки
  `approximate`. Закритий місяць зберігає лічильники дня закриття.
- **Ручна перебудова асинхронна.** `POST /snapshots/{month}/rebuild` в одній транзакції пише аудитований рядок
  `snapshot_run` (`building`, виконавець, причина) і внутрішню подію `reports.snapshot-rebuild-requested`; будує
  обробник Reports. 409 `hr_snapshot_running` — замок зайнятий (перевірка за `pg_locks`, без захвату) або вже є рядок
  `building` (частковий унікальний індекс `ux_snapshot_run_building`: щонайбільше один). Рядок `building`, старший за
  30 хв, закривається як `failed` з `error_code = build_timeout`. Якщо замок зайнятий під час обробки, диспетчер
  повторить доставку пізніше. Закритий місяць будується з поточних довідників (позначка `structure`), військові
  лічильники лишаються.
- **Правила активності, прийому й переведення продубльовано в `SnapshotCalculator`.** `OrgMetrics` — internal в Org,
  тож Reports має копію тих самих правил. Ризик розходження покривають юніт-тести (переведення, звільнення того самого
  дня, сумісництво). Автоматичного звіряння чисел `turnover` з кабінетом керівника (сценарій 5) у PR 1 немає.
- **Контракти фактів Org.** `IAbsenceFacts.ListAbsenceDays(from, to, today, longAbsenceDays, after, take)` віддає готові
  дні відсутності за місяць (`range_agg` в SQL Org) і ознаку довгої відсутності на кінець місяця, а не сирі інтервали.
  `IMetricFacts.ListSpans` бере вікно `[from − 1 день, to + 1 день]`: так `IsLeaving` і справжній прийом бачать
  сусідні відносини особи.
- **`vacancy_month.hired`** — поточна `HiredCount` вакансії: історії прийомів за датою в Recruiting немає (Q-171).
- **Перший нічний прохід.** Бекфіл виконується, поки збережено лише відкриті місяці (напр. імпорт Org трапився до
  першої ночі), а не лише за порожнього журналу.
- **Військові лічильники.** `liable` = `conscript` + `liable` + `reservist` (Q-170). Лічильники беруться з поточного
  стану записів на кінець місяця (для поточного — на сьогодні). Знімок пише `audit.access_log` із сутністю
  `military_enterprise` і дією `aggregate_read`, а не `military_aggregate_read`: колонка `action` має 16 символів.
  Перегляд в API пише сутність `reports_military` з дією `view`.

**Приховування.**

- **`HiddenCells` за однакової найменшої кількості ховає всі такі клітинки** (рядкова версія ховає одну). Це обережний
  бік, тому властивість «ховає не менше» виконується завжди. Її перевіряє тест на 900 випадкових наборах.
- **Сітка чутливої метрики** (`GridSuppression`). Додаткове приховування діє між клітинками кожної складової і, для
  адитивних складових (види плинності, причини звільнення), між складовими клітинки. Воно повторюється, доки в жодній
  групі не лишиться рівно одна прихована непорожня клітинка. «Разом» перевіряється порогом і доповненням (область мінус
  фільтр). `absence` і `early_turnover` не адитивні: для них діє лише приховування між клітинками.
- **Види плинності** віддаються лише за трьох умов: є `reports.metrics.exits`; області `reports.metrics.read` і
  `reports.metrics.exits` збігаються; запит у межах обмежень чутливих метрик. Тоді клітинки розрізу `department`
  будуються як у чутливих метрик (найближча дозволена глибина). В інших випадках у `values` є лише `total`, без
  помилки.
- **Військова ієрархія.** Групи: підприємства сегмента, сегменти щодо «разом» і всі підприємства щодо «разом».
  Приховування рахується над підприємствами, які користувач бачить. Фільтр `enterpriseId` чи `segment` ховає «разом»,
  якщо прихований відповідний вузол. Показане значення (клітинка чи «разом») ховається також, якщо воно мале
  (1…поріг − 1) або відрізняється від значення того самого вузла повної ієрархії (фільтр відрізав частину вузла).
  `cut=segment` з `enterpriseId` — 400 `hr_metric_filter_not_allowed`.
- **Клітинка «решта».** Рядки поза клітинками розрізу `department` (особи, прикріплені прямо до підрозділу фільтра чи
  до вузлів вище глибини клітинок, рядки без шляху в дереві місяця) — окрема клітинка, яка не потрапляє у відповідь,
  але бере участь у приховуванні чутливих метрик як звичайна: мала — прихована й рахується в правилі «рівно одна
  прихована».
- **Квартал і рік.** Місяць (квартал) складової вважається прихованим, якщо його ховає відповідь за цей місяць
  (квартал) з тими самими розрізом і фільтром з будь-якої причини: поріг, додаткове приховування між клітинками чи
  між складовими. Тому сітка підперіоду рахується тим самим алгоритмом. Значення на дату (`absence.long`) належить
  останньому місяцю періоду.

**API.**

- `vacancies`: розрізи — лише `none`, `enterprise`, `segment`, `department`; фільтри — `departmentId`, `enterpriseId`,
  `segment`. Посади й функції у вакансії знімка немає.
- `exit_reasons`: складові — коди причин справ Onboarding (у каталозі лише `known_share`, бо коди динамічні), значення —
  кількість звільнень; `undisclosed` не віддається.
- `cut=none` → `cells: []`. Розріз `department` віддає всі клітинки-підрозділи: клітинка без рядків показує 0 для
  лічильників і `null` для відсотків.
- Огляд із `enterpriseId` бере чутливі секції з клітинки розрізу `enterprise` (там те саме приховування). Недозволений
  фільтр підрозділу для чутливої секції дає `null`, а не 400. `departmentId` разом з `enterpriseId`: підрозділ цього
  підприємства — чутливі секції за підрозділом, іншого — `null`. `military` в огляді показується лише без
  `departmentId`.
- Текстові виміри (`segment`, `function`, `category`, `employment_type`) фільтруються й групуються без урахування
  регістру. Ключ категорії (фільтр, клітинка розрізу, `key` у `/dimensions`) — у нижньому регістрі, назва (`label`) —
  як в імпорті.
- `exit_reasons.known_share` клітинки чи «разом» з 1…поріг − 1 різних звільнених осіб — прихований.
- Нові коди: `hr_metric_department_not_found` (404, підрозділ поза областю чи відсутній) і
  `hr_metric_enterprise_not_found` (404: `military` без області «все» чи «підприємство», або підприємство поза
  областю). `metric=military` з вимкненим тоглом `reports.military` дає 404 `feature_disabled`.
- Запити однієї відповіді метрики (`values`, `series`, `summary`, `dimensions`) виконуються в одній транзакції
  `REPEATABLE READ READ ONLY`.
- Межі налаштувань у коді: `reports.max-cells` 1…5000, `reports.snapshot-retention-months` 13…240 (через API не
  редагується). Некоректне значення замінюється значенням за замовчуванням із попередженням у журналі (лише ключ).

**Не зроблено в PR 1.**

- Тест продуктивності (сценарій 8: 10 тис. працівників × 36 місяців, p95 ≤ 500 мс). Запити set-based: COPY, один прохід
  за фактами з keyset-сторінками, метрики в SQL з `GROUPING SETS`. Заміри — окремою задачею.
- Валідатори запиту (`hr_metric_filter_not_allowed`, глибини) перевірено інтеграційними тестами, а не юніт-тестами:
  `MetricService` — internal.

## Зміни API для фронтенду (PR 1)

- Група `/api/v1/reports/hr-metrics`, тогли `reports` і `reports.hr-metrics` (вимкнено → 404 `feature_disabled`),
  `Cache-Control: no-store`.
- `getHrMetricValues` → `HrMetricValuesResult`: `metric`, `period`, `anchor` (`YYYY-MM`, перший місяць періоду), `cut`,
  `monthStatus` (`open` | `closed` | `missing`), `builtAt`, `approximate[]`, `cells[]` (`key`, `label`, `values`),
  `total` (`HrMetricTotalDto` з `values`). `values` — словник «складова → `SuppressedValueDto {value, suppressed}`».
  Ключ клітинки: id підрозділу, підприємства чи посади, або код виміру (`unknown` — «Не вказано»).
- Складові: `headcount`, `fte`, `headcount_avg` — `value`; `staffing_rate` — `value`, `planned`, `filled`;
  `vacancies` — `open`, `openings`, `avg_age_days`, `over_60`, `over_90`; `turnover` — `total` і, лише з
  `reports.metrics.exits`, `voluntary`, `involuntary`, `unknown`; `early_turnover` — `rate`; `exit_reasons` — коди
  причин і `known_share`; `absence` — `rate`, `long`; `military` — `liable`, `reserved`, `reserved_ending_60`,
  `mobilized`, `demobilized_active`.
- `getHrMetricSeries` → `HrMetricSeriesResult {metric, points[]}`, точка — `HrMetricSeriesPointDto {month,
  monthStatus, approximate[], values}`; `from`/`to` — `YYYY-MM`, за замовчуванням останні 12 місяців, не більше 60.
- `getHrMetricSummary` → `HrMetricSummaryDto`: `period`, `anchor`, `monthStatus`, `builtAt`, `approximate[]`, `sources`
  (`HrMetricSourcesDto {orgImportedAt, absencesImportedAt, lateMapped}`). Секції: `workforce` (метрика → складові),
  `exits` (`turnover` — види, `early_turnover`, `exit_reasons.known_share`), `absence`, `military`. Без дозволу секція
  дорівнює `null`.
- `listHrMetricDimensionValues` → `HrMetricDimensionValueDto[] {kind, key, label, parentKey, depth}`; `kind` —
  `department`, `enterprise`, `position`, `segment`, `function`, `category`, `employment_type`; до 50 значень. Для
  фільтра передається `key` (для `category` — у нижньому регістрі; регістр фільтра не важить), показується `label`.
- `listHrMetricSnapshots` → `HrSnapshotRunPage {items, nextCursor}`, `HrSnapshotRunDto {id, month, status, trigger,
  approximate, lateMapped, militaryCounted, startedAt, finishedAt, byUserId, reason, errorCode}`.
- `rebuildHrMetricSnapshot` → 202 `HrSnapshotRebuildAccepted {runId, month}` (нова схема). Коди:
  `hr_snapshot_month_invalid` (400, ще й поза ретенцією), `hr_snapshot_reason_required` (400),
  `hr_snapshot_running` (409, `Retry-After`). Стан перебудови — у `listHrMetricSnapshots`.
- Нові коди помилок: `hr_metric_department_not_found`, `hr_metric_enterprise_not_found` (обидва 404).
- Після рев'ю PR 1: `metric=military&cut=segment&enterpriseId=…` — 400 `hr_metric_filter_not_allowed`; більше
  клітинок приходить як `suppressed` (клітинка «решта», квартал і рік, військові клітинки з фільтром,
  `exit_reasons.known_share` малої групи); огляд з `departmentId` іншого підприємства, ніж `enterpriseId`, — `exits` і
  `absence` = `null`; `rebuildHrMetricSnapshot` — 409, доки є будь-який рядок `building`; завислий рядок отримує
  `status = failed`, `errorCode = build_timeout`; збережений закритий місяць вимагає причини, навіть якщо за датою
  ще відкритий. Схеми OpenAPI не змінились.

## Зміни після рев'ю PR 1

Незалежне рев'ю реалізації PR 1 (2026-12-11); усі зауваження прийнято.

- **Військові лічильники з фільтром (блокер).** `cut=segment` з `enterpriseId` відкривав мале підприємство
  відніманням. Тепер — 400. Будь-яке показане значення, мале чи не рівне вузлу повної ієрархії, ховається.
- **Залишок «разом − Σ клітинок» (блокер).** SQL повертає клітинку «решта» (рядки поза клітинками розрізу
  `department`). Вона бере участь у сітці чутливих метрик (`turnover` з видами, `exit_reasons`, `absence`,
  `early_turnover`) і не показується.
- **Віднімання між періодами.** Квартал і рік ховають складову, якщо її місяць (квартал) ховає відповідь за цей
  підперіод з будь-якої причини, зокрема додатковим приховуванням між складовими.
- **Регістр категорії.** Порівняння й групування текстових вимірів — `lower()` в SQL. `/dimensions` віддає ключ, який
  працює як фільтр.
- **Розріз за підрозділом.** Спершу мапа (місяць, підрозділ) → клітинка над `department_month`, потім хеш-з'єднання
  зі знімком за (місяць, підрозділ). LIKE більше не виконується на кожен рядок знімка.
- **Замок і черга перебудов.** `IsRunning` дивиться в `pg_locks` і не захоплює замок. Нічна джоба (Worker) повторює
  прохід до 6 разів через 5 хв, поки замок зайнятий, і не пропускає ніч. Частковий унікальний індекс
  `snapshot_run(status) where status = 'building'` (міграція `SnapshotRunBuildingUnique`). Його порушення — 409.
  Завислі рядки `building` (> 30 хв) закриваються як `failed` (`build_timeout`) нічним проходом і перед новою ручною
  перебудовою.
- **Закритий лишається закритим.** Якщо день закриття перенесли пізніше, збережений закритий місяць не відкривається.
  Ніч лише перераховує датовані факти, а ручна перебудова потребує причини.
- **Дрібні.** `tenure_start` — найраніший початок відносин особи за всю історію Org (`MetricSpan.FirstStart`), тож не
  залежить від вікна побудови. Хеш фактів (той самий SHA-256 канонічного тексту) рахує `IncrementalHash` по рядках.
  Відсутності читаються з Org за місяцем плану, а не за все вікно. Огляд не відкидає мовчки `enterpriseId` поруч із
  `departmentId`. Запити відповіді йдуть у транзакції `REPEATABLE READ READ ONLY`. `known_share` малої групи
  прихований.
- **Тести.** Інтеграційні тести відновлюють попередній стан тоглів, зокрема їх відсутність. Тести з «машиною часу»
  будують місяці 2018–2019 років, шукають свої рядки журналу за часом запуску й прибирають ці місяці.
- **Відхилення від рев'ю.** `hr_metric_filter_not_allowed` лишається 400, як в усьому API метрик і в розділі
  «Приховування», а не 422.

## Відхилення в реалізації PR 2

Реалізація PR 2 «Оклади й алерти» (2026-12-11). Що зроблено інакше, ніж описано вище, і чому.

**Compensation.**

- **`importSalaryRanges` без `Idempotency-Key`.** Ендпоінт приймає multipart, а ADR-0019 (архітектурний тест
  `IdempotencyRules`) забороняє ключ на файлових ендпоінтах. Повтор безпечний: імпорт — повна заміна чинних діапазонів
  джерела, є `dryRun`. Тест `CompensationRules` перевіряє, що ключа немає саме тут.
- **Замінені діапазони не видаляються.** `salary_range` має `replaced_at` і `replaced_by_import_id`; унікальність
  діє лише для чинних — частковий індекс `ux_salary_range_active` на `(source, coalesce(position_id::text, grade),
  coalesce(enterprise_id::text, ''), valid_from) where replaced_at is null` (сирий SQL у міграції `Initial`). Замінені
  стираються ретенцією через `comp.salary-retention-months` (60) від заміни, `import_run` — через 365 днів.
- **`salary_month.closed`.** Нова колонка: ознака, що місяць заморожено в день `platform.analytics-month-close-day`.
  Закритий місяць не перебудовується, `range_min` і `below_range` перераховуються для всіх місяців (після рев'ю —
  див. «Зміни після рев'ю PR 2»: у транзакції побудови й набором, імпорт — лише змінені ключі).
- **Діапазони за грейдом зберігаються, але не порівнюються.** В Org немає грейду посади чи працівника, тому
  `below_range` рахується лише за діапазонами посади: спершу діапазон підприємства, потім загальний (Q-173).
- **Параметр `source`** — код джерела Org, у якому шукаються `position_ext_ref` і `enterprise_ext_ref` (за
  замовчуванням `Compensation:Source`, `file:org`). Формат `^[a-z0-9][a-z0-9:_-]{0,63}$`, інакше 400
  `comp_import_bad_source`. Помилки рядка — коди `missing_key`, `position_and_grade`, `bad_date`, `bad_amount`,
  `range_order`, `position_not_found`, `enterprise_not_found`, `enterprise_out_of_scope`, `duplicate`, `too_long` (без
  сум).
- **Пробний запуск пише рядок `import_run`** з `dry_run = true` (і `enterprise_ids` імпортера з областю
  «підприємство», див. «Зміни після рев'ю PR 2»). Відповідь 409 `confirmation_required` (заміна прибирає
  більше `comp.delete-max-percent` чинних ключів) нічого не пише; розширення відповіді — `lost`, `existing`,
  `maxPercent`.
- **`comp.import` з областю «підприємство»** замінює лише діапазони своїх підприємств. Рядки без підприємства чи з
  чужим — помилка `enterprise_out_of_scope`. Область підрозділу — 403.
- **Статистика.** `asOf` у майбутньому чи не `YYYY-MM`, неправильний `cut` чи пара фільтрів — 400
  `comp_salary_stats_invalid`; підприємство поза областю — 404 `comp_enterprise_not_found`. Рядок журналу доступу —
  сутність `comp_aggregate` з id підприємства (для `cut=enterprise` — по рядку на кожне показане підприємство), дія
  `view`; у `details` — розріз, місяць, фільтр і кількість клітинок. Округлення робить SQL, `SalaryStatsRules`
  повторює його для юніт-тестів.
- **Нижче діапазону** читає останній збережений місяць знімка (поле `month` у відповіді). Підрозділ поза областю — 404
  `comp_department_not_found`. Журнал доступу — `comp_below_range`, дія `list`, по рядку на кожні показані відносини
  (для порожньої сторінки — один рядок з `Guid.Empty`), до читання ПІБ.
- **Нові контракти Org:** `ISalaryFacts.List(asOf, afterEmploymentId, take)` (keyset, до 5000), а також
  `IEmployeeDirectory.FindByExtRef` і `ListExtRefs` (посади й підприємства джерела) для імпорту й заглушки.
- **`IAccessDirectory.FindUsersByPermissionForEnterprise`** має реалізацію за замовчуванням в інтерфейсі (область «все»)
  для інших реалізацій; `AccessDirectory` реалізує повне правило TDD.
- **Суми в DTO** (`SalaryRangeDto`, `SalaryStatsCellDto`, `BelowSalaryRangeRowDto`, `SalaryRangeRow`, внутрішній
  рядок статистики) і в контрактах Org (`SalaryFact.SalaryFullRate`, `StaffingUnitInfo.Salary`) позначено
  `[Sensitive]`, `ToString()` записів їх не друкує.

**Алерти.**

- **Адресатів рахує Notifications.** `IMetricAlertDirectory.Get` віддає дозвіл адресатів (`reports.alert.read` чи
  `reports.alert.pay`), підприємство й підрозділ. Notifications викликає `FindUsersByPermissionForEnterprise` (алерт
  підприємства) чи `FindUsersByPermission` (алерт підрозділу). Reports для алертів Access не викликає.
- **Коли оцінюються правила.** Нічна джоба `reports-snapshot` після знімка викликає `IReportsJobs.RunAlerts`: подія
  `reports.snapshot-built` буває лише за змін знімка, а оклади нижче діапазону (04:10) змінюються й без неї. Обробник
  `reports.snapshot-built` теж оцінює правила, якщо перебудовано поточний місяць. Оцінка йде в одній транзакції під
  `pg_advisory_xact_lock`.
- **Тогли.** `reports.alerts` вимкнено — правила не оцінюються, наявні алерти не закриваються. `comp` чи `comp.salary`
  вимкнено — правило `below-salary-range` вважається вимкненим: відкриті алерти закриваються з `rule_disabled`.
- **Знімка окладів місяця ще немає** (новий місяць до нічної побудови `comp-salary-snapshot`, а Reports уже
  перебудував його через `org.imported` чи вночі): `BelowRangeCounts` повертає `null`, правило `below-salary-range`
  вважається збоєм — його алерти без змін, а не «умова зникла».
- **Адресати й глядачі `below-salary-range`** — власники `reports.alert.pay`, у яких ще й `comp.salary.read` з
  областю, що охоплює підрозділ (`HrMetricAlertNotice.AlsoRequired`; у Reports — перетин областей).
- **Числа.** `value` і `threshold` — відсотки з одним знаком або кількість окладів (поріг 0). Для `turnover-above-avg`
  `threshold` = плинність підприємства + `reports.alert.turnover-delta-pp`. Плинність r12 рахується за наявними
  місяцями знімка з (поточний − 11) по поточний; знаменник середньої чисельності — дні лише цих місяців (поточний —
  до сьогодні), пропуск у вікні його не роздуває; підрозділи — глибини `reports.alert.department-depth` з піддеревом, як розріз
  `department`. `early-turnover` — те саме вікно когорти, що й метрика `early_turnover` поточного місяця.
- **`details`** — JSON з білого списку ключів (`function`, `cohort`, `avgHeadcount`, `enterpriseRate`, `plannedRate`).
- **Назва функції.** В Org функція — лише код, тому повідомлення й API показують код функції (Q-174).
- **Вхідні** показують лише алерти зі статусом `open`; «узято до відома» прибирає дію.
- **Повідомлення** — лише в застосунку, шаблони `reports.alert-<код правила>` (міграція Notifications
  `ReportsAlertTemplates`); email немає (Q-175). Закриття видаляє лише непрочитані повідомлення й надсилає їхнім
  адресатам `inboxChanged` у реальному часі.
- **`metric_alert` аудитується** (`ShouldAudit`): «узято до відома» й закриття видно в журналі змін. Закриті алерти
  стираються `reports-retention` через 1095 днів від закриття.
- **Подія `reports.alert-opened`** несе рядок `Code` (код правила). Архітектурний тест подій Reports дозволяє лише його.

**Local.** Сід вмикає тогли `reports.alerts`, `comp`, `comp.salary`, завантажує діапазони заглушки
(`Compensation:Adapter=stub`, джерело `file:org`), будує знімок окладів і оцінює алерти. Додано вигадану користувачку
«C&B Тестова» (`cnb`, область «все», realm `hrm-local`). `reports.critical-functions` у Local порожній: у зразку
оргструктури немає функцій посад, тож `staffing-critical` вимкнено.

**Не зроблено в PR 2.** Тест продуктивності знімка окладів і статистики; email і нагадування про прострочені алерти.

## Зміни API для фронтенду (PR 2)

- **Compensation** — група `/api/v1/compensation`, тогли `comp` і `comp.salary` (вимкнено → 404), `Cache-Control:
  no-store`:
  - `importSalaryRanges` (multipart, поле `file`, `.xlsx` з аркушем `ranges` чи `.json`-масив; `source`, `dryRun`,
    `confirmDeletes`) → `SalaryRangeImportReportDto {importId, source, adapter, dryRun, inserted, replaced, rejected,
    lost, errors[] {row, extRef, code}}`. Коди: `comp_import_bad_file`, `comp_import_bad_source` (400), 403,
    `confirmation_required` (409, розширення `lost`, `existing`, `maxPercent`).
  - `listSalaryRangeImports` → `SalaryRangeImportRunPage {items, nextCursor}`, `SalaryRangeImportRunDto {id, adapter,
    source, startedAt, finishedAt, byUserId, dryRun, inserted, replaced, rejected, errors}`. Область «все» бачить
    усі імпорти, «підприємство» — лише імпорти, що замінювали діапазони її підприємств (без імпортів області «все» й
    заглушки).
  - У звіті й журналі імпорту `errors[].extRef` — лише схожий на код (літери, цифри, `-_./`, до 64 символів і не
    число), інакше порожній рядок. Суми в `.json` приймають і експоненційний запис (`1.25e4`).
  - `getSalaryRangeImportTemplate` → файл `.xlsx`.
  - `listSalaryRanges` (`positionId`, `cursor`, `limit`) → `SalaryRangePage`, `SalaryRangeDto {id, source, positionId,
    positionName, grade, enterpriseId, enterpriseName, validFrom, min, mid, max}`.
  - `getSalaryStats` → `SalaryStatsResult {month, cut, enterpriseId, positionId, minGroup, cells[]}`,
    `SalaryStatsCellDto {key, label, suppressed, n, mean, median, min, max, belowRange}` (прихована клітинка — усі
    числа `null`). `n` — різні особи, суми — по одному окладу на особу (відносини з найбільшою ставкою). Коди:
    `comp_salary_stats_invalid` (400), `comp_enterprise_not_found` (404: підприємство поза областю чи відсутнє — для
    будь-якої області), `access_log_unavailable` (503).
  - `listBelowSalaryRange` (`departmentId`, `positionId`, `cursor`, `limit`) → `BelowSalaryRangePage {month, items,
    nextCursor}`, `BelowSalaryRangeRowDto {employmentId, personId, fullName, positionId, positionName, departmentId,
    departmentName, salary, rangeMin, difference}`. Коди: `comp_department_not_found` (404), `access_log_unavailable`
    (503).
- **Алерти** — `/api/v1/reports/hr-metrics/alerts`, ще й тогл `reports.alerts`:
  - `listHrMetricAlerts` (`status`: `active` за замовчуванням, `open`, `acknowledged`, `closed`, `all`; `code`,
    `enterpriseId`, `departmentId`, `cursor`, `limit`) → `HrMetricAlertPage {items, nextCursor}`. Коди:
    `hr_alert_filter_invalid` (400), `hr_metric_department_not_found` (404).
  - `getHrMetricAlert` → `HrMetricAlertDto {id, code, title, subject {kind, id, label, enterpriseId, enterpriseLabel},
    function, month, value, threshold, status, closedReason, firstSeenOn, lastSeenOn, acknowledgedAt, closedAt,
    canAcknowledge, link, version}`; невидимий — 404 `hr_alert_not_found`.
  - `acknowledgeHrMetricAlert` (тіло `HrMetricAlertAcknowledgeRequest {version?}`) → `HrMetricAlertDto`. Повтор — та
    сама відповідь. Коди: `hr_alert_not_found` (404), 403, `hr_alert_closed` (409), `hr_alert_version_conflict` (409,
    розширення `version`, `alertStatus`).
- Вхідні (`getManagerInbox`): нове джерело `Reports`, вид `reports.alert`, ключ `reports.alert:{id}`, посилання
  `/reports/hr-metrics/alerts/{id}`, строк — `firstSeenOn + reports.alert.fix-days`.
- Алерт `below-salary-range` (список, картка, «узято до відома», вхідні, повідомлення) — лише користувачам з
  `reports.alert.pay` і `comp.salary.read`, обидва з областю, що охоплює підрозділ; інакше 404 `hr_alert_not_found`.
- Закриття алерту прибирає непрочитане повідомлення й надсилає `inboxChanged` (SignalR): лічильник оновлюється без
  перезавантаження.

## Зміни після рев'ю PR 2

Незалежне рев'ю реалізації PR 2 (2026-12-11); усі зауваження прийнято.

- **Місяць без окладів закривав алерти (major).** Новий місяць, який Reports уже перебудував (`org.imported` чи
  нічний прохід), а `comp-salary-snapshot` ще ні, давав порожні `BelowRangeCounts` — і всі алерти
  `below-salary-range` закривались. Те саме між `COPY` місяця й окремим перерахунком діапазонів (`range_min` null,
  `below_range` false). Тепер `ReplaceMonth` пише `range_min` і `below_range` місяця в тій самій транзакції, що й
  рядки. `BelowRangeCounts` повертає `null`, якщо рядків місяця немає (наявні рядки — завершена побудова) чи тогли
  вимкнено, а оцінювач вважає це збоєм правила: алерти без змін. Тест покриває обидва вікна.
- **Перерахунок діапазонів (major).** Імпорт синхронно в HTTP перераховував усі збережені місяці корельованим
  підзапитом на рядок. Тепер перерахунок — набором: спершу чинний діапазон на трійку (місяць, посада, підприємство)
  через `distinct on`, далі з'єднання з рядками знімка. Імпорт перераховує лише змінені ключі (посада, підприємство)
  замінених і нових діапазонів; загальний діапазон — усі підприємства посади. Нічний прохід — набором для всіх
  місяців. Перерахунок іде під тим самим замком, що й побудова місяця. Тест порівнює результат з попередньою
  формулою.
- **Тести без глобального стану (major).** `CompensationTests` працюють на фіксованому годиннику (2017-06-15) і на
  власних місяцях 2017 року: закриття травня 2017 нікого не зачіпає, поведінка не залежить від календаря. Після
  тесту прибираються місяці 2017 року знімка окладів і Reports, алерти, створені за час тесту (за id), і їхні
  повідомлення. Події доставляє хост з тим самим годинником: обробник `reports.snapshot-built` з реальним годинником
  оцінив би правила за реальним місяцем і закрив би алерти тесту.
- **`[Sensitive]` в Org.** `SalaryFact.SalaryFullRate` і `StaffingUnitInfo.Salary` позначено, `ToString()` їх не
  друкує; так само внутрішній рядок статистики. Архітектурний тест перевіряє оклади в типах контрактів Org.
- **Журнал імпортів за областю.** `import_run.enterprise_ids` (міграція Compensation `ImportRunEnterprises`):
  підприємства імпортера з областю «підприємство», `null` — область «все». Область «підприємство» бачить лише рядки,
  усі підприємства яких у її області; наявні рядки бачить лише область «все».
- **`extRef` у помилках рядка** — лише схожий на код (`^[літери, цифри, -_./]{1,64}$` і не число), інакше порожній:
  у зсунутому рядку на місці коду може бути сума.
- **Статистика: одна особа — один оклад.** Спершу `distinct on (клітинка, person_id)` з відносинами найбільшої
  ставки (далі за id відносин), потім `avg`, `median`, `min`, `max`. «Нижче діапазону» — особа, в якої нижче хоч одні
  відносини клітинки.
- **Різниця відкритого місяця між днями** задокументована в розділі «Оклади → Статистика»: ризик прийнято, бо
  статистику бачить лише `cnb`.
- **Алерт окладів лише з `comp.salary.read`.** Адресати й глядачі `below-salary-range` мають і `reports.alert.pay`, і
  `comp.salary.read` з областю, що охоплює підрозділ.
- **Паралельне «узято до відома».** Оцінка правил іде всередині транзакції під замком, кожне правило — у власній
  точці збереження (збій SQL одного правила не обриває інших). `DbUpdateConcurrencyException` — одна повторна
  оцінка з чистим трекером.
- **`inboxChanged` при закритті.** `HrMetricAlertClosedHandler` зберігає через `InboxSaver`, який тепер публікує
  `inboxChanged` і адресатам прибраних повідомлень.
- **Заглушка в Migrator.** `LoadStubRanges` сам викликає `CompAdapters.Validate`: Migrator не запускає
  `CompensationAdapterStartupCheck`.
- **Дрібні.** Плинність r12 для `turnover-above-avg` ділить на дні лише наявних місяців знімка. Статистика для
  відсутнього підприємства — 404 `comp_enterprise_not_found` для будь-якої області. Суми JSON приймають
  експоненційний запис (`NumberStyles.Float`; від'ємні відкидає перевірка `0 < min`).

## «Ваша загальна винагорода» (2026-12-22, БВ-10)

C&B переглядає річне повідомлення для працівника й надсилає його; працівник бачить своє. Де живуть дані — [ADR-0034](../../../adr/0034-reward-statement-in-compensation.md).

- **Дані.** Оклад останнього місяця й сума `оклад × ставка` за місяці знімка `comp.salary_month` (місяці довгої відсутності й без окладу не рахуються); курси
  й години з Development. Премій, медичного страхування й інших пільг по людині в HRM немає: нарахування ФОП зведені. Екран прямо каже «Даних ще немає».
- **Надсилання** зберігає знімок цифр (`comp.reward_statement`, один на трудові відносини й рік). Повторне надсилання замінює цифри й знову робить
  повідомлення непереглянутим. Дві роботи за рік — два повідомлення. Ретенція — `comp.salary-retention-months`.
- **Права.** C&B — `comp.salary.read` у своїй області, кожен показ у журналі доступу (`comp_reward`). Працівник — лише вхід і зв'язок з особою; чуже — 404.
- **API.** `GET /compensation/rewards`, `POST /compensation/rewards/search` (ПІБ у тілі), `GET /compensation/rewards/{employmentId}`, `POST /compensation/rewards/send`
  (до 200 людей), `GET /compensation/me/rewards`, `POST /compensation/me/rewards/{id}/open`.
- **Екрани.** `/compensation/rewards` (посилання зі сторінки «Вилки окладів»), `/me/rewards` (пункт меню є, лише коли щось надіслано).
- **Тогл** `comp.rewards`, вимкнено: дані про оклади тестові, тексти не погоджено (Q-365).

### Премії, страхування й пільги з файлу (2026-12-22, Q-365)

Доповнює пункт «Дані» вище: C&B завантажує файл сум по людині за рік, і вони потрапляють у повідомлення. Файл застосовується цілком або не
застосовується; людина чужого підприємства — помилка `person_not_found`. Уже надіслане повідомлення — знімок і від нового файлу не змінюється.
Завантаження, журнал і шаблон — за `comp.import`; перегляд і надсилання — за `comp.salary.read`.

## Робочі рішення за відкритими питаннями (2026-12-22)

Діють до відповіді власників питань.

- **Вилки окладів (Q-362).** Файл з помилками рядків не застосовується зовсім, як імпорт ФОП.
- **Понаднормові (Q-325).** Файл табеля (аркуш `overtime`: `employee_ext_ref`, `month`, `hours`) замінює свої місяці в межах області того, хто
  завантажує. Показник `overtime` (середнє й сума) — за дозволом `reports.metrics.absence`, групи менші за поріг приховано, годин по людині немає ніде.
  Тогл `org.overtime`, вимкнено.
- **Квота бронювання (Q-323).** Своя квота підприємства — `reports.military_quota`, порожньо — спільна `reports.military-quota-pct`. API
  `/reports/hr-metrics/military-quotas`, дозвіл `settings.setting.write`, тогл `reports.military`. Екран — «Налаштування», поруч зі спільною квотою.
  Якщо квоти підприємств різні й серед них є приховане, «вільні місця» разом теж приховано: інакше приховане обчислювалося б.
- **Назва функції (Q-174).** Необов'язкова колонка `function_name` аркуша `positions`. Метрики, алерти й звіти про навчання показують назву, фільтр і
  налаштування критичних функцій лишаються за кодом. Немає назви — показуємо код.
- **Причини звільнення (Q-172).** Назви беруться з довідника Onboarding (`ListReasonLabels`).
- **Грейд посади (Q-173).** Необов'язкова колонка `grade` аркуша `positions`. Діапазон грейду діє для посад того самого джерела, якщо чинного діапазону
  самої посади немає. Те саме правило — у перевірці нового окладу. Після зміни грейду в Org ознака «нижче діапазону» оновлюється вночі.

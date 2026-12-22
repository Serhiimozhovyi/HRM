---
type: tdd
title: HR Admin, зріз 1 — кадрові строки 30/14/7, військовий облік і бронювання 60/30/14/7, нічна перевірка даних 1С з задачею на кожну помилку (дані 1С через порт з імпортом і заглушкою)
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/17]
created: 2026-12-10
updated: 2026-12-10
---

# HR Admin, зріз 1: кадрові строки, військовий облік і нічна перевірка даних — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-hr-deadlines-military.md`. PRD немає. Вимоги взято
з [BRD кадрової автоматизації](../brd.md):

- **БВ-5**: інформування за 30/14/7 днів про кінець строкового договору, випробувального терміну, тимчасової доплати,
  суміщення, декретної відпустки тощо;
- **БВ-7**: щоденна перевірка строків бронювання з ланцюжком 60 → задача кадровику, 30 → повторне нагадування,
  14 → повідомлення керівнику, 7 → повідомлення відповідальному;
- **БВ-8**: контроль строку бронювання, статусу військового обліку, змін даних, новоприйнятих, звільнених,
  мобілізованих і демобілізованих;
- **БВ-11**: нічна перевірка даних 1С з задачею відповідальному на кожну помилку;
- **БВ-6** — лише плитки «прострочено / відкрито» на екрані контролю, бо вони випадають з даних цього зрізу.

Екрани взято з прототипу ініціативи: 02 «Строки і нічна перевірка даних 1С» і 03 «Військовий облік».

Рішення, на які спираємося: ADR-0006, ADR-0008, ADR-0009, ADR-0010, ADR-0011, ADR-0014,
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Новий
[ADR-0017](../../../adr/0017-military-records-in-hradmin.md) переносить військовий облік з `org` у `hradmin`. Модуль HR
Admin і схема `hradmin` уже є, їх створив [TDD запитів керівника до HR](../../2026-12-manager-cabinet/tdd/manager-requests.md)
(PR 16). Порт даних 1С зроблено за зразком порту відсутностей з
[TDD «Кабінет керівника, зріз 2»](../../2026-12-manager-cabinet/tdd/manager-team-absences.md).

Власник продукту 2026-12-10: «розробляй на моках, питання виписуй окремо». Доступу до 1С немає. Тому всі дані 1С
приходять з файлу, який завантажує кадровик, або з детермінованої заглушки з вигаданими даними (лише Local, CI, Testing).
Справжніх даних у репозиторії, тестах і сідах немає.

## Мета і критерій успіху

1. **Кадрові строки (БВ-5).** Щодня о 06:30 за Києвом джоба знаходить строки, що закінчуються. Це кінець строкового
   договору, випробувального терміну, тимчасової доплати, суміщення, виконання обов'язків, тимчасового переведення,
   декретної відпустки. На першому порозі (30 днів) кадровик області підрозділу отримує задачу у вхідних. На кожному
   порозі (30, 14, 7) кадровику й прямому керівнику працівника йде лист і повідомлення в застосунку. Кожен поріг
   спрацьовує рівно один раз на строк, навіть якщо джобу запустити двічі.
2. **Бронювання (БВ-7).** Та сама джоба рахує строки бронювання з записів військового обліку. На 60 днях
   військово-обліковий стіл (`military_clerk`) отримує задачу. На 30 — повторне нагадування виконавцю задачі. На 14
   керівник отримує повідомлення «у працівника закінчується бронювання <дата>» без інших подробиць (тогл
   `hr-military.manager-notice`). На 7 повідомлення отримує відповідальний за військовий облік (`military_lead`). Коли
   строк минув, а задача відкрита, відповідальний і виконавець отримують ще одне повідомлення. Пороги й адресати
   задаються в Settings, у коді є значення за замовчуванням.
3. **Контроль військового обліку (БВ-8).** Імпорт (файл або заглушка) порівнює новий знімок з попереднім. Кожну зміну
   він пише в журнал змін: статус, бронювання, мобілізація, демобілізація, реквізити. Мобілізація, демобілізація,
   новоприйнятий без запису військового обліку й звільнений із записом, що не закрито, стають задачами
   військово-обліковому столу. Екран «Військовий облік» показує плитки й зміни за тиждень, як у прототипі.
4. **Нічна перевірка даних (БВ-11).** О 03:15 за Києвом джоба проганяє правила над копією 1С і військовим обліком.
   Правила: працівник без керівника, без окладу, FTE > 1 у сумі, неправильний статус, закінчена бронь, рядок без дати
   прийому (відхилений імпортом), вихід з декрету, демобілізація. На кожну знахідку з'являється одна задача
   відповідальному за правилом. Коли знахідка зникає з даних, задача закривається сама. Якщо кадровик позначив «не
   помилка», задача не з'являється знову, поки знахідка не зникне й не повториться.
5. **Видимість.** Записи військового обліку, їхні задачі й журнал бачать лише дозволи `hradmin.military.*` (ролі
   `military_clerk` і `military_lead`). Ні `hr_admin`, ні керівник цих даних не бачать: керівник бачить лише картку
   повідомлення з ПІБ, посадою й датою, і лише якщо повідомлення адресоване йому. Кожен перегляд пишеться в
   `audit.access_log`. Військові дані не потрапляють в AI, логи, події, тексти повідомлень, `PendingAction` і контракти,
   які читають інші модулі.
6. **Тогли.** `hr-deadlines`, `hr-military`, `hr-military.sync`, `hr-military.manager-notice` і `hr-data-check` за
   замовчуванням вимкнені. У Local їх вмикає LocalSeeder. `hr-military` поза Local, CI і Testing не вмикається без
   юридичного замка (ADR-0017, Q-06). Коли тогл вимкнено, ендпоінти відповідають 404, вхідних немає, джоби нічого не
   роблять.
7. Усі перевірки попередніх зрізів лишаються в силі: області (чужий підрозділ — 404), `[Sensitive]`, аудит, граф
   модулів (нових ребер немає), `./build.sh verify`, наскрізний сценарій у браузері.

## Як зараз

Код на `main` станом на 2026-12-10 (`25e1907`, злиті PR 11–16).

- **Org** (`Modules/Org/Hrm.Modules.Org/Domain/OrgEntities.cs`).
  - `Employment` має `Fte`, `StartDate`, `EndDate`, `[Sensitive] Salary`, `ManagerPersonId`, `ProbationEndDate`,
    `ContractEndDate`. `StaffingUnit` має `[Sensitive] Salary`, `Department` — `HeadPersonId`.
  - Імпорт `.xlsx` (`Application/OrgImport.cs`) робить upsert за `(source, ext_ref)`. Рядок з FTE поза (0; 1] або без
    `hire_date` він відхиляє з текстом помилки. Відхилені рядки ніде не зберігаються, крім відповіді й
    `audit.change_log` імпорту.
  - Колонки `probation_end` і `contract_end` необов'язкові (Q-61).
  - Строкових умов (доплата, суміщення) немає.
- **Відсутності** (`org.absence`, PR 13). Видів п'ять, серед них `maternity_leave` («вагітність, пологи, догляд за
  дитиною»). «Військова служба» зводиться до `other`. Тест `Military_service_and_study_leave_map_to_other_…` перевіряє, що
  в копії немає нічого військового. Внутрішній порт `IAbsenceSource` має адаптери: файл, `stub` (лише Local, CI, Testing
  з `Org:Absences:AllowStub=true`) і `onec` (не реалізовано). Дані записує один `AbsenceBatchApplier` з пробним
  запуском і підтвердженням масового видалення. Через `IAbsenceOverview.ListReturns` можна отримати виходи з довгих
  відсутностей.
- **Контракти Org.** `IOrgOverview.ListEmploymentDeadlines(departmentIds, from, to)` повертає кінець випробувального й
  договору для кабінету, з ПІБ і лише за переданими підрозділами. Метода для обходу всіх трудових відносин немає. Немає
  й пошуку особи за `(source, ext_ref)`.
- **Військовий облік** не реалізовано. RFC і SDR-0001 називають `org.military_record` (ADR-0017 це змінює). Відкриті
  питання: Q-06 (зберігання й доступ), Q-37 (поля), Q-38 (хто виправляє помилки), Q-59 (що бачить керівник).
- **HR Admin** (`Modules/HrAdmin`, PR 16). Є запити до HR. `HrAdminActionSource` реалізує `IPendingActionSource`.
  `HrRequestJobs` обробляє кожен запит у власному DI-scope, сторінками keyset. Є `RequestCrypto` (`IFieldProtector`),
  `Kyiv` і `HrAdminSettings`. Граф: HrAdmin → Org, Access, Files, Processes, Audit; Notifications → HrAdmin
  (`ModuleGraphRules.cs`).
- **Access.** `FindUsersByPermission(permission, departmentId)`, `FindUsersByRole`, `FindUserByEmployee` (зв'язок
  користувача з особою здебільшого порожній, Q-33). Ролей військового обліку немає.
- **Notifications.** Події HR Admin обробляє `HrRequestHandlers`: шаблони за каналами (email, in-app), ключ дедуплікації,
  жодних ПІБ суб'єкта в тексті. Модель шаблонів `care.*` обмежує `CareTemplateCodes.AllowedModelKeys`.
- **Worker.** `RecurringJobsRegistrar` реєструє джоби з часовим поясом Києва. LocalSeeder вмикає всі тогли модулів,
  крім явних винятків.
- **Кабінет керівника** показує «Найближчі строки» на 30 днів без повідомлень. У TDD зрізу 2 сказано: «Повідомлення за
  30/14/7 днів — БВ-5, сутність `hradmin.deadline`». Цей зріз саме це й робить.

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Кадрові події (прийом, переведення, зміна окладу, звільнення) як процеси, передача в 1С і DocNet | БВ-1–4 | Окремий зріз HR Admin (`hr_event`), ADR-0008 етап 2 |
| Повний дашборд якості процесів: незавершені кадрові процеси, прострочені погодження, відсутні документи | БВ-6 | Немає `hr_event` і документів подій. У зрізі є лише плитки за задачами цього зрізу й простроченими запитами до HR |
| Контроль ФОП і чисельності з AI | БВ-9 | Немає `payroll_fact`, бюджету й діапазонів (Q-55, Q-82). Окремий зріз |
| «Ваша загальна винагорода» | БВ-10 | Окремий зріз; потрібні дані пільг |
| HR-метрики, правила розрахунку, алерти (зокрема «закінчується бронювання» як алерт метрик) | БВ-12–14 | Окремий зріз (`reports`, `metric_alert`). Подання військового обліку для звітів — лише агрегати без імен (ADR-0017) |
| «Звіт для ТЦК», експорт списків військового обліку | БВ-8 (прототип) | Форма звіту невідома (Q-93). Експорту в зрізі немає взагалі |
| Ручне створення й редагування записів військового обліку в HRM | БВ-8 | Етап 1 — лише копія 1С (ADR-0008). Поля, які ведуться поза 1С, з'являться після Q-37 |
| Реальний адаптер 1С (HTTP-сервіс, OData) і XML EnterpriseData | — | Немає доступу (Q-11, Q-93). Формат JSON адаптера файлу повторює майбутній DTO HTTP-адаптера |
| Подія `OrgSynced` і перевірка відразу після імпорту | — | Нічна джоба й кнопка «Перевірити зараз» (див. «Фонова робота»). Подію додамо разом з `integ` |
| Повідомлення в Telegram | — | ADR-0009: адаптера ще немає. Канали — email і in-app |
| Налаштування правил і порогів окремим екраном | — | Значення в `settings.setting` (ADR-0006), правило вимикається ключем. Свій екран — після відповідей на Q-91, Q-92 |
| Строки, яких немає в 1С: медогляд, атестація, дозвіл на роботу | БВ-5 («тощо») | Q-91. Каталог видів строку розширюється кодом, без зміни схеми |

## Рішення

### Хто чим володіє

| Дані | Модуль | Чому |
|---|---|---|
| Строкові умови трудових відносин (доплата, суміщення, виконання обов'язків, тимчасове переведення: вид і дати, **без сум**) | Org, нова таблиця `org.employment_term` | Це копія 1С про трудові відносини, як `ContractEndDate`. Сума — оплата, її не імпортуємо |
| Відхилені рядки останнього імпорту Org (код причини, без значень) | Org, нова таблиця `org.import_rejection` | Без неї правило «немає дати прийому» неможливе: рядок без `hire_date` у копію не потрапляє |
| Факти для перевірок: трудові відносини з прапорцями (є керівник, є оклад, керівник активний, керівник підрозділу) | Org, новий контракт `IEmploymentFacts` | Org віддає факти, а правила живуть у HR Admin. Оклад віддається лише як `HasSalary`, без суми |
| Військовий облік: запис, журнал змін, журнал імпорту | HR Admin (`hradmin`) | ADR-0017 |
| Строки, пороги, задачі, результати перевірок | HR Admin (`hradmin`) | RFC, розділ 5: `deadline_rule`, `deadline`, `data_quality_issue`. Правила — код і Settings, тому таблиці `deadline_rule` немає (див. «Розглянуті підходи») |
| Листи й повідомлення в застосунку | Notifications (підписка на події HR Admin) | Як у запитах до HR |

Нових ребер графа немає: HrAdmin → Org, Access, Audit і Notifications → HrAdmin уже є. Org ні на що не посилається.

### Порт даних 1С

Порт один на набір даних, як у відсутностей. Пишемо лише в той набір, власник якого — сам модуль.

| Набір | Порт | Адаптери в зрізі | Де живе |
|---|---|---|---|
| Оргструктура, трудові відносини, строкові умови | наявний імпорт Org (`POST /org/import`) | `.xlsx`; новий необов'язковий аркуш `employment_terms` | Org |
| Відсутності (декрет) | наявний `IAbsenceSource` | без змін | Org |
| Військовий облік | новий внутрішній `IMilitarySource` | файл `.xlsx` і `.json`, `stub` (Local, CI, Testing), `onec` (лише ім'я; поки не реалізовано, з увімкненою синхронізацією запуск падає) | HR Admin |

**Аркуш `employment_terms`** в імпорті Org: `ext_ref`, `employment_ext_ref`, `kind` (`temporary_allowance`,
`combination`, `acting`, `temporary_transfer`), `start_date`, `end_date` (обов'язкова). Колонки суми, відсотка й
підстави імпорт ігнорує, навіть якщо вони є. Якщо аркуша немає, строкові умови джерела не змінюються. Якщо аркуш є, він
повністю замінює строкові умови джерела. Масове видалення захищене так само, як у відсутностей: поріг з Settings і
підтвердження. Помилки рядків потрапляють у звіт.

**`IMilitarySource`** (`HrAdmin/Application/Military/MilitaryModel.cs`):

```
internal interface IMilitarySource
{
    string Name { get; }                 // file, stub, onec
    string Source { get; }               // джерело осіб Org (org.person.source), до яких належать записи
    Task<MilitaryBatch> Fetch(CancellationToken ct);
}
MilitaryBatch(IReadOnlyList<MilitaryRow> Rows)   // повний знімок джерела
MilitaryRow(ExtRef, PersonExtRef, RegistrationStatus, ServiceStatus, Reserved, ReservedFrom?, ReservedUntil?,
            MobilizedOn?, DemobilizedOn?, Tcc?, ReservationRef?) { Row }
```

- **Формат файлу** (`.xlsx`, аркуш `military`; або `.json` — масив тих самих полів у camelCase). Поля:
  - `ext_ref`, `person_ext_ref`;
  - `registration_status`: `conscript` (призовник), `liable` (військовозобов'язаний), `reservist`, `not_registered`
    (не перебуває на обліку), `removed` (знятий / виключений);
  - `service_status`: `none`, `mobilized`, `demobilized`;
  - `reserved` (`так`/`ні`), `reserved_from`, `reserved_until`, `mobilized_on`, `demobilized_on`;
  - `tcc` (ТЦК і СП, де стоїть на обліку), `reservation_ref` (номер і дата рішення про бронювання).

  Поля, звання й ВОС — «припущення — підтвердити» (Q-37). Звання, ВОС, номери військово-облікових документів і
  категорію придатності **не імпортуємо**: правилам зрізу вони не потрібні (мінімізація, SDR-0001). Невідомі колонки
  ігноруються й не зберігаються.
- **Валідація рядка.** Коди з переліків; `reserved = так` вимагає `reserved_until`; `demobilized_on` ≥ `mobilized_on`;
  особа `person_ext_ref` має бути в Org з тим самим джерелом. Особу шукає новий
  `IEmployeeDirectory.FindPersonsByExtRef(source, extRefs)`. Помилки йдуть у звіт з номером рядка й кодом, **без
  значень полів**.
- **Застосування** — один `MilitaryBatchApplier`, одна транзакція, один `military_import`. Пробний запуск (`dryRun`)
  рахує звіт і відкочує зміни. Знімок повний: запис, якого немає у файлі, отримує `removed_from_source_at` і подію
  журналу `removed`, але не видаляється до ретенції. Якщо таких записів більше за поріг (`hr-military.delete-max-rows`
  50 або `hr-military.delete-max-percent` 10 % від 10 записів), потрібен `confirmDeletes`. Без нього відповідь 409
  `confirmation_required` зі звітом.
- **Заглушка** `StubMilitarySource` детерміновано (FNV-1a від `ext_ref`) генерує вигадані записи для осіб джерела
  `HrAdmin:Military:Source`:
  - приблизно 60 % `liable`, з них половина заброньовані з `reserved_until` у точках 5, 12, 25, 45, 58, 90 днів від
    сьогодні (щоб кожен поріг було видно);
  - двоє мобілізованих, один демобілізований, одна прострочена бронь, один новоприйнятий без запису.

  Реєструється лише з `HrAdmin:Military:Adapter=stub` і `HrAdmin:Military:AllowStub=true` (є лише в
  `appsettings.Local.json` і тестовому хості). `MilitaryAdapterStartupCheck` не дає хосту стартувати із заглушкою поза
  Local, CI і Testing. Логіка та сама, що в `AbsenceAdapters.Validate`.
- **Журнал обмінів** (ADR-0011): `hradmin.military_import` — хто, коли, адаптер, джерело, скільки створено, змінено,
  знято й відхилено, а також помилки (`jsonb`: рядок і код).

### Дані

**Org (нові таблиці, міграція `EmploymentTermsAndRejections`):**

| Таблиця | Ключове |
|---|---|
| `employment_term` | `id`, `source`, `ext_ref` (унікальний `(source, ext_ref)`), `employment_id`, `person_id` (денормалізовано), `kind`, `start_date?`, `end_date`, `import_id`. Індекс `(end_date)` |
| `import_rejection` | `id`, `source`, `dataset` (`structure`), `import_id`, `sheet`, `row`, `ext_ref`, `staffing_unit_ext_ref?`, `code` (`missing_hire_date`, `bad_fte`, `unit_not_found`, `bad_date`, `missing_name`, `manager_not_found`, `other`). Кожен імпорт джерела замінює всі його рядки. Значень полів немає |

Імпорт Org отримує коди причин: `Fail(sheet, row, code, message)`. Текст повідомлення у звіті не змінюється.

**HR Admin (міграція `DeadlinesMilitaryChecks`):**

| Таблиця | Ключове |
|---|---|
| `military_record` | `id`, `source`, `ext_ref` (унікальний `(source, ext_ref)`), `person_id`, `department_id?` (знімок основного місця роботи для маршруту й області), `registration_status`, `service_status`, `reserved`, `reserved_from?`, `reserved_until?`, `mobilized_on?`, `demobilized_on?`, `tcc` (шифр, контекст `hradmin.military_record:{id}:tcc`), `reservation_ref` (шифр, `…:reservation_ref`), `import_id`, `removed_from_source_at?`, `created_at`, `updated_at`, `xmin`. **Усі** доменні поля мають `[Sensitive]`. Індекси `(reserved, reserved_until)`, `(person_id)`, `(department_id)` |
| `military_change` | `id`, `record_id`, `import_id?`, `at`, `kind` (`created`, `updated`, `status_changed`, `reservation_changed`, `mobilized`, `demobilized`, `removed`, `restored`), `fields text[]` (коди полів), `values` (`[Sensitive]`, шифрований JSON «було/стало» лише для змінених полів, контекст `hradmin.military_change:{id}:values`) |
| `military_import` | `id`, `adapter`, `source`, `started_at`, `finished_at?`, `by_user_id?`, `dry_run`, `created`, `updated`, `removed`, `rejected`, `errors jsonb` (рядок, код) |
| `deadline` | `id`, `area` (`employment`/`military`), `kind`, `source_ref` (стабільний ключ джерела: `org.employment:{id}:contract_end`, `org.employment:{id}:probation_end`, `org.employment_term:{id}`, `org.absence:{id}`, `hradmin.military_record:{id}`), `person_id`, `employment_id?`, `department_id?`, `due_on`, `status` (`active`, `expired`, `closed`, `superseded`), `closed_reason?` (`source_removed`, `date_changed`, `employment_ended`, `resolved`), `manager_user_id?` (знімок адресата-керівника), `created_at`, `updated_at`, `xmin`. Унікальний `(source_ref, due_on)` |
| `deadline_step` | `deadline_id`, `threshold_days`, `status` (`sent`/`skipped`), `audiences text[]`, `recipient_user_ids uuid[]`, `at`. Унікальний `(deadline_id, threshold_days)`: ідемпотентність порогу |
| `control_task` | `id`, `area` (`deadline`, `military`, `data`), `kind` (див. «Вхідні й задачі»), `subject_key` (`deadline:{id}`, `employment:{id}`, `person:{id}`, `military_record:{id}`, `rejection:{source}:{ext_ref}`), `deadline_id?`, `person_id?`, `employment_id?`, `military_record_id?`, `department_id?`, `permission` (хто виконує), `assignee_user_id?`, `status` (`open`, `done`, `dismissed`, `auto_closed`), `stage?` (для бронювання: `task`, `documents`, `submitted` — «задача кадровику», «документи зібрано», «подання в роботі» з прототипу), `due_on?`, `first_seen_on`, `last_seen_on`, `resolution?` (код), `note` (`[Sensitive]`, шифр, контекст `hradmin.control_task:{id}:note`), `closed_at?`, `closed_by?`, `created_at`, `xmin`. Частковий унікальний `(kind, subject_key) where status in ('open','dismissed')`: одна жива задача на знахідку. Індекси `(area, status, department_id)`, `(assignee_user_id, status)` |
| `check_run` | `id`, `job` (`deadlines`, `military-deadlines`, `military-events`, `data-check`, `data-check-military`, `military-sync`, `retention`; військові фази — окремі рядки, шапка HR читає лише `deadlines` і `data-check`), `started_at`, `finished_at?`, `found`, `opened`, `closed`, `failed`, `error_code?`. Для шапки «нічна перевірка · <дата, час>» і моніторингу |

Імена й посади в таблицях HR Admin не зберігаємо: екрани беруть їх з Org за `person_id` (`IEmployeeDirectory.GetCards`,
новий пакетний метод). Так ПІБ не дублюється в ще одній схемі.

### Каталог видів строку (БВ-5, код і Settings)

| `kind` | Звідки дата | Адресати за замовчуванням (Q-91) |
|---|---|---|
| `contract_end` | `org.employment.contract_end_date` | кадровик, керівник |
| `probation_end` | `org.employment.probation_end_date` | кадровик, керівник |
| `temporary_allowance_end` | `org.employment_term`, `temporary_allowance` | кадровик, керівник, C&B |
| `combination_end` | `org.employment_term`, `combination` | кадровик, керівник |
| `acting_end` | `org.employment_term`, `acting` | кадровик, керівник |
| `temporary_transfer_end` | `org.employment_term`, `temporary_transfer` | кадровик, керівник |
| `maternity_leave_end` | `org.absence`: підтверджена, `maternity_leave`, `end_date`. Ланцюжок відпусток без перерви вважається одним строком, береться остання дата | кадровик, керівник |
| `reservation_end` (area `military`) | `hradmin.military_record.reserved_until`, коли `reserved` і запис не знято | ланцюжок БВ-7 |

- Адресати мають коди: `hr` — `FindUsersByPermission("hradmin.deadline.handle", dept)`; `manager` — див. нижче; `cnb` —
  `FindUsersByRole("cnb", dept)`; `military_clerk` — `FindUsersByPermission("hradmin.military.handle", dept)` і
  виконавець задачі; `military_lead` — `FindUsersByPermission("hradmin.military.escalation", dept)`.
- **Керівник.** Спершу `Employment.ManagerPersonId`, потім керівник підрозділу (`Department.HeadPersonId`), щоразу
  через `FindUserByEmployee`. Якщо зв'язку з обліковим записом немає (Q-33), керівнику нічого не надсилається. Тоді
  задача кадровика отримує позначку «керівника не повідомлено» (`deadline.manager_user_id = null`), і кадровик бачить
  її на картці. Самому працівнику, якщо керівник — це він сам, повідомлення не йде.

**Пороги (Settings, значення за замовчуванням у коді й міграції Settings):**

| Ключ | За замовчуванням | Що |
|---|---|---|
| `hr-deadlines.thresholds` | `30,14,7` | Пороги для всіх видів `employment` |
| `hr-deadlines.thresholds.<kind>` | — (порожньо = загальні) | Свої пороги виду |
| `hr-deadlines.audiences.<kind>` | з таблиці вище | Адресати виду: `hr,manager,cnb` |
| `hr-deadlines.disabled-kinds` | `""` | Вимкнути вид, наприклад `probation_end`, якщо Onboarding уже веде випробувальний (див. «Відходи від BRD») |
| `hr-military.reservation-steps` | `60:task,30:repeat,14:manager,7:lead,0:expired` | Ланцюжок БВ-7: поріг і дія |
| `hr-military.event-lookback-days` | 30 | Вікно для новоприйнятих, звільнених і змін статусу |

Значення розбирає `ThresholdParser`: числа від 0 до 366, без повторів, за спаданням. Якщо значення некоректне, діє
значення за замовчуванням, у журнал іде попередження з ключем, а `check_run.error_code = bad_setting`. Порожній список
вимикає повідомлення виду, але задача однаково ставиться на першому порозі за замовчуванням. Так строк не загубиться
через помилку налаштування.

### Рушій строків (`DeadlineEngine`, чиста логіка + `DeadlineJobs`)

Для кожного дня `today` (Київ):

1. **Зібрати строки.** `IEmploymentFacts.ListTermEnds(from: today − 7, to: today + maxThreshold)` дає строки
   `employment` (лише id, вид, дата, підрозділ, особа, трудові відносини). Строки `military` HR Admin читає зі своєї
   таблиці. Трудові відносини мають бути активні на `today`. Строк, що вже минув, лишається в розгляді 7 днів, щоб
   спрацював крок `expired`.
2. **Звірити з `deadline`** за `source_ref`:
   - новий → `active`;
   - та сама дата → без змін;
   - інша дата → старий стає `superseded` (`date_changed`), відкрита задача — `auto_closed` з резолюцією
     `date_changed`, створюється новий `deadline`;
   - джерела більше немає (договір став безстроковим, доплату зняли, бронь знято) → `closed` (`source_removed`), задача
     закривається автоматично;
   - трудові відносини закінчились → `closed` (`employment_ended`).
3. **Пороги.** `daysLeft = due_on − today`. Беремо пороги `t ≥ daysLeft`, яких ще немає в `deadline_step`.
   - Якщо таких кілька (строк з'явився пізно або джоба не працювала), **наздоганяємо одним кроком**. Записується
     найменший поріг (`sent`), решта — `skipped`. Адресати — об'єднання адресатів усіх цих порогів, кожен отримує одне
     повідомлення. Так строк, що вперше з'явився за 10 днів, дає один лист кадровику й керівнику, а не три.
   - Задача (`control_task`) ставиться на першому кроці будь-якого порогу, і лише одна на `deadline`.
   - Крок `0:expired` (лише `military`) спрацьовує, коли `daysLeft < 0`, а задача відкрита.
4. **Подія.** Кожен записаний крок у тій самій транзакції пише в outbox `hr-deadlines.step-reached` (`DeadlineId`,
   `Area`, `Kind`, `Threshold`, `Audiences`, `DepartmentId`, `DueOn`). Для `area = military` `Kind` і `DueOn` — `null`: дата
   кінця бронювання — військові дані, і в outbox вона не потрапляє. Адресатів вирішує HR Admin. Їхні id лежать у
   `deadline_step.recipient_user_ids`: з них збирається список для Notifications, і за ними перевіряється доступ
   керівника до картки повідомлення.
5. **Ідемпотентність.** Повтор джоби в той самий день нічого не робить. Так працюють унікальні
   `(source_ref, due_on)`, `(deadline_id, threshold_days)` і частковий унікальний індекс задачі. Конфлікт унікальності
   при паралельному запуску означає, що крок уже є. Notifications додатково дедуплікує за
   `hr-deadlines:{deadlineId}:{threshold}`.

Кожен `deadline` обробляється у власному DI-scope (патерн `HrRequestJobs`): збій одного не зупиняє інших. Вибірки йдуть
сторінками по 200 за keyset `id`.

### Контроль військового обліку (БВ-8)

Імпорт (`MilitaryBatchApplier`) для кожного змінного запису пише в `military_change` і ставить задачі:

| Подія | Умова | Задача (`kind`) | Що зробити (припущення — підтвердити, Q-95) |
|---|---|---|---|
| Мобілізація | `service_status` став `mobilized` | `military.mobilized` | Оформити збереження місця роботи, перевірити відсутність у 1С |
| Демобілізація | став `demobilized` | `military.demobilized` | Оформити повернення, повідомити кадровика (поза HRM) |
| Бронь знято раніше строку | `reserved` став `ні`, а `reserved_until` ще не настала | `military.reservation-removed` | Перевірити підставу |
| Зміна реквізитів | `tcc`, `reservation_ref`, `registration_status` | — (лише журнал і лічильник «Змінено облікові дані») | — |

Щоденна джоба (фаза `military-events`) додає задачі з даних Org:

| `kind` | Умова |
|---|---|
| `military.new-hire` | Трудові відносини почались за `event-lookback-days`, у особи немає жодних інших активних, і немає запису військового обліку (або є лише `removed_from_source_at`) |
| `military.dismissed` | Запис є, не `removed` і не знятий з джерела, а в особи немає активних трудових відносин (кінець — за `event-lookback-days`) |

Задача `military.new-hire` ставиться всім новоприйнятим, бо статі й дати народження в Org немає (Q-62, Q-95). Кадровик
закриває її резолюцією `not_applicable`, і вона більше не з'являється для цих трудових відносин.

### Нічна перевірка даних (БВ-11)

Правила — код (`DataCheckRules`, чисті функції над фактами). Вимкнути правило можна в Settings
`hr-data-check.disabled-rules`. Хто виконує задачу, задає `permission` правила (Q-38, Q-92).

| `rule` | Умова (над фактами `IEmploymentFacts` і `military_record`) | Виконує (`permission` → роль) |
|---|---|---|
| `no-manager` | Активні трудові відносини без `ManagerPersonId`, і особа не керівник свого підрозділу | `hradmin.data-check.handle` → `hr_admin` |
| `manager-inactive` | `ManagerPersonId` вказує на особу без активних трудових відносин | `hradmin.data-check.handle` |
| `no-salary` | Немає окладу ні в трудових відносинах, ні в штатній одиниці (`HasSalary = false`) | `hradmin.data-check.pay` → `cnb` |
| `fte-over-limit` | Σ FTE активних трудових відносин особи > `hr-data-check.max-fte` (1,0). Імпорт відхиляє > 1 лише в одному рядку, тому правило дивиться на суму | `hradmin.data-check.handle` |
| `status-end-before-start` | `end_date < start_date` | `hradmin.data-check.handle` |
| `status-absence-after-end` | Підтверджена відсутність після `end_date` трудових відносин | `hradmin.data-check.handle` |
| `status-mobilized-no-absence` | Запис `mobilized`, трудові відносини активні, а поточної відсутності в Org немає. `IAbsenceOverview.CurrentAbsences` для всіх підрозділів | `hradmin.military.handle` → `military_clerk` |
| `military-inconsistent` | `reserved` при `registration_status` у `not_registered`/`removed`, або `reserved` при `mobilized`, або `demobilized_on < mobilized_on` | `hradmin.military.handle` |
| `reservation-expired` | `reserved`, `reserved_until < today − hr-data-check.reservation-grace-days` (3), а відкритої задачі `military.reservation` на цей запис немає (кадровик закрив її, а 1С досі показує стару дату) | `hradmin.military.handle` |
| `missing-hire-date` | `org.import_rejection.code = missing_hire_date` останнього імпорту джерела | `hradmin.data-check.handle` |
| `import-rejected` | Інші відхилені рядки (`bad_fte`, `unit_not_found`, `manager_not_found`…) — одна задача на рядок | `hradmin.data-check.handle` |
| `maternity-return` | Підтверджений `maternity_leave` закінчився за `hr-data-check.return-lookback-days` (30), особа активна, нової декретної відсутності з наступного дня немає. Знахідка тримається до резолюції кадровика: подію «вихід» він оформлює поза HRM | `hradmin.data-check.handle` |
| `demobilized-return` | `demobilized_on` за `return-lookback-days`, особа активна (чи була активна до мобілізації). Задачу `military.demobilized` з імпорту правило не дублює: його ключ — `military_record:{id}` | `hradmin.military.handle` |

**Цикл задачі за знахідкою:**

- знахідка вперше → `open` (`first_seen_on`);
- знайдено знову → `last_seen_on`;
- не знайдено → `auto_closed` (`resolution = no_longer_found`);
- «Не помилка» (`dismissed`, причина обов'язкова: `correct_in_1c`, `not_applicable`, `other` і примітка) → не
  повертається, поки знахідка існує; коли зникне, рядок закривається, і наступна поява дає нову задачу;
- «Виправлено в 1С» (`done`) → якщо наступна ніч знайде те саме, задача відкривається знову, і це пишеться в історію.

Задачі з `subject_key = rejection:*` прив'язані до підрозділу штатної одиниці рядка, якщо його можна визначити. Інакше
`department_id = null`, і задачу бачать лише ті, хто має дозвіл з областю «все».

Перевірка пише `check_run`. Якщо правило впало, інші працюють далі, а `failed` і `error_code` фіксуються. Задачі
впалого правила за цю ніч не закриваються: «не знайдено» через збій не означає «виправлено».

### Вхідні й задачі (`IPendingActionSource`, розширюємо `HrAdminActionSource`)

| Kind | Кому | Строк | Заголовок (без ПІБ) | Посилання |
|---|---|---|---|---|
| `hr-deadlines.task` | `hradmin.deadline.handle` в області підрозділу; узяв — лише він | `due_on` строку | «Закінчується <вид> · <N> дн» | `/hr-control/tasks/{id}` |
| `hr-data.issue` | `permission` правила в області (або область «все» без підрозділу) | `first_seen_on` + `hr-data-check.fix-days` (5) | «Дані 1С: <назва правила>» | `/hr-control/tasks/{id}` |
| `hr-military.task` | `hradmin.military.handle` в області; узяв — лише він | `reserved_until` або `first_seen_on` + 5 | «Військовий облік: <назва задачі>» | `/military/tasks/{id}` |

`PendingAction` (Subject — підрозділ) не містить ні ПІБ, ні статусу військового обліку. Тест `CabinetDataRules` для
`PendingAction` уже є. Ліміт на джерело — `manager-cabinet.inbox-max-per-source`. Керівнику вхідних дій не додаємо:
він отримує лише повідомлення (див. рішення «Строки як вхідні дії» в TDD зрізу 2).

Дії над задачею: «Взяти» (`claim`), «Етап» (лише бронювання: `documents`, `submitted`), «Опрацьовано» з резолюцією
(строки: `extended`, `ended`, `made_permanent`, `returned`, `other`; бронювання: `extended`, `ended`, `other`), «Не
помилка» (лише `data`), «Відкрити знову». Якщо примітка є, вона шифрується.

### Повідомлення (Notifications → HrAdmin)

Події `HrAdmin.Contracts` несуть лише id і коди. Дати — лише для строків трудових відносин; військові події не несуть ні
виду, ні дати: усе, що потрібно для тексту, Notifications бере через `IHrControlNoticeDirectory` у момент доставки.

| Подія | Поля | Шаблони | Хто |
|---|---|---|---|
| `hr-deadlines.step-reached` (`area = employment`) | `DeadlineId`, `Area`, `Kind`, `Threshold`, `Audiences`, `DepartmentId`, `DueOn` | `hr-deadlines.hr`, `hr-deadlines.manager` | `deadline_step.recipient_user_ids` з поділом за аудиторією |
| `hr-deadlines.step-reached` (`area = military`) | `DeadlineId`, `Area`, `Threshold`, `Audiences`, `DepartmentId`; `Kind` і `DueOn` — `null` | `hr-military.task` (60), `hr-military.repeat` (30), `hr-military.manager` (14), `hr-military.lead` (7), `hr-military.expired` (0) | Те саме |
| `hr-control.task-opened` | `TaskId`, `Area`, `Kind`, `DepartmentId` (лише задачі `data` невійськових правил) | `hr-data.issue` — лише ранковий дайджест: одне повідомлення на користувача й ніч з кількістю нових задач | Ті, хто має `permission` правила в області; задача без підрозділу — користувачі з цим дозволом в області «все» |
| `hr-military.event` | `TaskId` (без виду: «мобілізація» чи «демобілізація» розкриває статус служби) | `hr-military.event`, нейтральна назва з `GetTask` | `hradmin.military.handle` в області; без підрозділу — область «все» |
| `hr-control.purged` | `TaskIds`, `DeadlineIds` | — (Notifications видаляє повідомлення й листи) | — |

- Адресатів, назву підрозділу й посилання Notifications бере через новий `IHrControlNoticeDirectory.Get(deadlineId)`
  (`HrAdmin.Contracts`). Той віддає `RecipientsByAudience`, `KindName` (для `military` — «строк бронювання»),
  `DepartmentName`, `DueOn`, `Link`.
- **Тексти без ПІБ, статусу, ТЦК і реквізитів.** Приклад для керівника: «У вашому підрозділі <підрозділ> <дата>
  закінчується <вид строку> працівника. Деталі: <посилання>». Модель шаблонів `hr-military.*` перевіряється білим
  списком ключів (`department`, `date`, `days`, `kind`, `link`) так само, як `CareTemplateCodes.AllowedModelKeys`.
  Ключ поза списком дає `ArgumentException`.
- Дедуплікація: `hr-deadlines:{deadlineId}:{threshold}`, `hr-control:digest:{userId}:{date}`,
  `hr-military.event:{taskId}`. Канали — email і in-app (ADR-0009).
- Повідомлення керівнику за 14 днів надсилається лише з тоглом `hr-military.manager-notice`. Без нього аудиторія
  `manager` у кроці 14 пропускається (`audiences` у кроці без `manager`), а ланцюжок триває.

### Картка повідомлення для керівника

`GET /api/v1/hr-control/notices/{deadlineId}` з дозволом `hradmin.deadline.notice` (`hiring_manager`, `hrbp`):

- **`employment`.** Підрозділ строку має бути в області користувача (`IDataScope`), інакше 404. Повертає ПІБ, посаду,
  підрозділ, вид строку й дату. Строк `temporary_allowance_end` відкривається лише адресатам кроку: доплата — це
  оплата, Q-55.
- **`military`.** Користувач має бути серед `recipient_user_ids` кроку 14 чи 7. Тогл `hr-military.manager-notice` має
  бути увімкнено. Повертає ПІБ, посаду, підрозділ, дату й текст «Зверніться до військово-облікового столу». Статусу,
  ТЦК, мобілізації й реквізитів немає. Кожен перегляд пишеться в `audit.access_log`
  (`entity_type = military_notice`).

### Ендпоінти

`/api/v1/hr-control` (HrAdmin, `.RequireFeature("hr-deadlines")` або `"hr-data-check"` залежно від області задачі):

| Ендпоінт | Дозвіл | Що |
|---|---|---|
| `GET /summary` | `hradmin.deadline.handle` або `hradmin.data-check.*` | Плитки (строки ≤ 30 днів за видами; відкриті й прострочені задачі за правилами; прострочені запити до HR в області — БВ-6), час останніх `check_run` |
| `GET /deadlines?kind=&departmentId=&days=&status=&cursor=` | `hradmin.deadline.handle` | Строки `employment` в області з ПІБ і посадою (Org), ланцюжок кроків, задача |
| `GET /tasks?area=deadline\|data&kind=&rule=&status=&departmentId=&mine=&cursor=` | `hradmin.deadline.handle` / `hradmin.data-check.*` за областю задачі | Задачі, keyset `(due_on, id)` |
| `GET /tasks/{id}` | як список | Картка: суб'єкт (ПІБ, посада, підрозділ), факт знахідки (коди), історія, примітка |
| `POST /tasks/{id}/claim` · `/resolve` `{resolution, note?}` · `/dismiss` `{reason, note?}` · `/reopen` | як список | `xmin`; чужа область — 404 |
| `POST /data-check/run` | `hradmin.data-check.run` (`hr_admin` з областю «все») | Виконує перевірку в запиті (Web-хост не має Hangfire, див. «Зміни після рев'ю», п. 13). Не частіше ніж раз на 10 хв, інакше 429. Поки йде інша перевірка (нічна чи інша кнопка) — 409 `data_check_running` |
| `GET /notices/{deadlineId}` | `hradmin.deadline.notice` | Картка для керівника (див. вище) |

`/api/v1/military` (HrAdmin, `.RequireFeature("hr-military")`):

| Ендпоінт | Дозвіл | Що |
|---|---|---|
| `GET /summary` | `hradmin.military.read` | Плитки: військовозобов'язаних, заброньовано (%), бронь ≤ 60 днів, мобілізовані й демобілізовані, зміни за 7 днів за видами |
| `GET /records?q=&status=&service=&reserved=&dueWithin=&departmentId=&cursor=` | `hradmin.military.read` | Реєстр з ПІБ, підрозділом, «бронь до», днями, ланцюжком кроків і етапом задачі. Один запис `access_log` на запит (`military_record_list`, фільтр і кількість) |
| `GET /records/{id}` | `hradmin.military.read` | Картка з розшифрованими реквізитами, журналом змін і задачами; `access_log` |
| `GET /changes?from=&to=&kind=&cursor=` | `hradmin.military.read` | Журнал змін (значення «було/стало» розшифровуються); `access_log` |
| `GET /tasks` · `GET /tasks/{id}` · `POST /tasks/{id}/claim\|stage\|resolve\|reopen` | `hradmin.military.handle` | Задачі військового обліку |
| `POST /import?source=&dryRun=&confirmDeletes=` (multipart `.xlsx`/`.json`, ≤ 20 МБ) | `hradmin.military.import` | Ручний адаптер. Звіт без значень; `access_log` (`action = import`) |
| `GET /imports` | `hradmin.military.import` | Журнал імпортів |

`source` — `file:<код>` (як в Org) або джерело осіб Org для зіставлення (`HrAdmin:Military:Source` за
замовчуванням). Список строків і задач фільтрується в SQL за областю, чужий запис дає 404. Відповіді мають
`Cache-Control: no-store`. OpenAPI (`openapi/hrm.json`) комітимо разом зі змінами.

### Права й ролі (міграція Access, «припущення — підтвердити», Q-89, Q-90)

| Дозвіл | Ролі | Область |
|---|---|---|
| `hradmin.deadline.handle` | `hr_admin` | Підрозділ строку |
| `hradmin.deadline.notice` | `hiring_manager`, `hrbp` | Підрозділ строку (для `military` — лише адресати кроку) |
| `hradmin.data-check.handle` | `hr_admin` | Підрозділ знахідки; без підрозділу — лише область «все» |
| `hradmin.data-check.pay` | `cnb` | Підрозділ (лише `no-salary`) |
| `hradmin.data-check.run` | `hr_admin` | Лише область «все» |
| `hradmin.military.read` | `military_clerk`, `military_lead` | Підрозділ запису |
| `hradmin.military.handle` | `military_clerk`, `military_lead` | Підрозділ |
| `hradmin.military.import` | `military_clerk` | Лише область «все» або «підприємство» (імпорт — повний знімок джерела) |
| `hradmin.military.escalation` | `military_lead` | Підрозділ (повідомлення за 7 днів і після строку) |

Нові ролі `military_clerk` («Військово-обліковий стіл») і `military_lead` («Відповідальний за військовий облік»)
створюються міграцією Access без користувачів. Їх видає адміністратор з `access.assignment.write`. `hr_admin` дозволів
`hradmin.military.*` не має. Роль «HR-директор» з прототипу не створюємо (Q-89).

### Тогли й налаштування (ADR-0006)

| Тогл | Що вмикає | За замовчуванням |
|---|---|---|
| `hr-deadlines` | Строки `employment`: фаза джоби, задачі, повідомлення, `/hr-control` (строки), картка для керівника | вимкнено; Local — увімкнено |
| `hr-data-check` | Нічна перевірка, задачі `data`, `/hr-control` (задачі даних), запуск вручну | вимкнено; Local — увімкнено |
| `hr-military` | Реєстр, імпорт файлу, строки бронювання, події, задачі `military`, `/military`. `IFeatureGuard`: поза Local, CI і Testing не вмикається без `HrAdmin:Military:Approval` у `ReviewedConfiguration` (ADR-0017, Q-06) | вимкнено; Local — увімкнено |
| `hr-military.sync` | Джоба `hr-military-sync` через адаптер з конфігурації (`stub` у Local) | вимкнено; Local — увімкнено |
| `hr-military.manager-notice` | Повідомлення керівнику за 14 днів і його картка | вимкнено; Local — увімкнено |

Settings, окрім порогів (значення за замовчуванням дублюються міграцією Settings):

- `hr-data-check.max-fte` 1.0, `hr-data-check.disabled-rules` `""`, `hr-data-check.return-lookback-days` 30,
  `hr-data-check.reservation-grace-days` 3, `hr-data-check.fix-days` 5;
- `hr-military.delete-max-rows` 50, `hr-military.delete-max-percent` 10;
- `hr-control.task-retention-days` 1095, `hr-control.deadline-retention-days` 400, `hr-control.run-retention-days` 90;
- `hr-military.retention-days-after-exit` 90, `hr-military.change-retention-days` 1095, `hr-military.import-retention-days` 365.

Конфігурація (вибір реалізації, не Settings): `HrAdmin:Military:Adapter` (`stub`/`onec`/порожньо),
`HrAdmin:Military:Source`, `HrAdmin:Military:AllowStub`.

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Коли | Тогл | Що |
|---|---|---|---|
| `hr-military-sync` | кожні 6 год | `hr-military` + `hr-military.sync` | `IMilitarySource.Fetch` → `MilitaryBatchApplier` (як `AbsenceSyncJob`) |
| `hr-data-check-nightly` | 03:15 | `hr-data-check` | Правила БВ-11, `check_run` |
| `hr-deadlines-daily` | 06:30 | `hr-deadlines` / `hr-military` (фази окремо) | Фази `deadlines` (employment), `military-deadlines`, `military-events`. Ранковий дайджест задач даних |
| `hr-control-retention` | 04:10 | завжди (працює з вимкненими тоглами) | Ретенція (нижче) |

Кожна сутність обробляється у власному DI-scope, вибірки йдуть сторінками keyset до кінця. Джоби реєструються завжди
й на кожному тіку перевіряють тогл. Логи містять лише id, коди й кількості. Текст винятку з даними не логується: пишемо
лише тип винятку й код.

### Ретенція (припущення — підтвердити, Q-94)

- `military_record`: через `retention-days-after-exit` (90) після того, як у особи не лишилось активних трудових
  відносин, або після `removed_from_source_at`, запис видаляється разом із журналом змін і задачами. HRM — лише копія,
  первинний облік (форма П-2) веде 1С. Видалення пише `audit` (факт, без значень).
- `military_change` старші за `change-retention-days` видаляються. `military_import` — через `import-retention-days`.
- `control_task` закриті понад `task-retention-days` тому видаляються. `deadline` закриті, прострочені й замінені понад
  `deadline-retention-days` тому видаляються разом з `deadline_step`, якщо в них немає живої задачі (відкритої чи «не
  помилка»). Закриті задачі строку ретенція строків не чіпає: їх видаляє лише ретенція задач. `check_run` — через
  `run-retention-days`.
- `org.import_rejection` живе до наступного імпорту джерела, `org.employment_term` — як копія Org.
- Подія `hr-control.purged` (`TaskIds`) дозволяє Notifications видалити inbox і outbox цих задач. Інакше лист і
  повідомлення в застосунку пережили б саму задачу.

### Фронтенд

| Екран | Хто | Що |
|---|---|---|
| «Строки і контроль даних» (`/hr-control`) | `hr_admin`, `cnb` (лише свої правила) | Шапка «нічна перевірка · <дата, час>» і кнопка «Перевірити зараз». Плитки (БВ-6). Вкладка «Строки»: таблиця «Що / Працівник / Дата / За / Кроки 30·14·7 / Задача», як екран 02 прототипу. Вкладка «Помилки даних»: групи за правилами з кількістю й виконавцем, розгортання до задач |
| «Задача» (`/hr-control/tasks/{id}`) | виконавець | Суб'єкт, знахідка, історія, дії «Взяти», «Опрацьовано», «Не помилка», «Відкрити знову», примітка |
| «Строк працівника» (`/hr-control/notices/{id}`) | керівник-адресат | ПІБ, посада, вид, дата, підказка, до кого звернутися |
| «Військовий облік» (`/military`) | `military_clerk`, `military_lead` | Позначка «доступ: військово-обліковий стіл». Плитки. Реєстр «Працівник / Підрозділ / Бронь до / Залишилось / Ланцюжок повідомлень / Стан». Блок «Зміни за тиждень». Вкладка «Задачі». Кнопки «Звіт для ТЦК» немає |
| «Запис військового обліку» (`/military/records/{id}`) | ті самі | Поля, журнал змін «було/стало», задачі, етап подання |
| «Імпорт військового обліку» (`/military/import`) | `military_clerk` | Файл `.xlsx`/`.json`, пробний запуск, звіт за кодами, підтвердження масового зняття, журнал імпортів, посилання на зразок |
| Імпорт оргструктури (`/org/import`, наявний) | `org.import` | Підказка про аркуш `employment_terms` і звіт за ним |

Меню: «Персонал → Строки і контроль даних», «Персонал → Військовий облік» (видно лише з `hradmin.military.read`).
Модулі `modules/hr-control` і `modules/military`. Лише десктоп, Transloco `uk`, дати `DD.MM.YYYY`. Клієнт генеруємо з
`openapi/hrm.json`. Вхідні кабінету показують нові види без змін у коді.

### Безпека й персональні дані (SDR-0001, ADR-0017)

- **Військові дані** живуть лише в `hradmin.military_*`, мають `[Sensitive]` і шифровані реквізити. Вони не потрапляють
  у `Org.Contracts`, контракти HR Admin для інших модулів, `PendingAction`, події, моделі шаблонів, логи й AI. HR Admin
  не посилається на AiTasks, і тест це перевіряє.
- **Оклади.** Перевірка бачить лише `HasSalary`. Строкові умови зберігаються без сум. Правило `no-salary` іде до C&B.
- **Журнал доступу** (`IAccessLog`): список, картка й журнал змін військового обліку, імпорт, картка повідомлення
  `military`, картка задачі `military`.
- **Психологія.** Модуль її не торкається, ребер немає, рядків `psych` у збірці немає (наявний тест).
- **Публічний хост.** `hrm_public` до `hradmin` доступу не має, `PublicRoleGrants` не змінюємо.
- **Логи.** Імпорт і правила не логують рядків файлу й значень. Звіт імпорту містить номер рядка, `ext_ref` і код.

## Розглянуті підходи

- **`org.military_record`, як у RFC.** Відхилено в ADR-0017: спільне ядро стало б носієм військових даних.
- **Правила перевірки всередині Org.** Відхилено: RFC віддає «перевірки якості даних 1С» HR Admin. Тоді Org мав би знати
  про задачі й виконавців. Org віддає факти, HR Admin вирішує.
- **Таблиця `deadline_rule`, як у RFC (розділ 5).** Відхилено для зрізу: каталог видів — це код (звідки брати дату), а
  пороги й адресати лежать у Settings, як вимагає ADR-0006 для налаштувань. Таблиця дала б другий шлях налаштування
  без екрана. Повернемося, коли з'явиться екран правил.
- **Окремі таблиці `data_quality_issue` і задачі.** Відхилено: БВ-11 вимагає «на кожну помилку — задача», тож цикл
  знахідки й цикл задачі збігаються. Одна `control_task` з `subject_key` дає один список, одні вхідні й одну історію.
- **Задача на кожен поріг.** Відхилено: три задачі на один договір. Задача одна, пороги — повідомлення.
- **Надсилати всі пропущені пороги.** Відхилено: строк, що вперше з'явився за 5 днів, дав би три листи за хвилину.
  Наздоганяння — один крок з об'єднаними адресатами.
- **Керівнику — вхідна дія.** Відхилено: керівнику в HRM нічого виконувати (TDD зрізу 2). Лише повідомлення й картка.
- **ПІБ у тексті листа.** Відхилено: лист іде поза HRM, а SDR-0001 називає тексти повідомлень каналом витоку. ПІБ
  видно на картці після входу.
- **Імпорт військового обліку через Org-файл (ще один аркуш).** Відхилено: тоді кадровик з `org.import` бачив би
  військові дані, і файл оргструктури став би носієм військових даних.

## Де дизайн відходить від BRD і RFC

- **RFC, розділи 2 і 5; SDR-0001, таблиця активів.** Військовий облік лежить у `hradmin`, а не в `org.military_record`
  (ADR-0017). Строкові умови — `org.employment_term`, без сум. Відхилені рядки — `org.import_rejection`. Таблиці
  `deadline_rule` і `data_quality_issue` замінено кодом із Settings і `control_task`.
- **RFC, розділ 6, крок 3 (`OrgSynced` → перевірки).** Перевірка запускається вночі або кнопкою. Подію додамо разом з
  `integ`.
- **БВ-7, «7 → відповідальному».** Тлумачимо як відповідального за військовий облік (`military_lead`), окремого від
  кадровика ВО (`military_clerk`). Додано крок `0:expired`, якого в BRD немає: строк минув, а задача відкрита
  («припущення — підтвердити», Q-89).
- **БВ-5, адресати.** У BRD їх не названо. Беремо прототип: «повідомлення кадровику і керівнику», а для доплати ще й
  C&B (Q-91). Випробувальний термін новачка вже веде справа Onboarding (точки й рішення керівника). Тому
  `probation_end` дає задачу кадровику (оформити наслідки), а керівник може отримати два нагадування з різних
  модулів. Вид вимикається через `hr-deadlines.disabled-kinds`.
- **БВ-11, «вихід з декрету або демобілізація».** Це не помилка даних, а подія, яку треба оформити. Задача тримається до
  резолюції кадровика, бо `hr_event` ще немає.
- **БВ-11, «відсутня дата прийому».** Без дати прийому рядок не потрапляє в копію Org, тому знахідка береться з
  відхилених рядків імпорту.
- **БВ-8, «новоприйнятих».** Задача ставиться всім новоприйнятим, бо статі й віку в Org немає (Q-95).

## Розгортання і відкат

Local і CI. Міграції лише додають:

- **Org** `EmploymentTermsAndRejections`: `employment_term`, `import_rejection`. Імпорт отримує аркуш `employment_terms`
  і коди причин.
- **HrAdmin** `DeadlinesMilitaryChecks`: таблиці вище.
- **Access**: ролі `military_clerk`, `military_lead`, дозволи з таблиці.
- **Settings**: тогли (вимкнено) і налаштування.
- **Notifications**: шаблони `hr-deadlines.*`, `hr-military.*`, `hr-data.issue`.
- **Audit** `AccessLogDetails` (після рев'ю): необов'язкова колонка `audit.access_log.details` (до 500 символів, коди фільтра
  й кількість, без персональних даних).

Контракти лише розширюються: `IEmploymentFacts` (новий), `IEmployeeDirectory.FindPersonsByExtRef` і `GetCards`,
`IHrControlNoticeDirectory`, події `hr-deadlines.step-reached`, `hr-control.task-opened`, `hr-military.event`,
`hr-control.purged`.

**Сіди.**

- Зразок імпорту Org (`GENERATE_SAMPLES=1`) отримує аркуш `employment_terms` з вигаданими доплатами й суміщенням, у
  яких строки 7, 14, 30 і 40 днів, а також два рядки без `hire_date`.
- LocalSeeder заводить вигаданих користувачів «Військовий облік Тестовий» (`military_clerk`, область «все») і
  «Відповідальний ВО Тестовий» (`military_lead`). Він вмикає тогли й запускає заглушку військового обліку: так у Local
  видно всі пороги, події й правила.
- Справжніх даних немає. Зразок файлу військового обліку `samples/military.xlsx` і `.json` теж згенеровано з вигаданих
  даних.

**Відкат** — вимкнути тогли. Строки, кроки й задачі лишаються. Після ввімкнення джоба продовжить без дублів, бо
ідемпотентна. Пропущені пороги наздожене одним кроком. Цей PR несе юридичний замок, тому `hr-military` на
PredProd/Prod не вмикається, доки немає відповіді на Q-06.

## Зміни після рев'ю

Рев'ю зрізу 2026-12-10 (гілка `feat/hrm-hr-events`). Що змінено в коді й у цьому документі:

| № | Знахідка | Що зроблено | Перевірка |
|---|---|---|---|
| 1 | Кількості військового обліку потрапляли в шапку `/hr-control/summary`: фаза бронювання писала `check_run` з кодом `deadlines`, а нічна перевірка додавала військові правила до підсумку `data-check` | Окремі коди `military-deadlines` і `data-check-military`. Шапка HR читає лише `deadlines` і `data-check`. `/military/summary` отримав `lastDeadlines` і `lastDataCheck` зі своїх рядків, екран «Військовий облік» показує «строки бронювання перевірено · <дата>» | Інтеграційний тест `Military_runs_get_their_own_rows_and_the_hr_summary_shows_only_hr_runs`, спек фронтенду |
| 2 | Події несли військові значення: `DueOn` кроку бронювання й `Kind` події `hr-military.event` | `HrMilitaryEvent(TaskId)` без виду. `HrDeadlineStepReached` для `military` — `Kind = null`, `DueOn = null`. Обробники й так беруть дані з `IHrControlNoticeDirectory`. Таблицю подій у «Повідомленнях» виправлено | Тест перевіряє, що payload outbox з id строку не містить дати `reserved_until`, а payload задачі — `mobiliz`/`demobiliz` |
| 3 | Ретенція видаляла строки разом із відкритими задачами. Строк, що минув понад 7 днів тому, ніхто не звіряв, тож його задача висіла відкритою | Ретенція строків пропускає строки з живою задачею і задач не видаляє (це робить ретенція задач, 1095 днів). Звірка живих строків `employment` тепер без нижньої межі: строк закривається, коли трудові відносини закінчились чи строк зник із джерела. Якщо ж джерело досі показує прострочену дату, задача лишається відкритою як прострочена | Тести `Deadline_retention_keeps_a_deadline_with_a_live_task…`, `Employment_term_ends_…` (крок «строк минув понад 7 днів, відносини закінчились») |
| 4 | Правило `demobilized-return` дублювало задачу `military.demobilized` з імпорту | Правило пропускає записи, для яких є задача `military.demobilized` у будь-якому стані | Юніт-тест `Demobilized_return_skips_records_that_already_have_an_import_demobilization_task` |
| 5 | «Відкрити знову» задачі строку лишало строк закритим (`resolved`), і джоба задачу більше не вела | Повторне відкриття оживляє строк (`active` або `expired`, якщо дата минула). Строк видалено ретенцією чи закрито з іншої причини — 409 `task_reopen_not_allowed` | Тести: опрацювати → відкрити знову → строк `active`, повтор джоби не дублює задачу й крок; без строку — 409 |
| 6 | Імпорт писав `access_log` з дією `view` і посилався на id імпорту, якого після пробного запуску чи 409 немає. Журнал імпортів не перевіряв область і не писав журнал доступу | Нова дія `import` в `AccessActions` (обмеження `check` на `action` в `audit.access_log` немає, тож міграція потрібна лише для `details`, див. п. 8). Застосований імпорт — `military_import` з id імпорту. Пробний запуск і масове зняття без підтвердження — `military_import_attempt` з нульовим UUID і причиною в `details` (`dry_run` / `confirmation_required`), бо `entity_id` не може бути `null`. `GET /imports` — лише з областю «все» (як сам імпорт), перегляд пишеться в `access_log` | Тести `Import_xlsx_and_json_…`, `A_mass_removal_needs_confirmation_…` |
| 7 | Конфлікт унікальності мовчки губив правило; кнопка й нічна джоба могли йти паралельно | Конфлікт — одна повторна спроба з чистим scope, друга невдача рахується в `failed`. Перевірка йде під session-level advisory lock (`pg_try_advisory_lock(hashtext('hradmin.data-check'))`): нічний тік, коли блокування зайняте, пропускається, кнопка відповідає 409 `data_check_running` | Тест `The_manual_and_the_nightly_data_check_never_run_at_the_same_time` |
| 8 | Дії над військовою задачею повертали повну картку без запису в `access_log`. Запис списку мав `entity_id` користувача, без фільтра й кількості | `claim`, `stage`, `resolve`, `reopen` військової задачі пишуть `military_task`. Списки (`military_record_list`, `military_change_list`) пишуть рядок на кожен показаний запис (`entity_id` — запис), а якщо список порожній, то один рядок з нульовим UUID. У новій колонці `audit.access_log.details` (міграція Audit `AccessLogDetails`, `IAccessLog.RecordMany(…, details)`) лежать коди фільтра й кількість. Пошуковий текст не пишемо, бо це ПІБ: лише `q=set`. Плитки — `military_summary` з нульовим UUID | Тест `Every_military_view_goes_to_the_access_log` рахує записи за `entity_type`, користувачем і своїми записами. Питання Q-98 |
| 9 | Юридичний замок перевірявся лише під час увімкнення тоглу | `MilitaryApproval` (раз на процес) і `MilitaryGate`: поза Local, CI і Testing без `HrAdmin:Military:Approval` військовий облік поводиться як вимкнений тогол. Ендпоінти `/military/*` відповідають 404, вхідні порожні, джоби й `IHrControlNoticeDirectory` нічого не роблять. Раз на процес у журнал іде попередження без даних | Тест `Without_the_legal_approval_outside_test_environments_the_military_module_behaves_as_disabled` |
| 10 | Задачі й строки без підрозділу нікого не повідомляли | Новий `IAccessDirectory.FindUsersByPermissionInAllScope`: адресати — користувачі з дозволом в області «все» (лише вони бачать такі задачі). Те саме для дайджесту й кроків строку. Аудиторія `cnb` без підрозділу пропускається | Тест `A_data_task_without_a_department_notifies_users_with_the_all_scope` |
| 11 | Строк, дата якого переїхала за вікно порогів, закривався як `source_removed` | Звірка дивиться на джерело на 10 років уперед. Якщо строк є з іншою датою, він `superseded` (`date_changed`), а задача закривається з `date_changed` | Тест `Employment_term_ends_…` (+200 днів) |
| 12 | Тести: `>= 0` перед ретенцією; лічильник `access_log` за префіксом без прив'язки до своїх записів | Ретенція: повідомлення є до видалення (`> 0`) і зникають після. Додано шлях «звільнився 91 день тому». Журнал доступу перевіряється за `entity_type`, користувачем і `entity_id` | Ті самі тести |
| 13 | `EnsureLive` брав `DateTimeOffset.UtcNow`. Дію над чужою взятою задачею міг виконати будь-хто без сліду. Кнопка «Перевірити зараз» виконується в HTTP-запиті | Час — через `TimeProvider`. Етап, «Опрацьовано» й «Не помилка» над задачею, яку взяв інший, дозволені тому, хто має дозвіл задачі в її області: задача переходить до нього, в історії лишається `taken_over` (Q-97). «Взяти» чужу задачу — як і раніше 409. Перевірка кнопкою лишається синхронною: Web-хост не має Hangfire. Взаємовиключність дає п. 7, частоту обмежує 429. Відхід від TDD, де було «ставить джобу в чергу» | Тест взяття й опрацювання задачі іншим працівником столу |

Нові відкриті питання: Q-97 (хто може опрацювати задачу, взяту колегою), Q-98 (деталізація журналу доступу до списків).

## Перевірка

- **Юніт.**
  - `DeadlineEngine`: усі пороги; наздоганяння одним кроком з об'єднанням адресатів; зміна дати (`superseded`, нова
    задача); зникнення джерела; `expired`; повтор у той самий день; межі Києва (`TimeProvider`, 23:59 / 00:01).
  - `ThresholdParser`: некоректні значення, повтори, порожній список.
  - Правила `DataCheckRules` на таблицях фактів: кожне правило — позитивний, негативний і граничний випадок; FTE рівно
    1,0 і 1,01; сумісництво; керівник підрозділу без керівника.
  - Цикл задачі: `open` → `auto_closed` → знову `open`; `dismissed` тримається; `done` і повторна знахідка.
  - Валідатор рядка військового обліку. Детермінованість заглушки. Білий список ключів моделі `hr-military.*`.
- **Інтеграційні (Testcontainers).**
  - Імпорт Org з `employment_terms` → `ListTermEnds` бачить доплату без суми.
  - Рядок без `hire_date` → `import_rejection` → задача `missing-hire-date`. Наступний виправлений імпорт → задача
    `auto_closed`.
  - `hr-deadlines-daily` двічі поспіль → рівно одна задача й один крок на поріг, по одному листу й одному
    повідомленню в застосунку кожному адресату.
  - Керівник без зв'язку з особою → кроку без `manager`, позначка на задачі.
  - Імпорт військового обліку `.xlsx` і `.json` з однаковим результатом. `dryRun` нічого не змінює. Масове зняття
    без `confirmDeletes` → 409.
  - Мобілізація → задача й журнал. Шифр `v1:` у `tcc`, `reservation_ref`, `values`, `note`. У `audit.change_log`
    лише назви полів.
  - Ланцюжок 60/30/14/7/0 на вигаданому записі (час зсувається через `FakeTimeProvider`).
  - Без `hr-military.manager-notice` керівник нічого не отримує й картка → 404. З тоглом картку бачить лише адресат,
    інший керівник того самого підрозділу → 404, а перегляд адресатом пише `access_log`.
  - `hr_admin` → 404 на всіх `/military/*` і не бачить `hr-military.task` у вхідних. `military_clerk` чужого підрозділу
    → 404.
  - Тексти листів не містять ПІБ, статусу й ТЦК.
  - Тогли вимкнено → 404, порожні вхідні, джоби повертають 0.
  - `IFeatureGuard` не вмикає `hr-military` у `Production` без `HrAdmin:Military:Approval`.
  - Ретенція видаляє запис через 90 днів після звільнення разом з журналом і задачами. `hr-control.purged` чистить inbox
    і outbox.
  - Заглушка в середовищі `Production` → хост не стартує.
- **Архітектурні.**
  - Нових ребер графа немає. HrAdmin не посилається на AiTasks, Psychology, Onboarding, Notifications.
  - Публічні типи `Org.Contracts` не мають властивостей з `military`, `reserv`, `mobiliz`, `tcc`; типи
    `HrAdmin.Contracts`, що їх читають інші модулі, теж (новий тест у дусі `CabinetDataRules`).
  - Властивості `MilitaryRecord` і `MilitaryChange.Values`, `ControlTask.Note` мають `[Sensitive]`.
  - Кожен ендпоінт має дозвіл і тогл. Події мають стабільні `[IntegrationEvent]`. Реалізації `IPendingActionSource` без
    змін за складом модулів.
- **Наскрізно в браузері.**
  - Кадровик завантажує зразок оргструктури → «Перевірити зараз» → бачить «Немає дати прийому: 2» і задачу → у
    вхідних «Закінчується строковий договір · 7 дн» → «Опрацьовано: продовжено».
  - «Військовий облік Тестовий» імпортує зразок → реєстр із ланцюжком кроків → етап «документи зібрано».
  - Керівник відкриває повідомлення й бачить лише ПІБ і дату.

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md)):

1. **Q-89.** Хто такі «кадровик» і «відповідальний» у ланцюжку бронювання. Ролі `military_clerk`, `military_lead`;
   чи бачать військовий облік `hr_admin` і HR-директор (прототип); чи потрібен крок «строк минув».
2. **Q-90.** Що повідомляти керівнику за 14 днів до кінця бронювання: лише ПІБ і дату в HRM, лист без ПІБ; кому, якщо
   прямий керівник не має облікового запису (Q-33); чи можна взагалі (Q-06, Q-59).
3. **Q-91.** Які строкові умови вести для БВ-5 (доплата, суміщення, виконання обов'язків, тимчасове переведення,
   декрет, інші), чи є їх дати у вивантаженні 1С, кому повідомляти про кожен вид і чи однакові пороги 30/14/7.
4. **Q-92.** Правила нічної перевірки: що таке «неправильний статус»; чи рахувати FTE по сумі з внутрішнім
   сумісництвом і яка межа; чи помилка — керівник підрозділу без керівника. Пов'язане з Q-38 (хто виправляє).
5. **Q-93.** Формат і частота вивантаження військового обліку до появи API (XLSX за нашим шаблоном, JSON, XML
   EnterpriseData), повний знімок чи зміни, і яка форма «Звіту для ТЦК». Пов'язане з Q-11, Q-37.
6. **Q-94.** Скільки зберігати копію військового обліку після звільнення (90 днів), журнал змін і закриті задачі
   (3 роки), і чи треба зберігати історію повідомлень як доказ виконання обов'язку.
7. **Q-95.** Новоприйняті, звільнені, мобілізовані, демобілізовані: які дії обов'язкові (наприклад, повідомлення ТЦК у
   визначений строк) і чи ставити задачу всім новоприйнятим без статі й віку (Q-62).
8. **Q-96.** Вихід з декрету й демобілізація: що саме оформлює кадровик і чи достатньо ручної позначки до появи
   кадрових подій (`hr_event`).
9. **Q-97.** Хто може опрацювати задачу, яку взяв колега: будь-хто з дозволом в області (зараз, з подією `taken_over`)
   чи лише керівник групи.
10. **Q-98.** Чи достатньо журналу доступу до списків військового обліку з рядком на кожен показаний запис і кодами
    фільтра без пошукового тексту.
11. Пов'язані: Q-06 (вимоги до військового обліку — блокує ввімкнення `hr-military` поза Local), Q-11, Q-33, Q-37,
   Q-38, Q-55, Q-59, Q-61, Q-62.

**Технічні ризики.**

- **Модель даних 1С попередня.** Поля строкових умов і військового обліку вигадано без реального вивантаження (Q-11,
  Q-37). Зміниться лише адаптер і мапер: правила працюють з `MilitaryRow` і фактами Org.
- **Немає зв'язку користувача з особою (Q-33).** Керівник часто не отримає повідомлення. Задача кадровика показує це
  явно.
- **Шум задач `military.new-hire`.** Закриваються резолюцією `not_applicable`, без повторів.
- **Розмір PR.** Зріз зачіпає Org, HrAdmin, Access, Settings, Notifications і два нові екрани. Якщо PR виходить
  завеликим, ділимо на бекенд і фронтенд, як попередні зрізи. Якщо й цього мало, другим PR іде військовий облік
  (БВ-7, БВ-8), бо він незалежний від строків і перевірки, крім правил `military-*` / `reservation-expired`, які
  вмикаються разом з ним.

## Відстрочка від мобілізації (2026-12-22, Q-324)

Робоче рішення: відстрочка — окремі поля запису, а не різновид бронювання.

- Необов'язкові колонки файлу: `deferred` (так або ні) і `deferred_until`. Файл без колонок відстрочку не змінює. Дата необов'язкова: без неї
  нагадування немає.
- Підставу відстрочки не зберігаємо й не імпортуємо: вона може розкрити стан здоров'я чи сімейні обставини.
- Строк іде тим самим ланцюжком, що й бронювання (задача `military.deferral` тим самим ролям), але керівникові не повідомляємо.
- Лічильник `deferred` — лише в наявних військових показниках рівня підприємства. Місяці, збудовані раніше, показують «немає даних».

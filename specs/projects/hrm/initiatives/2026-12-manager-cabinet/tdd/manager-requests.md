---
type: tdd
title: Кабінет керівника, зріз 3 — запити керівника до HR (переведення, оклад, доплата, навчання, резерв, наставник, звільнення, інше) з однокроковим погодженням через IProcessEngine
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/16]
created: 2026-12-10
updated: 2026-12-10
---

# Кабінет керівника, зріз 3: запити керівника до HR — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл треба перейменувати на `AC-<n>-manager-requests.md`. PRD немає, вимоги взято
з [BRD кабінету керівника](../brd.md): БВ-9 (погодити переведення й зовнішнє навчання, ініціювати кадровий резерв,
призначити наставника, запросити консультацію HR) і БВ-10 (ініціювати переведення, зміну зарплати, доплату, навчання,
звільнення). HR-бік узгоджено з [BRD кадрової автоматизації](../../2026-12-hr-admin-automation/brd.md), БВ-2 («заявка
керівника на переведення»), БВ-3 («заявка на зміну окладу») і БВ-4 (звільнення). Навчання, резерв і наставників
узгоджено з [BRD розвитку](../../2026-12-people-development/brd.md), БВ-4 і БВ-8.

Зріз продовжує [зріз 1](manager-home.md) і [зріз 2](manager-team-absences.md). У зрізі 2 записано: «Наступний зріз:
однокрокові запити через `IProcessEngine` з ручним адаптером (ADR-0011), багатокрокові — BPMS». Цей документ так і робить.
Рішення, на які спираємося: ADR-0001, ADR-0006, ADR-0008, ADR-0010, ADR-0011, ADR-0013, ADR-0015,
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md). Контракт порту `IProcessEngine` записано в новому
[ADR-0016](../../../adr/0016-process-engine-port.md). Справу звільнення беремо з
[TDD «Звільнення»](../../2026-12-onboarding-offboarding/tdd/offboarding.md). У прототипі є лише кнопка «ініціювати
кадрові процеси», тому екрани нижче — припущення, їх треба підтвердити з керівниками.

Власник продукту 2026-12-10: «розробляй на моках, питання виписуй окремо». Тому до AI BPMS запитів не робимо. Адаптер BPMS
працює з клієнтом-заглушкою і лише в Local і Testing.

## Мета і критерій успіху

1. **Новий запит.** Керівник (`hiring_manager`) або HRBP у кабінеті натискає «Новий запит до HR» (або дію в рядку
   «Команди»), обирає вид і працівника зі своєї області, заповнює форму виду, додає файли й надсилає. Видів вісім:
   переведення, зміна окладу, доплата чи премія, навчання, кадровий резерв, наставник, звільнення, інше питання до HR.
   Поки запит не надіслано, він лежить як чернетка. Працівника поза областю API не приймає: 404.
2. **Однокрокове погодження (ADR-0011).** Надісланий запит іде в `IProcessEngine`. Ручний адаптер створює один крок
   «погоджено / відхилено». Цей крок бачать у вхідних (`processes.approval`) лише ті, хто має дозвіл на рішення для цього
   виду в області підрозділу запиту. Один з них бере запит у роботу, далі вирішує: погоджує або відхиляє з
   обов'язковим коментарем. Свій власний запит вирішити не можна (принцип чотирьох очей): 409.
3. **Виконання.** Погоджений запит кадровик виконує поза HRM: наказ, 1С, LMS. Потім ставить «Виконано» з приміткою й
   файлом (ADR-0008: HRM у 1С не пише). Погоджений запит на звільнення сам стає справою звільнення в Onboarding
   (`exit_case.source = hradmin`), і обхідний лист іде вже за TDD «Звільнення».
4. **Уточнення.** Кадровик може поставити ініціатору питання. Запит отримує позначку «очікує відповіді», а в ініціатора
   з'являється вхідна дія. Ініціатор відповідає коментарем або файлом. Кадровик може залишати внутрішні нотатки, яких
   ініціатор не бачить. Крок погодження від цього не змінюється.
5. **BPMS за тоглом.** Коли тогл `processes.bpms` увімкнено і ключ процесу є в `processes.bpms-keys`, той самий запит
   іде в адаптер BPMS. Код HrAdmin від цього не змінюється. У Local і Testing адаптер працює з `StubBpmsClient`, а
   результат імітує ендпоінт, якого немає на інших середовищах. Поза Local і Testing тогл не вмикається, поки клієнт —
   заглушка: це забезпечує `IFeatureGuard`.
6. **Видимість.** Ініціатор бачить свої запити. Керівник і HRBP бачать запити видів із видимістю `scope` по своєму
   піддереву. Запити видів `restricted` (оклад, доплата, переведення, звільнення) бачать лише ініціатор і ті, хто їх
   вирішує або виконує. Запитів про себе (суб'єкт — я) не бачить ніхто, крім ініціатора. Чужий запит — 404.
7. **Захист даних.** Поля форми (суми, коментарі, причини) шифруються через `IFieldProtector`, мають `[Sensitive]` і
   не потрапляють в `audit.change_log`, логи, події, тексти повідомлень і payload процесу. Перегляд запиту `restricted`
   не ініціатором і завантаження файлу пишуться в `audit.access_log`.
8. **Тогли.** Тогл `hr-requests` за замовчуванням вимкнено (увімкнено лише в Local). Види з оплатою й звільнення мають
   окремі тогли, вони теж вимкнені. Коли тогл вимкнено, ендпоінти відповідають 404, вхідних немає, джоби нічого не
   роблять.
9. Усі перевірки попередніх зрізів лишаються в силі: області, `[Sensitive]`, аудит, граф модулів, `./build.sh verify`,
   наскрізний сценарій у браузері.

## Як зараз

Код на `main` станом на 2026-12-10 (`c398511`, злиті PR 11, 12, 14).

- `IProcessEngine` у коді немає. Він згадується лише в RFC (розділ 6, «AI BPMS»: `Start(processKey, payload,
  correlationId)`, вебхук `/hooks/bpms` на `Hrm.Public`), в ADR-0011 і в TDD онбордингу й звільнення як майбутній
  `Processes.Contracts` з подією `processes.completed`. Модулів Processes (`proc`) і HR Admin (`hradmin`) у
  `ModuleCatalog` немає (`Platform/Hrm.Platform.Web/ModuleCatalog.cs:24-39`). Вебхуків у `Hosts/Hrm.Public` немає.
- Вхідні: платформний порт `IPendingActionSource` (`Platform/Hrm.Platform/Work/PendingActions.cs`). Кабінет збирає всі
  реалізації (`ManagerCabinet/Application/Queries.cs:284`). Тест фіксує, що порт реалізують лише Onboarding і Recruiting
  (`Tests/Hrm.ArchitectureTests/ModuleGraphRules.cs:180`).
- Граф модулів: ManagerCabinet → Org, Recruiting, Onboarding, Access, Audit, і на кабінет ніхто не посилається;
  Onboarding → Recruiting, Org, Access, Files, CandidatePortal, Audit; Notifications → Recruiting, Access, AiTasks,
  Onboarding (`ModuleGraphRules.cs:20,32,36`).
- Access: є `IAccessDirectory.FindUsersByRole(roleCode, departmentId)` і `FindUserByEmployee(employeeId)`
  (`Access.Contracts`, рядки 8 і 23). Пошуку користувачів за дозволом немає. `access.user.employee_id` здебільшого
  порожній (Q-33). `ICurrentUser.EmployeeId` є (`Platform/Hrm.Platform/Security/CurrentUser.cs:20`). Ролі: `hiring_manager`,
  `hrbp`, `hr_admin`, `cnb` (C&B, має `org.salary.read`), `employee`. Ролі відділу навчання немає.
- Org: оклад зберігається на штатній одиниці (`OrgEntities.cs:91`). `IEmployeeDirectory.GetEmployment(employmentId)` і
  `IOrgOverview.ListEmployees(departmentIds, …)` повертають дані без окладу.
- Onboarding: справа звільнення `exit_case` має `source` у переліку `manual`, `probation`
  (`Onboarding/Domain/ExitEntities.cs:9-12`). TDD «Звільнення» вже резервує значення `hradmin`. Одна активна справа на
  трудові відносини забезпечена частковим унікальним індексом. Наставника новачку призначає керівник своєї справи
  через `PUT /onboarding/cases/{id}/mentor` (`OnboardingEndpoints.cs:83`).
- Платформа: `IFieldProtector` (AES-GCM з контекстом), `[Sensitive]`, `IFeatureGuard` (заборона вмикати тогл),
  `IAccessLog` (`Audit.Contracts`), `FileUploadRules` (`Files.Contracts`), `RequireAuthenticatedUser()`.

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Багатокрокові маршрути: згода керівника, що приймає (переведення), C&B → фінанси → директор, юрист для недобровільного звільнення | БВ-9, БВ-2 і БВ-3 HR Admin | Лише AI BPMS (ADR-0001, ADR-0011). Порт і адаптер BPMS є, реального клієнта немає (Q-81, Q-83) |
| Вебхук `/hooks/bpms` на `Hrm.Public` з HMAC і реальний `HttpBpmsClient` | — | Немає API AI BPMS і секрету (Q-83). Точка прийому результату `IProcessCallbackSink` уже є, вебхук лише викличе її |
| Контроль бюджету ФОП і зарплатного діапазону при зміні окладу чи доплаті | БВ-3, БВ-9 HR Admin | Немає `payroll_fact` і діапазонів (Q-55, Q-82). Рішення ухвалює C&B вручну |
| Показ поточного окладу у формі | БВ-10 | Q-55: оплати в кабінеті немає. C&B бачить оклад в Org за `org.salary.read` |
| Кадрова подія `hradmin.hr_event`, передача в 1С і DocNet, наказ | БВ-1–4 HR Admin | ADR-0008, етап 2. Поки що «Виконано» ставиться вручну |
| Автопризначення курсу, запис у резерв, наставник поза адаптацією як сутності | БВ-4, БВ-8 розвитку | Модуль Development. Тоді він підпишеться на `hr-requests.approved` за видами `training`, `reserve`, `mentor`. Поки що виконання ручне |
| Нова вакансія, офер, погодження заявки на підбір | БВ-9, БВ-10 | Уже є в Recruiting. У «Новому запиті» це плитка-посилання на заявку на підбір |
| Наставник новачку на адаптації | БВ-9 | Уже є в Onboarding (`PUT /onboarding/cases/{id}/mentor`). Плитка веде туди. Вид `mentor` — для працівників поза адаптацією |
| Запит консультації психолога | БВ-9 | Працівник записується сам, без керівника (ADR-0014). Керівник не дізнається, чи був запис (Q-47) |
| Заява на відпустку, перенесення графіка | БВ-10 | Документ 1С і процес HR Admin/BPMS (зріз 2) |
| Запит від самого працівника про себе, кабінет працівника із запитами | — | Окремий зріз після Q-80 |
| Повернення на доопрацювання як крок процесу | — | ADR-0011 дозволяє лише «погоджено / відхилено». Замість цього є уточнення коментарем і копія відхиленого запиту |
| Налаштування видів і полів в UI | — | Довідник видів сідиться міграцією (ADR-0006), а поля описані в коді |

## Рішення

### Де живуть запити: модуль HR Admin, процес — модуль Processes

Обидва модулі вже є в RFC (розділ 2), тому нових модулів поза RFC у зрізі немає. З'являються лише перші таблиці цих двох
модулів.

- **HR Admin (`hradmin`) володіє запитом.** За RFC HR Admin відповідає за кадрові події (переведення, зміна окладу,
  звільнення), а БВ-2 і БВ-3 кадрової автоматизації починаються з «заявки керівника». Запит — це вхід кадрового
  процесу, і обробляє його кадрова служба. У зрізі модуль має лише запити. `hr_event`, строкові події й контроль ФОП
  з'являться в ньому пізніше, вже окремими зрізами.
- **Processes (`proc`) — лише міст до процесу.** Модуль зберігає запуск (хто, коли, яким рушієм, з яким результатом), а
  змісту запиту не зберігає. RFC прямо каже: «HRM зберігає лише id запуску, підсумковий статус і хто погодив». Порт
  потрібен не лише запитам: TDD онбордингу й звільнення вже чекають на `Processes.Contracts`. Тому порт живе в окремому
  модулі, а не всередині HR Admin.
- **Чому не ManagerCabinet.** За RFC кабінет не має власних таблиць і є листом графа. Запити обробляє HR, а не кабінет,
  і HRBP теж їх створює. Таблиці в кабінеті зламали б обидва правила. Кабінет у зрізі не змінюється: вхідні
  з'являються через порт, а екрани запитів кличуть `/api/v1/hr-requests` напряму.
- **Чому не окремий модуль `Requests`.** Його немає в RFC (ADR-0010: модуль на схему, нове ребро — свідоме рішення). Види
  запитів — це входи процесів HR Admin і Development. Окремий модуль став би третім власником тих самих кадрових подій.
- **Навчання, резерв, наставник** живуть у HR Admin як запит, а не як сутність. Коли з'явиться Development, він
  підпишеться на подію погодження й створить свої сутності: курс, резервіста, наставництво. HR Admin від цього не
  зміниться.

Граф (нові ребра, `ModuleGraphRules`):

| Ребро | Навіщо |
|---|---|
| `Processes → —` | Лише платформа. Processes не знає доменних модулів, і це закріплено тестом |
| `HrAdmin → Org, Access, Files, Processes, Audit` | Працівник і трудові відносини, імена й пошук за дозволом, вкладення, порт процесу, журнал доступу |
| `Onboarding → HrAdmin` | Підписка на `hr-requests.dismissal-approved`: справа звільнення з запиту |
| `Notifications → HrAdmin` | Підписка на події запитів і `IHrRequestNoticeDirectory` (номер, назва виду, ініціатор) |

HR Admin не посилається на Onboarding, ManagerCabinet, Notifications, Psychology, AiTasks і CandidatePortal. Циклів
немає. ManagerCabinet лишається листом.

### Порт `IProcessEngine` (ADR-0016)

`Processes.Contracts`:

```
ProcessStart(ProcessKey, SourceModule, CorrelationId, DepartmentId, DecidePermission, InitiatorUserId,
             Title, Subject, Link, DueOn, Data: IReadOnlyDictionary<string,string>)
IProcessEngine
  Task<ProcessStarted> Start(ProcessStart start, ct)          // ідемпотентно за (SourceModule, CorrelationId)
  Task Cancel(Guid runId, ct)                                 // ідемпотентно; завершений запуск не змінює
  Task<IReadOnlyList<ProcessRunInfo>> Get(IReadOnlyCollection<Guid> runIds, ct)
  Task Purge(Guid runId, ct)                                  // ретенція власника: стирає коментар рішення й тему
IManualApprovals                                              // лише для запусків рушія Manual
  Task<bool> CanDecide(Guid runId, ct)
  Task<ManualStepResult> Claim(Guid runId, ct)
  Task<ManualStepResult> Decide(Guid runId, bool approve, string? comment, ct)
[IntegrationEvent("processes.completed")]
ProcessCompleted(RunId, SourceModule, ProcessKey, CorrelationId, Outcome, DecidedByUserId?, CompletedAt)
```

- **`Data`** містить лише id, дати, числа й коди (`^[a-z0-9_.:-]{1,64}$`). Валідатор у `Start` відхиляє решту. Сум,
  ПІБ і коментарів тут немає (RFC: «payload без ПД»). `Title` і `Subject` складає модуль-власник із назви виду, номера,
  посади й підрозділу, без ПІБ. Так само зроблено в `PendingAction`
  (з 2026-12-31 ім'я людини може бути в окремому полі `PersonName`, див. [TDD](../../2026-12-everyday-usability/tdd/people-lists-navigation.md); у запитах до HR воно не заповнюється).
- **Вибір рушія.** Рушій BPMS обирається, коли тогл `processes.bpms` увімкнено і ключ є в Settings
  `processes.bpms-keys`. Інакше працює ручний рушій. Рушій фіксується в запуску на все його життя: перемикання тоглу
  не переносить запуски, що вже йдуть.
- **Ручний рушій (`ManualProcessEngine`).** Один крок. `Start` створює `proc.process_run` зі статусом `running`. Крок
  бачать у вхідних (`processes.approval`) ті, хто має `DecidePermission` в області `DepartmentId`. Коли кадровик бере
  запуск через `Claim`, крок лишається лише в його вхідних. `Decide` перевіряє дозвіл і область через `IDataScope`,
  перевіряє, що вирішує не `InitiatorUserId` (`self_approval`), і що коментар є при відхиленні. Потім завершує запуск і
  в тій самій транзакції пише `processes.completed` в outbox.
- **Рушій BPMS (`BpmsProcessEngine`)** кличе внутрішній `IBpmsClient` (`Start`, `Cancel`). У зрізі є лише
  `StubBpmsClient`: він повертає вигаданий `external_id` і нікуди не ходить. Startup-перевірка дозволяє
  `Processes:Bpms:Client = Stub` лише в Local і Testing. `IFeatureGuard` не дає ввімкнути `processes.bpms` там, де
  клієнт — заглушка. Результат приймає внутрішній `IProcessCallbackSink.Complete(externalId, outcome, decidedBy, comment)`.
  У Local і Testing його кличе `POST /api/v1/processes/runs/{id}/stub-complete`. Пізніше це робитиме вебхук.
- **Збій запуску BPMS.** Запуск лишається в `starting`. Джоба `processes-sync` повторює спробу з наростаючою паузою
  (не довше 1 год). Після `processes.bpms-alert-after` спроб (5) кадровик з `processes.run.manage` бачить дію
  `processes.attention` і може перевести запуск на ручне погодження (`fallback-manual`). Це запасний шлях ADR-0011.
- **Окремі коміти (як в ADR-0015).** Processes і HR Admin мають різні DbContext, тому спільної транзакції немає.
  Порядок такий: власник зберігає свій стан, потім кличе порт, потім окремим збереженням ставить позначку. Якщо
  посередині стається збій, стан довершують джоба або подія `processes.completed`. Обробник події ідемпотентний.

### Дані

**Схема `proc`:**

| Таблиця | Ключове |
|---|---|
| `process_run` | `id`, `process_key`, `source_module`, `correlation_id` (унікальний `(source_module, correlation_id)`), `engine` (`manual`/`bpms`), `status` (`starting`/`running`/`completed`/`cancelled`), `department_id`, `decide_permission`, `initiator_user_id`, `assignee_user_id?`, `claimed_at?`, `title`, `subject`, `link`, `due_on?`, `data jsonb` (лише коди й id), `external_id?`, `attempts`, `next_attempt_at?`, `last_error` (код, без тексту відповіді), `outcome?` (`approved`/`rejected`/`cancelled`), `decided_by_user_id?`, `decided_at?`, `decision_comment` (`[Sensitive]`, шифр, контекст `proc.process_run:{id}:decision_comment`), `completed_at?`, `purged_at?`, `xmin` |
| `run_event` | `run_id`, `kind` (`started`, `claimed`, `decided`, `cancelled`, `bpms_started`, `bpms_error`, `callback`, `fallback_manual`, `purged`), `actor_user_id?`, `at`, `data jsonb` (лише коди) |

**Схема `hradmin`:**

| Таблиця | Ключове |
|---|---|
| `request_type` | Довідник міграцією. `code` (PK), `name`, `description`, `category` (`personnel`, `pay`, `development`, `general`, `dismissal`), `decide_permission`, `visibility` (`scope`/`restricted`), `subject` (`required`/`optional`), `fulfilment` (`manual`/`offboarding`), `feature_key?`, `sla_days`, `form_version`, `sort_order`, `active` |
| `hr_request` | `id`, `number` (послідовність `hr_request_number_seq`, показ `HR-000123`), `type_code` (FK), `form_version`, `status`, `initiator_user_id`, `department_id`, `department_name` (знімок), `subject_person_id?`, `subject_employment_id?`, `subject_user_id?` (через `FindUserByEmployee` при надсиланні), `subject_name` (`[Sensitive]`, знімок), `position_name` (знімок), `effective_date?`, `payload` (`[Sensitive]`, шифрований JSON форми, контекст `hradmin.hr_request:{id}:payload`), `process_run_id?` (унікальний), `engine?`, `handler_user_id?`, `awaiting` (`none`/`initiator`/`handler`), `submitted_at?`, `due_on?`, `outcome?`, `decided_by_user_id?`, `decided_at?`, `decision_comment` (`[Sensitive]`, шифр), `done_at?`, `done_by?`, `done_note` (`[Sensitive]`, шифр), `cancelled_at?`, `cancelled_by?`, `cancel_reason` (`[Sensitive]`, шифр), `copied_from_id?`, `purged_at?`, `created_at`, `updated_at`, `xmin`. Індекси: `(status, department_id)`, `(initiator_user_id, status)`, `(subject_person_id)`, `(handler_user_id, status)` |
| `hr_request_event` | Історія: `request_id`, `kind`, `from_status?`, `to_status?`, `actor_user_id?`, `at`, `data jsonb` (коди й id, без сум і текстів) |
| `hr_request_comment` | `id`, `request_id`, `author_user_id`, `kind` (`question`/`answer`/`note`), `internal` (bool; лише для HR), `body` (`[Sensitive]`, шифр, контекст `hradmin.hr_request_comment:{id}:body`), `created_at` |
| `hr_request_file` | `request_id`, `file_id`, `kind` (`attachment`/`fulfilment`), `added_by`, `added_at`; унікальний `(request_id, file_id)` |

**Види запитів** (сід міграцією; поля, SLA й хто вирішує — «припущення — підтвердити», Q-79):

| `code` | Назва | Поля форми (у `payload`) | Вирішує (`decide_permission`) | Видимість | Виконання | Тогл | SLA, дн |
|---|---|---|---|---|---|---|---|
| `transfer` | Переведення | трудові відносини; цільовий підрозділ; цільова посада (з `IOrgOverview.GetStaffing` цільового підрозділу) або текст; дата; новий оклад (необов'язково, грн); тимчасово до (необов'язково); обґрунтування | `hradmin.request.decide-pay` | `restricted` | `manual` | `hr-requests.pay` | 5 |
| `salary_change` | Зміна окладу | трудові відносини; новий оклад, грн/міс; дата; обґрунтування | `hradmin.request.decide-pay` | `restricted` | `manual` | `hr-requests.pay` | 5 |
| `allowance` | Доплата чи премія | трудові відносини; вид (`combination` суміщення, `extended_duties` розширення зони, `acting` виконання обов'язків, `one_time_bonus` разова премія, `other`); сума грн або відсоток окладу (одне з двох); період з–по (для разової премії — місяць); обґрунтування | `hradmin.request.decide-pay` | `restricted` | `manual` | `hr-requests.pay` | 5 |
| `training` | Навчання | працівник; назва програми чи курсу; провайдер; формат (`external`/`internal`/`online`); дати; орієнтовна вартість, грн (необов'язково); мета | `hradmin.request.decide-development` | `scope` | `manual` | — | 5 |
| `reserve` | Кадровий резерв | працівник; цільова посада (Org) або текст; готовність (`ready_now`/`one_year`/`over_one_year`); обґрунтування | `hradmin.request.decide-development` | `scope` | `manual` | — | 10 |
| `mentor` | Наставник | працівник (поза адаптацією); наставник (працівник Org); період; мета | `hradmin.request.decide-development` | `scope` | `manual` | — | 5 |
| `dismissal` | Звільнення | трудові відносини; запланований останній день; ініціатива (`employee` заява працівника / `employer` / `mutual`); коментар; файл заяви (необов'язково) | `hradmin.request.decide` | `restricted` | `offboarding` | `hr-requests.dismissal` | 2 |
| `hr_question` | Інше питання до HR | працівник (необов'язково) або підрозділ; тема (`documents`, `schedule`, `org_structure`, `consultation`, `other`); текст | `hradmin.request.decide` | `scope` | `manual` | — | 3 |

Поля кожного виду описано в коді: record форми з валідатором (`TransferForm`, `SalaryChangeForm`…). Форма серіалізується
в JSON і шифрується цілком. Окремими колонками лишаються лише поля, за якими є фільтр або маршрут: суб'єкт, підрозділ,
дата. Правила валідації: сума > 0, ≤ 10 000 000, два знаки після коми; відсоток у (0; 100]; дата набрання чинності не
раніше ніж за `hr-requests.backdate-days` (30) днів у минулому; «по» ≥ «з»; цільовий підрозділ існує. Для звільнення
останній день — не раніше сьогодні. У `form_version` записується версія форми, тож стару форму завжди можна
прочитати.

**Підрозділ запиту** — це підрозділ трудових відносин суб'єкта. Для `hr_question` без працівника його обирають з
області. Від нього залежать маршрут і область видимості. Для переведення це підрозділ, з якого працівника переводять.
Цільовий підрозділ може бути поза областю ініціатора (Q-81).

### Статуси запиту

```
draft ──submit──▶ submitted ──Start ок──▶ in_approval ──approve──▶ approved ──done──▶ done
  │                  │                         │  └──reject──▶ rejected
  └──delete          └──cancel (ініціатор)──────┴──cancel (ініціатор)──▶ cancelled
                                               approved ──cancel (кадровик, причина)──▶ cancelled
```

- `draft`: редагує й видаляє лише ініціатор. Файли можна додавати вже в чернетці, бо власник файлу — запит.
- `submit` перевіряє форму, тогл виду, область і суб'єкта. Знімає знімки, рахує `due_on = submitted_at + sla_days` за
  Києвом і зберігає `submitted`. Потім кличе `IProcessEngine.Start`, а другим збереженням ставить `process_run_id`,
  `engine` і `in_approval`. Якщо `Start` не вдався, запит лишається в `submitted`, і джоба `hr-requests-sync` повторить
  спробу (вона ідемпотентна за `correlation_id = request.id`).
- `approve` / `reject`: при ручному рушії ендпоінт рішення HR Admin кличе `IManualApprovals.Decide`, і Processes
  зберігає рішення першим. Потім HR Admin застосовує результат у своєму збереженні й копіює коментар (шифр). Подія
  `processes.completed` приходить пізніше. Її обробник у HR Admin ідемпотентний: якщо статус уже такий, нічого не
  робить, а інакше застосовує результат. Так закривається збій між двома збереженнями. При рушії BPMS результат
  приходить лише подією, а коментар обробник бере через `IProcessEngine.Get`.
- Для `fulfilment = offboarding` погодження одразу дає `done` з приміткою «передано у справу звільнення» і подію
  `hr-requests.dismissal-approved`.
- `cancel` ініціатором можливий до рішення: HR Admin зберігає `cancelled`, потім кличе `IProcessEngine.Cancel`. Якщо
  `Cancel` не вдався, його довершить `hr-requests-sync`. Кадровик може скасувати `approved`, якщо виконання стало
  неможливим (наприклад, працівник звільнився), але лише з причиною.
- **Копія.** `POST /{id}/copy` створює чернетку з тією самою формою. Так замінюється «повернення на доопрацювання» після
  відхилення.
- **Уточнення.** Коментар `question` від HR ставить `awaiting = initiator`, відповідь ініціатора ставить
  `awaiting = handler`. Строк від цього не зупиняється (Q-79). Нотатка `note` з `internal = true` позначки не змінює.

### Маршрут до кадровика за областю підрозділу

- Хто вирішує, задає `request_type.decide_permission`. Дозволи видаються ролям міграцією Access, область береться з
  призначення ролі. RFC каже «роль з Settings», а ми беремо дозвіл, бо так влаштована решта доступу (`IDataScope`).
  Відхилення записано нижче.
- Кандидати — користувачі з цим дозволом, чия область охоплює `department_id`. Для повідомлень і порожніх черг
  потрібен новий метод `IAccessDirectory.FindUsersByPermission(permission, departmentId)` (лише додавання до
  контракту). Він працює так само, як `FindUsersByRole`.
- Запит без кандидатів (кадровиків у підрозділі нема) бачать у вхідних `hr_admin` з областю `enterprise` або `all` як
  `hr-requests.unrouted`. Тихо загубитися він не може.
- `Claim` («Взяти в роботу») ставить `handler_user_id` у запиті й `assignee_user_id` у запуску ручного рушія. Після цього
  крок бачить у вхідних лише він. Хто має дозвіл, може перехопити запит, і це пишеться в історію. При рушії BPMS
  `Claim` лише призначає виконавця в HR Admin.

### Видимість

| Хто | Види `scope` | Види `restricted` |
|---|---|---|
| Ініціатор | свої, завжди | свої, завжди |
| `hradmin.request.read` (керівник, HRBP) | запити підрозділів своєї області | ні (404) |
| `decide_permission` виду в області | так | так, з записом у `audit.access_log` |
| `hradmin.request.handle` в області (кадровик) | так | так, з записом у `audit.access_log` |
| Суб'єкт запиту (`subject_person_id = ICurrentUser.EmployeeId` або `subject_user_id = я`) | ні, крім ініціатора | ні, крім ініціатора |

- Внутрішні нотатки бачать лише ті, хто вирішує або виконує. Ініціатор їх не бачить ніколи.
- Захист від «запиту про себе» залежить від зв'язку користувача з особою (Q-33). Коли зв'язку немає, керівник без
  дозволів на рішення все одно не бачить запитів `restricted`, крім своїх. Отже, найчутливіші запити (оклад, доплата,
  переведення, звільнення) не відкриваються навіть тоді, коли зв'язок не заповнено. Чи бачить працівник запити про
  себе, чи бачать вищі керівники запити `restricted` своїх підлеглих керівників і чи бачить їх HRBP — Q-80. Поки що
  не бачать.
- Списки фільтруються в SQL. Запит, якого користувач не може бачити, відповідає 404, а не 403.

### Звільнення через наявну справу

- Погоджений `dismissal` пише в outbox подію `hr-requests.dismissal-approved` (`RequestId`, `EmploymentId`,
  `DepartmentId`, `LastDay`, `InitiatorUserId`). Подія несе лише id і дату, як і `offboarding.case-created`.
- Onboarding підписується на неї й створює `exit_case` з `source = hradmin` і новою колонкою `request_id` (частковий
  унікальний індекс). Керівником справи стає ініціатор, якщо він не HRBP; інакше керівник береться так само, як у
  ручному створенні. Шаблон, задачі й події — як у сценарії «Створення» TDD «Звільнення». Обробник ідемпотентний за
  `request_id`.
- Якщо на ці трудові відносини вже є активна справа, нова не створюється. Кадровик отримує
  `offboarding.hr-attention` «запит HR-000123: справа звільнення вже є», а в історію наявної справи пишеться
  `request_linked`.
- Тогл `hr-requests.dismissal` діє лише тоді, коли увімкнено `offboarding`. Без нього вид недоступний у `GET /types`,
  а `submit` відповідає 422 `type_unavailable`.
- Картка запиту показує посилання на справу. Фронтенд шукає її через `GET /offboarding/cases?requestId=` з правами
  `offboarding.case.read` користувача. HR Admin про Onboarding не знає.

### Ендпоінти (`/api/v1/hr-requests`, модуль HrAdmin)

| Ендпоінт | Дозвіл | Що |
|---|---|---|
| `GET /types` | `hradmin.request.create` | Доступні види з урахуванням тоглів, поля й версія форми, плитки-посилання (вакансія, наставник новачку) |
| `GET /people?q=&cursor=` | `hradmin.request.create` | Працівники області для вибору (`IOrgOverview.ListEmployees`), без окладу |
| `GET /?view=mine\|queue\|all&status=&type=&departmentId=&awaiting=&cursor=` | `hradmin.request.read` | Список, keyset `(submitted_at desc, id)`. `queue` — запити, які я можу вирішити чи виконати |
| `POST /` `{type, subjectEmploymentId?, departmentId?, form}` | `hradmin.request.create` | Чернетка |
| `PUT /{id}` · `DELETE /{id}` | ініціатор | Правка й видалення чернетки, `xmin` |
| `POST /{id}/files` · `DELETE /{id}/files/{fileId}` | ініціатор (чернетка, уточнення) або виконавець (`fulfilment`) | Вкладення |
| `GET /{id}/files/{fileId}` | як картка | Завантаження, пише `audit.access_log` |
| `POST /{id}/submit` | ініціатор | Надіслати |
| `GET /{id}` | `hradmin.request.read` + правила видимості | Картка: форма, файли, історія, коментарі, процес (рушій, хто взяв, рішення) |
| `POST /{id}/claim` | `decide_permission` виду або `hradmin.request.handle` | Взяти в роботу |
| `POST /{id}/decision` `{approve, comment}` | `decide_permission` виду (через `IManualApprovals`) | Рішення. Лише ручний рушій; при BPMS — 409 `external_process` |
| `POST /{id}/done` `{note?, fileIds?}` | `hradmin.request.handle` | Виконано |
| `POST /{id}/cancel` `{reason?}` | ініціатор до рішення; `hradmin.request.handle` для `approved` (причина обов'язкова) | Скасувати |
| `POST /{id}/comments` `{kind, body, internal}` | учасник: ініціатор (`answer`) або HR (`question`, `note`) | Коментар |
| `POST /{id}/copy` | ініціатор | Нова чернетка з тієї ж форми |

`/api/v1/processes` (модуль Processes): `GET /runs?attention=true` і `POST /runs/{id}/fallback-manual` з дозволом
`processes.run.manage`. `POST /runs/{id}/stub-complete` `{approve, comment}` мапиться лише в Local і Testing, коли
клієнт — заглушка.

Усі ендпоінти мають `.RequireFeature("hr-requests")` (Processes — `.RequirePermission` і перевірку середовища).
`OpenAPI` (`openapi/hrm.json`) комітимо разом зі змінами.

### Права й області (міграція Access, «припущення — підтвердити», Q-79, Q-80)

| Дозвіл | Ролі | Область |
|---|---|---|
| `hradmin.request.create` | `hiring_manager`, `hrbp` | Підрозділ суб'єкта (для `hr_question` без працівника — обраний підрозділ) |
| `hradmin.request.read` | `hiring_manager`, `hrbp`, `hr_admin`, `cnb` | Підрозділ запиту; лише види `scope` (див. «Видимість») |
| `hradmin.request.handle` | `hr_admin` | Підрозділ. Взяти, уточнити, нотатка, «Виконано», скасувати погоджений |
| `hradmin.request.decide` | `hr_admin` | `dismissal`, `hr_question` |
| `hradmin.request.decide-pay` | `cnb`, `hr_admin` | `transfer`, `salary_change`, `allowance` |
| `hradmin.request.decide-development` | `hrbp`, `hr_admin` | `training`, `reserve`, `mentor` (ролі відділу навчання немає) |
| `processes.run.manage` | `hr_admin` | Запуски з проблемою BPMS, перехід на ручне погодження |

Принцип чотирьох очей: HRBP, який сам створив запит на навчання, не може його вирішити. Такий запит вирішує інший
HRBP або кадровик.

### Вхідні (`IPendingActionSource`)

| Kind | Джерело | Кому | Строк | Посилання |
|---|---|---|---|---|
| `processes.approval` | Processes (ручний рушій) | Узяв я; або не взято, і я маю `decide_permission` в області; крім ініціатора | `due_on` | `link` запуску (`/hr-requests/{id}`) |
| `processes.attention` | Processes | `processes.run.manage`: BPMS не прийняв запуск після N спроб | — | `/admin/processes` |
| `hr-requests.fulfil` | HrAdmin | `approved`, `handler_user_id = я`; або не призначено, і в мене є `handle` в області | `decided_at` + `hr-requests.fulfil-days` (5) | `/hr-requests/{id}` |
| `hr-requests.reply` | HrAdmin | Виконавцю: ініціатор відповів (`awaiting = handler`) | — | `/hr-requests/{id}` |
| `hr-requests.clarification` | HrAdmin | Ініціатору: HR питає (`awaiting = initiator`) | `due_on` | `/hr-requests/{id}` |
| `hr-requests.unrouted` | HrAdmin | `hr_admin` з областю `enterprise`/`all`: для запиту немає кандидатів | `due_on` | `/hr-requests/{id}` |

Тема дії — номер, назва виду, посада й підрозділ, без ПІБ, як вимагає `PendingAction`. Ліміт на джерело той самий
(`manager-cabinet.inbox-max-per-source`). Кабінет показує ці дії без змін у коді. Тест реалізацій порту отримує список
`HrAdmin, Onboarding, Processes, Recruiting`.

### Повідомлення (Notifications → HrAdmin)

Події в `HrAdmin.Contracts` несуть лише id, коди й дати:

| Подія | Кому (Notifications) |
|---|---|
| `hr-requests.submitted` (`RequestId`, `TypeCode`, `DepartmentId`, `DecidePermission`, `Engine`) | Ручний рушій: кандидатам (`FindUsersByPermission`). BPMS повідомляє сам |
| `hr-requests.claimed` (`RequestId`, `HandlerUserId`) | Ініціатору: «запит узято в роботу» |
| `hr-requests.decided` (`RequestId`, `TypeCode`, `Outcome`) | Ініціатору; при `approved` — тим, хто має `handle` в області (крім звільнення) |
| `hr-requests.comment-added` (`RequestId`, `ToInitiator`) | Ініціатору або виконавцю. Внутрішні нотатки не надсилаються |
| `hr-requests.done` · `hr-requests.cancelled` | Ініціатору; при скасуванні ініціатором — виконавцю |
| `hr-requests.overdue` (`RequestId`, `DepartmentId`) | Виконавцю або кандидатам; копія `hrbp` підрозділу (крім видів `restricted`) |
| `hr-requests.dismissal-approved` | Onboarding (справа звільнення), не Notifications |
| `hr-requests.purged` (`RequestId`) | Notifications видаляє inbox і outbox запиту |

Текст повідомлення містить номер, назву виду, підрозділ, ім'я ініціатора й посилання. Він не містить ПІБ суб'єкта,
сум, причин і коментарів. Імена й номер Notifications бере через `IHrRequestNoticeDirectory` (`HrAdmin.Contracts`).
Шаблони кладемо міграцією Notifications, канали — email і in-app (ADR-0009).

### Тогли й налаштування (ADR-0006)

| Тогл | Що вмикає | За замовчуванням |
|---|---|---|
| `hr-requests` | Модуль запитів: ендпоінти, меню, вхідні HrAdmin, джоби | вимкнено; Local — увімкнено |
| `hr-requests.pay` | Види `transfer`, `salary_change`, `allowance` | вимкнено; Local — увімкнено |
| `hr-requests.dismissal` | Вид `dismissal` (потрібен і `offboarding`) | вимкнено; Local — увімкнено |
| `processes.bpms` | Рушій BPMS для ключів з `processes.bpms-keys`. `IFeatureGuard`: поза Local і Testing не вмикається, поки клієнт `Stub` | вимкнено скрізь |

Кожен `FeatureDefinition` має тикет («—», поки немає Jira), назву й призначення. Settings: `processes.bpms-keys` (`""`),
`processes.bpms-alert-after` 5, `processes.retention-days` 1095, `hr-requests.backdate-days` 30,
`hr-requests.fulfil-days` 5, `hr-requests.draft-retention-days` 30, `hr-requests.retention-days` 1095 (Q-84),
`hr-requests.max-files` 10. Конфігурація (не Settings, бо це вибір реалізації): `Processes:Bpms:Client` (`Stub`).
Ключі процесів: `hr-requests.<code>` (наприклад, `hr-requests.salary_change`).

### Фонова робота (Worker)

- **`hr-requests-sync`** (кожні 5 хв; тогл `hr-requests`): запускає `Start` для `submitted` без запуску, `Cancel` для
  `cancelled` із запуском у `running` (і для запуску, створеного під час скасування, — за кореляцією), звіряє `in_approval`
  із запусками (результат, рушій, виконавець) і довершує передачу погодженого звільнення в Onboarding. Вибірки йдуть
  сторінками до кінця. Ідемпотентна. Див. «Зміни після рев'ю».
- **`processes-sync`** (кожні 5 хв): повторює запуски BPMS у `starting` з наростаючою паузою (з тоглом `processes.bpms`),
  повторює скасування, які BPMS не прийняв (завжди), і видаляє закриті запуски за `processes.retention-days`. Після N
  спроб показує `processes.attention`.
- **`hr-requests-daily`** (07:00 за Києвом): подія `overdue` один раз на запит (позначка в історії). Ретенція:
  чернетки, старші за `draft-retention-days`, видаляються разом із файлами. У закритих запитів (`done`, `rejected`,
  `cancelled`), старших за `retention-days` від закриття, стираються `payload`, коментарі, причини й примітки, а файли
  видаляються (`purged_at`). Лишаються вид, підрозділ, дати, статуси й історія. Потім викликається
  `IProcessEngine.Purge` і пишеться подія `hr-requests.purged`.

### Фронтенд (`modules/hr-requests` + точки входу в `modules/manager`)

| Екран | Хто | Що |
|---|---|---|
| «Запити до HR» (`/hr-requests`) | Керівник, HRBP, HR, C&B | Вкладки «Мої» та «Черга» (нові без відповідального, мої в роботі, погоджені до виконання, очікують відповіді). Фільтри: вид, статус, підрозділ. Чип SLA |
| «Новий запит» (`/hr-requests/new?type=&personId=`) | Керівник, HRBP | Крок 1: плитки видів і плитки-посилання «Нова вакансія» (заявка на підбір) і «Наставник новачку» (справа адаптації). Крок 2: працівник з області → форма виду → файли. Кнопки «Зберегти чернетку» і «Надіслати». Перед надсиланням для звільнення показується попередження про конфіденційність |
| «Запит HR-000123» (`/hr-requests/{id}`) | Учасники | Шапка (номер, вид, статус, строк, рушій). Суб'єкт, поля форми, файли. Стрічка історії. Коментарі: питання й відповіді, а внутрішні нотатки лише для HR. Дії за роллю: «Взяти в роботу», «Погодити / Відхилити» (лише ручний рушій; при BPMS — «Погодження в AI BPMS, крок: …»), «Виконано», «Скасувати», «Копіювати», «Справа звільнення →» |
| «Процеси» (`/admin/processes`) | `processes.run.manage` | Запуски з проблемою BPMS, «Перевести на ручне погодження» |
| Кабінет керівника | Керівник | Кнопка «Новий запит до HR» у шапці. Дія «Запит щодо працівника…» в рядку «Команди» (відкриває форму з `personId`). Вхідні — як є |

Меню: «Персонал → Запити до HR». Лише десктоп, тексти Transloco `uk`, дати `DD.MM.YYYY`, суми у форматі
`12 345,00 грн`. Клієнт генеруємо з `openapi/hrm.json`.

### Безпека й персональні дані (SDR-0001)

- Оклади й доплати — актив SDR-0001 («Оклади, ФОП»). Вони лежать лише в зашифрованому `payload`, мають `[Sensitive]` і
  не потрапляють в `audit.change_log` (там лише факт зміни поля), логи, події, `ProcessStart.Data`, повідомлення й AI.
  HR Admin не посилається на AiTasks.
- Шифрування: `IFieldProtector` з контекстом `таблиця:id:поле`. Шифр, перенесений в інший запис, не розшифровується.
  Ротація ключа — як у решти модулів (`NeedsRotation`).
- Журнал доступу (`IAccessLog`): відкриття картки `restricted` будь-ким, крім ініціатора
  (`entity_type = hr_request`, `action = read`), і кожне завантаження файлу.
- Психологічних даних модуль не торкається: тема «консультація» в `hr_question` означає консультацію HR. Ребер на
  Psychology немає, у збірці немає типів і рядків `psych` (тест, як для Onboarding).
- Звільнення до погодження бачать лише ініціатор і кадровик. ІТ і АГВ дізнаються про нього вже зі справи, за правилами
  TDD «Звільнення» (Q-75).
- `hrm_public` доступу до `hradmin` і `proc` не має (`PublicRoleGrants` не змінюємо). Вебхук BPMS у майбутньому
  писатиме через окремий контракт, і тоді гранти розглянемо в новому ADR/SDR.
- Відповіді мають `Cache-Control: no-store`. Обробники не логують DTO форми.

## Розглянуті підходи

- **Запити в ManagerCabinet.** Відхилено: це суперечить RFC («без власних таблиць»), а кабінет перестав би бути листом
  графа. До того ж HR-бік (черга, рішення, виконання) — не кабінет.
- **Окремий модуль `Requests`.** Відхилено: його немає в RFC, а власниками процесів лишились би HR Admin і Development
  (див. вище).
- **Зміст запиту в Processes** («універсальна заявка»). Відхилено: Processes став би власником окладів, хоча RFC
  обмежує його id запуску й статусом. Тоді заміна рушія на BPMS зачепила б дані.
- **Порт `IProcessEngine` усередині HR Admin.** Відхилено: онбординг і звільнення вже чекають на `Processes.Contracts`.
  Перенесення пізніше змінило б контракт для трьох модулів.
- **Погодження «ролі з Settings»** (як у RFC). Замість цього беремо дозвіл виду з областю. Роль із Settings обходить
  `IDataScope` і матрицю ролей (ADR-0005), а дозвіл перевіряється тим самим механізмом, що й ендпоінти.
- **Динамічні форми з JSON-схеми в довіднику.** Відхилено для зрізу: суми, відсотки й дати потребують кодової валідації,
  а видів лише вісім. Довідник тримає маршрут, видимість і SLA, а поля описані в коді.
- **«Повернути на доопрацювання» як крок.** Відхилено: ADR-0011 обмежує ручний рушій кроком «погоджено / відхилено».
  Уточнення коментарем і копія закривають потребу без другого кроку.
- **Маскування сум для глядачів в області** замість видимості `restricted`. Відхилено: сам факт запиту на зміну окладу
  чи звільнення вже чутливий.

## Де дизайн відходить від BRD і RFC

- БВ-9 «погодити переведення» означає згоду керівника, що приймає, і це багатокроковий маршрут. У зрізі переведення
  погоджує один крок C&B, а згода керівника, що приймає, йде в BPMS (Q-81). БВ-10 «ініціювати нову вакансію» — посилання
  на наявну заявку на підбір. «Запросити консультацію психолога» не робимо (ADR-0014).
- RFC, розділ 6: «один крок погоджено / відхилено ролі з Settings». Ми беремо дозвіл виду з областю (див. «Розглянуті
  підходи»). Вебхук `/hooks/bpms` на `Hrm.Public` відкладено, точка прийому — `IProcessCallbackSink`.
- RFC, розділ 2: HR Admin починається із запитів, а не з `hr_event`. Подія виконання (`hr-requests.done`) стане входом
  для `hr_event`, коли той з'явиться.
- RFC, розділ 5: у HR Admin додано `request_type`, `hr_request`, `hr_request_event`, `hr_request_comment`,
  `hr_request_file`; у Processes — `process_run`, `run_event`; в Onboarding — `exit_case.request_id`.

## Розгортання і відкат

Local і CI. Міграції лише додають:

- Processes (новий модуль, після `AiTasks` у `ModuleCatalog`): схема `proc`, `process_run`, `run_event`.
- HrAdmin (новий модуль, перед `Onboarding`): схема `hradmin`, таблиці вище, послідовність номерів, сід `request_type`.
- Onboarding: `exit_case.request_id` і частковий унікальний індекс; `hradmin` додається до `ExitSources.All`.
- Access: дозволи `hradmin.request.*`, `processes.run.manage` для ролей з таблиці; `FindUsersByPermission`.
- Notifications: шаблони `hr-requests.*`. Settings: тогли й налаштування. Files: `FileUploadRules("HrAdmin", pdf, doc,
  docx, xlsx, jpg, png, RequireScan: true)` і `IFileAccessPolicy` HR Admin.

`AppRoleGrants` видасть `hrm_app` права на `hradmin` і `proc` автоматично: обидві схеми є в каталозі. Джоби
реєструються завжди й на кожному тіку перевіряють тогл. Відкат — вимкнути `hr-requests`. Запуски, що вже йдуть,
лишаються, а після ввімкнення їх довершує `hr-requests-sync`. LocalSeeder заводить чотири запити з вигаданими даними:
чернетку, `in_approval`, `approved` і `done`.

## Перевірка

- **Юніт.** Переходи статусів (усі дозволені й заборонені). Валідатори форм кожного виду: межі сум, відсоток, дати,
  «одне з двох». Вибір рушія (тогл × ключі). Валідатор `ProcessStart.Data`: відхиляє ПІБ, суми з копійками, текст з
  пробілами. Матриця видимості (ініціатор, область, `restricted`, суб'єкт). `due_on` за Києвом через `TimeProvider`.
- **Інтеграційні (Testcontainers).** Повний шлях: чернетка → submit → кандидати в області бачать `processes.approval`,
  кадровик чужого підрозділу не бачить → claim → approve → `processes.completed` → `approved` → done. Відхилення без
  коментаря — 422. Рішення ініціатором — 409 `self_approval`. Збій між `Decide` і збереженням HR Admin — подія
  довершує. `submitted` без запуску — `hr-requests-sync` запускає рівно один раз. Скасування ініціатором скасовує запуск.
  BPMS-заглушка: тогл + ключ → `engine = bpms`, у вхідних кроку немає, `stub-complete` → `approved`. `fallback-manual`.
  `IFeatureGuard` не вмикає `processes.bpms` у середовищі `Production` з `Stub`. Керівник іншого піддерева — 404.
  Інший керівник в області на `salary_change` — 404; кадровик бачить, і є запис в `audit.access_log`. Суб'єкт
  (`EmployeeId`) — 404. `payload`, коментарі й причини в БД — шифр `v1:` і відсутні в `audit.change_log`. Типи подій
  HR Admin і Processes не мають рядкових полів, крім кодів. Погоджене звільнення → `exit_case` з `source = hradmin` і
  `request_id`; повторна подія не дублює справу; наявна активна справа → `offboarding.hr-attention`. Тогл вимкнено →
  404 і порожні вхідні. Ретенція стирає `payload` і файли, лишає історію; чернетки видаляються. Файл `.exe` — 422, без
  антивірусу поза Local — 503.
- **Архітектурні.** Ребра графа з таблиці «Граф». Processes не посилається на жоден `Hrm.Modules.*`. HrAdmin не
  посилається на Onboarding, ManagerCabinet, Notifications, Psychology, AiTasks. На ManagerCabinet досі ніхто не
  посилається. Реалізації `IPendingActionSource`: `HrAdmin, Onboarding, Processes, Recruiting`. У збірці HrAdmin немає
  `psych`. Усі ендпоінти мають дозвіл. Властивості `Payload`, `*Comment`, `*Reason`, `DoneNote`, `SubjectName`,
  `Body` позначені `[Sensitive]`. Події мають стабільні імена `[IntegrationEvent]`.
- **Наскрізно в браузері.** Керівник з «Команди» створює «Зміна окладу» з файлом → C&B бачить у вхідних, бере, погоджує
  → кадровик бачить «до виконання», ставить «Виконано» з наказом → керівник бачить `done`. Другий сценарій: «Звільнення»
  → кадровик погоджує → справа звільнення відкривається з карти запиту.

## Зміни після рев'ю

Рев'ю реалізації 2026-12-10 (бекенд `77099a3`, фронтенд `4d9f826`). Нових ADR немає: зміни лишаються в межах порту
[ADR-0016](../../../adr/0016-process-engine-port.md). Контракт порту доповнено: `ProcessStart.ExcludedUserIds`,
`IProcessEngine.FindByCorrelation`, `ProcessRunInfo.CorrelationId`; `Cancel` більше не кидає, коли BPMS не прийняв
скасування. Міграція Processes `ExcludedUsersAndCancelRetry` додає `process_run.excluded_user_ids uuid[]`,
`cancel_requested_at` і індекс `completed_at`. У `HrAdmin.Contracts` з'явився порт `IDismissalCaseLookup`, його реалізує
Onboarding (нового ребра графа немає: Onboarding → HrAdmin уже є).

| # | Що знайшли | Що змінили |
|---|---|---|
| 1 | Суб'єкт запиту `restricted` дізнавався про нього з вхідних (`processes.approval`) і з повідомлень: виключався лише ініціатор | `ProcessStart.ExcludedUserIds` (HR Admin передає `subject_user_id`) зберігається в запуску. Processes не показує такий крок у вхідних, увазі адміністратора й списку запусків, а `Claim`, `Decide`, `fallback-manual` і `stub-complete` відповідають 404. `HrRequestNotice` несе `SubjectUserId` і `SubjectPersonId`; Notifications прибирає суб'єкта (і обліковий запис, прив'язаний до його особи) з кожного списку адресатів: кандидати, копія HRBP, прострочення, відповідь, виконання. Суб'єкт-ініціатор не виключається |
| 2 | При вимкненому `offboarding` обробник `dismissal-approved` кидав виняток: outbox після 10 спроб клав подію в dead-letter, а запит казав «передано» | HR Admin не погоджує звільнення, поки процес звільнення вимкнено: рішення — 409 `offboarding_unavailable` (відхилити можна), результат події чи звірки не застосовується й чекає на запуску. Обробник Onboarding при вимкненому тоглі нічого не пише й не кидає. Якщо тогл вимкнули між погодженням і доставкою, `hr-requests-sync` через `IDismissalCaseLookup` бачить, що справи немає, і (лише з увімкненим процесом звільнення) надсилає подію знову: не частіше ніж раз на 30 хв, до 10 разів (`handover_retry` в історії). Коли справа є, пише `handed_over` і більше запит не перевіряє |
| 3 | Скасування під час `Start` лишало осиротілий запуск у вхідних; надсилання могло дати 500 | `StartProcess` ловить конфлікт `xmin`: якщо запит скасовано, щойно створений запуск скасовується й прив'язується до запиту. Надсилання перечитує запит і повертає актуальну картку. Якщо процес упав між `Start` і прив'язкою, `hr-requests-sync` знаходить запуск за `(SourceModule, CorrelationId)` для скасованих запитів без запуску (7 днів після скасування), прив'язує й скасовує |
| 4 | Прапорець `internal` коментаря ігнорувався | `internal` має збігатися з видом (`note` ⇔ `internal = true`), інакше 400 `invalid_comment_internal` |
| 5 | `fallback-manual` дозволяв запуски BPMS, які BPMS уже прийняв (`running`) | Лише `starting` (BPMS ще не прийняв), інакше 409 `run_not_starting`. Фронтенд показує кнопку лише для `starting` |
| 6 | Джоба брала лише перші 500 запитів за `Id` | Усі вибірки `hr-requests-sync` і `hr-requests-daily` йдуть сторінками по 100 за номером запиту (keyset) до кінця |
| 7 | `hr-requests.unrouted` бачили лише кадровики з областю «все»; ініціатор і суб'єкт рахувалися кандидатами | Бачить кожен з `hradmin.request.handle` — лише для підрозділів своєї області (зокрема «підприємство»), крім власних запитів і запитів про себе. Ініціатор і суб'єкт не рахуються кандидатами на рішення. З нинішньою матрицею ролей кожен, хто виконує, може й вирішувати, тож дія з'являється, коли вирішувати можуть лише ініціатор чи суб'єкт (Q-87) |
| 8 | `audit.access_log` писався лише на `GET /{id}`, а дії повертали повну картку без запису | Запис робить сама картка (`RequestViews.Card`): кожна видача картки `restricted` не ініціатору, тобто перегляд і відповідь на будь-яку дію |
| 9 | `manual.Claim` зберігався в Processes, а збереження HR Admin могло впасти з 409 | `hr-requests-sync` звіряє виконавця: якщо в запуску ручного рушія інший `assignee`, він стає `handler_user_id` запиту (подія `claimed` з `synced`) |
| 10 | `done` перевіряв `fileIds` і не використовував їх | Зазначені файли запиту стають файлами виконання (`kind = fulfilment`, подія `file_added` з `retagged`) |
| 11 | Ініціатор міг «відповісти» без питання | Відповідь — лише коли `awaiting = initiator`, інакше 409 `not_awaiting_answer`; `canComment` ініціатора — так само |
| 12 | Повтор скасування зупинявся через 2 дні | Скасування в BPMS веде Processes: збій лишає запуск `running` з `cancel_requested_at`, повтори з наростаючою паузою (до 1 год) без межі в `processes-sync`, після `processes.bpms-alert-after` спроб — `processes.attention` «BPMS не прийняв скасування». HR Admin 30 днів після скасування перевіряє, що скасування запитано |
| 13 | `processes.retention-days` не використовувався; `ProcessJobs` писав у журнал виняток повністю | `processes-sync` видаляє закриті запуски будь-якого власника разом з `run_event` через `processes.retention-days` від завершення (працює й з вимкненим тоглом BPMS). У журнал іде лише тип помилки |
| 14 | Тести | Нові інтеграційні тести на 1–3, 7–12 (`HrRequestReviewTests`); 4 — у тесті коментарів; 5 — у тестах BPMS; перевірка відсутності `stub-complete` на справжньому запуску BPMS (маршруту немає в `EndpointDataSource`, запуск не змінився); перехід на ручне перевіряє `hr_request.engine` після sync. Тести BPMS не змінюють глобальні Settings і тогли: ключі й тогл підміняються лише у фабриці тесту, збій заглушки — `Processes:Bpms:StubFailures` (лише Local і Testing) |
| — | Фронтенд | Наставник показується іменем (`personNames` у картці, без зберігання й журналів), завантаження файлу — через згенерований `downloadHrRequestFile` (відповідь описано в OpenAPI як файл), запас унизу картки, щоб сповіщення не закривало історію |

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md)):

1. **Q-79.** Які види запитів, поля, SLA і хто вирішує кожен (C&B — оплата, HRBP — розвиток, кадровик — решта); хто
   обробляє навчання, резерв і наставників до модуля Development.
2. **Q-80.** Хто бачить запити: чи бачить працівник запити про себе; чи бачать вищі керівники запити `restricted`
   підлеглих керівників; чи бачить HRBP запити на оплату.
3. **Q-81.** Які маршрути мають бути багатокроковими (згода керівника, що приймає, при переведенні; фінанси; директор)
   і чи можна до BPMS жити з одним кроком.
4. **Q-82.** Де брати бюджет ФОП і зарплатні діапазони для контролю зміни окладу й доплати; чи показувати керівнику
   поточний оклад у формі (пов'язане з Q-55).
5. **Q-83.** Контракт AI BPMS: API запуску й скасування, вебхук і його секрет, які дані отримує BPMS (у payload немає ПД
   і сум — чи бере BPMS деталі з HRM API з токеном на задачу, ADR-0013), хто веде визначення процесів.
6. **Q-84.** Скільки зберігати запити й вкладення (зараз 3 роки від закриття, чернетки — 30 днів).
7. **Q-85.** Звільнення з ініціативи керівника: чи потрібна заява працівника до створення справи, чи потрібен юрист для
   `employer`, хто знає про запит до погодження (пов'язане з Q-74, Q-75).
8. **Q-86.** Чи можна видаляти закриті запуски процесів (хто й коли погодив) через 3 роки від завершення незалежно від
   строку зберігання запиту.
9. **Q-87.** Хто вирішує запит, коли вирішувати можуть лише ініціатор чи суб'єкт, і хто має бачити такі запити.
10. **Q-88.** Чи правильно, що звільнення не можна погодити, поки процес звільнення вимкнено.
11. Пов'язані: Q-33 (зв'язок користувача з особою — захист «запиту про себе»), Q-54 (область керівника), Q-55 (оплата в
   кабінеті).

Технічні ризики. Два DbContext без спільної транзакції: розбіжність між запитом і запуском закривають ідемпотентні
`Start`/`Cancel`, подія `processes.completed` і джоба `hr-requests-sync`. Тести покривають кожен збій посередині.
Контракт BPMS невідомий, і реальний адаптер може вимагати інших полів, але `ProcessStart` і `IProcessCallbackSink`
ізолюють HR Admin: зміниться лише адаптер. Зріз великий (два нові модулі). Якщо PR виходить завеликим, його ділимо на
бекенд і фронтенд, як у попередніх зрізах, а не за модулями.

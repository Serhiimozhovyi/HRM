---
type: tdd
title: Психологія, зріз 2 — психодіагностика й співбесіди кандидатів з висновком у карті найму, відповідальність керівника за «умовно рекомендовано», агрегати психології на платформному SmallCellSuppression
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: ["https://github.com/Serhiimozhovyi/HRM/pull/41", "https://github.com/Serhiimozhovyi/HRM/pull/43"]
created: 2026-12-11
updated: 2026-12-11
---

# Психологія, зріз 2: психодіагностика кандидатів — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-candidate-assessments.md`. PRD немає. Зріз лише
бекендовий: інтерфейс робить інша команда за `openapi/hrm.json` і розділом «Ендпоінти й назви OpenAPI». Обсяг розраховано
на команду з двох людей і два PR.

Вимоги взято з [BRD психологічної підтримки](../brd.md) і з [прототипу](../assets/mockup/index.html), екран 03
(«Психодіагностика кандидата»):

- **БВ-4.** Картка психодіагностики чи співбесіди кандидата з трьома висновками, коментар з обмеженим доступом;
- **БВ-1.** Розділ «Кандидати» в робочому просторі психолога;
- **БВ-9.** Для кандидатів: доступ лише психологам, журнал переглядів, у тому числі переглядів висновку рекрутером і
  керівником, ретенція 3 роки, згода;
- **ADR-0005, Q-40.** Рекрутер і керівник бачать лише висновок.

Зріз продовжує [зріз 1](psych-consultations.md): у його «Відкладено» стоїть рядок «Психодіагностика й співбесіди
кандидатів … зріз психології 2», а в [offboarding](../../2026-12-onboarding-offboarding/tdd/offboarding.md) (відхилення 8)
записано борг «Psychology переходить на `SmallCellSuppression` окремим PR». Власник продукту 2026-12-10 сказав
«розробляй на моках, питання виписуй окремо». Усі дані в сідах і тестах вигадані.

Рішення, на які спираємося: ADR-0005, ADR-0006, ADR-0007, ADR-0009, ADR-0010, ADR-0011, ADR-0019,
[ADR-0014](../../../adr/0014-psychology-isolation-in-process.md), [SDR-0001](../../../sdr/0001-sensitive-data-protection.md).
Нове: [ADR-0024](../../../adr/0024-psych-candidate-conclusion-port.md). Висновок кандидата виходить зі схеми `psych` лише
через порт `Recruiting.Contracts`, який реалізує Psychology: наживо, без копії в `recruit`, з журналом доступу.

## Мета і критерій успіху

1. **Черга кандидатів (БВ-1, БВ-4).** Психолог бачить наскрізну для служби чергу заявок на етапі `psych_check`
   («Перевірка психолога»): ПІБ кандидата, вакансію, підрозділ, рекрутера, скільки днів заявка на етапі й чи прострочено
   SLA. Поруч позначено, чи є вже картка й у якому вона стані. Черга читається наживо з Recruiting і в `psych` не
   копіюється.
2. **Картка (БВ-4).** Психолог створює картку із заявки або вручну (кандидат поза воронкою HRM). У картці: вид
   активності (`diagnostics` чи `interview`), дата, згода кандидата, висновок, коментар лише для психолога й рекомендації
   для адаптації. Ідентичність, знімок (підприємство, підрозділ, вакансія, рекрутер), коментар і рекомендації зашифровані
   ключем Psychology. Відкритими лишаються дати, коди й `enterprise_id`.
3. **Передача й зміна.** «Передати висновок» (`finalize`) робить висновок видимим у карті найму. Після передачі картку
   не редагують. Змінити висновок можуть лише автор і головний психолог дією `amend` з причиною: з'являється нова
   редакція (`revision`), а відповідальність керівника, прийнята за попередньою редакцією, втрачає силу.
4. **Висновок у карті найму (ADR-0005, Q-40).** `getApplication` для користувача, в області дозволу
   `recruiting.psych-conclusion.read` якого лежить заявка, повертає `psychConclusion`: стан і список усіх переданих
   карток заявки (діагностика й співбесіда) з кодом висновку, видом, датою, редакцією й прийняттям відповідальності.
   Рекомендації для адаптації повертаються лише з тоглом `psych.assessments.adaptation-notes`. Кожен такий показ пише
   рядок `view_status` у `psych.access_log` до віддачі даних. Якщо журнал не записався, стан — `unavailable` і без полів.
5. **«Умовно рекомендовано під відповідальність керівника».** Окремий перехід заявки на `offer` чи `hired` дає 422
   `psych_responsibility_required`, якщо хоч одна передана картка заявки має `conditional` без прийнятої відповідальності
   за її поточну редакцію (`acceptPsychConclusionResponsibility`). Перевірку, що залежить від висновку, отримує лише
   користувач з `recruiting.psych-conclusion.read`; інший (напр. `hr_admin` з `recruiting.application.move`) за наявності
   переданої картки отримує однаковий 403 `psych_conclusion_permission_required` незалежно від висновку. Масовий
   перехід на `offer`/`hired` висновку не оцінює: заявка з переданою карткою пропускається з кодом
   `psych_single_move_required`. Прийняття Psychology записує в `psych`, у `recruit` не пишеться нічого.
6. **Ізоляція.** У `recruit`, `audit.change_log`, `platform.outbox_message`, `notify`, AI-задачах і ключах ідемпотентності
   (зокрема в розшифрованих збережених відповідях масової дії) немає жодного сліду висновку (тест). Psychology отримує одне нове ребро графа: `Recruiting.Contracts`.
7. **Ретенція (БВ-9).** Картки кандидатів старші 3 років (`psych.retention.years`) видаляє наявна нічна джоба разом із
   відповідальністю керівника. Головний психолог бачить їх у списку «до видалення за 30 днів». Після видалення карта
   найму показує стан `none`.
8. **Агрегати на платформному приховуванні.** `GET /psych/stats` рахується через `Hrm.Platform.Analytics.SmallCellSuppression`
   з тією самою поведінкою: власну копію алгоритму (`StatsSuppression`, `AggregateThreshold`) прибрано, наявні юніт-тести
   проходять без змін очікувань.
9. Перевірки попередніх зрізів лишаються зеленими: ізоляція ролей БД, однаковий 404, журнал fail-closed, заборона
   ідемпотентності для `/api/v1/psych`, `./build.sh verify`.

## Як зараз

Гілка `main`, `056ce20`, перевірено 2026-12-11:

- **Psychology** (`Modules/Psychology`): консультації, слоти, записи, статистика, ретенція, `names-on-demand`. Тогли:
  `psych`, `psych.self-booking`, `psych.reminders`, `psych.stats`, `psych.retention`, `psych.names-on-demand`. Дозволи:
  `psych.workspace` і `psych.staff.manage` (ізольовані), `psych.booking.self`, `psych.stats.read`. Вхід у робочий простір
  перевіряє `PsychGate`: дозвіл і активний рядок `psych.staff`. Журнал пише `PsychAccessLogger.Write` до розшифрування.
  Збій журналу дає 503 `access_log_unavailable`.
- Маршрут `GET /api/v1/psych/staff/candidates` уже зайнятий: це пошук користувача для складу служби. Тому картки
  кандидатів живуть під `/assessments`.
- **Агрегати.** `Application/Stats.cs` містить власні `StatsSuppression` і `StatCell`, `Domain/BookingRules.cs` —
  `AggregateThreshold.Suppressed/Period`. У Platform є `Analytics/SmallCellSuppression.cs`: рядкова
  `SmallCellSuppression<TRow>` (у коментарі: «перенесено з Psychology без змін поведінки») і статична
  `SmallCellSuppression` (`Period`, `Suppressed`, лічильникові `Hidden`/`HiddenCells` для Reports). Psychology на неї ще не
  перейшла. Тести `PsychologyTests` і `PsychologyReviewTests` звертаються до `StatsSuppression`.
- **Recruiting.** Етап `psych_check` засіяно міграцією `CandidatesAndPipeline` (SLA 5 днів, без листа кандидату). Константи
  `RecruitingStages.PsychCheck` немає. Карта найму (`GetHiringCardHandler`) уже збирає висновок СБ (`recruit.security_check`)
  і статус анкети через порт `IQuestionnaireStatusSource`. Рішення керівника — `ManagerDecision` (`approve`/`reject`).
  Переходи (окремий і масовий) йдуть через `ApplicationMover.Move`; на `hired` він спершу викликає
  `vacancy.RegisterHire` і тією ж транзакцією знімає решту заявок вакансії. Історія етапів — `recruit.stage_transition`
  (`ToStage`). Масова дія `POST /recruiting/candidates/bulk` має `.WithIdempotency(required: true)`: успішна відповідь
  (`items[].code`) зберігається в `platform.idempotency_key.response_protected`, зашифрована платформним ключем, і її
  розшифровує будь-хто з доступом до ключа платформи. `hr_admin` має `recruiting.application.move`
  (`SliceOneGrants`). Видимість заявки (`Visibility.Application(id, permission)`) рахується за областю саме переданого
  дозволу.
- **Access.** `Permission.Isolated` перевіряє лише `AddRolePermissionHandler` (422 `permission_isolated`); каталог дозволів —
  `Permissions` усіх модулів. Тест `PsychologyRules` вимагає, щоб поза Psychology не було жодного ізольованого дозволу.
- **AI.** `AiTasks` (разом з MCP `AgentToolbox`) не посилається на Recruiting. В AI-обробниках Recruiting
  (`Application.Ai`) `DecideShortlistHandler` бере `IDispatcher`, але викликає лише `GetShortlistQuery`. Тест
  `DependencyRules.Recruiting_ai_handlers_never_move_or_reject_applications` будує граф викликів за IL від
  `Application.Ai`.
- **Журнал `psych.access_log`.** `staff_kind varchar(16)`, `action varchar(16)`, `entity_type varchar(50)`, без check-обмежень;
  значення дій — `AccessActions` у `Domain/Vocabulary.cs`, типи сутностей — рядки в коді (`consultation`, `staff`).
  `PsychDbContext.StampUser` ставить у `created_by`/`updated_by` id психолога (`StaffActor`), інакше `null`, а `AuditUser` —
  `client` чи `system`.
- **Архітектурні тести.** `PsychologyRules.Psychology_references_only_org_access_and_notifications_contracts`,
  `No_other_module_references_psychology`, `Psychology_contracts_expose_no_data_types`, `IdempotencyRules` (заборона на
  `/api/v1/psych`).
- **Reports** (ADR-0022) читає лише свої знімки й контракти. Ролі `hrm_reports` немає, а `hrm_app` не має прав у `psych`.

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Сеанси БСТ, групові заняття, лист очікування, запис на БСТ | БВ-5, БВ-14 | Окремий зріз 3: слоти з місткістю > 1, лист очікування й повідомлення про звільнене місце. Модель записів зрізу 1 треба розширити, а не продублювати. В один день разом із кандидатами не вміщається |
| Тренінги, вебінари, реєстрація, анкета 1–5 | БВ-6, БВ-11, БВ-15 | Зріз 3, разом із БСТ: та сама модель групового заходу |
| Звіти з фільтрами, Excel і PDF, журнал експорту, звіти «Психодіагностика» й «Співбесіди кандидатів», зведений звіт служби | БВ-7, БВ-9 (експорт), БВ-12 | Зріз 4. Експорт генерується в пам'яті без Files (ADR-0014), потрібні журнал і алерт масового експорту. Агрегати кандидатів у `/stats` додамо разом зі звітами, на тому ж `SmallCellSuppression` |
| Агрегати психології в HR-метриках Reports | — | Ніколи напряму. Reports не має доступу до `psych` і не може посилатися на Psychology (`No_other_module_references_psychology`). ADR-0022 забороняє читати чужі схеми. Статистика служби лишається в `/psych/stats` з порогом |
| Висновок у кабінеті керівника, плитка «чекає психолога» | БВ-4 | Керівник бачить висновок у карті найму. Кабінет за дизайном не містить психологічних даних (manager-home, тест) |
| Повідомлення психологам про нового кандидата в черзі | — | У зрізі є лише лічильник на головній. Код дозволу `psych.workspace` знадобився б у Notifications. Q-202 |
| Лист кандидату про результат | БВ-4 | Етап `psych_check` без шаблону листа. Що й чи повідомляти кандидату, вирішує рекрутинг (Q-196) |
| Файли й результати тестів психодіагностики | БВ-4 | Psychology не використовує Files (ADR-0014). Потрібен власний шифрований контейнер. Прототип: «результати тестів не передаються нікуди» |
| Медичні діагнози ветеранів | БВ-3 | Після висновку юриста (Q-44). Без змін |
| Telegram-бот, ветерани без облікового запису | БВ-13 | Не погоджено ІТ/СБ (Q-52). Зовнішній доступ — тригер окремого хоста `Hrm.Psych` (ADR-0014) |
| Teams, `.ics`, перенесення зустрічі одним натисканням | БВ-8 | Немає Calendar і доступу до Teams (ADR-0011) |
| Бібліотека матеріалів | БВ-16 | Зміст ще погоджують психологи й комунікації (питання 4 BRD). Потрібне рішення, де зберігати медіа. Окремий невеликий зріз без чутливих даних |
| AI над картками чи висновками | — | Ніколи (ADR-0007, SDR-0001 п. 9, ADR-0024) |

## Рішення

### Модулі й граф

- **Psychology** отримує картки кандидатів (`psych.assessment`), чергу й реалізацію порту `IPsychAssessmentStatusSource`.
- **Recruiting.Contracts** отримує константу `RecruitingStages.PsychCheck`, контракт читання черги `IPsychCheckDirectory`
  (реалізує Recruiting) і порт `IPsychAssessmentStatusSource` з DTO `PsychConclusionInfo` (реалізує Psychology), за
  зразком `IQuestionnaireStatusSource`.
- **Recruiting** показує висновок у карті найму, перевіряє переходи й має ендпоінт прийняття відповідальності.
  Recruiting збирає `IEnumerable<IPsychAssessmentStatusSource>`: у хості без Psychology (`Hrm.Public`) список порожній, і
  поле дорівнює `null`.
- **Нове ребро:** Psychology → `Recruiting.Contracts` (ADR-0024). Psychology ↛ `Hrm.Modules.Recruiting`, AiTasks, Audit,
  Files. На Psychology не посилається ніхто. `Psychology.Contracts` лишається з одним `AssemblyMarker`. Циклу немає:
  `Recruiting.Contracts` ні на що з цього не посилається.
- **Access**: міграція з грантами ізольованого дозволу `recruiting.psych-conclusion.read` (дозвіл оголошує
  `RecruitingModule.Permissions`). **Settings**: міграція з тоглами й налаштуваннями.
  Notifications, ManagerCabinet, Reports, Onboarding не змінюються.

### Платформне приховування малих груп (PR 1)

- `StatsService` бере `SmallCellSuppression<StatRow>(period, start, min, r => r.ClientId, r => r.HeldOn)` і
  `SmallCellSuppression.Period/Suppressed` замість `StatsSuppression` і `AggregateThreshold`. `StatsSuppression` і
  `AggregateThreshold.Suppressed/Period` видаляються. `BookingRules` лишається з правилами слотів.
- Логіка клітинки «повторні» (ховати й малу групу «лише первинні») лишається в Psychology: це правило конкретної метрики,
  а не алгоритм.
- Відповідь API не змінюється: `StatCell` мапиться з `SuppressedCell` (`Value`, `Suppressed`). Перейменування в OpenAPI
  зламало б фронтенд без жодної користі.
- Поріг лишається власним: `psych.stats.min-group` з нижньою межею 5 у коді, а не `platform.analytics-min-group`.
  Психологія може мати суворіший поріг, ніж HR-метрики, а спільний ключ знизив би його для всіх.
- Тести `PsychologyTests` і `PsychologyReviewTests` переходять на платформний тип з тими самими кейсами й очікуваннями.
  Окремий тест-еквівалентність на фікстурі `PsychStatsEquivalenceFixture` (вигадані рядки, усі три періоди, одна
  прихована клітинка) порівнює відповідь `GET /psych/stats` зі знімком, знятим до переходу першим комітом PR 1 і
  збереженим у тестовому проєкті.

### Дані (схема `psych`, міграція `CandidateAssessments`, PR 1)

Шифровані поля — `text` з шифротекстом `IFieldProtector["psych"]`, позначені `[Sensitive]`. AAD —
`psych.assessment:<id>:<поле>`.

| Таблиця / колонка | Що |
|---|---|
| `assessment.id` | `uuid` (v7, базовий `Entity`) |
| `code` | код картки для інтерфейсу: `bigint` з послідовності `psych.assessment_code` (як `client.code`), унікальний індекс; показується як `PD-<code>` |
| `created_at`, `updated_at`, `created_by`, `updated_by` | з базового `Entity`. `*_by` — id психолога (`StaffActor`); для прийняття відповідальності — `null`. Ретенція чернеток рахується від `coalesce(updated_at, created_at)` |
| `application_hash` | blind index `psych-application` від `applicationId`; `null` для ручної картки. Унікальний частковий індекс `(application_hash, activity_type) where application_hash is not null` |
| `candidate_hash` | blind index `psych-candidate` від `candidateId`; для ручної картки — від нормалізованого ПІБ і дати народження, якщо дату внесено, інакше `null`. `manualCandidate.birthDate` ніде не зберігається (ні відкрито, ні шифровано): лише вхід хешу. Потрібен для історії кандидата між вакансіями |
| `identity_protected` | `{applicationId, candidateId, vacancyId}` |
| `candidate_name_protected` | ПІБ на момент створення |
| `snapshot_protected` | підприємство, підрозділ, вакансія, рекрутер (ім'я); джерело `recruiting`/`manual` |
| `enterprise_id` | відкрито, для майбутніх агрегатів (з підрозділу заявки через `IEmployeeDirectory.ListEnterprises`) |
| `activity_type` | `diagnostics` / `interview` |
| `staff_id` | автор (психолог служби) |
| `held_on` | `date`, за Києвом; не в майбутньому; від неї рахується ретенція |
| `consent_version`, `consent_at`, `consent_source` | згода кандидата (`psychologist_written` / `psychologist_oral`, Q-197); `consent_version` — з `psych.candidate-consent-version` |
| `conclusion` | `recommended` / `conditional` / `not_recommended`; `null` до вибору |
| `comment_protected` | коментар лише для психолога |
| `adaptation_notes_protected` | рекомендації для адаптації, які бачить керівник (за тоглом) |
| `status` | `draft` / `final` |
| `finalized_at`, `revision`, `amended_at` | передача; редакція 1 при передачі, +1 за кожну `amend` |
| `responsibility_by`, `responsibility_at`, `responsibility_revision` | хто прийняв відповідальність за `conditional` цієї картки й за якою її редакцією; `responsibility_by` — відкритий id користувача Access (керівник чи рекрутер, не кандидат і не клієнт служби) |
| `xmin` | версія для PUT і дій |

- Відкритих `applicationId`, `candidateId` і `vacancyId` у `psych` немає ніде, зокрема в `access_log.entity_ids`: там лише
  id карток. Новий тест за зразком `No_psych_table_holds_the_employee_user_id_or_person_id_in_the_clear` перебирає всі
  колонки `psych` і шукає ці три id. Явний виняток, записаний у тесті коментарем: `assessment.responsibility_by` і
  `access_log.user_id` з `staff_kind = recruiting` містять відкритий id рекрутера чи керівника. Це не ПД кандидата й не
  зв'язок людини зі службою як клієнта, тому не хешується; тест перевіряє їх позитивно (дорівнюють id того, хто діяв).
- `psych.change_log` пише лише назви полів, як і раніше (`AuditValues = false`). Для прийняття відповідальності
  `PsychDbContext` отримує ознаку зовнішнього актора: `AuditUser` дає `recruiting` (не `client`), id користувача — лише в
  `access_log`.
- **Словник (`Domain/Vocabulary.cs`).** `AccessActions` + `Finalize = "finalize"`, `Amend = "amend"`, `Delete = "delete"`,
  `ViewStatus = "view_status"`, `TransitionCheck = "transition_check"`, `AcceptResponsibility = "accept_responsibility"`.
  Новий `AccessEntityTypes`: `Assessment = "assessment"`, `AssessmentQueue = "assessment_queue"` (наявні `consultation`,
  `staff` переносяться туди ж без зміни значень). `PsychAccessLogger.RecruitingKind = "recruiting"` поруч із `ClientKind` і
  `SystemKind`: для нього пишуться `user_id` і IP, як для психолога. Нові `AssessmentStatuses`, `AssessmentConclusions`,
  `ActivityTypes`, `CandidateConsentSources`.
- **Обмеження колонок.** `accept_responsibility` має 21 символ, а `access_log.action` — `varchar(16)`, тому міграція
  `CandidateAssessments` розширює `action` до `varchar(32)`. `transition_check` (16), `recruiting` (10) і
  `assessment_queue` (16) вміщаються. Check-обмежень у `psych` немає й не додаємо: значення перевіряє домен.
- Наявні `list`, `view`, `view_notes` (коментар), `view_name`, `create`, `update` для карток пишуться з
  `entity_type = assessment`. Для зовнішніх читачів `staff_kind = recruiting`, `user_id` — id користувача (рекрутер чи
  керівник), IP пишеться.
- `PsychRoleGrants` не змінюється: нова таблиця й послідовність лежать у `psych` і отримують права за наявним
  правилом «усе в `psych` — лише власник і `hrm_psych`».

### Черга й картка (PR 1)

- **Черга.** `IPsychCheckDirectory.ListAtStage(RecruitingStages.PsychCheck, take)` повертає активні заявки на етапі
  (до `psych.assessments.queue-max`, 200, від найстаріших за `stage_entered_at`):
  `PsychCheckCandidate(ApplicationId, CandidateId, CandidateFullName, VacancyId, VacancyTitle, DepartmentId,
  DepartmentName, RecruiterId, StageEnteredAt, SlaDueAt)`. `Get(applicationId)` повертає те саме для однієї заявки
  будь-якого статусу. Дозволів Recruiting контракт не перевіряє: доступ дає `PsychGate`. Психологи служби бачать
  кандидатів усіх підприємств (припущення — підтвердити, Q-199). Psychology рахує `application_hash` для кожної заявки
  й одним запитом знаходить наявні картки. Ім'я рекрутера бере з Access. До відповіді (fail-closed) пишеться рядок
  `list` з `entity_type = assessment_queue` і `entity_ids` — id карток, показаних у черзі (може бути порожнім). Id заявок
  у журнал не пишуться: рядки черги без картки — дані Recruiting, а не психології.
- **Створення.** `{applicationId}` бере дані з `IPsychCheckDirectory.Get`: відсутня заявка дає 404, `rejected` чи
  `withdrawn` — 422 `application_closed`. Друга картка того самого виду для заявки дає 409 `assessment_exists` з
  `assessmentId`; отже в заявки щонайбільше дві картки (`diagnostics` і `interview`). Варіант
  `{manualCandidate: {fullName, birthDate?, enterprise, department, vacancy, recruiter?}}` створює ручну картку без
  `application_hash`: висновок такої картки нікуди не виходить. `birthDate` використовується лише для `candidate_hash` і не
  зберігається. Обов'язкові `activityType`, `heldOn` і
  `consent: {source}`. Без згоди — 422 `consent_required`.
- **Хто що може** (за Q-43, «припущення — підтвердити», Q-199):
  - список і метадані (без коментаря й рекомендацій) — усі активні психологи служби;
  - редагування чернетки, коментар, передача, видалення чернетки — автор і головний;
  - коментар і рекомендації чужої картки — головний з причиною (≥ 10 символів, у тілі запиту, рядок `view_notes` з
    `reason`); іншому психологу — 404;
  - `amend` — автор і головний, причина ≥ 10 символів (`access_log.reason`; інтерфейс попереджає «без змісту»).
- **Передача.** Потрібні `conclusion`. Для `conditional` і `not_recommended` також потрібен коментар: без нього 422
  `comment_required`, як і в СБ. Передача ставить `status = final`, `revision = 1`, `finalized_at`. Після цього `PUT` дає 409
  `assessment_final`. `amend` змінює `conclusion` і (необов'язково) рекомендації, `revision + 1`, `amended_at`. Нова
  редакція втрачає прийняту відповідальність, бо вона прив'язана до `responsibility_revision`. `amend` після того, як
  заявка вже на `offer` чи `hired`, назад нічого не блокує: нова редакція й позначка «змінено» видні в карті найму, а
  прийняття відповідальності за нову редакцію лишається доступним. Чи повідомляти й чи реагувати — Q-203.
- **Імена за запитом.** З тоглом `psych.names-on-demand` список карток і історія віддають `code` без ПІБ і знімка, а ім'я
  повертає `POST /assessments/{id}/candidate/read` (рядок `view_name` до розшифрування). Відкрити може автор і головний.
  Черга показує ПІБ і без тогла: це дані Recruiting, які рекрутер і так бачить, а картки й висновку в черзі немає.
- **Історія кандидата.** `GET /assessments/{id}/history` — інші картки з тим самим `candidate_hash`: дата, вид,
  висновок, стан. Без коментарів. Рядок `list`.
- **Головна.** До `GET /dashboard` додається `assessments: {awaiting, myDrafts, finalizedThisMonth}`. Місяць рахується за
  Києвом. `awaiting` — заявки в черзі без картки.

### Висновок у карті найму (PR 2, ADR-0024)

Порт (`Recruiting.Contracts`):

```csharp
public sealed record PsychConclusionInfo(          // одна передана картка заявки
    Guid AssessmentId,
    string Conclusion,                             // recommended | conditional | not_recommended
    string ActivityType, DateOnly HeldOn, DateTimeOffset FinalizedAt, int Revision, DateTimeOffset? AmendedAt,
    Guid? ResponsibilityBy, DateTimeOffset? ResponsibilityAt, int? ResponsibilityRevision, bool ResponsibilityCurrent,
    string? AdaptationNotes);                      // лише з тоглом psych.assessments.adaptation-notes

public sealed record PsychHiringConclusion(
    string State,                                  // none | final | unavailable
    IReadOnlyList<PsychConclusionInfo> Items);     // усі передані картки заявки, від пізнішої; порожній для none/unavailable

public enum PsychFinalPresence { None, Present, Unavailable }
public enum PsychTransitionVerdict { Allowed, ResponsibilityRequired, Unavailable }

public interface IPsychAssessmentStatusSource
{
    // Показ у карті найму: журнал view_status до розшифрування рекомендацій.
    Task<PsychHiringConclusion?> Get(Guid applicationId, CancellationToken ct = default);
    // Лише «чи є передана картка», без висновку й без журналу: для 403 і масової дії.
    Task<PsychFinalPresence?> HasFinal(Guid applicationId, CancellationToken ct = default);
    // Перевірка, що залежить від висновку: журнал transition_check до відповіді, fail-closed.
    Task<PsychTransitionVerdict?> CheckTransition(Guid applicationId, CancellationToken ct = default);
    Task<PsychHiringConclusion> AcceptResponsibility(Guid applicationId, Guid assessmentId, int revision, CancellationToken ct = default);
}
```

- **Кілька карток.** Порт не вибирає «головний» висновок: `Items` містить усі передані картки заявки (щонайбільше дві —
  діагностика й співбесіда), карта найму показує їх списком. Відповідальність приймається окремо для кожної картки за її
  поточною редакцією, ключ — `(assessmentId, revision)`. Перехід блокується, якщо **хоч одна** передана картка має
  `conditional` і `!ResponsibilityCurrent`.
- **`null`** повертається лише тоді, коли в цьому середовищі Psychology не розгорнуто: у хості без модуля (`Hrm.Public`)
  список реалізацій порожній, а в `Hrm.Web` не задано `ConnectionStrings:HrmPsych` (карток там бути не може).
  **`unavailable`** — модуль розгорнуто, але він недоступний (ключі, порушена ізоляція, БД — 503-стани зрізу 1) або не
  записався журнал. **`none`** — переданих карток немає (чернетки назовні не видні).
- **Тогли не вимикають вихід переданих висновків.** `psych.assessments` і `psych` керують роботою психологів (черга,
  картки, `/assessments*` → 404). Порт для вже переданих карток відповідає незалежно від них, лише читає (і приймає
  відповідальність), інакше вимкнення тогла мовчки знімало б перевірку «умовно» з уже виданих висновків. Тогл
  рекомендацій діє як раніше.
- **`Get`** пише `view_status` (`entity_ids` — id показаних карток, `user_id`, IP) через `PsychAccessLogger.Write` і лише
  потім розшифровує рекомендації. Журнал пишеться лише тоді, коли є передана картка: відкриття карти без неї психологічних
  даних не показує.
- **`HasFinal`** читає лише наявність `status = final` за `application_hash`. Висновку не повертає й журналу не пише:
  факт, що заявка мала психолога, і так видно з історії етапу `psych_check`.
- **`CheckTransition`** перед відповіддю пише `transition_check` (`entity_ids` — id переданих карток, `user_id`, IP) через
  `PsychAccessLogger.Write`, однаково для `Allowed` і `ResponsibilityRequired`. Збій журналу — `Unavailable`. Порт довіряє
  викликачу, що той має `recruiting.psych-conclusion.read`.
- **`AcceptResponsibility`**: картки немає, вона чернетка, ручна чи належить іншій заявці (не збігся `application_hash`) —
  404 `not_found`; висновок не `conditional` — 422 `psych_conclusion_not_conditional`; редакція не поточна — 409
  `psych_conclusion_changed` з `currentRevision`. Повтор з тією самою парою повертає 200 і нічого не змінює (природна
  ідемпотентність, без `WithIdempotency`). Запис робиться в одній транзакції `PsychDbContext` разом із рядком
  `accept_responsibility`, з перевіркою `xmin`: паралельний `amend` між читанням і записом дає
  `DbUpdateConcurrencyException`, яку порт перекладає в 409 `psych_conclusion_changed` (повторно читає поточну редакцію).
- **Recruiting, `GetHiringCardHandler`.** Новий ізольований дозвіл `recruiting.psych-conclusion.read` (ролі `recruiter`,
  `hiring_manager`, припущення — підтвердити, Q-195). Видимість карти, як раніше, — `Visibility.Application(id,
  CandidateRead)`, чужа заявка дає той самий 404. Висновок показується, лише якщо заявка лежить і в області
  `recruiting.psych-conclusion.read` (той самий розрахунок `Visibility` з цим дозволом); інакше порт не викликається й поле
  `null`. Порт також не викликається, якщо заявка ніколи не була на `psych_check` (у `recruit.stage_transition` немає
  `ToStage = psych_check`): поле `none` без звернення до `psych`. `HiringCardDto` отримує `PsychConclusion`
  (`PsychConclusionDto { state, items[] }`, у кожному елементі всі поля `PsychConclusionInfo` і `responsibilityByName` з
  Access).
- **Перевірка переходу** (`ApplicationMover.Move`). Перевірка стоїть на самому початку `Move`, до читання вакансії,
  `vacancy.RegisterHire` і зняття інших заявок. Вона працює лише для цілі `offer` чи `hired` і лише для заявки, яка
  проходила `psych_check`; інакше порт не викликається і 503 бути не може. `Move` отримує режим: окремий чи масовий.
  - **Окремий перехід.** (1) `HasFinal`: `null` чи `None` → далі без перевірки; `Unavailable` → 503
    `psych_status_unavailable`. (2) Користувач не має `recruiting.psych-conclusion.read` з областю, що охоплює заявку →
    403 `psych_conclusion_permission_required` (однаково для будь-якого висновку). (3) `CheckTransition`:
    `ResponsibilityRequired` → 422 `psych_responsibility_required`; `Unavailable` → 503 `psych_status_unavailable` (fail-
    closed, бо інакше під час збою «умовно» проходить без керівника); `Allowed` → перехід. `not_recommended` не блокує
    (Q-196).
  - **Масовий перехід** (`move_stage` з `offer`/`hired`). Висновок не оцінюється ніколи: лише `HasFinal`. `Present` → рядок
    пропускається з `items[].code = psych_single_move_required` (перевести можна лише окремою дією, у картці заявки);
    `Unavailable` → `psych_status_unavailable`. Код однаковий для будь-якого висновку й незалежно від дозволів
    користувача, тож ні відповідь, ні збережена в `platform.idempotency_key` копія не залежать від висновку.
  - **Вікно між перевіркою й переходом.** `CheckTransition` читає `psych`, а перехід пишеться в `recruit` іншим контекстом;
    спільної транзакції немає. `amend` у ці мілісекунди може пропустити перехід за старою редакцією. Приймаємо як
    залишковий ризик: зміна видна в карті найму й журналі психолога. `Concurrency.Retry` у `MoveApplicationHandler` при
    повторі пише ще один рядок `transition_check` — так і має бути, це нова оцінка.
- **Прийняття відповідальності:** `POST /recruiting/applications/{id}/psych-conclusion/accept-responsibility
  {assessmentId, revision}`. Потрібні `recruiting.decision.write` і `recruiting.psych-conclusion.read`, і заявка має
  лежати в області обох (`Visibility.Application` з кожним дозволом; поза областю будь-якого — 404). Прийняти може будь-хто
  з цими дозволами в області: прив'язки «вакансія ↔ керівник, що наймає» в Recruiting немає (Q-196). Відповідь —
  `PsychConclusionDto`. У `recruit` нічого не пишеться, тому в `audit.change_log` теж нічого. Рішення `approve` керівник
  ухвалює окремо, як раніше.
- **Що не робимо в Recruiting:** не зберігаємо висновок, не фільтруємо за ним дошку й список, не віддаємо його в
  `ApplicationStageChanged`, листи, масову дію, Reports і AI.
- **Архітектурні правила (усі модулі, PR 2):**
  - `IPsychAssessmentStatusSource` реалізує лише тип з `Hrm.Modules.Psychology` (перебір усіх збірок `Modules.All`);
  - залежать від порту (конструктор чи поле) лише `GetHiringCardHandler`, `ApplicationMover` і
    `AcceptPsychConclusionResponsibilityHandler`; у жодному іншому типі будь-якого модуля його немає;
  - `DependencyRules`: з `Application.Ai` Recruiting за IL-графом не досяжні ні виклики членів
    `IPsychAssessmentStatusSource`, ні конструктор `GetHiringCardQuery` (тобто `IDispatcher` у `DecideShortlistHandler` не
    може запитати карту найму); правило поширює наявне `Recruiting_ai_handlers_never_move_or_reject_applications`;
  - `AiTasks` (з MCP `AgentToolbox`) не посилається ні на `Hrm.Modules.Recruiting`, ні на `Recruiting.Contracts`.

### Права й ролі (міграція Access, «припущення — підтвердити», Q-195)

| Дозвіл | Ролі | Примітка |
|---|---|---|
| `psych.workspace` (наявний, ізольований) | `psychologist` | черга й картки, плюс `PsychGate` |
| `psych.staff.manage` (наявний) | `psych_lead` | головний: чужі коментарі з причиною, `amend` будь-якої картки |
| `recruiting.psych-conclusion.read` (новий, Recruiting, `Isolated: true`) | `recruiter`, `hiring_manager` | висновок у карті найму, перехід на `offer`/`hired` заявки з переданою карткою, прийняття відповідальності (разом з `recruiting.decision.write`); `hrbp`, `security`, `hr_admin` не отримують |

- Дозвіл оголошується в `RecruitingModule.Permissions` з `Isolated: true` і тим потрапляє в каталог дозволів. Ізольованість
  означає, що адміністратор не додасть його до іншої ролі в редакторі матриці (422 `permission_isolated`): ролі змінює
  лише міграція. Гранти `recruiter` і `hiring_manager` — міграція Access `PsychConclusionGrants` (за зразком
  `SliceOneGrants`). Тест `PsychologyRules` («поза Psychology немає ізольованих дозволів») уточнюється: поза Psychology
  ізольований рівно один дозвіл — `recruiting.psych-conclusion.read`.
- `hr_admin` має `recruiting.application.move`, але не має дозволу на висновок: заявку з переданою карткою він на
  `offer`/`hired` не переведе (403 `psych_conclusion_permission_required`), інші переходи — як раніше.
- Під час призначення ролі `recruiting.psych-conclusion.read` не входить у перевірку «права ролі — підмножина прав
  виконавця» (позначка `Permission.GrantedWithRole`, лише цей дозвіл; див. «Зміни після рев'ю PR 2», п. 1). Наслідок:
  адміністратор доступу (`hr_admin`), сам не маючи права на висновок, фактично вирішує, хто його бачить, — призначаючи
  `recruiter` чи `hiring_manager` (Q-195).

Порядок перевірок психологічних ендпоінтів той самий: дозвіл (403) → тогл (404) → доступність (503) → `PsychGate` і
область (404).

### Тогли й налаштування (ADR-0006, міграція Settings `CandidateAssessments`)

| Ключ | Тип | За замовчуванням | Навіщо | PR |
|---|---|---|---|---|
| `psych.assessments` | тогл (потребує `psych`) | вимкнено; Local — увімкнено | Черга й картки. Вимкнено: `/assessments*` 404, нових карток немає. Порт для вже переданих карток відповідає далі (лише читання й прийняття відповідальності), перевірка переходу лишається | 1 |
| `psych.assessments.adaptation-notes` | тогл | вимкнено; Local — увімкнено | Рекомендації для адаптації виходять у карту найму (Q-40). Вимкнено: порт не віддає поле, `getPsychAssessment` показує `adaptationNotesShared: false` | 2 |
| `psych.candidate-consent-version` | налаштування | `1` | Версія тексту згоди кандидата (Q-197) | 1 |
| `psych.assessments.queue-max` | налаштування | 200 (10…1000) | Межа черги | 1 |
| `psych.assessments.draft-retention-days` | налаштування | 90 (нижня межа 30) | Видалення покинутих чернеток | 1 |

Некоректне значення замінюється значенням за замовчуванням з попередженням у журналі. `PsychFeatureGuard` уже не дає
ввімкнути `psych*`, поки модуль недоступний. Нижня межа `psych.retention.years` ≥ 3 діє й для карток кандидатів.

### Ретенція (БВ-9, «припущення — підтвердити», Q-198)

- `psych-retention` (наявна, 02:30 Київ, тогл `psych.retention`): картки кандидатів з `held_on` старшою за
  `psych.retention.years` фізично видаляються разом із полями відповідальності. Чернетки без змін довше
  `psych.assessments.draft-retention-days` (90, нижня межа 30) теж видаляються. Рядок `purge` з кількістю й id.
- `GET /retention/pending` додає картки кандидатів (дати, `code`, без імен).
- Прототип каже «потім знеособлення». Вибираємо видалення, як для консультацій (Q-45): знеособлена картка без
  ідентичності дає лише агрегати, а їх зріз 4 рахуватиме в знімках. Після видалення карта найму показує `none`.
- Заявки Recruiting живуть за своїми правилами. Якщо Recruiting колись видалятиме кандидата на запит (права суб'єкта),
  знадобиться команда порту `Forget(candidateId)`. Поки такої функції в Recruiting немає (Q-198).

### Ендпоінти й назви OpenAPI

Усі ендпоінти Psychology лежать у `/api/v1/psych` з `.RequireFeature("psych")`, `.RequireFeature("psych.assessments")`,
`.RequirePermission(psych.workspace)`, `PsychGate`, `Cache-Control: no-store`. **Без `WithIdempotency`**: тест
`IdempotencyRules` забороняє її для `/api/v1/psych`, і так лишається. Захист від дублів природний: унікальний індекс,
`xmin`, стани. PUT і дії приймають `version` (`xmin`), конфлікт дає 409 `concurrency`.

**PR 1 — Psychology:**

| Метод і шлях | `operationId` | Хто | Журнал |
|---|---|---|---|
| `GET /assessments/queue` | `listPsychAssessmentQueue` | психологи служби | `list` (`assessment_queue`, id карток) |
| `POST /assessments` `{applicationId \| manualCandidate, activityType, heldOn, consent}` | `createPsychAssessment` | психологи служби (стає автором) | `create` |
| `GET /assessments?from=&to=&status=&conclusion=&activityType=&staffId=&cursor=` | `listPsychAssessments` | психологи служби | `list` |
| `GET /assessments/{id}` | `getPsychAssessment` | психологи служби; без коментаря й рекомендацій | `view` |
| `PUT /assessments/{id}` `{activityType?, heldOn?, conclusion?, clearConclusion?, version}` (часткова) | `updatePsychAssessment` | автор, головний; лише `draft` | `update` |
| `POST /assessments/{id}/comment/read` `{reason?}` | `readPsychAssessmentComment` | автор; головний з `reason` | `view_notes` |
| `PUT /assessments/{id}/comment` `{comment?, adaptationNotes?, version}` | `updatePsychAssessmentComment` | автор, головний; лише `draft` | `update` |
| `POST /assessments/{id}/finalize` `{version}` | `finalizePsychAssessment` | автор, головний | `finalize` |
| `POST /assessments/{id}/amend` `{conclusion, adaptationNotes?, reason, version}` | `amendPsychAssessment` | автор, головний; лише `final` | `amend` з `reason` |
| `DELETE /assessments/{id}?version=` | `deletePsychAssessment` | автор, головний; лише `draft` | `delete` |
| `POST /assessments/{id}/candidate/read` | `readPsychAssessmentCandidate` | автор, головний; тогл `psych.names-on-demand` | `view_name` |
| `GET /assessments/{id}/history` | `listPsychCandidateAssessments` | психологи служби | `list` |
| `GET /dashboard` (наявний) | `getPsychDashboard` | + `assessments` | — |
| `GET /retention/pending` (наявний) | `listPsychRetentionPending` | + картки кандидатів | — |
| `GET /access-log` (наявний) | `listPsychAccessLog` | + `entityType = assessment`, ім'я зовнішнього читача | — |

DTO: `PsychAssessmentQueueItemDto`, `PsychAssessmentDto`, `PsychAssessmentListItemDto`, `PsychAssessmentCommentDto`,
`PsychAssessmentHistoryItemDto`, `PsychAssessmentCandidateDto`, `CreatePsychAssessmentRequest`,
`ManualCandidateRequest`, `UpdatePsychAssessmentRequest`, `UpdatePsychAssessmentCommentRequest`,
`AmendPsychAssessmentRequest`. Префікс `Psych` обов'язковий, бо в Recruiting уже є свої `Candidate*`, `History*`.

Помилки: 404 `not_found` (однаковий для відсутнього й чужого); 409 `assessment_exists`, `assessment_final`,
`assessment_not_final`, `concurrency`; 422 `consent_required`, `application_closed`, `conclusion_required`,
`comment_required`, `reason_required`, `held_on_in_future`, `held_on_too_old`, `application_not_in_psych_check`,
`nothing_changed`, `validation`; 503 `psych_unavailable`,
`psych_isolation_broken`, `access_log_unavailable`.

**PR 2 — Recruiting:**

| Метод і шлях | `operationId` | Дозвіл | Зміна |
|---|---|---|---|
| `GET /recruiting/applications/{id}` | `getApplication` | `recruiting.candidate.read` | + `psychConclusion` (`PsychConclusionDto { state, items[] }`; `null`, якщо заявка поза областю `recruiting.psych-conclusion.read` чи Psychology не розгорнуто) |
| `POST /recruiting/applications/{id}/psych-conclusion/accept-responsibility` `{assessmentId, revision}` | `acceptPsychConclusionResponsibility` | `recruiting.decision.write` + `recruiting.psych-conclusion.read` (обидва — область заявки) | новий; без `WithIdempotency`; 404 (зокрема чернетка, чужа чи відсутня картка), 409 `psych_conclusion_changed`, 422 `psych_conclusion_not_conditional`, 503 `psych_status_unavailable` |
| `POST /recruiting/applications/{id}/move` | `moveApplication` | без змін | для `offer`/`hired` заявки, що проходила `psych_check`: + 403 `psych_conclusion_permission_required`, 422 `psych_responsibility_required`, 503 `psych_status_unavailable` |
| `POST /recruiting/candidates/bulk` | `runCandidateBulkAction` | без змін | `move_stage` на `offer`/`hired`: + `items[].code` `psych_single_move_required` (однаково для будь-якого висновку й дозволів), `psych_status_unavailable`; опис ендпоінта доповнюється цими кодами |

### Безпека й персональні дані (SDR-0001)

| SDR-0001 | Як виконано |
|---|---|
| п. 1 Ролі БД | Картки в `psych` (лише `hrm_psych`). Recruiting читає висновок не своєю роллю, а через порт у тому ж процесі (`PsychDbContext`) |
| п. 2 Шифрування | ПІБ, ідентичність, знімок, коментар, рекомендації — AES-GCM ключем Psychology. Зв'язок із заявкою й кандидатом — лише HMAC (`psych-application`, `psych-candidate`) |
| п. 3 Ізоляція | Назовні виходять лише код висновку, дати, редакція, відповідальність і, за тоглом, рекомендації (ADR-0024), і лише в карту найму та відповідь окремого переходу. Масова дія й збережені відповіді ідемпотентності висновку не залежать. Копій немає, `Psychology.Contracts` порожній |
| п. 4 Логи | У логах лише id і коди. Тіла `/api/v1/psych` і `accept-responsibility` не логуються. `audit.change_log` не отримує нічого |
| п. 5 Журнал доступу | Кожен перегляд, список, зміна, передача, `amend`, видалення, показ висновку рекрутеру й керівнику, перевірка переходу, що залежить від висновку (`transition_check`), і прийняття відповідальності пишуться в `psych.access_log` до даних (fail-closed). Психолог бачить, хто з рекрутерів дивився висновок чи перевіряв його переходом |
| п. 6 Область | Психологи — уся служба (Q-199). Рекрутер і керівник — область дозволу `recruiting.psych-conclusion.read` (для прийняття — ще й `recruiting.decision.write`). Чуже дає 404, поза областю висновку в карті — `null` |
| п. 8 Ретенція | 3 роки від `held_on`. Чернетки — 90 днів |
| п. 9 AI | Порт і `GetHiringCardQuery` недосяжні з `Application.Ai` (IL-граф), `AiTasks` не посилається на Recruiting (тести). Psychology ↛ AiTasks |
| ADR-0005 | Керівник бачить лише висновок (і, за тоглом, рекомендації, які психолог написав для нього) |

- **Залишкові ризики:** висновок «умовно» видно рекрутеру й керівнику за дизайном. Вони можуть переказати його поза
  системою. Користувач без дозволу на висновок за 403 дізнається лише, що заявка має передану картку (це й так видно з
  етапу `psych_check`). Вікно між `CheckTransition` і записом переходу (різні контексти) описано вище. Метадані в `psych.access_log` з відкритими id рекрутерів (не клієнтів) прийнятні. Компрометація `Hrm.Web`
  лишається ризиком ADR-0014.

## Розглянуті підходи

- **Копія висновку в `recruit`** (як `security_check`) і **подія Psychology в `platform.outbox_message`.** Відхилено в
  ADR-0024: дані опинилися б у схемі `hrm_app`, в `audit.change_log` і поза ретенцією `psych`.
- **Психолог отримує заявку через підписку на `recruiting.application-stage-changed`.** Обробник працював би в
  платформному диспетчері (`hrm_app`, `platform.inbox_message`) і писав би в `psych` іншим контекстом, а `IdempotencyScope`
  не охоплює два контексти. Пряме читання черги з Recruiting простіше, не дублює стан і завжди актуальне.
- **Картка кандидата як `psych.client` з категорією `candidate`.** Кандидат — не клієнт служби. Інші поля (вакансія,
  висновок), інша згода, інший зовнішній вихід. Змішування ускладнило б агрегати консультацій і правила запису.
- **Відповідальність керівника як прапорець рішення `approve` у `recruit`.** Назва поля в `audit.change_log` розкриває
  «умовно» для `hr_admin` (ADR-0024).
- **Оцінювати висновок і в масовій дії** (код `psych_responsibility_required` у рядку). Відповідь масової дії
  зберігається в `platform.idempotency_key` ключем платформи, тобто висновок опинився б поза `psych` і його ретенцією.
  Відхилено на рев'ю дизайну: масова дія лише пропускає заявки з переданою карткою однаковим кодом.
- **Показувати `hr_admin` той самий 422.** Код розкривав би «умовно» користувачу без дозволу на висновок і без рядка в
  журналі. Відхилено на рев'ю: однаковий 403 до оцінки висновку.
- **Один «головний» висновок з кількох карток** (пізніший за датою). Ховав би `conditional` діагностики за `recommended`
  співбесіди. Відхилено на рев'ю: показуємо всі, блокує будь-яка `conditional` без прийняття.
- **Блокувати офер і для `not_recommended`.** ТЗ дає рішення рекрутеру й керівнику. Блокування без бізнес-правила
  зупинило б найм. Відкрито в Q-196.
- **Статистика кандидатів у `/stats` уже зараз.** Відкладено до звітів (зріз 4), щоб не робити двічі розрізи БВ-7.
- **Залишити Psychology на власній копії приховування.** Дві копії розійдуться (Reports уже додав доповнення й
  лічильникову версію). Борг записаний у offboarding.

## Де дизайн відходить від BRD, RFC і попередніх TDD

- **БВ-4.** «Рекомендації для адаптації (бачить керівник)» з прототипу виходять лише за вимкненим тоглом, доки немає
  відповіді на Q-40. «Знеособлення» через 3 роки замінено видаленням (Q-198).
- **ADR-0014** («назовні лише сигнали й агрегати») доповнено винятком ADR-0024 для висновку кандидата.
- **Зріз 1, «Модуль і процеси»:** «Psychology ↛ Recruiting» уточнено до «↛ `Hrm.Modules.Recruiting`». Ребро на
  `Recruiting.Contracts` дозволено, і тест `PsychologyRules` оновлюється.
- **Зріз 1, «Відкладено»:** порт з назвою `IPsychAssessmentStatusSource` має чотири методи, а не лише статус: додано
  наявність переданої картки, перевірку переходу з журналом і прийняття відповідальності.
- **SDR-0001 п. 3** («`Psychology.Contracts` містить лише агрегати») не змінюється: порт лежить у `Recruiting.Contracts`.

## Розподіл на PR

Кожен PR містить `openapi/hrm.json`, тести, зелений `./build.sh verify` і запис у цьому TDD про відхилення.

**PR 1 — «Психодіагностика в службі»** (все всередині `psych`, назовні нічого не виходить).

- ADR-0024 і цей TDD (окремим комітом до коду);
- перший коміт коду: Psychology на `SmallCellSuppression` без змін поведінки й API, видалення `StatsSuppression` і
  `AggregateThreshold.Suppressed/Period`, тест-еквівалентність;
- `Recruiting.Contracts`: `RecruitingStages.PsychCheck`, `IPsychCheckDirectory` + реалізація в Recruiting (запит до
  `recruit` за етапом, без перевірки прав);
- Psychology: міграція `CandidateAssessments` (таблиця, послідовність, індекси, `access_log.action` → `varchar(32)`),
  нові значення словника, призначення blind index
  `psych-application` і `psych-candidate`, сервіс `AssessmentService`, черга, ендпоінти PR 1, дії журналу, лічильники
  головної, ретенція й список `pending`, `names-on-demand` для карток;
- Settings: `psych.assessments`, `psych.candidate-consent-version`, `psych.assessments.queue-max`,
  `psych.assessments.draft-retention-days`;
- архітектурні тести: дозволені посилання Psychology + `Recruiting.Contracts`; `Psychology.Contracts` — лише маркер;
  кожен `/api/v1/psych/assessments*` з дозволом і обома тоглами;
- LocalSeeder: дві вигадані вакансії, три заявки на `psych_check`, одна чернетка, одна передана `conditional`.

**PR 2 — «Висновок у карті найму»** (після PR 1).

- `Recruiting.Contracts`: `IPsychAssessmentStatusSource`, `PsychConclusionInfo`, `PsychHiringConclusion`,
  `PsychFinalPresence`, `PsychTransitionVerdict`; реалізація в Psychology (`PsychConclusionSource`: журнал `view_status` і
  `transition_check` fail-closed, тогл рекомендацій, `AcceptResponsibility` з `xmin`, `null` без `HrmPsych`);
- Recruiting: ізольований дозвіл `recruiting.psych-conclusion.read` у `RecruitingModule.Permissions`, `PsychConclusionDto`
  у `HiringCardDto`, ендпоінт `acceptPsychConclusionResponsibility`, перевірка на початку `ApplicationMover.Move` (окремий
  і масовий режими, лише після `psych_check`), коди помилок і опис масової дії;
- Access: міграція `PsychConclusionGrants` (`recruiter`, `hiring_manager`); Settings: `psych.assessments.adaptation-notes`;
- архітектурні тести: правила з розділу «Висновок у карті найму» (реалізація лише в Psychology, споживачі — лише три
  типи в усіх модулях, IL-граф від `Application.Ai`, `AiTasks` ↛ Recruiting); уточнений тест ізольованих дозволів;
  `accept-responsibility` без `WithIdempotency`; у `PsychConclusionInfo` єдиний вільний текст — `AdaptationNotes`;
- наскрізний API-тест `PsychSlice2EndToEnd`.

## Розгортання і відкат

- **Local і CI.** Міграції лише додають (Psychology, Access, Settings). LocalSeeder вмикає тогли.
- **PredProd/Prod.** Нових ролей БД і секретів немає. Тогли вимкнені. Міграція Access видає
  `recruiting.psych-conclusion.read` ролям `recruiter` і `hiring_manager` в усіх середовищах, тож після деплою PR 2
  висновок з'являється в карті найму, щойно психологи передадуть першу картку (а це можливо лише з увімкненим
  `psych.assessments`). У середовищі без `ConnectionStrings:HrmPsych` порт дає `null`, тож заявки, що проходили
  `psych_check` до появи модуля, не отримують 503. Порядок: (1) обидва PR задеплоєні;
  (2) `psych.assessments` — після відповіді на Q-195, Q-196 і Q-197; до того психологи ведуть картки поза HRM;
  (3) `psych.assessments.adaptation-notes` — лише після Q-40.
- **Відкат.** Вимкнення `psych.assessments` дає 404 на `/assessments*` і зупиняє нові картки. Вже передані висновки
  лишаються в карті найму, а перевірка «умовно» діє далі (свідомо: тогл не має знімати відповідальність керівника). Щоб
  прибрати висновок з карти повністю, відкочується код PR 2 чи забирається грант `recruiting.psych-conclusion.read`
  міграцією (тоді переходи заявок з переданою карткою на `offer`/`hired` дають 403 — це очікувано). Дані лишаються й ідуть
  під ретенцію. Відкат коду PR 2 безпечний: у `recruit` нічого не записано. Відкат PR 1
  лишає таблицю `psych.assessment` (міграції лише додають).

## Перевірка

- **Юніт.**
  - Стани картки: `draft → final → amend`; `PUT` фінальної дає 409; `comment_required` для `conditional`/`not_recommended`;
    `held_on` у майбутньому за Києвом (`FakeTimeProvider` біля опівночі) дає 422.
  - `ResponsibilityCurrent`: прийнято за редакцією 1, після `amend` → `false`; `recommended` після `amend` з
    `conditional` → перевірка проходить.
  - Дві передані картки заявки: `recommended` + `conditional` без прийняття → блок; прийнято лише для однієї з двох
    `conditional` → блок; прийнято за обидві поточні редакції → проходить; `Items` від пізнішої.
  - Перевірка переходу: матриця (`null`, `none`, `unavailable`, три висновки × прийнято/ні) × ціль (`offer`, `hired`,
    інші етапи) × (є дозвіл на висновок / немає) × (окремий / масовий) × (заявка проходила `psych_check` / ні). Без
    `psych_check` порт не викликається (мок перевіряє нуль викликів).
  - Приховування: наявні кейси `PsychologyTests`/`PsychologyReviewTests` на платформному типі; еквівалентність
    `StatsService` на вигаданих рядках.
- **Інтеграційні (Testcontainers, Web під `hrm_app` + `hrm_psych`).**
  1. Заявку переведено на `psych_check` → вона в черзі; психолог створює картку → у черзі видно `assessmentId`; друга
     картка того самого виду → 409 `assessment_exists`.
  2. Сирі значення в БД: ПІБ, ідентичність, знімок, коментар, рекомендації — шифротекст; немає відкритих `applicationId`
     і `candidateId` у жодній колонці `psych` (перебір колонок зрізу 1).
  3. Права: інший психолог → метадані 200, коментар 404; головний без причини 422, з причиною 200 і `view_notes`;
     `recruiter`, `hiring_manager`, `hr_admin`, `it_admin` на `/api/v1/psych/assessments*` → 403/404. Адміністратор
     доступу додає `recruiting.psych-conclusion.read` ролі `hrbp` → 422 `permission_isolated`. Рекрутер з дозволом на
     висновок лише для іншого підрозділу (видимість заявки є через `candidate.read`) → `psychConclusion = null`;
     прийняття відповідальності з `decision.write` без висновку в області → 404.
  4. Журнал fail-closed: підмінений `PsychAccessLogger` падає → 503 `access_log_unavailable` на черзі, картці, коментарі,
     історії; у карті найму `psychConclusion.state = unavailable` без полів, решта карти 200.
  5. Карта найму: рекрутер з дозволом бачить `state = final` і `items` з обома картками (діагностика `recommended`,
     співбесіда `conditional`) і рядок `view_status` з його id та id обох карток; `hrbp` без дозволу →
     `psychConclusion = null`, жодного рядка; лише чернетка → `none`; заявка без `psych_check` → `none` без звернення до
     порту; тогл рекомендацій вимкнено → `adaptationNotes = null`; `psych.assessments` вимкнено → висновок видно далі.
  6. Перехід на `offer` з `conditional` рекрутером → 422 і рядок `transition_check` з його id і id карток (так само для
     `recommended` → 200 і рядок `transition_check`); керівник приймає відповідальність (`assessmentId`, `revision = 1`) →
     перехід 200; `amend` → нова редакція, наступний перехід `hired` → 422; прийняття зі старою редакцією → 409
     `psych_conclusion_changed`; прийняття для чернетки, ручної картки чи картки іншої заявки → 404; паралельні `amend` і
     прийняття (бар'єр у тесті) → одне з них 409.
  7. **`hr_admin` без дозволу на висновок.** Дві заявки на `psych_check`: одна з переданою `conditional`, друга з
     `recommended`. `hr_admin` переводить кожну на `offer` → обидві відповіді 403 `psych_conclusion_permission_required`,
     тіла побайтово однакові, крім `traceId`; рядків `transition_check` немає; заявка лише з чернеткою → 200. Журнал
     fail-closed для `transition_check`: підмінений `PsychAccessLogger` падає → рекрутер отримує 503
     `psych_status_unavailable`, заявка лишилася на етапі.
  8. **Масова дія й ідемпотентність.** `move_stage` на `offer` з `Idempotency-Key` для трьох заявок: без психолога,
     з переданою `conditional`, з переданою `recommended` — і окремо тим самим набором від рекрутера з дозволом та від
     `hr_admin`. Очікування: перша `ok`, дві інші `psych_single_move_required` в обох запусках, `messages` однакові.
     Збережену відповідь читаємо через `IIdempotencyStore` (повтор з тим самим ключем) і напряму: розшифровуємо
     `response_protected` через `IFieldProtector` з контекстом `IdempotencyStore.ResponseContext(id)` — в обох немає
     `conditional`, `recommended`, `not_recommended`, id карток, і тіла для двох заявок з картками однакові.
  9. Модуль розгорнуто, але недоступний (`HrmPsych` задано, ізоляцію зламано) → перехід на `offer` заявки після
     `psych_check` дає 503 `psych_status_unavailable`; заявки без `psych_check` і інші етапи — 200. Без `HrmPsych` узагалі →
     порт `null`, перехід 200.
  10. Ізоляція: після сценаріїв 5–8 у `recruit.*`, `audit.change_log`, `platform.outbox_message`, `notify.*` немає рядків з
     кодами висновків чи id карток; `accept-responsibility` з `Idempotency-Key` нічого не зберігає в
     `platform.idempotency_key`. У `psych` немає відкритих `applicationId`, `candidateId`, `vacancyId` у жодній колонці,
     зокрема в `access_log.entity_ids` черги; `responsibility_by` дорівнює id керівника (явний виняток).
  11. Ретенція: картка з `held_on` 3 роки й 1 день тому видалена, карта найму → `none`; чернетка без змін 91 день → видалена;
     рядок `purge`.
  12. `names-on-demand`: список без ПІБ, `candidate/read` автором → ім'я і `view_name`; іншим психологом → 404.
- **Архітектурні.** Посилання Psychology: Access, Notifications, Org, `Recruiting.Contracts`. На Psychology ніхто не
  посилається. `Psychology.Contracts` — лише маркер. Порт реалізує лише Psychology і приймають лише три типи Recruiting
  (перевірка по всіх модулях). З `Application.Ai` недосяжні члени порту й `GetHiringCardQuery`. `AiTasks` ↛ Recruiting.
  Поза Psychology ізольований лише `recruiting.psych-conclusion.read`.
  Жоден `/api/v1/psych` не має `WithIdempotency`. Усі нові ендпоінти мають дозвіл і тогл. Нові поля з текстом — `[Sensitive]`.
- **Наскрізно (API).** `PsychSlice2EndToEnd`: вакансія → заявка → `psych_check` → черга психолога → картка `conditional`
  з коментарем → передача → рекрутер бачить висновок → перехід на `offer` 422 → керівник приймає відповідальність → офер →
  журнал психолога показує `view_status` і `transition_check` рекрутера та `accept_responsibility` керівника.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Три заявки на `psych_check`, для однієї є чернетка | психолог відкриває чергу | три рядки, в одного `assessmentId` і `status = draft`; головна: `awaiting = 2`; рядок `list` (`assessment_queue`) лише з id чернетки |
| 2 | Картка `draft` з висновком `not_recommended` без коментаря | `finalize` | 422 `comment_required` |
| 3 | Передана картка `recommended` | рекрутер відкриває карту найму | `psychConclusion: {state: final, items: [{conclusion: recommended, revision: 1, …}]}`; рядок `view_status` у журналі психолога |
| 4 | Те саме, користувач `hrbp` | карта найму | `psychConclusion = null`; рядка в журналі немає |
| 5 | Висновок `conditional`, відповідальність не прийнята | рекрутер переводить на `offer` | 422 `psych_responsibility_required`; рядок `transition_check` з його id |
| 6 | Керівник прийняв відповідальність за редакцією 1, психолог зробив `amend` | перехід на `hired` | 422; прийняття з `revision: 1` → 409 `psych_conclusion_changed` |
| 7 | Дві заявки з переданими `conditional` і `recommended` | `hr_admin` переводить кожну на `offer` | обидві 403 `psych_conclusion_permission_required`, однакові тіла; рядків `transition_check` немає |
| 8 | Заявка з двома переданими картками: `recommended` і `conditional` без прийняття | рекрутер переводить на `offer`; карта найму | 422; у карті обидві картки в `items` |
| 9 | Ті самі заявки, що в п. 7, і заявка без психолога | масовий `move_stage` на `offer` (рекрутер чи `hr_admin`) | без психолога — `ok`; дві інші — `items[].code = psych_single_move_required`; збережена (розшифрована) відповідь ідемпотентності не містить кодів висновку й однакова для обох |
| 10 | Психологія розгорнута, але недоступна | перехід на `offer` заявки після `psych_check` | 503 `psych_status_unavailable`; заявки без `psych_check` і переходи на інші етапи працюють |
| 11 | Журнал доступу недоступний | рекрутер відкриває карту | карта 200, `psychConclusion.state = unavailable` без висновку |
| 12 | Тогл `psych.assessments` вимкнено, є передана `conditional` без прийняття | карта найму й перехід на `offer` | висновок видно, перехід 422; `/assessments*` → 404 |
| 13 | Будь-які сценарії вище | перевірка `recruit`, `audit.change_log`, `platform.*` (зокрема розшифровані відповіді ідемпотентності), `notify.*` | слідів висновку немає |
| 14 | Картка з `held_on` понад 3 роки | нічна ретенція | картку видалено, карта найму → `none`, рядок `purge` |
| 15 | Фікстура `PsychStatsEquivalenceFixture` (вигадані рядки консультацій за три періоди з однією клітинкою нижче порогу; JSON-знімок відповіді до переходу зберігається в тестовому проєкті) | `GET /psych/stats` після переходу на `SmallCellSuppression` | відповідь побайтово дорівнює знімку |

## Ризики й відкриті питання

Питання винесено в [спільний список](../../../open-questions.md#психологічна-підтримка-зріз-2) (Q-195–Q-203). Пов'язані
наявні: Q-40 (що бачать рекрутер і керівник), Q-43 (колеги-психологи), Q-44 (згода), Q-45 (ретенція), Q-115 (імена за
запитом).

1. **Q-195.** Хто бачить висновок у карті найму: лише `recruiter` і `hiring_manager` чи ще `hrbp`, `security`? Чи
   обмежувати керівника його вакансіями понад наявну видимість?
2. **Q-196.** «Умовно рекомендовано»: хто приймає відповідальність (зараз будь-хто з `recruiting.decision.write` і
   `recruiting.psych-conclusion.read` в області заявки, бо прив'язки «вакансія ↔ керівник» немає), чи блокувати офер без
   прийняття; чи блокувати `not_recommended`; що повідомляти кандидату. Діагностика й співбесіда однієї заявки
   показуються обидві, блокує будь-яка `conditional` без прийняття.
3. **Q-197.** Згода кандидата на психодіагностику й на передачу висновку рекрутеру та керівнику: письмова чи усна, хто
   фіксує, текст і версія.
4. **Q-198.** Ретенція висновків кандидатів: 3 роки від діагностики для всіх чи коротше для неприйнятих; видалення чи
   знеособлення; чи потрібна команда «забути кандидата» на запит.
5. **Q-199.** Чи бачать усі психологи служби картки кандидатів колег і кандидатів усіх підприємств, і чи діють «імена
   за запитом» для кандидатів.
6. **Q-200.** Чи ведуть психодіагностику кандидатів поза воронкою HRM (ручні картки) і чи рахувати їх у звітах зрізу 4.
7. **Q-201.** Зміна переданого висновку: чи дозволена взагалі, кому, і чи повідомляти рекрутера й керівника (зараз
   — ні, лише «змінено» й нова редакція в карті).
8. **Q-202.** Чи потрібне повідомлення психологам про нового кандидата на етапі «Перевірка психолога» і яким каналом.
9. **Q-203.** `amend` на `conditional` після того, як заявка вже на `offer` чи `hired`: чи повідомляти рекрутера й
   керівника, чи вимагати прийняття відповідальності заднім числом. Зараз — ні: нова редакція видна в карті найму.

- **Ризик розміру PR 1.** Якщо він перевищить день, перенесення на `SmallCellSuppression` іде окремим PR першим: воно не
  залежить від решти.
- **Ризик залежності карти найму від Psychology.** Пом'якшено станом `unavailable`, 503 лише на двох цільових етапах і
  лише для заявок, що проходили `psych_check`, та `null` у середовищах без `HrmPsych`.
- **Ризик для масових переходів.** Заявки з переданою карткою на `offer`/`hired` масово не переводяться
  (`psych_single_move_required`). Обсяг таких наймів малий (офер і найм — поштучні рішення), тож це прийнятно.

## Зміни після рев'ю дизайну

2026-12-11, незалежне рев'ю дизайну; рішення лідів команди внесено в розділи вище й в ADR-0024.

1. **Перевірка переходу без витоку «умовно» (B1).** Для заявки з переданою карткою перехід на `offer`/`hired` вимагає
   `recruiting.psych-conclusion.read` в області заявки; без нього — однаковий 403 `psych_conclusion_permission_required`
   до оцінки висновку (`hr_admin` з `recruiting.application.move` 422 не бачить). Оцінка висновку (`CheckTransition`)
   пише `transition_check` у `psych.access_log` до відповіді, fail-closed (503). ADR-0024 виправлено.
2. **Масова дія не оцінює висновок (B2).** Заявки з переданою карткою пропускаються з `psych_single_move_required`
   однаково для будь-якого висновку й дозволів, тож у збережених відповідях `platform.idempotency_key` нічого
   психологічного немає. Тест 8 розшифровує збережену відповідь.
3. **Кілька карток (B3).** Порт віддає список усіх переданих карток; відповідальність — за `(assessmentId, revision)`; блок,
   якщо хоч одна `conditional` без прийняття за поточною редакцією.
4. **Архітектурні правила по всіх модулях (M1):** реалізація лише в Psychology, споживачі — лише три типи, IL-граф від
   `Application.Ai` не досягає порту й `GetHiringCardQuery` (перевірено: `DecideShortlistHandler` викликає через
   `IDispatcher` лише `GetShortlistQuery`), `AiTasks` ↛ Recruiting.
5. **Область (M2).** Висновок у карті — за областю `recruiting.psych-conclusion.read`; прийняття — область і
   `recruiting.decision.write`, і дозволу на висновок.
6. **Ізольований дозвіл (M3).** `Isolated: true` у `RecruitingModule.Permissions`, гранти міграцією Access
   `PsychConclusionGrants`; уточнено тест `PsychologyRules` про ізольовані дозволи.
7. **Без 503 для заявок без психолога; тогли (M4).** Порт викликається лише для заявок, що проходили `psych_check`; без
   `HrmPsych` — `null`. Вимкнений `psych.assessments` не вимикає вихід уже переданих висновків і перевірку переходу.
8. **Конкурентність (M5).** Прийняття з `xmin` → 409 `psych_conclusion_changed`; вікно між перевіркою й переходом —
   прийнятий ризик; перевірка стоїть на початку `Move` до `RegisterHire`; `amend` після офера — без ретро-блоку, Q-203.
9. **Відкриті id (M6).** Журнал черги пише id карток, а не заявок; `responsibility_by` і `access_log.user_id` рекрутера —
   явний виняток у тесті колонок.
10. **Дрібне.** `id uuid` + `code bigint` з послідовності; `created_at`/`updated_at` для ретенції чернеток; `birthDate` не
    зберігається; масова дія — `items[].code`; прийняття для чернетки чи відсутньої картки — 404; нові значення словника,
    `staff_kind = recruiting`, `access_log.action` → `varchar(32)`; хто приймає — будь-хто з правом рішення в області
    (Q-196); критерій 15 названо фікстурою.

## Відхилення в реалізації PR 1

Реалізовано 2026-12-11 (гілка `feat/hrm-psych-2`). Що зроблено інакше чи докладніше, ніж у розділах вище:

| # | Дизайн | Реалізація й причина |
|---|---|---|
| 1 | Тест-еквівалентність на фікстурі `PsychStatsEquivalenceFixture`, знімок відповіді `GET /psych/stats` | Інтеграційний тест `PsychStatsEquivalenceTests`: вигадані консультації одного підприємства за 2025 рік (фіксовані id), п'ять запитів (два місяці, два квартали, рік), є приховані клітинки, прихований підперіод і додаткове приховування. Знімок `Snapshots/psych-stats-equivalence.json` знято на коді до переходу. Знімок знято на старому коді в робочому дереві, але закомічено разом із переходом в одному коміті (`8b9d364`), а не окремим першим комітом; еквівалентність алгоритмів додатково підтверджено ручним порівнянням `StatsSuppression` і `SmallCellSuppression<TRow>`. Порівнюється канонічний JSON (властивості за абеткою, масиви відсортовані): порядок рядків із БД не гарантований, а з ним і порядок ключів розрізів і рівних часток тематик. Архітектурне правило `Small_cell_suppression_lives_in_platform` поширено на Psychology: у модулі немає типів `*SmallCell*`, `*Suppression*`, `AggregateThreshold` |
| 2 | `PsychCheckCandidate(ApplicationId, …, SlaDueAt)` | Додано поле `Status` (значення `ApplicationStatuses`): `Get` повертає заявку будь-якого статусу, а створення картки має відповісти 422 `application_closed` для `rejected` і `withdrawn` |
| 3 | Черга: «поруч позначено, чи є вже картка й у якому вона стані» | Рядок черги (`PsychAssessmentQueueItemDto`) має список `assessments[]` (`id`, `code`, `activityType`, `status`): у заявки може бути дві картки (діагностика й співбесіда). Висновку в черзі немає. Рядок `list` (`assessment_queue`) пишеться завжди, навіть з порожнім `entity_ids` |
| 4 | `GET /assessments?…&cursor=` | Сторінки по 50, від пізніших (`held_on desc, id desc`), відповідь `PsychAssessmentPageDto { items, nextCursor }`; курсор — непрозорий base64 від дати й id останнього рядка. Рядок `list` — лише для непорожньої сторінки, як у списку консультацій |
| 5 | `amend` змінює висновок | Коментар після передачі не змінюється, тому `amend` на `conditional`/`not_recommended` коментар не вимагає (`comment_required` перевіряється лише при передачі). Якщо картку передали як `recommended` без коментаря, змінити висновок на «умовно» можна без коментаря. Додати коментар у `amend` — питання до Q-201 |
| 6 | Історія кандидата: рядок `list` | `entity_ids` рядка — id відкритої картки й id показаних карток (перша — відкрита): видно, з якої картки дивилися історію. Ручні картки з однаковими ПІБ (без урахування регістру й зайвих пробілів) і датою народження мають спільний `candidate_hash`; картки із заявок — за `candidateId` Recruiting. Префікси `recruiting:`/`manual:` у вході HMAC не дають цим двом видам збігтися |
| 7 | `GET /dashboard` + `assessments` | `assessments = null`, коли тогл `psych.assessments` вимкнено. `myDrafts` і `finalizedThisMonth` — власні картки психолога; `awaiting` — заявки черги (до `queue-max`) без жодної картки |
| 8 | `GET /retention/pending` + картки кандидатів | `PendingRetentionDto` отримав поля `kind` (`consultation`/`assessment`) і `code` (для картки). Для карток пишеться окремий рядок `list` з `entity_type = assessment`. Чернетки, що підуть під 90-денну ретенцію, у переліку не показуються |
| 9 | `GET /access-log` + ім'я зовнішнього читача | `AccessLogDto` отримав `userName` (лише для `staff_kind = recruiting`, ім'я з Access), ендпоінт — необов'язковий фільтр `entityType`. Психолог бачить записи про власні консультації й власні картки |
| 10 | Ознака зовнішнього актора в `PsychDbContext` (`AuditUser = recruiting`) | Не зроблено в PR 1: зовнішніх записів у `psych` ще немає, ознака потрібна лише `AcceptResponsibility` (PR 2) |
| 11 | `manualCandidate {fullName, birthDate?, enterprise, department, vacancy, recruiter?}` | Додатково необов'язковий `enterpriseId` (як у ручного клієнта консультацій) — для майбутніх агрегатів; усі текстові поля необов'язкові, до 300 символів |
| 12 | Нові поля з текстом — `[Sensitive]` | Також запити й відповіді з ПІБ і текстами (`ManualCandidateRequest`, `UpdatePsychAssessmentCommentRequest`, `AmendPsychAssessmentRequest`, `PsychAssessmentDto` тощо) і зашифровані знімки (`AssessmentIdentity`, `AssessmentSnapshot`) мають перевизначений `PrintMembers`: `ToString` не друкує значень |
| 13 | Архітектурні тести PR 1 | Додано правило `Psychology_uses_only_the_psych_check_queue_from_recruiting_contracts`: з `Recruiting.Contracts` Psychology використовує лише `IPsychCheckDirectory`, `PsychCheckCandidate`, `RecruitingStages`, `ApplicationStatuses` (перевірка посилань на типи в метаданих збірки). Правило ендпоінтів перевіряє, що всі 12 `/api/v1/psych/assessments*` мають `psych.workspace` і обидва тогли |
| 14 | LocalSeeder: дві вакансії, три заявки на `psych_check`, чернетка й передана `conditional` | `PsychCandidatesSeed`: вакансії «Комірник» і «Агроном» вигаданого «Полтавського кластера», рекрутер — «Рекрутер Тестовий», картки — від «Психолога Тестового». На тестовому стенді (`StandSeed:Vacancies`) і без ключів Psychology картки не сідяться. Тогл `psych.assessments` у Local вмикає наявний `SeedToggles` (усі тогли модулів) |
| 15 | Інтеграційні тести PR 1 | `PsychAssessmentTests` покриває сценарії 1, 2, 3 (частина про `/assessments*`), 4 (частина про чергу, картку, коментар, історію й список), 11 (без карти найму), 12 і критерії 1–2. Перевірки карти найму, переходів і ізольованого дозволу — у PR 2. Лічильник `awaiting` перевіряється як «не менше двох»: черга спільна для всіх тестів |

## Зміни після рев'ю PR 1

2026-12-11, рев'ю коду PR 1. Внесено в код, OpenAPI і тести (`PsychAssessmentTests`, `PlatformTests`):

1. **Черга й імена за запитом.** З тоглом `psych.names-on-demand` у `assessments[]` рядка черги `id` і `code` є лише для карток,
   які викликач може відкрити по імені (власні; головному — усі). Для інших — лише `activityType` і `status`, `id`/`code` = `null`:
   інакше ПІБ черги зв'язувало б кандидата з кодом картки й обходило б «імена за запитом». Рядок `list` (`assessment_queue`)
   так само пише id усіх карток черги. Тест.
2. **`PUT /assessments/{id}` — часткова зміна.** `null` в `activityType`, `heldOn`, `conclusion` лишає збережене значення; прибрати
   висновок — `clearConclusion: true` (разом із `conclusion` — 422 `validation`). Раніше пропущений `conclusion` стирав висновок.
   Тест.
3. **Створення із заявки лише після `psych_check`.** `PsychCheckCandidate` отримав `ReachedPsychCheck` (заявка зараз на етапі чи
   має перехід `ToStage = psych_check` в `recruit.stage_transition`). Інакше — 422 `application_not_in_psych_check` без даних
   заявки й без рядка `create`: психолог не може прочитати ПІБ і знімок довільної заявки Recruiting. Тест (зокрема заявка, що
   пройшла етап і пішла далі, — 201).
4. **Нижня межа `heldOn`.** Дата старша за `psych.retention.years` (від сьогодні за Києвом) — 422 `held_on_too_old` у створенні й
   `PUT`: таку картку нічна джоба видалила б одразу. Верхня межа (`held_on_in_future`) — як і була.
5. **Ретенція чернеток.** Кожна покинута чернетка видаляється окремо з перевіркою `xmin`; `DbUpdateConcurrencyException`
   (психолог саме змінив, передав чи видалив чернетку) пропускає картку, і джоба не падає без підсумкових рядків `purge`.
   Видалення лишається через відстеження EF (потрапляє в `psych.change_log`).
6. **`DELETE /assessments/{id}?version=`** — з версією (`xmin`), як інші дії; стара версія — 409 `concurrency`. Версія в query,
   бо тіло DELETE не всі клієнти передають. Тест.
7. **`amend` без змін** (той самий висновок, рекомендації не передано чи вони ті самі після розшифрування) — 422
   `nothing_changed`, без нової редакції й рядка `amend`: «порожня» редакція скасовувала б прийняту відповідальність керівника.
   Тест.
8. **`PsychCheckCandidate.ToString`** не друкує ПІБ кандидата (перевизначений `PrintMembers`, лише `ApplicationId` і `Status`).
9. **LocalSeeder.** `PsychCandidatesSeed` перевіряє картки окремо від маркера Recruiting (за `application_hash` заявок сіду): перший
   прогін без ключів Psychology чи без рядка складу служби добудовується наступним; повторний прогін нічого не дублює.
10. **Тести.** Власні заявки тестів знімаються з черги в `DisposeAsync` (`status = Withdrawn`), а перед перевіркою черги їхній
    вхід на етап зсувається на 10 років назад: черга (200 найстаріших) не залежить від заявок, накопичених іншими тестами. Нові
    тести: сторінки списку з курсором (52 картки, без пропусків і повторів, некоректний курсор — 422); у fail-closed додано
    `candidate/read` і `retention/pending`; дати в тесті ретенції — за Києвом, а не `current_date` БД.
11. **Еквівалентність статистики.** У відхиленні 1 уточнено: знімок знято на старому коді в робочому дереві, але закомічено разом
    із переходом; еквівалентність підтверджено ручним порівнянням алгоритмів.
12. **Тест повторів outbox** (`PlatformTests`) став детермінованим: кожен крок викликає `OutboxDispatcher.DispatchBatch` рівно один
    раз (наше повідомлення найстаріше, тож воно перше в пачці) замість розбору черги циклом, який міг дати другу спробу в тому
    самому кроці.

Помилки PR 1 доповнено: 422 `application_not_in_psych_check`, `held_on_too_old`, `nothing_changed`.

## Відхилення в реалізації PR 2

Реалізовано 2026-12-11 (гілка `feat/hrm-psych-2-hiring-card`, від PR 1). Що зроблено інакше чи докладніше, ніж у розділах вище:

| # | Дизайн | Реалізація й причина |
|---|---|---|
| 1 | Порт і DTO в `Recruiting.Contracts` | Додатково константи `PsychConclusionStates` (`none`/`final`/`unavailable`), `PsychConclusionCodes`, `PsychConclusionErrors` (коди 403/409/422/503, спільні для Recruiting і Psychology), `RecruitingStages.Offer` і `StageCodes.Offer`. `PsychConclusionInfo` має перевизначений `PrintMembers` (`ToString` без висновку й рекомендацій), `AdaptationNotes` — `[Sensitive]` |
| 2 | `Move` отримує режим: окремий чи масовий | Окремого параметра немає: режим — це наявність `bulkOperationId` (масова дія його завжди передає, окремий перехід — ні). Перевірка `CheckPsych` стоїть першим рядком `Move`. У масовому режимі заявка з переданою карткою дає `AppException` з кодом `psych_single_move_required` (HTTP-статус усередині 409, назовні лише `items[].code`) |
| 3 | «Заявка проходила `psych_check`» | Поточний етап `psych_check` або перехід `ToStage = psych_check` у `recruit.stage_transition`. Порт не викликається й тоді, коли реалізацій немає (`Hrm.Public`). Карта найму для заявки без `psych_check` показує `none` без звернення до порту, навіть якщо модуль недоступний |
| 4 | `null` — Psychology не розгорнуто | `PsychConclusionSource` перевіряє `ConnectionStrings:HrmPsych`; порожній рядок — `null` (`AcceptResponsibility` — 404). Задано, але `PsychAvailability` бачить проблему (ключі, ізоляція, БД), — `unavailable`. Будь-який збій інфраструктури під час читання (БД, ключі, журнал) теж дає `unavailable`; у лог — лише тип винятку й SqlState |
| 5 | `AcceptResponsibility`: рядок `accept_responsibility` | Відповідь містить усі передані картки заявки, тому тією самою транзакцією пишеться ще рядок `view_status` з id усіх показаних карток. Повтор з тією самою парою (картка, редакція) пише лише `view_status`, без нового `accept_responsibility` і без зміни полів. Конфлікт `xmin` повторюється один раз: прийняття тієї самої редакції кимось іншим стає повтором (200), нова редакція — 409 `psych_conclusion_changed` з `currentRevision` |
| 6 | Прийняття: поза областю будь-якого дозволу — 404 | Ендпоінт має два `RequirePermission` (`recruiting.decision.write`, `recruiting.psych-conclusion.read`): без дозволу взагалі — 403, як для всіх ендпоінтів. Заявка поза областю будь-якого з них — 404 `application_not_found` (той самий, що й для чужої заявки); картка відсутня, чернетка, ручна чи іншої заявки — 404 `not_found`. Тіло перевіряє валідатор (`assessmentId` не порожній, `revision > 0`) |
| 7 | Ознака зовнішнього актора (відхилення PR 1 № 10) | `PsychDbContext.ExternalActor`: порт ставить її на кожен запит, `psych.change_log.user_id = recruiting`, `assessment.updated_by` лишається `null` (тест) |
| 8 | `getPsychAssessment` показує `adaptationNotesShared` | `PsychAssessmentDto.adaptationNotesShared` = тогл `psych.assessments.adaptation-notes` увімкнено й картка із заявки (ручна картка назовні не виходить) |
| 9 | `Items` від пізнішої | Порядок `held_on desc, finalized_at desc, id desc` |
| 10 | Settings: `psych.assessments.adaptation-notes` у міграції `CandidateAssessments` | Міграція PR 1 уже застосована, тому тогл додає окрема міграція Settings `PsychAdaptationNotesToggle` (вимкнено). Гранти — міграція Access `PsychConclusionGrants` |
| 11 | Юніт-тест матриці перевірки переходу з моками | Замінено інтеграційними тестами (`PsychConclusionTests`, `PsychSlice2EndToEnd`) на реальних БД і журналі: окремий і масовий режими, з дозволом і без, `none`/`unavailable`/`null`, три висновки, прийнято/ні, заявка з `psych_check` і без, інші етапи. Юніт-тести — доменні правила відповідальності за редакцією (`PsychAssessmentResponsibilityTests`). IP у рядках журналу тест не перевіряє: у `TestServer` немає віддаленої адреси |
| 12 | Архітектурні тести PR 2 | `PsychConclusionPortRules`: реалізація лише в Psychology; споживачі (конструктор чи поле, зокрема `IEnumerable<>`; машини станів і замикання зараховуються типу, де оголошені) — рівно три типи Recruiting; у `PsychConclusionInfo` рядкові поля — лише коди й `[Sensitive] AdaptationNotes`; ендпоінт прийняття — обидва дозволи, тогл і без `WithIdempotency`. `DependencyRules`: IL-граф від `Application.Ai` не досягає членів порту й конструктора `GetHiringCardQuery` (аналіз перевірено на `GetHiringCardHandler` і ендпоінтах); `AiTasks` і його Contracts ↛ Recruiting. `PsychologyRules`: дозволені типи `Recruiting.Contracts` для Psychology доповнено портом; поза Psychology ізольований рівно `recruiting.psych-conclusion.read` |
| 13 | Ізольований дозвіл у ролях `recruiter` і `hiring_manager` (наслідок не описано) | Призначення ролі вимагає, щоб дозволи ролі були підмножиною дозволів виконавця (`role_exceeds_permissions`). Адміністратор доступу не має `recruiting.psych-conclusion.read`, тож після грантів не зміг би призначати рекрутерів і керівників (впали `AccessTests`). `AssignRoleHandler` тепер не враховує в цій перевірці ізольовані дозволи ролі: до ролі їх додає лише міграція (редактор матриці дає 422 `permission_isolated`), склад ролі рецензований. Ролі модулів (`psychologist`, `psych_lead`) і далі видає лише модуль (`role_managed_by_module`). Варто підтвердити разом із Q-195 |
| 14 | — | `PsychMiscTests`: тоглів `psych*` тепер вісім |

Помилки PR 2: 403 `psych_conclusion_permission_required`; 404 `application_not_found`, `not_found`; 409 `psych_conclusion_changed`; 422
`psych_responsibility_required`, `psych_conclusion_not_conditional`, `validation`; 503 `psych_status_unavailable`; у масовій дії —
`items[].code` `psych_single_move_required`, `psych_status_unavailable`.

## Зміни після рев'ю PR 2

2026-12-11, рев'ю коду PR 2. Внесено в код і тести (`AccessTests`, `PsychConclusionTests`, `PlatformTests`, архітектурні):

1. **Виняток із перевірки «підмножини» — лише явний.** Відхилення PR 2 № 13 звільняло від перевірки всі ізольовані дозволи ролі,
   зокрема `psych.*`. Тепер — лише дозволи з позначкою `Permission.GrantedWithRole`; її ставить тільки Recruiting для
   `recruiting.psych-conclusion.read` (архітектурний тест `PsychologyRules`: позначка рівно в цього дозволу). Роль, яку видає
   адміністратор, але з ізольованим `psych.*`, як і раніше дає 403 `role_exceeds_permissions` (тест на тимчасовій ролі з
   `psych.workspace`, роль видаляється у `finally`); `hr_admin` призначає `recruiter`. Наслідок записано в «Права й ролі» і в Q-195:
   `hr_admin` фактично керує доступом до висновку через призначення `recruiter` і `hiring_manager` (для `hiring_manager` — коли має
   решту його дозволів).
2. **AI ↛ прийняття й переміщення.** У `DependencyRules` до заборонених цілей IL-графа від `Application.Ai` додано конструктори
   `AcceptPsychConclusionResponsibilityCommand` і `MoveApplicationCommand`. Зараз їх створюють лише ендпоінти Recruiting; AI-шляхів
   немає.
3. **Журнал перед відмовою.** 422 `psych_conclusion_not_conditional` і 409 `psych_conclusion_changed` розкривають висновок чи
   редакцію картки, тому перед відмовою рядок `view_status` (id картки) зберігається окремим комітом через `PsychAccessLogger.Write`
   (fail-closed: збій журналу — 503 замість відмови). Так само для 409 після вичерпаних повторів конфлікту `xmin`. Тест: рядок є після
   422 і після 409.
4. **Збої в `AcceptResponsibility`.** Інфраструктурні винятки класифікує той самий `Infrastructure(ex)`, що й читання (503
   `psych_status_unavailable`). Відповідь будується після коміту (рекомендації розшифровуються лише після збереженого журналу), але
   збій побудови (тогл, розшифрування) вже не перетворює збережене прийняття на 500 чи 503: порт віддає стан `unavailable`, а
   повтор тієї самої редакції нічого не змінює.
5. **Споживачі порту.** `PsychConclusionPortRules` враховує також параметри й типи результату методів (зокрема лямбд), локальні
   змінні, виклики членів порту в IL (`DependencyRules.Callees`), generic-виклики з портом в аргументі типу (`GetService<T>`) і
   `typeof` порту (`ldtoken`). Аналіз перевірено на зразках у тесті. Реєстрація реалізації в DI (`PsychologyModule`) — дозволений виняток.
6. **Стан тестів.** Тимчасовий грант `access.role.write` ролі `it_admin` знімається у `finally`, якщо його не було до тесту; тогли
   посеред тесту — `WithToggle` з відновленням значення до тесту у `finally` (`DisposeAsync` лишається страховкою).
7. **Тест повторів outbox — причина нестабільності.** Тест порівнював `next_attempt_at` з `now()` після пачки. Наше повідомлення
   перше в пачці й отримує затримку 20 с від моменту своєї позначки, але далі в тій самій пачці (до 100 повідомлень) доставляються
   події, які лишили попередні тести, і це може тривати понад 10 с (у падінні тест тривав 15 с), тож «`now()` + 10 с» уже
   перевищувало збережений час. Фонового диспетчера в тестовому хості немає (усі класи — в одній колекції, послідовно). Тепер
   межі рахуються від годинника до й після пачки: `next_attempt_at` ∈ [до + 20 с; після + 20 с] — перевірка точніша й не
   залежить від тривалості доставки.


## Рішення F-701: відповіді психслужби без ПІБ (2026-12-12)

Джерело: беклог `design/flows/ROLE-FLOWS.md` (F-701, §3.13.3, J-7). Рамку ADR-0014 не змінено — це звуження проєкцій.

- `listPsychAssessmentQueue` (`PsychAssessmentQueueItemDto`): поля `candidateFullName` і `recruiterName` прибрано зі схеми (не маска). Рядок без картки ідентифікує умовний код `queueCode` (`PD-XXXXXXXX`): 8 hex HMAC від applicationId з окремим призначенням `BlindIndexPurposes.PsychQueueCode` (ключ домену `psych`, не префікс `application_hash`), стабільний між читачами й запитами, незворотний. `departmentName` загрублено до `enterpriseName` (підприємство, Org). Із тоглом `psych.names-on-demand` `vacancyTitle` і `enterpriseName` — `null`, як у переліку. Дати, SLA і стан карток лишаються. Ім'я рекрутера більше не читається з Access для черги.
- `applicationId` у черзі лишається: його приймає `createPsychAssessment`, і на нього вже спирається фронтова черга (PR #80). Заміна непрозорим токеном зачепила б контракт створення й #80 водночас. Обґрунтування, чому це прийнятно: id заявки — непрозорий UUID v7, психслужба не має прав Recruiting, щоб розв'язати його в ПІБ (заявку читає лише `IPsychCheckDirectory` у межах етапу `psych_check`), а в `psych.access_log` id заявок не пишуться. Токен замість id — окрема задача, якщо рев'ю безпеки її підтвердить.
- `listPsychAssessments` (`PsychAssessmentListItemDto`): `candidateFullName` прибрано; кандидата ідентифікує `code` картки. `staffName` лишається: перелік читають лише співробітники служби (дозвіл `psych.workspace` і `PsychGate`). `vacancyTitle`/`departmentName` лишаються (без тоглу `psych.names-on-demand`): у поєднанні з датою можуть звузити коло кандидатів у малому підрозділі — сумнів зафіксовано, рішення за власником BRD.
- `getPsychAssessment` і відповіді змін картки (`PsychAssessmentDto.candidate`): ПІБ і знімок (з ім'ям рекрутера) — лише автору картки й головному (те саме правило, що й `readPsychAssessmentCandidate`); колегам служби — `null`, є `code`. Із тоглом `psych.names-on-demand` — `null` усім, як і раніше. Перегляд картки й далі пишеться в `psych.access_log` до відповіді.
- Лічильники (`dashboard.assessments`) і сповіщення служби імен не містили; без змін. Ендпоінти Recruiting, карти найму й HR не змінено.
- Тест: `PsychAssessmentTests.Queue_has_no_candidate_or_recruiter_names_for_any_reader_while_recruiter_still_sees_them` (психолог, колега, головний; рядково за тестовими іменами й за відсутністю полів).

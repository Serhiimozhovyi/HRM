---
type: tdd
title: Психологія, зріз 2 — психодіагностика й співбесіди кандидатів з висновком у карті найму, відповідальність керівника за «умовно рекомендовано», агрегати психології на платформному SmallCellSuppression
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: []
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
4. **Висновок у карті найму (ADR-0005, Q-40).** `getApplication` для користувача з дозволом
   `recruiting.psych-conclusion.read` повертає `psychConclusion`: стан, код висновку, вид, дату, редакцію й прийняття
   відповідальності. Рекомендації для адаптації повертаються лише з тоглом `psych.assessments.adaptation-notes`. Кожен
   такий показ пише рядок `view_status` у `psych.access_log` до віддачі даних. Якщо журнал не записався, стан —
   `unavailable` і без полів.
5. **«Умовно рекомендовано під відповідальність керівника».** Перехід заявки з висновком `conditional` на `offer` чи
   `hired` (окремий і масовий) дає 422 `psych_responsibility_required`, доки керівник не прийме відповідальність
   за поточну редакцію (`acceptPsychConclusionResponsibility`). Прийняття Psychology записує в `psych`, у `recruit` не
   пишеться нічого.
6. **Ізоляція.** У `recruit`, `audit.change_log`, `platform.outbox_message`, `notify`, AI-задачах і ключах ідемпотентності
   немає жодного сліду висновку (тест). Psychology отримує одне нове ребро графа: `Recruiting.Contracts`.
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
  Переходи (окремий і масовий) йдуть через `ApplicationMover.Move`.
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
- **Access**: міграція з дозволом `recruiting.psych-conclusion.read`. **Settings**: міграція з тоглами й налаштуваннями.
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
  Окремий тест-еквівалентність на вигаданих рядках (усі три періоди, одна прихована клітинка) порівнює результат
  `StatsService` до і після: знімок очікувань зберігається в тесті.

### Дані (схема `psych`, міграція `CandidateAssessments`, PR 1)

Шифровані поля — `text` з шифротекстом `IFieldProtector["psych"]`, позначені `[Sensitive]`. AAD —
`psych.assessment:<id>:<поле>`.

| Таблиця / колонка | Що |
|---|---|
| `assessment.id`, `code` | id і код картки для інтерфейсу (`bigint`, послідовність `psych.assessment_code`; показується як `PD-<code>`) |
| `application_hash` | blind index `psych-application` від `applicationId`; `null` для ручної картки. Унікальний частковий індекс `(application_hash, activity_type) where application_hash is not null` |
| `candidate_hash` | blind index `psych-candidate` від `candidateId`; для ручної картки — від нормалізованого ПІБ і дати народження, якщо їх внесено, інакше `null`. Потрібен для історії кандидата між вакансіями |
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
| `responsibility_by`, `responsibility_at`, `responsibility_revision` | хто з керівників прийняв відповідальність за `conditional` і за якою редакцією; `responsibility_by` — id користувача Access (керівник, не клієнт служби) |
| `xmin` | версія для PUT і дій |

- Відкритих UserId чи `candidateId` кандидата в `psych` немає. Тест зрізу 1, що перебирає колонки, поширюється на
  `assessment` і шукає відкриті id заявки й кандидата.
- `psych.change_log` пише лише назви полів, як і раніше (`AuditValues = false`).
- Нові дії `psych.access_log` (`AccessActions`): `finalize`, `amend`, `delete`, `view_status` (зовнішній показ висновку),
  `accept_responsibility`. Наявні `list`, `view`, `view_notes` (коментар), `view_name`, `create`, `update` отримують
  `entity_type = assessment` (черга — `application`). Для зовнішніх читачів `staff_kind = recruiting`, `user_id` — id
  користувача (рекрутер чи керівник, не клієнт служби), IP пишеться.
- `PsychRoleGrants` не змінюється: нова таблиця й послідовність лежать у `psych` і отримують права за наявним
  правилом «усе в `psych` — лише власник і `hrm_psych`».

### Черга й картка (PR 1)

- **Черга.** `IPsychCheckDirectory.ListAtStage(RecruitingStages.PsychCheck, take)` повертає активні заявки на етапі
  (до `psych.assessments.queue-max`, 200, від найстаріших за `stage_entered_at`):
  `PsychCheckCandidate(ApplicationId, CandidateId, CandidateFullName, VacancyId, VacancyTitle, DepartmentId,
  DepartmentName, RecruiterId, StageEnteredAt, SlaDueAt)`. `Get(applicationId)` повертає те саме для однієї заявки
  будь-якого статусу. Дозволів Recruiting контракт не перевіряє: доступ дає `PsychGate`. Психологи служби бачать
  кандидатів усіх підприємств (припущення — підтвердити, Q-199). Psychology рахує `application_hash` для кожної заявки
  й одним запитом знаходить наявні картки. Ім'я рекрутера бере з Access. Рядок `list` з id заявок пишеться до
  відповіді (fail-closed).
- **Створення.** `{applicationId}` бере дані з `IPsychCheckDirectory.Get`: відсутня заявка дає 404, `rejected` чи
  `withdrawn` — 422 `application_closed`. Друга картка того самого виду для заявки дає 409 `assessment_exists` з
  `assessmentId`. Варіант `{manualCandidate: {fullName, birthDate?, enterprise, department, vacancy, recruiter?}}` створює
  ручну картку без `application_hash`: висновок такої картки нікуди не виходить. Обов'язкові `activityType`, `heldOn` і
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
  редакція втрачає прийняту відповідальність, бо вона прив'язана до `responsibility_revision`.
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
public sealed record PsychConclusionInfo(
    string State,                 // none | final | unavailable
    string? Conclusion,           // recommended | conditional | not_recommended
    string? ActivityType, DateOnly? HeldOn, DateTimeOffset? FinalizedAt, int? Revision, DateTimeOffset? AmendedAt,
    Guid? ResponsibilityBy, DateTimeOffset? ResponsibilityAt, bool ResponsibilityCurrent,
    string? AdaptationNotes);     // лише з тоглом psych.assessments.adaptation-notes

public interface IPsychAssessmentStatusSource
{
    Task<PsychConclusionInfo?> Get(Guid applicationId, CancellationToken ct = default);           // показ: журнал view_status
    Task<PsychConclusionInfo?> GetForTransition(Guid applicationId, CancellationToken ct = default); // перевірка: без журналу й рекомендацій
    Task<PsychConclusionInfo> AcceptResponsibility(Guid applicationId, int revision, CancellationToken ct = default);
}
```

- **`null`**, якщо вимкнено `psych` чи `psych.assessments`: тоді карта найму працює як раніше, і перевірки переходів немає.
  **`unavailable`**, якщо модуль недоступний (503-стани зрізу 1) або не записався журнал. **`none`** означає, що
  переданого висновку немає (чернетка назовні не видна).
- Якщо заявка має дві передані картки (діагностика й співбесіда), береться висновок з останньою датою `finalized_at`
  чи `amended_at`. Вид у відповіді показує, яка саме. Припущення — підтвердити, Q-196.
- **`Get`** пише `view_status` (`entity_ids = [assessmentId]`, `user_id`, IP) через `PsychAccessLogger.Write` і лише
  потім розшифровує рекомендації. Журнал пишеться лише тоді, коли є переданий висновок: відкриття карти без висновку
  психологічних даних не показує.
- **`AcceptResponsibility`**: висновок не `conditional` дає 422 `psych_conclusion_not_conditional`, редакція не поточна —
  409 `psych_conclusion_changed` з `currentRevision`. Повтор з тією самою редакцією повертає 200 і нічого не змінює
  (природна ідемпотентність, без `WithIdempotency`). Запис робиться в одній транзакції `PsychDbContext` разом із рядком
  `accept_responsibility`.
- **Recruiting, `GetHiringCardHandler`.** Новий дозвіл `recruiting.psych-conclusion.read` (ролі `recruiter`,
  `hiring_manager`, припущення — підтвердити, Q-195). Без нього порт не викликається, поле `null`. Видимість заявки
  перевіряється як раніше (`Visibility.Application`), чужа заявка дає той самий 404. `HiringCardDto` отримує
  `PsychConclusion` (`PsychConclusionDto`: усі поля порту, `ResponsibilityByName` з Access).
- **Перевірка переходу** (`ApplicationMover.Move`, отже окремий і масовий перехід): ціль `offer` чи `hired` →
  `GetForTransition`:
  - `conditional` і `!ResponsibilityCurrent` → 422 `psych_responsibility_required` (у масовій дії це код рядка);
  - `unavailable` → 503 `psych_status_unavailable`. Робимо fail-closed, бо інакше під час збою «умовно» проходить без
    керівника;
  - `not_recommended` не блокує (рішення за рекрутером і керівником, Q-196); `null`, `none` і `recommended` проходять.
- **Прийняття відповідальності:** `POST /recruiting/applications/{id}/psych-conclusion/accept-responsibility {revision}`.
  Потрібні дозволи `recruiting.decision.write` і `recruiting.psych-conclusion.read` та видимість заявки. Відповідь —
  `PsychConclusionDto`. У `recruit` нічого не пишеться, тому в `audit.change_log` теж нічого. Рішення `approve` керівник
  ухвалює окремо, як раніше.
- **Що не робимо в Recruiting:** не зберігаємо висновок, не фільтруємо за ним дошку й список, не віддаємо його в
  `ApplicationStageChanged`, листи, Reports і AI. Архітектурний тест: конструктори типів у `Application/Ai`, обробників
  подій, `RecruitingOverview` і `VacancyFacts` не приймають `IPsychAssessmentStatusSource`. Порт приймають лише
  `GetHiringCardHandler`, `ApplicationMover` і обробник прийняття відповідальності.

### Права й ролі (міграція Access, «припущення — підтвердити», Q-195)

| Дозвіл | Ролі | Примітка |
|---|---|---|
| `psych.workspace` (наявний, ізольований) | `psychologist` | черга й картки, плюс `PsychGate` |
| `psych.staff.manage` (наявний) | `psych_lead` | головний: чужі коментарі з причиною, `amend` будь-якої картки |
| `recruiting.psych-conclusion.read` (новий, Recruiting) | `recruiter`, `hiring_manager` | лише висновок у карті найму; `hrbp`, `security`, `hr_admin` не отримують |

Порядок перевірок психологічних ендпоінтів той самий: дозвіл (403) → тогл (404) → доступність (503) → `PsychGate` і
область (404).

### Тогли й налаштування (ADR-0006, міграція Settings `CandidateAssessments`)

| Ключ | Тип | За замовчуванням | Навіщо | PR |
|---|---|---|---|---|
| `psych.assessments` | тогл (потребує `psych`) | вимкнено; Local — увімкнено | Черга, картки, порт. Вимкнено: `/assessments*` 404, порт `null`, перевірки переходу немає | 1 |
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
| `GET /assessments/queue` | `listPsychAssessmentQueue` | психологи служби | `list` (`application`) |
| `POST /assessments` `{applicationId \| manualCandidate, activityType, heldOn, consent}` | `createPsychAssessment` | психологи служби (стає автором) | `create` |
| `GET /assessments?from=&to=&status=&conclusion=&activityType=&staffId=&cursor=` | `listPsychAssessments` | психологи служби | `list` |
| `GET /assessments/{id}` | `getPsychAssessment` | психологи служби; без коментаря й рекомендацій | `view` |
| `PUT /assessments/{id}` `{activityType, heldOn, conclusion?, version}` | `updatePsychAssessment` | автор, головний; лише `draft` | `update` |
| `POST /assessments/{id}/comment/read` `{reason?}` | `readPsychAssessmentComment` | автор; головний з `reason` | `view_notes` |
| `PUT /assessments/{id}/comment` `{comment?, adaptationNotes?, version}` | `updatePsychAssessmentComment` | автор, головний; лише `draft` | `update` |
| `POST /assessments/{id}/finalize` `{version}` | `finalizePsychAssessment` | автор, головний | `finalize` |
| `POST /assessments/{id}/amend` `{conclusion, adaptationNotes?, reason, version}` | `amendPsychAssessment` | автор, головний; лише `final` | `amend` з `reason` |
| `DELETE /assessments/{id}` | `deletePsychAssessment` | автор, головний; лише `draft` | `delete` |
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
`comment_required`, `reason_required`, `held_on_in_future`, `validation`; 503 `psych_unavailable`,
`psych_isolation_broken`, `access_log_unavailable`.

**PR 2 — Recruiting:**

| Метод і шлях | `operationId` | Дозвіл | Зміна |
|---|---|---|---|
| `GET /recruiting/applications/{id}` | `getApplication` | `recruiting.candidate.read` | + `psychConclusion` (`PsychConclusionDto`, `null` без `recruiting.psych-conclusion.read` чи з вимкненим тоглом) |
| `POST /recruiting/applications/{id}/psych-conclusion/accept-responsibility` `{revision}` | `acceptPsychConclusionResponsibility` | `recruiting.decision.write` + `recruiting.psych-conclusion.read` | новий; без `WithIdempotency`; 404, 409 `psych_conclusion_changed`, 422 `psych_conclusion_not_conditional`, 503 `psych_status_unavailable` |
| `POST /recruiting/applications/{id}/move` | `moveApplication` | без змін | + 422 `psych_responsibility_required`, 503 `psych_status_unavailable` для `offer`/`hired` |
| `POST /recruiting/candidates/bulk` | наявний | без змін | ті самі коди в `items[].error` |

### Безпека й персональні дані (SDR-0001)

| SDR-0001 | Як виконано |
|---|---|
| п. 1 Ролі БД | Картки в `psych` (лише `hrm_psych`). Recruiting читає висновок не своєю роллю, а через порт у тому ж процесі (`PsychDbContext`) |
| п. 2 Шифрування | ПІБ, ідентичність, знімок, коментар, рекомендації — AES-GCM ключем Psychology. Зв'язок із заявкою й кандидатом — лише HMAC (`psych-application`, `psych-candidate`) |
| п. 3 Ізоляція | Назовні виходять лише код висновку, дати, редакція, відповідальність і, за тоглом, рекомендації (ADR-0024). Копій немає, `Psychology.Contracts` порожній |
| п. 4 Логи | У логах лише id і коди. Тіла `/api/v1/psych` і `accept-responsibility` не логуються. `audit.change_log` не отримує нічого |
| п. 5 Журнал доступу | Кожен перегляд, список, зміна, передача, `amend`, видалення, показ висновку рекрутеру й керівнику та прийняття відповідальності пишуться в `psych.access_log` до даних. Психолог бачить, хто з рекрутерів дивився висновок |
| п. 6 Область | Психологи — уся служба (Q-199). Рекрутер і керівник — видимість заявки Recruiting плюс дозвіл. Чуже дає 404 |
| п. 8 Ретенція | 3 роки від `held_on`. Чернетки — 90 днів |
| п. 9 AI | Порт недоступний типам AI (тест). Psychology ↛ AiTasks |
| ADR-0005 | Керівник бачить лише висновок (і, за тоглом, рекомендації, які психолог написав для нього) |

- **Залишкові ризики:** висновок «умовно» видно рекрутеру й керівнику за дизайном. Вони можуть переказати його поза
  системою. Метадані в `psych.access_log` з відкритими id рекрутерів (не клієнтів) прийнятні. Компрометація `Hrm.Web`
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
- **Зріз 1, «Відкладено»:** порт з назвою `IPsychAssessmentStatusSource` має три методи, а не лише статус: додано
  перевірку переходу й прийняття відповідальності.
- **SDR-0001 п. 3** («`Psychology.Contracts` містить лише агрегати») не змінюється: порт лежить у `Recruiting.Contracts`.

## Розподіл на PR

Кожен PR містить `openapi/hrm.json`, тести, зелений `./build.sh verify` і запис у цьому TDD про відхилення.

**PR 1 — «Психодіагностика в службі»** (все всередині `psych`, назовні нічого не виходить).

- ADR-0024 і цей TDD (окремим комітом до коду);
- перший коміт коду: Psychology на `SmallCellSuppression` без змін поведінки й API, видалення `StatsSuppression` і
  `AggregateThreshold.Suppressed/Period`, тест-еквівалентність;
- `Recruiting.Contracts`: `RecruitingStages.PsychCheck`, `IPsychCheckDirectory` + реалізація в Recruiting (запит до
  `recruit` за етапом, без перевірки прав);
- Psychology: міграція `CandidateAssessments` (таблиця, послідовність, індекси), призначення blind index
  `psych-application` і `psych-candidate`, сервіс `AssessmentService`, черга, ендпоінти PR 1, дії журналу, лічильники
  головної, ретенція й список `pending`, `names-on-demand` для карток;
- Settings: `psych.assessments`, `psych.candidate-consent-version`, `psych.assessments.queue-max`,
  `psych.assessments.draft-retention-days`;
- архітектурні тести: дозволені посилання Psychology + `Recruiting.Contracts`; `Psychology.Contracts` — лише маркер;
  кожен `/api/v1/psych/assessments*` з дозволом і обома тоглами;
- LocalSeeder: дві вигадані вакансії, три заявки на `psych_check`, одна чернетка, одна передана `conditional`.

**PR 2 — «Висновок у карті найму»** (після PR 1).

- `Recruiting.Contracts`: `IPsychAssessmentStatusSource`, `PsychConclusionInfo`; реалізація в Psychology
  (`PsychConclusionSource`: журнал `view_status` fail-closed, тогл рекомендацій, `AcceptResponsibility`);
- Recruiting: `PsychConclusionDto` у `HiringCardDto`, ендпоінт `acceptPsychConclusionResponsibility`, перевірка в
  `ApplicationMover` (окремий і масовий перехід), коди помилок;
- Access: `recruiting.psych-conclusion.read` для `recruiter` і `hiring_manager`; Settings: `psych.assessments.adaptation-notes`;
- архітектурні тести: порт реалізує лише Psychology; порт приймають лише три типи Recruiting; `accept-responsibility`
  без `WithIdempotency`; у `PsychConclusionInfo` єдиний вільний текст — `AdaptationNotes`;
- наскрізний API-тест `PsychSlice2EndToEnd`.

## Розгортання і відкат

- **Local і CI.** Міграції лише додають (Psychology, Access, Settings). LocalSeeder вмикає тогли.
- **PredProd/Prod.** Нових ролей БД і секретів немає. Тогли вимкнені. Міграція Access видає
  `recruiting.psych-conclusion.read` ролям `recruiter` і `hiring_manager` в усіх середовищах, тож після деплою PR 2
  висновок з'являється в карті найму, щойно ввімкнено `psych.assessments`. Порядок: (1) обидва PR задеплоєні;
  (2) `psych.assessments` — після відповіді на Q-195, Q-196 і Q-197; до того психологи ведуть картки поза HRM;
  (3) `psych.assessments.adaptation-notes` — лише після Q-40.
- **Відкат.** Вимкнення `psych.assessments` дає 404 на `/assessments*`, порт повертає `null`, перевірка переходу
  зникає. Дані лишаються й ідуть під ретенцію. Відкат коду PR 2 безпечний: у `recruit` нічого не записано. Відкат PR 1
  лишає таблицю `psych.assessment` (міграції лише додають).

## Перевірка

- **Юніт.**
  - Стани картки: `draft → final → amend`; `PUT` фінальної дає 409; `comment_required` для `conditional`/`not_recommended`;
    `held_on` у майбутньому за Києвом (`FakeTimeProvider` біля опівночі) дає 422.
  - `ResponsibilityCurrent`: прийнято за редакцією 1, після `amend` → `false`; `recommended` після `amend` з
    `conditional` → перевірка проходить.
  - Вибір висновку з двох карток заявки (за пізнішою датою передачі чи зміни).
  - Перевірка переходу: матриця (`null`, `none`, `unavailable`, три висновки × прийнято/ні) × ціль (`offer`, `hired`,
    інші етапи).
  - Приховування: наявні кейси `PsychologyTests`/`PsychologyReviewTests` на платформному типі; еквівалентність
    `StatsService` на вигаданих рядках.
- **Інтеграційні (Testcontainers, Web під `hrm_app` + `hrm_psych`).**
  1. Заявку переведено на `psych_check` → вона в черзі; психолог створює картку → у черзі видно `assessmentId`; друга
     картка того самого виду → 409 `assessment_exists`.
  2. Сирі значення в БД: ПІБ, ідентичність, знімок, коментар, рекомендації — шифротекст; немає відкритих `applicationId`
     і `candidateId` у жодній колонці `psych` (перебір колонок зрізу 1).
  3. Права: інший психолог → метадані 200, коментар 404; головний без причини 422, з причиною 200 і `view_notes`;
     `recruiter`, `hiring_manager`, `hr_admin`, `it_admin` на `/api/v1/psych/assessments*` → 403/404.
  4. Журнал fail-closed: підмінений `PsychAccessLogger` падає → 503 `access_log_unavailable` на черзі, картці, коментарі,
     історії; у карті найму `psychConclusion.state = unavailable` без полів, решта карти 200.
  5. Карта найму: рекрутер з дозволом бачить `final`/`conditional` і рядок `view_status` з його id; `hrbp` без дозволу →
     `psychConclusion = null`, жодного рядка; чернетка → `none`; тогл рекомендацій вимкнено → `adaptationNotes = null`.
  6. Перехід на `offer` з `conditional` → 422; керівник приймає відповідальність (`revision = 1`) → перехід 200;
     `amend` → нова редакція, наступний перехід `hired` → 422; прийняття зі старою редакцією → 409; масовий перехід
     трьох заявок, одна з `conditional` → 2 успіхи, 1 `psych_responsibility_required`.
  7. Модуль недоступний (немає `HrmPsych`) і `psych.assessments` увімкнено в БД → перехід на `offer` дає 503
     `psych_status_unavailable`, на інші етапи — 200.
  8. Ізоляція: після сценаріїв 5–6 у `recruit.*`, `audit.change_log`, `platform.outbox_message`, `platform.idempotency_key`,
     `notify.*` немає рядків з `conclusion`, кодами висновків чи id картки; `accept-responsibility` з `Idempotency-Key`
     нічого не зберігає в `platform.idempotency_key`.
  9. Ретенція: картка з `held_on` 3 роки й 1 день тому видалена, карта найму → `none`; чернетка 91 день → видалена;
     рядок `purge`.
  10. `names-on-demand`: список без ПІБ, `candidate/read` автором → ім'я і `view_name`; іншим психологом → 404.
- **Архітектурні.** Посилання Psychology: Access, Notifications, Org, `Recruiting.Contracts`. На Psychology ніхто не
  посилається. `Psychology.Contracts` — лише маркер. Порт реалізує лише Psychology і приймають лише три типи Recruiting.
  Жоден `/api/v1/psych` не має `WithIdempotency`. Усі нові ендпоінти мають дозвіл і тогл. Нові поля з текстом — `[Sensitive]`.
- **Наскрізно (API).** `PsychSlice2EndToEnd`: вакансія → заявка → `psych_check` → черга психолога → картка `conditional`
  з коментарем → передача → рекрутер бачить висновок → перехід на `offer` 422 → керівник приймає відповідальність → офер →
  журнал психолога показує `view_status` рекрутера й `accept_responsibility` керівника.

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Три заявки на `psych_check`, для однієї є чернетка | психолог відкриває чергу | три рядки, в одного `assessmentId` і `status = draft`; головна: `awaiting = 2` |
| 2 | Картка `draft` з висновком `not_recommended` без коментаря | `finalize` | 422 `comment_required` |
| 3 | Передана картка `recommended` | рекрутер відкриває карту найму | `psychConclusion: {state: final, conclusion: recommended, revision: 1}`; рядок `view_status` у журналі психолога |
| 4 | Те саме, користувач `hrbp` | карта найму | `psychConclusion = null`; рядка в журналі немає |
| 5 | Висновок `conditional`, відповідальність не прийнята | перехід на `offer` | 422 `psych_responsibility_required` |
| 6 | Керівник прийняв відповідальність за редакцією 1, психолог зробив `amend` | перехід на `hired` | 422; прийняття з `revision: 1` → 409 `psych_conclusion_changed` |
| 7 | Психологія недоступна, `psych.assessments` увімкнено | перехід на `offer` | 503 `psych_status_unavailable`; перехід на інші етапи працює |
| 8 | Журнал доступу недоступний | рекрутер відкриває карту | карта 200, `psychConclusion.state = unavailable` без висновку |
| 9 | Тогл `psych.assessments` вимкнено | карта найму й перехід на `offer` | поля немає (`null`), перехід без перевірки; `/assessments*` → 404 |
| 10 | Будь-які сценарії вище | перевірка `recruit`, `audit.change_log`, `platform.*`, `notify.*` | слідів висновку немає |
| 11 | Картка з `held_on` понад 3 роки | нічна ретенція | картку видалено, карта найму → `none`, рядок `purge` |
| 12 | Наявні дані статистики | `GET /psych/stats` після переходу на `SmallCellSuppression` | відповідь побайтово та сама, що до переходу |

## Ризики й відкриті питання

Питання винесено в [спільний список](../../../open-questions.md#психологічна-підтримка-зріз-2) (Q-195–Q-202). Пов'язані
наявні: Q-40 (що бачать рекрутер і керівник), Q-43 (колеги-психологи), Q-44 (згода), Q-45 (ретенція), Q-115 (імена за
запитом).

1. **Q-195.** Хто бачить висновок у карті найму: лише `recruiter` і `hiring_manager` чи ще `hrbp`, `security`? Чи
   обмежувати керівника його вакансіями понад наявну видимість?
2. **Q-196.** «Умовно рекомендовано»: хто приймає відповідальність (керівник вакансії чи будь-хто з
   `recruiting.decision.write`), чи блокувати офер без прийняття; чи блокувати `not_recommended`; що повідомляти
   кандидату; як поєднувати висновки діагностики й співбесіди однієї заявки.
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

- **Ризик розміру PR 1.** Якщо він перевищить день, перенесення на `SmallCellSuppression` іде окремим PR першим: воно не
  залежить від решти.
- **Ризик залежності карти найму від Psychology.** Пом'якшено станом `unavailable` і 503 лише на двох цільових етапах.

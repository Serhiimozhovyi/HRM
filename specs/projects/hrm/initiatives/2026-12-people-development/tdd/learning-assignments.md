---
type: tdd
title: Розвиток персоналу, зріз 1 — каталог курсів, призначення й обов'язкове навчання з дедлайнами й нагадуваннями, факти проходження, порт openLMS з імпортом і заглушкою, навчання команди для керівника, погоджені запити HR на навчання
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/21]
created: 2026-12-10
updated: 2026-12-10
---

# Розвиток персоналу, зріз 1: каталог, призначення, проходження й порт openLMS — дизайн

Тикета в Jira ще немає. Коли з'явиться, файл перейменуємо на `AC-<n>-learning-assignments.md`. PRD немає. Вимоги взято
з [BRD розвитку працівників](../brd.md):

- **БВ-1**, без вебінарів і програм: працівник у HRM бачить призначені, обов'язкові й рекомендовані курси та статус
  проходження;
- **БВ-2**, групи «Призначено (обов'язкове)» і «Рекомендовано»; група «Наступний захід» з'явиться разом із заходами;
- **БВ-5**, без «завтра старт вебінару» і без Telegram: нагадування «призначено курс» і «до завершення 7 днів»;
- **БВ-6**, лише залученість команди для керівника: хто в навчанні, скільки завершено, що прострочено.

Обмеження BRD: «Інтеграція з openLMS: доступ очікується швидко; до того — ручне введення або імпорт».

Екрани взято з прототипу ініціативи: 01 «Моє навчання» і частково 03 (плитки залученості). Екрани адміністратора
навчання й команди керівника — «припущення — підтвердити».

Зріз також закриває борг [TDD запитів керівника до HR](../../2026-12-manager-cabinet/tdd/manager-requests.md):

> «Модуль Development. Тоді він підпишеться на `hr-requests.approved` за видами `training`, `reserve`, `mentor`».

Події `hr-requests.approved` у коді немає. Зріз додає вужчу подію лише для навчання (див. «Погоджені запити HR на
навчання»). Резерв і наставник лишаються ручними.

Рішення, на які спираємося:

- ADR-0005, ADR-0006, ADR-0009, ADR-0010, ADR-0011, ADR-0015, ADR-0016, [SDR-0001](../../../sdr/0001-sensitive-data-protection.md);
- новий [ADR-0018](../../../adr/0018-lms-port-in-development.md): порт `ILmsGateway` і розподіл даних між HRM та
  openLMS.

Власник продукту 2026-12-10: «розробляй на моках, питання виписуй окремо». Доступу до openLMS немає. Курси й
проходження приходять з файлу, який завантажує адміністратор навчання, або з детермінованої заглушки з вигаданими
даними (лише Local, CI, Testing). Справжніх даних у репозиторії, тестах і сідах немає.

## Мета і критерій успіху

1. **Каталог.** Адміністратор навчання бачить каталог курсів. Курси LMS (`source = lms:<код>`) приходять імпортом файлу,
   заглушкою або, пізніше, з openLMS; їхні поля лише для читання. Курси HRM (`source = hrm`: зовнішнє навчання, очні
   тренінги) він створює, редагує й архівує сам. Кожен курс має напрям (Hard Skills, Soft Skills, охорона праці,
   екологія, якість, інше — БВ-7), формат, тривалість у годинах і посилання на курс у LMS.
2. **Призначення.** Адміністратор призначає курс як обов'язковий чи рекомендований:
   - одному працівнику;
   - масово: піддерево підрозділу, за потреби з фільтром посад.

   Перед підтвердженням він бачить, скільки людей отримають курс і скількох буде пропущено, бо курс уже призначено.
   Дедлайн задається датою або «N днів від призначення». Керівник і HRBP можуть рекомендувати курс працівникам своєї
   області. Обов'язкові курси призначає лише адміністратор (Q-100). Призначення поза областю API не приймає: 404.
3. **Моє навчання (БВ-1, БВ-2).** Працівник на `/me/learning` бачить групи:
   - «Призначено (обов'язкове)»: дедлайн і статус (`призначено`, `у процесі`, `пройдено`, `прострочено`);
   - «Рекомендовано»: кнопка «Почати»;
   - «Пройдено»: дата й години.

   Кнопка «Відкрити в LMS» веде на курс. Працівник бачить лише своє, а чужого не бачить через жоден ендпоінт.
4. **Проходження.** Факт проходження приходить з LMS (файл, заглушка, пізніше API) або його вносить адміністратор вручну:
   зовнішнє навчання, очний тренінг, LMS недоступна. Проходження з LMS ручне введення не перетирає (ADR-0018). Повторний
   імпорт того самого файлу нічого не дублює.
5. **Нагадування (БВ-5).** Працівник отримує лист і повідомлення в застосунку:
   - одразу після призначення;
   - за 7 днів до дедлайну обов'язкового курсу;
   - один раз наступного дня після дедлайну.

   Кожен крок спрацьовує рівно один раз на призначення, навіть якщо джобу запустити двічі. Керівник раз на тиждень
   отримує дайджест «у команді N прострочених обов'язкових курсів» без ПІБ у листі. Telegram — після погодження бота
   (Q-13, Q-14): адаптера каналу ще немає (ADR-0009).
6. **Навчання команди (БВ-6, частково).** Керівник і HRBP на `/development/team` бачать працівників своєї області:
   призначено, у процесі, пройдено, прострочено, % завершення обов'язкових. Звідти можна перейти до картки навчання
   працівника. У кабінеті керівника з'являється плитка «Навчання команди». Чужий підрозділ — 404.
7. **Запити HR на навчання.** Погоджений запит виду `training` (PR 16) при ввімкненому тоглі `development.hr-requests`
   потрапляє адміністратору навчання у вхідні `development.request`, а не кадровику. Адміністратор:
   - обирає курс з каталогу або створює курс HRM з назвою й провайдером із запиту;
   - призначає його працівнику.

   Тоді запит HR сам стає «Виконано» з позначкою «передано в розвиток», а ініціатор отримує звичайне повідомлення
   `hr-requests.done`. Адміністратор може повернути запит кадровику на ручне виконання.
8. **Порт openLMS (ADR-0018).** Адаптери `manual` (імпорт файлу; вивантаження «очікує запису в LMS» і кнопка «Внесено в
   LMS») і `stub` працюють. Адаптер `moodle` має лише ім'я: поки його немає, `IFeatureGuard` не дає ввімкнути
   синхронізацію. Імпорт каталогу без підтвердження не архівує курсів більше за поріг. Кожен обмін пишеться в
   `develop.lms_exchange`.
9. **Тогли.** `development`, `development.hr-requests`, `development.reminders` і `development.lms-sync` за
   замовчуванням вимкнені. У Local їх вмикає LocalSeeder. Коли тогл вимкнено, ендпоінти відповідають 404, вхідних
   немає, джоби нічого не роблять.
10. Усі перевірки попередніх зрізів лишаються в силі:
    - області (чужий підрозділ — 404), `[Sensitive]`, аудит;
    - граф модулів: нові ребра записано в `ModuleGraphRules` і в RFC;
    - `./build.sh verify` і наскрізний сценарій у браузері.

## Як зараз

Код на `main` станом на 2026-12-10 (`d7e3775`, злиті PR 11–17).

- **Модуля Development немає.** RFC (розділ 2) його називає: схема `develop`, сутності «програма, призначення курсу,
  правило автопризначення, захід і відвідуваність, кадровий резерв, наступники, наставники». Розділ 5 перелічує таблиці
  `program`, `course` (копія LMS), `course_assignment`, `assignment_rule`, `event`, `attendance`, `talent_pool`,
  `successor`, `idp`. У `ModuleCatalog` (`Platform/Hrm.Platform.Web/ModuleCatalog.cs`) модуля немає. Модуля
  Integrations (`integ`) у коді теж немає.
- **Порт `ILmsGateway`** згаданий лише в RFC (розділ 6) і ADR-0011. Q-15 («чи є в openLMS API») відкрите.
- **Порти даних за зразком.**
  - `IAbsenceSource` в Org: адаптери файл, `stub` і `onec`; `AbsenceBatchApplier` з пробним запуском і підтвердженням
    масового видалення; `AbsenceAdapters.Validate`.
  - `IMilitarySource` у HR Admin: `MilitaryBatchApplier`, `military_import`, `MilitaryAdapterStartupCheck`.
  - Пороги масового видалення лежать у Settings: `org.term-delete-max-rows`, `hr-military.delete-max-rows` і
    `…-percent`.
- **Запити HR на навчання** (`Modules/HrAdmin`, PR 16).
  - Види `training`, `reserve`, `mentor` (`HrRequestTypes`). Форма навчання — `TrainingForm(Program, Provider, Format,
    DateFrom, DateTo, EstimatedCost, Goal)` (`Domain/RequestForms.cs:19`); вона шифрується цілком у `payload`.
  - Рішення видає `hradmin.request.decide-development` (`hrbp`, `hr_admin`); ролі відділу навчання немає.
  - Подія погодження — `hr-requests.decided(RequestId, TypeCode, Outcome)`. Окремої події для розвитку немає.
  - `request_type.fulfilment` має значення `manual` і `offboarding`.
  - Звільнення передається Onboarding подією `hr-requests.dismissal-approved`, а `hr-requests-sync` довершує передачу
    через порт `IDismissalCaseLookup`, який реалізує Onboarding. HR Admin перевіряє тогли іншого модуля за рядковим
    ключем (`RequestWorkflow.cs:34`). Цей шаблон беремо для навчання.
- **Onboarding.** Наставник новачка — `onboarding_case.mentor_user_id`; подія `onboarding.newcomer-started(CaseId,
  PersonId, DepartmentId, StartDate)` уже є. Автопризначення курсів адаптації в зріз не входить (див. «Не цілі»).
- **Org.**
  - `Person` має `[Sensitive] Email` і `ext_ref`.
  - `IEmployeeDirectory`: `GetCards`, `FindPersonsByExtRef`, `ListPersonRefs`.
  - `IEmploymentFacts.GetPlacements(personIds, today)` повертає основне місце роботи, керівника й активність.
  - `IOrgOverview.ListEmployees(departmentIds, …)` віддає рядки без id посади. Фільтра за посадою немає.
- **Access.**
  - Ролі: `employee`, `hiring_manager`, `hrbp`, `hr_admin`, `cnb`, `military_clerk`, `military_lead`. Ролі «адміністратор
    навчання» немає.
  - `ICurrentUser.EmployeeId` — особа Org користувача. Зв'язок здебільшого порожній (Q-33).
  - `IAccessDirectory.FindUserByEmployee`, `FindUsersByPermission`.
- **Вхідні.** Порт `IPendingActionSource` реалізують `HrAdmin, Onboarding, Processes, Recruiting`
  (`Tests/Hrm.ArchitectureTests/ModuleGraphRules.cs:187`).
- **Notifications.** Канали email і in-app, адаптера Telegram немає. Модель шаблонів чутливих доменів обмежує білий
  список ключів (`CareTemplateCodes.AllowedModelKeys`, `hr-military.*`).
- **Граф.** Ніхто, крім Onboarding і Notifications, не посилається на HrAdmin, і це закріплено тестом
  `Processes_knows_no_other_module_and_hr_admin_is_a_leaf_for_event_subscribers`.
- **Worker.** `RecurringJobsRegistrar` реєструє джоби з часовим поясом Києва. Кожна сутність обробляється у власному
  DI-scope, вибірки йдуть keyset-сторінками (`HrRequestJobs`, `DeadlineJobs`).

## Не цілі (відкладено)

| Що | БВ | Чому й коли |
|---|---|---|
| Правила автопризначення: прийом → адаптація, переведення → профільні курси, резерв → наступники, наставник → «Майстерність наставництва», керівник → лідерська програма | БВ-4 | **Зріз 2.** Призначення вже має `source` і `source_ref`, тож правило лише створює призначення. З тригерів у коді є тільки прийом (`onboarding.newcomer-started`). Переведення чекає `hr_event` HR Admin, резерв і наставництво — сутностей зрізу 3. Уточнення 2026-12-11: [зріз 2](rules-reserve-idp.md) визначає прийом, переведення й керівника звіркою з Org (ADR-0023); тригери резерву й наставника відкладено (Q-178). Уточнення 2026-12-22: вони лише пропонують навчання координатору ([доповнення](rules-reserve-idp.md#доповнення-2026-12-22-правила-для-резерву-й-наставників-бв-4)) |
| Заходи (вебінари, очні тренінги), запис, присутність, рейтинг, «Наступний захід», нагадування «завтра старт» | БВ-1, БВ-2, БВ-3, БВ-5 | Окремий зріз разом з модулем Calendar (RFC: «Calendar — рекрутинг, психологія, розвиток»). Таблиці `event`, `attendance` |
| Програми (набір курсів із послідовністю) | БВ-1 | Зріз 2: потрібні правилам. У зрізі 1 є лише окремі курси. Уточнення 2026-12-11: у [зрізі 2](rules-reserve-idp.md) програма — набір курсів зі строками від старту, без послідовності (Q-177) |
| Кадровий резерв, наступники, ІПР, оціночні сесії, готовність | БВ-8 | Зріз 3. Запити `reserve` і `mentor` лишаються ручними в HR Admin |
| Наставництво поза адаптацією як сутність | БВ-4, БВ-6 | Зріз 3. Наставник новачка вже є в Onboarding |
| Дашборд розвитку по підприємству: % у навчанні, середня оцінка, популярність, години, порівняння підприємств; звіт за напрямами | БВ-6, БВ-7 | Окремий зріз через `reports`. У зрізі 1 є лише навчання команди керівника й експорт списку призначень адміністратора |
| Telegram-нагадування | БВ-5 | ADR-0009: адаптера немає; погодження ботів — Q-13, працівники без пошти — Q-14 |
| Самозапис працівника на будь-який курс каталогу | БВ-1 | Працівник лише починає рекомендований йому курс. Вільний каталог — після Q-100 |
| Реальний адаптер openLMS (Moodle web services) | — | Немає доступу (Q-15, Q-99). DTO повторюють Moodle, ADR-0018 |
| Сертифікати й файли проходження зовнішнього навчання, вартість навчання, бюджет | — | Q-104. Вартість лишається в запиті HR (`EstimatedCost`) і в Development не передається |
| Мобільний застосунок | — | BRD і README: лише десктоп, на телефон — Telegram |

## Рішення

### Модуль Development

RFC уже називає модуль `Development` зі схемою `develop`, тому зріз створює його за зразком `Modules/Recruiting`
(golden module): `Hrm.Modules.Development` і `Hrm.Modules.Development.Contracts`. У `ModuleCatalog` модуль іде після
`HrAdmin` і `Onboarding`, але перед `ManagerCabinet`, бо кабінет читає його контракт.

Таблиці зрізу 1 — підмножина RFC (розділ 5): `course` і призначення. Інші з'являться пізніше.

| Дані | Модуль | Чому |
|---|---|---|
| Каталог курсів (копія LMS і власні курси HRM), призначення, проходження, нагадування, зіставлення з учнями LMS, журнал обмінів | Development | RFC, розділи 2 і 5; ADR-0018 |
| Погоджений запит на навчання (зміст форми) | HR Admin | Власник запиту (PR 16). Development отримує лише назву, провайдера, формат і дати, без мети й вартості |
| Працівник, підрозділ, посада, email і `ext_ref` для LMS | Org | Копія 1С |
| Листи й повідомлення в застосунку | Notifications (підписка на події Development) | Як в інших модулях |

**Граф (нові ребра, `ModuleGraphRules` і RFC, розділ 2):**

| Ребро | Навіщо |
|---|---|
| `Development → Org, Access, Audit, HrAdmin` | Особа, місце роботи й ключ учня; користувач за особою й кандидати на повідомлення; журнал доступу; запит HR на навчання (`IHrTrainingRequests`) і подія `hr-requests.training-approved` |
| `Notifications → Development` | Підписка на події призначень і `ILearningNoticeDirectory` |
| `ManagerCabinet → Development` | Плитка «Навчання команди» (`ILearningOverview`) |

- HrAdmin на Development не посилається. Готовність Development перевіряється рядковими ключами тоглів, а наявність
  призначення за запитом — портом `ITrainingIntakeLookup` у `HrAdmin.Contracts`, який реалізує Development. Це той
  самий шаблон, що `IDismissalCaseLookup`. Циклів немає.
- Тест `…hr_admin_is_a_leaf_for_event_subscribers` отримує `Development` у списку дозволених споживачів HrAdmin.
- Development не посилається на Onboarding, Recruiting, Psychology, AiTasks, CandidatePortal, Processes, Files і
  ManagerCabinet.

### Порт openLMS (ADR-0018)

Внутрішній `ILmsGateway` живе в `Development/Application/Lms/`, контракт записано в ADR-0018. Адаптер обирає
`Development:Lms:Adapter`.

| Адаптер | Курси | Проходження | Запис на курс | Де |
|---|---|---|---|---|
| `manual` (за замовчуванням) | імпорт файлу | імпорт файлу | вивантаження `.xlsx` «очікує запису» + «Внесено в LMS» | усюди |
| `stub` | 12 вигаданих курсів | детерміновані проходження для осіб джерела | «записує» без мережі; `Development:Lms:StubFailures` імітує збої | Local, CI, Testing з `Development:Lms:AllowStub=true` |
| `moodle` | `core_course_get_courses` (припущення) | статуси проходження курсу (припущення) | `enrol_manual_enrol_users` (припущення) | лише ім'я; не реалізовано (Q-99) |

`LmsAdapterStartupCheck` не дає хосту стартувати із `stub` поза Local, CI і Testing (логіка
`AbsenceAdapters.Validate`). `IFeatureGuard` не вмикає `development.lms-sync`, якщо адаптер — `manual`, бо синхронізувати
нічого, або `moodle`, поки його не реалізовано, або `stub` поза Local і Testing.

**Формат файлу** (`.xlsx` з аркушами `courses` і/або `completions`; або `.csv` з одним набором,
`?dataset=courses|completions`):

- `courses`: `ext_ref`, `title`, `direction` (`hard`, `soft`, `safety`, `ecology`, `quality`, `other`; порожньо —
  `other`), `format` (`online`, `classroom`, `webinar`, `external`), `hours`, `url`, `active` (`так`/`ні`). Аркуш —
  **повний знімок** джерела.
- `completions`: `course_ext_ref`, `learner` (ключ учня за `Development:Lms:UserMatch`: `ext_ref` особи Org або
  робочий email), `completed_on`, `score` (0–100, необов'язково), `hours` (необов'язково). Аркуш **додає**
  проходження й ніколи їх не видаляє.
- Напрями й формати — «припущення — підтвердити» (Q-103). Невідомі колонки ігноруються й не зберігаються.

**Застосування** — один `LmsBatchApplier`, одна транзакція, один `lms_exchange`. Обидва адаптери ведуть через нього.

- Пробний запуск (`dryRun`) рахує звіт і відкочує зміни. Запис `lms_exchange` зі статусом `dry_run` лишається: його
  пишемо поза відкоченою транзакцією.
- Курс LMS, якого немає в знімку, отримує `archived_from_source_at`. Призначення на нього не скасовуються, але нові
  створити не можна.
- Якщо таких курсів більше за поріг (`development.lms.archive-max-rows` 20 або `development.lms.archive-max-percent` 10 %
  від 10 курсів), потрібен `confirmArchive`. Без нього відповідь 409 `confirmation_required` зі звітом.
- Курс, що повернувся у знімок, оживає (`restored`).
- Помилки рядків ідуть у звіт з номером рядка й кодом, **без значень**: `course_not_found`, `learner_not_matched`,
  `learner_ambiguous`, `bad_date`, `bad_score`, `duplicate`, `bad_direction`.
- Рядок курсу з помилкою, але з кодом курсу, рахується присутнім у знімку: курс не архівується й не змінюється. Аркуш
  `courses` без жодного правильного рядка не застосовується: 400 `lms_import_no_valid_courses` до змін БД.

**Зіставлення учня** (`learner_link`):

- `idnumber` — `IEmployeeDirectory.FindPersonsByExtRef(source, keys)`;
- `email` — новий `IEmployeeDirectory.FindPersonsByEmail(emails)`, лише точний збіг без урахування регістру.
- Ключ, що відповідає кільком особам (той самий email у двох картках Org), бере єдину особу з активними трудовими
  відносинами. Якщо таких немає або їх кілька, рядок отримує `learner_ambiguous` і не зберігається (Q-106).

Незіставлений рядок проходження потрапляє у звіт і не зберігається. Він з'явиться, коли зіставлення стане можливим і
файл завантажать знову.

**Проходження → призначення.**

- Проходження курсу особою закриває її активне призначення на цей курс: `completed`, `completed_on`, `completion_source`.
  Джерело проходження: `import` для файлу ручного адаптера, `lms` для заглушки й справжньої LMS, `manual` для ручного
  введення.
- Проходження без призначення теж зберігається (`assignment_id = null`): воно потрібне для «Пройдено» й звіту.
- Наступне призначення того самого курсу (наприклад, щорічне з охорони праці) старе проходження не закриває. Закривають
  лише проходження з датою не раніше призначення (Q-100).

**Запис на курс.**

- Призначення на курс LMS отримує `lms_enrol_status = pending`, якщо працівник має ключ учня, і `no_learner`, якщо не
  має (немає email чи `ext_ref`).
- Курс HRM запису не потребує (`not_needed`).
- `manual`: адміністратор вивантажує `pending` (`GET /lms/pending-enrolments.xlsx`: курс, ключ учня, ПІБ, підрозділ,
  дедлайн; запис в `access_log`), вносить їх в LMS і натискає «Внесено в LMS» для вибраних або для всього
  вивантаження (`POST /lms/enrolments/mark-done {exchangeId}` або `{ids}`) — стан стає `enrolled`. Вивантаження
  запам'ятовує id призначень у `lms_exchange.assignment_ids`. «Внесено в LMS» за `exchangeId` позначає лише рядки
  файлу, а не записи, що з'явилися після вивантаження. Без `exchangeId` і `ids` відповідь 422
  `mark_done_selection_required`. Для вибору рядків є `GET /lms/pending-enrolments`: id, курс, особа, підрозділ і
  дедлайн, без ключа учня, із записом в `access_log`.
- `stub`/`moodle`: джоба `development-sync` кличе `Enrol` з `EnrolmentKey = assignment.id`. Невдала спроба повторюється
  з наростаючою паузою (5 хв → 1 год). Після `development.lms.push-alert-after` (5) спроб стан стає `failed` і з'являється
  вхідна дія `development.lms-attention`.
- Скасування призначення ставить `unenrol_pending`. Для `manual` воно потрапляє в окреме вивантаження «зняти з курсу».

### Дані (міграція `Initial`, схема `develop`)

| Таблиця | Ключове |
|---|---|
| `course` | `id`, `source` (`hrm` або `lms:<код>`), `ext_ref?` (унікальний `(source, ext_ref)`), `title` (≤ 300), `provider?` (≤ 200), `direction`, `format`, `hours numeric(6,2)?`, `url?` (лише `https://`), `description?` (≤ 2000), `default_due_days?`, `status` (`active`, `archived`), `archived_from_source_at?`, `created_from_request_id?`, `synced_at?`, `created_at`, `updated_at`, `xmin`. Індекс `(status, title)`, trigram на `title` не потрібен — `ilike` на 10³ рядків |
| `assignment` | `id`, `course_id` (FK), `person_id`, `employment_id?`, `department_id` (знімок основного місця для області; оновлює щоденна джоба), `user_id?` (знімок `FindUserByEmployee` для повідомлень), `kind` (`mandatory`, `recommended`), `source` (`manual`, `bulk`, `team`, `hr_request`; зарезервовано `rule`), `source_ref?` (id пакета, id запиту HR), `assigned_by_user_id?`, `assigned_at`, `due_on?`, `status` (`assigned`, `in_progress`, `completed`, `cancelled`), `started_at?`, `completed_on?`, `completion_source?` (`lms`, `import`, `manual`), `completion_id?`, `cancelled_at?`, `cancel_reason?` (код: `by_admin`, `employment_ended`, `course_archived`, `replaced`), `note` (`[Sensitive]`, шифр, контекст `develop.assignment:{id}:note`), `lms_enrol_status` (`not_needed`, `pending`, `enrolled`, `failed`, `no_learner`, `unenrol_pending`, `unenrolled`), `lms_attempts`, `lms_next_attempt_at?`, `lms_last_error?` (код), `created_at`, `updated_at`, `xmin`. Частковий унікальний `(course_id, person_id) where status in ('assigned','in_progress')`. Індекси `(department_id, status)`, `(person_id, status)`, `(status, due_on)`, `(lms_enrol_status, lms_next_attempt_at)` |
| `assignment_batch` | Масове призначення: `id`, `course_id`, `kind`, `due_on?`, `due_days?`, `filter jsonb` (id підрозділів, піддерево, id посад — лише id), `created`, `skipped_existing`, `skipped_inactive`, `by_user_id`, `at` |
| `completion` | `id`, `course_id`, `person_id`, `completed_on`, `score numeric(5,2)?` (`[Sensitive]`), `hours numeric(6,2)?`, `source` (`lms`, `import`, `manual`), `ext_ref?`, `exchange_id?`, `recorded_by_user_id?`, `note` (`[Sensitive]`, шифр), `lms_confirmed_at?` (ручне на курсі LMS, яке LMS підтвердила), `created_at`. Унікальний `(course_id, person_id, completed_on)` — ідемпотентність імпорту |
| `reminder_step` | `assignment_id`, `step` (`assigned`, `due_soon`, `overdue`), `status` (`sent`, `skipped_no_user`, `skipped_toggle`), `at`. Унікальний `(assignment_id, step)` |
| `learner_link` | `person_id`, `source` (`lms:<код>`), `learner_key` (`[Sensitive]`: email або `ext_ref`), `matched_by` (`email`/`idnumber`), `matched_at`. Унікальний `(source, person_id)` |
| `learning_request` | Погоджений запит HR на навчання: `id`, `hr_request_id` (унікальний), `hr_request_number`, `person_id`, `employment_id?`, `department_id`, `initiator_user_id`, `program_title`, `provider?`, `format`, `date_from?`, `date_to?`, `status` (`new`, `assigned`, `returned`), `assignment_id?`, `handled_by_user_id?`, `handled_at?`, `hr_done_at?` (HR Admin підтвердив «Виконано»), `hr_attempts`, `created_at`, `xmin` |
| `lms_exchange` | Журнал обмінів (ADR-0011): `id`, `adapter`, `source`, `kind` (`import`, `pull_courses`, `pull_completions`, `push`, `export_pending`, `export_unenrol`, `mark_enrolled`), `status` (`done`, `dry_run`, `refused`; міграція `LmsExchangeStatus`), `started_at`, `finished_at?`, `by_user_id?`, `dry_run`, `created`, `updated`, `archived`, `restored`, `rejected`, `errors jsonb` (рядок, код), `watermark?` (для `pull_completions`), `assignment_ids uuid[]?` (рядки вивантаження й «Внесено в LMS») |

- Імена й посади в `develop` не зберігаємо: екрани беруть їх з Org за `person_id` (`GetCards`).
- Назва програми з запиту HR не є персональними даними. Мета й вартість у Development не потрапляють.
- `score` — результат працівника. Він має `[Sensitive]`, тому в `audit.change_log` потрапляє лише факт зміни. Хто бачить
  оцінку — див. «Видимість».
- Статус «прострочено» не зберігається, а рахується: `status in (assigned, in_progress)` і `due_on < сьогодні за
  Києвом`. Так не буде джоби, яка перемикає статус о півночі, і розбіжності між екранами.

### Призначення

- **Одиничне** (`POST /assignments`): курс `active`, працівник з активними трудовими відносинами
  (`GetPlacements`), область адміністратора охоплює підрозділ працівника. Якщо призначення того самого курсу вже
  активне, відповідь 409 `already_assigned` з id наявного.
- **Масове** (`POST /assignments/bulk/preview` → `POST /assignments/bulk`):
  - фільтр — підрозділи з піддеревом і необов'язково посади;
  - Org повертає список новим `IEmploymentFacts.ListActiveEmployments(departmentIds, positionIds?, afterEmploymentId,
    take)`, сторінками по 500;
  - перегляд показує кількості «отримають / уже мають / неактивні» і перші 20 ПІБ;
  - понад `development.bulk-max` (2000) — 422: діліть за підрозділами;
  - конфлікт унікального індексу посеред пакета (хтось призначив той самий курс тій самій особі) не зупиняє пакет:
    сторінка перечитує наявні активні призначення й повторюється до 3 разів. Лічильники `assignment_batch`
    фіксуються завжди, навіть після збою;
  - призначення створюються одним `assignment_batch`. Сторінки йдуть окремими транзакціями, а повтор не дублює завдяки
    частковому унікальному індексу.
- **Команда** (`POST /team/recommendations`): керівник або HRBP рекомендує курс (`kind = recommended`, `source = team`)
  до 50 працівникам своєї області за раз. Обов'язкових призначень керівник не робить (Q-100).
- **Дедлайн**: дата або `due_days` від призначення, за замовчуванням `course.default_due_days`, далі
  `development.default-due-days` (30). Дата рахується за Києвом через `TimeProvider`. Для рекомендованих дедлайн
  необов'язковий.
- **«Почати»** (працівник, рекомендований курс): `in_progress`, `started_at`. Для курсу LMS — `lms_enrol_status =
  pending`. Обов'язковий курс LMS іде в запис одразу при призначенні.
- **Скасування** (адміністратор; керівник — лише свої рекомендації `team`): `cancelled`, `cancel_reason`, примітка.
  Проходження не видаляється.
- **Ручне проходження** (`POST /assignments/{id}/complete` або `POST /completions` без призначення): дата не в
  майбутньому, години, необов'язкова оцінка, примітка. Для курсу LMS — позначка `manual`, яку пізніше може підтвердити
  LMS (`lms_confirmed_at`).
- **Щоденна звірка** (`development-daily`):
  - трудові відносини закінчились → активні призначення `cancelled(employment_ended)`;
  - змінився основний підрозділ → оновлюється `department_id`, і призначення переходить в область нового керівника;
  - зник зв'язок з користувачем → оновлюється `user_id`.

### Погоджені запити HR на навчання

Шаблон передачі звільнення з PR 16, лише для виду `training`:

1. **HR Admin (міграція `TrainingFulfilment`).** У `request_type.training` поле `fulfilment` стає `development`. Коли
   запит погоджено і тогли `development` і `development.hr-requests` увімкнені (перевірка рядком, як `OffboardingOn`),
   HR Admin у тій самій транзакції пише подію `[IntegrationEvent("hr-requests.training-approved")]
   HrTrainingApproved(RequestId, DepartmentId)`. Запит лишається `approved`, а вхідна дія `hr-requests.fulfil` для
   нього не показується. Якщо тогли вимкнені, усе як зараз: кадровик виконує вручну.
2. **Development** обробляє подію ідемпотентно:
   - читає `IHrTrainingRequests.Get(requestId)` (новий контракт `HrAdmin.Contracts`): номер, суб'єкт (особа, трудові
     відносини), підрозділ, ініціатор, `Program`, `Provider`, `Format`, `DateFrom`, `DateTo`, статус;
   - створює `learning_request` (`new`) з унікальним ключем `hr_request_id`;
   - пише подію `development.request-received`.
3. **Адміністратор навчання** бачить вхідну дію `development.request` і відкриває картку з посиланням на
   `/hr-requests/{id}`. Далі він або:
   - **призначає**: обирає курс каталогу або створює курс HRM (`created_from_request_id`; назва й провайдер з запиту,
     формат `external`/`classroom`/`online`). Призначення `source = hr_request`, `kind = mandatory`, дедлайн —
     `DateTo` запиту або вручну. `learning_request` стає `assigned`;
   - **повертає кадровику**: `returned`, і запит HR знову виконується вручну.
4. **Повідомлення HR Admin.** Окремим збереженням після свого Development кличе `IHrTrainingRequests.Complete(requestId,
   assignmentId)` або `Release(requestId)`.
   - `Complete`: `approved → done`, подія історії `done` з `handedOver = development`. `done_note` не заповнюється.
     Ініціатор отримує звичайне `hr-requests.done`.
   - `Release`: подія `handover_returned`, вхідна дія `hr-requests.fulfil` знову видна кадровику.
   - Обидва виклики ідемпотентні й не змінюють запит, який уже закрито.
5. **Збої посередині.**
   - Якщо `Complete` чи `Release` не вдалися, `development-sync` повторює їх для `learning_request` без `hr_done_at`: не
     частіше ніж раз на 15 хв, до 20 разів, далі `development.lms-attention`.
   - Якщо подія не дійшла, `hr-requests-sync` через порт `ITrainingIntakeLookup.WithIntake(requestIds)` бачить
     погоджений запит без `learning_request` і надсилає подію знову: не частіше ніж раз на 30 хв, до 10 разів. Це
     дзеркало п. 2 «Змін після рев'ю» запитів HR.
   - Якщо `development.hr-requests` вимкнули, коли запит уже передано, `hr-requests-sync` повертає кадровику дію
     `hr-requests.fulfil` лише для запитів, які Development ще не обробив: запису немає, він `new` або `returned`
     (порт `ITrainingIntakeLookup.Intakes`). Запит з уже призначеним курсом лишається за Development. Його закриває
     `development-sync`, коли модуль увімкнено (Q-107).
   - `development-sync` звіряє записи `new` з HR Admin (`HrTrainingRequestInfo.HandedToDevelopment`). Запит, який
     повернули кадровику, закрили чи скасували, стає `returned` без виклику HR Admin. Призначити за ним уже не можна:
     409 `request_withdrawn`.
   - `Complete` закриває лише запит, який зараз передано в розвиток (`handover = development`). Повернутий кадровику
     запит не закривається поверх ручної роботи HR.
   - Якщо після 10 повторів події запису в Development так і немає (подія губилася або обробник пропускав запит без
     форми), `hr-requests-sync` повертає запит кадровику з подією історії `handover_failed`.
   - Запит, переданий у розвиток, не отримує подію `overdue` у `hr-requests-daily`: строк веде Development.

Запити `reserve` і `mentor` не змінюються: `fulfilment = manual` до зрізу 3.

### Видимість

| Хто | Що бачить | Як перевіряється |
|---|---|---|
| Працівник (`development.learning.self`) | Свої призначення й проходження, оцінки | `assignment.person_id = ICurrentUser.EmployeeId`. Без зв'язку з особою (Q-33) — порожній екран із поясненням «обліковий запис не пов'язано з працівником, зверніться до HR» |
| Керівник, HRBP (`development.team.read`) | Призначення й проходження працівників області: статус, дедлайн, дата, години. Оцінку — так («припущення — підтвердити», Q-102) | `IDataScope.DepartmentIds("development.team.read")` за `assignment.department_id`. Для проходжень без призначення — поточний підрозділ особи з `GetPlacements` |
| Адміністратор навчання (`development.assignment.manage`) | Усе в області, примітки | Область ролі; зазвичай «все» |
| Інший користувач | Нічого | 404, не 403 |

Список фільтрується в SQL за областю. Картка навчання працівника (`/people/{personId}`) відповідає 404, якщо підрозділ
особи поза областю й це не сам працівник.

### Ендпоінти (`/api/v1/development`, `.RequireFeature("development")`)

| Ендпоінт | Дозвіл | Що |
|---|---|---|
| `GET /me` | `development.learning.self` | Групи «Призначено (обов'язкове)», «Рекомендовано», «Пройдено»; лічильники |
| `POST /me/assignments/{id}/start` | `development.learning.self` | Почати рекомендований курс; чужий id — 404 |
| `GET /team/summary?departmentId=` | `development.team.read` | Плитки: працівників, у навчанні %, завершення обов'язкових %, прострочено |
| `GET /team?departmentId=&status=&q=&cursor=` | `development.team.read` | Рядок на працівника: призначено, у процесі, пройдено за 12 міс, прострочено; keyset `(full_name, person_id)` по сторінці Org |
| `GET /people/{personId}` | `development.team.read` / `development.assignment.manage` / сам працівник | Картка навчання працівника |
| `POST /team/recommendations` · `DELETE /team/recommendations/{assignmentId}` | `development.assign.team` | Рекомендувати курс (до 50 осіб), скасувати свою рекомендацію |
| `GET /courses?q=&direction=&source=&status=&cursor=` | `development.catalog.read` | Каталог (`catalog.read` мають усі ролі зрізу, щоб обрати курс) |
| `POST /courses` · `PUT /courses/{id}` · `POST /courses/{id}/archive\|restore` | `development.catalog.manage` | Лише курси `source = hrm`; курс LMS — 409 `course_read_only` (окрім `default_due_days` і напряму, якщо LMS його не дає) |
| `GET /assignments?courseId=&departmentId=&status=&kind=&source=&overdue=&cursor=` | `development.assignment.manage` | Список; keyset `(due_on, id)` |
| `GET /assignments/export.xlsx?…` | `development.assignment.manage` | Той самий фільтр, до 10 000 рядків; `access_log` (`learning_export`, кількість у `details`) |
| `POST /assignments` · `POST /assignments/bulk/preview` · `POST /assignments/bulk` | `development.assignment.manage` | Див. «Призначення» |
| `POST /assignments/{id}/cancel` · `/complete` · `PUT /assignments/{id}/due` | `development.assignment.manage` | `xmin`; чужа область — 404 |
| `POST /completions` | `development.completion.record` | Ручне проходження без призначення |
| `GET /requests?status=` · `GET /requests/{id}` · `POST /requests/{id}/assign` `{courseId \| newCourse, dueOn}` · `POST /requests/{id}/return` | `development.request.handle` (+ `.RequireFeature("development.hr-requests")`) | Запити HR на навчання |
| `POST /lms/import?dataset=&dryRun=&confirmArchive=` (multipart `.xlsx`/`.csv`, ≤ 10 МБ) | `development.lms.import` | Ручний адаптер; звіт без значень |
| `GET /lms/pending-enrolments.xlsx?kind=enrol\|unenrol` · `POST /lms/enrolments/mark-done` | `development.lms.import` | Ручний запис на курс; `access_log` на вивантаження |
| `GET /lms/pending-enrolments?kind=&cursor=&limit=` | `development.lms.import` | Список «очікує запису» для вибору рядків: id призначення, курс, особа, підрозділ, дедлайн; без ключа учня; `access_log` (`learning_pending_view`) |
| `GET /lms/status` · `GET /lms/exchanges?cursor=` | `development.lms.import` | Адаптер, останні обміни (зі `status`), `failed`/`no_learner` |
| `GET /positions?departmentId=` (кілька значень) | `development.assignment.manage` | Посади в підрозділах області з піддеревом: id, назва, кількість працівників. Для масового призначення за посадами без дозволу штатного розкладу Org |

Відповіді з ПІБ і оцінками мають `Cache-Control: no-store`. OpenAPI (`openapi/hrm.json`) комітимо разом з API.

### Права й ролі (міграція Access, «припущення — підтвердити», Q-100, Q-102)

| Дозвіл | Ролі | Область |
|---|---|---|
| `development.learning.self` | `employee` | Лише свої |
| `development.catalog.read` | `employee`, `hiring_manager`, `hrbp`, `hr_admin`, `learning_admin` | — (каталог без ПД) |
| `development.team.read` | `hiring_manager`, `hrbp`, `learning_admin` | Підрозділ |
| `development.assign.team` | `hiring_manager`, `hrbp` | Підрозділ; лише `recommended` |
| `development.catalog.manage` | `learning_admin` | — |
| `development.assignment.manage` | `learning_admin` | Підрозділ |
| `development.completion.record` | `learning_admin` | Підрозділ |
| `development.request.handle` | `learning_admin` | Підрозділ запиту |
| `development.lms.import` | `learning_admin` | Лише область «все» (імпорт — повний знімок каталогу) |

Нова роль `learning_admin` («Адміністратор навчання», відділ розвитку) створюється міграцією Access без користувачів.
Її видає адміністратор з `access.assignment.write` за звичайними правилами (без самопризначення, підмножина дозволів).
`hr_admin` призначень не веде: навчання — зона відділу розвитку (BRD, «Хто зацікавлений»).

### Вхідні (`IPendingActionSource`, `DevelopmentActionSource`)

| Kind | Кому | Строк | Заголовок (без ПІБ) | Посилання |
|---|---|---|---|---|
| `development.request` | `development.request.handle` в області підрозділу запиту; тогл `development.hr-requests` | `created_at` + `development.request-days` (5) | «Запит на навчання HR-000123 · <підрозділ>» | `/development/requests/{id}` |
| `development.lms-attention` | `development.lms.import` | — | «LMS: не вдалося записати N працівників» / «Запит HR не позначено виконаним» | `/development/lms` |

Працівнику й керівнику вхідних дій не додаємо: працівник бачить «Моє навчання», керівник — плитку й дайджест. Ліміт
на джерело — `manager-cabinet.inbox-max-per-source`. Тест реалізацій порту отримує список
`Development, HrAdmin, Onboarding, Processes, Recruiting`.

### Повідомлення (Notifications → Development)

Події `Development.Contracts` несуть лише id і коди:

| Подія | Шаблон | Кому | Канали |
|---|---|---|---|
| `development.assigned` (`AssignmentId`, `Kind`) | `development.assigned` | Працівник (`assignment.user_id`) | email, in-app |
| `development.due-soon` (`AssignmentId`) | `development.due-soon` | Працівник | email, in-app |
| `development.overdue` (`AssignmentId`) | `development.overdue` | Працівник | email, in-app |
| `development.team-digest` (`UserId`, `Week`) | `development.team-digest` | Керівник або HRBP з `development.team.read`, у чиїй області є прострочені обов'язкові | email, in-app |
| `development.request-received` (`LearningRequestId`, `DepartmentId`) | `development.request` | `FindUsersByPermission("development.request.handle", departmentId)` | email, in-app |
| `development.purged` (`AssignmentIds`) | — | Notifications видаляє повідомлення й листи призначень | — |

- Назву курсу, дедлайн, посилання й підрозділ Notifications бере через `ILearningNoticeDirectory.Get(assignmentId)`.
  Кількості для дайджесту — через `ILearningNoticeDirectory.TeamDigest(userId)`.
- Лист працівнику містить назву курсу, дедлайн і посилання на `/me/learning`. Лист керівнику містить лише кількості й
  посилання на `/development/team`: **без ПІБ** (SDR-0001: лист — канал витоку). Модель шаблонів `development.*`
  перевіряється білим списком ключів (`course`, `date`, `days`, `count`, `department`, `link`).
- Дедуплікація: `development:{assignmentId}:{step}`, `development:digest:{userId}:{yyyy-ww}`.
- Без `user_id` (Q-33) працівник повідомлення не отримує: крок `skipped_no_user`. На екрані адміністратора видно
  колонку «немає облікового запису», а в дайджесті керівника — «без облікового запису: N».
- З вимкненим тоглом `development.reminders` кроки `due_soon` і `overdue` не надсилаються (`skipped_toggle`), а
  `assigned` — надсилається лише з ним. Без тоглу призначення видно в HRM, але листів немає.

### Тогли й налаштування (ADR-0006)

| Тогл | Що вмикає | За замовчуванням |
|---|---|---|
| `development` | Модуль: ендпоінти, меню, «Моє навчання», команда, каталог, призначення, імпорт файлу, вхідні, джоби, плитка кабінету | вимкнено; Local — увімкнено |
| `development.hr-requests` | Передача погоджених запитів `training` з HR Admin, екран запитів, вхідна дія. Потребує `development` і `hr-requests` | вимкнено; Local — увімкнено |
| `development.reminders` | Листи й повідомлення працівникам і дайджест керівникам | вимкнено; Local — увімкнено |
| `development.lms-sync` | Джоби обміну через адаптер з конфігурації (`stub` у Local). `IFeatureGuard` — див. «Порт openLMS» | вимкнено; Local — увімкнено |

Кожен `FeatureDefinition` має тикет («—»), назву й призначення.

Settings (значення за замовчуванням дублюються міграцією Settings):

- `development.default-due-days` 30, `development.due-soon-days` 7, `development.bulk-max` 2000,
  `development.team-recommend-max` 50, `development.request-days` 5;
- `development.lms.archive-max-rows` 20, `development.lms.archive-max-percent` 10, `development.lms.push-alert-after` 5;
- ретенція — див. нижче.

Конфігурація (вибір реалізації, не Settings): `Development:Lms:Adapter` (`manual`/`stub`/`moodle`),
`Development:Lms:Source` (`openlms`), `Development:Lms:UserMatch` (`idnumber`/`email`), `Development:Lms:BaseUrl`,
`Development:Lms:AllowStub`, `Development:Lms:StubFailures` (лише Local і Testing). Секрет `Development:Lms:Token` —
лише Key Vault (`hrm--Development--Lms--Token`), у репозиторії його немає.

### Фонова робота (Worker, `RecurringJobsRegistrar`, Київ)

| Джоба | Коли | Тогл | Що |
|---|---|---|---|
| `development-daily` | 07:30 | `development` | Звірка з Org (кінець відносин, підрозділ, користувач); кроки `due_soon` і `overdue` (з `development.reminders`) і пропущені `assigned` |
| `development-sync` | кожні 15 хв | `development` | Повтор `Complete`/`Release` для запитів HR; запис і зняття з курсу через адаптер (лише з `development.lms-sync` і адаптером, що вміє `Enrol`) |
| `development-lms-pull` | щогодини, :20 | `development` + `development.lms-sync` | `ListCourses` (повний знімок, захист від архівування: при перевищенні порогу джоба нічого не архівує, пише `lms_exchange` з `confirmation_required` і показує `development.lms-attention`); `ListCompletions(since = watermark − 1 доба)` |
| `development-weekly` | понеділок 08:00 | `development` + `development.reminders` | Дайджест керівникам |
| `development-retention` | 04:30 | завжди (працює з вимкненими тоглами) | Ретенція |

Кожне призначення, запит і учень обробляються у власному DI-scope. Вибірки йдуть keyset-сторінками за `id` по 200 до
кінця. Крок нагадування захищений унікальним `(assignment_id, step)`: повтор джоби в той самий день нічого не
надсилає.

Наздоганяння: якщо до дедлайну вже менше 7 днів, крок `due_soon` надсилається один раз. Якщо дедлайн минув,
надсилається лише `overdue`, а `due_soon` записується як `skipped_late`.

«Сьогодні» рахується за Києвом через `TimeProvider`. Логи містять лише id, коди й кількості.

### Ретенція (припущення — підтвердити, Q-104)

- `assignment` і `completion` живуть, поки особа працює, і ще `development.retention-years-after-exit` (3) роки після
  кінця останніх трудових відносин. Потім видаляються разом із `reminder_step` і `learner_link`, а подія
  `development.purged` прибирає повідомлення.
- Записи з охорони праці можуть мати свій законний строк: журнали інструктажів лишаються паперовими й поза HRM (Q-104).
- Скасовані призначення без проходження видаляються через `development.cancelled-retention-days` (365).
- `lms_exchange` — через `development.exchange-retention-days` (365).
- `learning_request`: через `development.request-retention-days` (1095) після обробки.
- `course` не видаляється. Архівований курс без призначень і проходжень видаляється через 1095 днів.

### Аудит і журнал доступу

- Усі сутності пишуться в `audit.change_log` інтерцептором. `score`, `note` і `learner_key` мають `[Sensitive]`: у
  журнал іде лише факт зміни.
- `audit.access_log` (`IAccessLog`):
  - вивантаження призначень (`learning_export`) і записів «очікує запису в LMS» (`learning_pending_export`): кількість у
    `details`;
  - перегляд картки навчання іншого працівника (`learning_person`).

  Списки команди журналом доступу не пишемо. Це звичайні робочі дані керівника, як склад команди в кабінеті; оцінок у
  списку немає, лише в картці.
- Масові дії (`assignment_batch`, імпорт) мають власний запис із хто й коли.

### Фронтенд (`modules/development`)

| Екран | Хто | Що |
|---|---|---|
| «Моє навчання» (`/me/learning`) | Працівник | Шапка з ПІБ і посадою. Групи «Призначено (обов'язкове)» (картка: назва, LMS/HRM, години, «до DD.MM.YYYY», чип статусу), «Рекомендовано» («Почати»), «Пройдено». Кнопка «Відкрити в LMS». Без зв'язку з особою — пояснення. Блоку «Наступний захід» немає (заходи — окремий зріз). Позначки «нагадування в Telegram» немає |
| «Навчання команди» (`/development/team`) | Керівник, HRBP | Плитки (у навчанні %, завершення обов'язкових %, прострочено). Таблиця «Працівник / Призначено / У процесі / Пройдено за 12 міс / Прострочено». Фільтр підрозділу. Дія «Рекомендувати курс» |
| «Навчання працівника» (`/development/people/{id}`) | Керівник, HRBP, адміністратор | Призначення й проходження з датами, годинами, оцінкою, джерелом |
| «Каталог» (`/development/catalog`) | Адміністратор (керування), інші (вибір) | Таблиця з фільтрами напряму й джерела, позначка «з LMS», форма курсу HRM, архівування |
| «Призначення» (`/development/assignments`) | Адміністратор | Фільтри, вивантаження `.xlsx`, майстер масового призначення (курс → кому → дедлайн → перегляд кількостей → підтвердження), скасування, ручне проходження, зміна дедлайну |
| «Запити на навчання» (`/development/requests`) | Адміністратор | Нові з HR, картка з посиланням на запит HR, «Призначити курс» (з каталогу або новий курс HRM), «Повернути кадровику» |
| «LMS» (`/development/lms`) | Адміністратор | Адаптер і останні обміни; імпорт файлу (пробний запуск, звіт за кодами, підтвердження архівування); «Очікує запису в LMS» і «Внесено в LMS»; зразок файлу |
| Кабінет керівника | Керівник | Плитка «Навчання команди» (`ILearningOverview.GetTeamSummary(departmentIds)`) з посиланням |

Меню: «Люди → Розвиток» (команда, каталог, призначення, запити, LMS за дозволами) і «Моє навчання» в меню користувача.
Лише десктоп, тексти Transloco `uk`, дати `DD.MM.YYYY`, години `4 год`. Клієнт генеруємо з `openapi/hrm.json`.

### Безпека й персональні дані (SDR-0001)

- Дані навчання не належать до особливих категорій SDR-0001. Оцінка, примітки й ключ учня мають `[Sensitive]`, а
  примітки ще й шифруються (`IFieldProtector`, контекст `таблиця:id:поле`).
- **Назовні йдуть** лише в LMS і лише ключ учня (email або `ext_ref`) та id курсу. ПІБ, підрозділ і дедлайн в LMS не
  передаються: LMS має свої облікові записи. Токен LMS береться лише з Key Vault і не логується. Відповідь LMS у журнал
  пишеться кодом помилки, без тіла.
- **Події й `PendingAction`** не містять ПІБ, назви курсу й оцінок. Тексти листів керівнику не містять ПІБ.
- **Психологія.** Курси психологів і тренінги БСТ лишаються в Psychology (ADR-0014). Development на Psychology не
  посилається, рядків `psych` у збірці немає (тест).
- **AI.** Development на AiTasks не посилається. Рекомендації курсів агентом — окреме рішення пізніше (ADR-0007).
- **Публічний хост.** `hrm_public` доступу до `develop` не має, `PublicRoleGrants` не змінюємо.

## Розглянуті підходи

- **Навчання всередині HR Admin** (як запити). Відхилено: RFC має окремий модуль Development, а продаж частинами
  (RFC, правило 5) вимагає власного тоглу й схеми. HR Admin лишається власником запиту, Development — навчання.
- **Порт LMS у новому модулі Integrations.** Відхилено в ADR-0018: модуля немає, попередні порти живуть у
  модулі-власнику.
- **LMS — власник призначень.** Відхилено в ADR-0018: автопризначення й дедлайни мають жити в HRM.
- **Підписка на `hr-requests.decided` замість нової події.** Відхилено: Development мав би знати про тогли передачі,
  а HR Admin — чи передано запит. Окрема подія, яку HR Admin пише лише з увімкненими тоглами, повторює перевірений шлях
  звільнення й не показує той самий запит кадровику й адміністратору одночасно.
- **Автоматичне призначення курсу з запиту HR без адміністратора.** Відхилено: у формі запиту довільний текст програми,
  а не курс каталогу. Зіставлення робить людина. Автоматизація — правилами зрізу 2.
- **Зберігати статус `overdue`.** Відхилено: прострочення рахується з дедлайну й «сьогодні за Києвом». Зберігання
  потребувало б нічного перемикання й давало б розбіжність до запуску джоби.
- **Вхідні дії працівнику за обов'язковими курсами.** Відхилено: вхідні — інструмент кабінету, а працівник має «Моє
  навчання» й листи.
- **Масове призначення фоновою джобою.** Відхилено для зрізу: 2000 призначень сторінками по 500 вкладаються в запит.
  Запис у LMS і листи все одно йдуть джобами.
- **Журнал доступу на кожен список команди.** Відхилено: це не дані особливої категорії. Журнал пишемо на вивантаження
  й на картку працівника з оцінками.

## Де дизайн відходить від BRD і RFC

- **BRD, мета 3 і БВ-5.** Telegram у зрізі немає (ADR-0009, Q-13, Q-14). Працівники без пошти отримують лише
  повідомлення в застосунку, тож мета «на телефон» не досягнута.
- **БВ-2.** Групи «Наступний захід» немає: заходи — окремий зріз.
- **БВ-4.** Автопризначення немає, лише ручне й масове. Модель уже має `source = rule` (зарезервовано).
- **RFC, розділ 5.** Таблиця RFC `course_assignment` називається `assignment`. Додано `completion`, `reminder_step`,
  `learner_link`, `learning_request`, `assignment_batch`, `lms_exchange`. `program`, `assignment_rule`, `event`,
  `attendance`, `talent_pool`, `successor`, `idp` — у наступних зрізах.
- **RFC, розділи 2 і 6.** Конектор openLMS живе в Development, а не в `integ` (ADR-0018).
- **RFC, правило 1.** Нові ребра: `Development → Org, Access, Audit, HrAdmin`, `Notifications → Development`,
  `ManagerCabinet → Development`. RFC доповнюємо тим самим PR.
- **TDD запитів HR, «Не цілі».** Там було «підпишеться на `hr-requests.approved` за видами `training`, `reserve`,
  `mentor`». Робимо `hr-requests.training-approved` лише для навчання. Резерв і наставник — у зрізі 3.

## Розгортання і відкат

Local і CI. Міграції лише додають:

- **Development** `Initial` (новий модуль, після `Onboarding` у `ModuleCatalog`): схема `develop`, таблиці вище.
- **Development** `LmsExchangeStatus`: `lms_exchange.status` (за замовчуванням `done`) і `assignment_ids` (див. «Зміни
  після рев'ю»).
- **HrAdmin** `TrainingFulfilment`: `request_type.training.fulfilment = 'development'`. Константа `RequestFulfilment.Development`.
- **Access**: роль `learning_admin`, дозволи з таблиці.
- **Settings**: тогли (вимкнено) і налаштування.
- **Notifications**: шаблони `development.*`.

Контракти лише розширюються:

- `IEmployeeDirectory.FindPersonsByEmail`, `IEmploymentFacts.ListActiveEmployments`;
- `IHrTrainingRequests`, `ITrainingIntakeLookup`, подія `hr-requests.training-approved`;
- `Development.Contracts`: `ILearningOverview`, `ILearningNoticeDirectory`, події `development.*`.

`AppRoleGrants` видасть `hrm_app` права на `develop` автоматично: схема є в каталозі. Джоби реєструються завжди й на
кожному тіку перевіряють тогл.

**Сіди.**

- Зразок імпорту `samples/lms-import.xlsx` (`GENERATE_SAMPLES=1`): 12 вигаданих курсів і проходження для осіб зразка
  оргструктури.
- LocalSeeder:
  - заводить вигаданого користувача «Навчання Тестовий» (`learning_admin`, область «все»);
  - вмикає тогли й запускає заглушку LMS;
  - створює масове обов'язкове призначення «Охорона праці (вигадане)» на один підрозділ з дедлайнами 3, 10 і −2 дні,
    щоб у Local було видно всі кроки нагадувань, і один погоджений запит `training`.
- Справжніх даних немає.

**Відкат** — вимкнути `development`. Таблиці, призначення й проходження лишаються. Після ввімкнення джоби продовжать без
дублів, а пропущені кроки нагадувань наздоженуть за правилом вище. Вимкнення `development.hr-requests` повертає
необроблені запити HR кадровику (`hr-requests-sync`).

## Перевірка

- **Юніт.**
  - Розрахунок дедлайну й «прострочено» на межах Києва (23:59 / 00:01, `FakeTimeProvider`).
  - Кроки нагадувань: усі пороги, наздоганяння, повтор у той самий день, без користувача, без тоглу.
  - Переходи статусів призначення (дозволені й заборонені).
  - Валідатор рядків файлу (`courses`, `completions`): коди помилок і відсутність значень у звіті.
  - Поріг архівування (рядки, відсоток, мала база).
  - Правило «проходження закриває лише призначення з датою не пізніше проходження».
  - Детермінованість заглушки. Білий список ключів моделі `development.*`.
- **Інтеграційні (Testcontainers).**
  - Імпорт `.xlsx` і `.csv` дає однаковий результат. `dryRun` нічого не змінює. Повторний імпорт не дублює
    проходжень.
  - Знімок курсів без 30 % каталогу без `confirmArchive` → 409. З підтвердженням → курси архівовано, а призначення на
    них лишилися.
  - Незіставлений учень → `learner_not_matched` у звіті, рядка в `completion` немає.
  - Масове призначення на піддерево: кількості перегляду збігаються з результатом, повтор нічого не дублює, понад
    `bulk-max` → 422.
  - Керівник рекомендує курс працівнику свого підрозділу → 200. Чужого підрозділу → 404. Ендпоінт команди не має поля
    `kind`: призначення завжди `recommended`.
  - Працівник бачить лише свої призначення. Чужий `start` → 404. Без `EmployeeId` → порожньо.
  - `development-daily` двічі поспіль → рівно один лист і одне повідомлення в застосунку на крок. Дедлайн через 5 днів →
    лише `due_soon`; минув → лише `overdue`.
  - Звільнення в Org → `cancelled(employment_ended)`. Переведення → `department_id` нового підрозділу, і новий керівник
    бачить призначення, а старий отримує 404.
  - Запис через `stub`: `pending → enrolled`. Збої заглушки → пауза росте, після 5 → `failed` і вхідна дія.
    `manual`: вивантаження і `mark-done` → `enrolled`, є запис в `access_log`.
  - Запит HR `training` погоджено з тоглами → `learning_request`, вхідна дія адміністратора, а `hr-requests.fulfil` у
    кадровика немає. Призначення → запит HR `done`, `hr-requests.done` ініціатору. Збій `Complete` → `development-sync`
    довершує. Подія загубилась → `hr-requests-sync` надсилає знову, без дубля `learning_request`. «Повернути
    кадровику» → `hr-requests.fulfil` знову видно. Тогли вимкнено → поведінка PR 16 без змін.
  - `IFeatureGuard` не вмикає `development.lms-sync` з `manual`, з `moodle` і з `stub` у `Production`. Заглушка в
    `Production` → хост не стартує.
  - Тексти листів керівнику не містять ПІБ. Payload подій не містить назви курсу й оцінки.
  - `score` і `note` у БД: `note` — шифр `v1:`. В `audit.change_log` для них лише назва поля.
  - Тогли вимкнено → 404, порожні вхідні, джоби повертають 0.
  - Ретенція видаляє призначення й проходження через 3 роки після звільнення, `development.purged` чистить inbox і
    outbox.
- **Архітектурні.**
  - Ребра графа з таблиці. Development не посилається на Psychology, AiTasks, Onboarding, Recruiting, Processes,
    ManagerCabinet. HrAdmin, як і раніше, посилається лише на `Access, Audit, Files, Org, Processes`. Циклів немає.
  - Реалізації `IPendingActionSource`: `Development, HrAdmin, Onboarding, Processes, Recruiting`.
  - Кожен ендпоінт має дозвіл і тогл. Події мають стабільні `[IntegrationEvent]` і не мають рядкових полів, крім
    кодів.
  - `Score`, `Note`, `LearnerKey` позначені `[Sensitive]`. `Domain` без EF. Немає `ExecuteUpdate`/`ExecuteDelete`.
  - Адаптери LMS — `internal`. У збірці немає рядків `psych`.
- **Наскрізно в браузері.**
  1. «Навчання Тестовий» імпортує зразок LMS → каталог → масово призначає обов'язковий курс підрозділу з дедлайном →
     працівник бачить його в «Моєму навчанні» → імпорт проходження → статус «пройдено».
  2. Керівник рекомендує курс → працівник натискає «Почати».
  3. Керівник створює запит HR «Навчання» → HRBP погоджує → адміністратор навчання призначає курс з запиту → керівник
     бачить запит «Виконано».

## Критерії приймання

| № | Дано | Коли | Тоді |
|---|---|---|---|
| 1 | Тогл `development` вимкнено | будь-який запит до `/api/v1/development/*` | 404; вхідних `development.*` немає; джоби повертають 0 |
| 2 | Курс LMS у каталозі | адміністратор змінює назву | 409 `course_read_only` |
| 3 | Підрозділ із 40 працівниками, 5 уже мають курс | масове призначення курсу | перегляд «отримають 35, уже мають 5»; після підтвердження — 35 нових призначень, одна `assignment_batch` |
| 4 | Обов'язковий курс з дедлайном через 7 днів, у працівника є обліковий запис | `development-daily` двічі | один лист і одне повідомлення `due-soon` |
| 5 | Працівник без зв'язку з особою (Q-33) | відкриває «Моє навчання» | пояснення без даних; кроки нагадувань — `skipped_no_user` |
| 6 | Файл проходжень, завантажений двічі | імпорт | друга спроба: `created = 0`, проходжень не побільшало |
| 7 | Знімок каталогу без 40 % курсів | імпорт без `confirmArchive` | 409 `confirmation_required`, нічого не архівовано |
| 8 | Керівник підрозділу А | `GET /people/{id}` працівника підрозділу Б | 404 |
| 9 | Погоджений запит HR `training`, тогли увімкнені | адміністратор призначає курс з запиту | запит HR `done` з `handedOver = development`; ініціатор отримує `hr-requests.done` |
| 10 | Адаптер `stub` не відповідає | `development-sync` 5 разів | `lms_enrol_status = failed`, вхідна дія `development.lms-attention` |
| 11 | Середовище `Production`, адаптер `stub` | старт хоста | хост не стартує |

## Зміни після рев'ю

Рев'ю бекенду 2026-12-10 (`d883229`). Нових ADR немає: зміни лишаються в межах порту
[ADR-0018](../../../adr/0018-lms-port-in-development.md). Міграція Development `LmsExchangeStatus` додає
`lms_exchange.status` і `lms_exchange.assignment_ids uuid[]`.

Контракти змінено так:

- `ITrainingIntakeLookup.WithIntake` замінено на `Intakes`: запит → стан запису;
- `HrTrainingRequestInfo` отримав `HandedToDevelopment`, а `LearningNotice` — `IsActive`;
- у `IAccessDirectory` з'явилися пакетні методи `FindUsersByEmployees` і `FindUsersByPermission(permission,
  departmentIds)` з реалізацією за замовчуванням.

Фронтенд у цьому рев'ю не змінювався. Його команда має знати про зміни API з таблиці.

| # | Що знайшли | Що змінили |
|---|---|---|
| 1 | З вимкненим тоглом `hr-requests-sync` повертав кадровику всі передані запити, навіть ті, за якими курс уже призначено. Запис Development лишався `new`, а пізніший `Complete` чи повтор позначав «Виконано» поверх ручної роботи HR | `CompleteByDevelopment` закриває лише запит з `handover = development`, інакше нічого не змінює. З вимкненим тоглом кадровику повертаються лише запити без запису або із записом `new` чи `returned`. `development-sync` звіряє записи `new` через `IHrTrainingRequests.Get` і позначає `returned` ті, яких уже немає в розвитку. «Призначити» за таким записом дає 409 `request_withdrawn`. Тест «тогл вимкнули після передачі» |
| 2 | Рядки курсів із помилкою випадали зі знімка, і курси архівувалися як «зниклі» | Код курсу з рядка з помилкою рахується присутнім: курс не змінюється й не архівується. Аркуш без жодного правильного рядка дає 400 `lms_import_no_valid_courses` (у файлі й в `LmsBatchApplier`) |
| 3 | Зіставлення за email: коли кілька осіб мали той самий ключ, вигравала остання | Береться єдина особа з активними трудовими відносинами. Інакше рядок отримує `learner_ambiguous` і не зберігається |
| 4 | Після 10 повторів передачі або коли обробник Development пропускав запит, запит HR лишався прихованим від кадровика | Після вичерпаних повторів і паузи `ReturnHandover()`, подія історії `handover_failed`, і запит знову у вхідних кадровика (`hr-requests.fulfil`) |
| 5 | «Внесено в LMS» без `ids` позначав усі очікувані записи, разом з новішими за файл | Вивантаження записує id рядків в `lms_exchange.assignment_ids` і віддає id обміну в заголовку `X-Lms-Exchange-Id`. `mark-done` приймає `exchangeId` (з `ids` для звуження) або явні `ids`, без них — 422 `mark_done_selection_required`. Новий `GET /lms/pending-enrolments` (`listLmsPendingEnrolments`): область «все», `access_log` |
| 6 | `development-sync` штовхав записи в адаптер, що не вміє записувати | Push і цикл запису пропускаються, якщо `Capabilities.Enrol = false`. Стан запису не змінюється |
| 7 | Конфлікт 23505 посеред масового призначення обривав пакет, і лічильники `assignment_batch` не фіксувалися | Сторінка ловить конфлікт, перечитує наявні й повторюється (до 3 разів). Лічильники пакета зберігаються у `finally`. Тест із «гонкою» |
| 8 | Нагадування надсилалося й для призначення, скасованого чи пройденого до доставки події | Обробники `development.assigned`, `due-soon` і `overdue` надсилають лист лише для `assigned`/`in_progress` (`LearningNotice.IsActive`) |
| 9 | `hr-requests-daily` позначав прострочення запитам, переданим у розвиток | Запити з `handover` у вибірку прострочених не потрапляють |
| 10 | Картка навчання працівника показувала керівнику всі призначення особи, зокрема з чужого підрозділу. Параметр `withScore` не використовувався | Призначення фільтруються за `assignment.department_id` в області того, хто дивиться (команда чи адміністратор). Сам працівник бачить усі свої. `withScore` прибрано: оцінку бачать усі, кому відкрито картку (припущення Q-102) |
| 11 | Пробний запуск і відмова без підтвердження не лишали запису в журналі обмінів | `lms_exchange` пишеться поза відкоченою транзакцією зі `status = dry_run` чи `refused` (з кодом `confirmation_required` і кількістю курсів до архівування). Вхідна дія «знімок чекає підтвердження» дивиться на `status = refused`, окремий рядок журналу більше не пишеться |
| 12 | Запити в циклі: користувачі з дозволом по кожному підрозділу (дайджест), обліковий запис по кожній особі, місце роботи по кожній особі в ретенції | Пакетні `IAccessDirectory.FindUsersByPermission(permission, departmentIds)` і `FindUsersByEmployees`. Ретенція бере місця роботи сторінки одним викликом Org і обробляє лише осіб, чий строк минув |
| 13 | Тест збою `Complete` насправді не провокував збою. Тест щоденної джоби не перевіряв прострочення одразу після 00:01 за Києвом | У тесті підміняється `IHrTrainingRequests`, у якого `Complete` кидає. Тест джоби перевіряє `overdue = 1` одразу після запуску о 00:01 |
| a | Сід Migrator писав «Знімок LMS не отримано (InvalidOperationException)», і курсів заглушки після міграції не було | Причина: `RunLmsPull` брав `LmsAdmin`, а той залежить від `CursorProtector` і `IDataProtectionProvider`, яких немає в Migrator і Worker. Тож і щогодинний pull у Worker падав так само. Pull винесено в `LmsPuller` без залежностей веб-хоста. Тест запускає pull у хості Migrator |
| b | Файл ставив `completion_source = import`, а TDD казав `lms` | Рішення: файл ручного адаптера дає `import`, заглушка й справжня LMS — `lms`, ручне введення — `manual`. Код уже так працював; TDD виправлено |
| c | Адміністратор навчання не мав звідки взяти посади для масового призначення за посадами | `GET /development/positions?departmentId=` (`listLearningPositions`, `development.assignment.manage`, область і піддерево): посади з кількістю працівників через `IOrgOverview.GetStaffing`. Дозвіл `org.staffing-unit.read` не видаємо: роль не бачить штатного розкладу |

**Зміни API для фронтенду.**

| Що | Зміна |
|---|---|
| `POST /lms/enrolments/mark-done` (`markLmsEnrolmentsDone`) | Тіло `LearningMarkDoneBody` отримало `exchangeId`. Порожнє тіло тепер 422 `mark_done_selection_required` |
| `GET /lms/pending-enrolments.xlsx` | Заголовок відповіді `X-Lms-Exchange-Id` |
| `GET /lms/pending-enrolments` | Новий (`listLmsPendingEnrolments`): `LearningPendingEnrolmentPageDto { items[], nextCursor, total }` |
| `GET /positions` | Новий (`listLearningPositions`): `LearningPositionDto[] { id, name, people }` |
| `LearningExchangeDto` | Нове поле `status` (`done`, `dry_run`, `refused`); у журналі з'являються `dry_run` і `export_unenrol` |
| `POST /requests/{id}/assign` | Нова відповідь 409 `request_withdrawn` |
| `POST /lms/import` | Нові коди: 400 `lms_import_no_valid_courses`, у звіті рядків `learner_ambiguous` |
| `GET /people/{personId}` | Керівник і HRBP бачать лише призначення підрозділів своєї області |
| Історія запиту HR | Нова подія `handover_failed` |

## Ризики й відкриті питання

Для власника продукту й відділів (див. [open-questions.md](../../../open-questions.md)):

1. **Q-99.** openLMS: версія Moodle, увімкнені web services і дозволені функції, сервісний обліковий запис і токен, чи
   можна HRM записувати на курс; як зіставляти працівника з користувачем LMS (`idnumber` = код особи 1С чи email).
   Пов'язане з Q-15.
2. **Q-100.** Хто й що призначає: які курси обов'язкові й для кого, дедлайни, хто такий «адміністратор навчання», чи
   може керівник призначати обов'язкові курси, чи потрібен вільний самозапис з каталогу, чи закриває старе проходження
   нове (щорічне) призначення.
3. **Q-101.** Нагадування: пороги (одразу, за 7 днів, після дедлайну, чи повторювати), дайджест керівнику щотижня; як
   досягати працівників без пошти й облікового запису, поки немає Telegram (папір, керівник). Пов'язане з Q-13, Q-14,
   Q-33.
4. **Q-102.** Хто бачить результати: чи бачать керівник і HRBP оцінки підлеглих, чи бачить HRBP усе підприємство.
5. **Q-103.** Довідник напрямів (Hard Skills, Soft Skills, охорона праці, екологія, якість) і форматів: чи є відповідні
   категорії в openLMS і хто класифікує курси.
6. **Q-104.** Скільки зберігати призначення й проходження після звільнення (3 роки — припущення), чи є окремий строк
   для охорони праці, чи потрібні сертифікати й вартість зовнішнього навчання в HRM.
7. **Q-105.** Хто обробляє погоджені запити на навчання: відділ розвитку (так у зрізі) чи кадровик, і чи вважати запит
   HR виконаним у момент призначення курсу чи після проходження.
8. **Q-106.** Хто виправляє дублікати робочого email у картках Org і як зіставляти таких учнів LMS.
9. **Q-107.** Що робити із запитом HR, за яким курс уже призначено, якщо модуль розвитку вимкнули: закривати
   автоматично чи чекати ввімкнення.
10. Пов'язані: Q-13, Q-14, Q-15, Q-33, Q-79.

**Технічні ризики.**

- **Немає зв'язку користувача з особою (Q-33).** Без нього «Моє навчання» порожнє, а нагадування не йдуть. Це головний
  ризик цінності зрізу. Адміністратор бачить кількість таких працівників.
- **Реальний API openLMS** може не дати запису на курс чи статусів проходження. Тоді `moodle` лишиться лише для
  читання, а запис — ручним (`manual`). Контракт модуля не зміниться (ADR-0018).
- **Ключ учня.** Якщо в LMS немає ні коду особи, ні робочого email, зіставлення доведеться робити вручну. Таблиця
  `learner_link` це дозволяє, але екрана ручного зіставлення в зрізі немає.
- **Розмір PR.** Новий модуль, HR Admin, Org, Access, Settings, Notifications, кабінет і сім екранів. Ділимо на бекенд і
  фронтенд, як попередні зрізи. Якщо й цього мало, другим PR іде передача запитів HR (`development.hr-requests`), бо
  вона незалежна від решти.

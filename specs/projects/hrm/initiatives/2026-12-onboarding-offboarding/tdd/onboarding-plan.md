---
type: tdd
title: Зріз 4 — прийом і адаптація (онбординг, зріз 1) — справа новачка від «найнято» до кінця випробувального терміну, чек-листи за посадою, задачі з SLA, «Мій план», рішення керівника
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/9]
created: 2026-12-09
updated: 2026-12-09
---

# Зріз 4: прийом і адаптація — дизайн

Тикета в Jira ще немає; коли з'явиться — перейменувати на `AC-<n>-onboarding-plan.md`. PRD немає, вимоги — з
[BRD онбордингу](../brd.md): БВ-1, БВ-2, БВ-3 (без інтеграції з Service Desk), БВ-4, БВ-5, БВ-6, БВ-13; частково
БВ-7 (лише паперовий варіант анкет), БВ-10 (лише історія справи), БВ-11 (кроки 1С і DocNet — вручну). Прототип —
[assets/mockup/index.html](../assets/mockup/index.html), екрани `01-hiring-process`, `02-access`, `03-probation`.
Архітектура — [RFC](../../2026-12-platform-architecture/rfc.md), розділи 2, 6, 8, 11 (зріз 4+: «інші ініціативи»);
рішення — ADR-0001, ADR-0006, ADR-0008, ADR-0009, ADR-0010, ADR-0011; безпека —
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md).

## Мета і критерій успіху

1. **Справа новачка з'являється сама (БВ-11).** Коли рекрутер переводить заявку на `hired`, Onboarding створює
   справу прийому: підрозділ, посада, штатна одиниця, керівник (керівник штатної одиниці з обліковим записом, інакше автор заявки на підбір), наставник — порожній.
   Повторного погодження немає: факт найму в Recruiting і є погодженням. Кадровик може створити справу й вручну
   (найм поза ATS).
2. **Шаблон за посадою (БВ-3).** До справи застосовується найточніший чек-лист: «посада + підрозділ» → «посада» →
   «підрозділ» → «за замовчуванням». Пункти шаблону стають задачами справи з виконавцем (роль: ІТ, АГВ, кадровик;
   або керівник, наставник, новачок) і строком відносно дати виходу (`-5` — за 5 днів до виходу). Керівник
   змінює набір для конкретного новачка: додає, прибирає («не потрібно»), змінює строк. Видно, хто й коли виконав.
3. **Одноступеневе погодження (ADR-0011).** Пункт з позначкою «потребує погодження» (доступ до 1С, CRM) спершу
   погоджує керівник одним кроком «погоджено / відхилено»; лише потім задача з'являється у виконавця.
4. **Welcome-лист (БВ-1).** Коли кадровик вказав дату виходу, адресу й «хто зустріне», новачку на особистий email іде
   лист за шаблоном: дата й час, адреса, що взяти з собою, контакт наставника чи керівника. Кадровик бачить текст до
   відправки; автоматична відправка — за тоглом.
5. **Нагадування з SLA (БВ-2).** Виконавець отримує повідомлення в застосунку й email при призначенні, за N днів до
   строку й при простроченні; прострочене понад M днів бачить HRBP підрозділу. Строки рахуються в днях за Києвом.
6. **Випробувальний термін (БВ-4, БВ-5, БВ-6).** Від дати виходу — контрольні точки 1/3/7/30/90 днів (Settings):
   зустріч з наставником чи керівником, анкета працівника, feedback керівника, підсумкова оцінка з готовністю до
   самостійної роботи (1–5). За 14 і 3 дні до кінця строку керівник отримує нагадування й ухвалює рішення:
   «пройшов», «продовжити» (нова дата в межах ліміту) або «завершити достроково». Кадровик позначає «наказ оформлено»
   (вручну, поки немає 1С і DocNet). Жодна точка не губиться: пропущена позначається й іде HRBP.
7. **«Мій план» (БВ-13 для новачка).** Новачок після першого входу у веб-кабінет бачить свої задачі, контрольні точки,
   анкети до заповнення й контакти (керівник, наставник, кадровик). Наставник бачить своїх підопічних. Новачок без ПК
   — «паперовий режим»: анкету заповнює на папері, кадровик вносить її з позначкою «з паперу».
8. **Керівник бачить картину (БВ-13).** У картці новачка: план (виконано / усього), наставник, точки, оцінки керівника
   й працівника поруч, готовність, день N із 90.
9. Усі перевірки попередніх зрізів лишаються: області видимості, аудит, `[Sensitive]`, архітектурні тести,
   `./build.sh verify`, наскрізний сценарій у браузері.

## Як зараз

Після зрізів 0–3 (гілка `main`, перевірено 2026-12-09):

- Модулі: Platform, Audit, Settings, Access, Org, Files, Notifications, AiTasks, Recruiting, CandidatePortal
  (`src/backend/Platform/Hrm.Platform.Web/ModuleCatalog.cs:20`). Модуля Onboarding і схеми `onboard` немає; Processes
  (міст до BPMS) і Calendar теж немає.
- Recruiting публікує `ApplicationStageChanged` з `ToStage = hired`, `ManagerUserId` (автор заявки на підбір),
  `DepartmentId`, `VacancyTitle` (`Modules/Recruiting/Hrm.Modules.Recruiting.Contracts/RecruitingContracts.cs:19`).
  Сутності оферу й дати виходу немає: дата виходу в системі не зберігається ніде.
  _Оновлено 2026-12-22:_ офер уже є. Якщо кандидат його прийняв, справа одразу отримує дату виходу й кінець
  випробувального терміну з оферу (`IAcceptedOfferDirectory`), контрольні точки плануються від неї; кадровик може змінити.
  Без оферу або з датою поза дозволеним проміжком дату, як і раніше, вводить кадровик.
- `ApplicationRef` (`RecruitingContracts.cs:83`) не має штатної одиниці; вона є в `recruit.requisition.staffing_unit_id`
  (`Domain/Requisition.cs:12`). `StaffingUnitInfo` в Org (`OrgContracts.cs:5`) не має `PositionId`.
- `ICandidateContactDirectory` віддає ПІБ і email кандидата (`RecruitingContracts.cs:41`).
- Candidate Portal при наймі з перевіреною анкетою викликає `RegisterFutureEmployeeCommand` і зберігає `person_id` в
  анкеті (`Modules/CandidatePortal/.../Application/PortalServices.cs:200`); назовні цей id не віддається.
- `access.user.employee_id` є, але ніщо його не заповнює (`Modules/Access/.../Domain/AccessEntities.cs:11,32`).
  Ролі в БД: `recruiter`, `hiring_manager`, `hrbp`, `security`, `hr_admin`, `it_admin`, `employee`; ролі АГВ немає.
- In-app повідомлення й email працівникам створює Notifications, підписуючись на події модулів (ребро
  Notifications → Recruiting, `Tests/Hrm.ArchitectureTests/ModuleGraphRules.cs:12`); листи зовнішнім адресам —
  `IExternalEmailQueue` (`NotificationsContracts.cs:32`). Граф дозволяє лише цикл Notifications ↔ Recruiting.
- Щоденні джоби Worker — за Києвом (`Hosts/Hrm.Worker/RecurringJobsRegistrar.cs:15`).

## Не цілі (наступні зрізи)

| Що | БВ | Куди й коли |
|---|---|---|
| Exit-процес: заява, обхідний лист, exit interview, причина звільнення, повторний найм | БВ-8, БВ-9, БВ-12 | Зріз 2 ініціативи (offboarding) — та сама модель задач і шаблонів |
| Особова справа й передача прийому/рішення по ВТ у 1С і DocNet | БВ-10, БВ-11 | HR Admin (кадрова подія «прийом») + ADR-0008 етап 2; до того — ручні задачі кадровика |
| Заявки в Service Desk / Jira ІТ, автоматичне створення акаунтів | БВ-3 | Порт `IServiceDeskGateway`, коли відповімо на відкрите питання 2 BRD; до того ІТ закриває задачі в HRM |
| Курси адаптації, контроль проходження, статистика, виключення з автоматизації | БВ-7 | Development + `ILmsGateway` (openLMS); Onboarding публікує `onboarding.newcomer-started` |
| Багатокрокові погодження (власник системи + СБ на доступ; продовження ВТ з HRBP і наказом) | БВ-3, БВ-5 | AI BPMS через модуль Processes (`IProcessEngine`), див. «Що йде в BPMS» |
| Зустрічі в календарі й запрошення | БВ-4 | Calendar (`ICalendarProvider`, `.ics`); зараз зустріч — задача зі строком і позначка «відбулася» |
| Сторінка preboarding для майбутнього працівника за посиланням (`Hrm.Public`) | БВ-1 | Якщо замовник захоче більше за лист; документи вже збирає анкета зрізу 2 |
| Telegram-бот для новачків без ПК | БВ-7 | Порт, прив'язка й нагадування готові на заглушці (ADR-0042), бот — після погодження ІТ/СБ (ADR-0001, ADR-0009); зараз — email і паперовий режим |
| Кабінет керівника як окремий модуль, звіти по адаптації | БВ-13 | Manager Cabinet / Reports читають контракти Onboarding |
| AI (чернетка плану адаптації, підсумок feedback) | — | Не в цьому зрізі; якщо буде — лише тип у AiTasks, вимкнений тоглом, людина вирішує |
| Редактор питань анкет у UI | БВ-6 | Поки анкети — довідник міграцією (ADR-0006), правка — PR |

## Рішення

### Модуль Onboarding (новий доменний)

- Проєкти `Hrm.Modules.Onboarding` і `Hrm.Modules.Onboarding.Contracts`, схема `onboard`, `OnboardingDbContext`,
  рядок у `ModuleCatalog` після `CandidatePortal`. Копія еталонного Recruiting за `src/backend/CLAUDE.md`.
- **Граф залежностей** (`ModuleGraphRules`, той самий PR):
  `Onboarding → Recruiting` (подія `ApplicationStageChanged`, `IApplicationDirectory`, `ICandidateContactDirectory`,
  `IQuestionnaireStatusSource`), `→ Org` (`IOrgDirectory`: штатна одиниця, область), `→ Access`
  (`IAccessDirectory`: користувачі ролі в підрозділі, імена), `→ Files` (вкладення до задач), `→ CandidatePortal`
  (`IFutureEmployeeLookup`), `→ Audit` (`IAccessLog`). Зворотне ребро `Notifications → Onboarding` (підписник подій,
  як з Recruiting). Onboarding **не** посилається на Notifications — інакше другий цикл, який тест забороняє.
  Новий тест: Recruiting, CandidatePortal і Org не посилаються на `Onboarding.Contracts`.
- **Зміни чужих контрактів** (лише додавання): `ApplicationRef.StaffingUnitId` (Guid?, Recruiting бере з заявки на
  підбір); `StaffingUnitInfo.PositionId` (властивість з `init`, щоб не ламати позиційних викликачів);
  `IFutureEmployeeLookup.Get(applicationId) → Guid?` у `CandidatePortal.Contracts` (реалізує Portal з
  `questionnaire.person_id`).

### Дані (схема `onboard`)

| Таблиця | Що | Ключове |
|---|---|---|
| `checklist_template` | Шаблон плану (БВ-3) | назва, `position_id?`, `department_id?` (діє на піддерево), `is_default`, `active`, хто змінив; унікальний активний `(position_id, department_id) nulls not distinct` |
| `checklist_item` | Пункт шаблону | `template_id`, `phase` (`preboarding` / `first_day` / `probation`), `category` (`account` / `access` / `equipment` / `workplace` / `hr_document` / `meeting` / `learning` / `other`), назва, опис, `assignee_kind` (`role` / `manager` / `mentor` / `newcomer`), `assignee_role` (для `role`), `offset_days` (від дати виходу), `requires_approval`, порядок |
| `checkpoint_definition` | Довідник точок (БВ-4), міграцією | `day` (1, 3, 7, 30, 90), назва, `meeting_with` (`mentor` / `manager` / null), `forms text[]` (коди анкет), активний |
| `form_template` | Анкети (БВ-6), міграцією | `code`, `version`, `respondent` (`employee` / `manager` / `mentor`), `questions jsonb` (ключ, текст, тип `scale5` / `text` / `yes_no`), активний |
| `onboarding_case` | Справа новачка | `source` (`recruiting` / `manual`), `application_id?` (унікальний), `candidate_id?`, `person_id?`, `newcomer_name` і `personal_email` (`[Sensitive]`, знімок на момент створення), `work_email` (`[Sensitive]`) і `work_email_norm` (для прив'язки), `newcomer_user_id?`, `department_id`, `staffing_unit_id?`, `position_name`, `manager_user_id`, `mentor_user_id?`, `template_id`, `start_date?`, `first_day_time`, `work_address`, `meet_by` (текст), `probation_end_date?`, `status`, `paper_mode`, `welcome_sent_at`, `cancel_reason`; `xmin` |
| `case_task` | Задача справи (копія пункту шаблону) | `case_id`, `item_id?` (null — додано вручну), `phase`, `category`, назва, опис, `assignee_kind`, `assignee_role`, `assignee_user_id`, `due_date?`, `status`, `requires_approval`, `approved_by/at`, `done_by/at`, `comment` (`[Sensitive]`), `file_id?`, `reminded_at`, `overdue_notified_at`, `escalated_at`; `xmin` |
| `checkpoint` | Точка справи | `case_id`, `definition_id`, `day`, `due_date`, `status` (`scheduled` / `due` / `done` / `missed`), `meeting_held_at`, `missed_notified_at` |
| `form_response` | Відповідь на анкету | `case_id`, `checkpoint_id`, `form_code`, `form_version`, `respondent`, `author_user_id`, `entered_by_user_id` (кадровик для паперу), `on_paper`, `answers jsonb` і `comment` (`[Sensitive]`), `submitted_at`; унікальний `(checkpoint_id, form_code)` |
| `probation_decision` | Рішення по ВТ (БВ-5) | `case_id`, `decision` (`passed` / `extended` / `terminated_early`), `previous_end_date`, `new_end_date?`, `readiness` (1–5), `comment` (`[Sensitive]`), хто, коли, `hr_ack_by/at`, `hr_ack_file_id?` |
| `case_event` | Історія для картки (БВ-10, частково) | `case_id`, `kind`, `actor_user_id`, `at`, `data jsonb` (лише id, коди й дати — без ПД, оцінок і коментарів) |

**Статуси справи:** `preboarding` (до дати виходу) → `probation` (з дати виходу, щоденна джоба) → `completed`
(«пройшов») | `terminated` («завершити достроково», далі — offboarding) ; `probation` → `extended` → `completed` |
`terminated`; `preboarding` → `cancelled` («не вийшов», причина). Кінцеві стани закривають відкриті задачі (`cancelled`).

**Статуси задачі:** `pending_approval` → `open` | `rejected`; `open` → `done` | `not_needed`; будь-яка відкрита →
`cancelled` (справу закрито). Задачі `preboarding`/`first_day` без дати виходу мають `due_date = null` і не
прострочуються; коли дату задано або змінено, строки перераховуються (`due = start_date + offset_days`), крім уже
виконаних і змінених вручну.

**Шаблон за замовчуванням** (міграцією, «припущення — підтвердити»; набір з прототипу, екрани 01–02):

| Фаза | Пункт | Виконавець | Строк | Погодження |
|---|---|---|---|---|
| preboarding | Вказати дату виходу, адресу, хто зустріне | `role: hr_admin` | одразу | — |
| preboarding | Внести фізособу й наказ у 1С (вручну, ADR-0008) | `role: hr_admin` | −3 | — |
| preboarding | Підписання в DocNet (вручну, ADR-0011) | `role: hr_admin` | −1 | — |
| preboarding | Обліковий запис і пошта (при виконанні — робочий email) | `role: it_admin` | −2 | — |
| preboarding | Ноутбук / техніка за посадою | `role: it_admin` | −2 | — |
| preboarding | Доступ до 1С / CRM за посадою | `role: it_admin` | −1 | так |
| preboarding | Робоче місце, пропуск, спецодяг | `role: facilities` | −1 | — |
| preboarding | Призначити наставника | `manager` | −5 | — |
| first_day | Посадова інструкція: ознайомити (файл) | `role: hr_admin` | 0 | — |
| first_day | Знайомство з командою, welcome-пакет | `mentor` | 0 | — |
| probation | План задач на ВТ: 3–5 цілей (текст) | `manager` | +3 | — |

Матриця доступів з екрана `02-access` — це подання (`GET /onboarding/access-matrix`): рядки — пункти категорій
`account`/`access`/`equipment`/`workplace`, стовпці — посади з шаблонами. Окремої таблиці матриці немає.

**Анкети за замовчуванням** (міграцією, версія 1, «припущення — підтвердити», BRD відкрите питання 3): день 1 — без
анкети, зустріч; день 3 — зустріч з наставником; день 7 — `employee-7` (5 питань: зрозумілі обов'язки, інструменти,
підтримка наставника, що заважає, коментар); день 30 — `employee-30` і `manager-30` (розуміння обов'язків, якість,
темп, взаємодія; шкала 1–5); день 90 — `manager-final` (ті самі критерії + готовність до самостійної роботи 1–5,
рекомендація) і `employee-final`. Зміна питань — нова версія; відповіді зберігають `form_version`.

### Сценарії

1. **Найм → справа.** Обробник `ApplicationStageChanged` (`ToStage = hired`, тогл `onboarding.auto-create`):
   `IApplicationDirectory.Get` → штатна одиниця → `IOrgDirectory.GetStaffingUnit` (посада, підрозділ); контакт —
   `ICandidateContactDirectory`; `IFutureEmployeeLookup` — `person_id`, якщо анкету вже зареєстровано. Ідемпотентно
   за `application_id` (унікальний індекс). Обирається шаблон, створюються задачі, подія `onboarding.case-created`.
   Якщо штатної одиниці немає — справа з шаблоном «за замовчуванням» і позначкою «перевірте посаду».
2. **Дата виходу.** Кадровик заповнює дату, час, адресу, «хто зустріне», за потреби — кінець ВТ (за замовчуванням
   `start + onboarding.probation-days − 1`). Строки задач і точки перераховуються. Якщо ввімкнено
   `onboarding.welcome-auto-send` і є особистий email — подія `onboarding.welcome-requested`; інакше кнопка «Надіслати
   welcome-лист» після перегляду. Повторна відправка (змінилася дата) — новий `dedupe_key` з версією.
3. **Виконання.** Виконавець бачить «Мої задачі» (ролі × область), відкриває задачу й позначає «Виконано» з коментарем і
   файлом. Задача `account` вимагає робочий email: він стає `work_email` справи. Керівник погоджує чи відхиляє пункти з
   погодженням; додає свій пункт («Інструктаж з охорони праці на полі»), ставить «не потрібно».
4. **Перший день.** Джоба `onboarding-daily` переводить справи з `start_date = сьогодні` у `probation`, ставить точкам
   статус `due` у свій день, публікує `onboarding.newcomer-started`.
5. **Прив'язка новачка.** Новачок входить через Keycloak. `GET /onboarding/my`: якщо справи з
   `newcomer_user_id = поточний` немає, шукається одна активна справа з `work_email_norm` = email поточного
   користувача (з Keycloak, `email_verified = true`); знайдено — прив'язується (подія в історії). Кадровик може
   прив'язати чи відв'язати вручну. Ні — порожній стан «Плану адаптації немає, зверніться до кадровика».
6. **Точка.** Повідомлення новачку, наставнику, керівнику; кожен заповнює свою анкету або позначає «зустріч
   відбулася». У паперовому режимі анкету працівника вносить кадровик (`on_paper = true`, `entered_by`). Точка `done`,
   коли всі її анкети заповнені й зустріч (якщо є) позначено. Не закрита за `onboarding.checkpoint-grace-days` —
   `missed`, повідомлення HRBP; заповнити її можна й після цього.
7. **Рішення по ВТ.** Керівник (свій новачок) ухвалює рішення в картці. `passed` → `completed`. `extended` —
   `new_end_date` пізніше поточної, сумарно не довше `onboarding.probation-max-days` від `start_date` (ліміт за
   КЗпП — «припущення — підтвердити з юристом»), → `extended`, точка «підсумок» переноситься. `terminated_early` →
   `terminated`, відкриті задачі `cancelled`. Кожне рішення — подія `onboarding.probation-decided` і задача
   кадровику «Оформити наказ» (`hr_document`, вручну). Рішення можна змінити лише до `hr_ack`.

### Що йде в BPMS і як (ADR-0001, ADR-0011)

- У HRM лишається все, що є даними адаптації (RFC, розділ 1, «хто власник даних»): справа, задачі, точки, анкети,
  рішення. Це не процес з маршрутом погоджень, а чек-лист з паралельними виконавцями.
- В HRM — лише одноступеневі погодження: керівник погоджує пункт доступу; керівник ухвалює рішення по ВТ; кадровик
  підтверджує «наказ оформлено».
- У BPMS (коли з'явиться модуль Processes, RFC розділ 11, зріз 4+): доступ, якому потрібні погодження власника системи
  й СБ; продовження ВТ чи дострокове завершення з HRBP, юристом і наказом; прийом як кадрова подія HR Admin
  (БВ-11, кроки 1С → DocNet). Підключення: пункт шаблону отримує `process_key`; Onboarding викликає
  `IProcessEngine.Start(processKey, payload без ПД, correlationId = task_id)` з `Processes.Contracts`, задача стоїть
  у `pending_approval` до події `processes.completed` (вебхук `/hooks/bpms` на `Hrm.Public` → outbox). Ручна
  заглушка порту — та сама одноступенева дія, що є в цьому зрізі. У цьому зрізі модуль Processes і поле `process_key`
  не створюємо: порт робимо разом із першим реальним маршрутом (ADR-0011, «заглушка — лише для порту поточного
  зрізу»).

### Ендпоінти (усі під `/api/v1/onboarding`)

| Ендпоінт | Дозвіл | Що |
|---|---|---|
| `GET /cases?status=&departmentId=&startFrom=&startTo=&overdue=` | `onboarding.case.read` | список, keyset, область |
| `POST /cases` | `onboarding.case.manage` | ручна справа: штатна одиниця, ПІБ, особистий email, керівник, дата |
| `GET /cases/{id}` | `onboarding.case.read` або керівник / наставник справи | картка: шапка, 8 кроків (екран 01), задачі, точки, рішення |
| `PUT /cases/{id}` | `onboarding.case.write` (+ `onboarding.case.manage` для кінця ВТ до виходу, особистого email, наставника, керівника, паперового режиму) | дата, час, адреса, хто зустріне; xmin |
| `PUT /cases/{id}/mentor` `{mentorUserId}` | `onboarding.plan.edit` (керівник своєї справи, кадровик) | призначити чи змінити наставника |
| `POST /cases/{id}/template` `{templateId}` | `onboarding.case.manage` | перезастосувати шаблон до справи в `preboarding` (невиконані з шаблону замінюються) |
| `POST /cases/{id}/cancel` `{reason}` | `onboarding.case.manage` | «не вийшов» |
| `POST /cases/{id}/link-user` `{userId}` / `DELETE` | `onboarding.case.manage` | прив'язати обліковий запис новачка |
| `GET /cases/{id}/welcome-letter` · `POST …/send` | `onboarding.case.write` | перегляд і відправка welcome-листа |
| `GET /cases/{id}/history` | як картка | `case_event` |
| `POST /cases/{id}/tasks` · `PUT /tasks/{id}` · `POST /tasks/{id}/skip` | `onboarding.plan.edit` (керівник своєї справи, кадровик) | редагування плану новачка |
| `POST /tasks/{id}/approve` · `/reject` `{comment}` | `onboarding.task.approve` (керівник справи; без керівника — кадровик підрозділу) | одноступеневе погодження |
| `POST /tasks/{id}/complete` `{comment, fileId?, workEmail?}` | виконавець задачі (див. «Права») | виконано; `POST /tasks/{id}/files` — multipart |
| `GET /tasks?scope=mine&status=&overdue=` | `onboarding.task.execute` | черга «Мої задачі»: задачі моїх ролей в області + призначені мені |
| `GET /cases/{id}/checkpoints` · `POST /checkpoints/{id}/meeting` `{heldAt, comment}` | як картка / наставник, керівник | точки й зустрічі |
| `GET /forms/{code}` | автентифікований | шаблон анкети |
| `POST /checkpoints/{id}/responses` `{formCode, answers, comment, onPaper}` | респондент анкети або кадровик (папір) | відповідь; один раз, правка — лише автором до кінця дня точки + `grace` |
| `GET /cases/{id}/responses` | `onboarding.feedback.read` або керівник справи | відповіді (пише `audit.access_log`) |
| `POST /cases/{id}/probation-decision` | `onboarding.probation.decide` (керівник справи) | рішення |
| `POST /cases/{id}/probation-decision/ack` `{fileId?}` | `onboarding.probation.ack` + `onboarding.case.manage` | «наказ оформлено» |
| `POST /cases/{id}/probation-decision/reset` | `onboarding.case.manage` | скинути непідтверджене рішення (наслідки відкочуються) |
| `GET /people?q=` | `onboarding.case.manage` або `onboarding.plan.edit` | пошук людини: id і ПІБ, без email |
| `GET /my` · `GET /my/mentees` | `onboarding.my-plan` | «Мій план» і підопічні наставника |
| `GET/POST /templates`, `GET/PUT /templates/{id}`, `POST /templates/{id}/archive` | `onboarding.template.read` / `.manage` | шаблони й пункти |
| `GET /access-matrix` | `onboarding.template.read` | матриця посади × ресурси |
| `GET /reference` | `onboarding.case.read` | категорії, ролі виконавців, точки |

Задачі новачка (`assignee_kind = newcomer`) він закриває через той самий `POST /tasks/{id}/complete`.

### Права й області

| Дозвіл | Ролі за замовчуванням (міграція Access) | Область |
|---|---|---|
| `onboarding.case.read` | `hr_admin`, `hrbp`, `recruiter`, `hiring_manager` | підрозділ справи; `own` — справи, де я керівник або автор |
| `onboarding.case.write` | `hr_admin`, `recruiter` (дата, час, адреса, «хто зустріне», welcome-лист) | підрозділ |
| `onboarding.case.manage` | `hr_admin` | підрозділ; повноваження кадровика: ручна справа, скасування, прив'язка, шаблон, керівник, наставник, паперовий режим, паперові анкети, «наказ оформлено», скидання рішення, кінець ВТ до виходу, особистий email |
| `onboarding.plan.edit` | `hiring_manager`, `hr_admin` | керівник — лише свої справи |
| `onboarding.task.approve` | `hiring_manager`, `hr_admin` | керівник — свої справи; кадровик — лише справи без керівника |
| `onboarding.task.execute` | `it_admin`, `facilities` (нова роль «АГВ»), `hr_admin` | задачі ролі, яку я маю, у підрозділі моєї області |
| `onboarding.feedback.read` | `hrbp`, `hr_admin` | підрозділ |
| `onboarding.probation.decide` | `hiring_manager` | лише справи, де я керівник |
| `onboarding.probation.ack` | `hr_admin` | підрозділ |
| `onboarding.template.read` / `.manage` | `hr_admin`, `hrbp` / `hr_admin` | шаблони видно всім із дозволом; підрозділ шаблону — в області |
| `onboarding.my-plan` | `employee` | лише своя справа (прив'язка) і справи, де я наставник |

- Наставник і новачок — не ролі, а зв'язок у справі (`mentor_user_id`, `newcomer_user_id`); політика доступу в
  обробнику, чужа справа — 404.
- **Мінімум даних виконавцю.** ІТ, АГВ і кадровик у черзі бачать ПІБ, посаду, підрозділ, дату виходу, робочий email і
  свою задачу. Особистий email, анкети, рішення по ВТ, коментарі інших задач — ні.
- Новачок бачить свої задачі, точки, свої відповіді й контакти; не бачить feedback керівника, рішення до його
  ухвалення та коментарів виконавців. Після рішення — лише результат і нову дату.
- `IFileAccessPolicy` для `owner_type = onboarding_task`: виконавець бачить файл своєї задачі (`files.read` видано `it_admin`,
  `facilities`); файли кадрових пунктів (`hr_document`, наказ) і задач новачка — лише з правом на feedback; інші — хто бачить справу.

### Тогли й налаштування (ADR-0006)

| Тогл | Що вмикає |
|---|---|
| `onboarding` | Модуль: ендпоінти, меню, джоби. Вимкнено — 404 |
| `onboarding.auto-create` | Справа з події `hired`. Вимкнено — лише ручне створення |
| `onboarding.welcome-auto-send` | Welcome-лист сам після заповнення дати й адреси. Вимкнено — кнопка після перегляду |
| `onboarding.reminders` | Нагадування й ескалації задач |
| `onboarding.probation` | Точки, анкети, рішення по ВТ |
| `onboarding.newcomer-cabinet` | «Мій план» і прив'язка за робочим email |
| `onboarding.retention` | Ретенція скасованих справ |

Settings (дефолт у коді, міграцією; усі — «припущення — підтвердити»): `onboarding.probation-days` 90,
`onboarding.probation-max-days` 180, `onboarding.checkpoint-days` `1,3,7,30,90`, `onboarding.remind-before-days` 2,
`onboarding.escalate-after-days` 3, `onboarding.checkpoint-grace-days` 5, `onboarding.decision-remind-days` `14,3`,
`onboarding.retention-days` 180 (скасовані справи), `onboarding.welcome-template` `onboarding.welcome`.

### Події й фонова робота

Події в `Onboarding.Contracts` (лише id, коди, дати; без ПІБ, email, оцінок і коментарів):

| Подія | Коли | Хто реагує |
|---|---|---|
| `onboarding.case-created` | справу створено | Notifications: кадровикам підрозділу «вкажіть дату виходу» |
| `onboarding.welcome-requested` (`CaseId`, `Version`) | дата й адреса є, лист дозволено | Notifications: лист на особистий email |
| `onboarding.task-assigned` (`TaskId`, `CaseId`, `DepartmentId`, `AssigneeRole?`, `AssigneeUserId?`, `DueDate?`) | задача відкрита | Notifications: виконавцю або всім з роллю в підрозділі |
| `onboarding.task-approval-requested` | пункт чекає погодження | Notifications: керівнику |
| `onboarding.task-due-soon` · `onboarding.task-overdue` (`Escalate`) | джоба | Notifications: виконавцю; з `Escalate` — HRBP підрозділу |
| `onboarding.newcomer-started` (`CaseId`, `PersonId?`, `DepartmentId`, `StartDate`) | перший день | наперед для Development (БВ-7) і HR Admin; у зрізі — лише Notifications керівнику й наставнику |
| `onboarding.checkpoint-due` · `onboarding.checkpoint-missed` | джоба | Notifications: новачку, наставнику, керівнику / HRBP |
| `onboarding.probation-decision-due` (`DaysLeft`) | за 14 і 3 дні | Notifications: керівнику; за 3 дні — ще HRBP |
| `onboarding.probation-decided` (`Decision`, `NewEndDate?`) | рішення | Notifications: кадровику й HRBP; згодом HR Admin, offboarding |

- Notifications отримує ПІБ і email через `INewcomerContactDirectory` (`Onboarding.Contracts`, як
  `ICandidateContactDirectory`) і модель листа через `IWelcomeLetterSource.Get(caseId)`: ПІБ, посада, підрозділ, дата й
  час, адреса, хто зустріне, контакт наставника (ім'я, робочий email із Access), перелік «що взяти» (Settings). Шаблон
  `onboarding.welcome` (Scriban) — міграцією Notifications. Перегляд у картці — той самий рендер.
- До прив'язки облікового запису новачок отримує лише листи на особистий email (`external_email`), після — in-app і
  робочий email як працівник.
- Тексти повідомлень: ПІБ новачка, посада, підрозділ, дата й посилання. Ніколи — відповіді анкет, коментарі, рішення
  по ВТ (лише «рішення ухвалено — відкрийте картку»).
- **Джоба `onboarding-daily`** (Worker, щодня 07:00 за Києвом, тогл `onboarding`): `preboarding` → `probation` у день
  виходу; точки `scheduled` → `due` → `missed`; `person_id` для справ без нього (`IFutureEmployeeLookup`).
- **Джоба `onboarding-reminders`** (щодня 08:10, тогл `onboarding.reminders`): задачі за `remind-before-days` до
  строку — нагадування один раз (`reminded_at`); прострочені — один раз (`overdue_notified_at`); прострочені понад
  `escalate-after-days` — ескалація один раз (`escalated_at`); нагадування про рішення по ВТ (тогл
  `onboarding.probation`), по одному на поріг.
- **Джоба `onboarding-retention`** (щодня 03:40, тогл `onboarding.retention`): справи `cancelled` старші за
  `retention-days` — знеособлення (`newcomer_name`, `personal_email`, `work_email`, коментарі), файли задач —
  видалення; запис в аудит без ПД. Завершені справи не чіпаємо: це історія працівника (строк — відкрите питання).

### Фронтенд (`modules/onboarding`)

| Екран | Хто | Що (прототип) |
|---|---|---|
| «Прийом і адаптація» | кадровик, HRBP, рекрутер, керівник | список справ: новачок, посада, підрозділ, дата виходу, статус, прогрес, прострочено |
| «Справа новачка» | ті самі, наставник | шапка (посада, вихід, наставник), 8 кроків процесу прийому (екран 01: кроки 2–3 — статус анкети з `IQuestionnaireStatusSource`, 4–5 і 7 — ручні задачі кадровика, 6 — задачі ІТ і АГВ, 8 — адаптація); вкладки «План» (за фазами, погодження, «не потрібно», додати пункт), «Welcome-лист» (перегляд, відправка), «Випробувальний термін» (екран 03: день N/90, точки, feedback керівника й працівника поруч, готовність, рішення), «Історія» |
| «Мої задачі» | ІТ, АГВ, кадровик | черга з SLA: строк, прострочено, «Виконано» з коментарем і файлом |
| «Шаблони адаптації» і «Матриця доступів» | кадровик, HRBP | редактор шаблону й пунктів; матриця посади × ресурси (екран 02) |
| «Мій план» | новачок, наставник | мої задачі, точки, анкети до заповнення, контакти; «Мої підопічні» для наставника |
| «Анкета» | новачок, керівник, наставник, кадровик (папір) | форма за шаблоном, шкали 1–5 |

Пункт меню «Персонал → Прийом і адаптація»; «Мій план» — на головній для `onboarding.my-plan`. Лише десктоп
(≥ 1280 px), тексти — Transloco `uk`, дати `DD.MM.YYYY` за Києвом. Оновлення стану — SignalR `inboxChanged` (уже є).

### Безпека й персональні дані (SDR-0001)

- В `onboard` немає РНОКПП, паспорта, адрес проживання, родини, військового обліку, окладу: зв'язок з особою — лише
  `person_id`. Перелік «що взяти» (зокрема військово-обліковий документ) — текст листа, не дані новачка.
- `[Sensitive]`: `newcomer_name`, `personal_email`, `work_email`, `work_email_norm`, `comment` задач і рішень,
  `answers` і `comment` анкет. Значення не йдуть у `audit.change_log` і логи.
- Відповіді анкет і рішення по ВТ — оцінка працівника: перегляд відповідей пише `audit.access_log` (`entity_type =
  onboarding_case`, `action = feedback_read`); виконавцям задач і новачку вони не віддаються.
- Прив'язка за робочим email — лише з `email_verified` з Keycloak компанії, лише одна активна справа з таким email
  (дві — нічого не прив'язуємо, попередження кадровику), лише до справ у `preboarding` / `probation` / `extended`.
- `Hrm.Public` і роль `hrm_public` до `onboard` доступу не мають (скрипт грантів не змінюється).
- AI-задач у зрізі немає; Onboarding не посилається на `AiTasks.Contracts`. Психологічні дані — поза модулем.
- Вкладення — Files з `FileUploadRules("Onboarding", pdf/doc/docx/jpg/png, RequireScan)`, префікс `onboarding/`.

## Зміни після рев'ю

2026-12-09, рев'ю [PR 8](https://github.com/Serhiimozhovyi/HRM/pull/8). Що змінено відносно дизайну вище й першої версії коду:

- **Нове право `onboarding.case.manage`** (лише `hr_admin`): повноваження кадровика (див. «Права й області»). Раніше
  «кадровик» визначався як `plan.edit` + `case.write` глобально, без області. Право й область перевіряються на тому
  самому підрозділі справи одним кодом. `onboarding.task.approve` видано й `hr_admin` (справи без керівника), `files.read` —
  `it_admin` і `facilities` (файли своїх задач). Міграції: Access `Slice4ReviewGrants`, Notifications `Slice4ReviewTemplates`,
  Onboarding `OnboardingReviewFixes` (`probation_decision.effects`, `revoked_at`, `revoked_by`).
- **Керівник не підставляється.** Без автора заявки керівник справи порожній (не рекрутер), картка й список показують
  «призначте керівника»; погодження до призначення йде кадровикам підрозділу, після — керівнику (повторний запит).
- **Новачок не діє щодо своєї справи**, навіть маючи кадрову роль: картка, відповіді, історія, план, погодження,
  рішення, паперові анкети, прив'язка й скасування — 404/403. Керівник і наставник не можуть бути новачком справи.
- **Прив'язка облікового запису.** Автоматично — лише коли акаунт уперше з'явився після закриття пункту «обліковий запис»
  і користувач не керівник, наставник чи виконавець цього пункту; інакше подія `link_needs_hr` і ручна прив'язка
  кадровиком. Робочий email, уже зайнятий іншою активною справою, — 409 `work_email_in_use`. Один користувач — одна
  активна справа (409 `user_linked_elsewhere`); при повторному прийомі береться активна справа. `user_linked` пише, хто
  видав обліковий запис.
- **PUT справи не скасовує продовження**: точки перепланування — лише коли змінилася дата виходу до виходу; не переданий
  кінець ВТ лишає збережений; після виходу кінець ВТ змінює лише рішення (409 `probation_end_locked`). Зміна кінця ВТ
  скидає позначки нагадувань про рішення.
- **Рішення по ВТ.** Готовність 1–5 обов'язкова для кожного рішення, без значення за замовчуванням. Поки рішення не
  підтверджене, змінити його на інше не можна (409 `decision_change_requires_reset`): кадровик скидає його
  (`POST …/probation-decision/reset`), наслідки (статус, кінець ВТ, скасовані пункти, підсумкова точка) відкочуються за
  збереженими `effects`. `Decision` і `Readiness` — `[Sensitive]`; значення рішення в історії бачать лише ті, хто має право
  на feedback (з записом у `audit.access_log`).
- **Дата виходу в минулому**: прострочені точки позначаються `missed` без повідомлень HRBP, кадровикам — одне зведення
  (`onboarding.checkpoints-backfilled`).
- **Ретенція**: `onboarding.case-purged` → Notifications видаляє рядки outbox і inbox справи; тіла welcome- і зовнішніх
  листів зберігаються захищеними (`body_protected`). Перезастосування шаблону не губить файли пунктів (такі пункти
  скасовуються, не видаляються); невдале збереження після завантаження видаляє файл.
- **Особистий email** редагує кадровик (валідація, `[Sensitive]`); email і контакт входять у відбиток welcome-листа.
  Welcome-обробник пропускає скасовані справи й застарілі версії листа.
- **Картку** відкривають керівник і наставник справи (наставник — без feedback). Погодження без відповіді потрапляють у
  щоденні нагадування.
- **Платформа**: інтерцептор outbox бере події й від незмінених сутностей (повторний запит на погодження раніше губився).

Відхилення від таблиць вище, що лишилися в коді:

- DTO і запит рішення названо `ProbationDecisionDto` і `ProbationDecisionRequest` (у Recruiting уже є `DecisionDto` і
  `DecisionRequest`, схеми OpenAPI мають бути унікальні).
- `GET /reference` додатково віддає стан тоглів (`probationEnabled`, `cabinetEnabled`, `welcomeAutoSend`): фронтенд
  ховає вимкнені вкладки й кабінети без окремого запиту.
- `GET /people` — пошук людини для наставника, керівника й прив'язки: лише `userId` і ПІБ, без email, лише тим, хто
  планує (`case.manage` або `plan.edit`). Посади й підрозділу в Access немає — відкрите питання.
- `PUT /cases/{id}/mentor` — вузький виклик для керівника справи (призначити чи змінити наставника).

## Розглянуті підходи

- **Увесь прийом як процес в AI BPMS.** Відхилено: справа, задачі й анкети — дані HRM (RFC, розділ 1), новачку й
  керівнику потрібен свій екран; BPMS — лише для багатокрокових погоджень (ADR-0001, ADR-0011).
- **Загальний модуль «Задачі» для всіх ініціатив.** Відкладено: поки один споживач (offboarding використає ту саму
  модель всередині Onboarding). Винести — коли задачі знадобляться HR Admin.
- **Справа з етапу `offer`.** Відхилено: кандидат може відмовитися; `hired` уже закриває вакансію в Recruiting.
- **Preboarding-сторінка через `Hrm.Public`.** Відкладено: потребує грантів `hrm_public` до `onboard`, а документи вже
  збирає анкета зрізу 2; лист закриває БВ-1.
- **Окрема таблиця матриці доступів.** Відхилено: матриця — подання пунктів шаблонів, інакше два джерела правди.

## Де дизайн відходить від RFC і BRD

- RFC (розділ 2, «Ланцюжок»): preboarding запускає HR Admin подією «дата виходу». HR Admin ще немає: справа
  створюється з `hired`, дату вводить кадровик. Коли з'явиться кадрова подія «прийом», вона стане джерелом дати
  (підписка Onboarding → HR Admin), ручне введення лишиться для найму поза ATS.
- RFC (розділ 5): `access_request`, `access_template`, `mentor_assignment` → `case_task` (загальна задача з категорією),
  `checklist_template`/`checklist_item`, колонка `mentor_user_id` (один наставник на справу).
- BRD БВ-1: «кандидат отримує автоматично після оферу» — автоматично після того, як кадровик вказав дату й адресу
  (без них лист неповний); автоматику вмикає тогл.
- BRD БВ-3: «заявки йдуть за workflow» — у зрізі workflow = одне погодження керівника + виконання в HRM.

## Розгортання і відкат

Local і CI. Міграції лише додають: схема `onboard` з довідниками, шаблоном і анкетами за замовчуванням; роль
`facilities` і гранти дозволів (Access); шаблон листа (Notifications); тогли й Settings. Колонки контрактів Recruiting
і Org — без міграцій (читаються з наявних таблиць). Джоби реєструються завжди й перевіряють тогли. Відкат — вимкнути
`onboarding`; дані лишаються. LocalSeeder: шаблон «Агроном» і дві справи з вигаданими даними.

## Перевірка

- Юніт: вибір шаблону (посада + підрозділ → посада → підрозділ → за замовчуванням, піддерево), строки від дати виходу й
  перерахунок без виконаних і ручних, переходи статусів справи й задачі, ліміт продовження ВТ, розклад точок, правило
  `done` точки.
- Інтеграційні: справа з `hired` один раз (повторна доставка, паралельні події); ручна справа; welcome-лист один раз на
  версію, без адреси — 422; погодження керівником лише своєї справи; ІТ бачить лише задачі своєї ролі в області й не
  бачить особистого email та анкет (404 / відсутні поля); `account` без робочого email — 422; прив'язка за
  `email_verified` (дві справи — без прив'язки); новачок не бачить feedback керівника; паперова анкета — лише
  кадровик; access log при перегляді відповідей; нагадування й ескалація по одному разу; `missed` і HRBP; рішення:
  `extended` понад ліміт — 422, зміна після `hr_ack` — 409; ретенція не чіпає завершені; `[Sensitive]` не в
  `audit.change_log`; `hrm_public` не читає `onboard`.
- Архітектурні: нові ребра графа, Recruiting/Org/Portal не посилаються на Onboarding, Onboarding не посилається на
  Notifications і AiTasks, усі ендпоінти з дозволом.
- Наскрізно в браузері: рекрутер переводить кандидата на `hired` → справа з шаблоном «Агроном» → кадровик вказує дату
  й адресу → welcome-лист у Mailpit → ІТ закриває «Обліковий запис» з робочим email, керівник погоджує доступ до 1С →
  (годинник тесту) день виходу: новачок входить, бачить «Мій план», заповнює анкету 7 днів → керівник заповнює
  feedback 30 днів → рішення «пройшов» → кадровик «наказ оформлено» → справа `completed`.

## Доповнення 2026-12-22: виключення з автоматизації й план для друку (БВ-7)

- **Виключення.** Кадровик справи (`onboarding.case.manage`) виключає новачка з автоматизації: `POST /onboarding/cases/{id}/automation/exclude`
  з обов'язковою причиною до 500 символів; повертає `POST .../automation/resume`. Таблиця `onboard.automation_exclusion`, причина
  позначена `[Sensitive]`, її бачать лише кадровик і керівник справи. В історії справи є події `automation_excluded` і `automation_resumed`
  (без причини в даних події). Ретенція стирає причину. Повторна дія дає 409.
- **Що зупиняється:** нагадування, прострочення й ескалація пунктів самого новачка, повідомлення йому про контрольні точки,
  автопризначення курсів і програм за правилами Development (результат `skipped_excluded` у журналі правила), нагадування про строки курсів.
- **Що працює далі:** пункти, точки й призначення видно; керівник, ІТ, АГВ та інші виконавці отримують нагадування; нагадування про рішення
  по випробувальному терміну, оцінювання й сповіщення про ручні призначення не змінено. Після повернення пропущене не надсилається заднім числом.
- **Межа модулів.** Development не знає про Onboarding: питає порт `IAutomationExclusions` у `Hrm.Platform.Work`. Виключення діє, поки
  справа активна й має `person_id`.
- **Тогл** `onboarding.automation-exclusion` увімкнено міграцією. Вимкнений тогл ховає дію й не враховує наявні виключення.
- **План для друку.** `/onboarding/{id}/print`: лише пункти новачка (як у його кабінеті) або пункти всіх виконавців, контрольні точки, місце для
  дати й підпису. Коментарів, особистого email, оцінок і причини виключення на аркуші немає. Нового ендпоінта немає: ті самі дані картки справи.
- **Обсяг виключення** чекає підтвердження: Q-371.

## Доповнення 2026-12-22: нагадування керівнику про робоче місце

- Джоба `onboarding-reminders` за `onboarding.workplace-remind-days` днів до виходу (Settings, типово 3; 0 означає не нагадувати) піднімає
  подію `onboarding.workplace-due` (id справи, підрозділ, дата виходу). Повідомлення в застосунку й лист отримує керівник справи, без керівника
  кадровики підрозділу.
- Один раз на дату виходу (`onboarding_case.workplace_reminded_for`): перенесли дату, нагадаємо ще раз. Якщо всі пункти категорії
  «Робоче місце» закрито, нагадування немає. Виключення з автоматизації (БВ-7) на нього не впливає.
- Тогл `onboarding.workplace-reminder` увімкнено міграцією, працює разом з `onboarding.reminders`.

### Пропозиції керівника до шаблонів (БВ-3, Q-370, варіант «б», робоче рішення Claude, 2026-12-22)

- Керівник (`onboarding.template.propose`, роль `hiring_manager`) бере план, що діє зараз для підрозділу й посади його області, змінює пункти й
  пояснює навіщо. Кадровик (`onboarding.template.manage`) бачить різницю й затверджує або відхиляє з поясненням. Пропозиція — у «Вхідних» кадровика.
- Керівник бачить лише власні пропозиції, кадровик — пропозиції своєї області, решта — 404. Про власну пропозицію вирішує інша людина (`proposal_own`).
- Затвердження змінює або створює шаблон саме для цього підрозділу й посади. Шаблон за замовчуванням, інші шаблони й наявні справи не змінюються.
- Одна нерозглянута пропозиція на підрозділ і посаду (`proposal_exists`). Кадровик затверджує той план, який бачив: `currentStamp` не збігся —
  409 `template_changed`, і чужі зміни не перезаписуються.
- API `/onboarding/template-proposals`, таблиця `onboard.template_proposal`, екрани `/onboarding/template-proposals`. Тогл
  `onboarding.template-proposals`, вимкнено міграцією.
- Обмеження: зміну лише порядку пунктів картка не позначає; перейменований пункт показано як прибраний і доданий.

## Ризики й відкриті питання

Для власника продукту / відділів:

1. Хто затверджує BRD (рекрутинг чи кадрова служба) і хто власник шаблонів (BRD, питання 1).
2. Хто виконує заявки на техніку, доступи, спецодяг (ІТ, АГВ, МВО, охорона), у якій системі вони зараз і які SLA
   (BRD, питання 2). Від відповіді залежить порт `IServiceDeskGateway` і чи потрібна роль `facilities`.
3. Питання анкет 7/30/90 днів і чи однакові вони для всіх посад (BRD, питання 3). Зараз — припущення.
4. Тривалість і продовження ВТ: дефолт 90 днів і ліміт 180 — підтвердити з юристом (КЗпП, ст. 26–27); чи продовження
   — це лише перенесення на дні відсутності.
5. Чи вистачає одного погодження керівника на доступ, чи для частини систем потрібні власник системи й СБ (→ BPMS).
6. Welcome-лист: автоматично чи лише після перегляду кадровиком; що саме «взяти з собою» (зокрема ВОД).
7. Прив'язка облікового запису новачка за робочим email — погодити з ІТ/СБ; чи заповнювати при цьому
   `access.user.employee_id` (зараз не заповнюємо: це зв'язок з `org.person` після синхронізації з 1С).
8. Строк зберігання скасованих і завершених справ — з юристом (SDR-0001).

Технічні ризики: дату виходу вводять вручну до появи HR Admin (можлива розбіжність з наказом у 1С — показуємо обидві,
коли 1С стане доступною); прив'язка за email не спрацює, якщо Keycloak не віддає `email_verified` — тоді лише ручна.

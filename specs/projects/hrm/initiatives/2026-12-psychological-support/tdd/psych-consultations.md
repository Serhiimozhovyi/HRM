---
type: tdd
title: Психологія, зріз 1 — самозапис працівника на консультацію, розклад і картка консультації психолога, ізоляція psych
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/10]
created: 2026-12-09
updated: 2026-12-22
---

# Психологія, зріз 1: консультації — дизайн

Тикета в Jira ще немає; коли з'явиться — перейменувати на `AC-<n>-psych-consultations.md`. PRD немає, вимоги —
[BRD психологічної підтримки](../brd.md) (БВ-1, 2, 3, 8, 9, 10, 13 — частково, див. «Обсяг»), прототип —
[assets/mockup/index.html](../assets/mockup/index.html) (екрани 01, 02, 04). Архітектура —
[RFC](../../2026-12-platform-architecture/rfc.md), розділи 2 (правило 4), 4, 7, 8, 11 («Psychology з SDR-0001
повністю»). Головний документ зрізу — [SDR-0001](../../../sdr/0001-sensitive-data-protection.md); також
[ADR-0005](../../../adr/0005-keycloak-role-matrix.md), [ADR-0006](../../../adr/0006-toggles-settings-secrets.md),
[ADR-0007](../../../adr/0007-ai-via-hooks.md), [ADR-0009](../../../adr/0009-multichannel-notifications.md),
[ADR-0010](../../../adr/0010-modular-monolith.md), [ADR-0011](../../../adr/0011-integration-ports-manual-fallback.md),
[ADR-0013](../../../adr/0013-bff-auth-scoped-tokens.md). Зріз не залежить від зрізу 4 (онбординг).

## Мета і критерій успіху

1. **Самозапис (БВ-13).** Працівник у веб-кабінеті («Підтримка» → «Записатися до психолога») обирає психолога,
   формат (очно / онлайн / телефон) і вільний слот, за бажанням додає опис запиту, приймає згоду на обробку даних
   (БВ-9) і підтверджує. Бачить свої записи, скасовує чи переносить їх. Керівник і HR факту запису не бачать.
2. **Нагадування (БВ-8, частково).** Підтвердження одразу, нагадування за 1 день і за 2 години — email і в застосунку.
   Текст без змісту: «Запис на 15.12.2026 о 10:00 (онлайн). Деталі — у розділі «Мої записи»». Без слова «психолог»,
   без імені психолога, опису запиту й тематики.
3. **Розклад психолога (БВ-1, частково).** Психолог створює слоти (разово або тижневим шаблоном на період), бачить
   день і тиждень із записами, скасовує запис чи позначає «не прийшов».
4. **Картка консультації (БВ-2, БВ-3 без діагнозів, БВ-10).** Створюється із запису або вручну (дзвінок, звернення
   без запису). Дані працівника підтягуються з Org (копія 1С), можна ввести вручну. Нотатки психолога, опис запиту й
   посилання на онлайн-зустріч зашифровані окремим ключем Psychology. Облік первинних і повторних звернень.
5. **Лише психологи (БВ-9).** Картки бачать тільки активні психологи служби; нотатки — автор і головний психолог.
   Адміністратор, HR, керівники, рекрутери, AI-агенти доступу до карток не мають ні в UI, ні через API, ні через роль
   БД `hrm_app`. Кожен перегляд, зміна і пошук пишеться в `psych.access_log`; психолог бачить журнал своїх карток.
6. **Агрегати для HR (БВ-9, БВ-10).** HR і керівництво бачать статистику за підприємствами й період (кількість
   консультацій, унікальних клієнтів, повторних звернень, формати, частки тематик) без імен; групи менше 5 осіб
   (Settings) не показуються.
7. **Ізоляція за SDR-0001 повністю.** Схема `psych` доступна лише ролі `hrm_psych`; власні аудит, журнал доступу,
   outbox і inbox у `psych`; назовні модуля виходять лише сигнали без змісту; Psychology не посилається на
   `AiTasks.Contracts`. Міграції й гранти відтворюють матрицю ролей; тест доводить, що `hrm_app` не читає `psych`.
8. **Ретенція (БВ-9).** Картки старші 3 років (Settings) і пов'язані записи видаляються нічною джобою із записом в
   аудит; лист «до видалення за 30 днів» бачить головний психолог.
9. Перевірки попередніх зрізів лишаються: області видимості, `[Sensitive]`, архітектурні тести, `./build.sh verify`,
   наскрізний сценарій у браузері.

## Як зараз

Після зрізів 0–3 (гілка `main`, перевірено 2026-12-09):

- Модуля Psychology немає; `ModuleCatalog` (`Platform/Hrm.Platform.Web/ModuleCatalog.cs`) — 10 модулів. Тест
  `ModuleGraphRules.Candidate_portal_and_psychology_do_not_reference_ai_tasks` уже чекає модуль `Psychology`.
- **Одна роль БД для Web, Worker і Migrator.** Усі `DbContext` беруть `ConnectionStrings:Hrm`
  (`Platform/Hrm.Platform/Persistence/DbRegistration.cs`); у Local це власник схем `hrm`, у deploy/README — «привілейована
  роль». Міграції Audit видають гранти ролі `hrm_app`, «якщо вона існує». Окремо налаштована лише `hrm_public`
  (`Modules/CandidatePortal/.../Infrastructure/PublicRoleGrants.cs`, виконує `MigrationRunner` через `DatabaseGrants`).
  Отже, ролі `hrm_web`/`hrm_worker` з матриці SDR-0001 ще не відокремлені від власника — без цього ізоляція `psych`
  роллю БД нічого не дає.
- `HrmDbContext` жорстко мапить `OutboxMessages`/`InboxMessages` на `platform.*`, `AuditEntries` — на
  `audit.change_log`; `OutboxDispatcher` працює з `PlatformDbContext` і `platform.outbox_message`, inbox — там же.
- `IFieldProtector` (`Platform/Hrm.Platform/Security/FieldProtector.cs`): AES-GCM з версією ключа, AAD з контекстом,
  blind index з HKDF за призначенням; один ключ `Encryption:FieldKey` на застосунок.
- `audit.access_log` через `IAccessLog` (Audit.Contracts) — у схемі `audit`, яку читає `hrm_app`.
- Notifications: email-черга для зовнішніх одержувачів (`IExternalEmailQueue`) і in-app з обробників подій
  Recruiting/AiTasks. Контракту «повідомити користувача за шаблоном» немає.
- `UserAccess.EmployeeId` пов'язує користувача з `org.person`; контракту Org «картка працівника» (ПІБ, підприємство,
  підрозділ, посада) немає.
- Ролі: `recruiter`, `hiring_manager`, `hrbp`, `security`, `hr_admin`, `it_admin`, `employee`. Призначати можна лише
  ролі, чиї дозволи — підмножина дозволів того, хто призначає.
- Модуля Calendar немає (RFC, розділ 11: з'являється в зрізах 4+).

## Обсяг

**Входить:** БВ-1 (розділи «Головна», «Розклад», «Консультації», «Журнал доступу»), БВ-2, БВ-3 (етап шляху ветерана;
без діагнозів), БВ-8 (власні слоти HRM, нагадування за 1 день і 2 години, перенесення й скасування — без Teams),
БВ-9 (доступ, журнал переглядів і змін, ретенція, згода; без експорту), БВ-10, БВ-13.

**Відкладено:**

| Що | БВ | Куди й чому |
|---|---|---|
| Медичні діагнози ветеранів | БВ-3 | Після висновку юриста про правову підставу (прототип: поле приховане); колонки немає взагалі |
| Психодіагностика й співбесіди кандидатів, висновок «Умовно рекомендовано під відповідальність керівника» | БВ-4, БВ-12 | Зріз психології 2. Картка, коментар і результати — у `psych`; Recruiting отримує лише статус висновку і (якщо погодять) рекомендації для адаптації через порт `IPsychAssessmentStatusSource`, який реалізує Psychology (як `IQuestionnaireStatusSource`). Не плутати з `recruit.security_check.conditional` — це висновок СБ. Потребує відповіді на питання 2 BRD |
| Сеанси БСТ, запис на БСТ, лист очікування | БВ-5, БВ-14 | Зріз 3: та сама модель слотів з місткістю > 1 |
| Тренінги, вебінари, реєстрація, анкета 1–5 | БВ-6, БВ-11, БВ-15 | Зріз 3 |
| Звіти з фільтрами, Excel і PDF, зведений звіт служби | БВ-7, БВ-12 | Зріз 4: експорт з журналом і алертом на масовий експорт (SDR-0001, «Контролі») |
| Синхронізація з Teams, перенесення даних зустрічі, `.ics` | БВ-8 | Коли з'явиться Calendar і доступ до Teams (ADR-0011); в зрізі — лише власні слоти |
| Відеодзвінки | — | Не будуємо; для онлайн-формату психолог вносить посилання на свою зустріч вручну |
| Telegram-бот | БВ-13 | Після погодження ІТ/СБ (ADR-0009, README «Обмеження»); у зрізі — лише десктопний веб |
| Бібліотека матеріалів | БВ-16 | Окремий невеликий зріз без чутливих даних |
| Запис ветеранів без облікового запису HRM | БВ-13 | Разом із Telegram; у зрізі психолог заводить таку картку вручну |
| AI | — | Ніколи (ADR-0007, SDR-0001 п. 9) |

## Сценарії

1. **Запис.** Працівник → «Підтримка» → психолог, формат, дата → вільні слоти → опис (необов'язково) → згода → «Підтвердити».
   Слот стає зайнятим; працівник бачить запис у «Мої записи», отримує підтвердження; психолог — повідомлення
   в застосунку «Новий запис на 15.12 о 10:00» без імені.
2. **Перенесення / скасування працівником** — не пізніше ніж за `psych.booking.cancel-min-hours` до початку; пізніше —
   «зверніться до психолога» (контакт психолога в кабінеті). Перенесення — одна транзакція: старий запис скасовано,
   новий створено.
3. **Нагадування** за 24 год і 2 год (Settings) — один раз на запис і вид, лише для активного запису.
4. **Психолог веде розклад:** шаблон «пн, ср 09:00–13:00 по 50 хв, онлайн/очно, 2026-12-15…2027-01-31» → слоти;
   видаляє вільний слот; скасовує запис (працівник отримує «Запис на … скасовано, оберіть інший час»).
5. **Консультація відбулася:** із запису → «Відкрити картку»: дані працівника з Org (позначка «1С»), тип за
   історією клієнта (перша — первинна, далі — повторна, можна змінити), тематика з класифікатора, етап ветерана,
   тривалість, нотатки. Або «не прийшов».
6. **Звернення без запису:** «Нова консультація» → пошук працівника в Org або ручне введення ПІБ / підприємства /
   посади → картка.
7. **Головний психолог** додає психолога до служби, бачить нотатки колег (з обов'язковою причиною в журналі) і список
   «до видалення за 30 днів».
8. **HR** відкриває «Психологічна служба — статистика»: квартал, свої підприємства (область), агрегати з порогом 5.

## Рішення

### Модуль і процеси

- Модуль `Psychology` (`Modules/Psychology/Hrm.Modules.Psychology` + `.Contracts`), схема `psych`, рядок у
  `ModuleCatalog` після `CandidatePortal`. `Psychology.Contracts` у зрізі містить лише маркер збірки; агрегати для
  кабінету керівника (`IPsychAggregateStats`) з'являться, коли їх потребуватиме Manager Cabinet. Архітектурний тест:
  у Contracts немає типів з полями, що не є числами, датами, кодами довідників і id підприємств.
- **Де працює:** у процесах `Hrm.Web` (ендпоінти `/api/v1/psych/*`) і `Hrm.Worker` (диспетчер outbox Psychology,
  нагадування, ретенція) — так, як записано в SDR-0001 п. 1 («диспетчер Psychology — окремим підключенням
  `hrm_psych`») і RFC, розділ 4 («Psychology має окреме підключення з окремою роллю БД»). `PsychDbContext`
  реєструється з власним рядком `ConnectionStrings:HrmPsych` (роль `hrm_psych`); жоден інший `DbContext` цього рядка не
  отримує (архітектурний тест на `AddHrmDbContext<PsychDbContext>` і тест конфігурації).
- **Чому не окремий хост `Hrm.Psych`.** Сильніше захищає від компрометації всього `Hrm.Web` (зараз RCE у `Hrm.Web` дає
  і рядок `HrmPsych`, і ключ Psychology), але потребує п'ятого образу й деплою на клієнта (ADR-0010 — чотири хости),
  власного BFF і маршрутизації сесії, а від помилок і ін'єкцій в інших модулях захищає так само, як окрема роль БД.
  Для одного-двох психологів і пілоту — у процесі; модуль ізольований так, що його можна винести без змін коду
  (свій `DbContext`, свої таблиці повідомлень, свої секрети, ендпоінти під одним префіксом). Тригер перегляду —
  у новому ADR (нижче).
- **Psychology не використовує спільні Calendar, Files і `audit`.** Факт «працівник X записаний до психолога на час Y»
  сам по собі чутливий; у `calendar` чи `audit.access_log` його читала б роль `hrm_app`. Слоти й записи — у `psych`.
  Це відхід від таблиці модулів RFC («Calendar … використовують: психологія») — див. «Де дизайн відходить».
- Граф модулів (`ModuleGraphRules`): `Psychology → Org` (картка працівника), `Access` (імена психологів, призначення
  ролі психолога), `Notifications` (сигнали), `Settings` (тогли/налаштування — через платформу). Ребер **до**
  Psychology немає (крім майбутнього порту для Recruiting у зрізі 2). `Psychology ↛ AiTasks, Audit, Files, Recruiting`.

### Новий ADR — потрібен

Окремий ADR **ADR-0014 «Psychology: ізоляція в процесах Hrm.Web/Worker окремою роллю БД і окремим ключем»** — бо зріз
(а) свідомо приймає залишковий ризик «компрометація `Hrm.Web` відкриває психологію» замість окремого хоста, (б) відходить
від RFC щодо Calendar/Files/`audit` для психології, (в) вводить правило «ролі психолога не призначає адміністратор».
Прийнятих ADR/SDR він не змінює. Чернетка рішення (оформити шаблоном `templates/adr.md` у тому ж PR):

> - Модуль Psychology виконується в `Hrm.Web` і `Hrm.Worker`; до схеми `psych` ходить лише `PsychDbContext` з
>   рядком `HrmPsych` (роль `hrm_psych`, права лише в `psych`). Роль застосунку `hrm_app` і роль звітів не мають
>   жодних прав у `psych`; Migrator — окрема роль-власник, лише в k8s Job.
> - Ключ шифрування й blind index Psychology — окремі секрети Key Vault; ключ AES виводиться HKDF з доменом `psych`,
>   тож шифротекст іншого модуля не розшифровується ключем психології й навпаки.
> - Слоти, записи, аудит, журнал доступу, outbox/inbox — у `psych`; спільні Calendar, Files, `audit` психологія не
>   використовує. Назовні — лише сигнали без змісту (id запису, дата, формат) і агрегати з порогом.
> - Роль психолога видає головний психолог служби в HRM; першого головного психолога задає конфігурація середовища
>   (PR з рев'ю). Адміністратор може лише деактивувати користувача.
> - Тригери винесення в окремий хост `Hrm.Psych` з власною роллю, секретами й ingress: вимога клієнта чи аудиту;
>   поява зовнішнього доступу до модуля (Telegram, ветерани поза HRM); більше п'яти психологів у клієнта.
> - Залишковий ризик: RCE у `Hrm.Web`/`Hrm.Worker` дає рядок `HrmPsych` і ключ; прийняти — власник продукту.

### Ролі БД і гранти (SDR-0001 п. 1)

| Роль | Хто підключається | Права |
|---|---|---|
| `hrm_migrator` (або наявний власник у Local `hrm`) | лише Hrm.Migrator, рядок `ConnectionStrings:HrmMigrator` (новий; у Local — `hrm`) | власник усіх схем, зокрема `psych` |
| `hrm_app` (у SDR — `hrm_web`/`hrm_worker`, поки одна роль) | Hrm.Web, Hrm.Worker — рядок `Hrm` | DML у всіх схемах модулів, крім `psych`; `audit.*` — `select`, `insert` |
| `hrm_psych` | Hrm.Web, Hrm.Worker — лише `PsychDbContext`, рядок `HrmPsych` | `usage` на `psych`; DML на робочих таблицях `psych`; `psych.change_log`, `psych.access_log` — лише `select`, `insert`; без `__ef_migrations_history`; жодних прав поза `psych` |
| `hrm_public`, `hrm_reports` | як зараз / пізніше | у `psych` — нічого |

- Новий ідемпотентний скрипт `PsychRoleGrants` (модуль Psychology) і платформний `AppRoleGrants` (робочі схеми модулів
  для `hrm_app`, без `psych`), обидва — `DatabaseGrants`, які `MigrationRunner` виконує після міграцій щоразу.
  `PsychRoleGrants` робить `revoke all on schema psych from public`, знімає всі права в `psych` з усіх ролей, крім
  власника й `hrm_psych`, і `alter default privileges … revoke`. Роль створюється без входу, якщо є `CREATEROLE`; інакше —
  DBA за `deploy/README.md` (новий розділ «Роль `hrm_psych`»). Тригери на `change_log` і `access_log` проти `update`/
  `delete` — як в `audit`.
- **Перевірка на старті.** Migrator після грантів перевіряє матрицю (`has_schema_privilege`, `has_table_privilege`):
  `hrm_app` без `usage` на `psych`, `hrm_psych` без прав поза `psych`, жодна з них не власник, не superuser, без
  `BYPASSRLS` і без членства одна в одній; порушення поза Local — деплой падає. `Hrm.Web`/`Hrm.Worker` повторюють
  перевірку під своїми підключеннями: якщо рядок `Hrm` бачить `psych` або `HrmPsych` бачить щось поза `psych`, модуль
  Psychology не стартує (ендпоінти 503 `psych_isolation_broken`, алерт), решта застосунку працює.
- **Local і Testing теж розділені:** docker compose створює `hrm_app` і `hrm_psych` з dev-паролями,
  `Hrm.Web`/`Worker` у Local підключаються як `hrm_app`, Migrator — як `hrm`. Інакше тест ізоляції нічого не доводить.
  Це зачіпає всі модулі (гранти `AppRoleGrants`) — окремий перший PR зрізу.
- `hrm_app` не має прав і на `psych` через `pg_dump`/резервні копії: копії робить DBA власною роллю (див. «Безпека»).

### Платформа: що змінюється

1. `HrmDbContext`: віртуальні `MessagingSchema` (за замовчуванням `platform`) і `AuditSchema` (`audit`) і прапор
   «власні таблиці»: `PsychDbContext` мапить `outbox_message`, `inbox_message`, `change_log` у `psych` і створює їх
   своїми міграціями. Інтерцептор `HrmSaveChangesInterceptor` не змінюється: він уже пише в набори свого контексту.
2. `PsychDbContext.AuditValues = false`: у `psych.change_log` для **усіх** полів пишуться лише назви змінених полів, без
   значень (статус, тематика, формат теж розкривають зміст).
3. `OutboxDispatcher<TContext>`: таблиця outbox/inbox — з контексту; свій реєстр подій. Події Psychology живуть у
   реалізації модуля (не в Contracts) і реєструються лише в реєстрі диспетчера Psychology: платформний диспетчер їх не
   розпізнає, а `platform.outbox_message` їх ніколи не містить (тест). Правило `IdempotencyScope.Owns` діє як є: обробник
   Psychology бере `PsychDbContext` у конструкторі; виклик Notifications.Contracts зберігає свій контекст без inbox.
4. `AddHrmDbContext<T>(…, connectionStringName)` — перевантаження з іменем рядка.
5. Ключі (`IFieldProtector`, keyed-сервіс `"psych"`): секція `Psychology:Encryption` (`FieldKey`, `FieldKeyVersion`,
   `RetiredFieldKeys`, `BlindIndexKey`) — окремі секрети Key Vault `hrm--Psychology--Encryption--*`. `FieldProtector`
   отримує домен: ключ AES версії n = HKDF-SHA256(майстер, info `hrm-field:psych:v{n}`), blind index —
   HKDF(info `hrm-blind-index:psych:{призначення}`). Навіть якщо в конфігурацію помилково покладуть той самий
   майстер-ключ, що й `Encryption:FieldKey`, шифротексти не взаємозамінні. `Hrm.Public` цих секретів не отримує
   (префікс `hrm-public--`). AAD — `psych.<таблиця>:<id>:<поле>`. Ротація — як у платформі (`NeedsRotation`, джоба
   перешифрування — пізніше, рукбук).

### Дані (схема `psych`)

Шифровані поля — `text` з шифротекстом `IFieldProtector["psych"]`, позначені `[Sensitive]`.

| Таблиця | Що | Ключове |
|---|---|---|
| `staff` | Психолог служби | `user_id` (Access), `kind` (`psychologist` / `lead`), `display_name`, `formats text[]`, `office_location`, `about`, `active`, хто й коли додав / деактивував |
| `client` | Клієнт служби (працівник чи ветеран) | `user_hash` (BI `psych-user` від `UserId`, унікальний, null), `person_hash` (BI `psych-person` від `org.person.id`, унікальний, null), `identity_protected` (`{userId, personId}`), `name_protected`, `org_snapshot_protected` (підприємство, підрозділ, посада, джерело `1c`/`manual`), `enterprise_id` (відкрито — для агрегатів), `category` (`employee`/`veteran`), `consent_version`, `consent_at`, `consent_source` (`self`/`psychologist`), `last_activity_at` |
| `slot` | Слот психолога | `staff_id`, `starts_at`, `ends_at` (`timestamptz`), `formats text[]`, `status` (`open`/`blocked`), `xmin` |
| `booking` | Запис | `slot_id`, `client_id`, `format`, `status` (`booked`/`cancelled_by_client`/`cancelled_by_staff`/`held`/`no_show`), `request_protected` (опис запиту), `meeting_link_protected`, `rescheduled_from_id`, `reminded_day_at`, `reminded_2h_at`, `cancelled_at`; унікальний частковий індекс `(slot_id) where status = 'booked'` |
| `consultation` | Картка консультації | `booking_id` (null), `client_id`, `staff_id`, `held_on` (`date`), `starts_at`, `format`, `visit_type` (`primary`/`repeat`), `category`, `topic_code`, `veteran_stage` (`demobilization`/`new_employment`/`adaptation`/`consultation`, null), `duration_min`, `notes_protected`, `status` (`draft`/`final`), `enterprise_id` |
| `topic` | Класифікатор тематик (ADR-0006: міграцією, лише деактивація) | `code`, `title`, `active`, `sort` |
| `access_log` | Журнал доступу Psychology (лише insert) | `user_id`, `staff_kind`, `action` (`view`/`view_notes`/`list`/`search_org`/`create`/`update`/`cancel`/`purge`), `entity_type`, `entity_ids uuid[]`, `reason` (для `view_notes` чужої картки), `ip`, `occurred_at` |
| `change_log`, `outbox_message`, `inbox_message` | Аудит змін і повідомлення модуля | як у `audit`/`platform`, але в `psych` |

- Відкритими в БД лишаються лише дати, статуси, коди довідників, `enterprise_id` і непрозорі id. Зв'язок
  «консультація → конкретна людина» без ключа Psychology не відновлюється: `user_hash`/`person_hash` — HMAC з ключем
  модуля. Підрозділ і посада — лише в шифрованому знімку (у малих підрозділах вони ідентифікують людину).
- `visit_type` за замовчуванням: `primary`, якщо в клієнта немає консультацій `final`, інакше `repeat`.
- Унікальні клієнти й повторні звернення (БВ-10) рахуються за `client_id`.

### API (`/api/v1/psych`, cookie BFF, `Cache-Control: no-store`)

**Працівник** (дозвіл `psych.booking.self`, тогл `psych.self-booking`; клієнт — лише свій, за `user_hash`):

| Ендпоінт | Що |
|---|---|
| `GET /my/consent` | текст і версія згоди (Settings `psych.consent-version`; текст — у коді, підтвердити з юристом) |
| `GET /my/staff` | активні психологи: id, ім'я, формати, «про себе», місце прийому |
| `GET /my/slots?staffId=&format=&from=&to=` | лише вільні слоти в межах `psych.booking.horizon-days`, не раніше ніж за `psych.booking.min-lead-hours` |
| `POST /my/bookings` `{slotId, format, request?, consentVersion}` | 201; 409 `slot_taken`; 422 `consent_required`, `format_not_offered`, `too_late`; 429 `too_many_active` (`psych.booking.max-active`) |
| `GET /my/bookings` | свої записи: дата, час, формат, психолог, посилання на зустріч (онлайн), статус |
| `POST /my/bookings/{id}/cancel`, `POST /my/bookings/{id}/reschedule` `{slotId}` | 422 `too_late_to_change`; чужий запис — 404 |

**Психолог** (дозвіл `psych.workspace` **і** активний рядок `staff`; головний — `kind = lead`):

| Ендпоінт | Що |
|---|---|
| `GET /dashboard` | лічильники (свої), розклад на сьогодні без імен (`today`: час, формат, стан) |
| `GET /schedule?from=&to=&staffId=` | слоти й записи з іменами клієнтів (`access_log.list` з усіма id) |
| `POST /slots`, `POST /slots/pattern` `{weekdays, from, to, times[], durationMin, formats}`, `DELETE /slots/{id}` | лише свої (головний — будь-чиї); слот із записом не видаляється (409 `slot_booked`) |
| `POST /bookings/{id}/cancel`, `/no-show`, `PUT /bookings/{id}/meeting-link` | працівник отримує сигнал «скасовано» / посилання видно в кабінеті |
| `GET /org/employees?q=` | пошук у Org (≥ 3 символи, до 20 результатів), `access_log.search_org` без тексту запиту |
| `POST /consultations` `{bookingId}` або `{clientId}` або `{personId}` або `{manualClient}` | картка `draft`; за записом — лише психолог цього запису (чужий запис — 404, і для головного) |
| `GET /consultations?from=&to=&status=&topic=&staffId=` | список без нотаток |
| `GET /consultations/{id}`, `PUT /consultations/{id}`, `POST /consultations/{id}/finalize` | картка без нотаток; `xmin` |
| `POST /consultations/{id}/notes/read` `{reason?}`, `PUT /consultations/{id}/notes` | нотатки й опис запиту — окремим запитом; чужа картка — лише головному, з `reason` (≥ 10 символів) у тілі, не в URL, інакше 404 (див. «Зміни після рев'ю») |
| `GET /clients/{id}/history` | історія клієнта: дати, типи, етапи ветерана, без нотаток |
| `GET /access-log?entityId=&from=&to=` | журнал своїх карток; головний — увесь |
| `GET /topics` | класифікатор |
| `GET /staff`, `GET /staff/candidates?q=`, `POST /staff` `{userId, kind}`, `PUT /staff/{id}`, `DELETE /staff/{id}` | лише головний (`psych.staff.manage`); пошук користувача — від 2 символів, лише id та ім'я |
| `GET /staff/team`, `GET /staff/me`, `PUT /staff/me` | імена колег для вибору розкладу; власний профіль психолога |
| `GET /retention/pending` | головний: що буде видалено за 30 днів (дати й id, без імен) |

**HR / керівництво** (`psych.stats.read`, тогл `psych.stats`): `GET /stats?period=month|quarter|year&from=` →
по підприємствах області `IDataScope` (`enterprise`/`all`): консультації, унікальні клієнти, повторні, за форматами й
категорією, частки тематик. Будь-яка клітинка з кількістю клієнтів < `psych.stats.min-group` (5) → «< 5», а частки
тематик — лише за ≥ 5 клієнтів у підприємстві; період не коротший за місяць; без розрізу за підрозділом і психологом.

Усі ендпоінти — `.RequirePermission` і `.RequireFeature("psych")`; відповіді на чуже — 404.

### Права й доступ

| Дозвіл | Ролі (міграція Access) | Примітка |
|---|---|---|
| `psych.booking.self` | `employee` | лише власні записи |
| `psych.workspace` | `psychologist` (нова) | ізольований дозвіл; плюс рядок `psych.staff` |
| `psych.staff.manage` | `psych_lead` (нова) | ізольований; плюс `staff.kind = lead` |
| `psych.stats.read` | `hrbp`, `hr_admin` | лише агрегати з порогом |

- **Ізольовані дозволи** (`Permission.Isolated = true`): Access не дає додати їх до іншої ролі в редакторі матриці
  (422 `permission_isolated`), а ролі `psychologist`/`psych_lead` позначені `managed_by = Psychology` — їх не можна
  призначити через адмінку Access. Призначає лише Psychology командою `IModuleRoleAssignments.Set(userId, role, on)`
  (новий контракт Access), коли головний психолог додає чи деактивує психолога.
- **Два замки:** дозвіл в Access **і** активний рядок у `psych.staff`, який може змінити лише роль `hrm_psych`. Якщо
  хтось додасть дозвіл SQL-ем у `access`, без рядка `staff` доступу не буде (і навпаки).
- **Перший головний психолог** — `Psychology:BootstrapLeads` (список `sub` з Keycloak) у `Hrm.Configuration`,
  зміна лише PR з рев'ю; Hrm.Web при старті створює відсутні рядки `staff` і призначає роль, із записом у
  `psych.change_log` і `access_log`. Видалити останнього головного не можна (409).
- **Адміністратор, HR, керівники, рекрутери, СБ** змісту не читають: дозволів немає, ізольовані дозволи їм не видати,
  `audit.read.all` не охоплює `psych.change_log`. IT-адмін може деактивувати користувача (вхід) і вимкнути тогл модуля.
- **Break-glass у застосунку немає.** Якщо служба лишилась без головного психолога — PR у `BootstrapLeads` (рев'ю
  власника) і запис у журналі. Доступ до даних поза застосунком (інцидент, запит суду) — лише за рукбуком: двоє людей,
  роль `hrm_psych` і ключ Psychology, запис в `access_log` вручну; у зрізі — розділ рукбука, не функція.
- Нотатки: автор і головний (з причиною). Метадані картки й розклад — усі активні психологи служби (заміна колеги);
  підтвердити з психологами (питання 1).
- Працівник бачить лише свої записи (не картки й не нотатки); власний опис запиту — так.

### Тогли й налаштування (ADR-0006)

Тогли (вимкнені; Local вмикає Migrator): `psych` (модуль: ендпоінти, джоби, пункти меню), `psych.self-booking`,
`psych.reminders`, `psych.stats`, `psych.retention` (вмикається разом із модулем поза Local; вимкнення — лише
тимчасово, пише попередження в журнал щодня).

Settings: `psych.booking.horizon-days` 30, `psych.booking.min-lead-hours` 2, `psych.booking.cancel-min-hours` 2,
`psych.booking.max-active` 2, `psych.slot.default-minutes` 50, `psych.reminder.offsets-minutes` `[1440, 120]`,
`psych.stats.min-group` 5, `psych.retention.years` 3, `psych.retention.notice-days` 30,
`psych.cancelled-booking-retention-days` 90, `psych.consent-version` `1`, `notify.care-retention-days` 30.

Конфігурація (не БД): `ConnectionStrings:HrmPsych`, `ConnectionStrings:HrmMigrator`, `Psychology:Encryption:*`,
`Psychology:BootstrapLeads`. Без `HrmPsych` або ключів поза Local модуль не стартує (503), решта працює.

### Події, джоби й повідомлення

- Події Psychology (лише `psych.outbox_message`, payload — id і вид): `psych.booking-created`, `psych.booking-cancelled`
  (`By = client|staff`), `psych.booking-rescheduled`, `psych.reminder-due` (`Kind = day|2h`).
- Диспетчер Psychology — джоба Worker `psych-outbox-dispatch` (щохвилини, тогл `psych`), `OutboxDispatcher<PsychDbContext>`.
  Обробник читає запис у `psych` (якщо його вже скасовано — нічого), розшифровує `identity` і викликає новий контракт
  Notifications `IUserNotifications.Send(userIds, templateCode, model, dedupeKey)`: модель — лише `date`, `time`,
  `format`; `dedupeKey = psych:<bookingId>:<kind>` (ідемпотентність без inbox у `notify`). Це і є «сигнал без змісту»:
  у `notify` потрапляють одержувач, код шаблону, дата, час, формат — і нічого більше.
- Шаблони (міграція Notifications, коди `care.*`): `care.booking-confirmed`, `care.booking-cancelled`,
  `care.booking-rescheduled`, `care.reminder`, `care.staff-new-booking`, `care.staff-booking-cancelled`. Тексти без
  «психолог», «консультація», імен, тематик і опису; тема листа — «Нагадування про запис» / «Запис підтверджено».
  Посилання — на `/care/bookings` і `/psych/schedule` без id. Канали: email і в застосунку (ADR-0009); Telegram — пізніше.
- Notifications видаляє повідомлення `care.*` (in-app і листи) через `notify.care-retention-days`; тест на тексти:
  жоден шаблон `care.*` не містить змінних, крім `date`, `time`, `format`.
- Джоби Worker: `psych-reminders` (кожні 5 хв: записи `booked`, у яких настав час нагадування й `reminded_*_at`
  порожнє → подія й позначка в одній транзакції), `psych-retention` (щодня 02:30 Київ), обидві з `PsychDbContext`.
- **Ретенція:** картки, у яких `held_on` старше `psych.retention.years`, видаляються фізично разом із записом;
  скасовані записи — через 90 днів; клієнт без карток і записів — видаляється; `access_log` і `change_log` — через той
  самий строк від запису. Аудит видалення — рядок `purge` з кількістю й id. Головний бачить список за 30 днів; legal
  hold у зрізі немає (питання 3).

### Фронтенд (`talent-os`, лише десктоп)

- **Кабінет працівника, `/care`** (ліниво, модуль `care`): «Записатися до психолога» (екран 04 прототипу без БСТ,
  вебінарів і бібліотеки), «Мої записи». Плашка «Керівник і HR не бачать вашого запису».
- **Робочий простір психолога, `/psych`** — окрема навігація з позначкою «конфіденційний розділ» (екрани 01, 02):
  Головна, Розклад (тиждень, шаблон слотів), Консультації (список, фільтри), Картка консультації (нотатки
  завантажуються кнопкою «Показати нотатки», блок «Хто бачить цю картку» і журнал), Клієнт (історія), Журнал доступу,
  Склад служби (головний). Пункти «Кандидати», «БСТ», «Тренінги», «Бібліотека», «Звіти» не показуються.
- **HR**: сторінка «Психологічна служба — статистика» в розділі звітів.
- Дані психології не кешуються в `localStorage`/`sessionStorage`, сховища очищаються при виході з маршруту `/psych`;
  нотатки не потрапляють у заголовок вкладки й історію; автозбереження нотаток — лише на сервер.

## Безпека й ПД (зіставлення з SDR-0001)

| SDR-0001 | Як виконано |
|---|---|
| п. 1 Ролі БД | `hrm_psych` лише `psych`; `hrm_app` без `psych`; Migrator — окремою роллю; перевірка матриці при деплої й старті |
| п. 2 Шифрування полів | Нотатки, опис запиту, посилання, ім'я, знімок Org, ідентичність — AES-GCM ключем Psychology (окремий секрет, HKDF-домен `psych`), AAD з таблицею, id і полем; зв'язок з людиною — лише HMAC |
| п. 3 Ізоляція | Власні `change_log`, `access_log`, outbox/inbox у `psych`; без Files/Calendar/`audit`; події не виходять з модуля; назовні — сигнал (одержувач, дата, час, формат) і агрегати з порогом; Contracts без ПД; без AI (тест) |
| п. 4 Логи й аудит | `psych.change_log` без значень жодних полів; тіла запитів `/api/v1/psych` не логуються; у логах лише id; `Include Error Detail` лише в Local |
| п. 5 Журнал доступу | Кожен перегляд картки, нотаток, розкладу з іменами, пошук в Org, зміна, скасування, видалення → `psych.access_log` у тій самій транзакції; психолог бачить його в UI. Експорту в зрізі немає |
| п. 6 Область | Працівник — лише свої записи; психолог — свої слоти й записи, картки служби; HR — підприємства своєї області; чуже → 404 |
| п. 8 Ретенція | 3 роки від дати консультації, нічна джоба, аудит без ПД |
| п. 9 AI | `Psychology ↛ AiTasks.Contracts` (наявний тест стає реальним); типів задач Psychology немає |
| ADR-0005 «керівник — лише статус» | Для консультацій керівник не бачить навіть факту; статус — лише для кандидатів (зріз 2) |

- **Резервні копії.** PITR містить лише шифротекст `psych` (ключ — у Key Vault, не в копії). Видалене ретенцією живе
  в копіях до кінця вікна PITR (≤ 35 днів) — зазначити в політиці обробки; відновлення копії в іншому середовищі без
  ключа Psychology змісту не розкриває. Тест відновлення — раз на квартал (RFC, розділ 10), включно з `psych`.
- **Ключі:** доступ до секретів `hrm--Psychology--*` у Key Vault — лише керована ідентичність Web/Worker і двоє
  адміністраторів; ротація — рукбук.
- **Залишкові ризики:** компрометація `Hrm.Web`/`Worker` (ADR-0014); метадані сигналів у `notify` (факт якогось
  «запису» в певний час) — пом'якшено нейтральним текстом і 30-денною ретенцією; `enterprise_id` і дати відкриті.

## Розглянуті підходи

- **Окремий хост `Hrm.Psych`** — див. «Модуль і процеси»; лишається тригером в ADR-0014.
- **Окрема БД** — SDR-0001 відхилив для старту; переглянути на вимогу клієнта чи аудиту.
- **Спільний модуль Calendar для слотів психолога** — факт запису потрапив би в схему, яку читає `hrm_app`.
- **`audit.access_log` для психології** — той самий аргумент; плюс одна транзакція з `psych` неможлива з двома ролями.
- **Подія в `platform.outbox_message` для повідомлень** — потрібен `insert` для `hrm_psych` поза `psych`; натомість
  обробник Psychology викликає контракт Notifications у тому ж процесі.
- **Шифрувати все, агрегати рахувати в пам'яті** — обсяги дозволяють, але `enterprise_id` потрібен для SQL-агрегатів і
  майбутніх подань `reports`; підрозділ шифруємо.
- **Підзадача-ключ від `Encryption:FieldKey` через HKDF без окремого секрету** — простіше, але компрометація
  платформного ключа відкриває психологію; окремий секрет плюс HKDF-домен.

## Де дизайн відходить від BRD / RFC

- RFC, розділ 2: Calendar і Files не використовуються психологією (власні слоти в `psych`, файлів у зрізі немає).
- RFC, розділ 8: повідомлення Psychology йдуть не через подію в `platform.outbox_message`, а через виклик контракту
  Notifications з обробника власного outbox.
- SDR-0001, п. 1: `hrm_web` і `hrm_worker` поки одна роль `hrm_app`; `hrm_migrator` з'являється в цьому зрізі.
- SDR-0001, п. 5: журнал доступу психології — `psych.access_log`, а не `audit.access_log`.
- БВ-8: без Teams; нагадування email і в застосунку (Telegram — пізніше). БВ-13: лише веб-кабінет.
- БВ-9 «журнал експорту» — разом з експортом у зрізі 4.

## Розгортання і відкат

1. PR 1 (платформа): `hrm_migrator`/`hrm_app` у Local і CI, `AppRoleGrants`, перевантаження `AddHrmDbContext`,
   схеми повідомлень і аудиту в `HrmDbContext`, `OutboxDispatcher<T>`, домени `IFieldProtector`. Усі тести зрізів 0–3
   мають пройти під `hrm_app`.
2. PR 2 (модуль): міграції `psych`, Access (ролі, дозволи, `Isolated`, `managed_by`), Notifications (шаблони `care.*`,
   `IUserNotifications`), Org (`IEmployeeDirectory.Search`/`GetCard`), Settings; `PsychRoleGrants`; фронтенд; ADR-0014.
3. PredProd/Prod: DBA створює `hrm_migrator`, `hrm_app`, `hrm_psych` (deploy/README), секрети
   `hrm--ConnectionStrings--HrmPsych`, `hrm--ConnectionStrings--HrmMigrator`, `hrm--Psychology--Encryption--*`,
   `Psychology:BootstrapLeads` — PR у `Hrm.Configuration`. Перевірка під `hrm_app`:
   `select count(*) from psych.consultation;` → `permission denied`.
4. Вимкнення — тогл `psych` (дані лишаються, джоба ретенції в Worker працює під власним тоглом). Міграції лише додають.
   Відкат PR 1 неможливий без повернення спільної ролі — тому PR 1 спершу на PredProd.

## Перевірка

- **Юніт:** доменні правила слотів і записів (межі часу, перенесення, ліміти, `visit_type`), домен HKDF (шифротекст
  `psych` не розшифровується платформним протектором і навпаки, AAD іншого запису → помилка), blind index призначень
  `psych-user`/`psych-person`, поріг агрегатів, рендер шаблонів `care.*` лише з `date`/`time`/`format`.
- **Інтеграційні (Testcontainers, Web/Worker під `hrm_app` + `hrm_psych`, Migrator під власником):**
  1. Під `hrm_app` `select` з будь-якої таблиці `psych` → `permission denied`; під `hrm_psych` — `recruit`, `org`,
     `audit`, `notify`, `platform`, `psych.__ef_migrations_history` → `permission denied`; `update`/`delete`
     `psych.access_log` і `change_log` → помилка.
  2. Зламана матриця (тест видає `hrm_app` `usage` на `psych`) → Migrator падає поза Local; Web повертає 503
     `psych_isolation_broken` на `/api/v1/psych/*`, інші модулі працюють.
  3. Сирі значення в БД: нотатки, опис, посилання, ім'я, знімок — шифротекст; `user_hash` не дорівнює платформному
     blind index того самого значення; `psych.change_log` не містить значень полів.
  4. Повний цикл запису: два паралельні `POST /my/bookings` на один слот → один 201, один 409; ліміт активних;
     скасування за межею часу → 422; перенесення атомарне.
  5. Нагадування: рівно одне повідомлення кожного виду; скасований запис нагадувань не отримує; текст листа й in-app
     не містить імені психолога, опису й тематики; `platform.outbox_message` не містить подій `psych.*`.
  6. Права: `hr_admin`, `it_admin`, `hiring_manager`, `security`, `recruiter` → 404/403 на всіх ендпоінтах психолога і
     `/my/*` чужого запису; психолог без рядка `staff` → 404; рядок `staff` без дозволу → 403; додати `psych.workspace`
     до ролі `it_admin` у редакторі → 422 `permission_isolated`; призначити роль `psychologist` через адмінку → 422.
  7. Нотатки чужої картки: психолог → 404; головний без причини → 422, з причиною → 200 і рядок `view_notes` з `reason`.
  8. Журнал доступу: кожен `GET` картки, нотаток, розкладу з іменами, пошук Org → рядок у `psych.access_log` в тій
     самій транзакції; `audit.access_log` не отримує жодного рядка Psychology.
  9. Агрегати: підприємство з 4 клієнтами → «< 5», без часток тематик; HR з областю одного підприємства не бачить
     інших; немає розрізу за підрозділом і психологом.
  10. Ретенція: картка старша 3 років і її запис видалені, свіжа — ні; рядок `purge`; повідомлення `care.*` старші 30
      днів видалені в `notify`.
  11. Bootstrap: `BootstrapLeads` створює головного один раз; видалити останнього головного → 409.
- **Архітектурні:** нові ребра графа; `Psychology ↛ AiTasks, Audit, Files, Recruiting`; ніхто не посилається на
  `Hrm.Modules.Psychology`; Contracts без ПД; події Psychology не в глобальному реєстрі; `PsychDbContext` — єдиний з
  рядком `HrmPsych`; кожен ендпоінт `/api/v1/psych` — з дозволом і тоглом.
- **Наскрізно в браузері (Playwright):** головний (bootstrap) додає психолога → психолог створює шаблон слотів →
  працівник записується онлайн → лист у Mailpit без змісту → психолог додає посилання → працівник бачить його в «Мої
  записи» → психолог відкриває картку, вносить тематику й нотатки → журнал показує перегляди → HR бачить «< 5» →
  `it_admin` не бачить пункту «Психологічна служба» і отримує 404 за прямим URL.
- `./build.sh verify` зелений; `openapi/hrm.json` оновлено.

## Відхилення від дизайну під час реалізації

- **Ендпоінти:** додано `GET /staff/me`, `PUT /staff/me` (власний профіль психолога), `GET /staff/team` (імена колег для
  розкладу), `PUT /staff/{id}`; деактивація — `DELETE /staff/{id}` замість `POST /staff/{id}/deactivate`; історія клієнта —
  `GET /clients/{id}/history`. Дії над записом (скасувати, «не прийшов», посилання) — лише психолог запису й головний; для
  колег — 404 (безпечніше з двох читань «метадані й розклад бачать усі психологи»).
- **Історія клієнта з `psych.names-on-demand` (2026-12-14, Q-283):** звичайний психолог бачить тему й етап ветерана лише власних
  консультацій; у консультаціях колег ці поля `null`. Головний — усе; без тогла — як було (метадані всім психологам, Q-43).
- **Назви DTO:** елемент історії клієнта — `ConsultationHistoryItemDto` (а не `HistoryItemDto`: ім'я конфліктувало в OpenAPI
  з історією іншого модуля).
- **503:** недоступність модуля (немає рядка `HrmPsych`, некоректні ключі, порушена матриця ролей) — 503 `psych_unavailable` /
  `psych_isolation_broken` на **кожному** ендпоінті `/api/v1/psych`, однаково: сервіси модуля (`PsychDbContext`, протектор
  ключа `psych`) створюються ліниво, тож прив'язка параметрів не падає з 500 раніше за фільтр 503; тогли `psych*` не
  вмикаються. Джоби Worker (`psych-outbox-dispatch`, `psych-reminders`, `psych-retention`) у такому разі пропускаються з
  попередженням у журналі, без винятку. Порядок: дозвіл (403) → тогл (404) → доступність (503).
- **Нотатки:** причина перегляду чужих нотаток передається в тілі `POST …/notes/read`, не в `GET …/notes?reason=`.

## Зміни після рев'ю

Незалежне рев'ю коду зрізу (2026-12-09). Усі пункти виправлено в PR зрізу, на кожен — тест.

1. **Сигнали `care.*` у спільному аудиті.** Рядки `notify.inbox_item`/`notify.email_outbox` з шаблоном `care.*` писались у
   `audit.change_log` (одержувач, код шаблону, посилання, ключ `psych:{bookingId}:…`) — їх читають `hr_admin`/`it_admin`
   через `audit.read.all`, і без строку зберігання. Тепер `HrmDbContext.ShouldAudit` — у `NotificationsDbContext` такі рядки
   не аудитуються взагалі; ключ дедуплікації — непрозорий HMAC ключем Psychology від (id запису, вид, одержувач)
   (`care:<hmac>`, призначення blind index `psych-notify`), тож id запису в `notify` не потрапляє, а ключі клієнта й
   психолога різні.
2. **Відкритий UserId працівника в `psych`.** `created_by`/`updated_by` і `change_log.user_id` у `psych` — лише id психолога
   служби (`psych.staff.id`, `staff:<id>`), для дій клієнта — `null` / `client`, для системи — `null` / `system`
   (`HrmDbContext.StampUser`/`AuditUser`, `PsychDbContext.StaffActor` ставить `PsychGate`). `psych.access_log` для дій
   клієнта: `user_id = null`, без IP, `subject_hash` = HMAC `psych-user`. Тест перебирає всі колонки `uuid`/`text`/масиви
   всіх таблиць `psych` і шукає відкриті UserId і `org.person.id` працівника.
3. **IDOR картки за записом.** `POST /consultations {bookingId}` — лише психолог цього запису; головний теж не відкриває
   картку за чужим записом (інакше став би автором і бачив опис запиту без причини в журналі).
4. **Bootstrap головного.** `Psychology:BootstrapLeads` читається лише з JSON-файлів `Hrm.Configuration`
   (`ReviewedConfiguration`, той самий підхід, що й юридичний замок AI); Key Vault і змінні середовища ігноруються з
   попередженням. Діє лише коли в службі немає жодного активного головного (під advisory-замком), у `access_log` — HMAC sub
   (`psych-subject`), не `Guid.Empty`, і попередження в журнал застосунку. `deploy/README.md` виправлено (не Key Vault).
5. **Гранти `psych`.** `PsychRoleGrants` знімає права (схема, таблиці й колонки, послідовності, функції) з **кожної** ролі з
   записом ACL у `psych` (`aclexplode`), окрім власника й `hrm_psych`. Матриця (`RoleMatrix`) додатково падає, якщо інша роль
   має ACL у `psych` (зокрема типові права) чи членство в `hrm_psych`, якщо `hrm_app`/`hrm_psych` — члени власника схеми,
   мають `CREATEROLE`/`SUPERUSER`/`BYPASSRLS` чи членство в `pg_read_all_data`/`pg_write_all_data`.
6. **Налаштування, що послаблюють захист** (Settings пише `hrm_app`): жорсткі нижні межі в коді — `psych.retention.years`
   ≥ 3, `psych.stats.min-group` ≥ 5, `psych.cancelled-booking-retention-days` ≥ 90; `psych.purge_logs` сама не приймає строк
   менше 3 років (міграція `ReviewFixes`).
7. **Обхід порогу в статистиці.** Повторні звернення — клітинка з порогом (ховається й мала група «лише первинних»);
   додаткове приховування: якщо в розрізі (формат, категорія, тематики) прихована рівно одна клітинка, ховається й наступна
   найменша; періоди — лише календарні (місяць, квартал, рік від початку); квартал чи рік (і окрема клітинка) не
   показується, якщо прихований місяць чи квартал усередині можна отримати як «період мінус видимі підперіоди». API:
   `repeat` став `StatCell`.
8. **Самозапис після картки психолога.** Якщо психолог раніше завів клієнта за особою Org, самозапис того самого працівника
   знаходить клієнта за `person_hash` і прив'язує `user_hash` та ідентичність (раніше — 500 на унікальному індексі); якщо
   особа вже прив'язана до іншого облікового запису — 409 `client_conflict`.
9. **Ретенція.** Запис, що лишився `booked` через `psych.booking.auto-no-show-days` (7) днів після початку без картки, стає
   `no_show` і далі йде під ретенцію; доставлені `psych.outbox_message` і `psych.inbox_message` видаляються через 30 днів;
   дата консультації (`held_on`, від неї рахується ретенція) не в майбутньому й, якщо є запис, не далі ±1 дня від нього.
10. **503 однаково** — див. «Відхилення».
11. **Причина в URL** — `POST …/notes/read` з тілом (фронтенд оновлено).
12. **Гонки й застарілі сигнали.** «Останній головний» перевіряється під advisory-замком; обробники подій не надсилають
    «підтверджено», «перенесено» й нагадування для запису, що вже не `booked` (повідомлення про скасування — завжди).
13. **Гранти `hrm_app` — allow-list:** схеми модулів з `ModuleCatalog` і платформні (`MigrationRunner.ExtraSchemas`:
    `hangfire`), власник яких — роль мігратора; ізольовані — ніколи. Новий модуль отримує гранти реєстрацією в каталозі,
    схема, створена вручну чи іншою роллю, — ні.
14. **Ролі й секрети.** Міграція `ManagedRoles` один раз знімає призначення ролі `psychologist`, зроблені до закріплення ролі
    за модулем (не потоком головного); неефективний `alter default privileges … in schema … revoke` прибрано (нові функції
    закриває `revoke … on all functions` при кожному запуску). Hrm.Migrator не завантажує з Key Vault
    `hrm--Psychology--*` і `hrm--ConnectionStrings--HrmPsych` (LocalSeeder шифрування не потребує).

Фронтенд: пошук користувача для додавання до складу служби (`GET /staff/candidates`), розклад на сьогодні на головній,
клітинка «повторні» з порогом, нотатки через `POST`.

**Залишкові ризики після рев'ю:** різниця запитів одного й того самого поточного (незавершеного) періоду в різні дні
розкриває денні прирости — повністю закриється лише знімками завершених періодів (зріз звітів); верхньої межі строків
ретенції в коді немає (продовжити зберігання може будь-хто з правом писати `settings.setting`).

## Доповнення 2026-12-22: календар, день психолога, перенесення, матеріали

### Додати в календар (БВ-14)

- `GET /psych/my/bookings/{id}/calendar` і `GET /psych/my/groups/{id}/calendar` віддають файл `.ics` для чинного власного запису й для заходу з
  підтвердженим місцем. Чужий запис, лист очікування чи пропозиція дають 404, неактивний запис 409.
- Календарями часто діляться, тому в події лише назва «Зустріч», час і «Подробиці у вашому кабінеті HRM»; немає спеціаліста, теми, назви заходу,
  місця й посилання. Подію позначено приватною, файл зветься `zustrich.ics`.
- UID події є HMAC першого запису в ланцюжку перенесень: повторне додавання після перенесення оновлює ту саму подію, а id запису назовні не виходить.
- Рядок журналу `export` (дія клієнта) зберігається до відповіді, збій дає 503.
- Спільний будівник файлу `CalendarFile` лежить у `Hrm.Platform`; ним користується й Recruiting. Тексти подій кожен модуль задає сам.

### День психолога й перенесення запису психологом (БВ-8)

- Щоранку після `psych.reminder.staff-time` (типово 08:00, змінюється в налаштуваннях) психолог отримує в застосунку й на пошту одне повідомлення:
  дата, кількість зустрічей і час першої. Імен, тем і слів про службу немає. Джоба та сама (`psych-reminders`); тогл `psych.staff-reminder`
  увімкнено міграцією, але він діє лише разом із `psych` і `psych.reminders`. Записи, зроблені після часу нагадування, не рахуються: про них приходить
  окреме повідомлення «Новий запис».
- `GET /psych/bookings/{id}/move-slots` і `POST /psych/bookings/{id}/move`: психолог переносить свій запис (головний будь-який) на інший вільний слот
  того самого психолога в тому ж форматі. Опис запиту й посилання переходять до нового запису. Меж самозапису немає.
- Працівник отримує одне нейтральне повідомлення про новий час (`care.booking-rescheduled`), без окремого «скасовано». Якщо переніс головний,
  психолог запису дізнається про старий і новий час.
- Telegram-каналу для користувачів у системі немає (Q-126), тож повідомлення йдуть лише в застосунок і на пошту.

### Бібліотека матеріалів (БВ-16)

- Таблиця `psych.material`: вид, тема з наявного довідника, назва, короткий опис, текст, посилання (лише https), файл. Стани: чернетка,
  опубліковано, в архіві (з архіву можна опублікувати знову). Опублікувати порожній матеріал не можна.
- Психолог: сторінка `/psych/materials`, ендпоінти `/psych/materials…` з дозволом `psych.workspace`. Матеріали спільні для служби: змінює будь-який
  психолог, зміни пишуться в `psych.access_log`.
- Працівник: сторінка `/care/materials`, `GET /psych/my/materials` і `POST /psych/my/materials/file` з наявним дозволом `psych.booking.self`; лише
  опубліковане. Хто що читав, не фіксується ніде, і сторінка про це каже. Тому тема й відкритий матеріал не потрапляють і в адресу.
- Файли (pdf, docx, jpg, png, з антивірусом) зберігає модуль Files: [ADR-0033](../../../adr/0033-psych-materials-files.md), proposed. Відео й аудіо
  додають посиланням. Тогл `psych.materials` вимкнено міграцією до рішення за Q-369.

## Ризики й відкриті питання

Питання перенесено в спільний [список відкритих питань](../../../open-questions.md#психологічна-підтримка) (Q-43–Q-52; Q-08
— ретенція, Q-40 — психодіагностика кандидатів).

1. **Нотатки колег:** чи бачать психологи служби метадані й розклад одне одного, і чи бачить головний нотатки
   колег (з причиною)? Припущення — так; підтвердити з психологами.
2. **Згода й правова підстава:** текст згоди працівника, усна згода при картці психолога, медичні діагнози (БВ-3) —
   висновок юриста. Власник продукту.
3. **Ретенція (питання 3 BRD):** від дати консультації чи останнього звернення клієнта; автоматично чи з
   підтвердженням; чи потрібен legal hold. Припущення — автоматично за 3 роки від дати консультації з
   30-денним попередженням.
4. **Поріг агрегатів** 5 (прототип) і хто з HR бачить статистику (`hrbp`, `hr_admin` — припущення).
5. **Чи бачить HR факт запису** — у зрізі ні (прототип); підтвердити.
6. **Психодіагностика кандидатів (питання 2 BRD):** рекрутер і керівник бачать лише висновок чи ще рекомендації для
   адаптації — блокує зріз 2.
7. **Залишковий ризик in-process (ADR-0014)** — прийняти власнику продукту; і хто — перший головний психолог
   (`BootstrapLeads`).
8. **Окрема роль Migrator** зачіпає всі модулі; потрібен DBA для PredProd/Prod до релізу зрізу.
9. Політика скасування (2 год), горизонт запису (30 днів), ліміт активних записів (2) — припущення, підтвердити з
   психологами. Формулювання повідомлень — з психологами й комунікаціями (питання 4 BRD).
10. Ветерани без облікового запису HRM і канал Telegram — окремий зріз після погодження ІТ/СБ.

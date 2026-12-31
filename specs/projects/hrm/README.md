# HRM (Talent OS)

HR-платформа для всіх HR-ролей: рекрутинг і ATS, онбординг і офбординг, кадрові події з 1С і DocNet, військовий
облік, контроль ФОП, HR-аналітика, кабінет керівника, розвиток, психологічна підтримка, підтримка ветеранів.
Робоча назва — Talent OS. Продукт будується так, щоб його можна було продавати іншим компаніям.

| | |
|---|---|
| Репозиторій коду | `Serhiimozhovyi/hrm` (GitHub, поки локальний проєкт; потім переноситься в Agrichain) |
| Бізнес-процеси | AI BPMS (`Serhiimozhovyi/AI_BPMS`) |
| AI-агенти | AgriChain Агенти (`Serhiimozhovyi/agrichain-agents-platform`) |
| Jira | ще немає |
| Власники технічних рішень (RFC, ADR, SDR, TDD) | Serhii Mozhovyi; з 2026-12-09 технічне рев'ю й злиття PR доручено Claude (merge = затвердження) |
| Прототип | https://claude.ai/artifact/C57bRzq8ZFn4WcKYwbxzLh (загальний); по ініціативах — `initiatives/*/assets/mockup/index.html`, генератор `tools/mockups/` |
| План розробки | https://claude.ai/artifact/1hwH9SdTeREyaQqLi7HsDf (станом на 2026-12-09 застарів: порядок робіт — розділ 11 RFC архітектури) |

Відкриті питання: [open-questions.md](open-questions.md)

## Ініціативи

Кожна відповідає ТЗ відділу. Усі BRD — чернетки, зібрані з ТЗ; спонсорів і відкриті питання треба підтвердити з
відділами.

| Тека | Що | Документи | Статус |
|---|---|---|---|
| [`2026-12-recruiting-ats`](initiatives/2026-12-recruiting-ats/brd.md) · [прототип](initiatives/2026-12-recruiting-ats/assets/mockup/index.html) | Заявка на підбір, ATS, AI-відбір, календар, листи, карта найму, аналітика | BRD, прототип, [TDD зрізу 1](initiatives/2026-12-recruiting-ats/tdd/candidates-pipeline.md), [TDD зрізу 3](initiatives/2026-12-recruiting-ats/tdd/recruiting-ai.md), [TDD API для інтерфейсу найму](initiatives/2026-12-recruiting-ats/tdd/recruiting-ui-api.md), [TDD запису співбесід і публікації на сайтах](initiatives/2026-12-recruiting-ats/tdd/interview-recording-job-boards.md), [доповнення: погодження оферу](initiatives/2026-12-recruiting-ats/brd-offer-approval.md) + [TDD](initiatives/2026-12-recruiting-ats/tdd/offer-approval.md) | BRD draft, TDD in-dev |
| [`2026-12-candidate-questionnaire`](initiatives/2026-12-candidate-questionnaire/brd.md) · [прототип](initiatives/2026-12-candidate-questionnaire/assets/mockup/index.html) | Електронна анкета кандидата з передачею в 1С | BRD, прототип, [TDD зрізу 2](initiatives/2026-12-candidate-questionnaire/tdd/candidate-questionnaire.md), [доповнення: поля ТЗ 2/ТЗ 3](initiatives/2026-12-candidate-questionnaire/brd-personal-sheet-gaps.md) + [TDD анкети v2](initiatives/2026-12-candidate-questionnaire/tdd/questionnaire-fields-v2.md) | BRD draft, TDD in-dev |
| [`2026-12-onboarding-offboarding`](initiatives/2026-12-onboarding-offboarding/brd.md) · [прототип](initiatives/2026-12-onboarding-offboarding/assets/mockup/index.html) | Preboarding, робоче місце, випробувальний термін, exit-процес | BRD, прототип, [TDD зрізу 4](initiatives/2026-12-onboarding-offboarding/tdd/onboarding-plan.md), [TDD звільнення](initiatives/2026-12-onboarding-offboarding/tdd/offboarding.md), [TDD контролю справ](initiatives/2026-12-onboarding-offboarding/tdd/case-control.md), [TDD наміру звільнитися](initiatives/2026-12-onboarding-offboarding/tdd/leave-intent.md) | BRD draft, TDD in-dev |
| [`2026-12-hr-admin-automation`](initiatives/2026-12-hr-admin-automation/brd.md) · [прототип](initiatives/2026-12-hr-admin-automation/assets/mockup/index.html) | Кадрові події, військовий облік, ФОП, якість даних 1С, HR-метрики | BRD, прототип, [TDD зрізу 1](initiatives/2026-12-hr-admin-automation/tdd/hr-deadlines-military.md), [TDD зрізу 2](initiatives/2026-12-hr-admin-automation/tdd/hr-metrics-payroll.md), [TDD зрізу 3](initiatives/2026-12-hr-admin-automation/tdd/hr-events-orders.md), [доповнення HR-метрик](initiatives/2026-12-hr-admin-automation/tdd/hr-metrics-gaps.md), [контроль ФОП](initiatives/2026-12-hr-admin-automation/tdd/payroll-control.md) | BRD draft, TDD in-dev |
| [`2026-12-manager-cabinet`](initiatives/2026-12-manager-cabinet/brd.md) · [прототип](initiatives/2026-12-manager-cabinet/assets/mockup/index.html) | Кабінет керівника з питань HR | BRD, прототип, [TDD зрізу 1](initiatives/2026-12-manager-cabinet/tdd/manager-home.md), [TDD зрізу 2](initiatives/2026-12-manager-cabinet/tdd/manager-team-absences.md), [TDD зрізу 3](initiatives/2026-12-manager-cabinet/tdd/manager-requests.md), [TDD eNPS, КРІ й календаря](initiatives/2026-12-manager-cabinet/tdd/engagement-kpi-agenda.md) | BRD draft, TDD in-dev |
| [`2026-12-people-development`](initiatives/2026-12-people-development/brd.md) · [прототип](initiatives/2026-12-people-development/assets/mockup/index.html) | Кабінет навчання, автопризначення курсів, нагадування, наступники | BRD, прототип, [TDD зрізу 1](initiatives/2026-12-people-development/tdd/learning-assignments.md), [TDD зрізу 2](initiatives/2026-12-people-development/tdd/rules-reserve-idp.md), [доповнення BRD ТЗ 8](initiatives/2026-12-people-development/brd-tz8-mandatory-training.md), [TDD зрізу 3 (ТЗ 8)](initiatives/2026-12-people-development/tdd/mandatory-training-cycle.md), [TDD зрізу 4 (оцінка 360)](initiatives/2026-12-people-development/tdd/assessment-360.md) | BRD draft, TDD in-dev |
| [`2026-12-psychological-support`](initiatives/2026-12-psychological-support/brd.md) · [прототип](initiatives/2026-12-psychological-support/assets/mockup/index.html) | Модулі «Психолог» і «Користувач» | BRD, прототип, [TDD зрізу 1](initiatives/2026-12-psychological-support/tdd/psych-consultations.md), [TDD зрізу 2](initiatives/2026-12-psychological-support/tdd/candidate-assessments.md), [TDD зрізу 3](initiatives/2026-12-psychological-support/tdd/group-events.md), [TDD R-PS](initiatives/2026-12-psychological-support/tdd/reporting-export.md) | BRD draft, TDD in-dev |
| [`2026-12-veterans-agent`](initiatives/2026-12-veterans-agent/brd.md) · [прототип](initiatives/2026-12-veterans-agent/assets/mockup/index.html) | AI-агент новин для військовослужбовців і ветеранів; супровід ветеранів | BRD, прототип, [TDD зрізу 1](initiatives/2026-12-veterans-agent/tdd/veterans-support.md) | BRD draft, TDD in-dev |
| [`2026-12-everyday-usability`](initiatives/2026-12-everyday-usability/brd.md) | Зручність щоденної роботи: картка працівника, списки підбору, імена у «Вхідних», навігація | BRD, [TDD списків і навігації](initiatives/2026-12-everyday-usability/tdd/people-lists-navigation.md), [TDD передачі роботи й звітів](initiatives/2026-12-everyday-usability/tdd/handoffs-and-reports.md) | BRD draft, TDD in-dev |
| [`2026-12-platform-architecture`](initiatives/2026-12-platform-architecture/rfc.md) | Архітектура Talent OS: контекст, модулі, дані, інтеграції, безпека; каркас рішення | RFC, [TDD каркаса](initiatives/2026-12-platform-architecture/tdd/platform-skeleton.md), [TDD прогалин API для UI v4](initiatives/2026-12-platform-architecture/tdd/ui-api-gaps.md) | RFC closed, TDD in-dev |

## Рішення (ADR)

| № | Рішення | Статус |
|---|---|---|
| [0001](adr/0001-standalone-app-processes-in-bpms.md) | Окремий застосунок зі своїм HRM API; процеси виконує AI BPMS | accepted |
| [0002](adr/0002-own-skeleton-harvest-kit-patterns.md) | Власний каркас .NET 10 + Angular за патернами Harvest і KIT, без ABP і форку | accepted |
| [0003](adr/0003-postgresql.md) | PostgreSQL | accepted |
| [0004](adr/0004-tenant-per-deployment.md) | Один клієнт — один деплой, як у KIT | accepted |
| [0005](adr/0005-keycloak-role-matrix.md) | Вхід через Keycloak, права — матриця ролей | accepted |
| [0006](adr/0006-toggles-settings-secrets.md) | Тогли в БД, Settings, Key Vault, довідники міграціями | accepted |
| [0007](adr/0007-ai-via-hooks.md) | AI лише через хуки агентів | accepted |
| [0008](adr/0008-1c-api-exchange-read-first.md) | 1С — обміни через API, спочатку лише читання | accepted |
| [0009](adr/0009-multichannel-notifications.md) | Мультиканальні повідомлення через адаптери | accepted |
| [0010](adr/0010-modular-monolith.md) | Модульний моноліт: модуль на схему, чотири хости, межі в тестах | accepted |
| [0011](adr/0011-integration-ports-manual-fallback.md) | Зовнішні системи через порти; ручна заглушка, поки немає доступу | accepted |
| [0012](adr/0012-allowed-libraries.md) | Лише дозвільні ліцензії; без MediatR, AutoMapper, PDFsharp | accepted |
| [0013](adr/0013-bff-auth-scoped-tokens.md) | BFF з cookie для SPA; токени агентів на одну задачу | accepted |
| [0014](adr/0014-psychology-isolation-in-process.md) | Психологія ізольована в Hrm.Web/Worker окремою роллю БД і ключем | accepted |
| [0015](adr/0015-account-lifecycle-contract.md) | Обліковий запис HRM вимикає модуль-власник процесу через контракт Access; окремі коміти й наздоганяння | accepted |
| [0016](adr/0016-process-engine-port.md) | Порт IProcessEngine у модулі Processes: однокроковий ручний рушій із вхідними HRM, AI BPMS за тоглом, результат подією | accepted |
| [0017](adr/0017-military-records-in-hradmin.md) | Військовий облік — дані HR Admin з окремим портом імпорту, а не копія Org; юридичний замок тогла | accepted |
| [0018](adr/0018-lms-port-in-development.md) | Порт ILmsGateway у модулі Development: HRM володіє призначенням, LMS — курсом і проходженням; ручний адаптер — імпорт і експорт записів | accepted |
| [0019](adr/0019-platform-idempotency-keys.md) | Ідемпотентність POST через `Idempotency-Key`: платформна таблиця й фільтр ендпоінта, відповідь зберігається зашифрованою | proposed |
| [0020](adr/0020-military-service-feed-for-veterans.md) | Veterans дізнається про мобілізацію й демобілізацію з HR Admin лише вузьким запитом `IMilitaryServiceFeed` для одного споживача, без статусу в подіях | accepted |
| [0021](adr/0021-compensation-module-payroll-data.md) | Дані оплати праці (зараз діапазони й знімки окладів, згодом бюджет ФОП і нарахування) — новий модуль Compensation (схема `comp`), назовні лише агрегати | accepted |
| [0022](adr/0022-hr-metrics-monthly-snapshots-in-reports.md) | HR-метрики — модуль Reports над щомісячними знімками в `reports`, заповненими через контракти; закриття місяця заморожує лише довідники, датовані факти перераховуються; без читання чужих схем і грошових сум | accepted |
| [0023](adr/0023-learning-triggers-from-org-placement-diff.md) | Тригери автопризначення навчання (прийом, переведення, керівник) Development визначає звіркою власного знімка основного місця роботи з Org (щодня й після імпорту), з підтвердженням масових змін, а не подіями інших модулів | accepted |
| [0024](adr/0024-psych-candidate-conclusion-port.md) | Висновок психодіагностики кандидата — єдині персональні дані, що виходять зі схеми `psych`: Recruiting читає його наживо через порт `Recruiting.Contracts`, який реалізує Psychology, з журналом доступу, без копії в `recruit` і без AI | accepted |
| [0025](adr/0025-hr-events-journal-onec-docnet-ports.md) | Кадрова подія — журнал обробки наказу в HR Admin без власних погоджень; прийом і звільнення — зі стрічки справ Onboarding (pull); 1С і DocNet — внутрішні порти з ручним адаптером «пакет + позначка»; підтвердження — звіркою з копією Org | accepted |
| [0026](adr/0026-psych-group-participation-in-psych.md) | Групові заходи психслужби й участь у них — у `psych`, а не в Development чи спільному календарі; опитування анонімне за даними | proposed |
| [0027](adr/0027-psych-feedback-vote-unlinkability.md) | Анонімне опитування: токен і голос в окремих транзакціях, черга-накопичувач і пакетне перемішане перенесення; id заходу не в шляху | proposed |
| [0029](adr/0029-assessment-360-anonymity.md) | Оцінка 360: модель компетенцій — дані, а не код; оцінки колег і підлеглих лише групою від порога; відповідь окремо від факту «відповів», перемішування при закритті | proposed |
| [0031](adr/0031-payroll-aggregates-and-hierarchical-suppression.md) | Контроль ФОП у Compensation: лише зведені нарахування з кількістю отримувачів, малі групи ховаються для всього дерева одразу, AI-аналіз — тип задачі Compensation | accepted |
| [0028](adr/0028-questionnaire-field-level-security.md) | Анкета кандидата — поля лише для служби безпеки в розділах загального доступу (відомості про судимість) | accepted |
| [0030](adr/0030-psych-candidate-single-card-strictest.md) | Одна картка кандидата з двома процедурами — назовні виходить один, найсуворіший із переданих висновків | accepted |
| [0032](adr/0032-server-pdf-pdfpig.md) | PDF на сервері — PdfPig із вбудованим шрифтом для файлів, чий хеш пишеться в журнал | accepted |
| [0033](adr/0033-salary-check-hradmin-to-compensation.md) | HR Admin питає Compensation про новий оклад — контракт ISalaryCheck віддає лише коди, без сум | accepted |
| [0034](adr/0034-reward-statement-in-compensation.md) | «Ваша загальна винагорода» живе в Compensation, а навчання віддає Development через порт | accepted |
| [0035](adr/0035-psych-materials-files.md) | Файли бібліотеки матеріалів психологічної підтримки зберігає модуль Files, і лише їх: виняток з ADR-0014, читання не журналюється | proposed |
| [0036](adr/0036-outlook-calendar-port.md) | Співбесіди в Outlook: порт календаря, одна службова скринька, сповіщення після відповіді календаря; до доступу — заглушка | accepted |
| [0037](adr/0037-interview-recording.md) | Запис співбесіди: згода як умова, стирання за відкликанням і строком, огляд AI без оцінки | proposed |
| [0038](adr/0038-job-board-port.md) | Публікація вакансій: порт на кожен сайт, черга з повторами, ручний шлях поруч | proposed |
| [0040](adr/0040-engagement-module-enps-anonymity.md) | Модуль Engagement: eNPS без зв'язку голосу з людиною, приховані малі групи, план заходів, КРІ посад, особистий календар | accepted |
| [0041](adr/0041-leave-intent-confidential.md) | Намір звільнитися: звернення читає лише HRBP підрозділу, не керівник і не кадровик | accepted |
| [0042](adr/0042-telegram-channel-port.md) | Telegram: порт бота в Notifications, прив'язка чату одноразовим кодом, білий список повідомлень; до погодження ІТ і СБ — заглушка | proposed |

## Рішення з безпеки (SDR)

| № | Рішення | Статус |
|---|---|---|
| [0001](sdr/0001-sensitive-data-protection.md) | Захист чутливих даних; психологія ізольована, шифрування полів | accepted |

## Обмеження продукту

- Лише десктопний веб; для мобільних сценаріїв — Telegram-бот (після погодження ІТ/СБ), запасний канал — email.
- Повідомлення мультиканальні (ADR-0009): на старті email, Telegram, у застосунку; WhatsApp, Viber, SMS — адаптерами, коли буде погоджений доступ.
- 1С — обміни через API; на першому етапі HRM лише забирає дані (ADR-0008). DocNet може бути доступний пізно: заглушки, імпорт файлів, ручне підтвердження.

## Post-mortem

| Дата | Що | Тикет |
|---|---|---|

## Рев'ю

- [Відповідність коду вимогам BRD, 2026-12-22](reviews/2026-12-22-brd-review.md)
- [Повне коло: вимоги, меню, Fable і рада, 2026-12-31](reviews/2026-12-31-full-round-review.md)

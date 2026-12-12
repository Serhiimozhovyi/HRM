# Коло 6. Закриття P1 флоу ролей HRM

## 1. Підсумок

- Шість рядків із §3.12 мають робочий проміжний шлях, зокрема спільний флоу ІТ та АГВ.
- Порядок усієї черги СБ і сортування задач ІТ/АГВ за строком лишаються залежностями API.
- Керівник одержує сигнал про бронювання за окремим тоглом. Адресна картка повідомлення має власний дозвіл і аудит перегляду.
- Відповідальний одержує сигнал за правом ескалації. Якщо доступу до задачі бракує, дата й підрозділ дають змогу передати сигнал військово-обліковому столу.
- F-401 потребує серверного джерела адресних сигналів, яке прибирає старий строк після продовження.

**P1 дизайну немає — дизайн флоу закрито.**

## 2. Проміжні флоу P1

| P1 | Закриває P1 дизайну | Доказ | Мінімальна правка, якщо «ні» |
|---|---|---|---|
| Рекрутер · F-004 | Так | Реєстр виділяє основний найм за SLA серед видимих активних. Картка кандидата повертає доступні найми з вакансією та етапом, тому рекрутер може явно вибрати потрібний. [SearchCandidates.cs:124](../../src/backend/Modules/Recruiting/Hrm.Modules.Recruiting/Application/Search/SearchCandidates.cs#L124) · [Candidates.cs:32–50](../../src/backend/Modules/Recruiting/Hrm.Modules.Recruiting/Application/Candidates.cs#L32) | — |
| Керівник · F-010/F-013 | Так | Автор заявки одержує пункт у своїй черзі в дозволеній області. Після його рішення на цьому етапі пункт зникає. Ручна оцінка прив’язана до найму через чинний контракт оцінок. Адресат розгляду й автоматична задача оцінки чекають R3-1/R3-2. [RecruitingActionSource.cs:46](../../src/backend/Modules/Recruiting/Hrm.Modules.Recruiting/Infrastructure/RecruitingActionSource.cs#L46) · [hrm.json:2312](../../src/backend/openapi/hrm.json#L2312) | — |
| СБ · F-301 | Так | СБ опрацьовує подані анкети в отриманій порції. Є фільтр статусу й поле `SubmittedAt` для локального сортування. За 100 рядків підпис пояснює межу. Давніші анкети можуть лишитися поза порцією до серверного сортування за поданням перед обмеженням вибірки. [StaffHandlers.cs:20](../../src/backend/Modules/CandidatePortal/Hrm.Modules.CandidatePortal/Application/StaffHandlers.cs#L20) · [StaffHandlers.cs:144](../../src/backend/Modules/CandidatePortal/Hrm.Modules.CandidatePortal/Application/StaffHandlers.cs#L144) | — |
| Кадровик · F-014 | Так | Картка найму може знайти й відкрити видиму справу за `applicationId`. Порожній результат означає, що прив’язаної справи серед доступних немає. Ручне створення доступне в розділі адаптації за чинним правом. Команда поля прив’язки не приймає. [Cases.cs:95](../../src/backend/Modules/Onboarding/Hrm.Modules.Onboarding/Application/Cases.cs#L95) · [Cases.cs:153](../../src/backend/Modules/Onboarding/Hrm.Modules.Onboarding/Application/Cases.cs#L153) | — |
| ІТ, АГВ · F-104 | Так для обох | Черга фільтрує за призначенням та областю ролі, об’єднує задачі адаптації й виходу та сортує за ID. Вид і строк показуємо в отриманій порції з підписом межі. Для решти є чинний список із курсором. [Tasks.cs:434](../../src/backend/Modules/Onboarding/Hrm.Modules.Onboarding/Application/Tasks.cs#L434) · [hrm.json:7977](../../src/backend/openapi/hrm.json#L7977) | — |
| Відповідальний за військовий облік · F-401 | Так | Адресний текст уже містить дату і підрозділ. За дозволеної задачі відповідальний переходить до неї. За недоступної задачі він може передати сигнал військово-обліковому столу. Обліковець має власну чергу відкритих задач за областю та призначенням. [20261210145620_HrControlTemplates.cs:23](../../src/backend/Modules/Notifications/Hrm.Modules.Notifications/Migrations/20261210145620_HrControlTemplates.cs#L23) · [ControlAccess.cs:89](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlAccess.cs#L89) · [HrAdminActionSource.cs:110](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/HrAdminActionSource.cs#L110) | — |

## 3. F-401. Адресний сигнал строку бронювання

### 3.1. Чинний флоу сповіщень

Військові повідомлення залежать від тогла й юридичного допуску. Обробник використовує адресатів збереженого кроку та шаблони каналів. У дзвіночку видно заголовок, тіло й час. Клік позначає повідомлення прочитаним і переходить за відносним посиланням. За наявності адреси і шаблону ставиться лист у чергу. Лист повторює зміст із доданою приміткою про автоматичне формування. У шаблон підставляється той самий відносний шлях. SMTP передає тіло як звичайний текст із цим шляхом. [Email.cs:31–38](../../src/backend/Modules/Notifications/Hrm.Modules.Notifications/Infrastructure/Email.cs#L31) [ControlServices.cs:195](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlServices.cs#L195) · [HrControlHandlers.cs:59](../../src/backend/Modules/Notifications/Hrm.Modules.Notifications/Application/HrControlHandlers.cs#L59) · [OnboardingHandlers.cs:58](../../src/backend/Modules/Notifications/Hrm.Modules.Notifications/Application/OnboardingHandlers.cs#L58) · [notification-bell.ts:24](../../src/frontend/projects/talent-os/src/app/layout/notification-bell.ts#L24) · [notification-bell.ts:73](../../src/frontend/projects/talent-os/src/app/layout/notification-bell.ts#L73) · [hrm.json:516](../../src/backend/openapi/hrm.json#L516).

| Поріг і адресат | Текст у дзвіночку й email за типовим шаблоном | Куди веде |
|---|---|---|
| **14 · керівник**. За ввімкненого `hr-military.manager-notice` і знайденого облікового запису керівника. | «Закінчується строк бронювання працівника». Тіло називає підрозділ і дату, радить звернутися до військово-облікового столу й додає «Деталі» зі шляхом. | `/hr-control/notices/{deadlineId}`. Без права читати військовий запис адресат може відкрити аудитовану картку повідомлення за `hradmin.deadline.notice`, якщо він серед адресатів і потрібні тогли ввімкнено. Картка повертає ПІБ, посаду, підрозділ, вид і дату за окремим чинним дозволом. |
| **7 · відповідальний**. За `hradmin.military.escalation` в області підрозділу. | «Увага: строк бронювання скоро закінчується». Тіло називає підрозділ, дату, кількість днів на момент формування і повідомляє, що задачу ще не опрацьовано. Це статичний текст шаблону. Планувальник для порогу 7 не вимагає відкритої задачі. | `/military/tasks/{taskId}`. В Angular вхід вимагає `hradmin.military.read` і `hradmin.military.handle`, сервер картки перевіряє область обробки та допуск. Саме право ескалації переходу не дає. |

[20261210145620_HrControlTemplates.cs:21](../../src/backend/Modules/Notifications/Hrm.Modules.Notifications/Migrations/20261210145620_HrControlTemplates.cs#L21) · [ControlSettings.cs:139](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlSettings.cs#L139) · [DeadlineJobs.cs:345](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/DeadlineJobs.cs#L345) · [DeadlineJobs.cs:388](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/DeadlineJobs.cs#L388) · [ControlRecipients.cs:21](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlRecipients.cs#L21) · [ControlLogic.cs:17](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlLogic.cs#L17) · [ControlViews.cs:99](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlViews.cs#L99) · [hrm.json:6172](../../src/backend/openapi/hrm.json#L6172) · [hrm.json:6488](../../src/backend/openapi/hrm.json#L6488) · [app.routes.ts:70](../../src/frontend/projects/talent-os/src/app/app.routes.ts#L70) · [military.routes.ts:12](../../src/frontend/projects/talent-os/src/app/modules/military/military.routes.ts#L12).

**Стан до F-401.** У дзвіночку й листі лишити самодостатній текст «Строк бронювання до {дата} · {підрозділ}. Зверніться до військово-облікового столу». Для 7 прибрати твердження про стан задачі з шаблону й замінити шлях до задачі в листі підказкою відкрити HRM. Якщо прав для маршруту бракує, прибрати дію переходу в дзвіночку. Якщо захист маршруту відправив на `/forbidden` або сервер повернув 403/404 після переходу, показати «Деталі недоступні» з тією самою підказкою, без причини відмови чи даних запису. Для старого листа або сповіщення підписати дату як відому на момент надсилання. Позначка прочитання змінює лише повідомлення. Захист маршруту вже веде на `/forbidden`, а чинні картки мають стани 403/404. [guards.ts:17–25](../../src/frontend/projects/talent-os/src/app/core/auth/guards.ts#L17) [notice-card.ts:49](../../src/frontend/projects/talent-os/src/app/modules/hr-control/notice-card.ts#L49) · [task-card.ts:157](../../src/frontend/projects/talent-os/src/app/modules/hr-control/task-card.ts#L157) · [hrm.json:536](../../src/backend/openapi/hrm.json#L536).

### 3.2. Мінімальна потреба до API

| Що має отримати головна | Правило |
|---|---|
| Ідентичність і підпис | Непрозора ідентичність версії строку та ключ адресного порогу 14 або 7. Назва «Строк бронювання», дата закінчення, підрозділ. Під час наздоганяння порогів сервер має розрізняти адресні пороги. Чинний планувальник зберігає найменший поріг зі спільними адресатами. Число днів до дати не замінює поріг. [ControlLogic.cs:17](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlLogic.cs#L17) · [DeadlineJobs.cs:411](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/DeadlineJobs.cs#L411) |
| Видимість | Лише адресат відповідного порогу з чинною підставою бачити сигнал. Для 14 — адресований керівник за ввімкненого тогла, для 7 — адресований відповідальний із чинною областю ескалації. Для обох обов’язковий допуск військового модуля. При втраті підстави рядок зникає. |
| Актуальність | Сервер розрізняє чинний, замінений і закритий строк. В актуальній вибірці тільки чинні для адресата сигнали. Якщо строк минув, але ще актуальний, показати стан «Прострочено». Після фіксації продовження або закриття через зникнення джерела старий рядок зникає з наступного читання. Новий з’являється за власним адресним порогом. Прочитання повідомлення на актуальність не впливає. [DeadlineJobs.cs:309](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/DeadlineJobs.cs#L309) · [DeadlineJobs.cs:357](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/DeadlineJobs.cs#L357) |
| Безпечна дія | Без права читання військового запису рядок містить дату, підрозділ і підказку звернутися до військово-облікового столу. Без ПІБ, посади, військового статусу, реквізитів, ID чи посилання військового запису. За наявності окремого права в області сервер може дати дозволений перехід, а ціль повторно перевіряє право. [ControlAccess.cs:98](../../src/backend/Modules/HrAdmin/Hrm.Modules.HrAdmin/Application/Control/ControlAccess.cs#L98) · [hrm.json:6312](../../src/backend/openapi/hrm.json#L6312) |

### 3.3. Критерії приймання

**Майбутній PR F-401**

1. **Дано** чинний строк і адресні пороги 14 та 7, у тому числі після наздоганяння, **коли** керівник і відповідальний відкривають головні, **тоді** кожен бачить один рядок свого порогу з датою й підрозділом. Сторонній користувач, адресат із відкликаною областю та керівник із вимкненим тоглом 14 відповідного рядка не бачать.
2. **Дано** одержувача без права читання військового запису, **коли** він отримує сигнал на головній, **тоді** відповідь і рядок містять лише дозволені відомості та контактний крок із §3.2. У користувача з дозволеним переходом прямий запит цілі після відкликання права також не відкриває деталі.
3. **Дано** актуальний сигнал, **коли** сервер заміщує старий строк після продовження або закриває його після зникнення джерела, **тоді** після повторного читання старого рядка немає. Новий рядок виникає лише після власного порогу. Прочитання сповіщення окремо від цієї зміни рядок не прибирає.

**Проміжний флоу · PR 3**

1. **Дано** адресата порогу 14 без права читання військового запису, **коли** він читає сповіщення, **тоді** бачить дату, підрозділ і підказку без персональних даних. Якщо доступна адресна картка, відкривається лише вона. Якщо тогл або право відкликано, лишається нейтральний стан без даних запису.
2. **Дано** адресата порогу 7 з правом ескалації, **коли** він читає сигнал або відкриває старе посилання, **тоді** текст повідомлення містить дату й підрозділ без твердження про стан задачі. Без дозволу на задачу є нейтральна підказка звернутися до столу. За чинних дозволів відкривається картка задачі з актуальним серверним станом.

## 4. Питання до замовника

Нових питань немає.

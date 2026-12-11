---
type: tdd
title: Дві прогалини API для прототипу інтерфейсу v4 — «Нагадати виконавцям» у звільненні й атомарне збереження налаштувань
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: []
created: 2026-12-11
updated: 2026-12-11
---

# Прогалини API для прототипу v4 — дизайн

Тикета в Jira ще немає. Зріз лише бекендовий: `src/frontend`, `design/` і `prompts/` не змінюються. Вимоги — з
`design/ui-v4/NOTES.md` (гілка `main`), пункти 7 і 8: у звільненні кнопку «Нагадати виконавцям» прибрано, бо API немає, а
налаштування зберігаються атомарно «ще немає API». Контекст: [TDD звільнення](../../2026-12-onboarding-offboarding/tdd/offboarding.md),
[ADR-0019](../../../adr/0019-platform-idempotency-keys.md), [ADR-0006](../../../adr/0006-toggles-settings-secrets.md).

## Мета і критерій успіху

1. Кадровик натискає «Нагадати виконавцям» у справі звільнення, і виконавці відкритих пунктів обхідного листа отримують
   нагадування (застосунок і email) тим самим конвеєром, що решта сповіщень звільнення. Можна вибрати підмножину пунктів.
   У відповіді видно, скільки пунктів і людей охоплено, у історії справи є запис.
2. Адміністратор зберігає форму налаштувань одним запитом: кілька тоглів і значень або застосовуються всі, або жоден.
   Помилки валідації повертаються по ключах. Паралельна зміна того самого елемента дає 409, а не мовчазне перезаписування.

## Як зараз

Стан гілки `main` на 2026-12-11.

- Нагадування звільнення лише автоматичні: джоба `onboarding-reminders` шле `offboarding.task-due-soon` і
  `task-overdue` за строком (`Domain/ChecklistTask.cs`, `RaiseDueSoon`, `RaiseOverdue`). Ручного виклику немає.
- Settings (`Modules/Settings`): `GET /settings/toggles` і `PUT /settings/toggles/{key}` (дозволи `settings.toggle.read`,
  `settings.toggle.write`). `PUT` перевіряє `IFeatureGuard` усіх модулів лише при вмиканні (юридичний замок AI, заглушки
  BPMS і LMS, військовий облік) і зберігає без версії. Значення `settings.setting` модулі читають через `ISettings`, а
  **записувати їх через API не можна: лише міграцією**. Рядків 108, типів і меж у коді немає (нижню межу, як
  `offboarding.analytics-min-group` ≥ 5, кожен модуль тримає у своєму читанні).
- Усі сутності мають тіньовий `xmin` як версію рядка (`HrmDbContext`), аудит-перехоплювач пише по рядку в
  `audit.change_log` на кожну змінену сутність.

## Не цілі

- Редагування всіх 108 налаштувань: у зрізі модулі оголошують лише ті, що потрібні екрану налаштувань (див. нижче);
  решту додають у тому ж PR, що й екран.
- Окремі дозволи `settings.setting.read/write` і `offboarding.case.remind` (Q-140, Q-142): беремо наявні.
- Нагадування кандидатам, новачкам чи користувачам поза звільненням; нагадування погоджувачам пунктів у статусі
  «чекає погодження» (Q-141).
- Зміна `PUT /settings/toggles/{key}` (лишається як є, зворотна сумісність).

## Рішення

### 1. «Нагадати виконавцям»

`POST /api/v1/offboarding/cases/{id}/remind`, `operationId = remindExitAssignees`, тогли `onboarding` і `offboarding`.

| | |
|---|---|
| Дозвіл | `offboarding.case.manage` в області підрозділу справи (`ExitAccess.LoadForManage`). Чужа чи неіснуюча справа — 404; без дозволу — 403; працівник справи — 404 (самодії заборонені) |
| Тіло | `{ taskIds?: guid[] }`; порожнє чи `null` — усі відкриті пункти; до 100 id |
| Ідемпотентність | `.WithIdempotency(required: false)`: повтор із тим самим `Idempotency-Key` віддає ту саму відповідь. Природний захист (ADR-0019, п. 7) — ліміт частоти й `xmin` справи |
| Ліміт | Не частіше ніж раз на `offboarding.remind-cooldown-hours` (Settings, 4 за замовчуванням, межі 1–72) **на справу**, а не на кадровика. Інакше 429 `remind_rate_limited` із `Retry-After` (секунди) і `nextAllowedAt` |
| Помилки | 409 `case_closed` (справу закрито чи скасовано); 409 `remind_nothing_to_send` (немає відкритих пунктів із виконавцем; ліміт не витрачається); 422 `remind_task_unknown` (серед `taskIds` є пункт не цієї справи: чужий не відрізняється від неіснуючого) |

**Кого вважаємо виконавцем.** Лише пункти зі статусом `open`. Роль → користувачі ролі в підрозділі справи (`IAccessDirectory`),
**без працівника, що звільняється**, навіть коли він має ту саму роль. Керівник → `manager_user_id` пункту. Працівник →
лише його власні пункти (`assignee_kind = leaver`). Пункт без адресата (немає користувачів ролі, не призначено керівника
чи обліковий запис працівника) рахується в `skippedNoRecipient`, не відкритий — у `skippedNotOpen`.

**Відповідь `200`** (`ExitReminderResultDto`): `reminderId`, `sentAt`, `nextAllowedAt`, `tasksReminded`, `assigneesReminded`,
`recipients`, `skippedNotOpen`, `skippedNoRecipient`, `assignees[]` (`kind`, `role?`, `userId?`, `userName?`, `tasks`,
`recipients`). `recipients` — кількість людей на момент запиту; фактичну адресу Notifications визначає під час доставки.

**Дані.** `onboard.exit_case.last_reminded_at timestamptz null` (міграція `ExitReminders`): час останнього ручного нагадування.
Ліміт перевіряється разом із записом цього поля в одному `SaveChanges` з перевіркою `xmin` справи: два паралельні запити
не пройдуть обидва (другий отримує 409 `concurrent_update` після повтору й 429). Історія — запис `assignees_reminded` у
`exit_case_event` (`reminderId`, id пунктів, кількості; без назв, ПІБ і причин).

**Подія й сповіщення.** `ExitCase.RemindAssignees` піднімає інтеграційну подію `offboarding.assignees-reminded`
(`OffboardingAssigneesReminded`: `CaseId`, `DepartmentId`, `ReminderId`, `Targets[]` = `TaskId`, `AssigneeKind`,
`AssigneeRole?`, `AssigneeUserId?`) в outbox тієї ж транзакції. Подія несе лише id й коди. Підписник у Notifications
(`OffboardingAssigneesRemindedHandler`) через `ILeaverContactDirectory` бере ПІБ, посаду, підрозділ, останній день і лише
досі відкриті пункти (новий метод `OpenTasks`), визначає адресатів так само, як вище (роль без працівника), групує пункти
по людині й шле **одне повідомлення на людину** (шаблон `offboarding.assignees-reminded`, канали `inapp` і `email`,
міграція Notifications `OffboardingReminders`). Ключ дедуплікації `offboarding.assignees-reminded:{caseId}:{reminderId}`
містить id справи, тож ретенція скасованої справи (`OffboardingCasePurged`) прибирає ці повідомлення. У тексті немає
категорії й коду причини, коментарів, рекомендації щодо повторного найму й відповідей анкет (SDR-0001); назви пунктів
беруться з шаблону обхідного листа.

### 2. Атомарне збереження налаштувань

Налаштувань поки не можна було ні читати списком, ні писати, тому додаємо мінімум у стилі модуля: перелік і пакетне
збереження.

**Оголошення.** `IModule.Settings` (за замовчуванням порожній) повертає `SettingDefinition(Key, Title, Type, Default, Min?,
Max?, MaxLength)`; хост збирає `SettingCatalog`. Типи: `Int`, `Decimal`, `Bool`, `Time` (`HH:mm`), `Text`, `IntList`
(`30,14,7`). `Min`/`Max` — жорсткі межі, а не підказка (так поріг малих груп звільнення не опускається нижче 5, а
`recruiting.bulk-max` не перевищує 500). Через API редагуються лише оголошені ключі; решта лишається в БД (помилка `setting_not_found` по ключу в пакеті). У зрізі оголошено: `offboarding.*` (6 ключів, у т. ч. новий
`offboarding.remind-cooldown-hours`), `onboarding.remind-before-days`, `onboarding.escalate-after-days`,
`recruiting.bulk-max`, `recruiting.views-max-per-user`. Архітектурний тест вимагає унікальних ключів, назви й проходження
власної перевірки значенням за замовчуванням.

**Читання.** `GET /api/v1/settings/values` (`listSettings`, `settings.toggle.read`) → `{ toggles[], settings[] }`. Тогли
як у `GET /settings/toggles` плюс `version`. Налаштування: `key`, `title`, `module`, `type`, `value`, `default`,
`isDefault` (рядка немає), `min`, `max`, `version`. `GET /settings/toggles` теж віддає `version`.

**Пакет.** `POST /api/v1/settings/batch` (`applySettingsBatch`, тогл `settings.batch` (увімкнено за замовчуванням, архітектурне правило вимагає `RequireFeature`), `settings.toggle.write`, `.WithIdempotency(required: false)`).

```json
{ "toggles":  [ { "key": "recruiting.bulk", "enabled": true, "version": 3 } ],
  "settings": [ { "key": "offboarding.remind-cooldown-hours", "value": "6", "version": 2 } ] }
```

`version` — з `GET /settings/values` (версія рядка `xmin`; 0 — рядка ще немає, його створює пакет). Порядок обробки:

1. **Перевірка кожного елемента без змін у БД:** ключ відомий, ключ не повторюється, тип і межі значення, а для тоглів, що
   вмикаються (стан змінюється), — усі `IFeatureGuard` (юридичний замок AI Tasks, заглушки BPMS і LMS, військовий облік).
   Будь-яка помилка → **422 `settings_batch_invalid`** з `errors[]` = `{ kind: toggle|setting, key, code, message }`
   (коди: `toggle_not_found`, `setting_not_found`, `duplicate_key`, `setting_invalid_value`, `setting_below_min`,
   `setting_above_max`, `setting_too_long` і коди замків, наприклад `ai_pd_not_approved`). Нічого не змінено.
2. **Версії:** розбіжність хоча б одного елемента → **409 `settings_version_conflict`** з
   `conflicts[]` = `{ kind, key, expectedVersion, currentVersion }`. Нічого не змінено, навіть несуперечливі елементи.
3. **Застосування:** одним `SaveChanges` (одна транзакція) з оригінальним `xmin` кожного рядка. Паралельна зміна між
   перевіркою й записом дає той самий 409. Незмінені значення не пишуться (ні версії, ні журналу). Журнал
   `audit.change_log` — по записі на кожен змінений рядок (створення рядка — `create`).

Відповідь `200`: `{ toggles[], settings[], changed }` з новими версіями. Максимум 100 елементів; порожній пакет — 422
`settings_batch_empty`. Значення нормалізуються (`" 007 "` → `7`, `TRUE` → `true`, `30, 14` → `30,14`).

Метод `POST`, а не `PUT`: ADR-0019 (п. 8) і архітектурний тест дозволяють `Idempotency-Key` лише на `POST`.
`PUT /settings/toggles/{key}` лишається для одиничної зміни.

### Права, дані, міграції

| Що | Де |
|---|---|
| Нові дозволи | немає; `offboarding.case.manage`, `settings.toggle.read`, `settings.toggle.write` |
| Міграція Onboarding `ExitReminders` | `exit_case.last_reminded_at` |
| Міграція Notifications `OffboardingReminders` | шаблони `offboarding.assignees-reminded` (`inapp`, `email`) |
| Міграція Settings `SettingsBatchSeed` | `offboarding.remind-cooldown-hours = 4` і тогл `settings.batch` (`on conflict do nothing`) |
| Нові тогли | `settings.batch` (seed міграцією Settings, увімкнено): вимикає лише пакетний ендпоінт; `PUT /settings/toggles/{key}` лишається. Для нагадування діють `onboarding` і `offboarding` |

## Розглянуті підходи

- **Ліміт у таблиці ідемпотентності чи в пам'яті.** Відхилено: ключ не обов'язковий, а ліміт діє на справу для всіх
  кадровиків і переживає перезапуск. Поле справи з `xmin` — єдине місце правди.
- **Подія на кожен пункт** (існуючі `task-assigned`). Відхилено: людина з кількома пунктами отримала б кілька листів, а
  дедуплікація за `(користувач, ключ)` ловила б їх як різні. Одна подія на нагадування й повідомлення на людину.
- **Глобальна версія налаштувань** замість версії елемента. Відхилено: будь-яка зміна в будь-якому розділі робила б
  відкриту форму застарілою; `xmin` рядка вже є й не потребує міграції.
- **`PUT /settings/batch`.** Відхилено через ADR-0019 (див. вище).
- **Вільний запис будь-якого ключа `settings.setting`.** Відхилено: без типу й меж можна зламати модуль (поріг малих груп
  нижче 5, `bulk-max` понад 500). Лише оголошені ключі.

## Де дизайн відходить від вимоги

- Пакет — `POST`, не `PUT` (ADR-0019).
- Дозволи для налаштувань і нагадування наявні (Q-140, Q-142): окремих `settings.setting.write` і `offboarding.case.remind`
  немає.
- Нагадування не отримують пункти, що чекають погодження керівника (Q-141).

## Розгортання і відкат

Міграції адитивні й ідемпотентні. Єдиний новий тогл `settings.batch` увімкнено міграцією; фронтенд v4 показує кнопку, коли `POST …/remind` доступний.
Відкат — повернення попередньої збірки: нова колонка й шаблони не заважають старому коду, значення
`offboarding.remind-cooldown-hours` ігнорується. `openapi/hrm.json` перегенеровується збіркою `Hrm.Web` без `Local`.

## Перевірка

- Unit (`UiApiGapsTests`): нагадування штампує час і піднімає подію лише з id; закрита справа; межі вікна з Settings;
  перевірка й нормалізація значень усіх типів.
- Архітектура: `.WithIdempotency` лише на `POST` і після дозволу й тоглу (оновлений перелік ендпоінтів); `SettingsRules`
  (унікальні ключі, значення за замовчуванням валідні, поріг малих груп ≥ 5).
- Інтеграція `OffboardingRemindTests`: нормальний шлях, підмножина пунктів, область (чужий кадровик — 404, без дозволу —
  403), ліміт і `Retry-After`, вікно з Settings, виключення працівника з адресатів чужих пунктів, пункти без адресата,
  закрита справа, ключ ідемпотентності, відсутність причин у тексті й історії.
- Інтеграція `SettingsBatchTests`: все або нічого, 409 за застарілою версією (нічого не змінено), паралельні збереження
  (рівно один успіх), валідація по ключах, відмова замка відкочує весь пакет, журнал зміни по кожному зміненому рядку,
  повтор із ключем, права.

## Ризики й відкриті питання

Питання винесено в [open-questions.md](../../../open-questions.md), розділ «API для інтерфейсу v4»: Q-140 (окремий
дозвіл нагадування, право керівника справи), Q-141 (вікно 4 години й нагадування погоджувачам), Q-142 (дозволи
й перелік налаштувань, що редагуються з UI).

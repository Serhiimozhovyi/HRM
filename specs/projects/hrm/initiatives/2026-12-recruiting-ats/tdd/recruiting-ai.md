---
type: tdd
title: Зріз 3 — AI в рекрутингу (розбір резюме, short list, питання до інтерв'ю); черга AI-задач, MCP, токени на задачу, SignalR
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: [https://github.com/Serhiimozhovyi/HRM/pull/7]
created: 2026-12-09
updated: 2026-12-09
---

# Зріз 3: AI в рекрутингу — дизайн

Тикета в Jira ще немає; коли з'явиться — перейменувати на `AC-<n>-recruiting-ai.md`. PRD немає, вимоги —
[BRD рекрутингу](../brd.md): БВ-5, БВ-8, БВ-13 (частково), БВ-18, БВ-23. Архітектура —
[RFC](../../2026-12-platform-architecture/rfc.md), розділи 2, 3, 6 («AgriChain Агенти»), 7, 8, 11 (зріз 3); рішення —
[ADR-0007](../../../adr/0007-ai-via-hooks.md), [ADR-0011](../../../adr/0011-integration-ports-manual-fallback.md),
[ADR-0012](../../../adr/0012-allowed-libraries.md), [ADR-0013](../../../adr/0013-bff-auth-scoped-tokens.md); безпека —
[SDR-0001](../../../sdr/0001-sensitive-data-protection.md) (п. 3, 5, 9 і залишковий ризик «правова підстава»).

## Мета і критерій успіху

1. **Розбір резюме (БВ-8).** У картці кандидата рекрутер натискає «Розібрати резюме» на файлі резюме. За кілька хвилин
   отримує пропозицію: контакти й місто, досвід, освіта, навички, мови, коротке резюме. Бачить поруч поточне й
   запропоноване значення, приймає, виправляє чи відхиляє кожне поле. Прийняте пишеться в кандидата і його профіль з
   позначкою «AI» (модель, час); прийняті контакти проходять ту саму перевірку дублікатів, що й ручне введення.
2. **Short list (БВ-8).** На дошці вакансії рекрутер запускає «AI short list» для активних заявок обраних етапів.
   Отримує рейтинг: бал 0–100, відповідність (`strong` / `partial` / `weak`), сильні сторони, прогалини й пояснення.
   Рекрутер сам позначає кандидатів «у short list» або відхиляє пропозицію. AI нікого не відхиляє й не переводить між
   етапами: такого шляху в коді немає.
3. **Питання до інтерв'ю (БВ-5, БВ-13).** У вакансії: AI пропонує питання за компетенціями й критерії оцінки. У заявці:
   питання з урахуванням профілю кандидата (прогалини). Рекрутер редагує й зберігає набір; критерії набору стають
   рядками форми оцінки інтерв'юера (БВ-18).
4. **Людина вирішує, рішення записане.** Кожна пропозиція AI — лише пропозиція; рішення по кожному пункту
   (`accepted` / `edited` / `rejected`), хто і коли, пишеться в журнал рішень. Карта найму показує AI-результати з
   позначкою «AI» (БВ-18).
5. **HRM не викликає LLM (ADR-0007).** HRM лише ставить задачу в чергу. Зовнішній агент (AgriChain Агенти: Node-сервер
   над `claude -p` або запланована задача Claude під обліковим записом власника процесу) забирає задачу, читає через
   MCP рівно ті дані, які дозволяє задача, токеном цієї задачі й повертає результат. Агент дізнається про роботу
   опитуванням (основний шлях) або з вебхука-підказки.
6. **Усе працює без AI (ADR-0011).** Профіль кандидата, short list і набір питань заповнюються вручну тими самими
   екранами. Уся функція за тоглами в БД, вимкненими за замовчуванням; без тоглів кнопок AI немає, ендпоінти агента
   відповідають 404.
7. **Мінімум ПД (SDR-0001 п. 9).** Токен задачі відкриває лише вхідні дані цієї задачі; без РНОКПП, паспорта, адрес,
   родини, анкети (жодного розділу), висновку СБ, психологічних даних, окладу, даних про мобілізацію й бронювання.
   Кожне читання ПД агентом пишеться в `audit.access_log` з id задачі; кожен виклик інструмента — у журнал викликів.
8. **Юридичний замок.** Поза Local/Testing типи задач з ПД кандидатів не вмикаються, доки в конфігурації середовища
   немає затвердженого висновку юриста (розділ «Тогли й налаштування»). Питання до інтерв'ю за вакансією без ПД
   доступні й без нього.
9. **Реальний час.** Коли задача змінює стан, рекрутер, який її запустив, бачить це без оновлення сторінки (SignalR у
   `Hrm.Web`, cookie-сесія працівника) і отримує повідомлення в застосунку.
10. Усі перевірки попередніх зрізів лишаються: області видимості, аудит, `[Sensitive]`, архітектурні тести,
    `./build.sh verify`, наскрізний сценарій у браузері.

## Як зараз

Після зрізів 0–2 (гілка `main`, перевірено 2026-12-09):

- Модулі: Platform, Audit, Settings, Access, Org, Files, Notifications, Recruiting, CandidatePortal
  (`src/backend/Platform/Hrm.Platform.Web/ModuleCatalog.cs`). Модуля AI Tasks, MCP і SignalR немає; пакетів
  `ModelContextProtocol*` і SignalR-клієнта немає.
- Повідомлення в застосунку — опитуванням раз на 60 с (`frontend/.../core/notifications/notifications.store.ts`; TDD
  каркаса: «без SignalR до модуля, якому потрібен реальний час»).
- Outbox: оренда пачки `FOR UPDATE SKIP LOCKED` на 5 хв, 10 спроб, далі `dead`
  (`Platform/Hrm.Platform/Messaging/OutboxDispatcher.cs`). Диспетчер — джоба `outbox-dispatch` у Worker раз на хвилину.
- Кандидат: ПІБ, email, телефони `[Sensitive]`, місто, джерело, дата згоди; файли резюме — `recruit.candidate_file` →
  `files.file` (`Modules/Recruiting/.../Domain/Candidates.cs`). Профілю (досвід, навички) немає.
- Вимоги вакансії — поля заявки `description`, `responsibilities`, `requirements`, `conditions`; тип вакансії, дата
  повернення й бронювання в публічну вибірку не входять (`RequisitionFields.Public`). Оклад вакансії — `[Sensitive]`.
- Оцінка інтерв'юера — `scores` `jsonb` з довільними ключами критеріїв; довідника критеріїв немає.
- `audit.access_log`: `user_id`, `entity_type`, `entity_id`, `action`, `ip` (`Modules/Audit/.../AccessLogEntry.cs`);
  виконавця-агента й id задачі немає.
- Ендпоінти модулів монтуються лише під `/api/v1` (`IModule.MapEndpoints`); antiforgery перевіряє лише `/api`.
- Ролі в БД: `recruiter`, `hiring_manager`, `hrbp`, `security`, `hr_admin`, `it_admin`, `employee`.

## Не цілі

Аналіз записів інтерв'ю й оцінка відповідей (БВ-12, решта БВ-13: запис не погоджено, BRD, відкрите питання 3); пошук
кандидатів у внутрішній базі під вакансію (БВ-8, друга частина — наступний зріз, той самий механізм задач);
рекомендації до тексту вакансії (БВ-5, перша частина); розбір резюме до створення кандидата (кандидат спершу
створюється з ПІБ, контактом і згодою, як у зрізі 1); виклик LLM з HRM; автоматичне відхилення чи переміщення
кандидатів за результатом AI; AI-задачі будь-якого іншого модуля (Psychology — ніколи, SDR-0001 п. 3); власний рушій
промптів на боці агента (інструкції задачі віддає HRM).

## Рішення

### Розподіл між модулями

- **AI Tasks** (новий платформний модуль, схема `ai`): загальна черга задач, життєвий цикл і оренда, токени агентів і
  задач, REST черги `/agent/v1`, MCP-сервер `/mcp`, журнал викликів інструментів, вебхук-підказка агентам, джоби
  прострочення й ретенції. Про рекрутинг нічого не знає.
- **Recruiting** надає типи задач через порт `IAiTaskType` з `AiTasks.Contracts` (інверсія, як `IFileAccessPolicy` і
  `IQuestionnaireStatusSource`): що читає задача, які інструкції, схема результату й смислова перевірка. Recruiting
  ставить задачі командою `IAiTaskQueue.Enqueue` і читає результат `IAiTaskResults.Get`. Прийняття пропозицій —
  у Recruiting, у його транзакції.
- Граф модулів (архітектурні тести, `ModuleGraphRules`): нові ребра `Recruiting → AiTasks`, `Recruiting → Audit` (журнал
  доступу агента до ПД), `Notifications → AiTasks`, `AiTasks → Audit`. AI Tasks не
  посилається на жоден доменний модуль. Новий тест: `Psychology` і `CandidatePortal` не посилаються на
  `AiTasks.Contracts` (білий список типів задач — це реалізації `IAiTaskType`, а не конфігурація).
- `IModule` отримує необов'язковий `MapRootEndpoints(IEndpointRouteBuilder root)` (за замовчуванням порожній): AI Tasks
  монтує `/agent/v1` і `/mcp` поза `/api/v1`.

### Де працює MCP: `Hrm.Web`

MCP і REST черги — у `Hrm.Web` (як записано в RFC, розділ 3: «MCP `/mcp` для агентів»). Причини: інструментам потрібні
дані `recruit` і `files`, які вже має роль `hrm_web`; `Hrm.Public` за SDR-0001 п. 1 і 7 не має доступу до `recruit`, і
розширювати публічний хост заради AI — гірше; окремий п'ятий хост змінив би ADR-0010 («чотири хости») і потребував би
нового ADR, а мережеву ізоляцію дає маршрутизація ingress: назовні мережі компанії (якщо агент поза нею) відкриваються
лише шляхи `/agent/*` і `/mcp` з білим списком IP агента. Нового ADR зріз не потребує: черга з опитуванням, токени на
задачу й MCP у `Hrm.Web` — це ADR-0007, ADR-0013 і RFC розділи 3, 6.

### Дані (схема `ai`)

| Таблиця | Що | Ключове |
|---|---|---|
| `agent_client` | Зареєстрований агент (AgriChain Агенти одного середовища) | назва, `token_hash` (SHA-256, унікальний), `token_prefix` (перші 8 символів для впізнавання), `allowed_types text[]`, `expires_at` (≤ `ai.client-token-max-days`), `revoked_at`, `last_used_at`, `webhook_url`, `webhook_secret` (шифрується `IFieldProtector`, контекст `ai.agent_client:<id>:webhook`), хто створив |
| `task` | Задача | `type`, `type_version`, `status`, `subject_type`, `subject_id`, `department_id` (для звітів і адмінки), `requested_by`, `input_ref jsonb` (лише id і псевдоніми, без ПД), `dedupe_key`, `priority`, `attempts`, `max_attempts`, `invalid_submissions`, `next_attempt_at`, `lease_until`, `deadline_at`, `claimed_by_client_id`, `result jsonb` (`[Sensitive]`), `result_sha256`, `model`, `agent_run_id`, `error_code`, `error_message` (без ПД), `created_at`, `claimed_at`, `finished_at`; `xmin` — конкурентність |
| `task_token` | Токен задачі (ADR-0013) | `task_id`, `client_id`, `attempt`, `token_hash` (SHA-256, унікальний), `issued_at`, `expires_at`, `revoked_at`, `revoke_reason` |
| `tool_call_log` | Журнал викликів агента (патерн Harvest.Api) | `task_id`, `token_id` / `client_id`, `endpoint` (`mcp:get_task_input`, `rest:claim`…), `outcome` (`ok` / `denied` / `invalid` / `error`), `duration_ms`, `ip`, `at`; аргументи — лише псевдоніми ресурсів, без значень |

Індекси: `task (status, next_attempt_at, priority, created_at)` для захоплення; унікальний частковий
`task (dedupe_key) where status in ('queued','claimed')` — повторне натискання повертає ту саму задачу.

**Стани задачі:** `queued` → `claimed` → `completed` | `failed`; `claimed` → `queued` (оренда минула, `attempts <
max_attempts`); `queued`/`claimed` → `expired` (минув `deadline_at`) | `cancelled` (рекрутер скасував; тип вимкнено).
Кінцеві стани відкликають усі токени задачі.

**Recruiting (схема `recruit`), нові таблиці й колонки:**

| Таблиця / колонка | Що |
|---|---|
| `candidate_profile` | Профіль кандидата: `candidate_id` (унікальний), `summary`, `total_experience_years`, `skills text[]`, `languages jsonb`, `experience jsonb` (посада, компанія, роки, опис), `education jsonb`, `source` (`manual` / `ai` / `ai_edited`), `ai_task_id`, `model`; `[Sensitive]` на `summary`, `experience`, `education` |
| `application.shortlisted_at`, `shortlisted_by`, `shortlist_source` (`manual` / `ai`), `ai_score`, `ai_task_id` | Short list — позначка рекрутера на заявці |
| `interview_question_set` | Набір питань: `vacancy_id`, `application_id` (null — набір вакансії), `questions jsonb` (компетенція, питання, тип `behavioral` / `technical` / `situational`, що слухати), `criteria jsonb` (ключ, назва, опис), `source`, `ai_task_id`, `model`; унікальний `(vacancy_id, application_id) nulls not distinct` |
| `ai_suggestion_decision` | Журнал рішень: `ai_task_id`, `item_kind` (`field` / `profile` / `candidate_rank` / `question` / `criterion`), `item_key`, `decision` (`accepted` / `edited` / `rejected`), хто, коли. Значень не зберігає |

Міграції лише додають таблиці й колонки (expand). Під час розмерження кандидатів профіль переноситься як файли
(злиття — правило зрізу 1); профіль джерела, якщо в цілі вже є, — видаляється з записом в аудит.

### Порт типу задачі (`Hrm.Modules.AiTasks.Contracts`)

```csharp
public interface IAiTaskType
{
    string Type { get; }                    // "recruiting.resume-parse"
    int Version { get; }
    string FeatureKey { get; }              // тогл типу
    bool ContainsCandidatePersonalData { get; }   // юридичний замок
    TimeSpan Deadline { get; }              // дефолт; Settings ai.deadline-minutes.<type>
    string Instructions { get; }            // інструкції агенту українською, версіонуються з типом
    Type ResultType { get; }                // C#-запис → JSON Schema (JsonSchemaExporter, System.Text.Json)
    Task<AiTaskInput> BuildInput(AiTaskRef task, CancellationToken ct);           // мінімізований JSON + перелік ресурсів
    Task<AiResource?> OpenResource(AiTaskRef task, string resourceRef, CancellationToken ct);
    IReadOnlyList<string> Validate(AiTaskRef task, object result);              // смислова перевірка (псевдоніми тощо)
    Task<bool> CanView(AiTaskRef task, CancellationToken ct);                   // право поточного працівника бачити задачу
}
```

`AiTaskInput` — JSON для агента й список ресурсів `{ref, kind, contentType, description}`; `ref` — непрозорий рядок у
межах задачі (`resume`, `profile:c03`), а не id в БД: агент не може попросити чужий об'єкт. `BuildInput` перевіряє, що
предмет ще існує й доступний (кандидата не об'єднано, заявка активна); інакше задача → `failed`
(`subject_unavailable`).

### Типи задач (білий список зрізу)

| Тип | Тогл | ПД кандидата | Вхід для агента | Результат (v1) |
|---|---|---|---|---|
| `recruiting.resume-parse` | `recruiting.ai.resume-parse` | так | ресурс `resume`: текст файлу (PDF — PdfPig, DOCX — OpenXml; витягується на льоту, не зберігається) і сам файл для сканів/зображень; нічого іншого про кандидата | `fullName`, `emails[]`, `phones[]`, `city`, `summary`, `totalExperienceYears`, `experience[]`, `education[]`, `skills[]`, `languages[]` (мова, рівень), `confidence` по полях (0–1), `warnings[]` |
| `recruiting.shortlist` | `recruiting.ai.shortlist` | так | вакансія: назва, підрозділ, `description`, `responsibilities`, `requirements`, `conditions`; до `ai.shortlist.max-candidates` кандидатів під псевдонімами `c01…`: профіль (без ПІБ, контактів, міста, коментарів, оцінок, причин відмов). Заявки без профілю не входять — UI показує «спершу розберіть резюме або заповніть профіль» | `criteria[]` (що оцінено), `ranking[]`: `alias`, `score` 0–100, `fit`, `strengths[]`, `gaps[]`, `explanation`; кожен псевдонім рівно один раз |
| `recruiting.interview-questions` | `recruiting.ai.interview-questions` | ні (вакансія) / так (заявка) | вимоги вакансії; для заявки — ще профіль кандидата під псевдонімом | `questions[]` (компетенція, питання, тип, що слухати), `criteria[]` (ключ, назва, опис); 5–30 питань |

Для заявки тип `recruiting.interview-questions` має `subject_type = application` і підпадає під юридичний замок; для
вакансії — ні. Відображення псевдонім → заявка зберігається лише в `task.input_ref` і агенту не віддається.

Обмеження результату: розмір ≤ `ai.result-max-bytes` (256 КБ); строгий розбір (`UnmappedMemberHandling.Disallow`);
довжини рядків і масивів обмежені в схемі й `FluentValidation`; керівні символи прибираються; email і телефон
перевіряються форматом. UI показує текст AI лише як звичайний текст (без HTML і markdown).

### Життєвий цикл, оренда й токени

- **Створення.** `IAiTaskQueue.Enqueue(type, subject, inputRef, requestedBy)`: перевіряє тогли й юридичний замок,
  ліміт активних задач на користувача (`ai.max-active-per-user`, 20), дедуплікацію; `deadline_at = now + Deadline`;
  подія `AiTaskCreated` (outbox) і сигнал реального часу.
- **Захоплення** (`POST /agent/v1/tasks/claim`, токен агента): у короткій транзакції `select … from ai.task where
  status = 'queued' and type = any(@types ∩ allowed_types) and next_attempt_at <= now order by priority, created_at
  limit 1 for update skip locked` → `claimed`, `attempts + 1`, `lease_until = now + ai.lease-minutes` (10),
  новий токен задачі (256 біт, `hrmtt_<base64url>`, у БД лише SHA-256, `expires_at = lease_until`). Токен
  повертається один раз.
- **Продовження** (`extend_lease`): +`ai.lease-minutes`, не далі `deadline_at`; продовжує і токен.
- **Результат** (`submit_result`): схема → смислова перевірка → `completed`, `result`, `result_sha256`, `model`,
  `agent_run_id`, `finished_at`; токени відкликаються; подія `AiTaskFinished`; сигнал реального часу.
  Ідемпотентність: повтор з тим самим SHA-256 результату для вже завершеної задачі → 200 `already_completed`; інший
  результат → 409 `task_already_completed`; токен, відкликаний через втрату оренди, → 409 `lease_lost`. Невалідний
  результат → 422 зі списком помилок, `invalid_submissions + 1`; після 3 — `failed` (`invalid_result`).
- **Відмова агента** (`report_failure(code, message, retryable)`): `retryable` і є спроби → `queued` з
  `next_attempt_at = now + attempts × 1 хв`; інакше `failed`. `message` обрізається до 500 символів і не показується
  користувачу дослівно (може містити текст резюме) — лише код.
- **Джоба `ai-task-expiry`** (Worker, щохвилини, тогл `ai.tasks`): `claimed` з минулою орендою → `queued` або `failed`
  (`lease_expired`, спроби вичерпано); будь-яка незавершена з минулим `deadline_at` → `expired`; токени — відкликані.
  Кожна зміна — `AiTaskFinished` для кінцевих станів.
- **Джоба `ai-retention`** (Worker, щодня 03:30 за Києвом, тогл `ai.tasks`): стирає `task.result` і `input_ref`
  кінцевих задач старших за `ai.task-retention-days` (90; прийняте вже лежить у `recruit`), видаляє токени через 30 днів
  після строку, `tool_call_log` — за `ai.tool-log-retention-days` (365). Запис в аудит без ПД.

### Автентифікація агента (ADR-0013)

Два рівні токенів, обидва `Authorization: Bearer`, схеми автентифікації реєструє AI Tasks:

| Токен | Що дозволяє | Строк | Де живе на боці агента |
|---|---|---|---|
| Токен агента `hrmak_…` (схема `AgentClient`) | лише `/agent/v1/tasks*`: бачити id і типи задач у черзі зі своїх `allowed_types` і захоплювати їх. Жодних ПД | до 90 днів, відкликання з адмінки | у сховищі секретів Node-сервера; ніколи не передається в сесію Claude |
| Токен задачі `hrmtt_…` (схема `AgentTask`) | лише `/mcp` і `/agent/v1/task/*` для однієї задачі: її вхід, її ресурси, її результат | до кінця оренди (10 хв, продовжується), не далі `deadline_at`; відкликається на будь-якому кінцевому стані | лише в конфігурації MCP однієї сесії `claude -p` |

Перевірка на кожному запиті з БД (без кешу): хеш знайдено, не відкликано, не прострочено, тип у `allowed_types`, тогли
ввімкнені, задача в стані `claimed` і цей токен — токен поточної спроби. Відмова — 401 без подробиць; запис у
`tool_call_log` з `denied`. Rate limit: 120 запитів/хв на токен агента, 60/хв на токен задачі (вбудований
`RateLimiter`). Платформний `ICurrentActor` (`Hrm.Platform`: `user` / `agent` / `system`, `AgentClientId`, `AiTaskId`)
заповнює схема автентифікації; його читають аудит і журнал доступу.

### API

**Черга для агента (REST, `Hrm.Web`, поза `/api/v1`, без cookie й antiforgery):**

| Метод | Токен | Вхід → вихід |
|---|---|---|
| `GET /agent/v1/tasks?types=` | агента | → `[{taskId, type, typeVersion, createdAt, deadlineAt}]` (лише `queued`, без ПД) |
| `POST /agent/v1/tasks/claim` | агента | `{types[], taskId?}` → 200 `{taskId, type, typeVersion, taskToken, leaseUntil, deadlineAt, mcpUrl}` або 204 |
| `GET /agent/v1/task` | задачі | → `{taskId, status, leaseUntil, deadlineAt}` |
| `POST /agent/v1/task/lease` | задачі | → `{leaseUntil}` (те саме, що MCP `extend_lease`, для обгортки) |
| `GET /agent/v1/task/resources/{ref}` | задачі | → вміст ресурсу-файлу (для обгортки, якщо Claude має читати файл з диска); ≤ `ai.file-max-bytes` |
| `POST /agent/v1/task/failure` | задачі | `{code, message, retryable}` (те саме, що MCP `report_failure`) |

**MCP-сервер `/mcp`** (`ModelContextProtocol.AspNetCore`, Streamable HTTP у режимі без стану — кілька подів без
прив'язки сесій; авторизація `AgentTask`). `tools/list` повертає лише ці інструменти:

| Інструмент | Вхід | Вихід |
|---|---|---|
| `get_task` | — | `{taskId, type, typeVersion, instructions, deadlineAt, leaseUntil, resources[], resultSchema}` |
| `get_task_input` | — | мінімізований JSON задачі (таблиця типів) |
| `get_resource` | `ref` | текст ресурсу (`resume` — витягнутий текст) або вбудований ресурс base64 з `mimeType`, якщо тексту немає |
| `extend_lease` | — | `{leaseUntil}` |
| `submit_result` | `result` (об'єкт за `resultSchema`), `model`, `agentRunId?` | `{status: completed / already_completed}` або помилка інструмента з переліком порушень схеми |
| `report_failure` | `code`, `message`, `retryable` | `{status}` |

Кожен виклик інструмента проходить фільтр, що пише `tool_call_log`; `get_task_input` і `get_resource`, які віддають
ПД кандидата, пишуть ще й `audit.access_log` (`entity_type = candidate`, `action = ai_read`, виконавець
`agent:<clientId>`, `ai_task_id`). Для shortlist — по рядку на кожного кандидата.

**Працівники (`/api/v1`, cookie BFF):**

| Ендпоінт | Дозвіл | Що |
|---|---|---|
| `POST /recruiting/candidates/{id}/ai/resume-parse` `{fileId}` | `recruiting.ai.request` | 202 `{taskId}`; файл має бути резюме цього кандидата й `clean`/`skipped` |
| `GET /recruiting/candidates/{id}/ai/resume-parse/{taskId}` | `recruiting.candidate.read` | стан і пропозиція поруч із поточними значеннями |
| `POST /recruiting/candidates/{id}/ai/resume-parse/{taskId}/apply` | `recruiting.candidate.write` | `{fields: [{key, decision, value?}], profile: {...}}`; контакти — нормалізація й дублікати (409 `candidate_possible_duplicate`, як у зрізі 1); xmin кандидата |
| `GET/PUT /recruiting/candidates/{id}/profile` | `recruiting.candidate.read` / `.write` | ручний профіль (заглушка ADR-0011) |
| `POST /recruiting/vacancies/{id}/ai/shortlist` `{stages[]}` | `recruiting.ai.request` | 202 `{taskId}`; 422 `no_profiles`, якщо жодної заявки з профілем |
| `GET /recruiting/vacancies/{id}/ai/shortlist` | `recruiting.candidate.read` | остання задача: стан, рейтинг з псевдонімами, замінними на заявки (лише ще активні) |
| `POST /recruiting/vacancies/{id}/ai/shortlist/{taskId}/decisions` | `recruiting.shortlist.write` | `[{applicationId, decision}]`; `accepted` ставить позначку short list з `shortlist_source = ai`, `ai_score` |
| `POST /recruiting/applications/{id}/shortlist` `{shortlisted}` | `recruiting.shortlist.write` | ручна позначка |
| `POST /recruiting/vacancies/{id}/ai/interview-questions` `{applicationId?}` | `recruiting.ai.request` | 202 `{taskId}` |
| `GET/PUT /recruiting/vacancies/{id}/interview-questions?applicationId=` | `recruiting.candidate.read` / `recruiting.interview-questions.write` | набір; `PUT` приймає `aiTaskId` і рішення по пунктах |
| `GET /ai/tasks/{id}`, `POST /ai/tasks/{id}/cancel` | автор задачі або `CanView` типу | стан без результату (результат — через ендпоінти Recruiting) |
| `GET /ai/admin/tasks` | `ai.task.read` | черга: тип, стан, спроби, час; без входу й результату |
| `GET/POST /ai/agent-clients`, `POST /ai/agent-clients/{id}/revoke` | `ai.agent-client.manage` | реєстрація агента; токен показується один раз |
| `GET /ai/tool-calls?taskId=&clientId=` | `ai.tool-log.read` | журнал викликів |

Усі ендпоінти Recruiting перевіряють область видимості (кандидат — через підрозділи вакансій його заявок, вакансія —
підрозділ), чуже — 404.

### Права

| Дозвіл | Ролі за замовчуванням (міграція Access) |
|---|---|
| `recruiting.ai.request` — запуск AI-задач рекрутингу | `recruiter` |
| `recruiting.shortlist.write` — позначка short list | `recruiter` |
| `recruiting.interview-questions.write` — набір питань | `recruiter`, `hiring_manager` (свої вакансії) |
| `ai.task.read` — черга задач (без змісту) | `it_admin` |
| `ai.agent-client.manage` — агенти й їхні токени | `it_admin` |
| `ai.tool-log.read` — журнал викликів агентів | `it_admin`, `security` |

Права агента — не дозволи ролей, а область токена (типи задач і одна задача). Тогл не дає прав: AI-кнопки бачить
лише той, хто має дозвіл і область.

### Тогли й налаштування (ADR-0006)

Тогли (усі вимкнені; Local вмикає Migrator лише для Local):

| Тогл | Що вмикає |
|---|---|
| `ai.tasks` | Модуль: черга, `/agent/v1`, `/mcp`, джоби. Вимкнено — 404, нові задачі не ставляться, кнопок AI немає |
| `ai.agent-webhook` | Вебхук-підказку агентам про нову задачу. Вимкнено — лише опитування |
| `recruiting.ai.resume-parse`, `recruiting.ai.shortlist`, `recruiting.ai.interview-questions` | Окремі типи задач |

Тип доступний, якщо ввімкнено `ai.tasks` і його тогл, а для типу з ПД ще й відкрито юридичний замок.

**Юридичний замок (SDR-0001, залишковий ризик).** Конфігурація середовища (не тогл у БД, бо тогл змінює адміністратор
застосунку; конфігурацію — лише PR у `Hrm.Configuration` з рев'ю):

```json
"AiTasks": { "CandidatePersonalData": { "Approved": false, "ApprovalRef": "", "ApprovedOn": "" } }
```

- Local і Testing (вигадані дані) — замок відкритий завжди.
- Інші середовища: поки `Approved = false`, вмикання тогла типу з ПД — 409 `ai_pd_not_approved` (перевірка в
  `SetToggleHandler` через `IFeatureGuard`, який реєструє AI Tasks), а `Enqueue`, `claim` і MCP усе одно відмовляють
  (захист у глибину, якщо тогл увімкнули SQL-ем). `Approved = true` без `ApprovalRef` (номер/посилання висновку
  юриста) і `ApprovedOn` — хост не стартує.
- Сторінка тоглів показує біля таких тоглів «Потребує висновку юриста: не затверджено / затверджено <ref> <дата>».

Settings (дефолт-константи в коді, сідяться міграцією): `ai.lease-minutes` 10, `ai.max-attempts` 3,
`ai.deadline-minutes.recruiting.resume-parse` 60, `…shortlist` 120, `…interview-questions` 60,
`ai.shortlist.max-candidates` 50, `ai.result-max-bytes` 262144, `ai.file-max-bytes` 10485760,
`ai.max-active-per-user` 20, `ai.client-token-max-days` 90, `ai.task-retention-days` 90,
`ai.tool-log-retention-days` 365.

### Події й фонова робота

- `ai.task-created` (`AiTaskCreated`: `TaskId`, `Type`) → обробник AI Tasks у Worker через порт `IAgentHook`
  (ADR-0011; ручного адаптера немає — без вебхука працює опитування): `POST` на `webhook_url` кожного активного агента,
  чий `allowed_types` містить тип. Тіло: `{event: "task.available", type, taskId, at}` — без ПД і без токена.
  Підпис: `X-Hrm-Signature: t=<unix>,v1=<HMAC-SHA256(secret, t + "." + body)>`. Лише `https` поза Local; таймаут
  5 с; повтори — механізм outbox. Збій вебхука нічого не ламає.
- `ai.task-finished` (`AiTaskFinished`: `TaskId`, `Type`, `Status`, `SubjectType`, `SubjectId`, `RequestedBy`) →
  Notifications: повідомлення в застосунку автору («Резюме розібрано — перевірте пропозицію», «AI не відповів —
  заповніть вручну або повторіть») з посиланням на екран; без імені кандидата в тексті.
- Джоби Worker: `ai-task-expiry` (щохвилини), `ai-retention` (щодня 03:30). Реєструються завжди, перевіряють тогл.
- Метрики (OpenTelemetry): задачі за станом і типом, вік найстаршої `queued`, тривалість `claimed → completed`,
  відмови за кодом, `denied` у журналі викликів.

### SignalR

- Хаб `HrmHub` на `/hubs/app` у `Hrm.Web` (`Hrm.Platform.Web`; SignalR входить у ASP.NET Core, MIT), авторизація
  cookie-схемою BFF, `CloseOnAuthenticationExpiration = true`, перевірка `Origin` за налаштуванням хоста. При
  підключенні користувач додається в групу `user:<accessUserId>`.
- Повідомлення несуть лише id і стан: `aiTaskUpdated {taskId, type, status, subjectType, subjectId}`,
  `inboxChanged {}`. Дані клієнт бере через REST з перевіркою прав, тож застаріле з'єднання нічого не розкриває.
- Доставка між подами й з Worker — PostgreSQL `LISTEN/NOTIFY` (без Redis): платформний `IRealtimePublisher`
  виконує `pg_notify('hrm_realtime', json)` у транзакції зміни (повідомлення йде лише після коміту); фонова служба
  `RealtimeListener` у кожному поді `Hrm.Web` слухає канал окремим з'єднанням із перепідключенням і пересилає в групу.
  Доставка «в міру можливого»: клієнт після перепідключення перечитує стан; джерело правди — REST.
- Notifications теж публікує `inboxChanged` при новому повідомленні — дзвіночок перестає опитувати раз на 60 с
  (опитування лишається запасним шляхом раз на 5 хв).

### Фронтенд

- `@microsoft/signalr` (MIT, 11.0.0 на 2026-12-09): `core/realtime/realtime.service.ts` — одне з'єднання після входу,
  заголовок `X-XSRF-TOKEN` на negotiate, автоперепідключення, сигнал `aiTaskUpdated` для сховищ модулів.
- `ui`: бейдж «AI» (violet `#7C3AED`, підказка «Пропозиція AI · <модель> · <час>»), компонент стану задачі («у
  черзі», «в обробці», «готово», «не вдалося — заповніть вручну / повторити»).
- Кандидат: кнопка «Розібрати резюме» біля файлу; діалог перегляду: поле → поточне → запропоноване → «прийняти /
  виправити / відхилити», «прийняти все без конфліктів»; вкладка «Профіль» (ручне редагування).
- Дошка вакансії: панель «AI short list»: бал, відповідність, сильні сторони, прогалини, пояснення; кнопки «До short
  list» і «Не погоджуюсь». Кнопки «Відхилити кандидата» в панелі немає. Фільтр дошки «лише short list».
- Карта найму й вакансія: блок «Питання до інтерв'ю» (редагований список, «Згенерувати AI»); форма оцінки бере
  критерії збереженого набору.
- Адмінка «AI-агенти» (`ai.agent-client.manage`): агенти, створення токена (показ один раз), відкликання; черга
  задач; журнал викликів.
- Кнопки AI показуються лише з дозволом і за тоглами (`/bff/user` повертає ввімкнені AI-типи); текст AI — лише як
  текст.

### Бібліотеки (ADR-0012, перевірено в NuGet/npm 2026-12-09)

`ModelContextProtocol.AspNetCore` 2.4.1 — Apache-2.0 (транзитивно `ModelContextProtocol`,
`Microsoft.Extensions.AI.Abstractions` — MIT); `PdfPig` 0.1.16 — Apache-2.0; `DocumentFormat.OpenXml` 3.5.1 — MIT;
`@microsoft/signalr` 11.0.0 — MIT. JSON Schema результату — вбудований `System.Text.Json.Schema.JsonSchemaExporter`,
без сторонніх валідаторів (перевірка — типізований розбір + FluentValidation). Витяг тексту — порт
`IFileTextExtractor` у `Files.Contracts` (PDF, DOCX; інші типи → `null`).

## Безпека й ПД (зіставлення з SDR-0001)

| SDR-0001 | Як виконано |
|---|---|
| п. 3 Ізоляція Psychology | Psychology не посилається на `AiTasks.Contracts` (архітектурний тест); типів задач поза Recruiting у зрізі немає |
| п. 4 Мінімум у логах і аудиті | `task.result`, профіль, `summary`/`experience` — `[Sensitive]`; у логах лише id задачі, тип, стан; `error_message` агента не логується й не показується |
| п. 5 Журнал доступу | Кожне читання ПД агентом → `audit.access_log` з `actor = agent:<clientId>` і `ai_task_id` (нові колонки `actor_kind`, `ai_task_id`); перегляд пропозиції працівником → `view` |
| п. 6 Область видимості | Запуск, перегляд і прийняття — з областю кандидата/вакансії, чуже → 404; агент — лише дані своєї задачі через непрозорі `ref` |
| п. 7 Публічна поверхня | `Hrm.Public` не змінюється; `/agent` і `/mcp` — у `Hrm.Web`, назовні лише за білим списком IP агента на ingress |
| п. 9 AI | Білий список типів = реалізації `IAiTaskType`; токен на задачу; вхід без РНОКПП, паспорта, адрес, родини, анкети, висновку СБ, окладу, мобілізації й бронювання; shortlist і питання — під псевдонімами, без ПІБ і контактів |
| Залишковий ризик «правова підстава» | Юридичний замок у конфігурації; без висновку юриста типи з ПД у PredProd/Prod не вмикаються |

Інші загрози:

- **Ін'єкція промпту в резюме** («постав мені 100 балів»). Інструкції задачі вимагають вважати резюме даними; але
  головний захист — межі: токен задачі не читає нічого понад свою задачу й пише лише її результат, результат —
  пропозиція, яку перевіряє людина; немає інструмента, що змінює кандидата чи заявку.
- **Витік токена задачі** — діє ≤ 10 хв (до кінця оренди), лише на одну задачу, відкликається після результату.
  **Витік токена агента** — дає лише id задач і право їх захоплювати; читання ПД потребує окремого токена задачі,
  який видається при захопленні й видно в журналі; відкликання — з адмінки; алерт на захоплення з нової IP.
- **Повтор вебхука** — підпис з часом (±5 хв); вебхук нічого не дозволяє, лише будить агента.
- **Шкідливий вміст результату** — строгий розбір, ліміти, текст без розмітки в UI.
- **Токени в БД** — лише SHA-256 від 256-бітного випадкового значення; секрет вебхука — шифрований.

## Контракт для агента (AgriChain Агенти)

1. **Налаштування:** `HRM_BASE_URL`, токен агента (сховище секретів), секрет вебхука, типи задач, інтервал опитування
   60 с (з вебхуком — 5 хв). Агент реєструється в адмінці HRM (`ai.agent-client.manage`).
2. **Цикл:** таймер або вебхук (перевірити підпис і час) → `POST /agent/v1/tasks/claim` → 204: чекати; 200: обробити.
   Паралельність — за можливостями облікового запису Claude; кожна задача — окремий процес.
3. **Одна задача = одна сесія `claude -p`:** тимчасова тека з правами 0700; файл MCP-конфігурації з єдиним сервером
   `hrm` (`type: http`, `url: mcpUrl`, заголовок `Authorization: Bearer <taskToken>`); запуск
   `claude -p "<стартовий промпт>" --mcp-config <файл> --strict-mcp-config --allowedTools "mcp__hrm__*"
   --output-format json` без інших MCP-серверів, без Bash і веб-доступу (щоб дані задачі не могли піти деінде).
   Стартовий промпт: «Виклич `get_task`, виконай `instructions`, прочитай вхід `get_task_input` і ресурси
   `get_resource`, поверни рівно один `submit_result` за `resultSchema`; якщо не можеш — `report_failure`». Якщо
   обгортка завантажує файл через `/agent/v1/task/resources/{ref}`, вона дозволяє `Read` лише в цій теці.
4. **Оренда:** обгортка викликає `POST /agent/v1/task/lease` кожні 5 хв, поки працює `claude`; таймаут процесу — до
   `deadlineAt`. На 401 / 409 `lease_lost` — зупинити процес, результат не надсилати.
5. **Завершення:** перевірити `GET /agent/v1/task`; якщо не `completed` — `POST /agent/v1/task/failure`
   (`retryable: true` для таймаутів і збоїв CLI). Видалити тимчасову теку й конфігурацію з токеном.
6. **`model`** у `submit_result` — фактичний id моделі сесії; `agentRunId` — id запуску агента для звірки.
7. **Не можна:** передавати токен агента в сесію Claude; логувати вхід, ресурси й результат (лише `taskId`, тип,
   стан, тривалість); зберігати дані задачі після завершення; ходити в HRM поза `/agent/v1` і `/mcp`.
8. **Запланована задача Claude замість Node-сервера** — так само через маленьку обгортку (скрипт), яка захоплює задачу
   й запускає `claude -p` з токеном задачі; сам Claude токена агента не бачить.

## Розглянуті підходи

- **Лише вебхук (push), як на діаграмі RFC.** Агенту потрібна вхідна адреса, доступна з HRM, а втрачений вебхук губить
  задачу. Основний шлях — опитування (ADR-0007: агент «забирає» задачу), вебхук — лише підказка.
- **Токен задачі у вебхуку.** Секрет летить на адресу, яку може бути налаштовано неправильно; токен видається лише при
  захопленні.
- **Один персональний токен агента з правами власника (як у Harvest.Api).** Відхилено ADR-0013.
- **Агент читає дані звичайними REST-ендпоінтами `/api/v1` з токеном.** Ендпоінти працівників повертають більше полів,
  ніж треба задачі; окремі інструменти з мінімізованим входом простіше перевірити.
- **MCP у `Hrm.Public` або окремому хості** — розділ «Де працює MCP».
- **Redis-бекплейн SignalR.** Ще один сервіс на кожного клієнта; `LISTEN/NOTIFY` вистачає на наших обсягах.
- **Зберігати витягнутий текст резюме.** Ще одна копія ПД; текст витягується на льоту.
- **Валідатор JSON Schema (сторонній).** Схему генеруємо з C#-типу, перевіряємо типізованим розбором — одне джерело
  правди без нової залежності.
- **Журнал рішень у `ai`.** Тоді прийняття — дві транзакції в двох модулях; рішення пише модуль, що їх застосовує.

## Де дизайн відходить від BRD / RFC

- RFC, розділ 6: «HRM → агент: хук із задачею» — основним став pull, хук — підказка без ПД (у дусі ADR-0007).
- RFC, розділ 6: стан `timeout` названо `expired`; додано `claimed`, `failed`, `cancelled`.
- RFC, розділ 3: «вебхуки агентів» на `Hrm.Public` не потрібні — агент лише ходить у `Hrm.Web`.
- БВ-8: short list будується лише з кандидатів із профілем (мінімізація ПД: без імен і сирого резюме).
- БВ-13: лише генерація питань; оцінка відповідей і soft skills — разом із записом інтерв'ю (БВ-12).

## Розгортання і відкат

- Local і CI. Новий модуль `AiTasks` (рядок у `ModuleCatalog` перед Recruiting), міграції `ai`, Recruiting
  (профіль, short list, набори питань, журнал рішень), Audit (`actor_kind`, `ai_task_id`), Settings (тогли й
  налаштування), Access (дозволи й ролі). Усе лише додає.
- Local: Migrator вмикає тогли AI; `LocalSeeder` створює агента `local-fake-agent` з токеном з конфігурації Local.
  Для ручної перевірки — фейковий агент у тестовому проєкті (див. «Перевірка»), справжній — AgriChain Агенти з
  токеном, створеним в адмінці.
- PredProd/Prod: ingress відкриває `/agent/*` і `/mcp` лише з IP агента (якщо агент поза мережею компанії); перед
  увімкненням типів з ПД — висновок юриста й PR у `Hrm.Configuration` з `AiTasks:CandidatePersonalData`.
- Вимкнення: тогл `ai.tasks` (усе зупиняється, незавершені задачі `expired` за строком), або тогл типу; відкликання
  токенів агента — з адмінки. Прийняті дані лишаються в `recruit` як звичайні дані.

## Перевірка

- **Юніт:** машина станів задачі; генерація й хеш токенів; підпис вебхука; схема результату з C#-типу; валідатори
  результатів (зайві поля, ліміти, невідомий/повторений псевдонім, email/телефон); витяг тексту PDF/DOCX; побудова
  входу shortlist без ПІБ, контактів, міста, оцінок і причин відмов.
- **Інтеграційні (Testcontainers; фейковий агент — клієнт `ModelContextProtocol` + HTTP):**
  1. Повний цикл кожного типу: запуск → `claim` → `get_task` → `get_task_input`/`get_resource` → `submit_result` →
     `completed`, токен відкликано, подія й повідомлення в застосунку автору.
  2. Два паралельні `claim` не отримують одну задачу (`SKIP LOCKED`); оренда минула → `queued`, старий токен 401,
     спроба +1; після `max_attempts` → `failed`; минув строк → `expired`.
  3. Повторний `submit_result` з тим самим результатом → `already_completed`; з іншим → 409; після втрати оренди →
     `lease_lost`; три невалідні → `failed`.
  4. Токен задачі A не читає ресурс задачі B; невідомий `ref` → помилка; токен агента не має доступу до `/mcp`; тип
     поза `allowed_types` не захоплюється; відкликаний/прострочений токен → 401 і рядок `denied`.
  5. Вхід shortlist і питань не містить ПІБ, email, телефонів, РНОКПП, окладу, полів мобілізації (перевірка по
     сирому JSON відповіді); вхід розбору резюме — лише резюме цього кандидата.
  6. Кожне читання ПД агентом → `audit.access_log` з `ai_task_id` і `actor_kind = agent`; кожен виклик →
     `tool_call_log`.
  7. Юридичний замок: середовище `PredProd`-подібне з `Approved = false` → вмикання тогла типу з ПД 409, `Enqueue` і
     `claim` відмовляють; питання за вакансією працюють; `Approved = true` без `ApprovalRef` → хост не стартує.
  8. Тогли вимкнено → `/agent/v1/*`, `/mcp` і AI-ендпоінти Recruiting → 404; ручний профіль, short list і набір
     питань працюють.
  9. Ніякого автовідхилення: після завершеного shortlist жодна заявка не змінила етап чи статус; у коді немає
     виклику `MoveTo`/`Withdraw` з обробників AI (архітектурний тест на залежності `Application.Ai*`).
  10. Прийняття розбору: вибрані поля записано, відхилені — ні, журнал рішень повний; контакт, що збігається з іншим
      кандидатом, → 409 `candidate_possible_duplicate`; кандидат поза областю → 404.
  11. Дедуплікація: повторний запуск поки задача активна повертає той самий `taskId`; ліміт активних задач.
  12. SignalR: автор отримує `aiTaskUpdated` після `submit_result`, зроблений в іншому екземплярі хоста (через
      `LISTEN/NOTIFY`); інший користувач — ні; без cookie підключення не встановлюється.
  13. Вебхук: тіло без ПД і токена, правильний підпис; збій вебхука не впливає на чергу.
  14. Ретенція стирає результат і вхід старих задач, журнал — за строком.
- **Архітектурні:** нові ребра графа; Psychology/CandidatePortal не посилаються на `AiTasks.Contracts`; `/agent` і
  `/mcp` вимагають схем агента; кожен `/api`-ендпоінт — з дозволом.
- **Наскрізно в браузері (Playwright, фейковий агент у фікстурі):** створити кандидата з резюме → «Розібрати резюме»
  → стан оновлюється без перезавантаження → прийняти частину полів → профіль з позначкою AI; на дошці вакансії
  «AI short list» → позначити двох у short list; згенерувати питання → відредагувати → зберегти → форма оцінки
  з критеріями; вимкнути `ai.tasks` → кнопок AI немає, ручні дії працюють.
- `./build.sh verify` зелений; `openapi/hrm.json` оновлено (ендпоінти `/agent/v1` — у тій самій специфікації з
  тегом `Agent`).

## Ризики й відкриті питання

1. **Висновок юриста (SDR-0001)** щодо передачі ПД кандидатів у Claude під обліковим записом власника: правова
   підстава, формулювання згоди кандидата (чи згадувати AI-обробку; чи потрібна окрема позначка згоди на кандидаті),
   умови облікового запису Claude (тип плану, використання даних для навчання, місце обробки). До висновку в
   PredProd/Prod працюють лише питання за вакансією. Затвердити: власник продукту.
2. **Мережа:** де працює AgriChain Агенти — у мережі компанії/VPN чи зовні? Від цього залежить, чи потрібен маршрут
   ingress з білим списком IP для `/agent/*` і `/mcp`. Припущення — підтвердити.
3. **Інструкції задач** (промпти) — у коді HRM з версією типу; тексти й шкала балів short list — припущення,
   підтвердити з рекрутингом на реальних резюме.
4. **Ліміти облікового запису Claude:** скільки задач на годину витримує план; задача без відповіді стає `expired`,
   рекрутер працює вручну. Строки й `max-candidates` — у Settings.
5. **Сканові резюме (зображення, PDF без тексту)** — агент отримує файл; якість розбору залежить від агента.
6. Чи бачить HRBP і керівник AI-пояснення short list? У зрізі — усі, хто має `recruiting.candidate.read` у своїй
   області; підтвердити з рекрутингом.

## Зміни після рев'ю

2026-12-09, незалежне рев'ю бекенду (коміт 33edb90). Що змінено:

1. **Витяг тексту резюме** (`Files/Application/FileTextExtractor.cs`). DOCX читається власним потоковим читачем
   `word/document.xml` (`ZipArchive` + `XmlReader` без DTD) замість `DocumentFormat.OpenXml` (пакет прибрано з Files):
   до розпакування — межі за центральним каталогом (≤ 1000 записів, ≤ 50 МБ розпакованого, коефіцієнт стиснення ≤ 100),
   під час читання — жорстка межа фактично прочитаних байтів (заголовки ZIP можуть брехати). PDF (PdfPig,
   `ContentOrderTextExtractor` — переноси рядків) — у пулі потоків із жорстким таймаутом 10 с (`Files:TextExtraction:TimeoutMs`)
   і не більше двох розборів одночасно; таймаут = «тексту немає» (агент отримує файл). Ресурс задачі кешується в пам'яті
   процесу на спробу (ключ: задача, спроба, `ref`; до кінця оренди, ≤ 10 хв; ≤ 64 МБ сумарно, `AgentResourceCache`).
2. **Ліміти й журнал відмов агента.** Глобальний ліміт на IP для `/agent` і `/mcp` (`AiTasks:RateLimit:IpPerMinute`, 1200)
   діє до автентифікації; ліміт на токен — лише для токена правильного формату, інакше на IP. Рядок `denied` у
   `tool_call_log` пишеться лише для токенів, чий хеш знайдено (відкликані, прострочені); невідомі токени — лічильник і
   зведене попередження в лог раз на хвилину. Тіло запиту `/agent/v1/*` і `/mcp` — до 1 МБ (413; платформний
   `RequestBodyLimitMiddleware` за метаданими `RequestBodyLimit`).
3. **Строгий розбір результату.** `AiResultJson.Strict`: `RespectNullableAnnotations`, `RespectRequiredConstructorParameters`;
   ключові поля результатів — `required` (alias, score, fit, ranking, questions, question, competency, type, key, name);
   null-елементи списків відхиляє `AiResultSchema.Validate`. Будь-який виняток розбору чи смислової перевірки в
   `submit_result` — невалідна спроба (ліміт 3), а не 500. OpenAPI: ці поля стали обов'язковими й у DTO питань.
4. **Вільний текст агента.** `report_failure.code` — `^[a-z0-9_.-]{1,50}$`, інакше `agent_failure`; `model` і `agentRunId` —
   латиниця, цифри, `_.:/@-`, до 100 символів, інакше `unknown` / null (`AgentText`). `error_message` (`[Sensitive]`)
   стирає ретенція разом із результатом і входом.
5. **Юридичний замок для питань за заявкою.** `IAiTaskType.SubjectTypes` (предмети типу); при закритому замку пари
   (тип, предмет) з ПД виключаються прямо в SQL захоплення (`limit 1 for update skip locked`, а не 20 рядків); захоплення
   конкретної такої задачі — 409 `ai_pd_not_approved`; список черги її не показує.
6. **Псевдонімізація профілю.** `Pseudonymizer` прибирає з усіх рядків профілю, що йдуть агенту (short list, питання за
   заявкою), відомі токени ПІБ кандидата (з закінченнями відмінків), його email, телефони, місто і будь-які email/телефони
   за шаблоном (`[приховано]`). Псевдоніми `c01…` призначаються у випадковому порядку (не за часом на етапі).
7. **Старий токен і нова спроба.** Кожна дія з токеном задачі (зокрема `get_task_input`, `get_resource`) перевіряє під
   блокуванням рядка задачі (`FOR SHARE` / `FOR UPDATE`), що токен не відкликано й не прострочено, спроба токена = спроба
   задачі і агент той самий; інакше 409 `lease_lost`.
8. **Замок за назвою середовища.** Відкритий лише в `Local` і `Testing` (без `Test`; інтеграційні тести тепер у `Testing`).
   Хост не стартує, якщо середовище Local/Testing має ознаки продакшну (БД не на localhost/loopback або https
   `Portal:PublicBaseUrl` не на localhost). `ApprovedOn` — строго `yyyy-MM-dd`. `Approved`, `ApprovalRef`, `ApprovedOn`
   читаються лише з JSON-файлів конфігурації (`Hrm.Configuration`): змінні середовища, аргументи й Key Vault замок не
   відкривають; `Enforce` (лише посилює) — з будь-якого джерела.
9. **Контракт агента.** `GET /agent/v1/task` і решта `/agent/v1/task/*` приймають і токен, відкликаний завершенням або
   втратою оренди, — 15 хв після відкликання, далі 401. Після втрати оренди (і коли оренда минула, а джоба ще не
   відкликала токен) будь-яка дія, зокрема `submit_result`, — 409 `lease_lost`; завершений токен бачить стан `completed`
   і може лише повторити той самий результат.
10. **Вебхук.** Подія `ai.task-created` → окреме повідомлення outbox `ai.agent-webhook-due` на кожного агента (збій одного не
    повторює доставку іншим). Переадресації вимкнено; поза Local/Testing з'єднання лише з публічними IP (перевірка після
    розв'язання DNS у `ConnectCallback`: приватні, loopback, link-local, CGNAT, метадані хмари — відмова). Секрет із самих
    пробілів — як не переданий: згенерований секрет показується один раз.
11. **SignalR.** `RealtimeListener` пересилає лише `aiTaskUpdated` (рівно `taskId`, `type`, `status`, `subjectType`,
    `subjectId`, формати перевірено) і `inboxChanged {}`, збираючи аргументи заново: NOTIFY у канал може надіслати будь-яка
    роль БД. `Origin` хабу перевіряється за `Realtime:AllowedOrigins` (зовнішня адреса Hrm.Web; заповнити в PredProd/Prod);
    без налаштування Host запиту приймається лише в Local/Testing/Development, інакше 403 (клієнт працює опитуванням).
    Перевірка Origin — до автентифікації.
12. **Помилки 4xx замість 500.** Паралельне застосування того самого розбору резюме — 409 `ai_suggestion_already_applied`;
    повторені рішення в `PUT …/interview-questions` — 400; значення «edited» неправильного типу чи з null — 400.
13. **Доступність AI** (`GET /api/v1/ai/availability`): запис типу і запис на кожен предмет типу (`candidate`, `vacancy`,
    `application`); фронтенд питає стан для конкретного предмета.
14. **Тести.** Додано: токен задачі A не читає ресурс задачі B; паралельні захоплення отримують різні задачі; вебхук — тіло
    й підпис HMAC, доставка на агента; інший користувач не отримує `aiTaskUpdated`; замок для питань за заявкою; анонімне
    підключення до хабу — саме 401 (з чинним antiforgery); архітектурний тест на MoveTo/Withdraw тепер іде графом викликів
    від типів `Application.Ai` через усі типи Recruiting (лямбди, async-машини, віртуальні й інтерфейсні виклики) і має
    контрольний тест, що аналіз ловить непрямий виклик. Перевірки «вхід агента без ПІБ» тепер порівнюють JSON без
    `\uXXXX`-екранування (раніше кирилиця в екранованому JSON робила перевірку порожньою).

**Відхилення реалізації від дизайну вище:**

- Доступні AI-типи UI бере з `GET /api/v1/ai/availability` (будь-яка роль з `access.me.read`), а не з `/bff/user`.
- При вимкненому `ai.tasks` агентські ендпоінти відповідають 404 і з токеном, і без (схема автентифікації позначає запит),
  а не 401.
- Повтор `submit_result` після завершення: той самий SHA-256 результату від того самого агента — 200 `already_completed`
  (протягом 15 хв після завершення); після відкликання агента адміністратором токен його задач — 401.
- Відкликаний втратою оренди токен на REST `lease`/`resources`/`failure` теж дає 409 `lease_lost` (не лише `submit_result`).
- DOCX — власний читач замість `DocumentFormat.OpenXml` (п. 1 вище); ADR-0012 не змінюється (нової залежності немає).
- `@microsoft/signalr` 11.0.0 має необов'язкову залежність `fetch-cookie` (Unlicense) з `tough-cookie` і `node-fetch`; вони
  потрібні лише в Node.js і в браузерну збірку не потрапляють: у `dist/talent-os/browser` (prod, без source maps) немає
  їхнього коду, лише рядки `require("fetch-cookie")` у гілці `Platform.isNode`, яка в браузері не виконується (перевірено
  2026-12-09 пошуком характерних функцій `fetchCookieWrapper`, `addCookiesToRequest`, `splitCookiesString`). Ми їх не
  розповсюджуємо — прийнято.
- RFC (розділ 2) описує лише стартовий граф модулів; повний граф ребер — у `ModuleGraphRules`, RFC не змінюється.


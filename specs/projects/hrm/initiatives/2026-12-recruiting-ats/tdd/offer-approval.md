---
type: tdd
title: Окреме погодження оферу — сутність Offer, маршрут через Processes, листи, права, аудит
project: hrm
status: draft
owners: [Serhii Mozhovyi]
prd:
brd: ../brd-offer-approval.md
jira: []
pr: [113, 136]
created: 2026-12-14
updated: 2026-12-22
---

# Погодження оферу — дизайн

PRD немає, вимоги — [доповнення до BRD](../brd-offer-approval.md) (БВ-ОФ-1…8).

## Мета і критерій успіху

- У заявки (`recruit.application`) на етапі `offer` є офер з версіями умов; надіслати кандидату можна лише версію зі
  статусом `approved`. Перевіряє інтеграційний тест «send_not_approved → 409 `offer_not_approved`».
- Рішення погоджувачів ідуть через `IManualApprovals` (вхідні «На моє рішення», Claim/Decide), як запити до HR.
- Сума окладу ніколи не потрапляє в `ProcessStart.Data`, події outbox, аудит, листи без `org.salary.read`.

## Як зараз (перевірено 2026-12-14, origin/main)

- Етап `offer` — лише код етапу: `Recruiting/Domain/Pipeline.cs:8`, `RecruitingContracts.cs:65`. Перехід —
  `Application.MoveTo` (`Domain/Applications.cs:90`), лист кандидату й `NotifyManager` беруться з налаштувань етапу.
- Рішення керівника щодо кандидата — `DecisionWrite` (`recruiting.decision.write`), коди `approve`/`reject`
  (`Domain/Applications.cs:235`). Умов не містить.
- Погодження заявки на підбір — власний автомат статусів у `Requisition` (`Domain/Requisition.cs:7`, `Approve`/`Reject`
  у `Application/RequisitionHandlers.cs:107`), без модуля Processes: один погоджувач.
- Багатокрокове погодження з вхідними, «взяти в роботу», забороною самопогодження (`self_approval`) і обов'язковим
  коментарем при відхиленні вже є в Processes: `IManualApprovals` (`Processes.Contracts/ProcessesContracts.cs:88`),
  `ProcessStart` (там же, :47) — `Data` лише id/дати/коди. Використовує HrAdmin (`Application/RequestWorkflow.cs`,
  `RequestDecisions.cs`, `RequestEvents.cs`) — це взірець.
- Видимість окладу — `org.salary.read` (hr_admin, cnb, hiring_manager), PR #100, `RecruitingSalaryVisibilityTests`.

## Не цілі

PDF і е-підпис оферу; торг у системі; передача в 1С; BPMS-рушій (лише ручний рушій Processes, ADR-0016 дозволяє
замінити пізніше без зміни модуля).

## Рішення

### Дані (схема `recruit`, міграція `OfferApproval`)

`recruit.offer`: `id`, `application_id` (FK, унікальний серед неархівних), `version` (int), `status`,
`position_name`, `department_id`, `start_date` (date), `salary_amount` (numeric, **шифрується** так само, як оклад
заявки після #100 — якщо там відкритим текстом, то відкритим, але читається лише через перевірку `org.salary.read`),
`salary_currency`, `probation_months` (0–6, Q-301), `conditions` (text ≤ 2000), `respond_by` (date),
`candidate_response` (`accepted`/`declined`/`no_response`), `decline_reason`, `process_run_ids` (jsonb масив поточного
раунду), `created_by`, `sent_at`, `responded_at`, `row_version`.

Стани: `draft → on_approval → approved → sent → accepted | declined | expired`; `on_approval → returned → draft`
(редагування створює нову `version`, старі зберігаються read-only); `* → cancelled` (кандидат відкликаний / відхилений).

### Маршрут погодження

Окремий автомат статусів, як у `Requisition`, **не** підходить: потрібно 2–3 погоджувачі з різними правами. Тому
`SubmitOffer` запускає паралельні кроки `IProcessEngine.Start` (по одному на погоджувача):

| Крок | `ProcessKey` | `DecidePermission` | Коли |
|---|---|---|---|
| Керівник найму | `recruiting.offer.manager` | `recruiting.offer.approve` (роль `hiring_manager`, область — підрозділ) | завжди |
| C&B | `recruiting.offer.salary` | `recruiting.offer.approve_salary` (роль `cnb`) | завжди, коли є оклад |
| HRBP | `recruiting.offer.hrbp` | `recruiting.offer.approve` (роль `hrbp`) | увімкнено в налаштуваннях підрозділу (Q-300, рішення Сергія 2026-12-14) |

`Data`: `offerId`, `version`, `applicationId`, `startDate` — без суми й ПІБ; `Title` = «Офер: {посада}, {підрозділ}».
`ExcludedUserIds` — ініціатор (рекрутер) не погоджує власний офер (додатково до `self_approval`).
Обробник `processes.completed` (як `RequestEvents` у HrAdmin): усі `approved` → офер `approved`; будь-який `rejected`
→ інші кроки раунду скасовуються, офер `returned` з коментарем (коментар читається через `ProcessRunInfo`, у подію
не йде). Паралельно, не послідовно — Q-304 (рішення Сергія 2026-12-14).

### API (`/api/recruiting/applications/{id}/offer`)

`GET` (офер + версії; `salary`/`salaryVisible` за `org.salary.read`, як `RequisitionDto` після #100),
`PUT` (чернетка; поле окладу ігнорується й повертає 403 `salary_forbidden`, якщо немає права), `POST …/submit`,
`POST …/send` (лише `approved`; 409 `offer_not_approved`), `POST …/response`, `POST …/cancel`.
Рішення погоджувачів — наявні ендпоінти Processes (вхідні керівника `getManagerInbox` уже показує `processes.approval`).
`MoveTo(Hired)` перевіряє `offer.status = accepted` (409 `offer_not_accepted`, за Q-303 — можна вимкнути тоглом).

### Права (міграція Access)

Нові: `recruiting.offer.read`, `recruiting.offer.write` (recruiter, hr_admin), `recruiting.offer.approve`
(hiring_manager, hrbp), `recruiting.offer.approve_salary` (cnb). Оклад — додатково `org.salary.read`, як і зараз.
C&B без `org.salary.read` погодити крок окладу не може (перевірка в обробнику кроку, 403).

### Листи (Notifications, шаблони з підстановкою)

| Подія | Кому | Шаблон | Оклад у тексті |
|---|---|---|---|
| submit | погоджувачі (вхідні + email) | `recruiting.offer.approval_requested` | ні |
| approved | рекрутер, керівник найму | `recruiting.offer.approved` (ТЗ-Р 6.2) | ні |
| returned | рекрутер | `recruiting.offer.returned` | ні |
| send | кандидат | `recruiting.offer.candidate` — сервер підставляє умови разом з окладом | так, лише в листі кандидату |
| response | керівник найму, рекрутер | `recruiting.offer.response` | ні |

Лист кандидату формує сервер з погодженої версії; рекрутер бачить попередній перегляд з «прихований» замість суми (Q-302).

### Аудит

`audit` пише: `offer.created/updated/submitted/approved/returned/sent/responded/cancelled` з `offerId`, `version`,
актором; зміна окладу — лише факт `salaryChanged: true`, без суми. Історія кандидата (БВ-23) показує ці записи.

## Розглянуті підходи

- Розширити рішення керівника (`DecisionWrite`) полями умов — не дає C&B і HRBP, немає версій. Відхилено.
- Автомат статусів як у `Requisition` — дублює вхідні й `self_approval`. Відхилено на користь Processes.
- BPMS-рушій одразу — немає маршруту від бізнесу; ручний рушій сумісний через ADR-0016.

## Розгортання і відкат

Тогл `Recruiting:Offer:Enabled` (за замовчуванням вимкнено): без нього етап `offer` працює як зараз. Міграції
додавальні; відкат — вимкнути тогл.

## Нарізка на PR

1. **PR 1 — дані й API без погодження**: міграція `recruit.offer`, права, `GET/PUT/cancel`, видимість окладу,
   аудит, тести видимості (`OfferSalaryVisibilityTests`). UI: вкладка «Офер» у картці кандидата (форма, версії).
2. **PR 2 — погодження**: `submit`, запуск кроків Processes, обробник `processes.completed`, стани
   `approved/returned`, вхідні керівника/C&B, листи погоджувачам і рекрутеру, тест «повернення скасовує решту кроків».
3. **PR 3 — надсилання і відповідь**: `send` (лист кандидату з серверною підстановкою), `response`, `expired`
   (щоденна задача за `respond_by`), блок `MoveTo(Hired)`, лист керівнику про відповідь, звіт «офери» в аналітиці.

## Перевірка

Інтеграційні тести на кожен PR (лише змінені класи локально, повне — CI): видимість окладу для recruiter/hrbp/СБ
(`null`), `self_approval`, 409 на `send` до погодження, відсутність суми в outbox/audit (пошук по серіалізованих
подіях), листи без окладу.

## Ризики й відкриті питання

Q-300…Q-304 закрито рішенням Сергія 2026-12-14: керівник найму + C&B, HRBP — за налаштуванням підрозділу; випробувальний
строк — число 0–6 міс.; суму в лист підставляє сервер, рекрутер бачить «прихований» (`salaryAmount = null`,
`salaryVisible = false`); «Прийнятий» без прийнятого оферу заблоковано, блок вимикається на рівні вакансії; погодження паралельне.

PR 1 (реалізовано): тогл `recruiting.offer` (конфіг-ключ із задачі `Recruiting:Offer:Enabled` відображено на тогл
Settings, як решта модулів; Local вмикає LocalSeeder). Версії: чернетка редагується на місці (`row_version`); нова
версія створюється, коли поточна вже не чернетка (у PR 1 — після скасування), попередні лишаються read-only.
`PUT` без `salaryAmount` оклад не змінює (навіть з правом); очищення — лише `clearSalary: true`. Збереження й скасування
на закритій заявці — 409 `application_not_active`. Обмеження керівника прив'язане до `recruiting.decision.write`, як у #99:
хто має це право в області заявки й не веде воронку (`recruiting.application.move`), бачить офер лише вакансій, де він автор
заявки на підбір чи керівник штатної одиниці (`Visibility.RunsOrManagesVacancy`); інакше 404.

PR 2 (реалізовано 2026-12-22), уточнення до дизайну:

- **Подання** `POST /applications/{id}/offer/submit`: чернетка, етап «Офер» (409 `offer_stage_required`; на етап пускає
  висновок психолога, ADR-0024), повні умови — посада, дата виходу, оклад, строк відповіді (422 `offer_incomplete`),
  строк відповіді не минув (422 `offer_respond_by_passed`), для кожного кроку є хто вирішує (409 `offer_no_approver`).
- **Рішення** `POST …/offer/decision {stepId, approve, comment}`: власний ендпоінт поверх `IManualApprovals`, а не
  ендпоінти Processes. Processes не знає керівника вакансії, тому адресність перевіряє Recruiting: крок «Керівник» вирішує
  лише керівник саме цієї вакансії, C&B і HRBP — за правом і областю підрозділу. Той, хто подав офер, його не погоджує.
- **Право HRBP** — окреме `recruiting.offer.approve_hrbp`, а не спільне `approve`: інакше HRBP міг би закрити крок керівника.
  Спільне `approve` у ролі `hrbp` забрано: HRBP створює заявки на підбір за керівника і як автор вважався б керівником вакансії.
- **Вхідні** — вид `recruiting.offer-approval` із джерела Recruiting (не `processes.approval`), строк — налаштування
  `recruiting.offer-approval-days` (2 дні). Посилання — `/recruiting/offers/{applicationId}`: C&B не має
  `recruiting.candidate.read`, тому бачить лише умови й кроки, без даних кандидата.
- **Дані**: `recruit.offer_approval_step` (замість `process_run_ids`), `recruit.offer_department_rule` (HRBP за підрозділом,
  успадковується від найближчого вищого). Правило читає/змінює `GET/PUT /vacancies/{id}/offer-rules`, діє з наступного подання.
- **Етап**: якщо кандидата зняли з етапу «Офер», погодження стоїть на паузі (рішення — 409, у «Вхідних» немає); після прийому
  незавершена чернетка чи раунд скасовуються.
- **Повернення** скасовує решту кроків; скасування оферу, відхилення, відкликання чи резерв кандидата (зокрема масові)
  скасовують відкритий офер і запуски. Коментар погоджувача бачить рекрутер, тому екран попереджає не вказувати суму.
- **Листи** `recruiting.offer.approval-requested`, `…approved`, `…returned` (застосунок і email) — без суми й без тексту коментаря.
- Події `OfferSubmitted`, `OfferDecided`, `OfferCancelled` — лише ідентифікатори.

PR 3 (реалізовано 2026-12-22), уточнення до дизайну:

- **Надсилання** `POST …/offer/send {sendLetter}`: лише `approved` (409 `offer_not_approved`), етап «Офер», строк відповіді
  не минув. `sendLetter = false` — умови передано особисто: робітничі посади й кандидати без email. Лист без email — 409
  `candidate_no_email`, вимкнені листи — 409 `letters_disabled`.
- **Лист** `recruiting.offer.candidate`: умови й суму обробник бере через порт `IOfferLetterDirectory` у момент надсилання
  (у події `OfferSent` їх немає), тіло в черзі зашифроване й стирається після відправлення. Скасований тим часом офер не йде: скасування й відповідь прибирають і лист, що ще чекає в черзі.
  Картка показує стан листа (готується, у черзі, відправлено, не доставлено); ту саму версію можна надіслати ще раз.
  Перегляд `GET …/offer/letter` — той самий складач; без `org.salary.read` замість суми «прихований».
- **Автолист етапу «Офер»** з увімкненим тоглом не надсилається: пропозиція йде лише після погодження (БВ-ОФ-5).
- **Відповідь** `POST …/offer/response`: прийняв або відмовився з причиною; приймається й після спливу строку. Причина не
  потрапляє в події, журнал і листи; C&B без `recruiting.candidate.read` її не бачить. Відповідь можна виправити до прийому.
- **Строк**: щоденна задача `recruiting-offers` (08:10 за Києвом) переводить надіслані без відповіді в `expired` (лише відкриті заявки); останній
  день строку — включно. Рекрутер і керівник отримують `recruiting.offer.response`.
- **«Прийнятий»** без прийнятого оферу — 409 `offer_not_accepted`, також у масовій дії. Вимикається для вакансії
  (`vacancy.offer_required`, `PUT /vacancies/{id}/offer-rules`, право `recruiting.requisition.approve`). Чернетка чи
  незавершене погодження в такому разі скасовуються разом із прийомом.
- Звіт «Офери» зроблено пізніше, див. нижче (Q-342).

### Допис 2026-12-22: оклад від C&B і звіт (робоче рішення Claude, підтвердити)

- **Оклад (Q-340, «б»)**: `PUT …/offer/salary {salaryAmount, rowVersion}`, право `recruiting.offer.salary` (роль `cnb`) разом з `org.salary.read`
  на підрозділ. Лише чернетка й лише сума. Чернетку створює рекрутер; без окладу подання дає 422 `offer_incomplete`. Чернетка без окладу —
  пункт «Вхідних» `recruiting.offer-salary` для C&B області; рекрутер бачить «Чекає окладу від C&B» без суми. HR-адміністратор вносить оклад як раніше.
- **Хто вніс, той не погоджує**: якщо в області є інший C&B, автор окладу отримує 409 `offer_salary_author`. Якщо C&B один, він погоджує сам,
  а крок позначено `bySalaryAuthor`.
- **Звіт (Q-342, «б»)**: `GET /recruiting/analytics/offers`. Одиниця — версія оферу, подана в періоді. Без сум; частка, час і причини сховані для груп,
  менших за `platform.analytics-min-group`. Відповідь «відмовився» має необов'язковий вид причини `reasonKind`.

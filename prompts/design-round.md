# Поточне коло дизайну

Файл, з якого ChatGPT/Codex дізнається, що робити зараз. Claude оновлює його після кожного кола,
тому текст задачі для Codex завжди однаковий:

> Виконай поточне коло дизайну з `prompts/design-round.md` за правилами `AGENTS.md`.

## Зараз: коло 4 — перевірка погоджених флоу ролей і критерії для верстки, чекає ChatGPT

| | |
|---|---|
| Промпт | [`prompts/chatgpt-role-flows-v2.md`](chatgpt-role-flows-v2.md) (текст між `--- ПОЧАТОК ---` і `--- КІНЕЦЬ ---`) |
| Що дивитися | «Рішення Claude» в кінці [`prompts/ui-ux/03-role-flows.md`](ui-ux/03-role-flows.md), спільний документ [`design/flows/ROLE-FLOWS.md`](../design/flows/ROLE-FLOWS.md) (погоджені цільові флоу, беклог, питання R3-1…R3-6), Angular-застосунок `src/frontend/projects/talent-os/src/app/`, API `src/backend/openapi/hrm.json`, прототип `design/ui-v4/` |
| Куди писати | `prompts/ui-ux/04-role-flows.md` + «Пропозиції GPT», рядки F-3xx і питання R4-n у `design/flows/ROLE-FLOWS.md`; гілка `docs/hrm-design-round-4`, PR у `main` |
| Далі | Claude дописує «Рішення Claude» в `04-role-flows.md`, оновлює `ROLE-FLOWS.md` і верстає в Angular за порядком PR 1–8 з «Рішення Claude» кола 3 |

Паралельно з колом 4 Claude може почати верстку PR 1 (`feat/hrm-recruiter-queue-fix`): вона не залежить від
відповіді GPT і питань замовника.

## Як іде коло

1. **ChatGPT/Codex** читає цей файл і промпт, дивиться прототип, пише відповідь у `prompts/ui-ux/` і відкриває PR.
2. **Сергій** пише Claude в треді «забирай» (або Claude бачить PR сам).
3. **Claude** читає відповідь, дописує в кінець файлу розділ «Рішення Claude» (що беремо, що ні і чому),
   зливає PR, верстає наступну версію `design/ui-vN/` з перевірками, пише промпт на наступне коло
   і оновлює цей файл.
4. Повторюємо, доки рев'ю не перестане давати P1 (зазвичай 3–5 кіл). Потім Claude переносить дизайн
   в Angular (`src/frontend`).

## Журнал кіл

| Коло | Вхід | Відповідь ChatGPT | Результат Claude |
|---|---|---|---|
| 0 | — | — | `design/ui-v1`, `design/ui-v2` (Claude за скілом ui-ux-design) |
| 1 | `design/ui-v2` | `prompts/ui-ux/01-design-v3.md` (PR 20) | `design/ui-v3`: 31 маршрут з ID, 6 ролей, 1000 кандидатів, «Новий кандидат», звіти; рішення — у кінці файлу відповіді |
| 2 | `design/ui-v3` | `prompts/ui-ux/02-design-v4.md` (PR 23) | `design/ui-v4`: повні дані кандидата, повний відкат, резерв з вибором (Q-117), однакові межі доступу, курсорний список, доказові звіти, шляхи розвитку/супроводу/профілю; рішення — у кінці файлу відповіді |
| 3 | Angular-застосунок після PR 36, `design/flows/ROLE-FLOWS.md` | `prompts/ui-ux/03-role-flows.md` (PR 39) | Рішення в кінці `03-role-flows.md`: твердження GPT звірено з кодом (8 неточностей), усі F-0xx/F-1xx прийнято (частина чекає API чи відповіді), F-201…F-204 Claude, 2 пункти відхилено; у `ROLE-FLOWS.md` погоджені цільові флоу 13 ролей, розділ 4, питання R3-1…R3-6; порядок верстки PR 1–8; промпт кола 4 |
| 4 | погоджені флоу `ROLE-FLOWS.md`, «Рішення Claude» кола 3 | очікується `prompts/ui-ux/04-role-flows.md` | — |

# Поточне коло дизайну

Файл, з якого ChatGPT/Codex дізнається, що робити зараз. Claude оновлює його після кожного кола,
тому текст задачі для Codex завжди однаковий:

> Виконай поточне коло дизайну з `prompts/design-round.md` за правилами `AGENTS.md`.

## Зараз: коло 3 — флоу ролей, чекає ChatGPT

| | |
|---|---|
| Промпт | [`prompts/chatgpt-role-flows-v1.md`](chatgpt-role-flows-v1.md) (текст між `--- ПОЧАТОК ---` і `--- КІНЕЦЬ ---`) |
| Що дивитися | спільний документ [`design/flows/ROLE-FLOWS.md`](../design/flows/ROLE-FLOWS.md), [`design/flows/REFERENCES.md`](../design/flows/REFERENCES.md), скриншоти `design/flows/shots/`, Angular-застосунок `src/frontend/projects/talent-os/src/app/`, API `src/backend/openapi/hrm.json` |
| Куди писати | `prompts/ui-ux/03-role-flows.md` + підрозділи «Пропозиції GPT» і беклог у `design/flows/ROLE-FLOWS.md`; гілка `docs/hrm-design-round-3`, PR у `main` |
| Далі | Claude дописує «Рішення Claude», переносить прийняте в `ROLE-FLOWS.md`, робить сам свій прохід по ролях і верстає зміни в Angular окремими PR |

Промпт `chatgpt-design-v5.md` (полірування прототипу v4) не запускався: після відгуку замовника зі
стенду (2026-12-11) фокус — наскрізні флоу ролей у справжньому застосунку.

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
| 3 | Angular-застосунок після PR 36, `design/flows/ROLE-FLOWS.md` | очікується `prompts/ui-ux/03-role-flows.md` | — |

---
type: adr
title: Висновок психодіагностики кандидата — єдині персональні дані, що виходять зі схеми psych; Recruiting читає його наживо через порт, який реалізує Psychology, без копії в recruit і без участі AI
project: hrm
status: accepted
owners: [Serhii Mozhovyi]
rfc: ../initiatives/2026-12-platform-architecture/rfc.md
jira: []
superseded_by:
created: 2026-12-11
updated: 2026-12-11
---

# ADR-0024: Висновок психолога про кандидата — порт Recruiting.Contracts, який реалізує Psychology

## Контекст

БВ-4 [BRD психологічної підтримки](../initiatives/2026-12-psychological-support/brd.md) вимагає картку психодіагностики
кандидата з висновком «рекомендовано», «не рекомендовано» чи «умовно рекомендовано під відповідальність керівника».
ADR-0005 і Q-40 кажуть, що рекрутер і керівник бачать лише висновок. Дизайн —
[TDD «Психологія, зріз 2»](../initiatives/2026-12-psychological-support/tdd/candidate-assessments.md).

[ADR-0014](0014-psychology-isolation-in-process.md) дозволяє виводити зі схеми `psych` лише сигнали без змісту й агрегати
з порогом. Висновок про конкретного кандидата не є ні тим, ні іншим, тож для нього потрібне окреме правило. Стан коду на
2026-12-11 (`056ce20`):

- архітектурний тест `PsychologyRules` дозволяє Psychology посилатися лише на Contracts Access, Notifications і Org. На
  Psychology не посилається жоден модуль, а в `Psychology.Contracts` лежить лише маркер збірки;
- Recruiting уже отримує статус анкети через порт `IQuestionnaireStatusSource`, який реалізує CandidatePortal: Recruiting
  збирає `IEnumerable<…>`, а ребро графа йде від реалізації до `Recruiting.Contracts`;
- у воронці є етап `psych_check` («Перевірка психолога»), але висновку психолога в системі немає;
- `audit.change_log` пише назви змінених полів `recruit` (значення `[Sensitive]` маскуються). Його читає `hr_admin`.

## Рішення

- **Напрям залежності.** Порт `IPsychAssessmentStatusSource` і його DTO лежать у `Recruiting.Contracts`. Реалізує порт
  Psychology. Psychology також читає чергу кандидатів на етапі `psych_check` через `IPsychCheckDirectory`
  (`Recruiting.Contracts`). З'являється одне нове ребро графа: Psychology → `Recruiting.Contracts`. На Psychology
  і далі ніхто не посилається, а `Psychology.Contracts` лишається порожнім.
- **Що виходить зі схеми `psych`.** Лише код висновку (`recommended`, `conditional`, `not_recommended`), вид активності,
  дата передачі, номер редакції та відмітка про прийняття відповідальності (хто й коли). Ще можуть виходити рекомендації
  для адаптації, але тільки за окремим тоглом (вимкнений, Q-40) і тільки ті, які психолог написав саме для керівника.
  Коментар психолога, результати й нотатки не виходять нікуди.
- **Без копії.** Recruiting читає висновок наживо в процесі `Hrm.Web` або `Hrm.Worker` і не зберігає його в `recruit`,
  у подіях, повідомленнях, `audit.change_log`, AI-задачах чи ключах ідемпотентності. Відповідальність керівника за
  «умовно рекомендовано» записує Psychology у `psych` через вузьку команду порту `AcceptResponsibility`. Інших записів
  ззовні в `psych` немає.
- **Журнал перед даними.** Кожне читання висновку для показу (карта найму) пише рядок `view_status` у `psych.access_log`
  з id користувача до того, як щось віддати. Якщо запис не вдався, порт повертає `unavailable` і жодного поля даних.
  Перевірка під час переходу етапу нічого не показує, тому журналу не пише.
- **Хто бачить.** Перевіряє Recruiting: видимість заявки й новий дозвіл `recruiting.psych-conclusion.read`. Порт
  довіряє викликачу, як і `IApplicationDirectory`. Зовнішні читачі не отримують дозволів `psych.*`.
- **AI ніколи.** Типи AI Recruiting не залежать від порту (архітектурний тест). Висновок не потрапляє в дані, які
  збирає AI.

## Наслідки

- ➕ Рекрутер і керівник бачать висновок у карті найму, а «умовно рекомендовано» отримує явне рішення керівника, яке
  неможливо обійти переходом на офер.
- ➕ У схемах, які читає `hrm_app`, немає жодного сліду психодіагностики. Після ретенції (3 роки) висновок зникає й з
  карти найму.
- ➖ Карта найму залежить від доступності Psychology. Якщо модуль недоступний, висновок має стан `unavailable`, а перехід
  на офер чи найм з увімкненим тоглом дає 503.
- ➖ Висновок не можна фільтрувати чи рахувати в Recruiting і Reports (дошки, звіти воронки). Агрегати рахуються лише в
  Psychology з порогом.
- ➖ З'являється перший запис у `psych` від користувача, що не є психологом. Він вузький: одна команда, одне поле.

## Розглянуті альтернативи

| Варіант | Чому ні |
|---|---|
| Копія висновку в `recruit.psych_conclusion`, як `security_check` | Висновок потрапив би в схему `hrm_app`, в `audit.change_log` і в бекапи без ключа Psychology, а ретенція `psych` його б не видаляла |
| Подія Psychology → Recruiting через `platform.outbox_message` | Потрібен `insert` для `hrm_psych` поза `psych` (ADR-0014), і вийшла б та сама копія |
| Порт у `Psychology.Contracts`, Recruiting → Psychology | Порушує правило «на Psychology не посилається ніхто» (SDR-0001 п. 3) і відкриває типи Psychology всім модулям |
| Відповідальність керівника — поле `ManagerDecision` у `recruit` | Назва поля в `audit.change_log` розкриває висновок «умовно» для `hr_admin` |

## Посилання

- [ADR-0014](0014-psychology-isolation-in-process.md), [ADR-0005](0005-keycloak-role-matrix.md),
  [ADR-0007](0007-ai-via-hooks.md), [SDR-0001](../sdr/0001-sensitive-data-protection.md)
- [TDD «Психологія, зріз 2»](../initiatives/2026-12-psychological-support/tdd/candidate-assessments.md); Q-40, Q-195–Q-202

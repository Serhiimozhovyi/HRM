---
type: tdd
title: Намір звільнитися — конфіденційне звернення до HR-партнера
project: hrm
status: shipped
owners: [Serhii Mozhovyi]
prd: ../brd.md
jira: []
pr: []
created: 2026-12-22
updated: 2026-12-22
---

# Намір звільнитися — дизайн

## Мета і критерій успіху

Працівник повідомляє HR-партнеру, що думає про звільнення (БВ-8), і до надсилання бачить, хто це прочитає. Ні керівник, ні кадровик не
дізнаються про звернення з жодного екрана, сповіщення чи журналу змін.

## Не цілі

Заява на звільнення, автоматичне створення справи, прогноз звільнень.

## Рішення

Коло читачів і зберігання — [ADR-0041](../../../adr/0041-leave-intent-confidential.md).

- Дані: `onboard.leave_intent`; одне відкрите звернення на людину (унікальний індекс).
- API працівника: `GET/POST /offboarding/my/intent`, `POST …/withdraw`. API HRBP: `GET /offboarding/intents`, `GET …/{id}`, `POST …/take`,
  `POST …/close` з підсумком «залишається», «звільняється» чи «інше».
- Екрани: `/me/leave-intent` («Конфіденційно до HR»), `/offboarding/intents` («Конфіденційні звернення»).
- Подія `offboarding.intent-submitted` несе лише id. HRBP отримує сповіщення в застосунку й пункт у «Вхідних» без імені; листа немає.
- Дозвіл `offboarding.intent.read` — лише `hrbp`. Тогл `offboarding.leave-intent` вимкнено до відповіді на Q-73.
- Видалення за строком — джоба `onboarding-retention`, без перевірки тоглів.

## Розгортання і відкат

Міграції Onboarding, Settings, Access, Notifications. Відкат — вимкнути тогл. Перед увімкненням перевірити, що кожен підрозділ має HRBP.

## Перевірка

`EngagementTests` (`Leave_intent_*`, `Hrbp_never_*`, `Manager_with_the_hrbp_role_*`), `leave-intent.spec.ts`, прохід ролями 2026-12-22.

## Ризики й відкриті питання

Q-73, Q-396, Q-397.

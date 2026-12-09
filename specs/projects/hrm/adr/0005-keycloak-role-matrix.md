---
type: adr
title: Вхід користувачів — через Keycloak (OIDC), права — матриця ролей у HRM
project: hrm
status: accepted
owners: [Serhii Mozhovyi]
rfc:
jira: []
superseded_by:
created: 2026-12-09
updated: 2026-12-09
---

# ADR-0005: Keycloak і матриця ролей

## Контекст

Harvest і KIT автентифікують користувачів через Keycloak (realm `astarta`). Користувачі HRM — ті самі працівники.
Ролі з ТЗ: Recruiter, Hiring Manager, HRBP, Security, Candidate, Employee, IT/Admin, HR Admin, а також психолог і
фінанси (C&B).

## Рішення

- Автентифікація — Keycloak OIDC: JWT Bearer для API, сесія для SPA, як у KIT. Для Astarta — realm `astarta`;
  для іншого клієнта — його Keycloak або його realm (див. ADR-0004).
- Власного сервера ідентичності (ASP.NET Identity, OpenIddict) не робимо.
- Авторизація — у HRM: ролі й матриця «роль × дія/ендпоінт», адмінка ролей, як у KIT.
- Кандидати не мають облікових записів у Keycloak працівників: анкета кандидата відкривається за персональним
  посиланням з обмеженим строком (деталі — у TDD анкети).
- Дані консультацій психолога бачить лише психолог; керівник бачить тільки статус (деталі — в SDR психологічного модуля).

## Наслідки

- ➕ Єдиний вхід з іншими застосунками; мінус тиждень роботи над фундаментом.
- ➖ Залежність від доступності Keycloak; при продажу клієнт має мати OIDC-провайдера.

## Розглянуті альтернативи

| Варіант | Чому ні |
|---|---|
| ASP.NET Identity + OpenIddict | Дублює Keycloak, окремі паролі для тих самих людей |

## Посилання

- `agrichainkyiv/lams-kit` `CLAUDE.md`, «Host & request pipeline», «Role & permission management»

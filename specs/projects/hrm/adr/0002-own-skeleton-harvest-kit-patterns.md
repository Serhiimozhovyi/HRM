---
type: adr
title: Каркас HRM пишемо самі на .NET 10 + Angular за патернами Harvest і LAMS-Kit, без ABP і без форку опенсорс HRM
project: hrm
status: accepted
owners: [Serhii Mozhovyi]
rfc:
jira: []
superseded_by:
created: 2026-12-09
updated: 2026-12-09
---

# ADR-0002: Власний каркас за патернами Harvest і KIT

## Контекст

Продукт має бути придатним до продажу. Зрілих опенсорс HRM на .NET немає: Frappe HR, Odoo Community і Horilla
написані на Python, закривають близько 45% ТЗ і мають GPL або Enterprise-обмеження. ABP Framework дає готові
модулі, але це великий фреймворк зі своїми конвенціями. У команди (Serhii + Claude) вже є два робочі .NET-проєкти,
Harvest і LAMS-Kit, з перевіреними рішеннями.

## Рішення

- Бекенд: .NET 10, ASP.NET Core. EF Core 10 для моделі й міграцій, Dapper для звітів і складних запитів, лише
  параметризований SQL.
- Фронт: Angular (актуальна LTS-версія), локаль `uk`, дати `DD.MM.YYYY`, власна дизайн-система Talent OS.
- Фонові задачі — Hangfire, реальний час — SignalR, логи — Elasticsearch, метрики — Prometheus.
- Беремо патерни з наших проєктів, а не з фреймворків:
  - аудит змін — EF-інтерцептор у тій самій транзакції, таблиця аудиту незмінна (KIT, `CrmAuditSaveChangesInterceptor`);
  - права — матриця «роль × дія/ендпоінт» (KIT, `RolePermissionHandler`);
  - конструктор звітів над SQL-поданнями в схемі `reports` (Harvest → KIT);
  - MCP на `ModelContextProtocol.AspNetCore` з персональними токенами й журналом викликів (Harvest.Api);
  - вимикачі функцій — тогли в БД, а не env (див. ADR-0006).
- З опенсорс HRM беремо лише модель даних і процеси (насамперед Frappe HR і Horilla). Код із GPL/AGPL-проєктів не
  копіюємо. Залежності — лише MIT, Apache, BSD або LGPL як бібліотеки.

## Наслідки

- ➕ Одна кодова культура з Harvest і KIT: легше рев'ю, перенос коду й рішень, передача задач агентам.
- ➕ Немає прив'язки до ліцензії й оновлень чужого фреймворку; продукт можна продавати.
- ➖ Фундамент (права, аудит, тогли, звіти) пишемо самі: орієнтовно тиждень, з урахуванням ADR-0004 і ADR-0005.

## Розглянуті альтернативи

| Варіант | Чому ні |
|---|---|
| Форк Frappe HR / Odoo / Horilla | Python, ~45% ТЗ, GPL або Enterprise-обмеження, чужий UI |
| Форк Ever Gauzy (Angular) | AGPL-3.0, бекенд NestJS, HR-частина ~20% ТЗ |
| ABP Framework | Великий фреймворк зі своїми конвенціями; більшість його переваг перекривають наші патерни й Keycloak |

## Посилання

- Порівняння опенсорс HRM: https://claude.ai/artifact/D8yZKR6XR2eyghp6s4vFiV
- `agrichainkyiv/lams-kit` `CLAUDE.md`, `agrichainkyiv/harvesttracker` `CLAUDE.md`

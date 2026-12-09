# Локальний стенд Talent OS

Лише для розробки. Паролі нижче навмисно прості й **не використовуються нікуди, крім цього стенду**.

## Підйом

```bash
./build.sh up          # docker compose up -d + Hrm.Migrator (схеми, довідники, Local-сід)
dotnet run --project src/backend/Hosts/Hrm.Web --environment Local      # http://localhost:5080
dotnet run --project src/backend/Hosts/Hrm.Worker --environment Local   # Hangfire: outbox-dispatch, email-send
```

| Сервіс | Адреса |
|---|---|
| Hrm.Web (BFF + API, Scalar на `/scalar`) | http://localhost:5080 |
| Keycloak (адмінка `admin` / `admin-local-dev`) | http://localhost:8080 |
| Mailpit (усі листи) | http://localhost:8025 |
| PostgreSQL (`hrm` / `hrm-local-dev`, БД `hrm`) | localhost:5432 |

## Користувачі realm `hrm-local`

| Логін | Пароль | Ролі в HRM (Local-сід, область `all`) |
|---|---|---|
| `recruiter` | `recruiter-dev` | recruiter |
| `manager` | `manager-dev` | hiring_manager |
| `hradmin` | `hradmin-dev` | hr_admin, it_admin |

Ролі видає `Hrm.Migrator` у середовищі `Local` (`LocalSeed:Enabled`), ідентифікатори користувачів фіксовані в
`keycloak/hrm-local-realm.json`. Клієнт `hrm-web` — confidential, секрет `hrm-local-dev-secret` (лише локально).

## Сценарій перевірки

1. Увійти як `hradmin`, відкрити «Імпорт оргструктури» й завантажити `samples/org-import.xlsx`.
2. Увійти як `manager`, створити заявку зі штатної одиниці, подати.
3. Дочекатися джоби `outbox-dispatch` (щохвилини): у `recruiter` з'явиться повідомлення, лист — у Mailpit.
4. Увійти як `hradmin`, погодити заявку: відкриється вакансія.

## Файл імпорту

`samples/org-import.xlsx` — вигадані дані; аркуші `departments`, `positions`, `staffing_units`, `employees`. Згенерований
тестом: `GENERATE_SAMPLES=1 dotnet test --project src/backend/Tests/Hrm.IntegrationTests` (з каталогу `src/backend`).

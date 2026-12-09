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

| Логін | Пароль | Ролі в HRM (Local-сід) |
|---|---|---|
| `recruiter` | `recruiter-dev` | recruiter, піддерево «Комерційний департамент» |
| `manager` | `manager-dev` | hiring_manager, піддерево «Комерційний департамент» |
| `hradmin` | `hradmin-dev` | hr_admin, it_admin, область `all` |

Ролі видає `Hrm.Migrator` лише в середовищі `Local` з `LocalSeed:Enabled=true`: спершу він імпортує `samples/org-import.xlsx` (джерело `file:org`, якщо ще не імпортовано), потім видає ролі з областями піддерева на підрозділ `D-SALES`. Сід ідемпотентний, повторний запуск виправляє області. Ідентифікатори користувачів фіксовані в `keycloak/hrm-local-realm.json`. Клієнт `hrm-web` — confidential, секрет `hrm-local-dev-secret` (лише локально).

## Сценарій перевірки

1. Оргструктуру вже імпортовано сідом; за потреби увійти як `hradmin` і повторно завантажити `samples/org-import.xlsx` в «Імпорт оргструктури».
2. Увійти як `manager`, створити заявку зі штатної одиниці, подати.
3. Дочекатися джоби `outbox-dispatch` (щохвилини): у `recruiter` з'явиться повідомлення, лист — у Mailpit.
4. Увійти як `hradmin`, погодити заявку: відкриється вакансія.

## Файл імпорту

`samples/org-import.xlsx` — вигадані дані; аркуші `departments`, `positions`, `staffing_units`, `employees`. Згенерований
тестом: `GENERATE_SAMPLES=1 dotnet test --project src/backend/Tests/Hrm.IntegrationTests` (з каталогу `src/backend`).

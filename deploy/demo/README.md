# Демо HRM AgriChain на власному комп'ютері

Увесь застосунок (база, вхід через Keycloak, пошта для перевірки листів, API, обидва інтерфейси й фонові задачі) в Docker.
Окремо ставити .NET чи Node не треба. Лише для показу: паролі й ключі — dev-значення стенду Local.

## Запуск

1. Встановити й запустити [Docker Desktop](https://www.docker.com/products/docker-desktop/).
2. У Терміналі з теки репозиторію:

   ```bash
   docker compose -f deploy/demo/docker-compose.yml up -d --build
   ```

   Перший раз збирання триває 5–10 хвилин, далі запуск — до хвилини.
3. Відкрити http://localhost:5080 і увійти одним із тестових користувачів.

| Хто | Логін / пароль | Що дивитися |
|---|---|---|
| Кадровик | `hradmin` / `hradmin-dev` | вакансії й воронка, кандидати, анкети, прийом і адаптація |
| Керівник | `manager` / `manager-dev` | кабінет керівника: команда, відсутності, строки, новачки |
| СБ | `security` / `security-dev` | перевірка СБ (розділ IV анкети) |
| Новачок | `newcomer` / `newcomer-dev` | «Мій план» адаптації |

Решта користувачів — у [`deploy/local/README.md`](../local/README.md). Щоб змінити користувача, натисніть «Вийти» праворуч угорі.

| Адреса | Що |
|---|---|
| http://localhost:5080 | застосунок для працівників |
| http://localhost:5090/q#… | анкета кандидата (посилання приходить листом) |
| http://localhost:8025 | Mailpit: усі листи, які надсилає система (анкети, коди, повідомлення) |
| http://localhost:8080 | Keycloak (адмінка `admin` / `admin-local-dev`) |

## Зупинка й очищення

```bash
docker compose -f deploy/demo/docker-compose.yml down      # зупинити, дані лишаються
docker compose -f deploy/demo/docker-compose.yml down -v   # зупинити й стерти всі демо-дані
```

Оновити до свіжої версії: `git pull`, потім знову команду запуску з `--build`.

## Обмеження демо

- Порти 5432, 8080, 8025, 5080, 5090 мають бути вільні (не запускайте одночасно з `deploy/local`).
- AI-задачі з персональними даними кандидатів вимкнені (`AiTasks:CandidatePersonalData:Enforce`), бо БД у контейнері
  застосунок вважає ознакою продакшну.
- Файли зберігаються на диску контейнера (том `files-data`), без MinIO й антивірусу.
- Бекенд ходить у Keycloak за адресою `keycloak:8080`, браузер — `localhost:8080` (`KC_HOSTNAME_BACKCHANNEL_DYNAMIC`).
- Якщо `quay.io` недоступний, задайте інший образ Keycloak: `KEYCLOAK_IMAGE=keycloak/keycloak:26.4 docker compose …`.

# Локальний стенд Talent OS

Лише для розробки. Паролі нижче навмисно прості й **не використовуються нікуди, крім цього стенду**.

## Підйом

```bash
./build.sh up          # docker compose up -d + Hrm.Migrator (схеми, довідники, Local-сід)
ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local dotnet run --project src/backend/Hosts/Hrm.Web      # http://localhost:5080
ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local dotnet run --project src/backend/Hosts/Hrm.Worker   # Hangfire: outbox-dispatch, email-send, recruiting-sla, vacancy-age
```

| Сервіс | Адреса |
|---|---|
| Hrm.Web (BFF + API, Scalar на `/scalar`) | http://localhost:5080 |
| Hrm.Public (анкета кандидата, `/public/v1/questionnaire/*`, `/health`) | http://localhost:5090 |
| Keycloak (адмінка `admin` / `admin-local-dev`) | http://localhost:8080 |
| Mailpit (усі листи) | http://localhost:8025 |
| PostgreSQL (`hrm` / `hrm-local-dev`, БД `hrm`) | localhost:5432 |
| MinIO: S3 API / консоль (`hrm-local` / `hrm-local-dev-secret`) | http://localhost:9000 / http://localhost:9001 |
| ClamAV (лише профіль `antivirus`) | localhost:3310 |

## Файли (резюме кандидатів) і антивірус

Local зберігає файли в **MinIO** (`Files:Storage = S3` в `appsettings.Local.json`): той самий код `S3FileStorage`, що піде в проду
для клієнтів без Azure, тож Local перевіряє реальний шлях. Бакет `hrm-files` створюється при першому завантаженні. Диск
(`Files:Storage = Disk`, каталог `Files:Disk:Root`, за замовчуванням тимчасовий каталог ОС) лишається для тестів і запуску
без Docker: достатньо перевизначити `Files__Storage=Disk`.

Антивірус ClamAV піднімається окремо (образ великий, перший старт завантажує бази сигнатур кілька хвилин):

```bash
docker compose -f deploy/local/docker-compose.yml --profile antivirus up -d --wait clamav
```

Потім увімкніть тогл `files.antivirus` (Local-сід його не вмикає: без запущеного ClamAV завантаження файлу з увімкненим
тоглом повертає 503 «не вдалося перевірити файл»). Із вимкненим тоглом файли приймаються зі статусом `skipped`. Перевірити детектор можна тестовим рядком EICAR у файлі `.pdf`
(починається з `%PDF`): такий файл зберігається зі статусом `infected` і не віддається. Ліміти (розмір, типи) — у Settings:
`files.max-bytes`, `files.allowed-extensions`.

## Користувачі realm `hrm-local`

| Логін | Пароль | Ролі в HRM (Local-сід) |
|---|---|---|
| `recruiter` | `recruiter-dev` | recruiter, піддерево «Комерційний департамент» |
| `manager` | `manager-dev` | hiring_manager, піддерево «Комерційний департамент» |
| `manager2` | `manager2-dev` | hiring_manager, піддерево «Комерційний департамент» (другий керівник; на стенді — лише з `STAND_DEMO=1`, див. `deploy/stand/README.md`) |
| `hradmin` | `hradmin-dev` | hr_admin, it_admin, область `all` |
| `security` | `security-dev` | security, область `all` (розділ IV анкети, висновок СБ) |
| `employee` | `employee-dev` | employee, область `own` (самозапис до психолога) |
| `psychologist` | `psychologist-dev` | psychologist (роль видає лише Psychology) + рядок у `psych.staff`, кілька вільних слотів |
| `psychlead` | `psychlead-dev` | psych_lead + рядок `psych.staff` (також у `Psychology:BootstrapLeads` Local) |
| `mentor` | `mentor-dev` | employee, область `own` (наставник у сідових справах адаптації) |
| `it` | `it-dev` | it_admin, піддерево «Комерційний департамент» (задачі ІТ адаптації) |
| `facilities` | `facilities-dev` | facilities, піддерево «Комерційний департамент» (задачі АГС адаптації) |
| `hrbp` | `hrbp-dev` | hrbp, піддерево «Полтавський кластер» (кабінет керівника: перемикач підрозділів, погодження заявок) |
| `military` | `military-dev` | military_clerk, область `all` («Військовий облік Тестовий»: реєстр, імпорт, задачі військово-облікового столу; `hr_admin` цих даних не бачить) |
| `militarylead` | `militarylead-dev` | military_lead, піддерево «Комерційний департамент» («Відповідальний ВО Тестовий»: перегляд, задачі й ескалація за 7 днів) |
| `veterancoord` | `veterancoord-dev` | veteran_coordinator, область «піддерево зразка» («Координатор ветеранів Тестовий»: картки й запити ветеранського напряму у своїй області; вигадані картки В-001…В-005) |
| `veteranlead` | `veteranlead-dev` | veteran_lead, область `all` («Відповідальний за ветеранів Тестовий»: усі картки, передача координатора) |
| `learning` | `learning-dev` | learning_admin, область `all` («Навчання Тестовий»: каталог курсів, призначення, проходження, запити HR на навчання, імпорт і запис у LMS) |
| `payapprover` | (у realm-файлі, як в інших) | роль `pay_approver` (лише Local: `hradmin.request.read` + `hradmin.request.decide-pay` + `notifications.read`, без `hradmin.hr-event.pay`), піддерево «Полтавський кластер» («Погоджувач Тестовий»: бачить у «Вхідних» і погоджує запит на зміну окладу, але нового окладу ніде не бачить; Q-210 підпитання «а») |
| `newcomer` | `newcomer-dev` | employee, область `own`; підтверджений email `newcomer@talent-os.local` прив'язує до сідової справи |

Ролі видає `Hrm.Migrator` лише в середовищі `Local` з `LocalSeed:Enabled=true`: спершу він імпортує `samples/org-import.xlsx` (джерело `file:org`, якщо ще не імпортовано), потім видає ролі з областями піддерева на підрозділ `D-SALES`. Сід ідемпотентний, повторний запуск виправляє області. Ідентифікатори користувачів фіксовані в `keycloak/hrm-local-realm.json`. Клієнт `hrm-web` — confidential, секрет `hrm-local-dev-secret` (лише локально).

### Нові користувачі в realm-файлі

Keycloak імпортує `keycloak/hrm-local-realm.json` лише при першому старті контейнера (`--import-realm` пропускає наявний realm).
Зміни самого realm (назва продукту й українська мова сторінки входу) потребують варіанта 1 або 3.
Якщо стенд піднято до появи користувачів `mentor`, `it`, `facilities`, `newcomer`, `hrbp`, `military`, `militarylead`, `learning`, `veterancoord`, `veteranlead`, `payapprover`, вони в Keycloak відсутні. Варіанти:

```bash
# 1) перестворити лише контейнер Keycloak (дані realm живуть у контейнері — імпорт відбудеться заново; сесії скинуться)
docker compose -f deploy/local/docker-compose.yml up -d --force-recreate --wait keycloak
# 2) або без перезапуску: partial import користувачів із файлу (OVERWRITE, id ті самі)
python3 deploy/local/keycloak/sync-users.py --only mentor,it,facilities,newcomer,hrbp,military,militarylead,learning,veterancoord,veteranlead,payapprover
# 3) або повністю з нуля (видаляє й БД стенду, далі ./build.sh up)
docker compose -f deploy/local/docker-compose.yml down -v
```

Після будь-якого варіанту запустіть `Hrm.Migrator` (`./build.sh up`), щоб сід видав ролі й прив'язав сідові справи адаптації.

### Прив'язка новачка (адаптація)

Обліковий запис новачка прив'язується до справи автоматично лише якщо: робочий email із закритого ІТ пункту «обліковий запис»
збігається з підтвердженим email користувача, акаунт уперше з'явився в HRM **після** закриття цього пункту, і користувач не є
керівником, наставником чи виконавцем цього пункту у справі. Інакше в історії справи — «потребує прив'язки кадровиком», і
`hradmin` прив'язує вручну на картці справи. Сід Local закриває пункт «обліковий запис» сідової справи до першого входу
`newcomer`, тож перший вхід `newcomer` прив'язує його автоматично.

Ролі видає `Hrm.Migrator` лише в середовищі `Local` з `LocalSeed:Enabled=true`: спершу він імпортує `samples/org-import.xlsx` (джерело `file:org`, якщо ще не імпортовано), потім видає ролі з областями піддерева на підрозділ `D-SALES`. Сід ідемпотентний, повторний запуск виправляє області. Ідентифікатори користувачів фіксовані в `keycloak/hrm-local-realm.json`. Клієнт `hrm-web` — confidential, секрет `hrm-local-dev-secret` (лише локально).

## Ролі БД і Psychology (Local)

- Hrm.Migrator працює роллю власника (`ConnectionStrings:HrmMigrator`, у Local `hrm`/`hrm-local-dev`); Hrm.Web і Hrm.Worker — роллю `hrm_app` (`ConnectionStrings:Hrm`, пароль `hrm-app-local-dev`): DML у всіх схемах модулів, окрім `psych`, `audit.*` лише select/insert, без DDL. Модуль психологічної підтримки працює роллю `hrm_psych` (`ConnectionStrings:HrmPsych`, пароль `hrm-psych-local-dev`) і бачить лише схему `psych`. Усі dev-паролі лише для Local.
- `./build.sh up` після Мігратора вмикає вхід для `hrm_app`, `hrm_psych`, `hrm_public`. Нові модулі (напр. `onboard`) окремих грантів для `hrm_app` не потребують: скрипт Мігратора видає права в схемах усіх модулів, зареєстрованих у `ModuleCatalog`, і платформних (`hangfire`); схеми, створені вручну, прав не отримують.
- Окремі dev-ключі шифрування Psychology — `Psychology:Encryption:*` в `appsettings.Local.json` (не ті, що `Encryption:*`).
- Сід Psychology: користувачі `psychologist`, `psychlead`, `employee` (вигадані, без жодного змісту консультацій); вхід `employee` → «Записатися на консультацію» (самозапис), `psychologist` → кабінет психолога (розклад, картки). Тогли `psych*` у Local вмикає сід.
- Якщо матриця ролей порушена (напр. `hrm_app` отримав право на `psych`), ендпоінти `/api/v1/psych` відповідають 503 `psych_isolation_broken`; Мігратор поза Local зупиняє деплой.

## Сценарій перевірки

1. Оргструктуру вже імпортовано сідом; за потреби увійти як `hradmin` і повторно завантажити `samples/org-import.xlsx` в «Імпорт оргструктури».
2. Увійти як `manager`, створити заявку зі штатної одиниці, подати.
3. Дочекатися джоби `outbox-dispatch` (щохвилини): у `recruiter` з'явиться повідомлення, лист — у Mailpit.
4. Увійти як `hradmin`, погодити заявку: відкриється вакансія.

## Кандидати й воронка (зріз 1)

1. `recruiter` додає кандидата (`POST /api/v1/recruiting/candidates`), перевіряє збіги (`.../candidates/match`), завантажує
   резюме (`.../candidates/{id}/files`), додає на вакансію (`.../vacancies/{id}/applications`).
2. Рух етапами — `POST .../applications/{id}/move`; лист кандидату з'являється в Mailpit, коли працюють `outbox-dispatch` і
   `email-send` (кандидат має email, `sendLetter` не вимкнено, тогл `recruiting.letters` увімкнено).
3. Перехід на «Співбесіда з керівником» дає `manager` повідомлення в застосунку й лист.
4. Джоби `recruiting-sla` (08:00) і `vacancy-age` (08:05) за Києвом можна запустити з Hangfire вручну; пороги віку вакансії
   (`recruiting.vacancy-age-days`, за замовчуванням `60,90`) і поріг схожості ПІБ (`recruiting.duplicate-similarity`, `0.6`) — в Settings.

## Файл імпорту

`samples/org-import.xlsx` — вигадані дані; аркуші `departments`, `positions`, `staffing_units`, `employees` і `employment_terms` (доплата, суміщення, виконання обов'язків і тимчасове переведення зі строками 7, 14, 30 і 40 днів від дати генерації; два працівники без дати прийому показують правило «Немає дати прийому»). Згенерований
тестом: `GENERATE_SAMPLES=1 dotnet test --project src/backend/Tests/Hrm.IntegrationTests` (з каталогу `src/backend`).

`samples/military.xlsx` і `samples/military.json` — вигадані записи військового обліку для ручного імпорту (`POST /api/v1/military/import`, роль `military_clerk`; обидва файли дають однаковий результат). Особи зіставляються з `employees.ext_ref` зразка оргструктури (джерело `file:org`). У Local заглушка `HrAdmin:Military:Adapter=stub` сама створює вигадані записи для осіб зразка, а `Hrm.Migrator` одразу запускає синхронізацію, перевірку даних і строки.

`samples/lms-import.xlsx` — вигадані дані LMS для імпорту адміністратором навчання (`POST /api/v1/development/lms/import`, роль `learning_admin`): аркуш `courses` (12 курсів) і `completions` (проходження осіб зразка оргструктури за `employees.ext_ref`, ключ учня — `Development:Lms:UserMatch=idnumber`). Згенерований тестом (`GENERATE_SAMPLES=1`). У Local адаптер `Development:Lms:Adapter=stub` дає ті самі курси без файлу, а `Hrm.Migrator` одразу застосовує його й створює вигадане масове призначення «Охорона праці (вигадане)».

## Анкета кандидата (зріз 2)

- Хост `Hrm.Public` запускається окремо: `ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local dotnet run --project src/backend/Hosts/Hrm.Public` (порт 5090). Він підключається до БД роллю `hrm_public` (рядок `ConnectionStrings:HrmPublic`); Hrm.Migrator створює її без входу й при кожному запуску відновлює її гранти, `./build.sh up` вмикає вхід із локальним паролем `hrm-public-local-dev` (лише для Local; у проді роль створює DBA, див. [`deploy/README.md`](../README.md)). До MinIO хост ходить власними ключами з `Public:Files:S3` (у Local — ті самі dev-ключі).
- Dev-ключі шифрування полів (`Encryption:FieldKey`, `Encryption:BlindIndexKey`) лежать лише в `appsettings.Local.json`; поза Local хост не стартує без них.
- Сценарій: рекрутер на картці заявки натискає «Надіслати анкету» (або заявка переходить на етап «Перевірка СБ» при ввімкненому `portal.auto-send`), лист із посиланням і кодом видно в Mailpit (http://localhost:8025), далі кандидат працює за посиланням `Portal:PublicBaseUrl/q#<токен>` (токен у фрагменті: на сервер він іде лише в тілі POST).

### Фронтенд анкети й повний сценарій

Два застосунки збираються `./build.sh frontend` (або `npm run build` і `npm run build:portal` у `src/frontend`): `dist/talent-os/browser` і `dist/candidate-portal/browser`. Хости віддають їх статикою з `ASPNETCORE_WEBROOT` (абсолютний шлях):

```bash
export Files__Storage=Disk Files__Disk__Root=/tmp/hrm-files   # без MinIO
ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local ASPNETCORE_WEBROOT=$PWD/src/frontend/dist/talent-os/browser dotnet run --project src/backend/Hosts/Hrm.Web          # 5080
ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local ASPNETCORE_WEBROOT=$PWD/src/frontend/dist/candidate-portal/browser dotnet run --project src/backend/Hosts/Hrm.Public  # 5090
DOTNET_ENVIRONMENT=Local dotnet run --project src/backend/Hosts/Hrm.Worker                                                          # листи й outbox
```

Для розробки: `npm run start:portal` у `src/frontend` (порт 4300, `/public` проксується на 5090).

Сценарій: `recruiter` на картці найму натискає «Надіслати анкету» → Worker (до 2 хв: `outbox-dispatch` і `email-send` щохвилини) кладе лист із посиланням `/q#<токен>` у Mailpit → кандидат відкриває посилання, просить код (другий лист), заповнює й надсилає → `hradmin` у «Анкети кандидатів» бачить розділи I–III, V і документи (розділ IV — ні), виправляє, позначає «Перевірено», вивантажує xlsx/JSON, «Внесено в 1С» → `security` у «Перевірка СБ» бачить розділ IV й документи та записує висновок (його видно на картці найму рекрутеру).

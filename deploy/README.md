# Розгортання Talent OS: роль БД і секрети

Локальний стенд — [`local/README.md`](local/README.md). Тут — що потрібно від DBA та адміністратора Key Vault у
PredProd/Prod для хостів, особливо для публічного `Hrm.Public` (анкета кандидата, SDR-0001 п. 1, ADR-0010).

## Ролі БД `hrm_migrator`, `hrm_app`, `hrm_psych` (для DBA)

Застосунок працює не від імені власника схем (SDR-0001 п. 1, ADR-0014). Три ролі, три рядки підключення:

| Роль | Хто використовує | Рядок (Key Vault) | Права |
|---|---|---|---|
| `hrm_migrator` | лише Hrm.Migrator | `hrm--ConnectionStrings--HrmMigrator` | власник усіх схем і таблиць; DDL, `CREATE ROLE` бажано |
| `hrm_app` | Hrm.Web, Hrm.Worker | `hrm--ConnectionStrings--Hrm` | `usage` на схеми, `select/insert/update/delete` на таблиці всіх схем модулів, окрім `psych`; `audit.*` — лише `select, insert`; `__ef_migrations_history` — нічого; жодних прав у `psych` |
| `hrm_psych` | модуль Psychology у Web і Worker | `hrm--ConnectionStrings--HrmPsych` | лише схема `psych`: DML на таблиці, `psych.change_log` і `psych.access_log` — лише `select, insert`; `execute` на `psych.purge_logs`; нічого поза `psych` |

Скрипти грантів (`AppRoleGrants`, `PsychRoleGrants`) Мігратор виконує при кожному запуску й одразу перевіряє матрицю через
`has_schema_privilege`/`has_table_privilege`; порушення (напр. `hrm_app` має права на `psych`, `hrm_psych` бачить `recruit`,
роль — власник таблиць чи superuser) **зупиняють деплой**. Hrm.Web і Worker повторюють перевірку під своїми підключеннями:
при порушенні ендпоінти `/api/v1/psych` відповідають 503 `psych_isolation_broken`, джоби Psychology не працюють, решта
застосунку працює. Скрипт `hrm_app` обходить усі схеми, тож нові модулі (напр. `onboard`) не потребують окремих грантів.

Що робить DBA один раз на середовище (без `CREATEROLE` у `hrm_migrator` — ролі створює DBA, інакше Мігратор створить їх сам без входу):

```sql
create role hrm_app   login password '<з генератора, лише Key Vault>';
create role hrm_psych login password '<інший пароль>';
grant connect on database <db> to hrm_app, hrm_psych;
-- hrm_migrator: власник БД/схем; без SUPERUSER
```

Секрети Psychology (Key Vault, префікс `hrm--`, ті самі хости Web/Worker/Migrator; `Hrm.Public` їх не отримує):

| Секрет | Що це |
|---|---|
| `hrm--ConnectionStrings--HrmPsych` | Рядок ролі `hrm_psych` |
| `hrm--ConnectionStrings--HrmMigrator` | Рядок ролі `hrm_migrator` (лише Migrator) |
| `hrm--Psychology--Encryption--FieldKey`, `...FieldKeyVersion`, `...RetiredFieldKeys--<версія>`, `...BlindIndexKey` | Власні ключі модуля, **інші**, ніж `hrm--Encryption--*` (HKDF-домен `psych`) |
| `hrm--Psychology--BootstrapLeads--0`, `--1`, … | `sub` із Keycloak перших головних психологів (зміна лише PR з рев'ю) |

Без `HrmPsych` або ключів модуль недоступний (503 `psych_unavailable`), решта застосунку працює; тогли `psych*` не вмикаються.

Перевірка після розгортання (під відповідною роллю; усі три мають завершитися `permission denied`):
`select count(*) from psych.client;` під `hrm_app`; `select count(*) from recruit.application;` під `hrm_psych`;
`update psych.access_log set reason = null;` під `hrm_psych`. Матрицю також видно в журналі Мігратора.

## Роль БД `hrm_public` (для DBA)

`Hrm.Public` працює з інтернету й підключається до PostgreSQL окремою роллю `hrm_public` з мінімальними правами.
Гранти видає не DBA вручну, а Hrm.Migrator: після міграцій він при **кожному** запуску виконує ідемпотентний скрипт
(`PublicRoleGrants` у модулі CandidatePortal), який знімає всі права ролі в схемах `portal`, `files`, `settings`
(зокрема з `portal.__ef_migrations_history`) і видає матрицю наново:

| Об'єкт | Права |
|---|---|
| `portal.questionnaire`, `form_link`, `otp`, `session`, `questionnaire_document`, `outgoing_email` | `select`, `insert`, `update` |
| `portal.session`, `portal.otp`, `portal.questionnaire_document` | ще `delete` |
| `files.file` | `select`, `insert`, `delete` — лише рядки `owner_module = 'CandidatePortal'` (RLS, restrictive-політика `file_hrm_public_candidate_portal`) |
| `settings.feature_toggle`, `settings.setting` | `select` |
| `platform.outbox_message`, `audit.change_log` | лише `insert` |

Схем `recruit`, `org`, `access`, `notify`, `psych` роль не бачить. Якщо хтось видасть зайве вручну, наступний запуск
Мігратора це прибере (у межах `portal`, `files`, `settings`).

Що робить DBA один раз на середовище:

1. Якщо роль мігратора не має `CREATEROLE` (рекомендовано), створити роль до першого запуску Мігратора:

   ```sql
   create role hrm_public login password '<пароль із генератора, лише в Key Vault>';
   ```

   Якщо `CREATEROLE` є, Мігратор створить роль сам **без входу**; тоді DBA вмикає вхід:
   `alter role hrm_public login password '...';`
2. Дозволити ролі підключення до БД: `grant connect on database <db> to hrm_public;` (і, якщо `public` закрито,
   `usage` на потрібні схеми видає скрипт Мігратора).
3. Пароль покласти в Key Vault як частину рядка підключення (див. нижче) і нікуди більше.
4. Запустити Hrm.Migrator; переконатися в журналі, що скрипт `hrm_public` виконано без `NOTICE` про відсутню роль.

Перевірка після розгортання (під `hrm_public`): `select count(*) from recruit.application;` і
`select * from portal."__ef_migrations_history";` мають завершуватися `permission denied`.

## Секрети Key Vault

Хости читають секрети з Key Vault середовища при старті (ADR-0006); ім'я секрету `<префікс>--<Секція>--<Ключ>`
стає ключем конфігурації `Секція:Ключ`.

- `Hrm.Web`, `Hrm.Worker`, `Hrm.Migrator` — префікси `hrm--` і `common--`.
- `Hrm.Public` — **лише** `hrm-public--`. Спільні секрети (`ConnectionStrings:Hrm` з привілейованою роллю, ключі S3
  застосунку, SMTP, Keycloak) йому недоступні.

### Секрети `Hrm.Public`

| Секрет | Що це |
|---|---|
| `hrm-public--ConnectionStrings--HrmPublic` | Рядок підключення ролі `hrm_public` (обов'язковий, без нього хост не стартує) |
| `hrm-public--Encryption--FieldKey` | Поточний ключ шифрування полів анкети (той самий, що `hrm--Encryption--FieldKey`) |
| `hrm-public--Encryption--FieldKeyVersion` | Його версія (якщо не 1) |
| `hrm-public--Encryption--RetiredFieldKeys--<версія>` | Старі ключі для розшифрування після ротації (якщо є) |
| `hrm-public--Encryption--BlindIndexKey` | Ключ blind index (той самий, що `hrm--Encryption--BlindIndexKey`) |
| `hrm-public--Public--Files--S3--AccessKey` | Власний S3-ключ хоста |
| `hrm-public--Public--Files--S3--SecretKey` | Його секрет |

Ключі шифрування мусять збігатися з ключами `hrm--Encryption--*`: анкету шифрує `Hrm.Public`, а читають `Hrm.Web`
і Worker. При ротації оновлювати обидва набори одночасно.

S3-ключ `Hrm.Public` — окремий обліковий запис (IAM-користувач / MinIO-користувач) з політикою лише на об'єкти
префікса анкети, без операцій з бакетом (бакет створює `Hrm.Web`):

```json
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
    "Resource": ["arn:aws:s3:::hrm-files/candidateportal/*"]
  }]
}
```

Успадковані `Files:S3:AccessKey`/`SecretKey` хост скидає; без власних ключів він використовує ланцюжок облікових
даних середовища (роль інстанса). Інші параметри S3 (`ServiceUrl`, `Region`, `Bucket`) можна перевизначити в
`Public:Files:S3:*`.

### Не секрети (конфігурація середовища)

- `Portal:PublicBaseUrl` — зовнішня `https`-адреса `Hrm.Public` (з неї будуються посилання `/q#<токен>` у листах).
  Потрібна `Hrm.Web`, `Hrm.Worker` і `Hrm.Public`: поза Local/Test без абсолютної `https`-адреси хости не стартують.
- `Files:ClamAv:Host`/`Port` і тогл `files.antivirus` — антивірус обов'язковий для завантажень з порталу: з
  вимкненим тоглом (поза Local/Test) чи недоступним ClamAV `Hrm.Public` відповідає 503 `file_scan_unavailable`.
- `Public:RateLimit:IpPerMinute`, `Public:RateLimit:TokenPerMinute` — ліміти запитів.

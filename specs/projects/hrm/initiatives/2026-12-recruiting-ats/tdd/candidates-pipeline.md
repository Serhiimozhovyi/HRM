---
type: tdd
title: Зріз 1 — кандидати, дублікати, воронка з SLA, карта найму, листи кандидату й керівнику
project: hrm
status: in-dev
owners: [Serhii Mozhovyi]
prd:
jira: []
pr: []
created: 2026-12-09
updated: 2026-12-09
---

# Зріз 1: кандидати й воронка — дизайн

Тикета в Jira ще немає; коли з'явиться — перейменувати на `AC-<n>-candidates-pipeline.md`. PRD немає, вимоги — з
[BRD рекрутингу](../brd.md): БВ-7, БВ-9, БВ-10, БВ-11, БВ-15, БВ-16, БВ-17, БВ-18, БВ-23, БВ-24. Архітектура —
[RFC](../../2026-12-platform-architecture/rfc.md), розділ 11, зріз 1. Каркас —
[TDD каркаса](../../2026-12-platform-architecture/tdd/platform-skeleton.md).

## Мета і критерій успіху

1. Рекрутер додає кандидата на вакансію вручну з джерелом і резюме (файл). Якщо такий кандидат уже є (той самий
   email або телефон, або схоже ПІБ, зокрема латиницею й кирилицею), HRM показує збіги до збереження; рекрутер
   обирає «це той самий» або «новий». Два записи одного кандидата можна об'єднати.
2. Кандидат рухається етапами воронки (дошка вакансії й картка кандидата). Кожен перехід — в історії з автором і
   часом; у кожного етапу є SLA в днях; прострочені позначені, рекрутер отримує повідомлення.
3. На переході кандидату автоматично йде лист за шаблоном етапу (можна вимкнути для конкретного переходу й
   переглянути текст до відправки). Керівник отримує повідомлення, коли кандидата передано йому на інтерв'ю.
4. Карта найму: вимоги вакансії, етапи з датами, оцінки інтерв'юерів за критеріями, коментарі, рішення керівника.
5. Вакансію, відкриту понад 60 і 90 днів (Settings), бачить рекрутер і HRBP у повідомленнях.
6. Публікацію вакансії на сайтах фіксуємо вручну: згенерований текст для копіювання, сайт, посилання, дата.
7. Усі перевірки з TDD каркаса лишаються: області видимості, аудит, `[Sensitive]`, архітектурні тести,
   `./build.sh verify`, наскрізний сценарій у браузері.

## Як зараз

Після каркаса (PR #4): Recruiting має `requisition` і `vacancy`; кандидатів, файлів і етапів немає.

## Не цілі

AI-розбір резюме й short list (зріз 3), анкета кандидата й анкета СБ (зріз 2), календар співбесід і запис інтерв'ю,
API job-сайтів, звіти й аналітика рекрутингу (Reports), Telegram для кандидатів, ClamAV у CI (у Local — за тоглом).

## Рішення

### Модуль Files (новий, платформний)

- Таблиця `files.file`: `owner_module`, `owner_type`, `owner_id`, назва, `content_type`, розмір, `sha256`,
  `storage_key`, `scan_status` (`pending` / `clean` / `infected` / `skipped`), `[Sensitive]` на назві.
- Порт `IFileStorage` (ADR-0011): `DiskFileStorage` (Local і тести) і `S3FileStorage` (AWSSDK.S3, Apache-2.0;
  працює з MinIO і будь-яким S3). Azure Blob — при першому деплої в Azure. Вибір — конфігурація `Files:Storage`.
- Порт `IVirusScanner`: `ClamAvScanner` (nClam, Apache-2.0) за тоглом `files.antivirus`; без тогла — `skipped`.
  Файл зі статусом `infected` не віддається.
- Контракт `IFileStore` (`Files.Contracts`): `Save(owner, stream, name, contentType)`, `Open(fileId)`, `Delete`.
  Ліміт 20 МБ (Settings `files.max-bytes`), дозволені типи — pdf, doc, docx, rtf, odt, jpg, png (Settings).
- Права на файл визначає модуль-власник: `IFileAccessPolicy` реєструє Recruiting для `owner_type = candidate`;
  ендпоінт `GET /files/{id}` питає політику власника. Без політики — 404.
- Docker compose Local: MinIO і ClamAV (ClamAV за тоглом, бо образ великий).

### Recruiting

| Таблиця | Що | Ключове |
|---|---|---|
| `pipeline_stage` | Довідник етапів (БВ-10), сідиться міграцією | `code`, назва, порядок, `sla_days`, `is_terminal`, `candidate_template`, `notify_manager`, активний |
| `candidate_source` | Довідник джерел (БВ-7) | work.ua, robota.ua, linkedin, facebook, instagram, latifundist, рекомендація, внутрішня база, прямий пошук, інше |
| `candidate` | Кандидат | ПІБ (`[Sensitive]`), email, телефони (`[Sensitive]`), місто, джерело, згода на обробку ПД (дата), `merged_into_id` |
| `candidate_identity` | Нормалізовані ключі для пошуку дублікатів | `kind` (`email` / `phone` / `name`), `value` (нормалізоване), індекси: унікальний для email/phone, `gin_trgm_ops` для name |
| `candidate_file` | Резюме й інші файли | `candidate_id`, `file_id`, тип (`resume` / `other`) |
| `application` | Кандидат × вакансія | етап, `stage_entered_at`, `sla_due_at`, статус (`active` / `hired` / `rejected` / `withdrawn`), причина відмови, рекрутер |
| `stage_transition` | Історія етапів (БВ-11) | з якого, на який, хто, коли, коментар, `letter_sent` |
| `scorecard` | Оцінка інтерв'юера (БВ-18) | `application_id`, автор, етап, оцінки за критеріями (`jsonb`), рекомендація, коментар |
| `application_comment` | Коментарі в картці | автор, текст |
| `manager_decision` | Рішення керівника | `approve` / `reject`, коментар, хто, коли |
| `vacancy_publication` | Ручна публікація (БВ-6, ADR-0011) | сайт, URL, дата, хто |

Етапи за замовчуванням: `received`, `screening`, `hr_interview`, `manager_interview` (`notify_manager`),
`security_check`, `psych_check`, `offer`, `hired` (термінальний), `rejected` (термінальний). SLA — «припущення —
підтвердити» з рекрутингом (BRD, відкрите питання 4): 2 / 3 / 5 / 5 / 5 / 5 / 3 дні.

**Дублікати (БВ-9).** Нормалізація: email — нижній регістр; телефон — лише цифри у форматі `380XXXXXXXXX`; ПІБ —
нижній регістр, транслітерація кирилиці латиницею за таблицею КМУ 2010 (функція в коді, без бібліотек), обидва
порядки «прізвище ім'я» / «ім'я прізвище». Пошук: точний збіг email або телефону, або `similarity(name) ≥ 0.6`
(`pg_trgm`, параметр у Settings). `POST /recruiting/candidates/match` повертає кандидатів-збігів з причиною.
Злиття `POST /recruiting/candidates/{id}/merge` (`sourceId`): переносить заявки, файли, ключі; джерело отримує
`merged_into_id`; одна вакансія двічі — 409. Повне злиття в аудиті.

**Воронка.** `POST /recruiting/applications/{id}/move` (`stage`, `comment`, `sendLetter`, `rejectReason`):
перевіряє, що заявка активна; термінальний етап закриває заявку; `hired` закриває вакансію, коли кількість найнятих
досягла кількості ставок. Подія `ApplicationStageChanged` (outbox). Прострочення рахується з `sla_due_at`;
щоденна джоба `recruiting-sla` створює повідомлення рекрутеру про прострочені (один раз на етап).
`vacancy-age` щодня: вакансія відкрита ≥ 60 і ≥ 90 днів → повідомлення рекрутерам і HRBP області (один раз на поріг).

**Листи кандидату (БВ-15, БВ-17).** Notifications отримує `ApplicationStageChanged` і, якщо `sendLetter` і в етапу є
шаблон, ставить лист на зовнішню адресу кандидата (тип одержувача `external_email`). Шаблони (Scriban, українською)
сідяться міграцією: резюме отримано, запрошення на співбесіду, передано керівнику, перевірка СБ, офер, відмова.
`GET /recruiting/applications/{id}/letter-preview?stage=` повертає текст для перегляду. Керівнику (автор заявки на
підбір) — повідомлення в застосунку й email при переході на етап з `notify_manager`.

**Права й області.** Нові дозволи: `recruiting.candidate.read|write|merge`, `recruiting.application.move`,
`recruiting.scorecard.write`, `recruiting.decision.write`, `recruiting.publication.write`, `files.read`. Область
кандидата — через підрозділ вакансії його заявок (кандидат без заявок видно лише з областю `all` або автору).
Керівник бачить кандидатів своїх вакансій і пише рішення; рекрутер — усе в області.

### Ендпоінти (усі під `/api/v1/recruiting`)

`GET/POST /candidates`, `GET /candidates/{id}`, `POST /candidates/match`, `POST /candidates/{id}/merge`,
`POST /candidates/{id}/files` (multipart), `GET /vacancies/{id}`, `GET /vacancies/{id}/board`,
`POST /vacancies/{id}/applications`, `GET /applications/{id}` (карта найму), `POST /applications/{id}/move`,
`GET /applications/{id}/letter-preview`, `POST /applications/{id}/scorecards`, `POST /applications/{id}/comments`,
`POST /applications/{id}/decision`, `GET /stages`, `GET /sources`, `POST /vacancies/{id}/publications`,
`GET /vacancies/{id}/publication-text`; `GET /api/v1/files/{id}`.

### Фронтенд

Сторінки: «Вакансії» (список, область), «Вакансія» (дошка етапів — колонки з картками кандидатів, позначка SLA,
переміщення кнопкою «Далі / На етап…» з діалогом коментаря, відмови й листа; вкладка «Публікації»), «Кандидати»
(список з пошуком), «Новий кандидат» (форма + резюме + панель збігів перед збереженням), «Кандидат» (профіль, файли,
заявки), «Карта найму» (етапи з датами, оцінки, коментарі, рішення керівника). Перетягування на дошці — пізніше
(Angular CDK drag-drop, коли буде потреба). Тексти — Transloco `uk`.

## Розглянуті підходи

- Дублікати через зовнішній сервіс пошуку (Elasticsearch) — зайве на наших обсягах; `pg_trgm` достатньо.
- Етапи як enum у коді (як у шаблоні BPMS) — відхилено: БВ-10 вимагає налаштовуваних етапів.

## Розгортання і відкат

Лише Local і CI. Нові тогли: `recruiting.candidates`, `recruiting.letters`, `files.antivirus`; джоби `recruiting-sla`,
`vacancy-age` перевіряють тогли. Міграції лише додають таблиці.

## Перевірка

- Юніт: нормалізація й транслітерація, обчислення SLA.
- Інтеграційні: збіги за email/телефоном/ПІБ UA↔EN, злиття, переходи й термінальні етапи, закриття вакансії,
  лист кандидату один раз (повторна доставка події), область видимості кандидатів і файлів, заборона файлу
  `infected`, ліміти файлу.
- Наскрізний сценарій у браузері: додати кандидата з резюме, побачити збіг, провести етапами до `hired`, оцінка й
  рішення керівника, лист у Mailpit.

## Ризики й відкриті питання

- SLA етапів і тексти листів — припущення, підтвердити з рекрутингом.
- Згода кандидата на обробку ПД при ручному додаванні: фіксуємо дату й хто вніс; юридичне формулювання — з юристом
  (SDR-0001).

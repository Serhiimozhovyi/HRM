# HRM (Talent OS)

HR-платформа для всіх HR-ролей: рекрутинг і ATS, онбординг і офбординг, кадрові події з 1С і DocNet, військовий
облік, контроль ФОП, HR-аналітика, кабінет керівника, розвиток, психологічна підтримка, підтримка ветеранів.
Робоча назва — Talent OS. Продукт будується так, щоб його можна було продавати іншим компаніям.

| | |
|---|---|
| Репозиторій коду | `Serhiimozhovyi/hrm` (GitHub, поки локальний проєкт; потім переноситься в Agrichain) |
| Бізнес-процеси | AI BPMS (`Serhiimozhovyi/AI_BPMS`) |
| AI-агенти | AgriChain Агенти (`Serhiimozhovyi/agrichain-agents-platform`) |
| Jira | ще немає |
| Власники технічних рішень (RFC, ADR, SDR, TDD) | Serhii Mozhovyi |
| Прототип | https://claude.ai/artifact/C57bRzq8ZFn4WcKYwbxzLh (загальний); по ініціативах — `initiatives/*/assets/mockup/index.html`, генератор `tools/mockups/` |
| План розробки | https://claude.ai/artifact/1hwH9SdTeREyaQqLi7HsDf (потребує оновлення під ADR-0002…0007) |

## Ініціативи

Кожна відповідає ТЗ відділу. Усі BRD — чернетки, зібрані з ТЗ; спонсорів і відкриті питання треба підтвердити з
відділами.

| Тека | Що | Документи | Статус |
|---|---|---|---|
| [`2026-12-recruiting-ats`](initiatives/2026-12-recruiting-ats/brd.md) · [прототип](initiatives/2026-12-recruiting-ats/assets/mockup/index.html) | Заявка на підбір, ATS, AI-відбір, календар, листи, карта найму, аналітика | BRD, прототип | draft |
| [`2026-12-candidate-questionnaire`](initiatives/2026-12-candidate-questionnaire/brd.md) · [прототип](initiatives/2026-12-candidate-questionnaire/assets/mockup/index.html) | Електронна анкета кандидата з передачею в 1С | BRD, прототип | draft |
| [`2026-12-onboarding-offboarding`](initiatives/2026-12-onboarding-offboarding/brd.md) · [прототип](initiatives/2026-12-onboarding-offboarding/assets/mockup/index.html) | Preboarding, робоче місце, випробувальний термін, exit-процес | BRD, прототип | draft |
| [`2026-12-hr-admin-automation`](initiatives/2026-12-hr-admin-automation/brd.md) · [прототип](initiatives/2026-12-hr-admin-automation/assets/mockup/index.html) | Кадрові події, військовий облік, ФОП, якість даних 1С, HR-метрики | BRD, прототип | draft |
| [`2026-12-manager-cabinet`](initiatives/2026-12-manager-cabinet/brd.md) · [прототип](initiatives/2026-12-manager-cabinet/assets/mockup/index.html) | Кабінет керівника з питань HR | BRD, прототип | draft |
| [`2026-12-people-development`](initiatives/2026-12-people-development/brd.md) · [прототип](initiatives/2026-12-people-development/assets/mockup/index.html) | Кабінет навчання, автопризначення курсів, нагадування, наступники | BRD, прототип | draft |
| [`2026-12-psychological-support`](initiatives/2026-12-psychological-support/brd.md) · [прототип](initiatives/2026-12-psychological-support/assets/mockup/index.html) | Модулі «Психолог» і «Користувач» | BRD, прототип | draft |
| [`2026-12-veterans-agent`](initiatives/2026-12-veterans-agent/brd.md) · [прототип](initiatives/2026-12-veterans-agent/assets/mockup/index.html) | AI-агент новин для військовослужбовців і ветеранів | BRD, прототип | draft |

## Рішення (ADR)

| № | Рішення | Статус |
|---|---|---|
| [0001](adr/0001-standalone-app-processes-in-bpms.md) | Окремий застосунок зі своїм HRM API; процеси виконує AI BPMS | accepted |
| [0002](adr/0002-own-skeleton-harvest-kit-patterns.md) | Власний каркас .NET 10 + Angular за патернами Harvest і KIT, без ABP і форку | accepted |
| [0003](adr/0003-postgresql.md) | PostgreSQL | accepted |
| [0004](adr/0004-tenant-per-deployment.md) | Один клієнт — один деплой, як у KIT | accepted |
| [0005](adr/0005-keycloak-role-matrix.md) | Вхід через Keycloak, права — матриця ролей | accepted |
| [0006](adr/0006-toggles-settings-secrets.md) | Тогли в БД, Settings, Key Vault, довідники міграціями | accepted |
| [0007](adr/0007-ai-via-hooks.md) | AI лише через хуки агентів | accepted |
| [0008](adr/0008-1c-api-exchange-read-first.md) | 1С — обміни через API, спочатку лише читання | accepted |
| [0009](adr/0009-multichannel-notifications.md) | Мультиканальні повідомлення через адаптери | accepted |

## Обмеження продукту

- Лише десктопний веб; для мобільних сценаріїв — Telegram-бот (після погодження ІТ/СБ), запасний канал — email.
- Повідомлення мультиканальні (ADR-0009): на старті email, Telegram, у застосунку; WhatsApp, Viber, SMS — адаптерами, коли буде погоджений доступ.
- 1С — обміни через API; на першому етапі HRM лише забирає дані (ADR-0008). DocNet може бути доступний пізно: заглушки, імпорт файлів, ручне підтвердження.

## Post-mortem

| Дата | Що | Тикет |
|---|---|---|

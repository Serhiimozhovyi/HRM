---
type: adr
title: Модуль Veterans дізнається про мобілізацію й демобілізацію з HR Admin лише через вузький запит IMilitaryServiceFeed, доступний одному Veterans; військових полів у подіях і решті контрактів HR Admin не з'являється
project: hrm
status: accepted
owners: [Serhii Mozhovyi]
rfc: ../initiatives/2026-12-platform-architecture/rfc.md
jira: []
superseded_by:
created: 2026-12-11
updated: 2026-12-11
---

# ADR-0020: Стрічка статусу служби з HR Admin для Veterans

## Контекст

ADR-0017 залишив військовий облік у схемі `hradmin` і заборонив військові поля в `Org.Contracts` і в контрактах
HR Admin, які читають інші модулі. Подія `hr-military.event` навмисно несе лише `TaskId`: навіть вид «мобілізація» чи
«демобілізація» розкриває статус служби. Архітектурний тест `Hr_admin_event_names_are_stable` фіксує список подій, а
тест графа дозволяє посилатися на HR Admin лише Onboarding, Notifications і Development.

Перший зріз ветеранського напряму
([TDD «Ветеранський напрям, зріз 1»](../initiatives/2026-12-veterans-agent/tdd/veterans-support.md)) вводить модуль
Veterans. У ньому є реєстр супроводу, запити з наступною дією й аудиторії розсилки: «ті, хто служить» і «ветерани»
(BRD, БВ-2, БВ-6). Координатор супроводу має дізнатися, що працівника демобілізовано, щоб запропонувати супровід.
Ще він має знати, що працівника мобілізовано, щоб людина отримувала дописи для тих, хто служить. Зараз цей факт є
лише у військово-обліковому столі (`military_clerk`), і передати його можна тільки усно, поза HRM, без сліду в журналах.

Обмеження:

- статус служби — чутливий (SDR-0001), а outbox `platform.outbox_message` читає роль `hrm_app` і всі обробники;
- Veterans не може читати таблиці `hradmin` (ADR-0010);
- джерело правди — HR Admin (імпорт з 1С чи файлу, ADR-0017), Veterans його не править;
- підстава обробки для нової мети («запропонувати супровід») потребує висновку юриста, як і сам військовий облік.

## Рішення

1. **Вузький запит, а не подія.** До `HrAdmin.Contracts` додаємо окремий інтерфейс у власному просторі імен
   `Hrm.Modules.HrAdmin.Contracts.VeteransFeed`:

   ```csharp
   public interface IMilitaryServiceFeed
   {
       // Зміни статусу служби після курсора, у порядку (at, id) з hradmin.military_change.
       Task<MilitaryServicePage> ListServiceChanges(string? cursor, int take, CancellationToken ct = default);
   }
   public sealed record MilitaryServiceChange(Guid ChangeId, Guid PersonId, string Change, DateOnly ChangedOn);
   public sealed record MilitaryServicePage(IReadOnlyList<MilitaryServiceChange> Items, string? NextCursor);
   ```

   `Change` має лише два значення: `mobilized` або `demobilized`. Інших полів немає: ні ТЦК, ні бронювання, ні
   облікового статусу, ні реквізитів, ні підрозділу. Підрозділ Veterans бере з Org.
2. **Один споживач.** На `IMilitaryServiceFeed` може посилатися лише Veterans. Це перевіряє архітектурний тест: тип
   використовують тільки збірки HrAdmin і Veterans. Ребро `Veterans → HrAdmin` додаємо в `ModuleGraphRules`, а Veterans —
   у список дозволених споживачів HR Admin. Інші контракти HR Admin лишаються без військових полів. Список подій
   HR Admin не змінюється.
3. **Без статусу в outbox.** Veterans забирає зміни джобою за курсором (pull). Нової інтеграційної події немає. Статус
   служби не потрапляє ні в `platform.outbox_message`, ні в `platform.inbox_message`.
4. **Журнал доступу в джерелі.** Кожен виклик `ListServiceChanges` HR Admin пише в `audit.access_log`: виконавець —
   система (джоба `veterans-military-link`), `entity_type = military_record`, дія `feed_read`, id записів сторінки.
   Порядок fail-closed: спершу журнал, потім дані.
5. **Подвійний замок.** Реалізація в HR Admin повертає порожню сторінку, якщо вимкнено тогл `hr-military`. Veterans
   кличе стрічку лише з тоглом `veterans.military-link`. `IFeatureGuard` модуля Veterans не дає ввімкнути цей тогл поза
   Local, CI і Testing, поки в перевіреній конфігурації (`ReviewedConfiguration`) немає `Veterans:MilitaryLink:Approval`.
   Це посилання на висновок юриста про нову мету обробки. Замок той самий, що в ADR-0017 і в AI Tasks.
6. **Лише підказка.** Veterans не створює картку супроводу сам. Зміна стає підказкою координатору: особа, вид, дата. Він
   приймає підказку за згодою людини або відхиляє її. Відхилені й прийняті підказки стираються через
   `veterans.suggestion-retention-days`. Veterans нічого не пише в HR Admin, а HR Admin на Veterans не посилається.

## Наслідки

- ➕ Координатор дізнається про демобілізацію з HRM, а не з усної передачі. Кожне читання видно в журналі доступу.
- ➕ Статус служби не потрапляє в outbox, у події й у контракти, які читають інші модулі. Решта обмежень ADR-0017 у силі.
- ➕ Без тоглів або висновку юриста все працює вручну: координатор заводить картку сам, як і без стрічки (ADR-0011).
- ➖ Свідомий виняток з ADR-0017: військовий факт тепер бачить ще один модуль і роль `veteran_coordinator`. Ризик
  обмежують два значення поля, один споживач і журнал доступу.
- ➖ Підказка з'являється із запізненням до доби: так працюють джоба й імпорт військового обліку.
- ➖ Курсор стрічки тримається на порядку `(at, id)` у `hradmin.military_change`. Якщо HR Admin змінить журнал змін, тест
  контракту має це зловити.

## Розглянуті альтернативи

| Варіант | Чому ні |
|---|---|
| Інтеграційна подія `hr-military.service-changed` зі статусом | Статус лежить у `platform.outbox_message` і `inbox`, які читає `hrm_app`, і доступний будь-якому підписнику. Саме цього уникає ADR-0017 |
| Подія лише з `PersonId`, а статус — запитом | Сама подія про особу з військового обліку вже розкриває факт зміни. Pull за курсором дає те саме без запису в outbox |
| Veterans читає подання `hradmin` | Порушує ADR-0010: чужа схема |
| Військово-обліковий стіл передає вручну, поза HRM | Немає сліду й строку. Лишається запасним шляхом, коли тогл вимкнено |
| Супровід ветеранів усередині HR Admin | Змішує ролі військово-облікового столу й супроводу. RFC віддає ветеранів окремому модулю `veterans` |
| Окрема роль БД для `veterans`, як `psych` (ADR-0014) | Медичних і психологічних даних у Veterans немає (вони лише в `psych`). Вільний текст шифрується полями. Переглянути за тригерами ADR-0014: Telegram-бот, ветерани без облікового запису |

## Посилання

- [RFC архітектури](../initiatives/2026-12-platform-architecture/rfc.md), розділи 2 і 5; ADR-0010, ADR-0011, ADR-0014,
  ADR-0017; [SDR-0001](../sdr/0001-sensitive-data-protection.md).
- [BRD ветеранського агента](../initiatives/2026-12-veterans-agent/brd.md), БВ-2 і БВ-6; Q-109, Q-127.

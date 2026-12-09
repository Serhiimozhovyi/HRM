---
type: adr
title: Сторонні бібліотеки — лише з дозвільними ліцензіями; власний диспетчер команд замість MediatR
project: hrm
status: accepted
owners: [Serhii Mozhovyi]
rfc: ../initiatives/2026-12-platform-architecture/rfc.md
jira: []
superseded_by:
created: 2026-12-09
updated: 2026-12-09
---

# ADR-0012: Дозволені бібліотеки

## Контекст

Продукт продаватимемо (ADR-0002). За останні роки кілька популярних .NET-бібліотек змінили ліцензію на комерційну
або копілефт. Перевірка реєстрів NuGet і npm 2026-12-09: MediatR 15 і AutoMapper 17 — RPL-1.5 (Lucky Penny);
FluentAssertions 8 — Xceed Community, лише некомерційне; QuestPDF — платна для компаній з доходом від $1 млн;
PDFsharp/MigraDoc 6.5 — AGPL-3.0; NetArchTest.Rules 1.3.2 — без ліцензії; MassTransit 9 — комерційна.

## Рішення

- Дозволено: MIT, Apache-2.0, BSD, ISC, PostgreSQL, OFL (шрифти); LGPL — лише як бібліотеку без змін (Hangfire).
- Не беремо: MediatR, AutoMapper, MassTransit, FluentAssertions 8+, QuestPDF, PDFsharp/MigraDoc, NetArchTest,
  Angular Material (дизайн свій), Akita (не підтримується).
- Замість них: власний диспетчер `ICommandHandler`/`IQueryHandler`; ручний мапінг або Mapperly; Shouldly; ArchUnitNET;
  Excel — ClosedXML; PDF — друк з браузера або окремий контейнер Gotenberg; UI — Angular CDK.
- Нова залежність додається PR, у якому вказано її ліцензію; транзитивні залежності з іншою ліцензією фіксуються
  явною версією (напр. `SixLabors.Fonts` 1.x під ClosedXML — Apache-2.0).
- Сервіси в окремих контейнерах (ClamAV — GPL) допустимі: ми їх не лінкуємо й не змінюємо.

## Наслідки

- ➕ Продаж без ліцензійних сюрпризів.
- ➖ Кілька дрібних речей (диспетчер, мапінг) пишемо самі.

## Посилання

- RFC архітектури, розділи 4, 9, 10.

---
type: adr
title: «Ваша загальна винагорода» живе в Compensation, а навчання віддає Development через порт
project: hrm
status: accepted
owners: [Serhii Mozhovyi]
rfc: ../initiatives/2026-12-platform-architecture/rfc.md
jira: []
superseded_by:
created: 2026-12-22
updated: 2026-12-22
---

# ADR-0034: «Ваша загальна винагорода» — у Compensation

Доповнює [ADR-0018](0018-development-module.md) і [ADR-0021](0021-compensation-module-payroll-data.md) у частині залежностей. Решта обох чинна.

## Контекст

БВ-10: раз на рік працівник бачить, з чого складається його винагорода. Поіменні оклади є лише в Compensation, години навчання — у Development.

## Рішення

- Повідомлення (`comp.reward_statement`), перегляд C&B і сторінка працівника — у Compensation. Суми за його межі не виходять.
- Compensation оголошує порт `ILearningYearSource`. Development його реалізує: кількість курсів і хвилини за рік, без назв, оцінок і приміток.
- Подія `compensation.reward-sent` несе id, рік і номер надсилання. Notifications за нею повідомляє працівника в застосунку, без сум.
- Працівник бачить знімок цифр на момент надсилання, а не поточний розрахунок.

## Наслідки

- ➕ Compensation і далі не знає про Development і Notifications; циклів немає.
- ➖ Два нові ребра: Development → Compensation і Notifications → Compensation. Архітектурний тест обмежує їх названими типами.
- Відхилено: рахувати в HR Admin — туди довелося б віддавати оклади.

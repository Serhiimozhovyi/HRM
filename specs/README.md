# specs — вимоги й рішення HRM

Вимоги й рішення HRM (робоча назва Talent OS): BRD, PRD, RFC, ADR, SDR, TDD і post-mortem.

Тека тимчасова. Вона повторює структуру [`agrichainkyiv/agrichain.specs`](https://bitbucket.org/agrichainkyiv/agrichain.specs),
щоб теку `projects/hrm/` можна було перенести туди без змін. Документ, якого немає в `main`, не затверджено.

## Флоу

```
BRD ──► PRD ──► RFC ──► ADR / SDR
                         │
                         ▼
             TDD ──► код ──► Runbook ──► прод
                                          │ інцидент
                                          ▼
                                   Post-mortem ──► новий ADR
```

Статуси, ролі й переходи — [`process/lifecycle.md`](process/lifecycle.md).

## Структура

| Шлях | Що |
|---|---|
| `process/lifecycle.md` | життєвий цикл документів |
| `templates/` | шаблони `brd`, `prd`, `rfc`, `adr`, `sdr`, `tdd`, `postmortem` (копія з agrichain.specs) |
| `projects/hrm/README.md` | власники, репозиторії, індекс ініціатив і рішень |
| `projects/hrm/initiatives/<YYYY-MM>-<slug>/` | одна бізнес-потреба = одна тека: `brd.md`, `prd.md`, `rfc.md`, `tdd/`, `assets/` |
| `projects/hrm/adr/NNNN-<slug>.md` | архітектурні рішення |
| `projects/hrm/sdr/NNNN-<slug>.md` | рішення з безпеки |
| `projects/hrm/postmortems/` | розбори інцидентів |

Прототипи інтерфейсу — один HTML на ініціативу в `assets/mockup/index.html`, за шаблоном `templates/mockup.html` з
agrichain.specs.

## Як додати документ

1. Гілка від `main`: `<тип>/hrm-<slug>`, наприклад `brd/hrm-recruiting`, `adr/hrm-0007-outbox`.
2. Скопіювати шаблон із `templates/`, заповнити front-matter.
3. PR у `main`. Merge = затвердження.

## Перенос у agrichain.specs

Скопіювати `projects/hrm/` у `agrichain.specs/projects/hrm/`, додати рядок у таблицю «Проєкти» його README.
Шляхи всередині `projects/hrm/` відносні, тож посилання не зламаються.

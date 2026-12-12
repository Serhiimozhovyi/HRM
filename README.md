# HRM (Talent OS)

HR-платформа: рекрутинг і ATS, онбординг і офбординг, кадрові події, військовий облік, ФОП, HR-аналітика, кабінет
керівника, розвиток, психологічна підтримка, підтримка ветеранів.

| Тека | Що |
|---|---|
| [`HANDOFF.md`](HANDOFF.md) | передача роботи новому агенту: стан, правила, наступні кроки, стартовий промпт |
| [`specs/`](specs/README.md) | вимоги й рішення (BRD, RFC, ADR, SDR, TDD) за процесом `agrichain.specs`; згодом `specs/projects/hrm/` переїде в `agrichainkyiv/agrichain.specs` |
| [`src/backend/`](src/backend/CLAUDE.md) | .NET 10: модульний моноліт (ADR-0010), хости Web, Worker, Migrator |
| [`src/frontend/`](src/frontend/CLAUDE.md) | Angular 22: застосунок `talent-os`, дизайн-система `ui`, згенерований клієнт `api` |
| [`design/`](design/ui-v4/NOTES.md) | версії прототипу інтерфейсу (один HTML, токени, нотатки, перевірки) |
| [`prompts/`](prompts/README.md) | промпти для спільної роботи Claude і ChatGPT/Codex та їхні результати; правила для Codex — [`AGENTS.md`](AGENTS.md) |
| [`deploy/demo/`](deploy/demo/README.md) | демо всього застосунку в Docker однією командою (для показу, без .NET і Node) |
| [`deploy/local/`](deploy/local/README.md) | локальний стенд: PostgreSQL, Keycloak (realm `hrm-local`), Mailpit |

Архітектура — [RFC](specs/projects/hrm/initiatives/2026-12-platform-architecture/rfc.md), рішення —
[`specs/projects/hrm/adr/`](specs/projects/hrm/adr/).

```bash
./build.sh verify   # збірка й усі тести бекенду та фронту (те саме в CI)
./build.sh up       # локальний стенд + міграції
```

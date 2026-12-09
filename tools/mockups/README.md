# Генератор прототипів HRM

Кожен прототип ініціативи (`specs/projects/hrm/initiatives/<ініціатива>/assets/mockup/index.html`) збирається
скриптом з цієї теки. `base.py` — спільні стилі Talent OS, іконки, рамки браузера й shot-режим (`?shot=<id>`).

```bash
python3 tools/mockups/recruiting.py specs/projects/hrm/initiatives/2026-12-recruiting-ats/assets/mockup/index.html
node tools/mockups/shot.js "$PWD/<шлях до index.html>" /tmp/out.png [<shot-id>]   # скриншот, потрібен playwright
```

| Скрипт | Ініціатива |
|---|---|
| recruiting.py | 2026-12-recruiting-ats |
| questionnaire.py | 2026-12-candidate-questionnaire |
| onboarding.py | 2026-12-onboarding-offboarding |
| hradmin.py | 2026-12-hr-admin-automation |
| manager.py | 2026-12-manager-cabinet |
| development.py | 2026-12-people-development |
| psych.py | 2026-12-psychological-support |
| veterans.py | 2026-12-veterans-agent |

Правимо скрипт, а не згенерований HTML. Дані в прототипах вигадані.

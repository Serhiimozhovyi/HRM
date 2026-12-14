#!/usr/bin/env bash
# Тестовий стенд HRM AgriChain. Потрібен лише Docker Desktop.
#   ./deploy/stand/start.sh          — публічні https-адреси через тунелі Cloudflare (trycloudflare.com)
#   ./deploy/stand/start.sh --local  — лише цей комп'ютер (http://localhost:15080), без тунелів
#   ./deploy/stand/start.sh --stop   — зупинити (дані лишаються)
# Логіни й паролі для тестувальників після запуску: deploy/stand/.secrets/users.md
set -euo pipefail
cd "$(dirname "$0")"
DC="docker compose"
PY="docker run --rm -e STAND_DEMO=${STAND_DEMO:-} -v $PWD/../..:/w -w /w/deploy/stand python:3.12-alpine python stand.py"

stop_agent() { if [[ -f .secrets/agent.pid ]]; then kill "$(cat .secrets/agent.pid)" 2>/dev/null || true; fi; rm -f .secrets/agent.pid; }
if [[ "${1:-}" == "--stop" ]]; then stop_agent; $DC --profile tunnel down; exit 0; fi
[[ "${1:-}" == "--local" ]] || DC="docker compose --profile tunnel"
docker info >/dev/null 2>&1 || { echo "Docker не запущено: відкрийте Docker Desktop і повторіть."; exit 1; }
[[ -f seed/astarta-candidates.json ]] || echo "Увага: немає seed/astarta-candidates.json — вакансії будуть без кандидатів."

mkdir -p .secrets/realm
$PY init
touch .secrets/urls.env
[[ -f .env ]] || echo "AUTH_URL=http://localhost:28080" > .env

url_of() { # остання адреса trycloudflare з логу тунелю
  for _ in $(seq 1 60); do
    u=$($DC logs "$1" 2>/dev/null | grep -Eo 'https://[-a-z0-9]+\.trycloudflare\.com' | tail -1 || true)
    [[ -n "$u" ]] && { echo "$u"; return; }
    sleep 2
  done
  echo "Не вдалося отримати адресу тунелю $1" >&2; exit 1
}

if [[ "${1:-}" == "--local" ]]; then
  APP=http://localhost:15080; AUTH=http://localhost:28080; PORTAL=http://localhost:15090; MAIL=http://localhost:28025; SECURE=false
  docker compose --profile tunnel stop tunnel-app tunnel-auth tunnel-portal tunnel-mail >/dev/null 2>&1 || true
else
  $DC up -d tunnel-app tunnel-auth tunnel-portal tunnel-mail
  APP=$(url_of tunnel-app); AUTH=$(url_of tunnel-auth); PORTAL=$(url_of tunnel-portal); MAIL=$(url_of tunnel-mail); SECURE=true
fi

echo "AUTH_URL=$AUTH" > .env
printf 'Portal__PublicBaseUrl=%s\nAuth__CookieSecure=%s\nAuth__RequireHttpsMetadata=false\n' "$PORTAL" "$SECURE" > .secrets/urls.env
$PY realm "$APP" "$AUTH" "$PORTAL" "$MAIL"
$PY config

# Keycloak імпортує realm лише при створенні контейнера: перестворюємо, щоб підхопити адреси (користувачі й паролі ті самі).
$DC up -d --build
$DC up -d --force-recreate --no-deps keycloak
$DC up -d --force-recreate --no-deps web public worker

echo "Чекаю, поки застосунок підніметься…"
for _ in $(seq 1 90); do
  code=$(curl -s -o /dev/null -w '%{http_code}' http://localhost:15080/health/ready 2>/dev/null || true)
  [[ "$code" == "200" ]] && break
  sleep 5
done
# Агент AI-задач: claude -p під обліковим записом власника цього комп'ютера (без нього AI-задачі чекають у черзі).
stop_agent
if command -v claude >/dev/null && command -v node >/dev/null; then
  HRM_BASE_URL=http://localhost:15080 HRM_AGENT_TOKEN=$(grep '^AiTasks__LocalAgent__Token=' .secrets/app.env | cut -d= -f2-) \
    nohup node agent/hrm-agent.mjs > .secrets/agent.log 2>&1 &
  echo $! > .secrets/agent.pid
  echo "Агент AI запущено (журнал: deploy/stand/.secrets/agent.log)"
else
  echo "Увага: немає claude або node — AI-задачі (питання, рейтинг кандидатів) не виконуватимуться."
fi
echo
cat .secrets/users.md

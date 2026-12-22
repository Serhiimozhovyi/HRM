#!/usr/bin/env bash
# Тестовий стенд HRM AgriChain. Потрібен лише Docker Desktop.
#   ./deploy/stand/start.sh          — публічні https-адреси через тунелі Cloudflare (trycloudflare.com)
#   ./deploy/stand/start.sh --local  — лише цей комп'ютер (http://localhost:15080), без тунелів
#   ./deploy/stand/start.sh --stop   — зупинити (дані лишаються)
#   ./deploy/stand/start.sh --autostart on|off — запускати стенд після входу в macOS (потрібен постійний тунель, див. named-tunnel.sh)
# Постійні адреси на власному домені: ./deploy/stand/named-tunnel.sh <домен>; тоді start.sh бере їх замість тимчасових.
# Логіни й паролі для тестувальників після запуску: deploy/stand/.secrets/users.md
set -euo pipefail
cd "$(dirname "$0")"
DC="docker compose"
# Демо-набір ролей запам'ятовується в .env, щоб повторний запуск і автозапуск його не скидали; вимкнути: STAND_DEMO=0.
[[ -z "${STAND_DEMO+x}" && -f .env ]] && STAND_DEMO=$(grep '^STAND_DEMO=' .env | cut -d= -f2- || true)
[[ "${STAND_DEMO:-}" == "0" ]] && STAND_DEMO=""
export STAND_DEMO=${STAND_DEMO:-}
PY="docker run --rm -e STAND_DEMO=${STAND_DEMO:-} -v $PWD/../..:/w -w /w/deploy/stand python:3.12-alpine python stand.py"

MODE=${1:-}
NAMED=.secrets/tunnel/config.yml
PLIST="$HOME/Library/LaunchAgents/ua.agrichain.hrm-stand.plist"

stop_agent() { if [[ -f .secrets/agent.pid ]]; then kill "$(cat .secrets/agent.pid)" 2>/dev/null || true; fi; rm -f .secrets/agent.pid; }
# Агент AI-задач: claude -p під обліковим записом власника цього комп'ютера (без нього AI-задачі чекають у черзі).
start_agent() {
  stop_agent
  if command -v claude >/dev/null && command -v node >/dev/null; then
    HRM_BASE_URL=http://localhost:15080 HRM_AGENT_TOKEN=$(grep '^AiTasks__LocalAgent__Token=' .secrets/app.env | cut -d= -f2-) \
      nohup node agent/hrm-agent.mjs > .secrets/agent.log 2>&1 &
    echo $! > .secrets/agent.pid
    echo "Агент AI запущено (журнал: deploy/stand/.secrets/agent.log)"
  else
    echo "Увага: немає claude або node — AI-задачі (питання, рейтинг кандидатів) не виконуватимуться."
  fi
}
wait_app() {
  echo "Чекаю, поки застосунок підніметься…"
  for _ in $(seq 1 90); do
    code=$(curl -s -o /dev/null -w '%{http_code}' http://localhost:15080/health/ready 2>/dev/null || true)
    [[ "$code" == "200" ]] && return
    sleep 5
  done
}

if [[ "$MODE" == "--stop" ]]; then stop_agent; $DC --profile tunnel --profile named --profile antivirus down; exit 0; fi
if [[ "$MODE" == "--autostart" ]]; then
  if [[ "${2:-}" == "off" ]]; then
    launchctl bootout "gui/$(id -u)" "$PLIST" 2>/dev/null || true; rm -f "$PLIST"; echo "Автозапуск вимкнено"; exit 0
  fi
  [[ -f "$NAMED" ]] || { echo "Спершу постійний тунель: ./deploy/stand/named-tunnel.sh <домен> (тимчасові адреси після перезапуску все одно нові)."; exit 1; }
  mkdir -p "$(dirname "$PLIST")"
  cat > "$PLIST" <<PL
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>ua.agrichain.hrm-stand</string>
  <key>ProgramArguments</key><array><string>/bin/bash</string><string>$PWD/start.sh</string><string>--boot</string></array>
  <key>EnvironmentVariables</key><dict><key>PATH</key><string>$PATH</string></dict>
  <key>RunAtLoad</key><true/>
  <key>AbandonProcessGroup</key><true/>
  <key>StandardOutPath</key><string>$PWD/.secrets/boot.log</string>
  <key>StandardErrorPath</key><string>$PWD/.secrets/boot.log</string>
</dict></plist>
PL
  launchctl bootout "gui/$(id -u)" "$PLIST" 2>/dev/null || true
  launchctl bootstrap "gui/$(id -u)" "$PLIST"
  echo "Автозапуск увімкнено: після входу в macOS стенд підніметься сам (журнал: deploy/stand/.secrets/boot.log)"
  exit 0
fi
if [[ "$MODE" == "--boot" ]]; then
  # Після входу в macOS: відкрити Docker Desktop і дочекатися його. З постійним тунелем адреси ті самі, тож realm і
  # конфігурація вже правильні — лише піднімаємо контейнери й агента. Без нього — повний запуск (адреси нові).
  echo "$(date '+%F %T') автозапуск"
  docker info >/dev/null 2>&1 || open -ga Docker
  for _ in $(seq 1 120); do docker info >/dev/null 2>&1 && break; sleep 5; done
  if [[ -f "$NAMED" ]]; then
    docker compose --profile named up -d
    wait_app; start_agent; exit 0
  fi
  MODE=""
fi
[[ "$MODE" == "--local" ]] || DC="docker compose --profile tunnel"
[[ "$MODE" != "--local" && -f "$NAMED" ]] && DC="docker compose --profile named"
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

QUICK="tunnel-app tunnel-auth tunnel-portal tunnel-mail"
if [[ "$MODE" == "--local" ]]; then
  APP=http://localhost:15080; AUTH=http://localhost:28080; PORTAL=http://localhost:15090; MAIL=http://localhost:28025; SECURE=false
  docker compose --profile tunnel --profile named rm -sf $QUICK tunnel >/dev/null 2>&1 || true
elif [[ -f "$NAMED" ]]; then
  # постійний тунель: адреси з named-tunnel.sh, тимчасові тунелі більше не потрібні
  source .secrets/tunnel/urls.env; SECURE=true
  docker compose --profile tunnel rm -sf $QUICK >/dev/null 2>&1 || true
  $DC up -d tunnel
else
  docker compose --profile named rm -sf tunnel >/dev/null 2>&1 || true
  $DC up -d tunnel-app tunnel-auth tunnel-portal tunnel-mail
  APP=$(url_of tunnel-app); AUTH=$(url_of tunnel-auth); PORTAL=$(url_of tunnel-portal); MAIL=$(url_of tunnel-mail); SECURE=true
fi

printf 'AUTH_URL=%s\nSTAND_DEMO=%s\n' "$AUTH" "$STAND_DEMO" > .env
printf 'Portal__PublicBaseUrl=%s\nAuth__CookieSecure=%s\nAuth__RequireHttpsMetadata=false\n' "$PORTAL" "$SECURE" > .secrets/urls.env
$PY realm "$APP" "$AUTH" "$PORTAL" "$MAIL"
$PY config

# Keycloak імпортує realm лише при створенні контейнера: перестворюємо, щоб підхопити адреси (користувачі й паролі ті самі).
$DC up -d --build
$DC up -d --force-recreate --no-deps keycloak
$DC up -d --force-recreate --no-deps web public worker

wait_app
start_agent
echo
cat .secrets/users.md

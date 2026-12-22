#!/usr/bin/env bash
# Talent OS: збірка й перевірка. Використання: ./build.sh verify | backend | backend-build | backend-unit | backend-integration [частина/усього] | frontend | up
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BACKEND="$ROOT/src/backend"
FRONTEND="$ROOT/src/frontend"

# Бекенд розбито на кроки, щоб CI запускав їх паралельними джобами; `backend` робить усе разом, як і раніше.
backend_build() {
  (cd "$BACKEND" && dotnet restore Hrm.slnx && dotnet build Hrm.slnx --no-restore -warnaserror)
}

# Юніт- й архітектурні тести (без Docker). Потребує попередньої збірки (backend_build).
backend_unit() {
  (cd "$BACKEND" && dotnet test --project Tests/Hrm.UnitTests --no-build \
    && dotnet test --project Tests/Hrm.ArchitectureTests --no-build)
}

# Інтеграційні тести (потрібен Docker: Testcontainers). Потребує попередньої збірки (backend_build).
# `backend-integration 2/4` виконує другу з чотирьох частин: класи ділить сам запускач за списком із збірки, тож новий клас не загубиться.
backend_integration() {
  if [ -z "${1:-}" ]; then
    (cd "$BACKEND" && dotnet test --project Tests/Hrm.IntegrationTests --no-build)
    return
  fi
  local part="${1%/*}" parts="${1#*/}" bin="$BACKEND/Tests/Hrm.IntegrationTests/bin/Debug/net10.0" list
  list="$(cd "$bin" && ./Hrm.IntegrationTests -list classes | tr -d '\r' | grep '^Hrm\.' | sort)"
  local args=() i=0 name
  while read -r name; do
    if [ $((i % parts + 1)) -eq "$part" ]; then args+=(-class "$name"); fi
    i=$((i + 1))
  done <<< "$list"
  if [ "${#args[@]}" -eq 0 ]; then echo "Частина $1: тестових класів не знайдено" >&2; return 1; fi
  echo "Частина $1: класів $((${#args[@]} / 2)) із $i"
  (cd "$bin" && ./Hrm.IntegrationTests "${args[@]}" -noColor)
}

backend() {
  backend_build
  (cd "$BACKEND" && dotnet test --solution Hrm.slnx --no-build)
}

frontend() {
  if [ ! -d "$FRONTEND" ]; then
    echo "src/frontend відсутній, крок фронтенду пропущено"
    return 0
  fi
  # Два застосунки: talent-os (працівники, Hrm.Web) і candidate-portal (кандидат, Hrm.Public).
  (cd "$FRONTEND" && npm ci && npm run lint --if-present && npm test && npm run build && npm run build:portal)
}

up() {
  docker compose -f "$ROOT/deploy/local/docker-compose.yml" up -d --wait postgres mailpit keycloak minio
  (cd "$BACKEND" && ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local dotnet run --project Hosts/Hrm.Migrator)
  # Hrm.Migrator (роль hrm — власник схем) створює ролі без входу й видає їм гранти: hrm_app (Web, Worker), hrm_psych (схема psych),
  # hrm_public (хост кандидатської анкети). У Local вмикаємо вхід із dev-паролями з appsettings.Local.json (лише Local).
  docker compose -f "$ROOT/deploy/local/docker-compose.yml" exec -T postgres \
    psql -U hrm -d hrm -v ON_ERROR_STOP=1 \
    -c "alter role hrm_app login password 'hrm-app-local-dev'" \
    -c "alter role hrm_psych login password 'hrm-psych-local-dev'" \
    -c "alter role hrm_public login password 'hrm-public-local-dev'"
  echo "Далі (SPA віддаються з dist після ./build.sh frontend; без збірки працюють лише API):"
  echo "  ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local ASPNETCORE_WEBROOT=$FRONTEND/dist/talent-os/browser dotnet run --project src/backend/Hosts/Hrm.Web   # 5080"
  echo "  ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local ASPNETCORE_WEBROOT=$FRONTEND/dist/candidate-portal/browser dotnet run --project src/backend/Hosts/Hrm.Public   # 5090"
  echo "  ASPNETCORE_ENVIRONMENT=Local DOTNET_ENVIRONMENT=Local dotnet run --project src/backend/Hosts/Hrm.Worker   # листи, outbox (DOTNET_ENVIRONMENT=Local)"
}

case "${1:-}" in
  verify) backend; frontend ;;
  backend) backend ;;
  backend-build) backend_build ;;
  backend-unit) backend_unit ;;
  backend-integration) backend_integration "${2:-}" ;;
  frontend) frontend ;;
  up) up ;;
  *) echo "Використання: $0 verify|backend|backend-build|backend-unit|backend-integration|frontend|up" >&2; exit 2 ;;
esac

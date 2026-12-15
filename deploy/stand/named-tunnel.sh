#!/usr/bin/env bash
# Постійні адреси стенду: тунель Cloudflare на піддоменах власного домену, який уже є в Cloudflare.
#   ./deploy/stand/named-tunnel.sh ag-tournaments.com        — створити тунель hrm-stand і піддомени hrm, hrm-auth, hrm-anketa, hrm-mail
#   ./deploy/stand/named-tunnel.sh ag-tournaments.com demo   — інший префікс: demo, demo-auth, demo-anketa, demo-mail
#   ./deploy/stand/named-tunnel.sh --off                     — повернутися до тимчасових адрес trycloudflare.com
# Потрібен cloudflared на цьому комп'ютері з входом у Cloudflare (`cloudflared tunnel login`, один раз).
# Після цього знову ./deploy/stand/start.sh: адреси більше не змінюються, паролі й дані ті самі.
set -euo pipefail
cd "$(dirname "$0")"
DIR=.secrets/tunnel
if [[ "${1:-}" == "--off" ]]; then rm -f "$DIR/config.yml" "$DIR/urls.env"; echo "Постійний тунель вимкнено, тепер знову ./deploy/stand/start.sh"; exit 0; fi
DOMAIN=${1:?"вкажіть домен, наприклад: $0 ag-tournaments.com"}
PREFIX=${2:-hrm}
NAME=${TUNNEL_NAME:-hrm-stand}
command -v cloudflared >/dev/null || { echo "Немає cloudflared: brew install cloudflared"; exit 1; }
[[ -f ~/.cloudflared/cert.pem ]] || cloudflared tunnel login
mkdir -p "$DIR"
# Окремий порожній конфіг: інакше cloudflared бере tunnel: з ~/.cloudflared/config.yml і веде DNS на інший тунель.
CFG=$(mktemp); trap 'rm -f "$CFG"' EXIT; echo "no-autoupdate: true" > "$CFG"
CF=(cloudflared --config "$CFG")
if [[ ! -f "$DIR/credentials.json" ]]; then
  "${CF[@]}" tunnel create --credentials-file "$PWD/$DIR/credentials.json" "$NAME"
fi
chmod 644 "$DIR/credentials.json"  # cloudflared у контейнері працює не від власника файлу
ID=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["TunnelID"])' "$DIR/credentials.json")
host() { echo "$PREFIX${1:+-$1}.$DOMAIN"; }
for h in "$(host)" "$(host auth)" "$(host anketa)" "$(host mail)"; do
  "${CF[@]}" tunnel route dns --overwrite-dns "$ID" "$h"
done
cat > "$DIR/config.yml" <<YML
tunnel: $ID
credentials-file: /etc/cloudflared/credentials.json
ingress:
  - hostname: $(host)
    service: http://web:5080
  - hostname: $(host auth)
    service: http://keycloak:8080
  - hostname: $(host anketa)
    service: http://public:5090
  - hostname: $(host mail)
    service: http://mailpit:8025
  - service: http_status:404
YML
printf 'APP=https://%s\nAUTH=https://%s\nPORTAL=https://%s\nMAIL=https://%s\n' "$(host)" "$(host auth)" "$(host anketa)" "$(host mail)" > "$DIR/urls.env"
echo "Готово: https://$(host). Тепер ./deploy/stand/start.sh"

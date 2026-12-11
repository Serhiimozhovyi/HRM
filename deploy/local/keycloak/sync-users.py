#!/usr/bin/env python3
"""Оновлює користувачів realm `hrm-local` у вже запущеному локальному Keycloak з keycloak/hrm-local-realm.json.

Keycloak імпортує realm (`--import-realm`) лише при першому старті контейнера: користувачі, додані у файл пізніше
(наприклад mentor, it, facilities, newcomer для адаптації, hrbp для кабінету керівника, military і militarylead для військового обліку, learning для навчання, veterancoord і veteranlead для ветеранського напряму), у старому контейнері не з'являються. Скрипт робить
partial import з OVERWRITE: користувачі з файлу перестворюються з тими самими id, решта не чіпається.

Лише для локального стенду: адмінка `admin` / `admin-local-dev` (див. deploy/local/README.md).
Запуск: python3 deploy/local/keycloak/sync-users.py [--only mentor,it,facilities,newcomer,hrbp,military,militarylead,learning,veterancoord,veteranlead]
"""
import argparse
import json
import pathlib
import urllib.parse
import urllib.request

BASE = "http://localhost:8080"
REALM = "hrm-local"
REALM_FILE = pathlib.Path(__file__).with_name("hrm-local-realm.json")


def token() -> str:
    data = urllib.parse.urlencode({
        "client_id": "admin-cli", "username": "admin", "password": "admin-local-dev", "grant_type": "password",
    }).encode()
    with urllib.request.urlopen(f"{BASE}/realms/master/protocol/openid-connect/token", data=data) as r:
        return json.load(r)["access_token"]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--only", help="логіни через кому; за замовчуванням — усі користувачі з файлу")
    args = parser.parse_args()

    users = json.loads(REALM_FILE.read_text(encoding="utf-8"))["users"]
    if args.only:
        wanted = {u.strip() for u in args.only.split(",") if u.strip()}
        users = [u for u in users if u["username"] in wanted]
    if not users:
        raise SystemExit("Немає користувачів для імпорту.")

    body = json.dumps({"ifResourceExists": "OVERWRITE", "users": users}).encode()
    request = urllib.request.Request(f"{BASE}/admin/realms/{REALM}/partialImport", data=body, method="POST",
                                     headers={"Authorization": f"Bearer {token()}", "Content-Type": "application/json"})
    with urllib.request.urlopen(request) as r:
        result = json.load(r)
    print(f"Імпортовано: додано {result.get('added', 0)}, перезаписано {result.get('overwritten', 0)} "
          f"({', '.join(u['username'] for u in users)}).")


if __name__ == "__main__":
    main()

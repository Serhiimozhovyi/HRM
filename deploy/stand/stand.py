"""Секрети, realm Keycloak і список користувачів тестового стенду. Запускає start.sh у контейнері python (на Маку python не потрібен).

  python stand.py init                      — один раз: паролі БД, ключі шифрування, паролі користувачів (.secrets/, не комітиться)
  python stand.py realm APP AUTH PORTAL MAIL — realm з поточними адресами і .secrets/users.md (логіни й паролі для тестувальників)
  python stand.py config                    — appsettings.Local.json стенду (Local + ai-approval.json)
"""
import base64, json, os, secrets, string, sys

HERE = os.path.dirname(os.path.abspath(__file__))
SEC = os.path.join(HERE, ".secrets")
BASE_REALM = os.path.join(HERE, "..", "local", "keycloak", "hrm-local-realm.json")
BASE_LOCAL = os.path.join(HERE, "..", "..", "src", "backend", "Configuration", "Hrm.Configuration", "appsettings.Local.json")

# логін → (хто, що дивитися)
USERS = {
    "hradmin": ("Кадровик (HR-адміністратор, уся компанія)", "заявки на погодження, вакансії, кандидати, прийом і адаптація, звільнення, кадрові події, звіти, налаштування"),
    "recruiter": ("Рекрутер", "вакансії Астарти і нові відгуки (реальні публічні резюме), воронка, картка найму, анкети"),
    "manager": ("Керівник", "кабінет керівника: команда, відсутності, строки, новачки; заявки на підбір, рішення по кандидатах"),
    "hrbp": ("HR бізнес-партнер", "кабінет керівника по підрозділах, погодження заявок"),
    "security": ("Служба безпеки", "перевірка СБ кандидатів (розділ IV анкети), висновок"),
    "employee": ("Працівник", "самозапис до психолога, свої запити"),
    "newcomer": ("Новачок", "«Мій план» адаптації"),
    "mentor": ("Наставник", "задачі наставника в адаптації"),
    "it": ("ІТ", "задачі ІТ в адаптації і звільненні (доступи, техніка)"),
    "facilities": ("АГС", "задачі господарської служби в адаптації"),
    "psychologist": ("Психолог", "розклад, слоти, консультації"),
    "psychlead": ("Головний психолог", "психологи, розклад, звіти психологічної служби"),
    "military": ("Військово-обліковий стіл", "військовий облік: реєстр, строки, задачі"),
    "militarylead": ("Відповідальний за ВО", "перегляд, задачі й ескалації військового обліку"),
    "veterancoord": ("Координатор ветеранів", "картки й запити ветеранів"),
    "veteranlead": ("Відповідальний за ветеранів", "усі картки ветеранів, передача координатора"),
    "learning": ("Адміністратор навчання", "каталог курсів, призначення, проходження, програми"),
    "cnb": ("C&B (компенсації)", "зарплатні діапазони, статистика окладів"),
    "payapprover": ("Погоджувач окладів", "погодження запитів на зміну окладу без права бачити суму"),
}


# Лише з STAND_DEMO=1 (демо-набір, див. README): без прапорця користувача немає ні в паролях, ні в realm.
DEMO_USERS = {
    "manager2": ("Керівник 2", "другий керівник того самого відділу: власні заявки й вакансії, чужі — лише перегляд кандидатів відділу"),
}


def users_in_use():
    return {**USERS, **(DEMO_USERS if os.environ.get("STAND_DEMO", "").lower() in ("1", "true") else {})}


def pw(n=14):
    a = string.ascii_letters + string.digits
    return "".join(secrets.choice(a) for _ in range(n))


def key32():
    return base64.b64encode(secrets.token_bytes(32)).decode()


def write(name, lines):
    with open(os.path.join(SEC, name), "w") as f:
        f.write("\n".join(lines) + "\n")


def init():
    os.makedirs(os.path.join(SEC, "realm"), exist_ok=True)
    if os.path.exists(os.path.join(SEC, "app.env")):
        # стенд уже є: секрети не змінюємо, лише додаємо паролі користувачам, яких додали в USERS пізніше
        path = os.path.join(SEC, "passwords.json")
        p = json.load(open(path))
        added = [u for u in users_in_use() if u not in p["users"]]
        for u in added:
            p["users"][u] = pw(10)
        if added:
            json.dump(p, open(path, "w"), indent=1)
        print("секрети вже є — не змінюю" + (f"; додано користувачів: {', '.join(added)}" if added else ""))
        return
    owner, app, psych, public = pw(24), pw(24), pw(24), pw(24)
    client = pw(32)
    write("postgres.env", [f"POSTGRES_PASSWORD={owner}"])
    cs = lambda u, p: f"Host=postgres;Port=5432;Database=hrm;Username={u};Password={p}"
    write("app.env", [
        f"ConnectionStrings__HrmMigrator={cs('hrm', owner)}",
        f"ConnectionStrings__Hrm={cs('hrm_app', app)}",
        f"ConnectionStrings__HrmPsych={cs('hrm_psych', psych)}",
        f"ConnectionStrings__HrmPublic={cs('hrm_public', public)}",
        f"PG_OWNER_PASSWORD={owner}", f"PG_APP_PASSWORD={app}", f"PG_PSYCH_PASSWORD={psych}", f"PG_PUBLIC_PASSWORD={public}",
        f"Auth__ClientSecret={client}",
        f"Encryption__FieldKey={key32()}", f"Encryption__BlindIndexKey={key32()}",
        f"Psychology__Encryption__FieldKey={key32()}", f"Psychology__Encryption__BlindIndexKey={key32()}",
        f"AiTasks__LocalAgent__Token=hrmak_{pw(40)}",
    ])
    kc_admin = pw(16)
    write("keycloak.env", ["KC_BOOTSTRAP_ADMIN_USERNAME=admin", f"KC_BOOTSTRAP_ADMIN_PASSWORD={kc_admin}"])
    mail = pw(12)
    write("mailpit.env", [f"MP_UI_AUTH=hrm:{mail}"])
    users = {u: pw(10) for u in users_in_use()}
    json.dump({"client": client, "users": users, "keycloakAdmin": kc_admin, "mail": mail}, open(os.path.join(SEC, "passwords.json"), "w"), indent=1)
    print("секрети згенеровано")


def realm(app, auth, portal, mail):
    p = json.load(open(os.path.join(SEC, "passwords.json")))
    r = json.load(open(BASE_REALM))
    r["sslRequired"] = "none" if app.startswith("http://") else "external"
    for c in r["clients"]:
        if c["clientId"] == "hrm-web":
            c["secret"] = p["client"]
            c["redirectUris"] = [f"{app}/signin-oidc"]
            c["webOrigins"] = [app]
            c.setdefault("attributes", {})["post.logout.redirect.uris"] = f"{app}/signout-callback-oidc##{app}/"
    users = []
    for u in r["users"]:
        if u["username"] in p["users"] and u["username"] in users_in_use():
            u["credentials"] = [{"type": "password", "value": p["users"][u["username"]], "temporary": False}]
            users.append(u)
    r["users"] = users  # користувач, якого немає в списку, на стенд не потрапляє
    json.dump(r, open(os.path.join(SEC, "realm", "hrm-local-realm.json"), "w"), ensure_ascii=False, indent=1)
    lines = ["# Тестовий стенд HRM AgriChain", "", f"Застосунок: {app}", "",
             "| Логін | Пароль | Роль | Що подивитися |", "|---|---|---|---|"]
    for u in users:
        who, what = users_in_use()[u["username"]]
        lines.append(f"| `{u['username']}` | `{p['users'][u['username']]}` | {who} | {what} |")
    lines += ["", f"Анкета кандидата (посилання приходить листом): {portal}",
              f"Листи, які надсилає система (Mailpit): {mail} — логін `hrm`, пароль `{p['mail']}`",
              f"Адмінка Keycloak: {auth}/admin — `admin` / `{p['keycloakAdmin']}`"]
    open(os.path.join(SEC, "users.md"), "w").write("\n".join(lines) + "\n")
    print("realm і users.md оновлено")


def merge(a, b):
    for k, v in b.items():
        a[k] = merge(a.get(k, {}), v) if isinstance(v, dict) and isinstance(a.get(k), dict) else v
    return a


def config():
    """appsettings.Local.json стенду = файл Local із репозиторію + ai-approval.json (юридичний замок AI лише для стенду)."""
    base = json.load(open(BASE_LOCAL, encoding="utf-8-sig"))
    merge(base, json.load(open(os.path.join(HERE, "ai-approval.json"), encoding="utf-8")))
    json.dump(base, open(os.path.join(SEC, "appsettings.Local.json"), "w"), ensure_ascii=False, indent=1)
    print("appsettings.Local.json стенду оновлено")


if __name__ == "__main__":
    {"init": lambda: init(), "realm": lambda: realm(*sys.argv[2:6]), "config": lambda: config()}[sys.argv[1]]()

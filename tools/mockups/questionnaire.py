import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *

steps = '<div class="steps" style="margin-bottom:20px;flex-wrap:wrap"><span class="d">{c}Шапка</span><i></i><span class="c">Персональні дані</span><i></i><span>Освіта</span><i></i><span>Досвід</span><i></i><span>Родина</span><i></i><span>Документи</span><i></i><span>Згода</span></div>'.format(c=ic("check","i s"))
s1 = portal("/q/7f3c…", f'''
<div class="ph"><div><h3>Анкета кандидата</h3><div class="sub">Агроном із захисту рослин · ТОВ «Агро-Полтава» · Служба захисту рослин</div></div><span class="sp"></span><span class="chip">Збережено 10:42</span></div>
{steps}
<div class="grid3">
<label class="field">Прізвище *<div class="input">Савчук</div></label><label class="field">Ім'я *<div class="input">Тетяна</div></label><label class="field">По батькові *<div class="input">Олегівна</div></label>
<label class="field">Дата народження *<div class="input mono">1991-04-17</div></label><label class="field">Місце народження *<div class="input">м. Лубни, Полтавська обл.</div></label><label class="field">Сімейний стан<div class="input">Заміжня {ic("down","i s")}</div></label>
<label class="field">Громадянство *<div class="input">Україна</div></label><label class="field">Телефон *<div class="input mono">+380 67 *** ** 12</div></label><label class="field">E-mail *<div class="input mono">t.savchuk@…</div></label>
</div>
<div class="grid2" style="margin-top:12px"><label class="field">Адреса реєстрації *<div class="input">Полтава, вул. …</div></label>
<label class="field">Адреса проживання *<div class="input"><span class="check on">{ic("check","i s")}</span>Збігається з адресою реєстрації</div></label></div>
<div class="grid3" style="margin-top:12px"><label class="field">Паспорт *<div class="input">ID-картка {ic("down","i s")}</div></label><label class="field">Номер документа *<div class="input mono">00****** </div></label><label class="field">ІПН *<div class="input mono">31********</div></label></div>
<label class="field" style="margin-top:12px">Чи притягувались до кримінальної відповідальності *<div class="input">Ні {ic("down","i s")}</div></label>
<div style="display:flex;gap:8px;margin-top:20px"><span class="btn">Назад</span><span class="sp" style="flex:1"></span><span class="btn g">Зберегти й продовжити пізніше</span><span class="btn p">Далі: освіта {ic("chev","i s")}</span></div>
''')

s2 = portal("/q/7f3c…#experience", f'''
<div class="ph"><h3>Досвід роботи</h3><span class="sub">Починайте з останнього місця</span><span class="sp"></span><span class="btn sm">{ic("plus","i s")}Додати місце роботи</span></div>
<div class="card"><h4>1 · 2021-03 — зараз <span class="chip ok">поточне</span></h4><div class="grid3">
<label class="field">Юридична назва *<div class="input">ТОВ «Зерно-Агро Схід»</div></label><label class="field">ЄДРПОУ<div class="input mono">3*******</div></label><label class="field">Посада *<div class="input">Агроном-консультант</div></label>
<label class="field">Підрозділ<div class="input">Агросервіс</div></label><label class="field">Контакт для рекомендацій<div class="input">Керівник, +380 …</div></label><label class="field">Причина звільнення<div class="input">Переїзд</div></label></div></div>
<div class="card"><h4>2 · 2016-07 — 2021-02</h4><div class="sm mute">ФГ «Колос» · Агроном</div></div>
<div class="warn-box" style="margin-top:12px">{ic("alert","i s")} Між 2021-02 і 2021-03 немає роботи понад місяць? Якщо так — вкажіть причину в розділі «Родина та інше».</div>
<div class="card" style="margin-top:12px"><h4>{ic("upload","i s")}Документи</h4><div class="list">
<div>{ic("file","i s")} ID-картка (обидві сторони)<span class="r chip ok">завантажено</span></div>
<div>{ic("file","i s")} Картка платника податків (ІПН)<span class="r chip ok">завантажено</span></div>
<div>{ic("file","i s")} Диплом<span class="r btn sm">{ic("upload","i s")}Завантажити</span></div>
<div>{ic("file","i s")} Фото 3×4<span class="r btn sm">{ic("upload","i s")}Завантажити</span></div></div></div>
<div class="card" style="margin-top:12px"><h4>Згода</h4>
<div class="input" style="border:0;padding:0"><span class="check on">{ic("check","i s")}</span>Даю згоду на обробку персональних даних</div>
<div class="input" style="border:0;padding:0"><span class="check on">{ic("check","i s")}</span>Погоджуюсь на перевірку наданих даних</div>
<div class="input" style="border:0;padding:0"><span class="check">{""}</span>Підтверджую, що дані достовірні</div>
<div style="display:flex;justify-content:flex-end;margin-top:8px"><span class="btn p">{ic("send","i s")}Надіслати анкету</span></div></div>
''')

def vr(f,v,t,st):
    c={"ok":"ok","warn":"warn","bad":"bad"}[st]; lab={"ok":"OK","warn":"перевірити","bad":"помилка"}[st]
    return f'<tr><td class="mute">{f}</td><td>{v}</td><td class="mono sm">{t}</td><td><span class="chip {c}">{lab}</span></td></tr>'
s3 = browser("/hiring/C-8841/questionnaire", "Прийом і адаптація", f'''
<div class="crumbs">Прийом / Тетяна Савчук / Анкета</div>
<div class="ph"><h3>Перевірка анкети перед передачею в 1С</h3><span class="chip acc">надіслано 2026-12-10</span><span class="sp"></span>
<span class="btn">{ic("msg","i s")}Повернути кандидату</span><span class="btn">{ic("download","i s")}Особовий листок (PDF)</span><span class="btn p">{ic("send","i s")}Створити фізособу в 1С</span></div>
<div class="split"><table class="tbl"><tr><th>Поле анкети</th><th>Значення</th><th>Поле 1С</th><th>Стан</th></tr>
{vr("ПІБ","Савчук Тетяна Олегівна","ФізичніОсоби.ПІБ","ok")}
{vr("Дата народження","1991-04-17","ФізичніОсоби.ДатаНародження","ok")}
{vr("ІПН","31********","ФізичніОсоби.ІПН","ok")}
{vr("ID-картка","00****** · до 2031-05","ДокументиФізОсіб","ok")}
{vr("Адреса реєстрації","Полтава, вул. …","КонтактнаІнформація","warn")}
{vr("Освіта","2 записи","ОсвітаФізОсіб","ok")}
{vr("Досвід роботи","4 записи","ТрудоваДіяльність","ok")}
{vr("ЄДРПОУ попереднього роботодавця","3*******","ТрудоваДіяльність.ЄДРПОУ","bad")}
{vr("Родина","2 записи","СкладСімʼї","ok")}
</table>
<div><div class="card"><h4>Особовий листок</h4><div class="bar"><i style="width:92%;background:var(--ok)"></i></div><div class="sm mute" style="margin-top:6px">23 з 25 полів заповнено з анкети</div></div>
<div class="card"><h4>{ic("alert","i s")}Потребує дії</h4><div class="sm">ЄДРПОУ має 7 цифр замість 8. Адресу не знайдено в довіднику КОАТУУ/КАТОТТГ.</div></div>
<div class="lock" style="margin-top:12px">{ic("lock","i s")}Поки немає доступу до 1С, кнопка формує файл для ручного імпорту (ADR-0008).</div></div></div>
''')

secs=[
 section("01","01-form","Анкета кандидата: персональні дані","Кандидат отримує посилання після погодження й заповнює анкету в браузері. Анкета розбита на кроки, обов'язкові поля позначено, чернетка зберігається.", s1,
   side([("БВ-1","Один електронний документ замість паперових форм."),("БВ-2","Шапка: підприємство, підрозділ, посада, керівник — з заявки на підбір."),("БВ-3","Персональні дані з позначенням обов'язкових полів.")],"Анкета доступна за одноразовим посиланням без пароля; посилання діє 14 днів.")),
 section("02","02-experience","Досвід, документи і згода","Кілька записів освіти й досвіду, перевірка перерв понад місяць, завантаження документів і згоди.", s2,
   side([("БВ-4","Освіта — кілька записів (аналогічний крок)."),("БВ-5","Досвід у зворотному порядку з ЄДРПОУ й контактом для рекомендацій."),("БВ-6","Перерви понад місяць підсвічуються, причину питаємо."),("БВ-7","Згода на обробку і достовірність — без них анкету не надіслати."),("БВ-11","Паспорт / ID-картка, ІПН прикріплюються до анкети.")])),
 section("03","03-verify","Перевірка кадровиком і передача в 1С","Кадровик бачить кожне поле анкети поруч із полем 1С, виправляє або повертає кандидату, потім створює фізособу в 1С.", s3,
   side([("БВ-8","Особовий листок формується з анкети."),("БВ-9","Зв'язок поле анкети → поле 1С; після прийому — фізособа в 1С."),("БВ-10","Перевірка перед передачею; помилки блокують відправку.")],"Назви полів 1С умовні: точні з'являться після вивчення конфігурації (ЗУП/BAS).")),
]
qs=[("Яка конфігурація 1С (ЗУП, BAS) і які поля обов'язкові для створення фізособи?","Від цього залежить таблиця відповідностей."),
    ("Скільки зберігаємо анкету кандидата, якого не прийняли?","Потрібна відповідь юриста щодо персональних даних."),
    ("Чи потрібен підпис анкети (КЕП / Дія.Підпис) чи достатньо галочки згоди?",""),
    ("Хто затверджує цей BRD від кадрової служби?","")]
html=page("Прототип · Анкета кандидата","HRM · ініціатива 2026-12-candidate-questionnaire · прототип","Електронна анкета кандидата з передачею в 1С",
 'Прототип до <a href="../../brd.md">BRD</a>. Три екрани: анкета очима кандидата і перевірка кадровиком. Дані вигадані й частково замасковані.',
 [("Що затвердити","Склад розділів і полів анкети відповідає анкеті кандидата й особовому листку."),("Що не затверджуємо","Відповідність полям 1С — після доступу до конфігурації."),("Як читати","Справа/знизу — вимоги BRD, які закриває екран.")],
 secs,qs,"Персональні дані в прототипі вигадані. Реальні анкети в репозиторій не потрапляють.")
open(sys.argv[1],"w").write(html); print(len(html))

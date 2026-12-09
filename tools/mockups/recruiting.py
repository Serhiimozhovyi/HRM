import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *

# 1. Заявка на підбір
s1 = browser("/requests/new", "Заявки на підбір", f'''
<div class="crumbs">Заявки на підбір / Нова заявка</div>
<div class="ph"><h3>Заявка на підбір · Агроном з захисту рослин</h3><span class="chip">Чернетка</span><span class="sp"></span>
<span class="btn g">{ic("doc")}Шаблон: Виробничі посади v3</span><span class="btn">Зберегти</span><span class="btn p">{ic("send")}На погодження</span></div>
<div class="steps" style="margin-bottom:18px"><span class="c">{ic("pen","i s")}Керівник</span><i></i><span>HRBP</span><i></i><span>Фінанси (бюджет)</span><i></i><span>Директор напряму</span><i></i><span>Рекрутер</span></div>
<div class="split"><div>
 <div class="card"><h4>{ic("sitemap","i s")}Штатний розклад <span class="chip ok">{ic("refresh","i s")}з 1С · 09.12 08:00</span></h4>
  <div class="grid3">
   <label class="field">Департамент<div class="input ro">Агровиробництво<span class="src">1С</span></div></label>
   <label class="field">Управління<div class="input ro">Полтавський кластер<span class="src">1С</span></div></label>
   <label class="field">Відділ<div class="input ro">Служба захисту рослин<span class="src">1С</span></div></label>
   <label class="field">Посада за штатом<div class="input ro">Агроном із захисту рослин<span class="src">1С</span></div></label>
   <label class="field">Вільних ставок<div class="input ro"><b>2</b> з 5<span class="src">1С</span></div></label>
   <label class="field">Оклад / бюджет<div class="input ro mono">28 000 – 34 000 ₴<span class="src">1С</span></div></label>
   <label class="field">Підпорядкування<div class="input ro">Головний агроном кластера<span class="src">1С</span></div></label>
   <label class="field">Керівник<div class="input ro">Олена Ткачук<span class="src">1С</span></div></label>
   <label class="field">Кількість ставок у заявці<div class="input">1</div></label>
  </div>
 </div>
 <div class="card"><h4>Вакансія</h4>
  <div class="grid3">
   <label class="field">Тип вакансії<div class="input">Заміна мобілізованого {ic("down","i s")}</div></label>
   <label class="field">Орієнтовна дата повернення<div class="input mono">2027-06-30</div></label>
   <label class="field">Потреба в бронюванні<div class="input"><span class="check on">{ic("check","i s")}</span>Так</div></label>
  </div>
  <div class="grid2" style="margin-top:12px">
   <label class="field">Опис вакансії<div class="input area">Моніторинг фітосанітарного стану посівів, планування обробок ЗЗР, контроль підрядників…</div></label>
   <label class="field">Посадова інструкція<div class="input">{ic("file","i s")}ПІ_агроном_ЗР_2025.pdf<span class="src" style="color:var(--mute)">версія 2</span></div>
     <span style="margin-top:8px">Карта найму</span><div class="input">{ic("list","i s")}Етапи: HR → керівник → СБ → психолог → офер</div></label>
  </div>
  <div style="margin-top:12px" class="field">Компетенції
   <div style="display:flex;gap:6px;flex-wrap:wrap"><span class="chip acc">Інтегрований захист рослин</span><span class="chip acc">Агрохімія</span><span class="chip acc">Робота з дронами</span><span class="chip">Відповідальність*</span><span class="chip">Командна робота*</span><span class="chip">Орієнтація на результат*</span><span class="btn sm g">{ic("plus","i s")}додати</span></div>
   <span class="mute sm">* корпоративні компетенції, додаються з довідника автоматично</span></div>
 </div>
</div>
<div>
 <div class="ai-box"><h4>{ic("spark")}AI: аналіз профілю вакансії</h4>
  <div class="sm">Готово 2 хв тому · агент «Рекрутинг»</div>
  <ul style="margin:8px 0 0 16px;font-size:13px;display:flex;flex-direction:column;gap:4px">
   <li>Оклад нижчий за медіану ринку для Полтавщини (~36 000 ₴): очікуйте довший підбір.</li>
   <li>Додайте вимогу «посвідчення водія кат. B»: у 8 з 10 схожих вакансій вона є.</li>
   <li>Згенеровано <b>12 питань</b> для інтерв'ю і <b>5 критеріїв</b> оцінки.</li>
  </ul>
  <div style="display:flex;gap:6px;margin-top:10px"><span class="btn sm ai">{ic("check","i s")}Прийняти питання</span><span class="btn sm g">Переглянути</span></div>
  <div class="note">Пропозиції не змінюють заявку без підтвердження.</div>
 </div>
 <div class="card" style="margin-top:12px"><h4>Версії заявки</h4>
  <div class="tl"><div><time>09.12 10:14</time>v2 · змінено тип вакансії</div><div><time>09.12 09:52</time>v1 · створено з шаблону</div></div></div>
</div></div>
''')

# 2. Вакансія: воронка
def kc(n, meta, score=None, late=False, src=""):
    sc = f'<span class="score">AI {score}</span>' if score else ''
    return f'<div class="kc{" late" if late else ""}"><div class="nm">{n}</div><div class="meta">{sc}<span class="chip">{src}</span>{meta}</div></div>'
cols = [
 ("Отримано резюме","24","1 д",[kc("Марко Гуменюк","",86,src="Work.ua"),kc("Ірина Лисенко","",71,src="LinkedIn"),kc("Олег Бойко","",54,src="Рекомендація")]),
 ("Скринінг","9","2 д",[kc("Наталія Кравець",'<span class="chip warn">{c}3 д</span>'.format(c=ic("clock","i s")),82,True,"Work.ua"),kc("Денис Шевчук","",78,src="Стара база")]),
 ("HR-інтерв'ю","5","3 д",[kc("Андрій Мельничук",'<span class="chip acc">{c}12.12 10:00</span>'.format(c=ic("cal","i s")),88,src="Latifundist")]),
 ("Інтерв'ю керівника","3","5 д",[kc("Тетяна Савчук","",91,src="LinkedIn")]),
 ("Перевірка СБ","2","3 д",[kc("Віктор Поліщук",'<span class="chip">анкета ✓</span>',80,src="Facebook")]),
 ("Психолог","1","3 д",[kc("Юлія Гнатюк",'<span class="chip">{l} статус</span>'.format(l=ic("lock","i s")),None,src="Work.ua")]),
 ("Офер","1","2 д",[kc("Роман Ковальчук",'<span class="chip ok">погоджено</span>',89,src="Рекомендація")]),
]
kb = "".join(f'<div class="col"><header>{t}<span class="cnt">{c}</span><span class="sla">SLA {s}</span></header>{"".join(cards)}</div>' for t,c,s,cards in cols)
s2 = browser("/vacancies/V-2026-118", "Вакансії", f'''
<div class="crumbs">Вакансії / V-2026-118</div>
<div class="ph"><h3>Агроном із захисту рослин</h3><span class="chip ok">Відкрита · 23 дні</span><span class="chip">Полтавський кластер</span><span class="sp"></span>
<span class="btn">{ic("filter","i s")}Фільтр</span><span class="btn">{ic("plus","i s")}Кандидат</span><span class="btn ai">{ic("spark","i s")}Short list</span></div>
<div style="display:flex;gap:8px;align-items:center;margin-bottom:14px;font-size:12px;flex-wrap:wrap">
<span class="mute">Публікація:</span>
<span class="chip ok">{ic("check","i s")}Work.ua · 214 переглядів</span><span class="chip ok">{ic("check","i s")}LinkedIn</span><span class="chip ok">{ic("check","i s")}Latifundist</span><span class="chip warn">{ic("clock","i s")}Facebook · на модерації</span><span class="chip">Instagram · вимкнено</span><span class="chip">Robota.ua · згодом</span>
<span style="margin-left:auto" class="mute">Статуси синхронізовано 09.12 09:40</span></div>
<div class="tabs"><span class="on">Воронка</span><span>Список</span><span>Карта найму</span><span>Публікації</span><span>Історія</span></div>
<div class="kanban">{kb}</div>
''')

# 3. База кандидатів
rows = [
 ("МГ","Марко Гуменюк","Агроном, 6 р. досвіду","Work.ua","86","Short list","ok"),
 ("ТС","Тетяна Савчук","Агроном-консультант","LinkedIn","91","Short list","ok"),
 ("ІЛ","Ірина Лисенко","Фітопатолог","LinkedIn","71","Long list","acc"),
 ("ДШ","Денис Шевчук","Агроном, 3 р.","Стара база · 2024","78","Long list","acc"),
 ("ОБ","Олег Бойко","Технолог рослинництва","Рекомендація: В. Руденко","54","Не релевантний",""),
 ("НК","Наталія Кравець","Агроном із захисту","Work.ua","82","Short list","ok"),
]
tr = "".join(f'<tr><td><span class="check"></span></td><td><div class="who"><span class="av">{a}</span><div>{n}<small>{p}</small></div></div></td><td>{s}</td><td><span class="score">{sc}</span><div class="bar" style="width:80px;margin-top:3px"><i style="width:{sc}%;background:var(--ai)"></i></div></td><td><span class="chip {c}">{l}</span></td></tr>' for a,n,p,s,sc,l,c in rows)
s3 = browser("/candidates?vacancy=V-2026-118", "Кандидати", f'''
<div class="ph"><h3>Кандидати</h3><span class="sub">312 у базі · 1 людина = 1 запис</span><span class="sp"></span>
<span class="btn">{ic("upload","i s")}Завантажити резюме</span><span class="btn ai">{ic("search","i s")}AI-пошук у базі</span></div>
<div style="display:flex;gap:8px;margin-bottom:14px"><div class="input" style="flex:1">{ic("search","i s")}<span class="mute">Ім'я, навички, місто…</span></div>
<span class="btn">Вакансія: V-2026-118 {ic("down","i s")}</span><span class="btn">Джерело: всі {ic("down","i s")}</span><span class="btn">Список: всі {ic("down","i s")}</span></div>
<div class="split"><table class="tbl"><tr><th></th><th>Кандидат</th><th>Джерело</th><th>Релевантність</th><th>Список</th></tr>{tr}</table>
<div><div class="ai-box"><h4>{ic("spark")}AI-відбір для V-2026-118</h4>
<div class="sm">Розібрано 24 резюме, знайдено 7 у внутрішній базі</div>
<div class="hbar"><span>Long list</span><div class="bar"><i style="width:60%;background:var(--ai)"></i></div><b class="mono">14</b></div>
<div class="hbar"><span>Short list</span><div class="bar"><i style="width:26%;background:var(--ai)"></i></div><b class="mono">6</b></div>
<div class="hbar"><span>Не релевантні</span><div class="bar"><i style="width:40%;background:var(--mute-2)"></i></div><b class="mono">10</b></div>
<div class="note">Оцінка пояснює себе: відкрийте кандидата, щоб побачити, за якими критеріями. Рішення про список приймає рекрутер.</div></div>
<div class="card" style="margin-top:12px"><h4>Джерела надходження</h4>
<div class="list"><div>Відгуки з джоб-бордів<span class="r mono">15</span></div><div>LinkedIn / соцмережі<span class="r mono">5</span></div><div>Рекомендації<span class="r mono">2</span></div><div>Стара база<span class="r mono">7</span></div><div>Прямий пошук<span class="r mono">1</span></div></div></div></div></div>
''')

# 4. Дублікати
s4 = browser("/candidates/duplicates/D-552", "Кандидати", f'''
<div class="crumbs">Кандидати / Можливі дублікати</div>
<div class="ph"><h3>Можливий дублікат · збіг 94%</h3><span class="chip warn">{ic("merge","i s")}потребує рішення</span><span class="sp"></span>
<span class="btn">Це різні люди</span><span class="btn p">{ic("merge","i s")}Об'єднати</span></div>
<table class="tbl diff"><tr><th style="width:170px">Поле</th><th>Запис A · Work.ua, 2026-12-02</th><th>Запис B · LinkedIn, 2024-03-15</th><th>Залишити</th></tr>
<tr><td class="mute">ПІБ</td><td>Гуменюк Марко Петрович</td><td class="x">Marko Humeniuk</td><td>A (кирилиця)</td></tr>
<tr><td class="mute">Телефон</td><td class="mono">+380 67 *** ** 41</td><td class="mono">+380 67 *** ** 41</td><td><span class="chip ok">збіг</span></td></tr>
<tr><td class="mute">Email</td><td class="mono">m.humeniuk@…</td><td class="mono">m.humeniuk@…</td><td><span class="chip ok">збіг</span></td></tr>
<tr><td class="mute">Місто</td><td>Полтава</td><td class="x">Київ</td><td>A (новіше)</td></tr>
<tr><td class="mute">Резюме</td><td>{ic("file","i s")} CV_2026.pdf</td><td>{ic("file","i s")} Humeniuk_CV_EN.pdf</td><td>обидва</td></tr>
<tr><td class="mute">Історія</td><td>V-2026-118 · скринінг</td><td>V-2024-031 · відмова (оклад)</td><td>обидві</td></tr></table>
<div class="grid2" style="margin-top:14px"><div class="ai-box"><h4>{ic("spark")}Чому система вважає це дублікатом</h4>
<div class="sm">Транслітерація ПІБ збігається (Humeniuk = Гуменюк), той самий телефон і email, схожий досвід у резюме.</div></div>
<div class="card"><h4>{ic("shield","i s")}Що буде після об'єднання</h4><div class="sm mute">Один запис кандидата, обидва резюме у вкладках, вся історія по вакансіях і листування. Дію записано в журнал аудиту, її можна скасувати протягом 30 днів.</div></div></div>
''')

# 5. Карта найму
s5 = browser("/candidates/C-8841/hiring-card", "Кандидати", f'''
<div class="crumbs">V-2026-118 / Тетяна Савчук</div>
<div class="ph"><span class="av" style="width:40px;height:40px;font-size:14px">ТС</span><div><h3>Тетяна Савчук</h3><div class="sub">Агроном-консультант · LinkedIn · у базі з 2026-11-28</div></div><span class="sp"></span>
<span class="btn">{ic("mail","i s")}Лист</span><span class="btn">{ic("cal","i s")}Співбесіда</span><span class="btn p">Далі: перевірка СБ {ic("chev","i s")}</span></div>
<div class="steps" style="margin-bottom:14px"><span class="d">{ic("check","i s")}Резюме</span><i></i><span class="d">{ic("check","i s")}Скринінг</span><i></i><span class="d">{ic("check","i s")}HR-інтерв'ю</span><i></i><span class="c">Інтерв'ю керівника</span><i></i><span>СБ</span><i></i><span>Психолог</span><i></i><span>Офер</span></div>
<div class="tabs"><span class="on">Карта найму</span><span>Резюме</span><span>Листування</span><span>Документи</span><span>Історія</span></div>
<div class="split"><div>
<table class="tbl"><tr><th>Вимога / компетенція</th><th>HR</th><th>Керівник</th><th>AI</th><th>Коментар</th></tr>
<tr><td>Інтегрований захист рослин</td><td class="mono">4/5</td><td class="mono">5/5</td><td class="score">5</td><td class="sm mute">Кейси з кукурудзою, ЗЗР Syngenta</td></tr>
<tr><td>Агрохімія</td><td class="mono">4/5</td><td class="mono">4/5</td><td class="score">4</td><td class="sm mute"></td></tr>
<tr><td>Робота з дронами</td><td class="mono">3/5</td><td class="mono">—</td><td class="score">3</td><td class="sm mute">Без сертифікату оператора</td></tr>
<tr><td>Відповідальність*</td><td class="mono">5/5</td><td class="mono">—</td><td class="score">4</td><td></td></tr>
<tr><td>Командна робота*</td><td class="mono">4/5</td><td class="mono">—</td><td class="score">4</td><td></td></tr></table>
<div class="card" style="margin-top:12px"><h4>{ic("video","i s")}Записи співбесід</h4>
<div class="list"><div>{ic("mic","i s")} HR-інтерв'ю · 2026-12-05 · 42 хв · Google Meet<span class="chip ok r">згода на запис ✓</span></div>
<div>{ic("pen","i s")} Нотатки рекрутера · 1 200 слів<span class="r mute sm">Ганна Остапчук</span></div></div></div>
</div><div>
<div class="ai-box"><h4>{ic("spark")}Review кандидата</h4>
<div style="display:flex;align-items:baseline;gap:8px"><b style="font-size:28px;color:var(--ai)">91</b><span class="sm">відповідність профілю</span></div>
<div class="sm" style="margin-top:6px"><b>Сильні сторони:</b> глибокий досвід ІЗР, структурні відповіді, мотивація до роботи в полі.<br><b>Ризики:</b> немає досвіду з дронами; очікування по окладу на верхній межі бюджету.<br><b>Soft skills:</b> спокійна комунікація, конкретні приклади командної роботи.</div>
<div class="note">Зроблено за записом і нотатками HR-інтерв'ю. Не є рішенням про найм.</div></div>
<div class="card" style="margin-top:12px"><h4>Рішення керівника</h4>
<div style="display:flex;gap:6px"><span class="btn sm p">{ic("check","i s")}Далі</span><span class="btn sm">Резерв</span><span class="btn sm">Відмова</span></div>
<div class="sm mute" style="margin-top:8px">Олена Ткачук · очікується до 2026-12-11</div></div>
<div class="card" style="margin-top:12px"><h4>Історія</h4><div class="tl">
<div class="ok"><time>12-08 16:02</time>HR-інтерв'ю → Інтерв'ю керівника</div><div class="ai"><time>12-05 17:30</time>AI review готовий</div><div><time>12-05 11:00</time>Лист «Запрошення» надіслано</div></div></div>
</div></div>
''')

# 6. Співбесіда
def slots():
    days=["Пн 15.12","Вт 16.12","Ср 17.12","Чт 18.12","Пт 19.12"]
    times=["09:00","10:00","11:00","12:00","14:00","15:00","16:00"]
    grid={("10:00",1):"free",("11:00",1):"pick",("14:00",2):"free",("15:00",3):"free",("09:00",4):"free"}
    busy={("09:00",0),("10:00",0),("12:00",1),("12:00",2),("11:00",3),("14:00",0),("16:00",4),("10:00",2),("11:00",2),("14:00",4),("15:00",0)}
    out=['<div class="h"></div>']+[f'<div class="h">{d}</div>' for d in days]
    for t in times:
        out.append(f'<div class="t">{t}</div>')
        for i in range(5):
            k=grid.get((t,i))
            if k=="pick": out.append('<div class="pick">обрано</div>')
            elif k=="free": out.append('<div class="free">вільно всім</div>')
            elif (t,i) in busy: out.append('<div class="busy"></div>')
            else: out.append('<div></div>')
    return f'<div class="slots">{"".join(out)}</div>'
s6 = browser("/interviews/new?candidate=C-8841", "Співбесіди", f'''
<div class="ph"><h3>Запланувати інтерв'ю керівника</h3><span class="sub">Тетяна Савчук · V-2026-118</span><span class="sp"></span><span class="btn p">{ic("send","i s")}Надіслати запрошення</span></div>
<div class="split"><div>{slots()}
<div class="sm mute" style="margin-top:8px">Зайнятість узято з календарів учасників. Кандидат отримає 3 вільні слоти на вибір, якщо обраний не підійде.</div></div>
<div><div class="card"><h4>Учасники</h4><div class="list">
<div><span class="av">ОТ</span>Олена Ткачук<span class="r chip ok">Outlook</span></div>
<div><span class="av">ГО</span>Ганна Остапчук<span class="r chip ok">Outlook</span></div>
<div><span class="av">ВР</span>Віра Руденко · HRBP<span class="r chip">необов'язково</span></div>
<div><span class="av">ТС</span>Кандидат<span class="r chip acc">обере слот</span></div></div></div>
<div class="card"><h4>Формат</h4>
<label class="field"><div class="input">{ic("video","i s")}Google Meet {ic("down","i s")}</div></label>
<div class="sm mute" style="margin-top:6px">Teams з'явиться, коли адміністратор M365 дасть доступ.</div>
<div class="input" style="margin-top:8px"><span class="check on">{ic("check","i s")}</span>Записувати (потрібна згода кандидата)</div></div></div></div>
''')

# 7. Шаблони повідомлень
s7 = browser("/settings/templates/invite", "Налаштування", f'''
<div class="crumbs">Налаштування / Шаблони повідомлень</div>
<div class="ph"><h3>Шаблони повідомлень</h3><span class="sp"></span><span class="btn">{ic("plus","i s")}Шаблон</span></div>
<div style="display:grid;grid-template-columns:260px 1fr;gap:16px">
<div class="list" style="font-size:13px">
<div class="mute sm b">Кандидату</div>
<div>Резюме отримано<span class="r chip">авто</span></div><div>Кандидат відібраний<span class="r chip">авто</span></div>
<div style="background:var(--acc-2);margin:0 -8px;padding:9px 8px;border-radius:6px"><b>Запрошення на співбесіду</b><span class="r chip acc">авто</span></div>
<div>Перевірка СБ<span class="r chip">авто</span></div><div>Перевірка психолога<span class="r chip">авто</span></div><div>Офер<span class="r chip">вручну</span></div><div>Відмова<span class="r chip">авто · 24 год</span></div>
<div class="mute sm b" style="margin-top:8px">Керівнику</div>
<div>Кандидат направлений<span class="r chip">авто</span></div><div>Результати перевірки<span class="r chip">авто</span></div><div>Погодження оферу<span class="r chip">авто</span></div></div>
<div><div style="display:flex;gap:8px;margin-bottom:12px;align-items:center"><span class="sm mute">Канали:</span>
<span class="chip acc">{ic("mail","i s")}Email</span><span class="chip acc">{ic("tg","i s")}Telegram</span><span class="chip acc">{ic("bell","i s")}У застосунку</span><span class="chip">WhatsApp · після погодження доступу</span></div>
<div class="msg"><div class="hd">{ic("mail","i s")}Тема: Запрошення на співбесіду — <span class="var">{{вакансія}}</span></div>
Вітаємо, <span class="var">{{ім'я}}</span>!<br><br>Запрошуємо вас на <span class="var">{{етап}}</span> на посаду <span class="var">{{вакансія}}</span>.<br>
Дата й час: <span class="var">{{дата_час}}</span><br>Посилання: <span class="var">{{посилання_на_зустріч}}</span><br>Учасники: <span class="var">{{учасники}}</span><br><br>
Якщо час не підходить, оберіть інший: <span class="var">{{вибір_слоту}}</span><br><br>З повагою, <span class="var">{{рекрутер}}</span></div>
<div class="grid2" style="margin-top:12px"><label class="field">Тригер<div class="input">Перехід на етап «HR-інтерв'ю» або «Інтерв'ю керівника»</div></label>
<label class="field">Затримка<div class="input">Одразу після створення зустрічі</div></label></div></div></div>
''')

# 8. Аналітика
def hb(l,v,w,c="var(--acc)"): return f'<div class="hbar"><span>{l}</span><div class="bar"><i style="width:{w}%;background:{c}"></i></div><b class="mono">{v}</b></div>'
s8 = browser("/reports/recruiting", "Звіти", f'''
<div class="ph"><h3>Аналітика рекрутингу</h3><span class="sub">2026-Q4 · усі підрозділи</span><span class="sp"></span><span class="btn">Підрозділ: всі {ic("down","i s")}</span><span class="btn">{ic("download","i s")}Excel</span></div>
<div class="grid4"><div class="kpi"><small>Кандидатів</small><b>1 284</b><em>+12% до Q3</em></div><div class="kpi"><small>Релевантних (AI ≥ 70)</small><b>412</b><em>32%</em></div>
<div class="kpi"><small>Середній час закриття</small><b>34 дні</b><em class="bad">+4 дні</em></div><div class="kpi"><small>Відкрито понад 60 днів</small><b style="color:var(--warn)">3</b><em class="bad">1 понад 90</em></div></div>
<div class="grid3" style="margin-top:12px">
<div class="card"><h4>Конверсія воронки</h4>{hb("Резюме","1284",100)}{hb("Скринінг","512",40)}{hb("HR-інтерв'ю","198",15)}{hb("Керівник","96",8)}{hb("СБ і психолог","61",5)}{hb("Офер","44",4)}{hb("Найм","38",3)}</div>
<div class="card"><h4>Джерела: кандидати → найми</h4>{hb("Work.ua","540 → 14",100)}{hb("LinkedIn","210 → 8",39)}{hb("Рекомендації","64 → 9",12,"var(--ok)")}{hb("Latifundist","120 → 4",22)}{hb("Стара база","290 → 3",54)}</div>
<div class="card"><h4>Тривалість етапів, днів (медіана / SLA)</h4>{hb("Скринінг","1.5 / 2",75)}{hb("HR-інтерв'ю","2.8 / 3",93)}{hb("Керівник","6.2 / 5",100,"var(--warn)")}{hb("СБ","2.1 / 3",70)}{hb("Офер","1.4 / 2",70)}</div></div>
<div class="card" style="margin-top:12px"><h4>{ic("alert","i s")}Вакансії понад 60 днів</h4><table class="tbl"><tr><th>Вакансія</th><th>Підрозділ</th><th>Днів</th><th>Етап</th><th>Рекрутер</th></tr>
<tr><td>Інженер-механік зернового терміналу</td><td>Логістика</td><td class="mono" style="color:var(--bad)">97</td><td>Інтерв'ю керівника</td><td>Ганна Остапчук</td></tr>
<tr><td>Головний бухгалтер</td><td>Фінанси</td><td class="mono" style="color:var(--warn)">71</td><td>Скринінг</td><td>Ігор Данилюк</td></tr></table></div>
''')

secs = [
 section("01","01-request","Заявка на підбір","Керівник заповнює заявку за шаблоном. Дані штатного розкладу система підтягує з 1С сама, а до появи доступу до 1С — з останнього імпортованого файлу. AI пропонує правки профілю й питання для інтерв'ю.", s1,
   side([("БВ-1","Усі поля заявки з ТЗ: тип вакансії (зокрема заміна мобілізованого), дата повернення, бронювання, компетенції."),("БВ-2","Шаблон заявки обирається з довідника; кожна зміна створює нову версію."),("БВ-3","Маршрут погодження показано кроками зверху; маршрут задається в налаштуваннях."),("БВ-4","Зелена позначка «1С» — поле з 1С, керівник його не редагує."),("БВ-5","Аналіз профілю й питання для інтерв'ю. Нічого не змінюється без підтвердження.","ai")],
   "До доступу до 1С (ADR-0008) джерелом є імпорт файлу штатного розкладу; позначка показує дату імпорту.")),
 section("02","02-funnel","Вакансія і воронка","Канбан по етапах воронки. У кожної колонки є SLA; картка червоніє, коли кандидат на етапі довше за SLA. Зверху статуси публікацій на джоб-бордах.", s2,
   side([("БВ-6","Статуси публікацій Work.ua, LinkedIn, Facebook, Instagram, Latifundist оновлюються автоматично; Robota.ua позначено «згодом»."),("БВ-10","Етапи з ТЗ; список етапів налаштовується на рівні шаблону карти найму."),("БВ-11","SLA на колонці, прострочені картки виділено; перехід етапу записується в історію."),("БВ-24","Лічильник днів відкриття вакансії; на 60 і 90 днях іде сповіщення.")],
   "Етап «Психолог» показує керівнику й рекрутеру лише статус. Результати психодіагностики видно тільки психологу (ініціатива психологічної підтримки).")),
 section("03","03-candidates","База кандидатів і AI-відбір","Одна база для всіх вакансій. Резюме з усіх джерел розбираються автоматично; AI оцінює релевантність до вакансії і пропонує long list і short list.", s3,
   side([("БВ-7","Джерело фіксується для кожного кандидата, включно з тим, хто рекомендував."),("БВ-8","AI-релевантність, long/short list і пошук по старій базі. Рекрутер приймає рішення.","ai")])),
 section("04","04-duplicates","Об'єднання дублікатів","Система сама знаходить можливі дублікати: латиниця/кирилиця в ПІБ, той самий телефон або email, кілька резюме. Рекрутер вирішує, що залишити.", s4,
   side([("БВ-9","Порівняння полів, відмінності підсвічено, вибір значення для кожного поля."),("БВ-23","Об'єднання записується в журнал аудиту й може бути скасоване.")])),
 section("05","05-hiring-card","Карта найму кандидата","Єдина картка: вимоги вакансії, оцінки HR і керівника, записи співбесід, review AI, рішення керівника, історія.", s5,
   side([("БВ-18","Вимоги, етапи, оцінки, коментарі, результати співбесід, рішення керівника, статуси."),("БВ-12","Запис інтерв'ю (лише зі згодою) і нотатки йдуть агенту, який формує review.","ai"),("БВ-13","Оцінка soft skills і корпоративних компетенцій як окремий стовпець AI.","ai"),("БВ-23","Вкладка «Історія» — усі дії з кандидатом.")])),
 section("06","06-scheduling","Планування співбесіди","Система бачить календарі учасників і пропонує слоти, де вільні всі. Кандидат отримує лист з вибором слоту.", s6,
   side([("БВ-14","Перевірка зайнятості керівника, рекрутера, HRBP; вибір слоту кандидатом; Outlook / Google Calendar."),("—","Teams — після доступу від адміністратора M365; до того Google Meet або зустріч з календаря.")])),
 section("07","07-templates","Шаблони повідомлень","Для кожного етапу є шаблон листа кандидату й керівнику зі змінними. Шаблон знає свій тригер і канали.", s7,
   side([("БВ-15","Усі листи кандидату з ТЗ, з позначкою авто/вручну."),("БВ-16","Листи керівнику: направлення, перевірки, погодження оферу."),("БВ-17","Змінні підставляються автоматично; канали — email, Telegram, у застосунку (ADR-0009).")])),
 section("08","08-analytics","Аналітика рекрутингу","Готові звіти без ручного зведення. Відфільтрувати можна за підрозділом, рекрутером, періодом; вивантажити — в Excel.", s8,
   side([("БВ-19","Кількість кандидатів, релевантні, джерела й ефективність, конверсія, тривалість етапів, статуси."),("БВ-20","Ті самі звіти для керівника обмежено його підрозділом (кабінет керівника)."),("БВ-24","Окремий блок вакансій понад 60 / 90 днів.")])),
]
qs = [("Хто погоджує заявку на підбір і чи маршрут різний для різних посад?","У прототипі маршрут: керівник → HRBP → фінанси → директор напряму → рекрутер."),
      ("Які SLA на кожному етапі воронки?","У прототипі взято орієнтовні значення 1–5 днів."),
      ("Чи дозволено записувати інтерв'ю й хто збирає згоду кандидата?","У прототипі запис вмикається тільки з позначкою згоди."),
      ("Чи є корпоративні акаунти з API у Work.ua, LinkedIn, Latifundist?","Без API публікація буде напівручною: система готує текст, рекрутер публікує й вносить посилання."),
      ("Хто затверджує цей BRD від відділу рекрутингу?","")]
html = page("Прототип · Рекрутинг і ATS","HRM · ініціатива 2026-12-recruiting-ats · прототип",
 "Рекрутинг і ATS: від заявки на підбір до оферу",
 'Прототип до <a href="../../brd.md">BRD</a>. Вісім екранів показують, як рекрутер, керівник і HRBP працюють з вакансією. Дані вигадані. Візуальна мова — HRM AgriChain.',
 [("Що затвердити","Склад екранів і полів відповідає ТЗ відділу рекрутингу."),("Що не затверджуємо","Кольори, тексти кнопок і точне розміщення — це дизайн, він зміниться."),("Як читати","Справа від кожного екрана — які вимоги BRD (БВ-n) він закриває.")],
 secs, qs, "Прототип не є технічним рішенням. Дані 1С, календарів і джоб-бордів показано так, ніби інтеграції вже є; до доступу працюють імпорт файлів і ручне введення (ADR-0008).")
out = sys.argv[1]
open(out,"w").write(html)
print(len(html))

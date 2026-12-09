import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *
def hb(l,v,w,c="var(--acc)"): return f'<div class="hbar"><span>{l}</span><div class="bar"><i style="width:{w}%;background:{c}"></i></div><b class="mono">{v}</b></div>'
PNAV=[("grp","Психологічна служба"),("home","Головна",""),("heart","Консультації","14"),("user","Кандидати","3"),("users","Сеанси БСТ",""),("grad","Тренінги",""),("cal","Календар",""),("book","Бібліотека",""),("chart","Звіти",""),("eye","Журнал доступу","")]
s1 = browser("/psych", "Головна", f'''
<div class="ph"><h3>Психологічна служба · Головна</h3><span class="sub">Наталія Гордієнко · психолог</span><span class="sp"></span><span class="chip">{ic("lock","i s")}конфіденційний розділ</span><span class="btn p">{ic("plus","i s")}Консультація</span></div>
<div class="grid4"><div class="kpi"><small>Консультацій, грудень</small><b>46</b><em>унікальних клієнтів 31</em></div><div class="kpi"><small>Повторні звернення</small><b>15</b></div><div class="kpi"><small>Психодіагностик кандидатів</small><b>12</b></div><div class="kpi"><small>Сеансів БСТ / тренінгів</small><b>8 / 2</b></div></div>
<div class="grid2" style="margin-top:12px"><div class="card" style="margin:0"><h4>Сьогодні</h4><div class="list">
<div><span class="mono sm">10:00</span> Консультація · працівник · онлайн<span class="r chip">первинна</span></div>
<div><span class="mono sm">12:00</span> Психодіагностика · кандидат V-2026-118<span class="r chip acc">кандидат</span></div>
<div><span class="mono sm">15:00</span> БСТ · груповий · 6 з 8 місць<span class="r chip">БСТ</span></div></div></div>
<div class="card" style="margin:0"><h4>Тематики звернень</h4>{hb("Стрес і тривога","34%",34)}{hb("Адаптація після служби","22%",22)}{hb("Сімейні питання","18%",18)}{hb("Вигорання","14%",14)}{hb("Інше","12%",12,"var(--mute-2)")}</div></div>
''', nav=PNAV)
s2 = browser("/psych/consultations/K-0412", "Консультації", f'''
<div class="crumbs">Консультації / K-0412</div>
<div class="ph"><h3>Картка консультації</h3><span class="chip">ветеран</span><span class="sp"></span><span class="btn">{ic("cal","i s")}Наступна зустріч</span><span class="btn p">Зберегти</span></div>
<div class="split"><div><div class="grid3">
<label class="field">Дата<div class="input mono">2026-12-09</div></label><label class="field">ПІБ<div class="input ro">Андрій Б.<span class="src">1С</span></div></label><label class="field">Підприємство / підрозділ<div class="input ro">Агро-Поділля · Ремонтна служба<span class="src">1С</span></div></label>
<label class="field">Посада<div class="input ro">Слюсар-ремонтник<span class="src">1С</span></div></label><label class="field">Формат<div class="input">Очно {ic("down","i s")}</div></label><label class="field">Тип<div class="input">Повторна {ic("down","i s")}</div></label>
<label class="field">Етап шляху ветерана<div class="input">Адаптація {ic("down","i s")}</div></label><label class="field">Тематика<div class="input">Повернення до роботи</div></label><label class="field">Тривалість<div class="input mono">50 хв</div></label></div>
<label class="field" style="margin-top:12px">Нотатки психолога<div class="input area" style="min-height:90px;color:var(--mute)">Текст нотаток бачить лише автор і уповноважені психологи.</div></label>
<label class="field" style="margin-top:12px">Медичні діагнози<div class="lock">{ic("lock","i s")}Поле приховане. Вноситься лише за наявності законних підстав і згоди.</div></label></div>
<div><div class="card" style="margin:0"><h4>{ic("shield","i s")}Хто бачить цю картку</h4><div class="list"><div>Наталія Гордієнко<span class="r chip ok">автор</span></div><div>Психологи служби (2)<span class="r chip">перегляд</span></div><div>Керівник, HR, рекрутер<span class="r chip bad">немає доступу</span></div><div>AI-агенти<span class="r chip bad">немає доступу</span></div></div></div>
<div class="card"><h4>{ic("eye","i s")}Журнал доступу</h4><div class="tl"><div><time>12-09 16:10</time>Н. Гордієнко · редагування</div><div><time>12-09 15:02</time>Н. Гордієнко · створення</div></div></div>
<div class="card"><h4>Історія клієнта</h4><div class="sm">3 консультації з 2026-10 · етап: демобілізація → нове працевлаштування → адаптація</div></div></div></div>
''', nav=PNAV)
s3 = browser("/psych/candidates/PD-118", "Кандидати", f'''
<div class="crumbs">Кандидати / Психодіагностика</div>
<div class="ph"><h3>Психодіагностика кандидата</h3><span class="sub">V-2026-118 · агроном ЗР · рекрутер Ганна Остапчук</span><span class="sp"></span><span class="btn p">Передати висновок</span></div>
<div class="grid2"><div class="card" style="margin:0"><h4>Висновок психолога</h4>
<div style="display:flex;gap:6px"><span class="btn sm">Рекомендовано</span><span class="btn sm p">Умовно рекомендовано</span><span class="btn sm">Не рекомендовано</span></div>
<label class="field" style="margin-top:10px">Коментар (бачить лише психолог)<div class="input area" style="color:var(--mute)">…</div></label>
<label class="field" style="margin-top:10px">Рекомендації для адаптації (бачить керівник)<div class="input area">Плавний вхід у сезонні навантаження, регулярні 1:1 з наставником перші 2 місяці.</div></label></div>
<div class="card" style="margin:0"><h4>Що побачать інші</h4><div class="msg"><div class="hd">Рекрутер і керівник у карті найму</div><b>Психолог:</b> <span class="chip warn">умовно рекомендовано</span><br><span class="sm">Рекомендації для адаптації: плавний вхід у сезонні навантаження…</span></div>
<div class="sm mute" style="margin-top:8px">Результати тестів, коментарі психолога й нотатки не передаються нікуди. Строк зберігання — 3 роки, потім знеособлення.</div></div></div>
''', nav=PNAV)
s4 = portal("/psych/book", f'''
<div class="ph"><h3>Записатися до психолога</h3><span class="sp"></span><span class="chip">{ic("lock","i s")}анонімно для керівника</span></div>
<div class="tabs"><span class="on">Індивідуальна консультація</span><span>Сеанс БСТ</span><span>Вебінари й зустрічі</span><span>Бібліотека</span></div>
<div class="grid3"><label class="field">Психолог<div class="input">Наталія Гордієнко {ic("down","i s")}</div></label><label class="field">Формат<div class="input">Онлайн {ic("down","i s")}</div></label><label class="field">Дата<div class="input mono">2026-12-12</div></label></div>
<div style="display:flex;gap:8px;margin-top:12px;flex-wrap:wrap"><span class="btn sm">09:00</span><span class="btn sm p">11:00</span><span class="btn sm">13:00</span><span class="btn sm">16:00</span></div>
<div class="card" style="margin-top:14px"><h4>Найближчі сеанси БСТ</h4><div class="list"><div>2026-12-15 · 15:00 · груповий · онлайн<span class="r chip ok">3 місця</span><span class="btn sm">Записатися</span></div><div>2026-12-18 · 10:00 · груповий · очно, Вінниця<span class="r chip">місць немає</span><span class="btn sm">Лист очікування</span></div></div></div>
<div style="display:flex;justify-content:space-between;align-items:center;margin-top:14px"><span class="sm mute">Підтвердження й нагадування за 1 день і за 2 години — email або Telegram.</span><span class="btn p">Підтвердити запис</span></div>
''', title="Talent OS · кабінет працівника")
s5 = browser("/psych/reports", "Звіти", f'''
<div class="ph"><h3>Звіти психологічної служби</h3><span class="sp"></span><span class="btn">Період: 2026-Q4 {ic("down","i s")}</span><span class="btn">{ic("download","i s")}Експорт</span></div>
<div class="tabs"><span class="on">Консультації</span><span>Психодіагностика кандидатів</span><span>Співбесіди кандидатів</span><span>Сеанси БСТ</span><span>Тренінги</span></div>
<table class="tbl"><tr><th>Підприємство</th><th>Працівники</th><th>Ветерани</th><th>Первинні / повторні</th><th>Очно / онлайн / телефон</th></tr>
<tr><td>Агро-Полтава</td><td class="mono">41</td><td class="mono">12</td><td class="mono">30 / 23</td><td class="mono">22 / 25 / 6</td></tr><tr><td>Агро-Поділля</td><td class="mono">28</td><td class="mono">9</td><td class="mono">21 / 16</td><td class="mono">15 / 18 / 4</td></tr><tr><td>Елеватори</td><td class="mono">12</td><td class="mono">3</td><td class="mono">10 / 5</td><td class="mono">4 / 9 / 2</td></tr></table>
<div class="warn-box" style="margin-top:12px">{ic("eye","i s")} Експорт записано в журнал доступу. Керівники й HR отримують тільки агреговані звіти без ПІБ; групи менше 5 осіб не показуються.</div>
''', nav=PNAV)
secs=[
 section("01","01-home","Головна психолога","Окремий конфіденційний розділ зі своєю навігацією. Статистика, розклад на сьогодні, тематики звернень.", s1,
   side([("БВ-1","Розділи: головна, консультації, кандидати, БСТ, тренінги, календар, бібліотека, звіти."),("БВ-10","Облік унікальних клієнтів і повторних звернень.")],"AI до даних психологічної служби не підключається: у модулі немає жодної AI-функції.")),
 section("02","02-consultation","Картка консультації","Дані працівника — з 1С, решту заповнює психолог. Видно, хто має доступ, і журнал переглядів.", s2,
   side([("БВ-2","Поля картки консультації з ТЗ."),("БВ-3","Етап шляху ветерана; діагнози лише за законними підставами."),("БВ-9","Доступ лише психологам, журнал переглядів і редагувань."),("БВ-10","ПІБ, посада, підрозділ з 1С або вручну.")])),
 section("03","03-candidate","Психодіагностика кандидата","Психолог ставить один із трьох висновків. Рекрутер і керівник бачать лише висновок і рекомендації для адаптації.", s3,
   side([("БВ-4","Картка психодіагностики/співбесіди з висновком."),("БВ-9","Деталі не виходять за межі служби; зберігання 3 роки.")])),
 section("04","04-booking","Запис працівника","Працівник записується сам: консультація, БСТ, вебінари. Керівник не бачить, хто записався.", s4,
   side([("БВ-13","Вибір психолога, формату, часу; підтвердження й нагадування."),("БВ-14","БСТ: лише вільні місця, лист очікування."),("БВ-15","Вебінари й групові зустрічі з реєстрацією та оцінкою."),("БВ-16","Бібліотека матеріалів."),("БВ-8","Нагадування за 1 день і 2 години; перенесення й скасування.")])),
 section("05","05-reports","Звіти","Пріоритетні звіти з ТЗ з фільтрами; експорт фіксується в журналі.", s5,
   side([("БВ-7","Фільтри за періодом, психологом, підприємством, категорією, форматом."),("БВ-12","П'ять пріоритетних звітів — вкладки."),("БВ-9","Агрегати для керівників, журнал експорту."),("БВ-5","Сеанси БСТ і тренінги — окремі вкладки й картки."),("БВ-6","Картка тренінгу з учасниками й зворотним зв'язком."),("БВ-11","Анкета після тренінгу 1–5.")])),
]
qs=[("Чи можна взагалі вносити медичні діагнози і на якій правовій підставі?","У прототипі поле приховане до рішення юриста."),("Мінімальний розмір групи в агрегованих звітах?","У прототипі 5 осіб."),("Чи бачить HR факт запису працівника до психолога?","У прототипі — ні."),("Хто затверджує цей BRD?","")]
html=page("Прототип · Психологічна підтримка","HRM · ініціатива 2026-12-psychological-support · прототип","Психологічна служба: консультації, кандидати, БСТ і тренінги",
 'Прототип до <a href="../../brd.md">BRD</a>. П\'ять екранів: робочий простір психолога, картки, запис працівника і звіти. Дані вигадані.',
 [("Що затвердити","Склад карток і звітів, правила доступу й видимості висновків."),("Що не затверджуємо","Медичні діагнози — після рішення юриста."),("Як читати","Знизу кожного екрана — вимоги BRD.")],
 secs,qs,"Реальні дані консультацій ніколи не потрапляють у репозиторій, прототипи чи AI-обробку.")
open(sys.argv[1],"w").write(html); print(len(html))

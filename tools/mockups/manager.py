import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *
def hb(l,v,w,c="var(--acc)"): return f'<div class="hbar"><span>{l}</span><div class="bar"><i style="width:{w}%;background:{c}"></i></div><b class="mono">{v}</b></div>'

s1 = browser("/manager", "Кабінет керівника", f'''
<div class="ph"><h3>Кабінет керівника · Полтавський кластер</h3><span class="sub">Олена Ткачук · 186 працівників</span><span class="sp"></span><span class="btn">На дату: 2026-12-10 {ic("down","i s")}</span>
<span class="btn p">{ic("plus","i s")}Дія {ic("down","i s")}</span></div>
<div class="grid4"><div class="kpi"><small>Укомплектованість</small><b>178 / 192</b><em class="bad">−14 · 92,7%</em></div><div class="kpi"><small>Відкриті вакансії</small><b>6</b><em>сер. закриття 31 дн</em></div><div class="kpi"><small>Плинність, 12 міс</small><b>15,4%</b><em>сер. стаж 4,8 р</em></div><div class="kpi"><small>eNPS</small><b>+18</b><em>+6 за пів року</em></div></div>
<div class="grid3" style="margin-top:12px">
<div class="card"><h4>Стан працівників</h4><div class="list"><div>Фактично працюють<span class="r mono b">158</span></div><div>Мобілізовані<span class="r mono">12</span></div><div>Ветерани<span class="r mono">5</span></div><div>Дублери<span class="r mono">4</span></div><div>Декрет<span class="r mono">6</span></div><div>Відпустка / лікарняний<span class="r mono">7 / 3</span></div><div>Середній вік · стаж на посаді<span class="r mono">41 · 3,2 р</span></div></div></div>
<div class="card"><h4>Вакансії</h4><table class="tbl"><tr><th>Посада</th><th>Етап</th><th>Відгуки / фінал</th></tr><tr><td>Агроном ЗР</td><td>Керівник</td><td class="mono">24 / 1</td></tr><tr><td>Механізатор ×3</td><td>Скринінг</td><td class="mono">11 / 0</td></tr><tr><td>Комірник</td><td>СБ</td><td class="mono">8 / 1</td></tr><tr><td>Інженер-енергетик</td><td>Офер</td><td class="mono">5 / 1</td></tr></table></div>
<div class="card"><h4>ФОП, млн ₴ · помісячно</h4>{hb("Вересень","1,04 / 1,02",98,"var(--ok)")}{hb("Жовтень","1,05 / 1,11",100,"var(--bad)")}{hb("Листопад","1,05 / 1,08",100,"var(--warn)")}<div class="sm mute">план / факт</div>
<h4 style="margin-top:12px">План заходів eNPS</h4><div class="list"><div><span class="dot ok"></span>Ремонт побутових кімнат<span class="r sm">виконано</span></div><div><span class="dot warn"></span>Графік змін на збиранні<span class="r sm">в роботі</span></div><div><span class="dot bad"></span>Перегляд нічних доплат<span class="r sm">прострочено</span></div></div></div></div>
''')

def node(n,p,v=False,ini=""):
    if v: return f'<div class="card" style="margin:0;padding:8px 10px;border-style:dashed;text-align:center"><div class="sm b" style="color:var(--warn)">Вакансія</div><div class="sm mute">{p}</div></div>'
    return f'<div class="card" style="margin:0;padding:8px 10px;text-align:center"><span class="av">{ini}</span><div class="sm b">{n}</div><div class="sm mute">{p}</div></div>'
s2 = browser("/manager/org", "Кабінет керівника", f'''
<div class="ph"><h3>Оргструктура і HR-ризики</h3><span class="sp"></span><span class="btn">{ic("search","i s")}Пошук</span></div>
<div class="split"><div>
<div style="display:flex;justify-content:center">{node("Олена Ткачук","Головний агроном кластера",ini="ОТ")}</div>
<div style="height:16px;border-left:1px solid var(--line-2);margin-left:50%"></div>
<div class="grid4">{node("Петро Іваненко","Агроном, Лубни",ini="ПІ")}{node("","Агроном ЗР",True)}{node("Ірина Гаврилюк","Агроном, Хорол",ini="ІГ")}{node("Олег Савенко","Інженер з механізації",ini="ОС")}</div>
<div class="grid4" style="margin-top:8px">{node("Тарас Мельник","Бригадир",ini="ТМ")}{node("Іван Литвин","Інженер (випроб.)",ini="ІЛ")}{node("","Механізатор ×3",True)}{node("Віра Кузьменко","Агроном-скаут",ini="ВК")}</div>
<div class="card" style="margin-top:14px"><h4>Адаптація новачків</h4><table class="tbl"><tr><th>Новачок</th><th>Наставник</th><th>План</th><th>Оцінка кер. / працівника</th><th>Психолог</th></tr>
<tr><td>Іван Литвин</td><td>Олег Савенко</td><td class="mono">7/11</td><td class="mono">4 / 5</td><td><span class="chip ok">рекомендовано</span></td></tr>
<tr><td>Тетяна Савчук</td><td>Петро Іваненко</td><td class="mono">—</td><td class="mono">—</td><td><span class="chip warn">умовно рекомендовано</span></td></tr></table>
<div class="sm mute" style="margin-top:6px">Звільнились за 3–6 міс: 2 з 19 (10,5%). Висновок психолога — лише статус, без деталей.</div></div></div>
<div><div class="card" style="margin:0"><h4>{ic("alert","i s")}HR-ризики</h4><div class="list">
<div><span class="dot bad"></span>Механізатори: недоукомплектування 4 міс поспіль</div><div><span class="dot warn"></span>Ремонтна бригада: ризик вигорання · 38 год понаднормових/міс, 11 невикористаних відпусток</div><div><span class="dot warn"></span>2 працівники нижче мінімуму діапазону</div><div><span class="dot ok"></span>Ризику масової плинності немає</div></div></div>
<div class="card"><h4>Наступники на ключові посади</h4><div class="list"><div>Головний агроном<span class="r chip ok">П. Іваненко · готовий</span></div><div>Інженер з механізації<span class="r chip warn">1–2 роки</span></div></div></div>
<div class="card"><h4>Дії керівника</h4><div style="display:flex;flex-wrap:wrap;gap:6px"><span class="btn sm">Нова вакансія</span><span class="btn sm">Переведення</span><span class="btn sm">Зміна зарплати</span><span class="btn sm">Премія</span><span class="btn sm">Звільнення</span><span class="btn sm">Навчання</span><span class="btn sm">Кадровий резерв</span><span class="btn sm">Наставник</span><span class="btn sm">Консультація HRBP</span></div></div></div></div>
''')

s3 = browser("/manager/calendar", "Кабінет керівника", f'''
<div class="ph"><h3>Календар задач і КРІ</h3><span class="sp"></span><span class="btn">{ic("plus","i s")}Зустріч</span></div>
<div class="grid2"><div class="card" style="margin:0"><h4>{ic("cal","i s")}Тиждень 15–19 грудня</h4><div class="list">
<div><span class="mono sm">Пн 10:00</span> 1:1 з Іваном Литвином · день 60<span class="r chip acc">нотатки</span></div>
<div><span class="mono sm">Вт 11:00</span> Інтерв'ю: Тетяна Савчук · агроном ЗР<span class="r chip">рекрутинг</span></div>
<div><span class="mono sm">Ср 09:00</span> Погодити переведення О. Мартинюка<span class="r chip warn">прострочено</span></div>
<div><span class="mono sm">Чт 14:00</span> Обговорення плану eNPS з HRBP<span class="r chip">HRBP</span></div>
<div><span class="mono sm">Пт 16:00</span> Оцінка КРІ за рік: 6 працівників<span class="r chip">КРІ</span></div></div></div>
<div class="card" style="margin:0"><h4>{ic("target","i s")}Річні КРІ за посадами</h4><table class="tbl"><tr><th>Посада</th><th>КРІ</th><th>Виконання</th></tr>
<tr><td>Агроном</td><td>Урожайність кукурудзи, т/га</td><td><div class="bar" style="width:120px"><i style="width:96%;background:var(--ok)"></i></div></td></tr>
<tr><td>Агроном ЗР</td><td>Втрати від шкідників, %</td><td><div class="bar" style="width:120px"><i style="width:78%;background:var(--warn)"></i></div></td></tr>
<tr><td>Інженер</td><td>Готовність техніки, %</td><td><div class="bar" style="width:120px"><i style="width:91%;background:var(--ok)"></i></div></td></tr></table>
<div class="sm mute" style="margin-top:6px">Джерело КРІ уточнюється (питання 2).</div></div></div>
''')

secs=[
 section("01","01-dashboard","Дашборд керівника","Головний екран кабінету: укомплектованість, вакансії, стан людей, плинність, eNPS, ФОП. Дані лише по своєму підрозділу.", s1,
   side([("БВ-1","Укомплектованість план/факт на дату."),("БВ-2","Відкриті вакансії з етапами й лічильниками."),("БВ-3","Стан працівників: мобілізовані, ветерани, дублери, декрет, відпустки, вік, стаж."),("БВ-4","Плинність і середній стаж; детально — у звіті з розрізами."),("БВ-5","eNPS і план заходів за світлофором, ФОП помісячно."),("БВ-10","Меню «Дія» — ініціювати кадрові процеси.")])),
 section("02","02-org","Оргструктура, адаптація і ризики","Дерево підпорядкування з вакансіями, адаптація новачків, HR-ризики, наступники й управлінські дії.", s2,
   side([("БВ-6","Оргструктура з фото, посадами й вакантними посадами."),("БВ-7","Ризики плинності, недоукомплектування, вигорання."),("БВ-8","Адаптація, висновок психолога (статус), наступники."),("БВ-9","Управлінські дії однією кнопкою.")],"Керівник бачить висновок психолога лише як статус «рекомендовано / умовно / не рекомендовано».")),
 section("03","03-calendar","Календар задач і КРІ","Зустрічі з нотатками, кадрові задачі й річні КРІ за посадами.", s3,
   side([("БВ-5","Календар задач із нотатками до зустрічей; річні КРІ за посадами.")])),
]
qs=[("Звідки брати eNPS: опитування в HRM чи зовнішній сервіс?",""),("Де ведуться КРІ зараз і хто їх оцінює?",""),("Чи бачить керівник рівень оплати кожного працівника чи лише агрегати?","У прототипі — агрегати і «нижче мінімуму діапазону»."),("Хто затверджує цей BRD?","")]
html=page("Прототип · Кабінет керівника","HRM · ініціатива 2026-12-manager-cabinet · прототип","Кабінет керівника і HRBP",
 'Прототип до <a href="../../brd.md">BRD</a>. Три екрани: дашборд, оргструктура з ризиками, календар і КРІ. Дані вигадані.',
 [("Що затвердити","Склад показників і дій керівника відповідає ТЗ кабінету керівника."),("Що не затверджуємо","Розміщення віджетів; керівник зможе їх налаштувати."),("Як читати","Знизу кожного екрана — вимоги BRD.")],
 secs,qs,"HRBP бачить той самий кабінет для всіх своїх підрозділів з перемикачем підрозділу.")
open(sys.argv[1],"w").write(html); print(len(html))

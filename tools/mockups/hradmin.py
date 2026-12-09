import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *
def hb(l,v,w,c="var(--acc)"): return f'<div class="hbar"><span>{l}</span><div class="bar"><i style="width:{w}%;background:{c}"></i></div><b class="mono">{v}</b></div>'

s1 = browser("/hr-events", "Кадрові події", f'''
<div class="ph"><h3>Кадрові події</h3><span class="sub">усі процеси, що змінюють дані в 1С</span><span class="sp"></span><span class="btn">{ic("plus","i s")}Переведення</span><span class="btn">{ic("plus","i s")}Зміна окладу</span></div>
<div class="grid4" style="margin-bottom:14px"><div class="kpi"><small>Незавершені процеси</small><b>27</b></div><div class="kpi"><small>Прострочені погодження</small><b style="color:var(--warn)">5</b></div><div class="kpi"><small>Бракує документів</small><b style="color:var(--bad)">3</b></div><div class="kpi"><small>Чекає передачі в 1С</small><b>4</b><em>ручний імпорт</em></div></div>
<div class="split"><table class="tbl"><tr><th>Подія</th><th>Працівник</th><th>Крок</th><th>Термін</th></tr>
<tr><td><span class="chip acc">Прийом</span></td><td>Тетяна Савчук</td><td>DocNet: підписання</td><td class="mono">12-18</td></tr>
<tr><td><span class="chip">Переведення</span></td><td>Олег Мартинюк</td><td>Погодження C&amp;B</td><td class="mono" style="color:var(--warn)">12-08</td></tr>
<tr style="background:var(--acc-2)"><td><span class="chip">Зміна окладу</span></td><td>Світлана Гриценко</td><td>Контроль бюджету</td><td class="mono">12-12</td></tr>
<tr><td><span class="chip warn">Звільнення</span></td><td>Василь Кучер</td><td>Обхідний лист</td><td class="mono">12-26</td></tr>
<tr><td><span class="chip">Переведення</span></td><td>Анна Яковенко</td><td>1С: наказ</td><td class="mono">12-15</td></tr></table>
<div><div class="card" style="margin:0"><h4>Зміна окладу · Світлана Гриценко</h4><div class="sm mute">Економіст · Фінанси · грейд 9</div>
<div class="hbar" style="grid-template-columns:90px 1fr auto"><span>Зараз</span><div class="bar"><i style="width:42%"></i></div><b class="mono">31 000</b></div>
<div class="hbar" style="grid-template-columns:90px 1fr auto"><span>Пропозиція</span><div class="bar"><i style="width:68%;background:var(--ok)"></i></div><b class="mono">36 000</b></div>
<div class="sm mute">Діапазон грейду 28 000 – 40 000 ₴</div>
<div class="list" style="margin-top:6px"><div>{ic("check","i s")} У межах діапазону<span class="r chip ok">OK</span></div><div>{ic("check","i s")} Бюджет ФОП підрозділу<span class="r chip ok">залишок 41 000</span></div></div>
<div class="steps" style="margin-top:8px;flex-wrap:wrap"><span class="d">Керівник</span><i></i><span class="c">C&amp;B</span><i></i><span>Фін. директор</span><i></i><span>1С</span></div></div></div></div>
''')

s2 = browser("/hr-events/control", "Кадрові події", f'''
<div class="ph"><h3>Строки і контроль даних</h3><span class="sp"></span><span class="chip ok">{ic("refresh","i s")}нічна перевірка 1С · 2026-12-10 03:00</span></div>
<div class="grid2"><div class="card" style="margin:0"><h4>{ic("clock","i s")}Закінчуються строки</h4><table class="tbl"><tr><th>Що</th><th>Працівник</th><th>Дата</th><th>За</th></tr>
<tr><td>Строковий договір</td><td>Ольга Пащенко</td><td class="mono">2026-12-17</td><td><span class="chip bad">7 дн</span></td></tr>
<tr><td>Випробувальний термін</td><td>Іван Литвин</td><td class="mono">2027-01-19</td><td><span class="chip">40 дн</span></td></tr>
<tr><td>Тимчасова доплата</td><td>Микола Руденко</td><td class="mono">2026-12-24</td><td><span class="chip warn">14 дн</span></td></tr>
<tr><td>Суміщення</td><td>Леся Коваль</td><td class="mono">2027-01-09</td><td><span class="chip warn">30 дн</span></td></tr>
<tr><td>Декретна відпустка</td><td>Марія Бондар</td><td class="mono">2027-01-09</td><td><span class="chip warn">30 дн</span></td></tr></table>
<div class="sm mute" style="margin-top:6px">Повідомлення кадровику і керівнику за 30, 14 і 7 днів.</div></div>
<div class="card" style="margin:0"><h4>{ic("alert","i s")}Помилки в даних 1С · 9</h4><div class="list">
<div>Працівник без керівника<span class="r mono">2</span><span class="chip">задача: Л. Мороз</span></div>
<div>Немає окладу<span class="r mono">1</span><span class="chip">задача: C&amp;B</span></div>
<div>FTE &gt; 1<span class="r mono">1</span><span class="chip">задача: Л. Мороз</span></div>
<div>Закінчена бронь, статус не змінено<span class="r mono">2</span><span class="chip">задача: військовий облік</span></div>
<div>Немає дати прийому<span class="r mono">1</span><span class="chip">задача: Л. Мороз</span></div>
<div>Вихід з декрету / демобілізація без події<span class="r mono">2</span><span class="chip">задача: кадровик</span></div></div></div></div>
''')

s3 = browser("/military", "Військовий облік", f'''
<div class="ph"><h3>Військовий облік і бронювання</h3><span class="sub">доступ: військово-обліковий стіл, HR-директор</span><span class="sp"></span><span class="btn">{ic("download","i s")}Звіт для ТЦК</span></div>
<div class="grid4" style="margin-bottom:14px"><div class="kpi"><small>Військовозобов'язаних</small><b>1 846</b></div><div class="kpi"><small>Заброньовано</small><b>1 102</b><em>60%</em></div><div class="kpi"><small>Бронь закінчується ≤ 60 дн</small><b style="color:var(--warn)">38</b></div><div class="kpi"><small>Мобілізовані / демобілізовані</small><b>214 / 19</b></div></div>
<table class="tbl"><tr><th>Працівник</th><th>Підрозділ</th><th>Бронь до</th><th>Залишилось</th><th>Ланцюжок повідомлень</th><th>Стан</th></tr>
<tr><td>Сергій Остапенко</td><td>Логістика</td><td class="mono">2026-12-17</td><td><span class="chip bad">7 дн</span></td><td class="sm">кадровик ✓ · повтор ✓ · керівник ✓ · відповідальний ✓</td><td><span class="chip warn">подання в роботі</span></td></tr>
<tr><td>Андрій Зінченко</td><td>Агровиробництво</td><td class="mono">2026-12-24</td><td><span class="chip warn">14 дн</span></td><td class="sm">кадровик ✓ · повтор ✓ · керівник ✓</td><td><span class="chip">документи зібрано</span></td></tr>
<tr><td>Дмитро Левченко</td><td>Елеватор</td><td class="mono">2027-01-09</td><td><span class="chip warn">30 дн</span></td><td class="sm">кадровик ✓ · повтор ✓</td><td><span class="chip">задача кадровику</span></td></tr>
<tr><td>Віталій Гончар</td><td>Ремонтна служба</td><td class="mono">2027-02-08</td><td><span class="chip">60 дн</span></td><td class="sm">кадровик ✓</td><td><span class="chip">задача кадровику</span></td></tr></table>
<div class="card" style="margin-top:14px"><h4>Зміни за тиждень</h4><div class="list"><div>{ic("login","i s")} Новоприйняті військовозобов'язані<span class="r mono">6</span></div><div>{ic("logout","i s")} Звільнені<span class="r mono">3</span></div><div>{ic("flag","i s")} Мобілізовані<span class="r mono">2</span></div><div>{ic("medal","i s")} Демобілізовані · повернулись<span class="r mono">1</span></div><div>{ic("pen","i s")} Змінено облікові дані<span class="r mono">4</span></div></div></div>
''')

s4 = browser("/payroll/2026-11", "Звіти", f'''
<div class="ph"><h3>Контроль ФОП і чисельності · листопад 2026</h3><span class="sp"></span><span class="btn">Сегмент: Агровиробництво {ic("down","i s")}</span><span class="btn ai">{ic("spark","i s")}Аналіз AI</span></div>
<div class="grid4" style="margin-bottom:14px"><div class="kpi"><small>ФОП бюджет</small><b>48,2 млн</b></div><div class="kpi"><small>ФОП факт</small><b>49,6 млн</b><em class="bad">+2,9%</em></div><div class="kpi"><small>Чисельність план / факт</small><b>2 410 / 2 356</b></div><div class="kpi"><small>FTE</small><b>2 331,5</b></div></div>
<div class="split"><table class="tbl"><tr><th>Підрозділ</th><th>Бюджет</th><th>Факт</th><th>Відхилення</th></tr>
<tr><td>Полтавський кластер</td><td class="mono">12,4</td><td class="mono">13,1</td><td class="mono" style="color:var(--bad)">+5,6%</td></tr>
<tr><td>Хмельницький кластер</td><td class="mono">10,8</td><td class="mono">10,6</td><td class="mono" style="color:var(--ok)">−1,9%</td></tr>
<tr><td>Ремонтна служба</td><td class="mono">6,1</td><td class="mono">6,5</td><td class="mono" style="color:var(--bad)">+6,6%</td></tr>
<tr><td>Логістика</td><td class="mono">8,9</td><td class="mono">8,7</td><td class="mono" style="color:var(--ok)">−2,2%</td></tr>
<tr><td>Елеватори</td><td class="mono">10,0</td><td class="mono">10,7</td><td class="mono" style="color:var(--bad)">+7,0%</td></tr></table>
<div class="ai-box"><h4>{ic("spark")}Що пояснює перевищення</h4><ul style="margin-left:16px;font-size:13px;display:flex;flex-direction:column;gap:4px">
<li>Незаплановані премії за збирання врожаю: <b>+0,9 млн</b> (Полтавський кластер, Елеватори).</li><li>Доплати за суміщення на вакансіях механізаторів: <b>+0,3 млн</b>.</li>
<li>14 підвищень окладу поза планом.</li><li>Компенсовано: 23 вакансії й 41 мобілізований без виплат.</li></ul>
<div class="note">Агент отримує лише агреговані суми без ПІБ. Звіт перевіряє C&amp;B перед розсилкою.</div></div></div>
<div class="card" style="margin-top:14px"><h4>{ic("mail","i s")}«Ваша загальна винагорода» · щорічний лист працівнику</h4><div class="grid4"><div class="kpi"><small>Зарплата</small><b>372 000</b></div><div class="kpi"><small>Премії</small><b>48 000</b></div><div class="kpi"><small>ДМС</small><b>18 500</b></div><div class="kpi"><small>Навчання й пільги</small><b>12 300</b></div></div><div class="sm mute" style="margin-top:6px">Розсилка раз на рік, у січні; попередній перегляд для кожного працівника.</div></div>
''')

s5 = browser("/reports/hr-metrics", "Звіти", f'''
<div class="ph"><h3>HR-метрики</h3><span class="sub">2026 · усі підприємства</span><span class="sp"></span><span class="btn">Розріз: підрозділ {ic("down","i s")}</span><span class="btn">Період: рік {ic("down","i s")}</span></div>
<div class="grid4"><div class="kpi"><small>Чисельність / FTE</small><b>5 812</b><em>5 744 FTE</em></div><div class="kpi"><small>Укомплектованість</small><b>94,3%</b><em>зайняті / затверджені</em></div><div class="kpi"><small>Плинність, рік</small><b>17,8%</b><em class="bad">добр. 12,1 · недобр. 5,7</em></div><div class="kpi"><small>Рання плинність (до 90 дн)</small><b style="color:var(--warn)">6,2%</b><em class="bad">поріг 5%</em></div></div>
<div class="grid3" style="margin-top:12px">
<div class="card"><h4>Причини звільнення</h4>{hb("Заробітна плата","34%",34)}{hb("Мобілізація","21%",21)}{hb("Переїзд","14%",14)}{hb("Умови праці","11%",11)}{hb("Керівник","8%",8)}{hb("Інше","12%",12,"var(--mute-2)")}</div>
<div class="card"><h4>Середня зарплата · агроном</h4>{hb("Мін","24 000",48)}{hb("Медіана","31 500",63)}{hb("Середня","32 200",64)}{hb("Макс","48 000",96)}<div class="sm mute">3 працівники нижче мінімуму діапазону</div></div>
<div class="card"><h4>{ic("bell","i s")}Алерти</h4><div class="list">
<div><span class="dot bad"></span>Укомплектованість «Механізатори» 81% &lt; 85%</div><div><span class="dot warn"></span>2 вакансії відкриті &gt; 60 днів</div><div><span class="dot warn"></span>Плинність «Елеватори» на 6% вища за середню</div><div><span class="dot warn"></span>ФОП «Ремонтна служба» вище бюджету</div><div><span class="dot bad"></span>7 броней закінчуються ≤ 7 днів</div></div></div></div>
<div class="sm mute" style="margin-top:10px">Ще в розрізах: планова й фактична чисельність, відсутності, військовий облік, мобілізовані й ветерани. Формули показуються під іконкою «i» біля кожної метрики.</div>
''')

secs=[
 section("01","01-events","Кадрові події і контроль бюджету","Прийом, переведення, зміна окладу й звільнення — процеси з кроками, виконавцями й термінами. Зміна окладу автоматично перевіряє діапазон грейду і бюджет.", s1,
   side([("БВ-1","Прийом — див. прототип онбордингу."),("БВ-2","Переведення з перевіркою вакансії й штатного розкладу."),("БВ-3","Зміна окладу: контроль діапазону й бюджету, маршрут погодження."),("БВ-4","Звільнення — див. прототип офбордингу."),("БВ-6","Плитки якості: незавершені, прострочені, без документів.")])),
 section("02","02-control","Строки і нічна перевірка даних 1С","Список строків, що закінчуються, і помилок у даних 1С. На кожну помилку створюється задача відповідальному.", s2,
   side([("БВ-5","Повідомлення за 30/14/7 днів про строкові договори, випробувальний, доплати, суміщення, декрет."),("БВ-11","Нічна перевірка 1С і задачі за типами помилок.")],"До доступу до 1С перевірка працює по останньому імпортованому вивантаженню.")),
 section("03","03-military","Військовий облік","Щоденна перевірка строків бронювання з ланцюжком повідомлень 60/30/14/7 днів і журнал змін.", s3,
   side([("БВ-7","Ланцюжок: 60 — задача кадровику, 30 — повтор, 14 — керівнику, 7 — відповідальному."),("БВ-8","Контроль броні, статусу, змін даних, прийнятих, звільнених, мобілізованих, демобілізованих.")],"Дані військового обліку бачать лише ролі військово-облікового столу й HR-директора.")),
 section("04","04-payroll","Контроль ФОП і загальна винагорода","Щомісячне порівняння бюджету з фактом по підрозділах і пояснення відхилень від AI.", s4,
   side([("БВ-9","Бюджет vs факт, причини перевищень, звіти за сегментом і підрозділом.","ai"),("БВ-10","Щорічний лист «Ваша загальна винагорода».")])),
 section("05","05-metrics","HR-метрики й алерти","Метрики з ТЗ з розрізами й формулами, алерти на пороги.", s5,
   side([("БВ-12","Чисельність, FTE, укомплектованість, плинність, причини, зарплати, ФОП, відсутності, військовий облік."),("БВ-13","Формули укомплектованості й плинності — як у ТЗ."),("БВ-14","Алерти на пороги з ТЗ.")])),
]
qs=[("Хто відповідальний за кожен тип помилки в даних 1С?","У прототипі задачі йдуть кадровику, C&B і військово-обліковому столу."),
    ("Які пороги для ранньої плинності й критичних функцій?","У прототипі рання плинність 5%, укомплектованість 85%."),
    ("Чи можна передавати агенту ФОП-дані без ПІБ, агреговано?","Так зроблено в прототипі."),
    ("Хто затверджує цей BRD від HR-адміністрування?","")]
html=page("Прототип · Кадрові події та HR-аналітика","HRM · ініціатива 2026-12-hr-admin-automation · прототип","Кадрові події, військовий облік, контроль ФОП і HR-метрики",
 'Прототип до <a href="../../brd.md">BRD</a>. П\'ять екранів для кадрової служби, військово-облікового столу, C&amp;B і HR-директора. Дані вигадані.',
 [("Що затвердити","Перелік подій, строків, перевірок і метрик відповідає пропозиціям з автоматизації."),("Що не затверджуємо","Точні формули й пороги — після відповідей на питання нижче."),("Як читати","Знизу кожного екрана — вимоги BRD, які він закриває.")],
 secs,qs,"Усі цифри вигадані. Дані ФОП і військового обліку в реальній системі доступні лише за ролями.")
open(sys.argv[1],"w").write(html); print(len(html))

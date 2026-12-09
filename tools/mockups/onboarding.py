import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *

def stage(t, st, sub=""):
    c={"d":"ok","c":"acc","w":"warn","n":""}[st]; icn={"d":"check","c":"clock","w":"alert","n":"chev"}[st]
    return f'<div class="card" style="padding:10px 12px;margin:0"><div class="sm b" style="display:flex;gap:6px;align-items:center"><span class="chip {c}" style="padding:0 5px">{ic(icn,"i s")}</span>{t}</div><div class="sm mute" style="margin-top:4px">{sub}</div></div>'
s1 = browser("/hiring/H-2026-077", "Прийом і адаптація", f'''
<div class="crumbs">Прийом і адаптація / H-2026-077</div>
<div class="ph"><span class="av" style="width:40px;height:40px;font-size:14px">ТС</span><div><h3>Прийом: Тетяна Савчук</h3><div class="sub">Агроном із захисту рослин · вихід 2026-12-22 · наставник Петро Іваненко</div></div><span class="sp"></span><span class="chip acc">крок 5 з 8</span></div>
<div style="display:grid;grid-template-columns:repeat(4,1fr);gap:10px">
{stage("1. Кандидат погоджений","d","офер прийнято 12-10")}{stage("2. Дані й документи","d","анкета, 4 документи")}{stage("3. Перевірка кадровиком","d","Л. Мороз · 12-11")}{stage("4. 1С: фізособа, наказ","d","файл імпорту · 12-12")}
{stage("5. DocNet: підписання","c","чекає підпису кандидата")}{stage("6. ІТ-доступи","w","2 з 5 заявок · SLA до 12-19")}{stage("7. Посадова інструкція","n","після DocNet")}{stage("8. План адаптації","n","старт 12-22")}
</div>
<div class="grid2" style="margin-top:14px">
<div class="msg"><div class="hd">{ic("mail","i s")}Кандидату · надіслано 2026-12-10 · email + Telegram</div>
<b>Ласкаво просимо до команди!</b><br>Перший робочий день: <b>понеділок, 22 грудня, 08:30</b><br>Адреса: Полтава, вул. …, офіс кластера, 2 поверх<br>
Візьміть: паспорт або ID-картку, ІПН, військово-обліковий документ, диплом.<br>Вас зустріне: Петро Іваненко, наставник.</div>
<div class="card" style="margin:0"><h4>{ic("bell","i s")}Нагадування керівнику</h4><div class="list">
<div><span class="check on">{ic("check","i s")}</span>Робоче місце в офісі кластера<span class="r sm mute">12-15</span></div>
<div><span class="check on">{ic("check","i s")}</span>Ноутбук і телефон<span class="r sm mute">12-17</span></div>
<div><span class="check"></span>Доступ до 1С: Агро та планшет скаута<span class="r chip warn">прострочено</span></div>
<div><span class="check"></span>Призначити наставника<span class="r chip ok">готово</span></div></div></div></div>
''')

def acc(r, cols):
    return "<tr><td>"+r+"</td>"+"".join(f'<td style="text-align:center">{ "<span class=\"check on\">"+ic("check","i s")+"</span>" if c=="1" else ("<span class=\"chip\">за заявкою</span>" if c=="?" else "<span class=\"mute\">—</span>")}</td>' for c in cols)+"</tr>"
s2 = browser("/settings/access-matrix", "Прийом і адаптація", f'''
<div class="crumbs">Прийом і адаптація / Матриця доступів</div>
<div class="ph"><h3>Матриця доступів за посадами</h3><span class="sub">шаблон, який керівник може змінити для конкретного новачка</span><span class="sp"></span><span class="btn">{ic("plus","i s")}Посада</span></div>
<table class="tbl"><tr><th>Ресурс</th><th style="text-align:center">Агроном</th><th style="text-align:center">Механізатор</th><th style="text-align:center">Бухгалтер</th><th style="text-align:center">Менеджер з продажу</th><th>Виконавець</th></tr>
{acc("Обліковий запис і пошта","1111").replace("</tr>","<td>ІТ</td></tr>")}
{acc("Ноутбук","10?1").replace("</tr>","<td>ІТ</td></tr>")}
{acc("Планшет скаута","1000").replace("</tr>","<td>ІТ</td></tr>")}
{acc("1С: Агро","1?00").replace("</tr>","<td>ІТ</td></tr>")}
{acc("1С: Бухгалтерія","0010").replace("</tr>","<td>ІТ</td></tr>")}
{acc("CRM","0001").replace("</tr>","<td>ІТ</td></tr>")}
{acc("Спецодяг і ЗІЗ","1100").replace("</tr>","<td>АГВ</td></tr>")}
{acc("Пропуск на підприємство","1111").replace("</tr>","<td>Охорона</td></tr>")}</table>
<div class="card" style="margin-top:14px"><h4>Заявки по новачку H-2026-077</h4><div class="list">
<div>{ic("user","i s")} Обліковий запис і пошта<span class="r chip ok">виконано</span></div>
<div>{ic("brief","i s")} Ноутбук<span class="r chip ok">виконано</span></div>
<div>{ic("brief","i s")} Планшет скаута<span class="r chip acc">в роботі · ІТ</span></div>
<div>{ic("lock","i s")} 1С: Агро<span class="r chip warn">чекає погодження керівника</span></div>
<div>{ic("shield","i s")} Пропуск<span class="r chip acc">в роботі · охорона</span></div></div></div>
''')

def pt(d, t, st):
    cl={"d":"ok","c":"ai","n":""}[st]
    return f'<div class="{cl}"><time>{d}</time>{t}</div>'
s3 = browser("/employees/E-5512/probation", "Кабінет керівника", f'''
<div class="crumbs">Кабінет керівника / Новачки / Іван Литвин</div>
<div class="ph"><span class="av" style="width:40px;height:40px;font-size:14px">ІЛ</span><div><h3>Іван Литвин · випробувальний термін</h3><div class="sub">Інженер з механізації · вийшов 2026-10-20 · закінчення 2027-01-19 · наставник Олег Савенко</div></div><span class="sp"></span>
<span class="btn">Продовжити</span><span class="btn">Завершити достроково</span><span class="btn p">{ic("check","i s")}Пройшов</span></div>
<div class="grid4"><div class="kpi"><small>День</small><b>51 / 90</b></div><div class="kpi"><small>План адаптації</small><b>7 / 11</b><em>задач виконано</em></div><div class="kpi"><small>Навчання</small><b>3 / 4</b><em class="bad">1 курс прострочено</em></div><div class="kpi"><small>Готовність до самостійної роботи</small><b>4 / 5</b><em>оцінка керівника</em></div></div>
<div class="split" style="margin-top:14px"><div>
<div class="card"><h4>Контрольні точки</h4>
<div style="display:grid;grid-template-columns:repeat(5,1fr);gap:8px;font-size:12px">
<div class="card" style="margin:0;padding:8px 10px"><b>День 1</b><div class="mute">Знайомство, welcome-пакет</div><span class="chip ok">{ic("check","i s")}</span></div>
<div class="card" style="margin:0;padding:8px 10px"><b>День 3</b><div class="mute">Зустріч з наставником</div><span class="chip ok">{ic("check","i s")}</span></div>
<div class="card" style="margin:0;padding:8px 10px"><b>День 7</b><div class="mute">Анкета працівника</div><span class="chip ok">{ic("check","i s")}</span></div>
<div class="card" style="margin:0;padding:8px 10px"><b>День 30</b><div class="mute">Feedback керівника і працівника</div><span class="chip ok">{ic("check","i s")}</span></div>
<div class="card" style="margin:0;padding:8px 10px;border-color:var(--acc)"><b>День 90</b><div class="mute">Підсумкова оцінка</div><span class="chip acc">2027-01-19</span></div></div></div>
<div class="card"><h4>Feedback за 30 днів</h4><table class="tbl"><tr><th>Питання</th><th>Керівник</th><th>Працівник</th></tr>
<tr><td>Розуміння обов'язків</td><td class="mono">4/5</td><td class="mono">5/5</td></tr><tr><td>Якість роботи</td><td class="mono">4/5</td><td class="mono">—</td></tr><tr><td>Підтримка наставника</td><td class="mono">—</td><td class="mono">5/5</td></tr><tr><td>Чи все зрозуміло з інструментами</td><td class="mono">—</td><td class="mono">3/5</td></tr></table></div>
</div><div>
<div class="card"><h4>Історія</h4><div class="tl">{pt("01-12","Анкета 30 днів заповнена","d")}{pt("27-10","Анкета 7 днів через Telegram-бот","d")}{pt("23-10","Зустріч з наставником","d")}{pt("20-10","Перший день, welcome-лист","d")}</div></div>
<div class="card"><h4>Навчання адаптації</h4><div class="list"><div>Охорона праці<span class="r chip ok">пройдено</span></div><div>Корпоративні стандарти<span class="r chip ok">пройдено</span></div><div>Техніка John Deere: діагностика<span class="r chip bad">прострочено</span></div><div>Без ПК? <span class="r sm mute">паперовий варіант</span></div></div></div></div></div>
''')

s4 = browser("/offboarding/O-2026-041", "Звільнення", f'''
<div class="crumbs">Звільнення / O-2026-041</div>
<div class="ph"><span class="av" style="width:40px;height:40px;font-size:14px">ВК</span><div><h3>Звільнення: Василь Кучер</h3><div class="sub">Водій-експедитор · за власним бажанням · останній день 2026-12-26</div></div><span class="sp"></span><span class="chip warn">обхідний лист 4 / 6</span></div>
<div class="steps" style="margin-bottom:14px;flex-wrap:wrap"><span class="d">{ic("check","i s")}Заява</span><i></i><span class="d">{ic("check","i s")}Керівник</span><i></i><span class="d">{ic("check","i s")}Кадровик</span><i></i><span class="d">{ic("check","i s")}Наказ</span><i></i><span class="c">Обхідний лист</span><i></i><span>Розрахунок</span><i></i><span>Архів</span></div>
<div class="grid2"><div class="card" style="margin:0"><h4>Обхідний лист</h4><div class="list">
<div>{ic("lock","i s")} ІТ: вимкнути акаунти й доступи<span class="r chip ok">виконано</span></div>
<div>{ic("brief","i s")} МВО: повернення ТМЦ (телефон, спецодяг)<span class="r chip ok">виконано</span></div>
<div>{ic("brief","i s")} Транспорт: здати авто АІ 1234 ВК<span class="r chip warn">до 12-24</span></div>
<div>{ic("file","i s")} Документи й пропуск<span class="r chip ok">виконано</span></div>
<div>{ic("msg","i s")} Exit interview<span class="r chip ok">2026-12-19</span></div>
<div>{ic("doc","i s")} Розрахунок (бухгалтерія)<span class="r chip">після обхідного</span></div></div></div>
<div><div class="card" style="margin:0"><h4>Причина і повторний найм</h4><div class="grid2">
<label class="field">Причина звільнення<div class="input">Заробітна плата {ic("down","i s")}</div></label><label class="field">Повторний найм<div class="input"><span class="chip ok">Так</span></div></label></div>
<label class="field" style="margin-top:8px">Коментар керівника<div class="input area">Сумлінний працівник, рекомендую розглянути на вакансію механізатора.</div></label></div>
<div class="card"><h4>Exit interview</h4><div class="sm">Анкета працівника <span class="chip ok">заповнена</span> · анкета керівника <span class="chip ok">заповнена</span></div>
<div class="sm mute" style="margin-top:6px">Документи йдуть в особову справу, дані — у кадрову систему (1С).</div></div></div></div>
''')

secs=[
 section("01","01-hiring-process","Процес прийому","Від погодженого кандидата до першого робочого дня одним процесом. Кожен крок має виконавця й термін; кандидат і керівник отримують листи автоматично.", s1,
   side([("БВ-1","Welcome-лист з датою, адресою, документами й контактом наставника."),("БВ-2","Нагадування керівнику про робоче місце, техніку, доступи."),("БВ-11","Вісім кроків від кандидата до адаптації; подія погоджується один раз.")],"Поки немає доступу до 1С і DocNet, кроки 4 і 5 підтверджуються вручну кнопкою «Виконано» з вкладенням.")),
 section("02","02-access","Матриця доступів і заявки","Для кожної посади є шаблон доступів, техніки й програм. З нього автоматично створюються заявки виконавцям.", s2,
   side([("БВ-3","Матриця доступів і шаблони за посадами; керівник може змінити набір для новачка.")])),
 section("03","03-probation","Випробувальний термін","Контрольні точки 1/3/7/30/90 днів, форми feedback, навчання адаптації і рішення за підсумком.", s3,
   side([("БВ-4","Нагадування й зустрічі в точках 1/3/7/30/90."),("БВ-5","Події: пройшов, продовжити, завершити достроково."),("БВ-6","Форми: план, feedback керівника, feedback працівника, підсумкова оцінка."),("БВ-7","Курси адаптації і паперовий варіант для працівників без ПК."),("БВ-13","Керівник бачить план, наставника, оцінки й готовність.")])),
 section("04","04-offboarding","Звільнення та обхідний лист","Заява → керівник → кадровик → наказ → обхідний лист → розрахунок. Exit interview і причина звільнення фіксуються.", s4,
   side([("БВ-8","Exit interview, анкети працівника й керівника."),("БВ-9","Причина й повторний найм з коментарем."),("БВ-10","Документи — в особову справу, дані — в 1С."),("БВ-12","Маршрут звільнення з обхідним листом.")])),
]
qs=[("Які контрольні точки й форми однакові для всіх, а які залежать від посади?","У прототипі один набір 1/3/7/30/90."),
    ("Хто виконує заявки на техніку й спецодяг (ІТ, АГВ, МВО) і які в них SLA?",""),
    ("Чи можна для працівників без ПК використовувати Telegram-бот для анкет?","Бот потребує погодження ІТ/СБ; запасний варіант — папір і введення кадровиком."),
    ("Хто затверджує цей BRD від HR?","")]
html=page("Прототип · Прийом, адаптація, звільнення","HRM · ініціатива 2026-12-onboarding-offboarding · прототип","Онбординг, випробувальний термін і офбординг",
 'Прототип до <a href="../../brd.md">BRD</a>. Чотири екрани: процес прийому, доступи, випробувальний термін і звільнення. Дані вигадані.',
 [("Що затвердити","Кроки прийому й звільнення, контрольні точки адаптації, склад обхідного листа."),("Що не затверджуємо","Конкретні ресурси в матриці доступів — їх заповнить ІТ."),("Як читати","Знизу кожного екрана — вимоги BRD, які він закриває.")],
 secs,qs,"Інтеграції з 1С і DocNet показано як готові; до доступу кроки підтверджуються вручну (ADR-0008).")
open(sys.argv[1],"w").write(html); print(len(html))

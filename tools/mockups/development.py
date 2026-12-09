import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *
def hb(l,v,w,c="var(--acc)"): return f'<div class="hbar"><span>{l}</span><div class="bar"><i style="width:{w}%;background:{c}"></i></div><b class="mono">{v}</b></div>'
def course(t,meta,st,prog=None):
    p=f'<div class="bar" style="margin-top:6px"><i style="width:{prog}%"></i></div>' if prog is not None else ''
    return f'<div class="card" style="margin:0"><div class="sm b">{t}</div><div class="sm mute">{meta}</div>{p}<div style="margin-top:6px">{st}</div></div>'
s1 = browser("/me/learning", "Розвиток", f'''
<div class="ph"><h3>Моє навчання</h3><span class="sub">Іван Литвин · інженер з механізації</span><span class="sp"></span><span class="chip">{ic("tg","i s")}нагадування в Telegram увімкнено</span></div>
<div class="sm b" style="margin-bottom:8px">Призначено (обов'язкове)</div>
<div class="grid3">{course("Охорона праці для інженерно-технічних","openLMS · 4 год · до 2026-12-20",'<span class="chip ok">пройдено</span>',100)}{course("Техніка John Deere: діагностика","openLMS · 6 год · до 2026-12-05",'<span class="chip bad">прострочено</span>',40)}{course("Корпоративні стандарти","openLMS · 1 год",'<span class="chip ok">пройдено</span>',100)}</div>
<div class="sm b" style="margin:14px 0 8px">Рекомендовано</div>
<div class="grid3">{course("Точне землеробство: основи","професійний · для вашої посади",'<span class="btn sm">Записатися</span>')}{course("Ефективні наради","Soft Skills · 2 год",'<span class="btn sm">Записатися</span>')}{course("Майстерність наставника","для наставників",'<span class="chip">після 6 міс у компанії</span>')}</div>
<div class="sm b" style="margin:14px 0 8px">Наступний захід</div>
<div class="card" style="margin:0;display:flex;align-items:center;gap:12px">{ic("video")}<div><b class="sm">Вебінар «Сезонне ТО комбайнів»</b><div class="sm mute">2026-12-16 · 14:00 · онлайн · Teams · закрита група «Механізація»</div></div><span class="sp" style="flex:1"></span><span class="chip ok">ви зареєстровані</span><span class="btn sm">{ic("cal","i s")}В календар</span></div>
''')
s2 = browser("/development/rules", "Розвиток", f'''
<div class="ph"><h3>Правила автопризначення і заходи</h3><span class="sp"></span><span class="btn">{ic("plus","i s")}Правило</span></div>
<div class="grid2"><div class="card" style="margin:0"><h4>Правила</h4><table class="tbl"><tr><th>Коли</th><th>Що призначити</th><th>Строк</th></tr>
<tr><td>Прийом</td><td>Курси адаптації за посадою</td><td class="mono">30 дн</td></tr><tr><td>Переведення</td><td>Профільні курси нової посади</td><td class="mono">60 дн</td></tr>
<tr><td>Включення в кадровий резерв</td><td>Програма наступників</td><td class="mono">12 міс</td></tr><tr><td>Призначення наставником</td><td>«Майстерність наставника»</td><td class="mono">30 дн</td></tr></table>
<h4 style="margin-top:12px">{ic("bell","i s")}Нагадування</h4><div class="list"><div>Призначено курс<span class="r chip">одразу</span></div><div>Старт вебінару<span class="r chip">за 1 день</span></div><div>До завершення курсу<span class="r chip">за 7 днів</span></div></div></div>
<div class="card" style="margin:0"><h4>Захід: «Лідерство для бригадирів» · 2026-12-04</h4><div class="grid3"><div class="kpi"><small>Записані</small><b>24</b></div><div class="kpi"><small>Присутні</small><b>19</b></div><div class="kpi"><small>Рейтинг</small><b>4,6</b><em>15 оцінок</em></div></div>
<table class="tbl" style="margin-top:8px"><tr><th>Учасник</th><th>Присутність</th><th>Оцінка</th></tr><tr><td>Тарас Мельник</td><td><span class="chip ok">був</span></td><td class="mono">5</td></tr><tr><td>Роман Бойчук</td><td><span class="chip bad">не прийшов</span></td><td>—</td></tr><tr><td>Юрій Клименко</td><td><span class="chip ok">був</span></td><td class="mono">4</td></tr></table></div></div>
''')
s3 = browser("/development/dashboard", "Розвиток", f'''
<div class="ph"><h3>Розвиток персоналу · дашборд</h3><span class="sub">2026 · усі підприємства</span><span class="sp"></span><span class="btn">{ic("download","i s")}Звіт про навчання</span></div>
<div class="grid4"><div class="kpi"><small>У навчанні</small><b>68%</b><em>3 950 працівників</em></div><div class="kpi"><small>Завершення курсів</small><b>81%</b></div><div class="kpi"><small>Резервісти / наставники</small><b>142 / 87</b></div><div class="kpi"><small>Навчальні години на працівника</small><b>14,2</b><em>+3,1 до 2025</em></div></div>
<div class="grid2" style="margin-top:12px"><div class="card" style="margin:0"><h4>Напрями навчання, год</h4>{hb("Hard Skills","31 200",100)}{hb("Soft Skills","12 400",40)}{hb("Охорона праці","18 900",61)}{hb("Екологія","2 100",7)}{hb("Якість","4 300",14)}</div>
<div class="card" style="margin:0"><h4>Наступники на ключові посади</h4><table class="tbl"><tr><th>Посада</th><th>Наступник</th><th>Наставник</th><th>ІПР</th><th>Готовність</th></tr>
<tr><td>Головний агроном, Полтава</td><td>Петро Іваненко</td><td>О. Ткачук</td><td class="mono">8/10</td><td><span class="chip ok">готовий</span></td></tr>
<tr><td>Начальник елеватора</td><td>Ігор Соловей</td><td>М. Дорош</td><td class="mono">4/9</td><td><span class="chip warn">через рік</span></td></tr>
<tr><td>Головний інженер</td><td>—</td><td>—</td><td>—</td><td><span class="chip bad">немає</span></td></tr></table></div></div>
''')
secs=[
 section("01","01-my-learning","Моє навчання (працівник)","Працівник бачить свої обов'язкові й рекомендовані курси, статус і найближчі заходи. Курси живуть в openLMS, HRM показує і нагадує.", s1,
   side([("БВ-1","Програми, курси, статус, майбутні вебінари."),("БВ-2","Групи «Призначено», «Рекомендовано», «Наступний захід»."),("БВ-5","Нагадування в Telegram і email.")],"Мобільного застосунку немає: на телефон — лише Telegram-бот, якщо його погодять.")),
 section("02","02-rules","Автопризначення і заходи","Правила призначення курсів за кадровими подіями і облік присутності на заходах.", s2,
   side([("БВ-4","Правила: прийом, переведення, резерв, наставник."),("БВ-3","Записані, присутні, не прийшли, рейтинг."),("БВ-5","Нагадування: призначено, за 1 день, за 7 днів.")])),
 section("03","03-dashboard","Дашборд розвитку і наступники","Залученість, години, напрями й наступники на ключові посади.", s3,
   side([("БВ-6","Залученість, розвиток, ефективність."),("БВ-7","Звіт про навчання з напрямами."),("БВ-8","Наступники, наставники, ІПР, готовність.")])),
]
qs=[("Яке API у openLMS: чи можна читати статуси курсів і призначати курси?",""),("Хто веде кадровий резерв і оціночні сесії?",""),("Хто затверджує цей BRD?","")]
html=page("Прототип · Розвиток персоналу","HRM · ініціатива 2026-12-people-development · прототип","Розвиток персоналу, навчання і кадровий резерв",
 'Прототип до <a href="../../brd.md">BRD</a>. Три екрани: навчання працівника, правила й заходи, дашборд розвитку. Дані вигадані.',
 [("Що затвердити","Групи курсів, правила призначення й показники дашборда."),("Що не затверджуємо","Як саме курси тягнуться з openLMS — після доступу до API."),("Як читати","Знизу кожного екрана — вимоги BRD.")],
 secs,qs,"Курси й проходження зберігаються в openLMS; HRM показує їх і призначає за правилами.")
open(sys.argv[1],"w").write(html); print(len(html))

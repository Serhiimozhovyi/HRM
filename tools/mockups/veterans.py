import sys; sys.path.insert(0,__import__('os').path.dirname(__file__))
from base import *
s1 = browser("/veterans/agent", "Ветерани", f'''
<div class="ph"><h3>Ветеранський агент · на погодження</h3><span class="sub">запуск щодня о 07:00</span><span class="sp"></span><span class="chip ok">{ic("refresh","i s")}останній запуск 2026-12-10 07:00 · 9 джерел</span></div>
<div class="tabs"><span class="on">На погодження · 4</span><span>Опубліковано</span><span>Відхилено</span><span>Джерела</span></div>
<div class="split"><div>
<div class="card" style="margin:0;border-color:var(--ai-3)"><h4>{ic("spark")}<span style="color:var(--ai)">Чернетка допису</span><span class="chip">для ветеранів</span><span class="chip ai">цінність: висока</span></h4>
<div class="sm" style="display:flex;flex-direction:column;gap:6px">
<div><b>Що сталося:</b> Уряд спростив отримання статусу УБД через Дію.</div>
<div><b>Для кого:</b> демобілізовані, які ще не мають статусу.</div>
<div><b>Що можна отримати:</b> статус УБД і пов'язані пільги без візиту до комісії.</div>
<div><b>Що зробити:</b> подати заяву в застосунку, додати військовий квиток.</div>
<div><b>Строки:</b> діє з 2026-12-15.</div>
<div><b>Джерело:</b> <span class="mono" style="color:var(--acc)">mva.gov.ua/…</span></div></div>
<div style="display:flex;gap:6px;margin-top:12px;align-items:center"><span class="sm mute">Канал:</span><span class="chip acc">{ic("tg","i s")}Telegram-канал ветеранів</span><span class="sp" style="flex:1"></span><span class="btn sm">{ic("pen","i s")}Редагувати</span><span class="btn sm">Відхилити</span><span class="btn sm p">{ic("check","i s")}Погодити і опублікувати</span></div></div>
<div class="card"><h4><span style="color:var(--ai)">{ic("spark","i s")}Чернетка</span><span class="chip">для тих, хто служить</span><span class="chip ai">цінність: середня</span></h4><div class="sm">Фонд ветеранів відкрив новий конкурс грантів на власну справу…</div>
<div style="display:flex;gap:6px;margin-top:8px"><span class="chip acc">{ic("tg","i s")}Telegram</span><span class="chip acc">{ic("mail","i s")}Email</span><span class="chip">WhatsApp · після доступу</span></div></div></div>
<div><div class="card" style="margin:0"><h4>Відбір агента сьогодні</h4><div class="list"><div>Переглянуто матеріалів<span class="r mono">57</span></div><div>Нових<span class="r mono">11</span></div><div>Практична цінність<span class="r mono">4</span></div><div>Дублікати / новини без дії<span class="r mono">7</span></div></div></div>
<div class="card"><h4>Категорії</h4><div style="display:flex;flex-wrap:wrap;gap:6px"><span class="chip">законодавство</span><span class="chip">держпослуги</span><span class="chip">пільги й виплати</span><span class="chip">юридична допомога</span><span class="chip">лікування й реабілітація</span><span class="chip">психологічна підтримка</span><span class="chip">працевлаштування</span><span class="chip">гранти</span></div></div>
<div class="lock" style="margin-top:12px">{ic("lock","i s")}Жоден допис не публікується без погодження відповідального працівника.</div></div></div>
''')
src=[("mva.gov.ua","сайт","ok"),("veteranpro.gov.ua","сайт","ok"),("veteranfund.com.ua","сайт","ok"),("nszu.gov.ua","сайт","ok"),("moz.gov.ua","сайт","ok"),("legal100.org.ua","сайт","ok"),("pryncyp.org","сайт","ok"),("facebook.com/veteranfundua","Facebook","warn"),("facebook.com/mva.gov.ua","Facebook","warn")]
rows="".join(f'<tr><td class="mono">{a}</td><td>{b}</td><td><span class="chip {c}">{"OK" if c=="ok" else "без входу частина постів недоступна"}</span></td><td class="mono">07:00</td></tr>' for a,b,c in src)
s2 = browser("/veterans/agent/sources", "Ветерани", f'''
<div class="ph"><h3>Джерела агента</h3><span class="sp"></span><span class="btn">{ic("plus","i s")}Джерело</span></div>
<table class="tbl"><tr><th>Джерело</th><th>Тип</th><th>Стан</th><th>Перевірка</th></tr>{rows}</table>
<div class="sm mute" style="margin-top:8px">Агент працює через хуки під обліковим записом власника процесу (ADR-0007). Результат — чернетки в черзі погодження.</div>
''')
secs=[
 section("01","01-queue","Черга погодження","Агент щодня перевіряє джерела, відбирає корисне і пише короткий допис за шаблоном. Відповідальний працівник погоджує, редагує або відхиляє.", s1,
   side([("БВ-2","Окремо для тих, хто служить, і для ветеранів."),("БВ-3","Оцінка практичної цінності за категоріями.","ai"),("БВ-4","Стисла адаптація, не копія.","ai"),("БВ-5","Шаблон: що сталося / для кого / що отримати / що зробити / строки / джерело."),("БВ-6","Канали: Telegram для ветеранів; для тих, хто служить, — мультиканально (ADR-0009)."),("БВ-7","Публікація лише після погодження.")])),
 section("02","02-sources","Джерела","Перелік джерел з ТЗ і стан їх опрацювання.", s2,
   side([("БВ-1","Сайти й сторінки Facebook з ТЗ.")],"Facebook без входу віддає не всі пости; можливо, знадобиться ручне додавання посилань.")),
]
qs=[("Хто відповідальний за погодження дописів?",""),("Який Telegram-канал або бот використовуємо і хто його адмініструє?","Потребує погодження ІТ/СБ."),("Хто затверджує цей BRD?","")]
html=page("Прототип · Ветеранський AI-агент","HRM · ініціатива 2026-12-veterans-agent · прототип","Ветеранський AI-агент: корисні новини з погодженням",
 'Прототип до <a href="../../brd.md">BRD</a>. Два екрани: черга погодження і джерела. Тексти вигадані.',
 [("Що затвердити","Формат допису, категорії, канали і обов'язкове погодження."),("Що не затверджуємо","Конкретний розклад запуску агента."),("Як читати","Знизу кожного екрана — вимоги BRD.")],
 secs,qs,"Приклади дописів вигадані й не є юридичною інформацією.")
open(sys.argv[1],"w").write(html); print(len(html))

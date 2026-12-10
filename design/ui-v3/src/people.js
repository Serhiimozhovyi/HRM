/* ---------- Персонал і команда ---------- */
const MGR_CASES = ['А-14', 'А-15', 'А-13'];
const caseOk = c => c && (role === 'hr' || (role === 'manager' && MGR_CASES.includes(c.id)));
const caseCount = id => { const all = TASKS[id].flatMap(g => g[1]); return [all.filter(t => t[0]).length, all.length]; };
const caseStage = c => c.day < 0 ? ['До виходу', ''] : c.day <= 7 ? ['Перший тиждень', 'acc'] : ['Випробувальний', 'info'];
const lateTasks = id => TASKS[id].flatMap(g => g[1]).filter(t => !t[0] && t[4] && dayDiff(new Date(2026, +t[4].split('.')[1] - 1 + (+t[4].split('.')[1] < 6 ? 12 : 0), +t[4].split('.')[0])) < 0).length;
const prog = (a, b) => `<div class="gl"><div class="progress ${a === b ? 'ok' : ''}" style="width:90px" role="progressbar" aria-valuenow="${a}" aria-valuemax="${b}" aria-label="Виконано ${a} з ${b}"><i style="width:${Math.round(a / b * 100)}%"></i></div><span class="mono">${a}/${b}</span></div>`;

/* Прийом і адаптація */
genList({ name: 'onboarding', roles: ['hr', 'manager'], crumbs: () => role === 'hr' ? 'Персонал|Прийом і адаптація' : 'Моя команда|Новачки', title: 'Прийом і адаптація', desc: 'Новачки від оффера до кінця випробувального терміну. Рядок відкриває кейс.',
  views: [['act', 'Активні', () => true], ['week', 'Вихід цього тижня', c => c.day < 0 && c.day > -8], ['late', 'Є прострочені задачі', c => lateTasks(c.id) > 0]],
  rows: () => CASES.filter(caseOk), id: c => c.id, search: c => c.who + ' ' + c.pos + ' ' + c.id, link: c => href('case', c.id),
  cols: [['Новачок', c => who(c.who, `${c.pos} · <span class="mono">${c.id}</span>`)], ['Підрозділ', c => c.dep, 'lo2'], ['Етап', c => { const s = caseStage(c); return `<div class="cell2">${bd(s[0], s[1])}${lateTasks(c.id) ? `<small class="over">прострочених задач: ${lateTasks(c.id)}</small>` : ''}</div>`; }],
    ['Прогрес', c => prog(...caseCount(c.id))], ['Наставник', c => c.mentor, 'lo'], ['Вихід', c => mo(c.start)], ['Кінець випроб.', c => mo(c.end), 'lo2']] });

ROUTES.case = { roles: ['hr', 'manager'], parent: 'onboarding', crumbs: id => `${role === 'hr' ? 'Персонал|Прийом і адаптація' : 'Моя команда|Новачки'}|${CASES.find(c => c.id === id).who}`,
  render: id => caseOk(CASES.find(c => c.id === id)) ? '<section class="page" id="casePage"></section>' : null,
  bind: id => {
    const c = CASES.find(x => x.id === id);
    const draw = () => { const [a, b] = caseCount(id); const s = caseStage(c);
      $('#casePage').innerHTML = `<div class="hero">${av(c.who, 'lg')}<div><h1>${c.who}</h1><div class="meta">${bd(s[0], s[1])}<span>${c.pos} · ${c.dep} · ${c.day < 0 ? `вихід через ${-c.day} дн` : `день ${c.day} з 90`} · <span class="mono">${c.id}</span></span></div></div><span class="sp"></span><button class="btn" type="button" data-demo="Додати задачу">${ic('plus')}Задача</button></div>
      <div class="two"><div>
        <div class="card" style="margin-bottom:20px"><div class="gl" style="font-size:13px"><b style="font-weight:600" id="caseCnt">Виконано ${a} з ${b} задач</b><span style="flex:1"></span>${lateTasks(id) ? bd(`прострочено: ${lateTasks(id)}`, 'bad') : ''}</div><div class="progress ${a === b ? 'ok' : ''}" style="margin-top:8px" aria-hidden="true"><i style="width:${Math.round(a / b * 100)}%"></i></div></div>
        ${TASKS[id].map(([g, ts], gi) => `<div class="tasks"><header>${g}<span class="n">${ts.filter(t => t[0]).length} з ${ts.length}</span>${ts.every(t => t[0]) ? '<span class="sp"></span>' + bd('завершено', 'ok') : ''}</header>
          ${ts.map((t, ti) => `<div class="task ${t[0] ? 'done' : ''}"><input type="checkbox" id="t${gi}-${ti}" data-t="${gi}-${ti}" ${t[0] ? 'checked' : ''}><label class="t" for="t${gi}-${ti}"><b>${t[1]}</b>${t[2] ? `<small>${t[2]}</small>` : ''}</label><span class="as">${av(t[3], 'xs')}${t[3]}</span>${t[4] ? `<span class="due mono">${t[4]}</span>` : ''}</div>`).join('')}</div>`).join('')}
      </div><aside><div class="card"><h3>Деталі</h3>${props([['Вихід', c.start, 1], ['Кінець випроб.', c.end, 1], ['Керівник', 'Олег Савчук'], ['Наставник', c.mentor]])}</div>
        <div class="card"><h3>Самопочуття новачка<span class="sp"></span><span class="mute" style="font-weight:400">опитування дня 7</span></h3><p class="sub">Зрозумілість задач 4 з 5 · Підтримка наставника 5 з 5</p></div></aside></div>`;
      $$('#casePage [data-t]').forEach(cb => cb.onchange = () => { const [gi, ti] = cb.dataset.t.split('-').map(Number); const t = TASKS[id][gi][1][ti]; t[0] = cb.checked ? 1 : 0; const keep = cb.dataset.t; draw(); $(`#casePage [data-t="${keep}"]`).focus();
        say(`${t[1]}: ${t[0] ? 'виконано' : 'не виконано'}. Виконано ${caseCount(id)[0]} з ${caseCount(id)[1]}`);
        api(500).catch(() => { t[0] = t[0] ? 0 : 1; draw(); toast(`Не вдалося зберегти «${t[1]}». Позначку повернуто.`, 'alert'); }); });
    };
    draw();
  } };

/* Шаблони адаптації */
const TPL = [['ТП-1', 'Офісний працівник', 'Бухгалтерія, HR, юристи', 12, '90 днів', 41, '02.12.2026'], ['ТП-2', 'Механізатор', 'Виробничі підрозділи', 14, '90 днів', 67, '20.11.2026'], ['ТП-3', 'Агроном', 'Агровідділи', 15, '90 днів', 23, '11.11.2026'], ['ТП-4', 'Водій', 'Транспортний відділ', 10, '60 днів', 38, '03.10.2026'], ['ТП-5', 'Керівник підрозділу', 'Керівники', 18, '120 днів', 7, '15.09.2026'], ['ТП-6', 'Сезонний працівник', 'Архів', 6, '30 днів', 112, '01.03.2025']];
genList({ name: 'templates', roles: ['hr'], crumbs: 'Персонал|Шаблони адаптації', title: 'Шаблони адаптації', desc: 'Набори задач, з яких створюються кейси новачків', primary: ['Новий шаблон', () => toast('Демо: редактор шаблону', 'info')],
  views: [['all', 'Усі', () => true], ['act', 'Активні', t => t[0] !== 'ТП-6'], ['arch', 'Архів', t => t[0] === 'ТП-6']], rows: () => TPL, id: t => t[0], search: t => t[1] + ' ' + t[2],
  cols: [['Шаблон', t => two(t[1], `<span class="mono">${t[0]}</span>`)], ['Для кого', t => t[2]], ['Задач', t => t[3], 'num'], ['Тривалість', t => t[4]], ['Використано', t => t[5], 'num lo2'], ['Оновлено', t => mo(t[6]), 'lo2']],
  peek: { body: t => `<div class="rec-head"><div><h2 id="dTitle">${t[1]}</h2><div class="meta"><span class="sub">${t[2]} · ${t[3]} задач · ${t[4]}</span></div></div></div><section class="sect"><h3>Задачі за етапами</h3><div class="tasks" style="margin:0">${[['До виходу', 'Документи, обліковий запис, робоче місце', 4], ['Перший день', 'Знайомство, інструктажі', 3], ['Перший тиждень', 'Навчання, доступи', 3], ['Випробувальний термін', 'Цілі, зустрічі 30/60/90', 2]].map(([a, b, n]) => `<div class="task"><span class="t"><b>${a}</b><small>${b}</small></span><span class="mono">${n}</span></div>`).join('')}</div></section>`,
    foot: () => `<button class="btn" type="button" data-demo="Копіювати шаблон">Копіювати</button><span class="sp"></span><button class="btn primary" type="button" data-demo="Редагувати шаблон">Редагувати</button>` } });

/* Звільнення */
const OFF = [['В-31', 'Петро Сидоренко', 'Інженер-енергетик', 'Гадяч', 'Власне бажання', 3, 6, ['заплановано 18.12', 'info'], '20.12.2026'], ['В-30', 'Андрій Мельник', 'Механізатор', 'Лубни', 'Закінчення договору', 6, 6, ['проведено', 'ok'], '15.12.2026'], ['В-29', 'Ірина Бондар', 'Обліковець', 'Полтава Центр', 'Переїзд', 1, 6, ['не призначено', ''], '31.12.2026']];
genList({ name: 'offboarding', roles: ['hr'], crumbs: 'Персонал|Звільнення', title: 'Звільнення', desc: "Кейси виходу: обхідний лист, передача справ, exit-інтерв'ю", primary: ['Новий кейс', () => toast('Демо: створення кейсу звільнення', 'info')],
  views: [['act', 'Активні', () => true], ['week', 'Останній день цього тижня', o => dayDiff(parseD(o[8])) <= 7]], rows: () => OFF, id: o => o[0], search: o => o[1] + ' ' + o[2],
  cols: [['Працівник', o => who(o[1], `${o[2]} · <span class="mono">${o[0]}</span>`)], ['Підрозділ', o => o[3], 'lo2'], ['Причина', o => o[4]], ['Обхідний лист', o => prog(o[5], o[6])], ["Exit-інтерв'ю", o => bd(o[7][0], o[7][1])], ['Останній день', o => dueCell(o[8])]],
  peek: { body: o => `<div class="rec-head">${av(o[1], 'lg')}<div><h2 id="dTitle">${o[1]}</h2><div class="meta"><span class="sub">${o[2]} · останній день ${o[8]}</span></div></div></div><section class="sect"><h3>Обхідний лист</h3><div class="tasks" style="margin:0">${['Передача справ', 'Повернення техніки', 'Закриття доступів', 'Розрахунок', 'Повернення пропуска', "Exit-інтерв'ю"].map((t, i) => `<div class="task ${i < o[5] ? 'done' : ''}"><span class="t"><b>${t}</b>${t === 'Закриття доступів' ? '<small>ІТ · автоматично наступного дня після виходу</small>' : ''}</span>${bd(i < o[5] ? 'готово' : 'очікує', i < o[5] ? 'ok' : '')}</div>`).join('')}</div></section>`,
    foot: () => `<button class="btn" type="button" data-demo="Нагадати виконавцям">Нагадати виконавцям</button><span class="sp"></span>` } });

/* Кадрові події */
const EVT = [['КП-1', 'Кінець строкового договору', 'Продовжити або оформити звільнення', 'Петро Олійник', 'Кременчук', 'Оксана Кадрова', '08.12.2026'], ['КП-2', 'Кінець випробувального терміну', 'Рішення керівника', 'Сергій Ткаченко', 'Миргород', 'Оксана Кадрова', '12.12.2026'], ['КП-3', 'Періодичний медогляд', 'Направлення видано', 'Василь Кравченко', 'Миргород', 'Наталія Шевчук', '16.12.2026'], ['КП-4', 'Закінчення посвідчення тракториста', 'Потрібна копія нового', 'Андрій Мельник', 'Лубни', 'Наталія Шевчук', '24.12.2026'], ['КП-5', 'Повернення з декретної відпустки', 'Підтвердити дату виходу', 'Олена Коваль', 'Полтава Центр', 'Оксана Кадрова', '04.01.2027'], ['КП-6', 'Залишок відпустки понад 28 дн', 'Запланувати з керівником', 'Максим Лисенко', 'Гадяч', 'Оксана Кадрова', '09.01.2027']];
const evDone = new Set();
const hrc = genList({ name: 'hrcontrol', roles: ['hr'], crumbs: 'Персонал|Кадрові події', title: 'Кадрові події і строки', desc: 'Строки, які не можна пропустити: договори, випробувальні, медогляди, документи',
  views: [['30', 'Найближчі 30 днів', e => !evDone.has(e[0])], ['late', 'Прострочені', e => !evDone.has(e[0]) && parseD(e[6]) < TODAY], ['week', 'Цей тиждень', e => !evDone.has(e[0]) && dayDiff(parseD(e[6])) <= 7], ['done', 'Виконані', e => evDone.has(e[0])]],
  rows: () => EVT, id: e => e[0], search: e => e[1] + ' ' + e[3],
  cols: [['Подія', e => two(e[1], e[2])], ['Працівник', e => e[3]], ['Підрозділ', e => e[4], 'lo2'], ['Відповідальний', e => e[5], 'lo'], ['Строк', e => dueCell(e[6])]],
  peek: { body: e => `<div class="rec-head"><div><h2 id="dTitle">${e[1]}</h2><div class="meta"><span class="sub">${e[3]} · ${e[4]}</span></div></div></div>${props([['Строк', dueCell(e[6])], ['Відповідальний', e[5]], ['Що зробити', e[2]]])}`,
    foot: e => evDone.has(e[0]) ? '<span class="sp"></span><span class="sub">Виконано</span>' : `<button class="btn" type="button" data-demo="Перенести строк">Перенести строк</button><span class="sp"></span><button class="btn primary" type="button" id="evDone">Позначити виконаним</button>`,
    bind: e => { const b = $('#evDone'); if (b) b.onclick = () => { evDone.add(e[0]); hrc.refresh(); const n = hrc.rows()[0]; n ? openPeek(hrc.ctx(), n[0]) : closePeek(); toast(`Виконано: ${e[1]} · ${e[3]}`, 'check', 'Скасувати', () => { evDone.delete(e[0]); hrc.refresh(); }); }; } } });

/* Заявки керівників до HR */
const HRQ = [{ id: 'ЗК-14', t: 'Відпустка 23.12–06.01', sub: '14 календарних днів', k: 'Відпустка', p: 'Олена Ярова', au: 'Олег Савчук', st: ['На погодженні', 'warn'], d: '09.12.2026' },
  { id: 'ЗК-13', t: 'Переведення на посаду старшого агронома', sub: 'З 01.01.2027', k: 'Переведення', p: 'Тарас Мирошник', au: 'Олег Савчук', st: ['У роботі в HR', 'acc'], d: '05.12.2026' },
  { id: 'ЗК-12', t: 'Зміна графіка на 4/3', sub: 'На період посівної', k: 'Умови праці', p: 'Максим Лисенко', au: 'Андрій Мельник', st: ['Виконано', 'ok'], d: '01.12.2026' },
  { id: 'ЗК-11', t: 'Довідка з місця роботи', sub: 'Для банку', k: 'Довідка', p: 'Ірина Бондар', au: 'Наталія Шевчук', st: ['Виконано', 'ok'], d: '28.11.2026' },
  { id: 'ЗК-10', t: 'Заявка з обмеженим доступом', sub: 'Тип і зміст бачить лише HR', k: 'Обмежена', p: null, au: 'Олег Савчук', st: ['На розгляді', 'warn'], d: '20.11.2026', restricted: true }];
const hrq = genList({ name: 'hrrequests', roles: ['hr', 'manager'], crumbs: () => role === 'hr' ? 'Персонал|Заявки керівників' : 'Заявки до HR', title: 'Заявки до HR', desc: 'Запити керівників: відпустки, переведення, зміни умов, довідки', primary: ['Нова заявка', () => toast('Демо: форма заявки до HR', 'info')],
  views: [['all', 'Усі', () => true], ['work', 'У роботі', r => /роботі|погодженні|розгляді/.test(r.st[0])], ['ret', 'Повернуті', r => r.st[0] === 'Повернуто автору'], ['done', 'Закриті', r => r.st[0] === 'Виконано']],
  rows: () => role === 'hr' ? HRQ : HRQ.filter(r => r.au === 'Олег Савчук'), id: r => r.id, search: r => r.t + ' ' + (r.p || '') + ' ' + r.id,
  cols: [['Заявка', r => two(r.restricted && role !== 'hr' ? `${ic('lock', 'mute')} Заявка з обмеженим доступом` : r.t, `${r.sub} · <span class="mono">${r.id}</span>`)], ['Тип', r => bd(r.k, 'plain')], ['Працівник', r => r.p || '<span class="mute">приховано</span>'], ['Автор', r => r.au, 'lo2'], ['Статус', r => bd(r.st[0], r.st[1])], ['Створено', r => mo(r.d), 'lo2']],
  peek: { body: r => `<div class="rec-head"><div><h2 id="dTitle">${r.t}</h2><div class="meta">${bd(r.st[0], r.st[1])}<span class="sub mono">${r.id}</span></div></div></div>${props([['Тип', r.k], ['Працівник', r.p || '<span class="mute">приховано</span>'], ['Автор', r.au], ['Створено', r.d, 1]])}
      ${r.cmt ? `<div class="banner warn" style="margin-top:16px">${ic('msg')}<span><b>Повернуто автору:</b> ${esc(r.cmt)}</span></div>` : ''}<section class="sect"><h3>Хід заявки</h3>${tl([['plus', 'Заявку створено', `${r.au} · ${r.d}`]])}</section>`,
    foot: r => role === 'hr' && /погодженні|розгляді|роботі/.test(r.st[0]) ? `<button class="btn" type="button" id="hqBack">Повернути автору</button><span class="sp"></span><button class="btn primary" type="button" id="hqTake">Взяти в роботу</button>` : '<span class="sp"></span>',
    bind: r => { const back = $('#hqBack'); if (!back) return;
      back.onclick = () => commentBox({ title: `Повернути заявку ${r.id} автору?`, text: 'Автор побачить коментар і зможе доповнити заявку.', ok: 'Повернути автору', onOk: v => { r.st = ['Повернуто автору', 'bad']; r.cmt = v; hrq.refresh(); openPeek(hrq.ctx(), r.id); toast(`Заявку ${r.id} повернуто автору`); } });
      $('#hqTake').onclick = () => { r.st = ['У роботі в HR', 'acc']; hrq.refresh(); openPeek(hrq.ctx(), r.id); toast(`Заявку ${r.id} взято в роботу`); }; } } });

/* Анкети кандидатів */
const QN = [{ id: 'АН-9', n: 'Наталія Коваль', e: 'n.koval@example.com', v: 'Агроном з захисту рослин', p: 100, st: ['На перевірці', 'warn'], sb: ['Очікує', ''], d: '10.12.2026' }, { id: 'АН-8', n: 'Марта Гнатюк', e: 'marta.h@example.com', v: 'Бухгалтер', p: 100, st: ['Прийнято', 'ok'], sb: ['Погоджено', 'ok'], d: '08.12.2026' }, { id: 'АН-7', n: 'Тарас Мирошник', e: 't.myroshnyk@example.com', v: 'Агроном з захисту рослин', p: 60, st: ['Заповнює', 'info'], sb: null, d: '09.12.2026' }, { id: 'АН-6', n: 'Ігор Демченко', e: 'телефон +380 63 554 10 02', v: 'Механізатор', p: 0, st: ['Надіслано', ''], sb: null, d: '06.12.2026' }, { id: 'АН-5', n: 'Сергій Ткаченко', e: 's.tkachenko@example.com', v: 'Водій', p: 100, st: ['Повернуто на доопрацювання', 'bad'], sb: ['Є зауваження', 'bad'], d: '05.12.2026' }];
const qn = genList({ name: 'questionnaires', roles: ['hr'], crumbs: 'Підбір|Анкети кандидатів', title: 'Анкети кандидатів', desc: 'Анкети, які кандидати заповнюють перед оформленням', primary: ['Надіслати анкету', () => toast('Демо: вибір кандидата для анкети', 'info')],
  views: [['all', 'Усі', () => true], ['chk', 'На перевірці', q => q.st[0] === 'На перевірці'], ['wait', 'Чекаємо кандидата', q => /Заповнює|Надіслано|Повернуто/.test(q.st[0])]], rows: () => QN, id: q => q.id, search: q => q.n + ' ' + q.v,
  cols: [['Кандидат', q => who(q.n, q.e)], ['Вакансія', q => q.v], ['Заповнено', q => `<div class="gl"><div class="progress ${q.p === 100 ? 'ok' : ''}" style="width:100px" aria-hidden="true"><i style="width:${q.p}%"></i></div><span class="mono">${q.p}%</span></div>`], ['Статус', q => bd(q.st[0], q.st[1])], ['Служба безпеки', q => q.sb ? bd(q.sb[0], q.sb[1]) : dash, 'lo2'], ['Оновлено', q => mo(q.d), 'lo2']],
  peek: { body: q => `<div class="rec-head">${av(q.n, 'lg')}<div><h2 id="dTitle">${q.n}</h2><div class="meta">${bd(q.st[0], q.st[1])}<span class="sub">${q.v}</span></div></div></div>
     <section class="sect"><h3>Розділи анкети<span class="sp"></span><a href="#portal" style="font-weight:400;font-size:13px">Як бачить кандидат</a></h3><div class="tasks" style="margin:0"><div class="task"><span class="t"><b>I. Особисті дані</b></span>${bd('перевірено', 'ok')}</div><div class="task"><span class="t"><b>II. Освіта і досвід</b></span>${bd('перевірено', 'ok')}</div><div class="task"><span class="t"><b>III. Сім'я і контакти</b></span>${bd('є питання', 'warn')}</div><div class="task"><span class="t"><b>IV. Для служби безпеки</b><small>Бачить лише служба безпеки; у вивантаження в 1С не потрапляє</small></span>${ic('lock', 'mute')}</div></div></section>`,
    foot: q => q.st[0] === 'На перевірці' ? `<button class="btn" type="button" id="qBack">Повернути кандидату</button><span class="sp"></span><button class="btn primary" type="button" id="qOk">Прийняти анкету</button>` : '<span class="sp"></span>',
    bind: q => { const b = $('#qBack'); if (!b) return; b.onclick = () => commentBox({ title: 'Повернути анкету кандидату?', text: 'Кандидат отримає лист з вашим коментарем і посиланням на анкету.', ok: 'Повернути', onOk: v => { q.st = ['Повернуто на доопрацювання', 'bad']; qn.refresh(); openPeek(qn.ctx(), q.id); toast('Анкету повернуто кандидату'); } });
      $('#qOk').onclick = () => { q.st = ['Прийнято', 'ok']; qn.refresh(); openPeek(qn.ctx(), q.id); toast('Анкету прийнято'); }; } } });

/* Команда → профіль */
const teamOk = p => p && (role === 'hr' || role === 'manager');
const team = genList({ name: 'team', roles: ['manager'], crumbs: 'Моя команда|Команда', title: 'Команда', desc: 'Агроцентр «Південь» · 6 працівників у прототипі',
  views: [['all', 'Усі', () => true], ['here', 'Працюють сьогодні', p => p.st[0] === 'Працює'], ['away', 'Відсутні', p => p.st[0] !== 'Працює']], rows: () => TEAM, id: p => p.id, search: p => p.n + ' ' + p.pos,
  cols: [['Працівник', p => who(p.n, p.pos)], ['Підрозділ', p => p.dep, 'lo2'], ['Сьогодні', p => bd(p.st[0], p.st[1])], ['Стаж', p => p.yrs, 'num'], ['Залишок відпустки', p => p.vac + ' дн', 'num lo2'], ['Найближча подія', p => p.ev || dash]],
  peek: { body: p => `<div class="rec-head">${av(p.n, 'lg')}<div><h2 id="dTitle">${p.n}</h2><div class="meta">${bd(p.st[0], p.st[1])}<span class="sub">${p.pos}</span></div></div></div>${props([['Підрозділ', p.dep], ['Стаж', p.yrs], ['Залишок відпустки', p.vac + ' дн'], ['Найближча подія', p.ev || dash]])}`,
    full: p => href('profile', p.id), foot: p => `<button class="btn" type="button" data-demo="Заявка до HR">Заявка до HR</button><span class="sp"></span><a class="btn primary" href="${href('profile', p.id)}">Профіль працівника</a>` } });
ROUTES.profile = { roles: ['hr', 'manager'], parent: 'team', crumbs: id => `Моя команда|Команда|${TEAM.find(p => p.id === id).n}`,
  render: id => { const p = TEAM.find(x => x.id === id); if (!teamOk(p)) return null;
    return `<section class="page"><div class="rechero">${av(p.n, 'lg')}<div><h1>${p.n}</h1><div class="meta">${bd(p.st[0], p.st[1])}<span class="mute" style="font-size:13px">${p.pos} · ${p.dep} · <span class="mono">${p.id}</span></span></div></div><span class="sp"></span><button class="btn" type="button" data-demo="Заявка до HR">Заявка до HR</button></div>
    ${views([['ov', 'Огляд'], ['abs', 'Відсутності'], ['dev', 'Розвиток']], 'ov', 'Розділи профілю', 'ptabs')}<div id="ptabs-panel" role="tabpanel" aria-labelledby="tab-ptabs-ov"></div></section>`; },
  bind: id => { const p = TEAM.find(x => x.id === id);
    const draw = v => { $$('#ptabs [role=tab]').forEach(t => { t.setAttribute('aria-selected', t.dataset.v === v); t.tabIndex = t.dataset.v === v ? 0 : -1; }); $('#ptabs-panel').setAttribute('aria-labelledby', 'tab-ptabs-' + v);
      $('#ptabs-panel').innerHTML = v === 'ov' ? `<div class="detail"><div class="card">${props([['Посада', p.pos], ['Підрозділ', p.dep], ['Стаж', p.yrs], ['Керівник', 'Олег Савчук'], ['Найближча подія', p.ev || dash]])}</div><div class="card"><h3>Дані з 1С</h3><p class="sub">Оновлено 10.12.2026, 13:00. Особисті дані (адреса, паспорт) бачить лише кадрова служба.</p></div></div>`
        : v === 'abs' ? `<div class="card" style="max-width:640px">${props([['Відпустка', `використано ${24 - p.vac} з 24 дн`], ['Лікарняні', '4 дні за рік'], ['Відрядження', '2 дні']])}</div>`
        : `<div class="card" style="max-width:640px">${props([['Оцінювання', 'Річне 2026 · заплановано на 15.12'], ['ІПР', '2 цілі · 1 виконано'], ['Навчання', '«Охорона праці» до 20.12']])}</div>`; };
    bindTabs($('#ptabs'), draw); draw('ov'); } };

/* Відсутності: місяці, календар або список */
const ABS = [['Олена Ярова', new Date(2026, 11, 1), new Date(2026, 11, 14), 'vac', 'Відпустка'], ['Василь Кравченко', new Date(2026, 11, 8), new Date(2026, 11, 12), 'sick', 'Лікарняний'], ['Олена Коваль', new Date(2026, 5, 1), new Date(2027, 0, 3), 'mat', 'Декретна відпустка'],
  ['Тарас Мирошник', new Date(2026, 11, 23), new Date(2027, 0, 6), 'vac', 'Відпустка'], ['Максим Лисенко', new Date(2026, 11, 16), new Date(2026, 11, 18), 'trip', 'Відрядження'], ['Наталія Шевчук', new Date(2026, 10, 3), new Date(2026, 10, 14), 'vac', 'Відпустка'], ['Максим Лисенко', new Date(2027, 0, 12), new Date(2027, 0, 25), 'vac', 'Відпустка']];
const MONTHS = ['січень', 'лютий', 'березень', 'квітень', 'травень', 'червень', 'липень', 'серпень', 'вересень', 'жовтень', 'листопад', 'грудень'];
const AS = { m: new Date(2026, 11, 1), mode: 'cal' };
ROUTES.absences = { roles: ['manager'], crumbs: 'Моя команда|Відсутності',
  render: () => `<section class="page"><div class="ph"><div><h1>Відсутності</h1><p class="desc">Агроцентр «Південь» · 6 працівників</p></div><span class="sp"></span><button class="btn primary" type="button" data-demo="Заявка на відпустку">${ic('plus')}Заявка на відпустку</button></div>
    <div class="banner info" role="status">${ic('info')}<span><b>Дані неповні.</b> Відсутності завантажено для 4 з 7 підрозділів (імпорт з 1С від 10.12.2026, 13:00).</span></div>
    <div class="toolbar"><div class="weeknav"><button class="btn icon" type="button" id="mPrev" aria-label="Попередній місяць">${ic('left')}</button><b id="mLbl" aria-live="polite"></b><button class="btn icon" type="button" id="mNext" aria-label="Наступний місяць">${ic('right')}</button><button class="btn sm" type="button" id="mToday">Сьогодні</button></div><span class="sp"></span>
    <div class="seg" role="group" aria-label="Вигляд"><button type="button" data-mode="cal" style="padding:0 10px">Календар</button><button type="button" data-mode="list" style="padding:0 10px">Списком</button></div></div>
    <div id="absBody"></div><div class="legend" style="margin-top:12px"><span><i class="calbar vac"></i>Відпустка</span><span><i class="calbar sick"></i>Лікарняний</span><span><i class="calbar mat"></i>Декретна</span><span><i class="calbar trip"></i>Відрядження</span></div></section>`,
  bind: () => {
    const draw = () => {
      const y = AS.m.getFullYear(), m = AS.m.getMonth(), nd = new Date(y, m + 1, 0).getDate(), ms = new Date(y, m, 1), me = new Date(y, m, nd);
      $('#mLbl').textContent = `${MONTHS[m][0].toUpperCase() + MONTHS[m].slice(1)} ${y}`;
      $$('[data-mode]').forEach(b => b.setAttribute('aria-pressed', b.dataset.mode === AS.mode));
      const inM = ABS.filter(a => a[2] >= ms && a[1] <= me);
      if (AS.mode === 'list') { $('#absBody').innerHTML = inM.length ? `<div class="tablewrap"><table class="dt"><caption class="sr">Відсутності за ${MONTHS[m]} ${y}</caption><thead><tr><th>Працівник</th><th>Тип</th><th>З</th><th>По</th><th class="num">Днів</th></tr></thead><tbody>${inM.map(a => `<tr class="nolink"><td>${who(a[0])}</td><td>${bd(a[4], a[3] === 'sick' ? 'warn' : a[3] === 'trip' ? 'info' : a[3] === 'mat' ? 'plain' : 'acc')}</td><td class="mono">${fmt(a[1])}</td><td class="mono">${fmt(a[2])}</td><td class="num">${Math.round((a[2] - a[1]) / 864e5) + 1}</td></tr>`).join('')}</tbody></table></div>` : stateBox('cal', 'Відсутностей немає', `У ${MONTHS[m]} ${y} ніхто з команди не відсутній.`); return; }
      const days = Array.from({ length: nd }, (_, i) => i + 1); const we = d => [0, 6].includes(new Date(y, m, d).getDay()); const td = d => y === 2026 && m === 11 && d === 10;
      const cells = h => days.map(d => `<span class="d ${we(d) ? 'we' : ''} ${td(d) ? 'today' : ''}" style="grid-column:${d + 1};grid-row:1">${h ? d : ''}</span>`).join('');
      const names = [...new Set(TEAM.map(p => p.n).concat(ABS.map(a => a[0])))];
      $('#absBody').innerHTML = `<div class="cal" role="table" aria-label="Календар відсутностей, ${MONTHS[m]} ${y}" style="--days:${nd}"><div class="calrow head" role="row"><span class="nm" role="columnheader" style="grid-column:1;grid-row:1">Працівник</span>${cells(1)}</div>
        ${names.map(n => `<div class="calrow" role="row"><span class="nm" role="rowheader" style="grid-column:1;grid-row:1">${av(n, 'xs')}${n}</span>${cells(0)}${ABS.filter(a => a[0] === n && a[2] >= ms && a[1] <= me).map(a => { const s = a[1] < ms ? 1 : a[1].getDate(), e = a[2] > me ? nd : a[2].getDate();
          return `<button type="button" class="calbar ${a[3]}" style="grid-column:${s + 1}/${e + 2};grid-row:1" aria-label="${n}: ${a[4]}, ${fmt(a[1])} – ${fmt(a[2])}">${a[4]}</button>`; }).join('')}</div>`).join('')}</div>`;
      $$('#absBody .calbar').forEach(b => b.onclick = () => toast(b.getAttribute('aria-label'), 'info'));
    };
    $('#mPrev').onclick = () => { AS.m = new Date(AS.m.getFullYear(), AS.m.getMonth() - 1, 1); draw(); };
    $('#mNext').onclick = () => { AS.m = new Date(AS.m.getFullYear(), AS.m.getMonth() + 1, 1); draw(); };
    $('#mToday').onclick = () => { AS.m = new Date(2026, 11, 1); draw(); };
    $$('[data-mode]').forEach(b => b.onclick = () => { AS.mode = b.dataset.mode; draw(); });
    draw();
  } };

/* Найближчі строки — групами */
const DL = [['С-1', 'Кінець випробувального терміну', 'Потрібне ваше рішення', 'Марта Гнатюк', '08.12.2026', 1], ['С-2', 'План на випробувальний термін', '3–5 цілей', 'Марта Гнатюк', '12.12.2026', 1], ['С-3', 'Повернення з відпустки', '', 'Олена Ярова', '15.12.2026', 0], ['С-4', 'Медогляд', 'Направлення видано', 'Василь Кравченко', '16.12.2026', 0], ['С-5', 'Річниця роботи', '4 роки', 'Тарас Мирошник', '18.12.2026', 0], ['С-6', 'Затвердити графік відпусток Q1', '6 працівників', 'Команда', '28.12.2026', 1], ['С-7', 'Залишок відпустки понад 28 дн', 'Запланувати', 'Максим Лисенко', '09.01.2027', 0]];
const dlGroup = d => { const n = dayDiff(parseD(d[4])); return n < 0 ? 'Прострочені' : n <= 7 ? 'Цього тижня' : 'Пізніше'; };
genList({ name: 'deadlines', roles: ['manager'], crumbs: 'Моя команда|Найближчі строки', title: 'Найближчі строки', desc: 'Події вашої команди на 30 днів уперед, згруповані за терміновістю',
  views: [['all', '30 днів', () => true], ['mine', 'Потребують мого рішення', d => d[5]]], rows: () => DL, id: d => d[0], search: d => d[1] + ' ' + d[3], group: dlGroup, groupOrder: ['Прострочені', 'Цього тижня', 'Пізніше'],
  cols: [['Подія', d => two(d[1], d[2])], ['Працівник', d => d[3]], ['Строк', d => dueCell(d[4])], ['', d => d[5] ? bd('ваше рішення', 'acc') : '', 'lo2']],
  peek: { body: d => `<div class="rec-head"><div><h2 id="dTitle">${d[1]}</h2><div class="meta"><span class="sub">${d[3]}</span></div></div></div>${props([['Строк', dueCell(d[4])], ['Деталі', d[2] || dash]])}` } });

/* Кабінет керівника */
ROUTES.dashboard = { roles: ['manager'], crumbs: 'Кабінет керівника',
  render: () => { const need = DL.filter(d => d[5]); const late = DL.filter(d => dlGroup(d) === 'Прострочені');
    return `<section class="page"><div class="ph"><div><h1>Кабінет керівника</h1><p class="desc">Агроцентр «Південь» · дані на 10.12.2026, 13:00</p></div><span class="sp"></span><a class="btn primary" href="#requisition/new">${ic('plus')}Заявка на підбір</a></div>
    <section class="panel" aria-labelledby="needs" style="margin-bottom:24px"><header><h2 id="needs">Потребує рішення</h2>${bd(need.length + inboxItems().length, 'plain')}<span class="sp"></span><a class="btn ghost sm" href="#inbox">Усі вхідні${ic('right')}</a></header>
      <div class="tablewrap"><table class="dt"><caption class="sr">Потребує рішення</caption><thead><tr><th>Дія</th><th>Строк</th><th class="rowacts"><span class="sr">Дії</span></th></tr></thead><tbody>
      ${inboxItems().map(i => `<tr class="nolink"><td>${two(i.t, i.sub)}</td><td>${dueCell(i.due)}</td><td class="rowacts" style="width:120px"><a class="btn sm" href="${i.go || '#inbox'}">Відкрити</a></td></tr>`).join('')}
      ${need.map(d => `<tr class="nolink"><td>${two(d[1], d[3])}</td><td>${dueCell(d[4])}</td><td class="rowacts" style="width:120px"><a class="btn sm" href="${href('deadlines', '', { peek: d[0] })}">Відкрити</a></td></tr>`).join('')}</tbody></table></div></section>
    <div class="kpis">
      <a class="kpi" href="#team"><span class="k">Укомплектованість</span><span class="vr"><span class="v">12,5 <small>/ 22</small></span><span class="sp"></span>${bd('−9,5', 'bad')}</span><span class="bar" aria-hidden="true"><i style="width:57%"></i></span><span class="d">57 % ставок зайнято</span></a>
      <a class="kpi" href="${href('vacancies', '', { view: 'old' })}"><span class="k">Відкриті вакансії</span><span class="vr"><span class="v">${VAC.filter(vacVisible).length}</span><span class="sp"></span></span><span class="d">Перейти до списку</span></a>
      <a class="kpi" href="${href('onboarding', '', { view: 'late' })}"><span class="k">Новачки на адаптації</span><span class="vr"><span class="v">${CASES.filter(caseOk).length}</span><span class="sp"></span>${bd(CASES.filter(c => caseOk(c) && lateTasks(c.id)).length + ' з простроченими', 'bad')}</span><span class="d">Відкрити з фільтром «прострочені»</span></a>
      <a class="kpi" href="${href('team', '', { view: 'away' })}"><span class="k">Відсутні сьогодні</span><span class="vr"><span class="v">${TEAM.filter(p => p.st[0] !== 'Працює').length} <small>з ${TEAM.length}</small></span></span><span class="d">Відкрити список відсутніх</span></a></div>
    <section class="panel" aria-labelledby="soon"><header><h2 id="soon">Найближчі строки</h2>${late.length ? bd(`прострочено: ${late.length}`, 'bad') : ''}<span class="sp"></span><a class="btn ghost sm" href="#deadlines">Усі строки</a></header>
      <ul class="list">${DL.slice(0, 5).map(d => `<li><span class="mono mute">${d[4].slice(0, 5)}</span><span>${d[1]} · ${d[3]}</span></li>`).join('')}</ul></section></section>`; } };

/* Мій план (працівник) */
const PLAN = [{ id: 1, t: 'Пройти навчання «Облік ТМЦ у компанії»', s: 'Курс у LMS, близько 3 годин', due: '12.12', done: 0 }, { id: 2, t: 'Скласти з керівником план на випробувальний термін', s: '3–5 цілей · зустріч 30 хв', due: '12.12', done: 0 },
  { id: 3, t: 'Зустріч після 30 днів', s: 'З керівником', due: '30.12', done: 0, dep: 2 }, { id: 4, t: 'Тест з обліку ТМЦ', s: 'Після курсу', due: '18.12', done: 0, dep: 1 }, { id: 5, t: 'Зустріч після 60 днів', s: 'З керівником', due: '29.01', done: 0, dep: 3 }];
ROUTES.myplan = { roles: ['employee'], crumbs: 'Мій план адаптації', render: () => '<section class="page" id="planPage"></section>',
  bind: () => { const draw = () => { const isDone = id => PLAN.find(p => p.id === id).done; const open = PLAN.filter(p => !p.done && (!p.dep || isDone(p.dep))); const blocked = PLAN.filter(p => !p.done && p.dep && !isDone(p.dep)); const done = PLAN.filter(p => p.done); const next = open[0];
      const total = 7 + PLAN.length, dn = 7 + done.length;
      $('#planPage').innerHTML = `<div class="hero"><div><h1>Марто, вітаємо в команді</h1><div class="meta"><span>День 12 з 90 · Бухгалтер · Полтава Центр</span></div></div></div>
      <div class="two"><div>
        ${next ? `<div class="next" role="region" aria-label="Наступний крок"><span class="ic" aria-hidden="true">${ic('flag', 'lg')}</span><div class="t"><small>Наступний крок · до ${next.due}</small><b>${next.t}</b><small>${next.s}</small></div><button class="btn primary" type="button" id="doNext">Позначити виконаним</button></div>` : `<div class="next"><div class="t"><b>Усі доступні кроки виконано</b><small>Наступні відкриються після зустрічей з керівником</small></div></div>`}
        <div class="card" style="margin-bottom:20px"><div class="gl" style="font-size:13px"><b style="font-weight:600">Ви пройшли ${dn} з ${total} кроків</b></div><div class="progress" style="margin-top:8px" aria-hidden="true"><i style="width:${Math.round(dn / total * 100)}%"></i></div></div>
        <div class="tasks"><header>Можна робити зараз<span class="n">${open.length}</span></header>${open.map(p => `<div class="task"><input type="checkbox" id="pl${p.id}" data-p="${p.id}"><label class="t" for="pl${p.id}"><b>${p.t}</b><small>${p.s}</small></label><span class="due mono">${p.due}</span></div>`).join('') || '<div class="task"><span class="t sub">Немає</span></div>'}</div>
        <div class="tasks"><header>Чекають на інший крок<span class="n">${blocked.length}</span></header>${blocked.map(p => `<div class="task blocked"><span style="width:16px" aria-hidden="true">${ic('lock', 'mute')}</span><span class="t"><b>${p.t}</b><small class="lock">Відкриється після: «${PLAN.find(x => x.id === p.dep).t}»</small></span><span class="due mono">${p.due}</span></div>`).join('')}</div>
        <div class="tasks"><header>Уже зроблено<span class="n">${dn}</span></header>${done.map(p => `<div class="task done"><input type="checkbox" checked id="pl${p.id}" data-p="${p.id}"><label class="t" for="pl${p.id}"><b>${p.t}</b></label></div>`).join('')}</div>
      </div><aside>
        <div class="card"><h3>Ваш наставник</h3><div class="gl" style="font-size:13px">${av('Наталія Шевчук')}<span><b style="font-weight:600">Наталія Шевчук</b><br><span class="mute">Головний бухгалтер</span></span></div></div>
        <div class="card"><h3>До кого звертатися</h3>${props([['Кадри', 'Оксана Кадрова'], ['ІТ-підтримка', 'Денис Іваненко'], ['Керівник', 'Олег Савчук']])}</div>
        <div class="card"><h3>${ic('heart')} Психологічна підтримка</h3><p class="sub" style="margin-bottom:12px">Безкоштовно й конфіденційно. Керівник і кадри не бачать, що ви записались.</p><a class="btn" href="#care">Записатися</a></div></aside></div>`;
      const mark = (id, v) => { const p = PLAN.find(x => x.id === id); p.done = v; draw(); say(`${p.t}: ${v ? 'виконано' : 'повернуто в роботу'}`); const n = $('#doNext') || $('#planPage [data-p]'); n && n.focus(); };
      const nb = $('#doNext'); if (nb) nb.onclick = () => mark(next.id, 1);
      $$('#planPage [data-p]').forEach(cb => cb.onchange = () => mark(+cb.dataset.p, cb.checked ? 1 : 0)); };
    draw(); } };

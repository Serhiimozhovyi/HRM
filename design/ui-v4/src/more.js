/* ---------- Звіти, розвиток, налаштування, портал кандидата ---------- */
/* Графіки: одна серія, колір акценту, підказка на наведення і фокус, таблиця даних */
function chartSvg(box, { data, unit = '', kind = 'bar', yMax, fmtV = v => String(v).replace('.', ',') }) {
  const W = Math.max(320, box.clientWidth), Hh = parseInt(getComputedStyle(box).getPropertyValue('--ui-chart-h')) || 240, P = { l: 40, r: 16, t: 16, b: 32 };
  const vals = data.map(d => d[1]).filter(v => v != null); const max = yMax || Math.ceil(Math.max(...vals) * 1.15);
  const iw = W - P.l - P.r, ih = Hh - P.t - P.b, step = iw / data.length;
  const y = v => P.t + ih - v / max * ih, x = i => P.l + step * i + step / 2;
  const ticks = [0, .25, .5, .75, 1].map(f => Math.round(max * f * 10) / 10);
  let g = ticks.map(t => `<line class="grid" x1="${P.l}" x2="${W - P.r}" y1="${y(t)}" y2="${y(t)}"/><text class="axis" x="${P.l - 8}" y="${y(t) + 4}" text-anchor="end">${fmtV(t)}</text>`).join('');
  g += data.map((d, i) => `<text class="axis" x="${x(i)}" y="${Hh - 10}" text-anchor="middle">${d[0]}</text>`).join('');
  if (kind === 'bar') {
    const bw = Math.min(24, step * .6);
    g += data.map((d, i) => d[1] == null ? `<text class="axis" x="${x(i)}" y="${y(0) - 6}" text-anchor="middle">${d[2] && d[2].startsWith('приховано') ? 'прих.' : 'н/д'}</text>`
      : d[1] === 0 ? `<rect class="bar" x="${x(i) - bw / 2}" y="${y(0) - 2}" width="${bw}" height="2" tabindex="0" role="img" aria-label="${d[0]}: 0${unit}${d[2] ? ', ' + d[2] : ''}" data-tip="<b>${d[0]}</b><br>0${unit}${d[2] ? '<br>' + d[2] : ''}"/><text class="axis" x="${x(i)}" y="${y(0) - 8}" text-anchor="middle">0</text>`
      : `<path class="bar" tabindex="0" role="img" aria-label="${d[0]}: ${fmtV(d[1])}${unit}${d[2] ? ', ' + d[2] : ''}" data-tip="<b>${d[0]}</b><br>${fmtV(d[1])}${unit}${d[2] ? '<br>' + d[2] : ''}" d="M${x(i) - bw / 2},${y(0)} V${y(d[1]) + 4} q0,-4 4,-4 h${bw - 8} q4,0 4,4 V${y(0)} Z"/>`).join('');
  } else {
    const pts = data.map((d, i) => d[1] == null ? null : [x(i), y(d[1])]);
    const path = pts.reduce((a, p, i) => p ? a + (a && pts[i - 1] ? ' L' : ' M') + p.join(',') : a, '');
    g += `<path class="line" d="${path}"/>` + data.map((d, i) => d[1] == null ? '' : `<circle class="dot" cx="${x(i)}" cy="${y(d[1])}" r="4" tabindex="0" role="img" aria-label="${d[0]}: ${fmtV(d[1])}${unit}${d[2] ? ', ' + d[2] : ''}" data-tip="<b>${d[0]}</b><br>${fmtV(d[1])}${unit}${d[2] ? '<br>' + d[2] : ''}" ${d[2] ? 'style="fill:var(--ui-bg);stroke:var(--ui-chart-a)"' : ''}/>`).join('');
  }
  box.innerHTML = `<svg viewBox="0 0 ${W} ${Hh}" width="${W}" height="${Hh}" aria-hidden="false" role="group">${g}</svg>`;
  $$('[data-tip]', box).forEach(m => { const on = () => tipAt(m, m.dataset.tip); m.onmouseenter = on; m.onfocus = on; m.onmouseleave = tipOff; m.onblur = tipOff; });
}
// таблиця даних; рядок із drill відкриває деталізацію
const dataTable = (cap, head, rows, drill) => `<details class="dtable" ${drill ? 'open' : ''}><summary>Таблиця даних: ${cap}</summary><div class="tablewrap"><table class="dt"><caption class="sr">${cap}</caption><thead><tr>${head.map((h, i) => `<th class="${i ? 'num' : ''}">${h}</th>`).join('')}${drill ? '<th><span class="sr">Деталі</span></th>' : ''}</tr></thead><tbody>${rows.map((r, j) => `<tr class="nolink">${r.map((c, i) => `<td class="${i ? 'num' : ''}">${c ?? dash}</td>`).join('')}${drill ? `<td class="num">${drill(j) ? `<button class="btn ghost sm" type="button" data-drill="${j}">Деталі</button>` : ''}</td>` : ''}</tr>`).join('')}</tbody></table></div></details>`;
const kpiBox = (k, v, def, extra = '') => `<div class="kpi"><span class="k">${k}</span><span class="vr"><span class="v">${v}</span><span class="sp"></span>${extra}</span><span class="def">${def}</span></div>`;
const MIN_GROUP = 3; // менші групи приховуємо (мала вибірка може розкрити людину)
// адаптація: когорта = місяць ПЛАНОВОГО завершення випробувального; чисельник — завершили вчасно, знаменник — усі з цим плановим завершенням
const ADAPT = [['Лип', 12, 14], ['Сер', 7, 9], ['Вер', 10, 11], ['Жов', 0, 4], ['Лис', 0, 0], ['Гру', 1, 2]];
const ADAPT_CASES = { 'Вер': [['А-07', 'Анна Литвиненко', 'вчасно'], ['А-08', 'Роман Левченко', 'вчасно'], ['А-09', 'Софія Зінченко', 'продовжено на 30 дн']], 'Жов': [['А-10', 'Юрій Поліщук', 'продовжено'], ['А-11', 'Дарина Гончаренко', 'звільнилась']], 'Лип': [['А-03', 'Степан Тимошенко', 'вчасно']], 'Сер': [['А-05', 'Катерина Павленко', 'вчасно']] };
const adaptVal = ([, a, b]) => b === 0 ? null : b < MIN_GROUP ? 'hidden' : Math.round(a / b * 100);
const REP = {
  hiring: { t: 'Підбір', period: '90 днів до 10.12.2026', data: FSTAGES.map((s, i) => [s.replace('Співбесіда з керівником', 'Співб. з кер.').replace('Співбесіда HR', 'Співб. HR'), [2, 4, 6, 9, 8, 3][i], `${[38, 31, 22, 15, 11, 7][i]} наймів`]),
    kpis: () => kpiBox('Медіана до оффера', '34 <small>дн</small>', 'Від відгуку до оффера · 90 днів · вибірка 7 офферів') + kpiBox('Відкриті вакансії', VAC.length, 'Статус «Активна» на 10.12.2026') + kpiBox('Понад строк етапу', H.filter(h => !h.closed && overSla(h)).length + ' <small>наймів</small>', `Активні найми, де днів на етапі більше за строк · строки — припущення (Q-111)`),
    chart: 'Медіана днів на етапі', unit: ' дн', def: 'Одиниця — дні. Медіана днів, які найм перебуває на етапі, за наймами, що вийшли з етапу за 90 днів до 10.12.2026. Вибірка — у таблиці.',
    head: ['Етап', 'Медіана', 'Вибірка'], drill: () => href('vacancies') },
  turnover: { t: 'Плинність', prelim: true, period: 'січень – грудень 2026', data: ['Січ', 'Лют', 'Бер', 'Кві', 'Тра', 'Чер', 'Лип', 'Сер', 'Вер', 'Жов', 'Лис', 'Гру'].map((m, i) => [m, [1.2, 1.0, 1.4, 1.8, 2.1, 1.6, 1.3, 1.5, 1.9, 1.4, 1.1, 0.6][i], i === 11 ? 'неповні дані: 4 з 7 підрозділів' : `${[5, 4, 6, 7, 9, 7, 5, 6, 8, 6, 5, 2][i]} з ~${[410, 408, 411, 414, 418, 420, 415, 413, 412, 410, 409, 404][i]}`]),
    kpis: () => kpiBox('Плинність за 12 міс', '17,3 <small>%</small>', 'Добровільні звільнення ÷ середня чисельність × 100 · 71 з 412', bd('попередньо', 'warn')) + kpiBox('Середня чисельність', '412 <small>осіб</small>', 'Середнє за 12 місяців, з 1С') + kpiBox('Добровільні звільнення', '71 <small>осіб</small>', 'Причина «власне бажання» · 12 місяців'),
    chart: 'Плинність за місяць', unit: ' %', kind: 'line', def: 'Одиниця — відсоток. Добровільні звільнення за місяць ÷ середня чисельність за місяць × 100. Показник попередній: визначення погоджується із замовником (Q-108).',
    head: ['Місяць', 'Плинність', 'Звільнень з чисельності'],
    banner: `<div class="banner warn" role="status">${ic('cloud')}<span><b>Грудень неповний.</b> Імпорт з 1С завантажено для 4 з 7 підрозділів; точку позначено порожнім маркером. <b>Показник попередній</b> до рішення щодо визначення (Q-108).</span></div>` },
  adapt: { t: 'Адаптація', period: 'плановий кінець випробувального: липень – грудень 2026',
    data: ADAPT.map(r => { const v = adaptVal(r); return [r[0], v === 'hidden' ? null : v, r[2] === 0 ? 'когорта порожня' : v === 'hidden' ? `приховано: менше ${MIN_GROUP} осіб` : `${r[1]} з ${r[2]} вчасно`]; }),
    rows: () => ADAPT.map(r => { const v = adaptVal(r); return [r[0], v == null ? 'н/д' : v === 'hidden' ? 'приховано' : v + ' %', r[2] === 0 ? '0' : r[2] < MIN_GROUP ? `< ${MIN_GROUP}` : `${r[1]} з ${r[2]}`]; }),
    kpis: () => { const ok = ADAPT.filter(r => r[2] >= MIN_GROUP); const a = ok.reduce((x, r) => x + r[1], 0), b = ok.reduce((x, r) => x + r[2], 0);
      return kpiBox('Завершили вчасно', `${Math.round(a / b * 100)} <small>%</small>`, `${a} з ${b} · когорти з ≥ ${MIN_GROUP} осіб`) + kpiBox('Новачків у когортах', `${ADAPT.reduce((x, r) => x + r[2], 0)} <small>осіб</small>`, 'Плановий кінець: липень – грудень 2026') + kpiBox('Жовтень', '0 <small>%</small>', '0 з 4 вчасно: це нуль, а не відсутність даних'); },
    chart: 'Частка, що завершили випробувальний вчасно, за когортою', unit: ' %', yMax: 100, def: 'Одиниця — відсоток. Когорта — місяць планового завершення випробувального. Чисельник — завершили вчасно; знаменник — усі з цим плановим завершенням. Порожня когорта — «н/д», а не 0; групи менше 3 осіб приховано.',
    head: ['Когорта', 'Вчасно', 'Вибірка'], drill: j => { const m = ADAPT[j]; return m[2] >= MIN_GROUP ? m[0] : null; } },
};
function cohortPeek(m) {
  const list = ADAPT_CASES[m] || [], r = ADAPT.find(x => x[0] === m);
  dialog({ title: `Когорта «${m}»: ${r[1]} з ${r[2]} вчасно`, size: 'md', body: `<p class="sub" style="margin:0 0 12px">Новачки з плановим завершенням випробувального в цьому місяці. Показано приклади з демо-даних.</p>
    ${list.length ? `<div class="tasks" style="margin:0">${list.map(([id, n, st]) => `<div class="task"><span class="t"><b>${n}</b><small class="mono">${id}</small></span>${bd(st, st === 'вчасно' ? 'ok' : 'warn')}</div>`).join('')}</div>` : '<p class="sub">Записів для показу немає.</p>'}`,
    foot: `<span class="sp"></span><a class="btn" href="#onboarding">Усі кейси адаптації</a><button class="btn primary" type="button" data-cancel>Закрити</button>` });
}
ROUTES.reports = { roles: ['hr'], crumbs: 'Звіти', render: (arg) => { const tab = REP[arg] ? arg : 'hiring'; const R = REP[tab];
    return `<section class="page"><div class="ph"><div><h1>Звіти</h1><p class="desc">Аналітика підбору, плинності й адаптації · дані на 10.12.2026, 13:00</p></div><span class="sp"></span><button class="btn" type="button" data-demo="Експорт у Excel">Експорт</button></div>
    ${views(Object.entries(REP).map(([k, r]) => [k, r.t]), tab, 'Звіти', 'rtabs')}<div id="rtabs-panel" role="tabpanel" aria-labelledby="tab-rtabs-${tab}">
    ${R.banner || ''}<p class="sub" style="margin:0 0 12px">Період: ${R.period}</p><div class="kpirow">${R.kpis()}</div>
    <figure class="chart"><figcaption><b>${R.chart}</b>${R.prelim ? ' ' + bd('попередньо', 'warn') : ''}<span class="sp"></span><span>одиниця: ${R.unit.trim()}</span></figcaption><div id="chartBox"></div><p class="def">${R.def}</p></figure>
    <div style="margin-top:16px">${dataTable(R.chart, R.head, R.rows ? R.rows() : R.data.map(d => [d[0], d[1] == null ? null : String(d[1]).replace('.', ',') + R.unit, d[2] || '']), R.drill)}</div></div></section>`; },
  bind: arg => { const tab = REP[arg] ? arg : 'hiring'; const r = REP[tab];
    bindTabs($('#rtabs'), (v, kb) => { location.hash = href('reports', v); if (kb) setTimeout(() => $(`#tab-rtabs-${v}`).focus(), 30); });
    chartSvg($('#chartBox'), { data: r.data, unit: r.unit, kind: r.kind || 'bar', yMax: r.yMax });
    $$('[data-drill]').forEach(b => b.onclick = () => { const t = r.drill(+b.dataset.drill); if (tab === 'adapt') cohortPeek(t); else location.hash = t; }); } };

/* Розвиток: сесія оцінювання → цілі ІПР → курси (дії позначено як припущення до Q-110) */
const COURSES = { 'c1': { t: 'Інтегрований захист рослин', type: 'За ціллю ІПР', due: '31.03.2027', lms: 'LMS-311' }, 'c2': { t: 'Облік ТМЦ у компанії', type: 'Для бухгалтерії', due: '—', lms: 'LMS-204' },
  'c3': { t: '1С: ЗУП для кадровика', type: 'За ціллю ІПР', due: '28.02.2027', lms: 'LMS-118' }, 'c4': { t: 'Охорона праці (щорічне)', type: "Обов'язковий", due: '20.12.2026', lms: 'LMS-001' }, 'c5': { t: 'Перша допомога', type: "Обов'язковий", due: '31.01.2027', lms: 'LMS-002' } };
const DEVP = [
  { id: 'Р-1', n: 'Тарас Мирошник', ses: { cycle: 'Річне 2026', st: ['Самооцінка подана', 'acc'], due: '15.12.2026', next: 'Оцінка керівника' }, goals: [{ t: 'Скласти програму захисту на 2027', st: ['в роботі', 'acc'], c: 'c1' }, { t: 'Наставництво новачка', st: ['виконано', 'ok'], c: null }], courses: ['c4', 'c1'] },
  { id: 'Р-2', n: 'Максим Лисенко', ses: { cycle: 'Річне 2026', st: ['Чекає керівника', 'warn'], due: '15.12.2026', next: 'Оцінка керівника' }, goals: [], courses: ['c4', 'c5'] },
  { id: 'Р-3', n: 'Марта Гнатюк', ses: { cycle: 'Кінець випробувального', st: ['Заплановано', ''], due: '28.02.2027', next: 'Самооцінка з 14.02' }, goals: [{ t: 'Освоїти облік ТМЦ у компанії', st: ['в роботі', 'acc'], c: 'c2' }], courses: ['c4', 'c2'] },
  { id: 'Р-4', n: 'Наталія Шевчук', ses: { cycle: 'Річне 2026', st: ['Завершено', 'ok'], due: '01.12.2026', next: null }, goals: [{ t: 'Автоматизувати звірку з 1С', st: ['в роботі', 'acc'], c: null }], courses: ['c4'] },
  { id: 'Р-5', n: 'Олена Ярова', ses: null, goals: [{ t: 'Опанувати 1С: ЗУП', st: ['чекає погодження', 'warn'], c: 'c3' }], courses: ['c3', 'c4'] },
  { id: 'Р-6', n: 'Василь Кравченко', ses: null, goals: [], courses: ['c4'] },
];
const devScope = () => role === 'employee' ? DEVP.filter(d => d.n === 'Марта Гнатюк') : DEVP;
const devTabs = () => role === 'employee' ? ['path', 'learn'] : ['path', 'learn'];
const DEV_T = { path: 'Оцінювання й ІПР', learn: 'Навчання' };
const devAct = (txt, demo) => `<button class="btn sm" type="button" data-demo="${demo}">${txt}</button> <span class="def" style="display:inline">припущення, Q-110</span>`;
function devPeek(id) {
  const d = devScope().find(x => x.id === id); if (!d) return null;
  const ses = d.ses ? `<div class="card"><div style="display:flex;gap:8px;align-items:center"><b style="font-weight:600">${d.ses.cycle}</b>${bd(d.ses.st[0], d.ses.st[1])}<span class="sp" style="flex:1"></span><span class="mono mute" style="font-size:12px">до ${d.ses.due}</span></div>${d.ses.next ? `<p class="sub" style="margin:8px 0 0">Наступний крок: ${d.ses.next}</p>${role === 'manager' && d.ses.st[0] === 'Чекає керівника' ? `<div style="margin-top:8px">${devAct('Оцінити', 'Оцінка керівника')}</div>` : ''}` : ''}</div>`
    : `<div class="card mute" style="font-size:13px">Сесію оцінювання ще не відкрито.${role === 'hr' ? `<div style="margin-top:8px">${devAct('Відкрити сесію', 'Відкрити сесію оцінювання')}</div>` : ''}</div>`;
  const goals = d.goals.length ? d.goals.map(g => `<div class="task"><span class="t"><b>${g.t}</b><small>${g.c ? `Курс: <a href="${href('development', 'learn', { peek: g.c })}">${COURSES[g.c].t}</a>` : 'Без курсу'}</small></span>${bd(g.st[0], g.st[1])}</div>`).join('')
    : `<div class="card mute" style="font-size:13px">ІПР ще немає: цілі з'являються після сесії оцінювання.${role !== 'employee' ? `<div style="margin-top:8px">${devAct('Створити ІПР', 'Створити ІПР')}</div>` : ''}</div>`;
  return `<div class="rec-head">${av(d.n, 'lg')}<div><h2 id="dTitle">${d.n}</h2><div class="meta"><span class="sub mono">${d.id}</span></div></div></div>
    <section class="sect" style="margin-top:0"><h3>1. Сесія оцінювання</h3>${ses}</section>
    <section class="sect"><h3>2. Цілі ІПР ${bd(d.goals.length, 'plain')}</h3><div class="tasks" style="margin:0">${goals}</div></section>
    <section class="sect"><h3>3. Курси</h3><div class="tasks" style="margin:0">${d.courses.map(c => `<div class="task"><span class="t"><b><a href="${href('development', 'learn', { peek: c })}">${COURSES[c].t}</a></b><small>${COURSES[c].type} · строк ${COURSES[c].due}</small></span></div>`).join('')}</div></section>
    <p class="def">Хто відкриває оцінювання і погоджує ІПР — відкрите питання (Q-110). Кнопки дій — припущення прототипу. API для розвитку ще немає.</p>`;
}
function coursePeek(cid) {
  const c = COURSES[cid]; if (!c) return null; const who = devScope().filter(d => d.courses.includes(cid)); const goals = devScope().flatMap(d => d.goals.filter(g => g.c === cid).map(g => [d, g]));
  return `<div class="rec-head"><div><h2 id="dTitle">${c.t}</h2><div class="meta">${bd(c.type, 'plain')}<span class="sub mono">${c.lms}</span></div></div></div>
    ${props([['Строк', c.due, 1], ['Призначено', `${who.length} ${plural(who.length, 'працівнику', 'працівникам', 'працівникам')}`]])}
    <section class="sect"><h3>Навіщо</h3>${goals.length ? `<div class="tasks" style="margin:0">${goals.map(([d, g]) => `<div class="task"><span class="t"><b>${g.t}</b><small>Ціль ІПР · <a href="${href('development', 'path', { peek: d.id })}">${d.n}</a></small></span>${bd(g.st[0], g.st[1])}</div>`).join('')}</div>` : '<p class="sub">Курс не пов\'язаний з ціллю ІПР: призначений за посадою або обов\'язковий.</p>'}</section>
    <p class="def">Дані про проходження прийдуть з LMS; у прототипі їх не показано.</p>`;
}
ROUTES.development = { roles: ['hr', 'manager', 'employee'], crumbs: () => role === 'employee' ? 'Моє навчання' : 'Оцінювання і розвиток',
  render: arg => { const tabs = devTabs(); const tab = tabs.includes(arg) ? arg : tabs[0];
    const rows = tab === 'path' ? devScope().map(d => `<tr data-id="${d.id}" tabindex="0"><td>${who(d.n)}</td><td>${d.ses ? `${d.ses.cycle} ${bd(d.ses.st[0], d.ses.st[1])}` : '<span class="mute">не відкрито</span>'}</td><td>${d.goals.length ? `${d.goals.filter(g => g.st[0] === 'виконано').length} з ${d.goals.length}` : '<span class="mute">немає ІПР</span>'}</td><td>${d.courses.length}</td></tr>`)
      : Object.entries(COURSES).filter(([k]) => devScope().some(d => d.courses.includes(k))).map(([k, c]) => `<tr data-id="${k}" tabindex="0"><td>${two(c.t, `<span class="mono">${c.lms}</span>`)}</td><td>${c.type}</td><td>${devScope().filter(d => d.courses.includes(k)).length}</td><td class="mono">${c.due}</td></tr>`);
    const head = tab === 'path' ? ['Працівник', 'Сесія оцінювання', 'Цілі ІПР', 'Курсів'] : ['Курс', 'Тип', 'Призначено', 'Строк'];
    return `<section class="page"><div class="ph"><div><h1>${role === 'employee' ? 'Моє навчання і розвиток' : 'Оцінювання і розвиток'}</h1><p class="desc">${role === 'manager' ? 'Ваша команда. Рядок відкриває шлях: сесія → цілі → курси' : role === 'employee' ? 'Ваша сесія оцінювання, цілі й курси' : 'Уся компанія. Рядок відкриває шлях: сесія → цілі → курси'}</p></div></div>
    ${views(tabs.map(k => [k, DEV_T[k]]), tab, 'Розділи розвитку', 'dtabs')}<div id="dtabs-panel" role="tabpanel" aria-labelledby="tab-dtabs-${tab}">
    <div class="banner info">${ic('info')}<span>Хто відкриває оцінювання і погоджує ІПР — відкрите питання (Q-110). Дії позначено як припущення. Дані навчання — з LMS.</span></div>
    ${rows.length ? `<div class="tablewrap"><table class="dt"><caption class="sr">${DEV_T[tab]}</caption><thead><tr>${head.map(h => `<th>${h}</th>`).join('')}</tr></thead><tbody>${rows.join('')}</tbody></table></div>` : stateBox('check', 'Тут порожньо', 'Записів поки немає.')}</div></section>`; },
  bind: (arg, q) => { const tabs = devTabs(); const tab = tabs.includes(arg) ? arg : tabs[0];
    bindTabs($('#dtabs'), (v, kb) => { location.hash = href('development', v); if (kb) setTimeout(() => $(`#tab-dtabs-${v}`).focus(), 30); });
    const ctx = { ids: () => $$('#dtabs-panel tbody tr').map(t => t.dataset.id), body: tab === 'path' ? devPeek : coursePeek };
    $$('#dtabs-panel tbody tr').forEach(tr => { const go = () => openPeek(ctx, tr.dataset.id, tr); tr.onclick = e => { if (!e.target.closest('a,button')) go(); }; tr.onkeydown = e => { if (e.target === tr && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); go(); } }; });
    if (q.peek) openPeek(ctx, q.peek, $(`#dtabs-panel tr[data-id="${CSS.escape(q.peek)}"]`)); } };

/* Налаштування: перегляд змін перед збереженням, відкат при збої */
const FEAT = [['ai', 'Підсумки ШІ в картці кандидата', 'Фіолетовий блок з коротким висновком за резюме', true], ['tg', 'Сповіщення в Telegram', 'Потребує погодження бота службою безпеки', false], ['dup', 'Перевірка дублікатів при створенні кандидата', 'За email і телефоном, без автоматичного об\'єднання', true], ['psy', 'Запис до психолога з порталу працівника', 'Конфіденційно, без доступу HR', true]];
let featSaved = Object.fromEntries(FEAT.map(f => [f[0], f[3]])), featDraft = { ...featSaved };
ROUTES.settings = { roles: ['hr'], crumbs: 'Налаштування|Функції', render: () => '<section class="page fill" id="setPage"></section>',
  bind: () => { const draw = () => { const changed = FEAT.filter(f => featDraft[f[0]] !== featSaved[f[0]]);
    $('#setPage').innerHTML = `<div class="ph"><div><h1>Налаштування</h1><p class="desc">Доступно адміністраторам HRM</p></div></div>
    <div class="settings"><nav class="subnav" aria-label="Розділи налаштувань">${['Функції', 'Ролі й доступи', 'Процеси погодження', 'Сповіщення', 'Інтеграції'].map((s, i) => `<button type="button" ${i === 0 ? 'aria-current="page"' : `data-demo="${s}"`}>${s}</button>`).join('')}</nav>
    <div><div class="h2">Функції</div><div class="panel">${FEAT.map(f => `<div class="setrow"><span class="t"><b id="fl-${f[0]}">${f[1]}</b><small>${f[2]}</small></span>${featDraft[f[0]] !== featSaved[f[0]] ? bd('змінено', 'acc') : ''}<button class="switch" type="button" role="switch" aria-checked="${featDraft[f[0]]}" aria-labelledby="fl-${f[0]}" data-sw="${f[0]}"></button></div>`).join('')}</div>
    <div class="h2" style="margin-top:32px">Ролі</div><div class="tablewrap" style="max-height:none"><table class="dt"><caption class="sr">Ролі</caption><thead><tr><th>Роль</th><th class="num">Користувачів</th><th>Область видимості</th></tr></thead><tbody>
    ${[['Кадровик / рекрутер', 6, 'Усі підрозділи; без військового обліку і консультацій'], ['Керівник', 41, 'Свій підрозділ'], ['Військовий облік', 2, 'Лише військовий облік'], ['Психолог', 2, 'Лише власні консультації'], ['Супровід ветеранів', 1, 'Лише коди ветеранів']].map(r => `<tr class="nolink"><td>${r[0]}</td><td class="num">${r[1]}</td><td>${r[2]}</td></tr>`).join('')}</tbody></table></div></div></div>
    ${changed.length ? `<div class="stickybar"><span class="saved">${ic('edit')}Незбережених змін: ${changed.length}</span><span class="sp"></span><button class="btn ghost" type="button" id="setUndo">Скасувати зміни</button><button class="btn primary" type="button" id="setReview">Переглянути і зберегти</button></div>` : ''}`;
    $$('[data-sw]').forEach(s => s.onclick = () => { featDraft[s.dataset.sw] = !featDraft[s.dataset.sw]; draw(); $(`[data-sw="${s.dataset.sw}"]`).focus(); });
    const u = $('#setUndo'); if (u) u.onclick = () => { featDraft = { ...featSaved }; draw(); say('Зміни скасовано'); };
    const r = $('#setReview'); if (r) r.onclick = () => dialog({ title: 'Перевірте зміни', body: `<p>Зміни застосуються для всіх користувачів одразу після збереження.</p><ul class="diff">${changed.map(f => `<li><b style="flex:1">${f[1]}</b><s>${featSaved[f[0]] ? 'увімкнено' : 'вимкнено'}</s>→<span>${featDraft[f[0]] ? 'увімкнено' : 'вимкнено'}</span></li>`).join('')}</ul>`,
      foot: `<button class="btn" type="button" data-cancel>Повернутися</button><button class="btn primary" type="button" id="setSave">Зберегти</button>`,
      onOpen: (el, close) => { $('#setSave', el).onclick = async e => { const b = e.currentTarget; b.disabled = true; b.classList.add('loading');
        try { await api(600); featSaved = { ...featDraft }; close(true); draw(); toast('Налаштування збережено'); }
        catch { close(true); featDraft = { ...featSaved }; draw(); toast('Не вдалося зберегти. Налаштування повернуто до попередніх значень.', 'alert'); } }; } }); };
  draw(); } };

/* Портал кандидата (без меню застосунку) */
ROUTES.portal = { roles: ['hr', 'manager', 'employee', 'psych', 'military', 'vet'], bare: true, crumbs: 'Анкета кандидата',
  render: arg => `<div class="portal"><div class="pbrand"><span class="brand-mark" aria-hidden="true">Hr<i>AC</i></span><span class="brand-wm">AgriChain <b>HRM</b></span><span class="sp" style="flex:1"></span><a class="btn ghost sm" href="#questionnaires">Вийти з перегляду</a></div>
    ${arg === 'expired' ? `<main>${stateBox('clock', 'Посилання застаріло', 'Посилання на анкету діяло до 07.12.2026. Попросіть рекрутера надіслати нове — введені раніше дані збережено.', '<a class="btn primary" href="mailto:hr@example.com">Написати рекрутеру</a>').replace('<h2>', '<h1 style="font-size:18px;line-height:28px;font-weight:600">').replace('</h2>', '</h1>')}</main>` :
    `<main><h1 style="font-size:24px;line-height:32px;font-weight:600">Анкета кандидата</h1><p class="sub" style="margin-top:4px">Наталіє, заповніть анкету до 14.12.2026. Можна перервати й продовжити пізніше — дані зберігаються автоматично.</p>
    <p style="margin:20px 0 8px;font-weight:600" aria-live="polite">Крок 2 з 4 · Освіта і досвід</p>
    <ol class="pstep" aria-label="Кроки анкети"><li class="done">1. Особисті дані<span class="sr"> (заповнено)</span></li><li class="cur" aria-current="step">2. Освіта і досвід</li><li>3. Сім'я і контакти</li><li>4. Згоди</li></ol>
    <form class="fstack" id="pf" novalidate>
      <div class="frow"><div class="field"><label for="p1">Навчальний заклад<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="p1" value="Полтавський аграрний університет (вигадано)"></div></div><div class="field"><label for="p2">Рік закінчення</label><div class="input"><input id="p2" value="2016" inputmode="numeric"></div></div></div>
      <div class="field"><label for="p4">Останнє місце роботи<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="p4" aria-required="true" aria-describedby="p4e"></div><span class="err" id="p4e" hidden></span></div>
      <div class="field"><label for="p6">Причина зміни роботи</label><div class="input ta"><textarea id="p6"></textarea></div><span class="hint">Коротко, 1–2 речення</span></div>
      <div style="display:flex;align-items:center;gap:8px;padding-top:16px;border-top:1px solid var(--ui-line)"><span class="saved sub">${ic('check')} Збережено о 21:14</span><span style="flex:1"></span><button class="btn" type="button" data-demo="Попередній крок">Назад</button><button class="btn primary" type="submit">Далі</button></div>
    </form><p class="sub" style="margin-top:24px">Питання щодо анкети: hr@example.com · <a href="#portal/expired">Як виглядає застаріле посилання</a></p></main>`}</div>`,
  bind: arg => { const f = $('#pf'); if (!f) return; f.onsubmit = e => { e.preventDefault(); const i = $('#p4'), er = $('#p4e'); const bad = i.value.trim().length < 2; er.hidden = !bad; er.innerHTML = bad ? ic('alert') + 'Вкажіть останнє місце роботи або «немає»' : ''; i.closest('.input').classList.toggle('invalid', bad); i.setAttribute('aria-invalid', bad); if (bad) i.focus(); else toast('Демо: перехід до кроку 3'); }; } };

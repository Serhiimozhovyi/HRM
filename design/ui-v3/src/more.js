/* ---------- Звіти, розвиток, налаштування, портал кандидата ---------- */
/* Графіки: одна серія, колір акценту, підказка на наведення і фокус, таблиця даних */
function chartSvg(box, { data, unit = '', kind = 'bar', yMax, fmtV = v => String(v).replace('.', ',') }) {
  const W = Math.max(320, box.clientWidth), Hh = 240, P = { l: 40, r: 16, t: 16, b: 32 };
  const vals = data.map(d => d[1]).filter(v => v != null); const max = yMax || Math.ceil(Math.max(...vals) * 1.15);
  const iw = W - P.l - P.r, ih = Hh - P.t - P.b, step = iw / data.length;
  const y = v => P.t + ih - v / max * ih, x = i => P.l + step * i + step / 2;
  const ticks = [0, .25, .5, .75, 1].map(f => Math.round(max * f * 10) / 10);
  let g = ticks.map(t => `<line class="grid" x1="${P.l}" x2="${W - P.r}" y1="${y(t)}" y2="${y(t)}"/><text class="axis" x="${P.l - 8}" y="${y(t) + 4}" text-anchor="end">${fmtV(t)}</text>`).join('');
  g += data.map((d, i) => `<text class="axis" x="${x(i)}" y="${Hh - 10}" text-anchor="middle">${d[0]}</text>`).join('');
  if (kind === 'bar') {
    const bw = Math.min(24, step * .6);
    g += data.map((d, i) => d[1] == null ? `<text class="axis" x="${x(i)}" y="${y(0) - 6}" text-anchor="middle">н/д</text>`
      : `<path class="bar" tabindex="0" role="img" aria-label="${d[0]}: ${fmtV(d[1])}${unit}${d[2] ? ', ' + d[2] : ''}" data-tip="<b>${d[0]}</b><br>${fmtV(d[1])}${unit}${d[2] ? '<br>' + d[2] : ''}" d="M${x(i) - bw / 2},${y(0)} V${y(d[1]) + 4} q0,-4 4,-4 h${bw - 8} q4,0 4,4 V${y(0)} Z"/>`).join('');
  } else {
    const pts = data.map((d, i) => d[1] == null ? null : [x(i), y(d[1])]);
    const path = pts.reduce((a, p, i) => p ? a + (a && pts[i - 1] ? ' L' : ' M') + p.join(',') : a, '');
    g += `<path class="line" d="${path}"/>` + data.map((d, i) => d[1] == null ? '' : `<circle class="dot" cx="${x(i)}" cy="${y(d[1])}" r="4" tabindex="0" role="img" aria-label="${d[0]}: ${fmtV(d[1])}${unit}${d[2] ? ', ' + d[2] : ''}" data-tip="<b>${d[0]}</b><br>${fmtV(d[1])}${unit}${d[2] ? '<br>' + d[2] : ''}" ${d[2] ? 'style="fill:var(--ui-bg);stroke:var(--ui-chart-a)"' : ''}/>`).join('');
  }
  box.innerHTML = `<svg viewBox="0 0 ${W} ${Hh}" width="${W}" height="${Hh}" aria-hidden="false" role="group">${g}</svg>`;
  $$('[data-tip]', box).forEach(m => { const on = () => tipAt(m, m.dataset.tip); m.onmouseenter = on; m.onfocus = on; m.onmouseleave = tipOff; m.onblur = tipOff; });
}
const dataTable = (cap, head, rows) => `<details class="dtable"><summary>Таблиця даних: ${cap}</summary><div class="tablewrap"><table class="dt"><caption class="sr">${cap}</caption><thead><tr>${head.map((h, i) => `<th class="${i ? 'num' : ''}">${h}</th>`).join('')}</tr></thead><tbody>${rows.map(r => `<tr class="nolink">${r.map((c, i) => `<td class="${i ? 'num' : ''}">${c ?? dash}</td>`).join('')}</tr>`).join('')}</tbody></table></div></details>`;
const kpiBox = (k, v, def, extra = '') => `<div class="kpi"><span class="k">${k}</span><span class="vr"><span class="v">${v}</span><span class="sp"></span>${extra}</span><span class="def">${def}</span></div>`;
const REP = {
  hiring: { t: 'Підбір', data: FSTAGES.map((s, i) => [s.replace('Співбесіда з керівником', 'Співб. з кер.').replace('Співбесіда HR', 'Співб. HR'), [2, 4, 6, 9, 8, 3][i]]),
    kpis: () => kpiBox('Медіана до оффера', '34 <small>дн</small>', 'Від відгуку до оффера, медіана за 90 днів') + kpiBox('Відкриті вакансії', VAC.length, 'Статус «Активна» на сьогодні') + kpiBox('Понад строк етапу', H.filter(overSla).length + ' <small>наймів</small>', 'Днів на етапі більше за строк (припущення, Q-111)'),
    chart: 'Медіана днів на етапі', unit: ' дн', def: 'Медіана днів, які найм перебуває на етапі, за наймами, що вийшли з етапу за 90 днів.' },
  turnover: { t: 'Плинність', data: ['Січ', 'Лют', 'Бер', 'Кві', 'Тра', 'Чер', 'Лип', 'Сер', 'Вер', 'Жов', 'Лис', 'Гру'].map((m, i) => [m, [1.2, 1.0, 1.4, 1.8, 2.1, 1.6, 1.3, 1.5, 1.9, 1.4, 1.1, 0.6][i], i === 11 ? 'неповні дані' : '']),
    kpis: () => kpiBox('Плинність за 12 міс', '17,3 <small>%</small>', 'Добровільні звільнення ÷ середня чисельність × 100') + kpiBox('Середня чисельність', '412', 'Середнє за місяці, з 1С') + kpiBox('Добровільні звільнення', '71', 'Причина «власне бажання»'),
    chart: 'Плинність за місяць', unit: ' %', kind: 'line', def: 'Добровільні звільнення за місяць ÷ середня чисельність за місяць × 100. Визначення — питання Q-108.', banner: `<div class="banner warn" role="status">${ic('cloud')}<span><b>Грудень неповний.</b> Імпорт з 1С завантажено для 4 з 7 підрозділів; точку позначено порожнім маркером.</span></div>` },
  adapt: { t: 'Адаптація', data: [['Лип', 86, '14 новачків'], ['Сер', 78, '9 новачків'], ['Вер', 91, '11 новачків'], ['Жов', 67, '6 новачків'], ['Лис', null, '0 новачків'], ['Гру', 50, '2 новачки']],
    kpis: () => kpiBox('Пройшли випробувальний', '81 <small>%</small>', 'Когорта = місяць виходу; частка тих, хто пройшов випробувальний') + kpiBox('Новачків у когортах', '42', 'Липень – грудень 2026') + kpiBox('Листопад', '—', 'Новачків 0: показник не рахується, бо немає знаменника'),
    chart: 'Частка, що пройшли випробувальний, за когортою', unit: ' %', yMax: 100, def: 'Когорта — місяць виходу. Порожня когорта позначена «н/д», а не нулем.' },
};
ROUTES.reports = { roles: ['hr'], crumbs: 'Звіти', render: (arg) => { const tab = REP[arg] ? arg : 'hiring';
    return `<section class="page"><div class="ph"><div><h1>Звіти</h1><p class="desc">Аналітика підбору, плинності й адаптації · дані на 10.12.2026, 13:00</p></div><span class="sp"></span><button class="btn" type="button" data-demo="Експорт у Excel">Експорт</button></div>
    ${views(Object.entries(REP).map(([k, r]) => [k, r.t]), tab, 'Звіти', 'rtabs')}<div id="rtabs-panel" role="tabpanel" aria-labelledby="tab-rtabs-${tab}">
    ${REP[tab].banner || ''}<div class="kpirow">${REP[tab].kpis()}</div>
    <figure class="chart"><figcaption><b>${REP[tab].chart}</b><span class="sp"></span><span>${REP[tab].unit.trim()}</span></figcaption><div id="chartBox"></div><p class="def">${REP[tab].def}</p></figure>
    <div style="margin-top:16px">${dataTable(REP[tab].chart, ['Період / етап', 'Значення', 'Примітка'], REP[tab].data.map(d => [d[0], d[1] == null ? null : String(d[1]).replace('.', ',') + REP[tab].unit, d[2] || '']))}</div></div></section>`; },
  bind: arg => { const tab = REP[arg] ? arg : 'hiring'; const r = REP[tab];
    bindTabs($('#rtabs'), (v, kb) => { location.hash = href('reports', v); if (kb) setTimeout(() => $(`#tab-rtabs-${v}`).focus(), 30); });
    chartSvg($('#chartBox'), { data: r.data, unit: r.unit, kind: r.kind || 'bar', yMax: r.yMax }); } };

/* Розвиток: оцінювання, ІПР, навчання */
const DEV = {
  eval: { t: 'Оцінювання', rows: [['Тарас Мирошник', 'Річне 2026', bd('Самооцінка подана', 'acc'), '15.12.2026'], ['Максим Лисенко', 'Річне 2026', bd('Чекає керівника', 'warn'), '15.12.2026'], ['Марта Гнатюк', 'Кінець випробувального', bd('Заплановано', ''), '28.02.2027'], ['Наталія Шевчук', 'Річне 2026', bd('Завершено', 'ok'), '01.12.2026']], head: ['Працівник', 'Цикл', 'Статус', 'Строк'],
    note: 'Хто бачить результати оцінювання — відкрите питання (Q-110). У прототипі: працівник, його керівник і HR.' },
  idp: { t: 'ІПР', rows: [['Тарас Мирошник', 'Рости до головного агронома', '2 з 4 цілей', bd('Погоджено', 'ok')], ['Олена Ярова', 'Опанувати 1С: ЗУП', '0 з 3 цілей', bd('Чекає погодження', 'warn')], ['Марта Гнатюк', 'План на випробувальний', '1 з 3 цілей', bd('Чернетка', '')]], head: ['Працівник', 'Мета', 'Прогрес', 'Статус'],
    note: 'Хто погоджує ІПР — відкрите питання (Q-110). У прототипі: керівник.' },
  learn: { t: 'Навчання', rows: [['Охорона праці (щорічне)', 'Обов\'язковий', '11 з 13', '20.12.2026'], ['Облік ТМЦ у компанії', 'Для бухгалтерії', '3 з 4', '—'], ['Перша допомога', 'Обов\'язковий', '9 з 13', '31.01.2027']], head: ['Курс', 'Тип', 'Пройшли', 'Строк'],
    note: 'Дані з LMS, оновлення щогодини.' },
};
const devTabs = () => role === 'employee' ? ['learn', 'idp'] : ['eval', 'idp', 'learn'];
ROUTES.development = { roles: ['hr', 'manager', 'employee'], crumbs: () => role === 'employee' ? 'Моє навчання' : 'Оцінювання і розвиток',
  render: arg => { const tabs = devTabs(); const tab = tabs.includes(arg) ? arg : tabs[0]; const D = DEV[tab];
    let rows = D.rows; if (role === 'employee') rows = tab === 'idp' ? D.rows.filter(r => r[0] === 'Марта Гнатюк') : D.rows.slice(0, 2);
    return `<section class="page"><div class="ph"><div><h1>${role === 'employee' ? 'Моє навчання і розвиток' : 'Оцінювання і розвиток'}</h1><p class="desc">${role === 'manager' ? 'Ваша команда' : role === 'employee' ? 'Ваші курси й індивідуальний план розвитку' : 'Уся компанія'}</p></div></div>
    ${views(tabs.map(k => [k, DEV[k].t]), tab, 'Розділи розвитку', 'dtabs')}<div id="dtabs-panel" role="tabpanel" aria-labelledby="tab-dtabs-${tab}">
    <div class="banner info">${ic('info')}<span>${D.note}</span></div>
    <div class="tablewrap"><table class="dt"><caption class="sr">${D.t}</caption><thead><tr>${D.head.map(h => `<th>${h}</th>`).join('')}</tr></thead><tbody>${rows.map(r => `<tr class="nolink">${r.map((c, i) => `<td>${i === 0 && tab !== 'learn' ? who(c) : c}</td>`).join('')}</tr>`).join('')}</tbody></table></div></div></section>`; },
  bind: () => bindTabs($('#dtabs'), (v, kb) => { location.hash = href('development', v); if (kb) setTimeout(() => $(`#tab-dtabs-${v}`).focus(), 30); }) };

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

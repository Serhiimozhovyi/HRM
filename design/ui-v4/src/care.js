/* ---------- Психологічна підтримка, військовий облік, ветерани ---------- */
/* Запис до психолога */
const SLOTS = { 'Пт 11': ['10:00', '14:00'], 'Пн 14': ['09:00', '11:00', '14:00', '16:00'], 'Вт 15': ['10:00', '15:00'], 'Ср 16': ['11:00', '13:00', '17:00'], 'Чт 17': [] };
const TAKEN = new Set(); let raceOnce = true; let booked = null;
const BK = { ps: 'Ірина Лозова', f: 'Очно, Полтава', d: 'Пн 14', s: '14:00' };
ROUTES.care = { roles: ['employee', 'psych'], parent: 'care', crumbs: 'Психологічна підтримка|Запис на консультацію', render: () => '<section class="page fill" style="max-width:960px" id="carePage"></section>',
  bind: () => { const draw = () => {
    if (booked) { $('#carePage').innerHTML = `<div class="ph"><div><h1>Ви записані</h1><p class="desc">Нагадування прийде за день і за годину до зустрічі</p></div></div>
      <div class="summary" role="status" style="max-width:560px">${props([['Коли', `${booked.d.replace('Пн', 'Понеділок,').replace('Вт', 'Вівторок,').replace('Ср', 'Середа,').replace('Пт', "П'ятниця,")} грудня, ${booked.s}`], ['Психолог', booked.ps], ['Формат', booked.f], ['Тривалість', '50 хвилин']])}</div>
      <div class="gl" style="margin-top:16px"><button class="btn" type="button" data-demo="Додати в календар">${ic('cal')}Додати в календар</button><button class="btn ghost" type="button" id="unbook">Скасувати запис</button></div>`;
      $('#unbook').onclick = () => confirmBox({ title: 'Скасувати запис?', text: 'Час звільниться для інших. Записатися знову можна будь-коли.', ok: 'Скасувати запис', danger: true, cancel: 'Залишити', onOk: () => { booked = null; draw(); toast('Запис скасовано'); } }); return; }
    const sl = (SLOTS[BK.d] || []);
    $('#carePage').innerHTML = `<div class="ph"><div><h1>Запис до психолога</h1><p class="desc">Безкоштовно для працівників компанії</p></div></div>
    <div class="banner info">${ic('lock')}<span><b>Це конфіденційно.</b> Керівник і кадрова служба не бачать, що ви записались, і не мають доступу до змісту зустрічей.</span></div>
    <div class="fsec"><div><h2 id="c1">1. Психолог</h2><p class="fdesc">Можна обрати будь-кого</p></div><div class="pick" role="radiogroup" aria-labelledby="c1">${['Ірина Лозова', 'Андрій Гордієнко'].map(n => `<button class="pickcard" type="button" role="radio" aria-checked="${BK.ps === n}" data-ps="${n}">${av(n)}<span><b>${n}</b><small>${n === 'Ірина Лозова' ? 'Тривога, стрес, адаптація' : 'Кризові стани, ветерани'}</small></span></button>`).join('')}</div></div>
    <div class="fsec"><div><h2 id="c2">2. Формат</h2></div><div><div class="seg" role="radiogroup" aria-labelledby="c2">${['Очно, Полтава', 'Онлайн'].map(f => `<button type="button" role="radio" aria-checked="${BK.f === f}" aria-pressed="${BK.f === f}" data-f="${f}" style="padding:0 14px">${f}</button>`).join('')}</div></div></div>
    <div class="fsec"><div><h2 id="c3">3. День і час</h2><p class="fdesc">Зустріч триває 50 хвилин</p></div><div class="fstack">
      <div class="days" role="radiogroup" aria-labelledby="c3">${Object.keys(SLOTS).map(d => { const free = SLOTS[d].filter(s => !TAKEN.has(d + s)).length; return `<button class="day" type="button" role="radio" aria-checked="${BK.d === d}" aria-pressed="${BK.d === d}" data-d="${d}" ${free ? '' : 'disabled'} aria-label="${d} грудня, ${free ? `вільних годин: ${free}` : 'немає вільних годин'}">${d.split(' ')[0]}<b>${d.split(' ')[1]}</b></button>`; }).join('')}</div>
      <div class="slots" role="radiogroup" aria-label="Час" id="slots">${sl.map(s => `<button class="slot" type="button" role="radio" aria-checked="${BK.s === s}" aria-pressed="${BK.s === s}" data-s="${s}" ${TAKEN.has(BK.d + s) ? 'disabled aria-label="' + s + ', зайнято"' : ''}>${s}</button>`).join('') || '<span class="sub">Немає вільних годин</span>'}</div>
      <div id="slotMsg" role="alert"></div></div></div>
    <div class="fsec" style="border-bottom:0"><div><h2>4. Про що хочете поговорити</h2><p class="fdesc">Необов'язково. Бачить лише психолог</p></div><div class="field"><label for="topic" class="sr">Тема</label><div class="input ta"><textarea id="topic"></textarea></div></div></div>
    <div class="stickybar"><span class="saved" id="bkSum">${BK.s && sl.includes(BK.s) && !TAKEN.has(BK.d + BK.s) ? `${BK.d}, ${BK.s} · ${BK.ps} · ${BK.f.toLowerCase()}` : 'Оберіть час'}</span><span class="sp"></span><button class="btn primary" type="button" id="book">Записатися</button></div>`;
    $$('[data-ps]').forEach(b => b.onclick = () => { BK.ps = b.dataset.ps; draw(); $(`[data-ps="${BK.ps}"]`).focus(); });
    $$('[data-f]').forEach(b => b.onclick = () => { BK.f = b.dataset.f; draw(); $(`[data-f="${BK.f}"]`).focus(); });
    $$('[data-d]').forEach(b => b.onclick = () => { BK.d = b.dataset.d; BK.s = null; draw(); $(`[data-d="${BK.d}"]`).focus(); });
    $$('[data-s]').forEach(b => b.onclick = () => { BK.s = b.dataset.s; draw(); $(`[data-s="${BK.s}"]`).focus(); });
    $('#book').onclick = async e => { const b = e.currentTarget; if (b.disabled) return;
      if (!BK.s || TAKEN.has(BK.d + BK.s)) { $('#slotMsg').innerHTML = `<span class="inline-alert" style="color:var(--ui-bad-ink)">${ic('alert')}Оберіть вільний час</span>`; return; }
      b.disabled = true; b.classList.add('loading'); b.setAttribute('aria-busy', 'true');
      try { await api(600); } catch { b.disabled = false; b.classList.remove('loading'); b.removeAttribute('aria-busy'); $('#slotMsg').innerHTML = `<span class="inline-alert" style="color:var(--ui-bad-ink)">${ic('alert')}Не вдалося записатися. Вибір збережено — спробуйте ще раз.</span>`; return; }
      if (raceOnce && BK.d === 'Пн 14' && BK.s === '14:00') { raceOnce = false; TAKEN.add(BK.d + BK.s); const t = BK.s; BK.s = null; draw(); $('#slotMsg').innerHTML = `<span class="inline-alert">${ic('alert')}Час ${t} щойно зайняли. Години оновлено — оберіть інший.</span>`; ($('#slots [data-s]:not([disabled])') || $('#book')).focus(); return; }
      booked = { ...BK }; draw(); $('#carePage h1').focus(); };
  }; draw(); } };

/* Розклад психолога: навігація тижнями */
const WEEKS = [{ lbl: '30 листопада – 4 грудня', days: ['Пн 30', 'Вт 1', 'Ср 2', 'Чт 3', 'Пт 4'], ev: { '3-14': 'КС-489' }, today: -1 }, { lbl: '7–11 грудня', days: ['Пн 7', 'Вт 8', 'Ср 9', 'Чт 10', 'Пт 11'], ev: { '2-10': 'КС-497', '2-16': 'КС-498', '3-11': 'КС-502', '3-14': 'КС-501' }, today: 3 }, { lbl: '14–18 грудня', days: ['Пн 14', 'Вт 15', 'Ср 16', 'Чт 17', 'Пт 18'], ev: {}, today: -1 }];
let wk = 1;
ROUTES.schedule = { roles: ['psych'], crumbs: 'Розклад', render: () => '<section class="page" id="schPage"></section>',
  bind: () => { const draw = () => { const W = WEEKS[wk]; const hrs = [9, 10, 11, 12, 13, 14, 15, 16, 17]; const n = Object.values(W.ev).filter(id => myCons().some(c => c.id === id)).length;
    $('#schPage').innerHTML = `<div class="ph"><div><h1>Розклад</h1><p class="desc">Тиждень ${W.lbl} · ${n} ${plural(n, 'консультація', 'консультації', 'консультацій')}</p></div><span class="sp"></span><button class="btn" type="button" data-demo="Робочі години">Робочі години</button></div>
    <div class="toolbar"><div class="weeknav"><button class="btn icon" type="button" id="wPrev" aria-label="Попередній тиждень" ${wk ? '' : 'disabled'}>${ic('left')}</button><b aria-live="polite">${W.lbl}</b><button class="btn icon" type="button" id="wNext" aria-label="Наступний тиждень" ${wk < WEEKS.length - 1 ? '' : 'disabled'}>${ic('right')}</button><button class="btn sm" type="button" id="wToday">Цей тиждень</button></div></div>
    ${n ? '' : `<p class="sub" style="margin-bottom:12px">На цьому тижні консультацій немає. Вільні години видно працівникам у записі.</p>`}
    <div class="week" role="table" aria-label="Розклад на тиждень ${W.lbl}"><div class="wh" role="columnheader"></div>${W.days.map((d, i) => `<div class="wh ${i === W.today ? 'today' : ''}" role="columnheader">${d}</div>`).join('')}
    ${hrs.map(h => `<div class="hr" role="rowheader">${String(h).padStart(2, '0')}:00</div>` + [0, 1, 2, 3, 4].map(d => { const id = W.ev[d + '-' + h]; const c = id && myCons().find(x => x.id === id); return `<div class="c" role="cell">${c ? `<a class="ev ${c.fmt === 'Онлайн' ? 'on' : ''}" href="${href('consultation', c.id)}" style="text-decoration:none"><b>${c.code}</b>${c.fmt} · ${c.n}-а</a>` : ''}</div>`; }).join('')).join('')}</div>`;
    $('#wPrev').onclick = () => { wk--; draw(); ($('#wPrev:not([disabled])') || $('#wNext')).focus(); }; $('#wNext').onclick = () => { wk++; draw(); ($('#wNext:not([disabled])') || $('#wPrev')).focus(); }; $('#wToday').onclick = () => { wk = 1; draw(); }; };
  draw(); } };

// Область видимості: психолог бачить лише свої консультації — однаково у списку, розкладі й за прямим посиланням
const myCons = () => CONS.filter(c => c.ps === ROLES[role].name);
// «Сервер»: імена клієнтів віддаються лише окремим запитом після запису в журнал доступу; у списках їх немає
const SECURE = (() => { const names = { 'К-0142': 'Ольга Сидоренко', 'К-0187': 'Дмитро Павленко', 'К-0093': 'Юлія Марченко', 'К-0201': 'Роман Бойко', 'К-0230': 'Ліна Кравець' };
  return { name: async id => { const c = myCons().find(x => x.id === id); if (!c) throw new Error('scope'); await api(400, 'audit'); return names[c.code]; },
    notes: async id => { const c = myCons().find(x => x.id === id); if (!c) throw new Error('scope'); await api(400, 'audit'); return CONS.some(x => x.code === c.code && x.ps === c.ps && x.notes); } }; })();
genList({ name: 'consultations', roles: ['psych'], crumbs: 'Консультації', title: 'Консультації', desc: 'Лише коди клієнтів. Ім\'я і нотатки відкриваються в картці консультації з записом у журнал.',
  views: [['all', 'Усі', () => true], ['plan', 'Заплановані', c => c.st[0] === 'Заплановано'], ['nonotes', 'Без нотаток', c => c.notes === false]], rows: myCons, id: c => c.id, search: c => c.code + ' ' + c.id, link: c => href('consultation', c.id),
  cols: [['Клієнт', c => two(`<span class="mono">${c.code}</span>`, `${c.n}-а зустріч`)], ['Коли', c => mo(c.at)], ['Формат', c => c.fmt], ['Статус', c => bd(c.st[0], c.st[1])], ['Нотатки', c => c.notes ? bd('є', 'ok') : c.notes === false ? bd('немає', 'warn') : dash]] });

ROUTES.consultation = { roles: ['psych'], parent: 'consultations', crumbs: id => `Консультації|${myCons().find(c => c.id === id).code}`,
  render: id => { const c = myCons().find(x => x.id === id); if (!c) return null;
    return `<section class="page"><div class="hero"><span class="av lg" style="background:#475569">${ic('user', 'lg')}</span><div><h1>Клієнт ${c.code}</h1><div class="meta">${bd(c.st[0], c.st[1])}<span>${c.n}-а зустріч · ${c.at} · ${c.fmt} · <span class="mono">${c.id}</span></span></div></div></div>
    <div class="banner info">${ic('lock')}<span><b>Особливо чутливі дані.</b> Картку бачите лише ви. Кожне розкриття імені й нотаток записується в журнал доступу. Після виходу з картки дані знову приховуються.</span></div>
    <div class="two"><div>
      <section class="sect" style="margin-top:0"><h3><label for="notes">Нотатки цієї зустрічі</label></h3><div class="input ta"><textarea id="notes" placeholder="Нотатки зберігаються в зашифрованому вигляді"></textarea></div></section>
      <section class="sect"><h3>Попередні нотатки</h3><div id="prevBox" class="lockcard">${ic('lock', 'lg')}<p style="margin:8px 0 0">Попередні нотатки приховано</p><div class="acts"><button class="btn" type="button" id="revealNotes">${ic('eye')}Показати попередні нотатки</button></div></div></section>
    </div><aside><div class="card"><h3>Клієнт</h3>${props([['Код', c.code, 1], ["Ім'я", `<span id="nameBox"><button class="btn ghost sm" type="button" id="revealName">${ic('eye')}Показати ім'я</button></span>`], ['Зустрічей', c.n]])}</div>
      <div class="card"><h3>Статистика<span class="sp"></span><span class="mute" style="font-weight:400">знеособлено</span></h3><p class="sub">У звіти потрапляють лише кількість і тип зустрічей, без імен і змісту.</p></div></aside></div></section>`; },
  bind: id => {
    // кожне розкриття — окремий запит; повтор стосується лише тієї кнопки, яку натиснули
    const reveal = async (btn, box, get, html, label) => { btn.disabled = true; btn.classList.add('loading'); btn.setAttribute('aria-busy', 'true'); $$('.reveal-err', box.parentElement).forEach(e => e.remove());
      try { const v = await get(id); box.innerHTML = html(v); say(`${label} показано. Перегляд записано в журнал.`); }
      catch { btn.disabled = false; btn.classList.remove('loading'); btn.removeAttribute('aria-busy'); box.insertAdjacentHTML('afterend', `<div class="reveal-err" role="alert">${ic('alert')}Не вдалося записати перегляд у журнал. Дані не показано.</div>`); } };
    $('#revealName').onclick = e => reveal(e.currentTarget, $('#nameBox'), SECURE.name, v => `<span>${esc(v)}</span>`, "Ім'я");
    $('#revealNotes').onclick = e => reveal(e.currentTarget, $('#prevBox'), SECURE.notes, has => has ? `<div style="text-align:left"><b>03.12.2026</b> — <span class="mute">Демо-заглушка. Тут буде текст нотатки психолога; у прототипі змісту консультацій немає.</span></div>` : '<p>Попередніх нотаток немає</p>', 'Попередні нотатки');
    leaving.push(() => { const n = $('#nameBox'), p = $('#prevBox'); if (n) n.innerHTML = ''; if (p) p.innerHTML = ''; }); } };

/* Військовий облік: окрема роль, перегляд картки — після запису в журнал */
const MIL = [{ id: 'ВО-1', n: 'Максим Лисенко', pos: 'Механізатор', dep: 'Гадяч', st: ['На обліку', 'ok'], doc: 'Військовий квиток', res: '31.03.2027', chk: '14.11.2026' }, { id: 'ВО-2', n: 'Петро Олійник', pos: 'Начальник дільниці', dep: 'Кременчук', st: ['Дані застарілі', 'warn'], doc: 'Тимчасове посвідчення', res: '20.12.2026', chk: '02.06.2026' },
  { id: 'ВО-3', n: 'Василь Кравченко', pos: 'Водій', dep: 'Миргород', st: ['Немає документа', 'bad'], doc: null, res: null, chk: null }, { id: 'ВО-4', n: 'Андрій Мельник', pos: 'Механізатор', dep: 'Лубни', st: ['Мобілізований', 'info'], doc: 'Військовий квиток', res: null, chk: '20.08.2026' }, { id: 'ВО-5', n: 'Сергій Ткаченко', pos: 'Водій', dep: 'Миргород', st: ['На обліку', 'ok'], doc: 'Військовий квиток', res: '30.06.2027', chk: '01.12.2026' }];
const mil = genList({ name: 'military', roles: ['military'], crumbs: 'Військовий облік', title: 'Військовий облік', desc: "Військовозобов'язані працівники, документи і звірки",
  banner: () => `<div class="banner info">${ic('lock')}<span>Розділ доступний лише ролі «Військовий облік». Кадровик його не бачить. Відкриття картки записується в журнал доступу.</span></div>`,
  views: [['all', 'Усі', () => true], ['att', 'Потребують уваги', m => /застарілі|Немає/.test(m.st[0])], ['res', 'Бронювання', m => m.res], ['mob', 'Мобілізовані', m => m.st[0] === 'Мобілізований']], rows: () => MIL, id: m => m.id, search: m => m.n + ' ' + m.dep,
  cols: [['Працівник', m => who(m.n, m.pos)], ['Підрозділ', m => m.dep, 'lo2'], ['Статус обліку', m => bd(m.st[0], m.st[1])], ['Бронювання до', m => m.res ? dueCell(m.res) : dash], ['Звірка', m => m.chk ? mo(m.chk) : dash, 'lo2']],
  peek: { body: m => `<div class="rec-head">${av(m.n, 'lg')}<div><h2 id="dTitle">${m.n}</h2><div class="meta">${bd(m.st[0], m.st[1])}<span class="sub">${m.pos}</span></div></div></div><div id="milData" aria-live="polite"><p class="sub">${ic('clock', 'mute')} Записуємо відкриття картки в журнал доступу…</p></div>`,
    foot: () => `<button class="btn" type="button" data-demo="Запросити документ">Запросити документ</button><span class="sp"></span><button class="btn primary" type="button" data-demo="Оновити дані">Оновити дані</button>`,
    bind: m => api(350, 'audit').then(() => { const b = $('#milData'); if (b && peekId === m.id) b.innerHTML = props([['Документ', m.doc || dash], ['Бронювання до', m.res || dash, 1], ['Остання звірка', m.chk || dash, 1], ['Підрозділ', m.dep]]); })
      .catch(() => { const b = $('#milData'); if (b) b.innerHTML = `<div class="reveal-err" role="alert" style="justify-content:flex-start">${ic('alert')}Не вдалося записати відкриття в журнал. Дані не показано.</div><button class="btn sm" type="button" style="margin-top:8px" onclick="openPeek(peekCtx, peekId)">Повторити</button>`; }) } });

/* Супровід ветеранів */
const VETS = [{ id: 'В-017', since: '14.10.2026', dep: 'Лубни', st: ['Активний супровід', 'acc'], next: '12.12.2026', cur: 'Галина Руденко',
    req: [{ t: 'Гнучкий графік на час реабілітації', d: '02.12.2026', st: ['на розгляді', 'warn'], act: 'Керівник підрозділу погоджує графік', who: 'Андрій Коваленко', due: '14.12.2026' }, { t: 'Консультація психолога', d: '20.11.2026', st: ['виконано', 'ok'], act: null }] },
  { id: 'В-021', since: '02.11.2026', dep: 'Гадяч', st: ['Адаптація на робочому місці', 'info'], next: '18.12.2026', cur: 'Галина Руденко',
    req: [{ t: 'Облаштування робочого місця', d: '05.12.2026', st: ['новий', ''], act: 'Супровід уточнює потребу на зустрічі', who: 'Галина Руденко', due: '18.12.2026' }] },
  { id: 'В-009', since: '05.06.2026', dep: 'Полтава Центр', st: ['Завершено', 'ok'], next: null, cur: 'Галина Руденко', req: [] }];
const vetReq = v => v.req.length ? `<div class="tasks" style="margin:0">${v.req.map(r => `<div class="task"><span class="t"><b>${r.t}</b><small>від ${r.d}${r.act ? ` · далі: ${r.act} (${r.who}, до ${r.due})` : ''}</small></span>${bd(r.st[0], r.st[1])}</div>`).join('')}</div>`
  : '<div class="card mute" style="font-size:13px">Запитів немає. Новий запит ветеран подає через супровідника або HR.</div>';
const COORD = ['Андрій Гордієнко (психолог)', 'Оксана Кадрова (HR)', 'Наталія Коваль (HR-бізнес-партнер)'];
const vets = genList({ name: 'veterans', roles: ['vet'], crumbs: 'Супровід ветеранів', title: 'Супровід ветеранів', desc: 'Лише коди. Хто веде супровід і які поля потрібні — відкрите питання до замовника (Q-109).',
  views: [['act', 'Активні', v => v.st[0] !== 'Завершено'], ['done', 'Завершені', v => v.st[0] === 'Завершено']], rows: () => VETS, id: v => v.id, search: v => v.id + ' ' + v.dep,
  cols: [['Код', v => two(`<span class="mono">${v.id}</span>`, `з ${v.since}`)], ['Підрозділ', v => v.dep], ['Етап', v => bd(v.st[0], v.st[1])], ['Наступна зустріч', v => v.next ? dueCell(v.next) : dash], ['Відкриті запити', v => v.req.filter(r => r.act).length || dash, 'num'], ['Веде', v => v.cur, 'lo2']],
  peek: { body: v => `<div class="rec-head"><div><h2 id="dTitle">Ветеран ${v.id}</h2><div class="meta">${bd(v.st[0], v.st[1])}<span class="sub">${v.dep}</span></div></div></div>${props([['Супровід з', v.since, 1], ['Наступна зустріч', v.next || dash, 1], ['Веде', v.cur]])}<section class="sect"><h3>Запити і наступні дії ${bd(v.req.length, 'plain')}</h3>${vetReq(v)}</section><p class="def">Хто веде супровід, які поля й дії потрібні — відкрите питання (Q-109). Наступні дії — припущення прототипу; API для супроводу ще немає.</p>`,
    foot: v => v.st[0] === 'Завершено' ? '<span class="sp"></span>' : `<span class="sp"></span><button class="btn primary" type="button" id="vHand">Передати супровід</button>`,
    bind: v => { const b = $('#vHand'); if (!b) return; b.onclick = () => dialog({ title: `Передати супровід ${v.id}`, body: `<div class="field" style="margin-top:12px"><label for="vTo">Кому передати<span class="req" aria-hidden="true">*</span></label><div class="input"><select id="vTo"><option value="">Оберіть</option>${COORD.map(c => `<option>${c}</option>`).join('')}</select></div><span class="err" id="vTo-e" hidden></span></div><div id="vSum" style="margin-top:12px"></div>`,
      foot: `<button class="btn" type="button" data-cancel>Скасувати</button><button class="btn primary" type="button" id="vGo">Далі</button>`,
      onOpen: (el, close) => { let step = 1; $('#vGo', el).onclick = () => { const to = $('#vTo', el).value;
        if (!to) { const e = $('#vTo-e', el); e.hidden = false; e.innerHTML = ic('alert') + 'Оберіть отримувача'; $('#vTo', el).focus(); return; }
        if (step === 1) { step = 2; $('#vSum', el).innerHTML = `<div class="summary" role="status">${props([['Від', v.cur], ['Кому', `<b>${to}</b>`], ['Що передається', 'Історія зустрічей і план супроводу']])}</div>`; $('#vGo', el).textContent = 'Підтвердити передачу'; $('#vTo', el).disabled = true; $('#vGo', el).focus(); return; }
        v.cur = to.split(' (')[0]; close(true); vets.refresh(); closePeek(); toast(`Супровід ${v.id} передано: ${v.cur}`); }; } }); } } });

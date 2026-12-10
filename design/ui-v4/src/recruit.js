/* ---------- Підбір: вакансії, воронка, найм, заявки, вхідні ---------- */
const MGR_VAC = ['V-21', 'V-24'];
const vacVisible = v => role === 'hr' || (role === 'manager' && MGR_VAC.includes(v.id));
const cand = id => C.find(c => c.id === id);
const hireOk = h => h && vacVisible(VAC.find(v => v.id === h.vid));
const overSla = h => h.in > SLA[h.stg];

// зміна етапу: підтвердження → оптимістично → повний відкат при збої; конфлікт версії → фактичний етап з сервера
function changeStage(h, to, redraw) {
  if (to === h.stg) return;
  if (h.busy) { toast('Попередня зміна етапу ще зберігається. Зачекайте кілька секунд.', 'info'); return; }
  if (h.closed) { toast(`Найм ${h.id} закрито: ${h.closed.toLowerCase()}. Етап змінити не можна.`, 'info'); return; }
  const c = cand(h.cid), from = h.stg, fwd = to > from;
  confirmBox({ title: `Перевести на етап «${FSTAGES[to]}»?`, text: `${esc(c.n)} · найм <span class="mono">${h.id}</span>: «${FSTAGES[from]}» → «${FSTAGES[to]}».`,
    extra: `<label style="display:flex;gap:8px;align-items:center;margin-top:12px;font-size:13px"><input type="checkbox" id="sendMail" ${fwd ? 'checked' : ''}>Поставити в чергу лист кандидату за шаблоном етапу</label>`,
    ok: 'Перевести',
    onOk: el => {
      const mail = $('#sendMail', el).checked;
      const prev = { stg: h.stg, in: h.in, since: h.since }; // знімок для повного відкату (етап, дата входу, дні, прострочення)
      h.stg = to; h.in = 0; h.since = fmt(TODAY); h.busy = true; redraw(); say(`${c.n}: етап «${FSTAGES[to]}», зберігаємо`);
      const done = () => { h.busy = false; redraw(); };
      wait(600).then(() => {
        if (FAIL.conflict) { // сервер відповів 409: найм уже змінив інший користувач — показуємо фактичний стан
          const actual = Math.min(FSTAGES.length - 1, Math.max(0, prev.stg === 0 ? 1 : prev.stg - 1));
          Object.assign(h, { stg: actual, in: 0, since: fmt(TODAY) }); done();
          toast(`Найм ${h.id} щойно змінила Наталія Коваль: зараз етап «${FSTAGES[actual]}». Вашу зміну не збережено — перевірте й повторіть за потреби.`, 'alert');
          return;
        }
        if (FAIL.server) throw new Error('server');
        done(); toast(`${c.n} — «${FSTAGES[to]}»${mail ? ', лист поставлено в чергу' : ''}`);
      }).catch(() => { Object.assign(h, prev); done(); toast(`Не вдалося змінити етап. Найм повернуто в «${FSTAGES[prev.stg]}», ${prev.in} дн на етапі.`, 'alert', 'Повторити', () => changeStage(h, to, redraw)); });
    } });
}
function stageMenu(btn, h, redraw) { menu(btn, FSTAGES.map((s, i) => ({ v: i, t: s, checked: i === h.stg })), v => changeStage(h, +v, redraw)); }

/* Вакансії */
genList({ name: 'vacancies', roles: ['hr', 'manager'], crumbs: 'Підбір|Вакансії', title: 'Вакансії', desc: 'Відкриті вакансії та їхні воронки. Рядок відкриває воронку саме цієї вакансії.',
  views: [['open', 'Відкриті', v => true], ['mine', 'Мої', v => v.rec === 'Оксана Кадрова'], ['old', 'Понад 60 днів', v => v.open > 60]],
  rows: () => VAC.filter(vacVisible), id: v => v.id, search: v => v.t + ' ' + v.dep + ' ' + v.id, link: v => href('vacancy', v.id), ph: 'Назва, підрозділ або ID',
  cols: [['Вакансія', v => `<a href="${href('vacancy', v.id)}" class="cell2" style="color:inherit;text-decoration:none"><b style="font-weight:500">${v.t}</b><small>${v.dep} · ${v.rate} ${plural(v.rate, 'ставка', 'ставки', 'ставок')} · <span class="mono">${v.id}</span></small></a>`],
    ['Рекрутер', v => who(v.rec)], ['У воронці', v => H.filter(h => h.vid === v.id && !h.closed).length, 'num'],
    ['Понад строк', v => { const n = H.filter(h => h.vid === v.id && !h.closed && overSla(h)).length; return n ? bd(`${n} ${plural(n, 'найм', 'найми', 'наймів')}`, 'warn') : dash; }],
    ['Днів відкрита', v => v.open, 'num'], ['Статус', v => bd(v.st[0], v.st[1])]] });

/* Воронка вакансії */
ROUTES.vacancy = { roles: ['hr', 'manager'], parent: 'vacancies', crumbs: id => `Підбір|Вакансії|${VAC.find(v => v.id === id).t}`,
  render: id => { const v = VAC.find(x => x.id === id); if (!v || !vacVisible(v)) return null; const hs = H.filter(h => h.vid === id);
    return `<section class="page"><div class="hero"><div><h1>${v.t}</h1><div class="meta">${bd(v.st[0], v.st[1])}<span>${v.dep} · ${v.rate} ${plural(v.rate, 'ставка', 'ставки', 'ставок')} · відкрита ${v.open} дн · <span class="mono">${v.id}</span></span></div></div><span class="sp"></span>
      <button class="btn" type="button" data-demo="Поділитися воронкою">Поділитися з керівником</button>${role === 'hr' ? `<button class="btn primary" type="button" onclick="newCandidate()">${ic('plus')}Новий кандидат</button>` : ''}</div>
      ${views([['board', 'Воронка', hs.filter(h => !h.closed).length], ['about', 'Опис'], ['team', 'Команда найму']], 'board', 'Розділи вакансії', 'vtabs')}
      <div id="vtabs-panel" role="tabpanel" aria-labelledby="tab-vtabs-board"><div id="vbody"></div></div></section>`; },
  bind: (id, q) => {
    const hs = () => H.filter(h => h.vid === id && !h.closed);
    const ctx = { ids: () => FSTAGES.flatMap((_, s) => hs().filter(h => h.stg === s)).map(h => h.id), body: hireBody, full: hid => href('application', hid),
      foot: hid => `<span class="sp"></span><button class="btn primary" type="button" id="pkStage" aria-haspopup="menu" aria-expanded="false" data-label="Змінити етап">Змінити етап${ic('down')}</button>`,
      onOpen: hid => { const b = $('#pkStage'); if (b) b.onclick = () => stageMenu(b, H.find(h => h.id === hid), () => { draw(); openPeek(ctx, hid); }); } };
    const draw = () => {
      const tab = $('#vtabs [aria-selected=true]').dataset.v; const box = $('#vbody');
      if (tab !== 'board') { box.innerHTML = tab === 'about' ? `<div class="card" style="max-width:720px">${props([['Підрозділ', VAC.find(v => v.id === id).dep], ['Рекрутер', VAC.find(v => v.id === id).rec], ['Керівник', 'Олег Савчук'], ['Строки етапів', FSTAGES.map((s, i) => `${s} — ${SLA[i]} дн`).join('<br>')]])}<p class="def" style="margin-top:12px">Строки етапів — припущення прототипу (питання Q-111).</p></div>` : `<div class="card" style="max-width:720px">${props([['Рекрутер', 'Оксана Кадрова'], ['Керівник', 'Олег Савчук'], ['Співбесіда', 'Наталія Коваль (HR), Олег Савчук']])}</div>`; return; }
      const list = hs();
      box.innerHTML = `<div class="toolbar"><span class="sub">${list.length} ${plural(list.length, 'найм', 'найми', 'наймів')} · перетягніть картку або натисніть «Змінити етап»</span><span class="sp"></span><span class="sub">${ic('clock', 'mute')} понад строк етапу: ${list.filter(overSla).length}</span></div>
      <div class="board"><div class="kanban" style="--cols:${FSTAGES.length}">${FSTAGES.map((s, i) => { const items = list.filter(h => h.stg === i);
        return `<section class="kcol" data-stage="${i}" aria-labelledby="lane${i}"><header><span id="lane${i}">${s}</span><span class="n">${items.length}</span><span class="sp" style="flex:1"></span><span class="mute" style="font-size:11px;font-weight:400">${SLA[i]} дн</span></header>
        ${items.length ? items.map(h => { const c = cand(h.cid);
          return `<article class="kcard${h.busy ? ' busy' : ''}" draggable="${!h.busy}" data-id="${h.id}" aria-label="${esc(c.n)}, ${s}" ${h.busy ? 'aria-busy="true"' : ''}><div class="khead"><button class="open" type="button" data-open="${h.id}"><b>${esc(c.n)}</b></button><span class="hid">${h.id}</span></div>
          <div class="r"><span class="mute" style="font-size:12px">${h.busy ? 'Зберігаємо…' : `${h.in} дн на етапі`}</span><span class="sp" style="flex:1"></span>${overSla(h) ? bd('понад строк', 'warn') : ''}${h.ai ? bd('ШІ ' + h.ai, 'ai plain') : ''}</div>
          <div class="acts"><button class="btn sm" type="button" data-stage-btn="${h.id}" aria-haspopup="menu" aria-expanded="false" data-label="Змінити етап" ${h.busy ? 'disabled' : ''}>Змінити етап${ic('down')}</button></div></article>`; }).join('') : '<div class="kempty">Немає наймів</div>'}</section>`; }).join('')}</div></div>`;
      $$('#vbody [data-open]').forEach(b => b.onclick = () => openPeek(ctx, b.dataset.open, b.closest('.kcard')));
      $$('#vbody [data-stage-btn]').forEach(b => b.onclick = () => stageMenu(b, H.find(h => h.id === b.dataset.stageBtn), draw));
      // перетягування
      $$('#vbody .kcard').forEach(k => { k.ondragstart = e => { e.dataTransfer.setData('text/plain', k.dataset.id); k.setAttribute('aria-grabbed', 'true'); }; k.ondragend = () => k.removeAttribute('aria-grabbed'); });
      $$('#vbody .kcol').forEach(col => { col.ondragover = e => { e.preventDefault(); col.classList.add('drop'); }; col.ondragleave = () => col.classList.remove('drop');
        col.ondrop = e => { e.preventDefault(); col.classList.remove('drop'); const h = H.find(x => x.id === e.dataTransfer.getData('text/plain')); if (h) changeStage(h, +col.dataset.stage, draw); }; });
    };
    bindTabs($('#vtabs'), (v, kb) => { $$('#vtabs [role=tab]').forEach(t => { t.setAttribute('aria-selected', t.dataset.v === v); t.tabIndex = t.dataset.v === v ? 0 : -1; }); $('#vtabs-panel').setAttribute('aria-labelledby', 'tab-vtabs-' + v); draw(); });
    draw();
    if (q.peek) openPeek(ctx, q.peek, $(`#vbody [data-id="${CSS.escape(q.peek)}"]`));
  } };
function hireBody(hid) {
  const h = H.find(x => x.id === hid); if (!hireOk(h)) return null; const c = cand(h.cid), v = VAC.find(x => x.id === h.vid);
  const others = H.filter(x => x.cid === h.cid && x.id !== h.id && hireOk(x));
  return `<div class="rec-head">${av(c.n, 'lg')}<div style="min-width:0"><h2 id="dTitle">${esc(c.n)}</h2><div class="meta">${h.closed ? bd('Закрито', '') : bd(FSTAGES[h.stg], 'acc')}<span class="sub">${v.t} · <span class="mono">${h.id}</span></span></div></div></div>
  ${h.closed ? `<div class="banner" role="status" style="margin-bottom:12px">${ic('info')}<span>Найм закрито: ${h.closed.toLowerCase()}. Останній етап — «${FSTAGES[h.stg]}».</span></div>` : ''}
  ${stagesBar(h.stg)}
  <div style="margin-top:16px">${props([['На етапі', `${h.in} дн з ${SLA[h.stg]} ${overSla(h) ? bd('понад строк', 'warn') : ''}`], ['Email', c.e ? esc(c.e) : dash], ['Телефон', role === 'hr' ? (c.ph.join('<br>') || dash) : '<span class="mute">видно рекрутеру</span>', role === 'hr'], ['Джерело', c.s]])}</div>
  ${others.length ? `<section class="sect"><h3>Інші найми цього кандидата</h3>${others.map(o => `<div class="card" style="margin-bottom:8px;font-size:13px"><b style="font-weight:600">${VAC.find(x => x.id === o.vid).t}</b> · <span class="mono">${o.id}</span> · ${FSTAGES[o.stg]} <a href="${href('application', o.id)}" style="float:right">Відкрити</a></div>`).join('')}<p class="def">Найми незалежні: зміна етапу тут не впливає на інші.</p></section>` : ''}
  <section class="sect"><h3>Останні події</h3>${tl([['right', `Етап <b>${FSTAGES[h.stg]}</b>`, `Оксана Кадрова · ${h.since}`], ['plus', `Відгук з <b>${c.s}</b>`, `Система · ${c.added}`]])}</section>`;
}

/* Картка найму (сторінка) */
ROUTES.application = { roles: ['hr', 'manager'], parent: 'vacancies', crumbs: hid => { const h = H.find(x => x.id === hid); return `Підбір|Вакансії|${VAC.find(v => v.id === h.vid).t}|${cand(h.cid).n}`; },
  render: hid => { const h = H.find(x => x.id === hid); if (!hireOk(h)) return null; return `<section class="page" id="appPage"></section>`; },
  bind: hid => {
    const h = H.find(x => x.id === hid);
    const draw = () => { const c = cand(h.cid), v = VAC.find(x => x.id === h.vid); const others = H.filter(x => x.cid === h.cid && x.id !== h.id && hireOk(x));
      $('#appPage').innerHTML = `<div class="rechero">${av(c.n, 'lg')}<div><h1>${esc(c.n)}</h1><div class="meta">${h.closed ? bd('Закрито', '') : bd(FSTAGES[h.stg], 'acc')}<span class="mute" style="font-size:13px"><a href="${href('vacancy', v.id)}">${v.t}</a> · ${v.dep} · найм <span class="mono">${h.id}</span> · на етапі ${h.in} дн</span></div></div><span class="sp"></span>
        <button class="btn" type="button" data-demo="Лист кандидату">${ic('mail')}Лист</button><button class="btn" type="button" data-demo="Запланувати зустріч">${ic('cal')}Запланувати</button>
        ${h.closed ? '' : `<button class="btn primary" type="button" id="appStage" aria-haspopup="menu" aria-expanded="false" data-label="Змінити етап" ${h.busy ? 'disabled' : ''}>Змінити етап${ic('down')}</button>`}</div>
        <ol class="pipeline" aria-label="Етапи найму">${FSTAGES.map((s, i) => `<li class="${i < h.stg ? 'done' : ''}" ${i === h.stg ? 'aria-current="step"' : ''}>${i < h.stg ? ic('check') : ''}${s}${i === h.stg ? '<span class="sr"> (поточний)</span>' : ''}</li>`).join('')}</ol>
        <div class="detail"><div>
          ${h.closed ? `<div class="banner" role="status">${ic('info')}<span>Найм закрито: ${h.closed.toLowerCase()}. Останній етап — «${FSTAGES[h.stg]}». Щоб продовжити, поверніть кандидата з резерву й додайте на вакансію знову.</span></div>` : ''}
          ${!h.closed && overSla(h) ? `<div class="banner warn" role="status">${ic('clock')}<span>На етапі «${FSTAGES[h.stg]}» ${h.in} дн при строку ${SLA[h.stg]} дн.</span></div>` : ''}
          <div class="banner ai">${ic('spark')}<span><b>Підсумок ШІ.</b> Досвід відповідає вакансії; варто уточнити готовність до роз'їздів між полями.</span></div>
          <section class="sect"><h3>Активність</h3>${tl([['right', `Переведено на етап <b>${FSTAGES[h.stg]}</b>`, `Оксана Кадрова · ${h.since}`], ['msg', '<b>Оцінка HR:</b> 4 з 5', 'Наталія Коваль · 08.12.2026'], ['plus', `Відгук з <b>${c.s}</b>`, `Система · ${c.added}`]])}</section>
        </div><aside>
          <div class="card"><h3>Контакти</h3>${props([['Email', c.e ? esc(c.e) : dash], ['Телефон', role === 'hr' ? (c.ph.join('<br>') || dash) : '<span class="mute">видно рекрутеру</span>'], ['Місто', c.c ? esc(c.c) : dash], ['Джерело', bd(c.s, 'plain')]])}</div>
          <div class="card"><h3>Інші найми</h3>${others.length ? others.map(o => `<div style="font-size:13px;margin-bottom:6px"><a href="${href('application', o.id)}">${VAC.find(x => x.id === o.vid).t}</a> · <span class="mono">${o.id}</span><br><span class="mute">${FSTAGES[o.stg]} · незалежний найм</span></div>`).join('') : '<p class="sub">Немає</p>'}</div>
          <div class="card"><h3>Вакансія</h3>${props([['Рекрутер', v.rec], ['Керівник', 'Олег Савчук'], ['Відкрита', v.open + ' дн']])}</div>
        </aside></div>`;
      const as = $('#appStage'); if (as) as.onclick = e => stageMenu(e.currentTarget, h, draw);
    };
    draw();
  } };

/* Заявки на підбір */
const reqWho = r => r.st === 'wait' ? `Очікує рішення ${r.who}` : r.st === 'no' ? 'Відхилено з коментарем' : r.st === 'draft' ? 'Не надіслано' : '';
const canDecide = r => role === 'hr' && r.st === 'wait' && r.who === 'HR';
function decideReq(r, ok, after) {
  const apply = (cmt) => { const prev = { st: r.st, who: r.who, cmt: r.cmt }; r.st = ok ? 'ok' : 'no'; r.who = ''; if (cmt) r.cmt = cmt; after(); renderNav();
    api(500).then(() => toast(ok ? `Заявку ${r.id} погоджено` : `Заявку ${r.id} відхилено`)).catch(() => { Object.assign(r, prev); if (prev.cmt === undefined) delete r.cmt; after(); renderNav(); toast(`Не вдалося зберегти рішення щодо ${r.id}. Заявка знову чекає на вас.`, 'alert'); }); };
  if (ok) apply(); else commentBox({ title: `Відхилити заявку ${r.id}?`, text: 'Автор побачить ваш коментар і зможе виправити заявку.', ok: 'Відхилити', danger: true, onOk: apply });
}
const reqPeek = r => `<div class="rec-head"><div style="min-width:0"><h2 id="dTitle">${r.t}</h2><div class="meta">${bd(REQ_ST[r.st][0], REQ_ST[r.st][1])}<span class="sub mono">${r.id}</span></div></div></div>
  ${props([['Підрозділ', r.dep], ['Ставок', r.n], ['Підстава', r.sub], ['Автор', r.au], ['Створено', r.d, 1]])}
  ${r.cmt ? `<div class="banner bad" style="margin-top:16px">${ic('msg')}<span><b>Коментар:</b> ${esc(r.cmt)}</span></div>` : ''}
  <section class="sect"><h3>Погодження</h3>${tl([['check', '<b>Керівник підрозділу</b> — погоджено', `${r.au} · ${r.d}`],
    [r.st === 'wait' && r.who === 'HR' ? 'clock' : r.st === 'draft' ? 'clock' : r.st === 'no' ? 'x' : 'check', `<b>HR-бізнес-партнер</b> — ${r.st === 'draft' ? 'ще не надіслано' : r.st === 'wait' && r.who === 'HR' ? 'очікує рішення' : r.st === 'no' ? 'відхилено' : 'погоджено'}`, 'Оксана Кадрова'],
    [r.st === 'wait' && r.who !== 'HR' ? 'clock' : r.st === 'ok' || r.st === 'open' ? 'check' : 'clock', `<b>Фінансовий контролер</b> — ${r.st === 'wait' && r.who !== 'HR' ? 'очікує рішення' : r.st === 'ok' || r.st === 'open' ? 'погоджено' : 'наступний'}`, '—']])}</section>`;
const reqList = genList({ name: 'requisitions', roles: ['hr', 'manager'], crumbs: 'Підбір|Заявки на підбір', title: 'Заявки на підбір', desc: 'Запити керівників на відкриття вакансій', primary: ['Нова заявка', '#requisition/new'],
  views: [['all', 'Усі', () => true], ['me', 'Чекають мого рішення', r => canDecide(r) || (role === 'manager' && r.st === 'no' && r.au === 'Олег Савчук')], ['mine', 'Мої', r => r.au === ROLES[role].name], ['draft', 'Чернетки', r => r.st === 'draft']],
  rows: () => REQ, id: r => r.id, search: r => r.t + ' ' + r.dep + ' ' + r.id + ' ' + r.au, ph: 'Посада, підрозділ, автор або ID',
  cols: [['Посада', r => two(r.t, `${r.sub} · <span class="mono">${r.id}</span>`)], ['Підрозділ', r => r.dep], ['Ставок', r => r.n, 'num'], ['Статус', r => `<div class="cell2">${bd(REQ_ST[r.st][0], REQ_ST[r.st][1])}${reqWho(r) ? `<small>${reqWho(r)}</small>` : ''}</div>`], ['Автор', r => r.au, 'lo2'], ['Створено', r => mo(r.d)]],
  peek: { body: reqPeek, foot: r => canDecide(r) ? `<button class="btn" type="button" id="rNo">Відхилити</button><span class="sp"></span><button class="btn primary" type="button" id="rOk">Погодити</button>` : `<span class="sp"></span><span class="sub">${reqWho(r) || 'Рішень від вас не потрібно'}</span>`,
    bind: r => { const a = () => { reqList.refresh(); openPeek(reqList.ctx(), r.id); }; const o = $('#rOk'), n = $('#rNo'); if (o) o.onclick = () => decideReq(r, true, a); if (n) n.onclick = () => decideReq(r, false, a); } } });

/* Нова заявка */
ROUTES.requisition = { roles: ['hr', 'manager'], parent: 'requisitions', crumbs: 'Підбір|Заявки на підбір|Нова заявка',
  render: arg => arg !== 'new' ? null : `<section class="page fill"><div class="ph"><div><h1>Нова заявка на підбір</h1><p class="desc">Після надсилання заявку погоджує HR-бізнес-партнер, далі фінансовий контролер</p></div></div>
  <div class="formgrid"><form class="fstack" id="rqf" novalidate>
    <div class="fsec"><div><h2>Посада</h2><p class="fdesc">Роль і місце в оргструктурі</p></div><div class="fstack">
      <div class="frow"><div class="field"><label for="f1">Посада<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="f1" aria-required="true" aria-describedby="f1e"></div><span class="err" id="f1e" hidden></span></div>
      <div class="field"><label for="f2">Підрозділ<span class="req" aria-hidden="true">*</span></label><div class="input"><select id="f2"><option>Полтава Центр</option><option>Лубни</option><option>Гадяч</option><option>Миргород</option><option>Кременчук</option></select></div></div></div>
      <div class="frow"><div class="field"><label for="f3">Кількість ставок<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="f3" inputmode="numeric" value="1" aria-required="true" aria-describedby="f3e"></div><span class="err" id="f3e" hidden></span></div>
      <div class="field"><label for="f4">Підстава</label><div class="input"><select id="f4"><option>Нова ставка</option><option>Заміна</option><option>Заміна на час декрету</option></select></div></div></div></div></div>
    <div class="fsec" style="border-bottom:0"><div><h2>Вимоги</h2><p class="fdesc">Можна згенерувати чернетку ШІ і відредагувати</p></div><div class="fstack">
      <div class="field"><label for="f7">Обов'язки й вимоги</label><div class="input ta"><textarea id="f7"></textarea></div></div><div><button class="btn ai sm" type="button" data-demo="Чернетка від ШІ">${ic('spark')}Чернетка від ШІ</button></div></div></div>
  </form><aside class="aside"><div class="card"><h3>Хто погоджує</h3>${tl([['user', '<b>HR-бізнес-партнер</b>', 'Оксана Кадрова'], ['user', '<b>Фінансовий контролер</b>', 'Петро Олійник']])}</div></aside></div>
  <div class="stickybar"><span class="saved" id="rqSaved"></span><span class="sp"></span><a class="btn ghost" href="#requisitions">Скасувати</a><button class="btn primary" type="button" id="rqSend">Надіслати на погодження</button></div></section>`,
  bind: () => {
    const err = (id, t) => { const e = $('#' + id + 'e'); e.hidden = !t; e.innerHTML = t ? ic('alert') + t : ''; $('#' + id).closest('.input').classList.toggle('invalid', !!t); $('#' + id).setAttribute('aria-invalid', !!t); };
    const vt = () => { const ok = $('#f1').value.trim().length >= 3; err('f1', ok ? '' : 'Вкажіть посаду'); return ok; };
    const vn = () => { const n = +$('#f3').value; const ok = Number.isInteger(n) && n >= 1 && n <= 50; err('f3', ok ? '' : 'Від 1 до 50 ставок'); return ok; };
    $('#f1').onblur = vt; $('#f3').onblur = vn;
    $('#rqSend').onclick = async e => { const b = e.currentTarget; if (b.disabled) return; const a = vt(), n = vn(); if (!a || !n) { $(!a ? '#f1' : '#f3').focus(); return; }
      b.disabled = true; b.classList.add('loading'); b.setAttribute('aria-busy', 'true');
      try { await api(700); } catch { b.disabled = false; b.classList.remove('loading'); b.removeAttribute('aria-busy'); $('#rqSaved').innerHTML = `<span style="color:var(--ui-bad-ink)">${ic('alert')}Не вдалося надіслати. Дані збережено, спробуйте ще раз.</span>`; return; }
      const id = 'З-' + (Math.max(...REQ.map(r => +r.id.slice(2))) + 1);
      REQ.unshift({ id, t: $('#f1').value.trim(), sub: $('#f4').value, dep: $('#f2').value, n: +$('#f3').value, st: 'wait', who: 'HR', au: ROLES[role].name, d: fmt(TODAY) });
      renderNav(); location.hash = href('requisitions', '', { peek: id }); toast(`Заявку ${id} надіслано на погодження`); };
  } };

/* Вхідні: одна дія на рядок, після рішення — наступний запис */
const TASKS_IN = {
  hr: [{ id: 'T-1', t: 'Перевірити анкету кандидата', sub: 'Наталія Коваль · розділи I–III', type: 'Задача', from: 'Система', due: '10.12.2026', go: '#questionnaires' },
    { id: 'T-2', t: 'Підготувати наказ про прийом', sub: 'Марта Гнатюк · з 14.12.2026', type: 'Задача', from: 'Оксана Кадрова', due: '12.12.2026', go: '#case/А-14' }],
  manager: [{ id: 'T-3', t: 'Погодити пункт адаптації', sub: 'Доступ до карт полів · Ігор Демченко', type: 'Погодження', from: 'Наставник', due: '07.12.2026', go: '#case/А-15' },
    { id: 'T-4', t: 'План на випробувальний термін', sub: '3–5 цілей · Марта Гнатюк', type: 'Задача', from: 'Система', due: '10.12.2026', go: '#case/А-14' },
    { id: 'T-5', t: 'Оцінити кандидата після співбесіди', sub: 'Агроном · Тарас Мирошник', type: 'Задача', from: 'Оксана Кадрова', due: '14.12.2026', go: '#application/Н-105' }],
  employee: [{ id: 'T-6', t: 'Пройти навчання «Облік ТМЦ у компанії»', sub: 'Курс у LMS · близько 3 годин', type: 'Задача', from: 'Наставник', due: '12.12.2026', go: '#myplan' }],
  military: [{ id: 'T-7', t: 'Звірити дані з ТЦК', sub: '3 працівники без актуального документа', type: 'Задача', from: 'Система', due: '20.12.2026', go: '#military' }],
  vet: [{ id: 'T-8', t: 'Зустріч супроводу', sub: 'Ветеран В-017 · через 2 дні', type: 'Задача', from: 'Система', due: '12.12.2026', go: '#veterans' }],
  psych: [],
};
const inboxItems = () => [...(role === 'hr' ? REQ.filter(canDecide).map(r => ({ id: r.id, t: 'Погодити заявку на підбір', sub: `${r.t} · ${r.n} ${plural(r.n, 'ставка', 'ставки', 'ставок')} · ${r.dep}`, type: 'Погодження', from: r.au, due: r.d, req: r })) : []), ...(TASKS_IN[role] || [])];
const dueCell = d => { const n = dayDiff(parseD(d)); return `<div class="cell2"><span class="mono">${d}</span>${n < 0 ? `<small class="over">Прострочено на ${-n} ${plural(-n, 'день', 'дні', 'днів')}</small>` : n === 0 ? '<small>сьогодні</small>' : `<small>через ${n} ${plural(n, 'день', 'дні', 'днів')}</small>`}</div>`; };
const inbox = genList({ name: 'inbox', roles: ['hr', 'manager', 'employee', 'military', 'vet', 'psych'], crumbs: 'Вхідні', title: 'Вхідні', desc: 'Усе, що чекає на вашу дію. Одна дія на рядок; після рішення відкривається наступний запис.',
  views: [['all', 'Усі', () => true], ['appr', 'Погодження', r => r.type === 'Погодження'], ['task', 'Задачі', r => r.type === 'Задача'], ['late', 'Прострочені', r => parseD(r.due) < TODAY]],
  rows: inboxItems, id: r => r.id, search: r => r.t + ' ' + r.sub, empty: ['Усе зроблено', 'Нових задач і погоджень немає. Ми повідомимо, коли щось з\'явиться.'],
  cols: [['Що зробити', r => two(r.t, r.sub)], ['Тип', r => bd(r.type, r.type === 'Погодження' ? 'acc' : '')], ['Від кого', r => r.from, 'lo2'], ['Строк', r => dueCell(r.due)],
    ['', r => r.req ? `<button class="btn sm" type="button" data-open-req="${r.id}">Розглянути</button>` : `<a class="btn sm" href="${r.go}">Відкрити</a>`, 'rowacts']],
  peek: { body: r => r.req ? reqPeek(r.req) : `<div class="rec-head"><div><h2 id="dTitle">${r.t}</h2><div class="meta">${bd(r.type)}<span class="sub">${r.sub}</span></div></div></div>${props([['Від кого', r.from], ['Строк', dueCell(r.due)]])}`,
    foot: r => r.req ? `<button class="btn" type="button" id="iNo">Відхилити</button><span class="sp"></span><button class="btn primary" type="button" id="iOk">Погодити і до наступного</button>` : `<span class="sp"></span><a class="btn primary" href="${r.go}">Відкрити</a>`,
    bind: r => { if (!r || !r.req) return; const next = () => { const ids = inbox.rows().map(x => x.id); const i = ids.indexOf(r.id); inbox.refresh(); const rest = inbox.rows();
        const n = rest[Math.min(i, rest.length - 1)];
        if (n) { openPeek(inbox.ctx(), n.id); say(`Наступний: ${n.t}`); } else { closePeek(); say('Усі погодження розглянуто'); } };
      $('#iOk').onclick = () => decideReq(r.req, true, next); $('#iNo').onclick = () => decideReq(r.req, false, next); } },
  bindRows: (box, ctx) => $$('[data-open-req]', box).forEach(b => b.onclick = () => openPeek(ctx, b.dataset.openReq, b.closest('tr'))) });

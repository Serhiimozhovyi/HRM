/* ---------- Кандидати: список на 1000 записів, курсорне завантаження ---------- */
// Сервер віддає порції за курсором (cursor → nextCursor). Загальну кількість і «усі за фільтром»
// показуємо лише тоді, коли сервер її повертає (SRV.total; у поточному API її немає).
const CS = { q: '', f: { c: [], st: [], s: [] }, view: 'all', sort: { key: 'added', dir: 'desc' }, size: 50, n: 50, more: false, total: null, seq: 0, busy: false, moreErr: false,
  sel: new Set(), allMatched: false, density: '', cols: { v: 1, p: 1, c: 1, s: 1, a: 1 }, lastId: null, scroll: null, listState: 'data', newOutside: null };
const CVIEWS = [['all', 'Усі', () => true], ['mine', 'Мої', c => c.own], ['new', 'Нові за 7 днів', c => c.d <= 7], ['int', 'На співбесіді', c => c.st === 2], ['res', 'Кадровий резерв', c => c.st === 7]];
const FDEF = { c: ['Місто', CITIES, c => c.c], st: ['Етап', STAGES.map(s => s[0]), c => STAGES[c.st][0]], s: ['Джерело', SOURCES, c => c.s] };
const COLS = [['v', 'Вакансія'], ['p', 'Телефон'], ['c', 'Місто'], ['s', 'Джерело'], ['a', 'Додано']];
const stg = c => STAGES[c.st];
function matchQ(c, q) {
  if (!q) return true;
  const d = digits(q);
  if (/^#?\d{4,5}$/.test(q.trim()) && String(c.id) === d) return true;
  if (d.length >= 3 && d.length === q.replace(/[\s+()#-]/g, '').length) return c.ph.some(p => digits(p).includes(d));
  const nq = norm(q);
  return norm(c.n).includes(nq) || norm(c.e).includes(nq);
}
const passF = (c, skip) => Object.keys(FDEF).every(k => k === skip || !CS.f[k].length || CS.f[k].includes(FDEF[k][2](c)));
const viewFn = v => CVIEWS.find(x => x[0] === v)[2];
// «сервер»: повний результат за фільтром і сортуванням; клієнт бачить лише завантажені порції
function candRows() {
  const vf = viewFn(CS.view);
  const rows = C.filter(c => vf(c) && passF(c) && matchQ(c, CS.q));
  const { key, dir } = CS.sort;
  if (key) {
    const get = { n: c => c.n, st: c => c.st, added: c => c.addedTs }[key];
    rows.sort((a, b) => { const x = get(a), y = get(b); const r = typeof x === 'string' ? x.localeCompare(y, 'uk') : x - y; return (dir === 'asc' ? r : -r) || a.id - b.id; });
  } else rows.sort((a, b) => a.id - b.id);
  return rows;
}
let CROWS = [];   // завантажені рядки
let MATCH = [];   // те, що «на сервері» відповідає фільтру (для «усі за фільтром» і демо)
function fetchNow(want) {
  MATCH = candRows(); CROWS = MATCH.slice(0, want);
  CS.n = CROWS.length; CS.more = CROWS.length < MATCH.length; CS.total = SRV.total ? MATCH.length : null; CS.moreErr = false;
}
// запит до «сервера»: відповіді, що запізнились (новіший запит уже пішов), відкидаємо
async function loadCand({ append = false, delay = 0 } = {}) {
  const my = ++CS.seq, want = append ? CROWS.length + CS.size : CS.size;
  if (delay) {
    CS.busy = true; const w = $('#candWrap'); if (w) w.setAttribute('aria-busy', 'true');
    await wait(delay);
    if (my !== CS.seq) return 'stale';
    CS.busy = false;
    if (append && FAIL.server) { CS.moreErr = true; return 'fail'; }
  }
  fetchNow(want); return 'ok';
}
const filtersOn = () => CS.q || Object.values(CS.f).some(a => a.length) || CS.view !== 'all';
function candidatesPage() {
  return `<section class="page" id="candPage">
  <div class="ph"><div><h1>Кандидати</h1><p class="desc">Усі кандидати компанії, з якими працює підбір</p></div><span class="sp"></span>
    <button class="btn" type="button" data-demo="Імпорт резюме">Імпорт резюме</button>
    <button class="btn primary" type="button" id="newCand">${ic('plus')}Новий кандидат</button></div>
  <div id="cViews"></div>
  <div id="views-panel" role="tabpanel" aria-labelledby="tab-views-${CS.view}" tabindex="-1">
  <div class="toolbar">
    <label class="input search">${ic('search', 'mute')}<span class="sr">Пошук кандидатів</span><input id="q" type="search" placeholder="Ім'я, email, телефон або ID" value="${esc(CS.q)}" autocomplete="off"><kbd>/</kbd></label>
    <span id="fchips"></span>
    <button class="btn ghost sm" type="button" id="reset" hidden>Скинути все</button>
    <span class="sp"></span>
    <div class="seg" role="group" aria-label="Щільність рядків"><button type="button" data-d="" aria-pressed="${!CS.density}" aria-label="Звичайні рядки">${ic('rows')}</button><button type="button" data-d="compact" aria-pressed="${!!CS.density}" aria-label="Щільні рядки">${ic('rows2')}</button></div>
    <button class="btn" type="button" id="colsBtn" aria-haspopup="dialog" aria-expanded="false" data-label="Колонки">${ic('cols')}Колонки</button>
  </div>
  <div class="resultline" id="resultline" aria-live="polite"></div>
  <div id="newOutside"></div>
  <div id="selbar" class="selbar" hidden></div>
  <div id="candBody"></div>
  </div>
  <div class="bulk" id="bulk" role="toolbar" aria-label="Дії з вибраними" hidden><span id="bulkN"></span>
    <button class="btn sm" type="button" id="bAdd">Додати до вакансії</button><button class="btn sm" type="button" id="bMail">${ic('mail')}Лист</button><button class="btn sm" type="button" id="bRes">У резерв</button>
    <button class="btn sm icon" type="button" id="bulkClear" aria-label="Зняти вибір">${ic('x')}</button></div>
  </section>`;
}
function renderCViews() {
  const base = SRV.total ? C.filter(c => passF(c) && matchQ(c, CS.q)) : null;
  $('#cViews').innerHTML = views(CVIEWS.map(([k, t, f]) => [k, t, base ? num(base.filter(f).length) : null]), CS.view, 'Збережені подання');
  bindTabs($('#cViews'), (v, kb) => { if (v === CS.view) return; CS.view = v; resetSel('змінилось подання'); renderCViews(); renderCand(true); if (kb) $(`#tab-views-${v}`).focus(); $('#views-panel').setAttribute('aria-labelledby', 'tab-views-' + v); });
}
function renderChips() {
  $('#fchips').innerHTML = Object.entries(FDEF).map(([k, [l]]) => {
    const on = CS.f[k]; const val = on.length === 1 ? on[0] : on.length ? `${on[0]} +${on.length - 1}` : '';
    return `<button class="fchip ${on.length ? 'on' : ''}" type="button" data-f="${k}" aria-haspopup="dialog" aria-expanded="false" data-label="Фільтр: ${l}">${on.length ? '' : ic('plus')}${l}${val ? `: <b>${esc(val)}</b>` : ''}${on.length ? ic('down') : ''}</button>`;
  }).join(' ');
  $$('#fchips [data-f]').forEach(b => b.onclick = () => filterPop(b, b.dataset.f));
  $('#reset').hidden = !filtersOn();
}
function filterPop(btn, k) {
  const [label, opts, get] = FDEF[k];
  const pool = SRV.total ? C.filter(c => viewFn(CS.view)(c) && passF(c, k) && matchQ(c, CS.q)) : null;
  const cnt = o => pool ? `<span class="n">${num(pool.filter(c => get(c) === o).length)}</span>` : '';
  const draft = new Set(CS.f[k]);
  popover(btn, `<h3 id="fp-${k}">${label}</h3>${opts.length > 7 ? `<label class="input" style="margin:0 0 6px"><span class="sr">Знайти</span><input placeholder="Знайти" data-find></label>` : ''}
    <div class="opts" role="group" aria-labelledby="fp-${k}">${opts.map(o => `<label class="opt"><input type="checkbox" value="${esc(o)}" ${draft.has(o) ? 'checked' : ''}>${esc(o)}${cnt(o)}</label>`).join('')}</div>
    <div class="pf"><button class="btn sm ghost" type="button" data-clear>Очистити</button><span class="sp"></span><button class="btn sm" type="button" data-cancel>Скасувати</button><button class="btn sm primary" type="button" data-apply>Застосувати</button></div>`,
  (el, close) => {
    $$('input[type=checkbox]', el).forEach(i => i.onchange = () => i.checked ? draft.add(i.value) : draft.delete(i.value));
    const f = $('[data-find]', el); if (f) f.oninput = () => $$('label.opt', el).forEach(l => l.hidden = !norm(l.textContent).includes(norm(f.value)));
    $('[data-clear]', el).onclick = () => { draft.clear(); $$('input[type=checkbox]', el).forEach(i => i.checked = false); };
    $('[data-cancel]', el).onclick = close;
    $('[data-apply]', el).onclick = () => { CS.f[k] = [...draft]; close(); applyFilters(`фільтр «${label}»`); };
  });
}
function colsPop(btn) {
  popover(btn, `<h3>Колонки</h3><div class="colrow"><label><input type="checkbox" checked disabled>Кандидат</label></div><div class="colrow"><label><input type="checkbox" checked disabled>Етап</label></div>
   ${COLS.map(([k, l]) => `<div class="colrow"><label><input type="checkbox" data-col="${k}" ${CS.cols[k] ? 'checked' : ''}>${l}</label></div>`).join('')}
   <div class="pf"><button class="btn sm ghost" type="button" data-def>За замовчуванням</button><span class="sp"></span><button class="btn sm primary" type="button" data-done>Готово</button></div>`,
  (el, close) => {
    $$('[data-col]', el).forEach(i => i.onchange = () => { CS.cols[i.dataset.col] = i.checked ? 1 : 0; drawCand(); });
    $('[data-def]', el).onclick = () => { COLS.forEach(([k]) => CS.cols[k] = 1); $$('[data-col]', el).forEach(i => i.checked = true); drawCand(); };
    $('[data-done]', el).onclick = close;
  });
}
function resetSel(why) { if (CS.sel.size) { CS.sel.clear(); CS.allMatched = false; say(`Вибір скинуто: ${why}`); } }
function applyFilters(why) { resetSel(why); CS.newOutside = null; renderCViews(); renderChips(); renderCand(true); }
// renderCand(reset): новий запит (reset — з першої порції, інакше той самий обсяг) і перемальовування
function renderCand(reset) { fetchNow(reset ? CS.size : Math.max(CS.n, CS.size)); drawCand(); }
function skeletonRows(n = 8) {
  const sk = w => `<span class="sk" style="width:${w}"></span>`;
  return `<div class="tablewrap" aria-busy="true"><table class="dt"><caption class="sr">Завантаження кандидатів</caption><thead><tr><th class="chk"></th><th style="width:26%">Кандидат</th><th>Етап</th><th>Вакансія</th><th>Телефон</th><th>Додано</th></tr></thead><tbody>${Array.from({ length: n }, () => `<tr class="nolink"><td class="chk"><span class="sk" style="width:16px;height:16px"></span></td><td><div class="who"><span class="sk" style="width:28px;height:28px;border-radius:50%"></span><span style="flex:1">${sk('60%')}</span></div></td><td>${sk('70px')}</td><td>${sk('160px')}</td><td>${sk('120px')}</td><td>${sk('80px')}</td></tr>`).join('')}</tbody></table></div>`;
}
const phoneCell = r => r.ph.length ? `${r.ph[0]}${r.ph.length > 1 ? ` <span class="mute">+${r.ph.length - 1}</span>` : ''}` : dash;
function drawCand() {
  const body = $('#candBody'), rl = $('#resultline'); if (!body) return;
  const st = CS.listState;
  $('#selbar').hidden = true;
  if (st === 'loading') { rl.textContent = 'Завантаження…'; body.innerHTML = skeletonRows(); syncBulk(); return; }
  if (st === 'empty') { rl.textContent = ''; body.innerHTML = stateBox('users', "Тут з'являться кандидати", 'Додайте кандидата вручну або опублікуйте вакансію — відгуки з work.ua і robota.ua потраплять сюди автоматично.', `<button class="btn primary" type="button" onclick="newCandidate()">${ic('plus')}Новий кандидат</button>`); return; }
  if (st === 'error') { rl.textContent = ''; body.innerHTML = stateBox('alert', 'Не вдалося завантажити кандидатів', 'Сервер не відповів. Ваші фільтри й пошук збережено. Якщо повториться — напишіть у підтримку, код <span class="mono">HRM-504-7F2A</span>.', `<button class="btn primary" type="button" id="retry">${ic('refresh')}Повторити</button>`, 'err'); $('#retry').onclick = () => { $('#listState').value = 'data'; CS.listState = 'data'; renderCand(true); }; return; }
  const rows = CROWS, total = CS.total;
  const fdesc = [CS.q && `пошук «${esc(CS.q)}»`, ...Object.entries(CS.f).filter(([, v]) => v.length).map(([k, v]) => `${FDEF[k][0]}: ${v.map(esc).join(', ')}`)].filter(Boolean).join(' · ');
  rl.innerHTML = (total != null ? `Знайдено ${num(total)} з ${num(C.length)}` : `Завантажено ${num(rows.length)}${CS.more ? ', є ще' : ''}`) + (fdesc ? ' · ' + fdesc : '');
  const pre = st === 'partial' ? `<div class="banner warn" role="status">${ic('cloud')}<span><b>1С не відповідає з 12:40.</b> Список актуальний, але позначка «працює в компанії» може бути застарілою. Оновимо автоматично.</span></div>` : '';
  if (!rows.length) {
    body.innerHTML = pre + stateBox('search', 'Нікого не знайдено', `За поточними умовами (${fdesc || 'подання «' + CVIEWS.find(v => v[0] === CS.view)[1] + '»'}) кандидатів немає. Спробуйте прибрати фільтр або шукати за телефоном.`, `<button class="btn" type="button" id="reset2">Скинути фільтри</button>`);
    $('#reset2').onclick = resetAll; syncBulk(); return;
  }
  const cl = CS.cols, s = CS.sort;
  const allLoaded = rows.every(r => CS.sel.has(r.id)), someLoaded = rows.some(r => CS.sel.has(r.id));
  const left = total != null ? Math.min(CS.size, total - rows.length) : null;
  body.innerHTML = pre + `<div class="tablewrap" id="candWrap"><table class="dt ${CS.density}" aria-rowcount="${total != null ? total + 1 : -1}"><caption class="sr">Кандидати: завантажено ${num(rows.length)}${total != null ? ` з ${num(total)}` : ''}</caption>
  <thead><tr aria-rowindex="1"><th class="chk"><input type="checkbox" id="all" aria-label="Вибрати всіх завантажених" ${allLoaded ? 'checked' : ''}></th>
  ${sortTh('n', 'Кандидат', s)}${sortTh('st', 'Етап', s)}${cl.v ? '<th>Вакансія</th>' : ''}${cl.p ? '<th>Телефон</th>' : ''}${cl.c ? '<th class="lo2">Місто</th>' : ''}${cl.s ? '<th class="lo">Джерело</th>' : ''}${cl.a ? sortTh('added', 'Додано', s) : ''}<th class="rowacts"><span class="sr">Дії</span></th></tr></thead>
  <tbody>${rows.map((r, i) => `<tr data-id="${r.id}" tabindex="0" aria-rowindex="${i + 2}" aria-selected="${CS.sel.has(r.id)}" class="${r.id === peekId ? 'peeked' : ''}">
   <td class="chk"><input type="checkbox" data-sel="${r.id}" ${CS.sel.has(r.id) ? 'checked' : ''} aria-label="Вибрати: ${esc(r.n)}"></td>
   <td>${who(r.n, r.e ? esc(r.e) : 'email не вказано')}</td><td>${bd(stg(r)[0], stg(r)[1])}</td>
   ${cl.v ? `<td style="max-width:240px;overflow:hidden;text-overflow:ellipsis" title="${esc(r.v)}">${r.v ? esc(r.v) : dash}</td>` : ''}${cl.p ? `<td class="mono">${phoneCell(r)}</td>` : ''}${cl.c ? `<td class="lo2">${r.c ? esc(r.c) : dash}</td>` : ''}${cl.s ? `<td class="lo">${r.s}</td>` : ''}${cl.a ? `<td class="mono">${r.added}</td>` : ''}
   <td class="rowacts"><button class="btn ghost icon sm" type="button" data-row-menu="${r.id}" aria-haspopup="menu" aria-expanded="false" aria-label="Дії: ${esc(r.n)}" data-label="Дії з кандидатом">${ic('more')}</button></td></tr>`).join('')}</tbody></table></div>
  <div class="tfoot"><span id="pShown">Показано ${num(rows.length)}${total != null ? ` з ${num(total)}` : ''}</span><span class="sp"></span>
   <label for="psize">Завантажувати по</label><span class="input" style="height:28px;width:76px"><select id="psize"><option ${CS.size === 50 ? 'selected' : ''}>50</option><option ${CS.size === 100 ? 'selected' : ''}>100</option></select></span>
   ${CS.moreErr ? `<span class="err" role="alert" style="color:var(--ui-bad-ink)">${ic('alert')}Не вдалося завантажити наступні записи.</span>` : ''}
   ${CS.more ? `<button class="btn sm" type="button" id="pMore">${CS.moreErr ? 'Повторити' : `Показати ще${left != null ? ' ' + num(left) : ''}`}</button>` : `<span id="pEnd">Це всі результати</span>`}</div>`;
  const all = $('#all'); all.indeterminate = !allLoaded && someLoaded;
  all.onchange = () => { rows.forEach(r => all.checked ? CS.sel.add(r.id) : CS.sel.delete(r.id)); if (!all.checked) CS.allMatched = false; drawCand(); $('#all').focus(); };
  $$('#candBody [data-sel]').forEach(cb => cb.onchange = () => { const id = +cb.dataset.sel; cb.checked ? CS.sel.add(id) : (CS.sel.delete(id), CS.allMatched = false); cb.closest('tr').setAttribute('aria-selected', cb.checked); syncBulk(rows); const a = $('#all'); a.checked = rows.every(r => CS.sel.has(r.id)); a.indeterminate = !a.checked && rows.some(r => CS.sel.has(r.id)); });
  $$('#candBody [data-sort]').forEach(b => b.onclick = () => { cycleSort(CS.sort, b.dataset.sort); renderCand(true); $(`#candBody [data-sort="${b.dataset.sort}"]`).focus(); });
  $('#psize').onchange = e => { CS.size = +e.target.value; renderCand(true); };
  const pm = $('#pMore'); if (pm) pm.onclick = () => showMore(pm);
  $$('#candBody tbody tr').forEach(tr => {
    const go = () => openPeek(CAND_CTX, +tr.dataset.id, tr);
    tr.onclick = e => { if (e.target.closest('input,button,a')) return; go(); };
    tr.onkeydown = e => { if (e.target !== tr) return; if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); go(); } if (e.key === 'ArrowDown') { e.preventDefault(); tr.nextElementSibling && tr.nextElementSibling.focus(); } if (e.key === 'ArrowUp') { e.preventDefault(); tr.previousElementSibling && tr.previousElementSibling.focus(); } };
  });
  $$('#candBody [data-row-menu]').forEach(b => b.onclick = () => { const c = C.find(x => x.id === +b.dataset.rowMenu); menu(b, [{ v: 'open', t: 'Відкрити в панелі' }, { v: 'mail', t: 'Написати лист' }, 'sep', { v: 'res', t: 'Перевести в резерв' }], v => {
    if (v === 'open') openPeek(CAND_CTX, c.id, b.closest('tr')); else if (v === 'res') bulkReserve([c.id]); else toast(`Демо: лист для ${c.n}`, 'info'); }); });
  syncBulk(rows);
}
// «Показати ще»: наступна порція за курсором; фокус — на перший новий рядок
async function showMore(btn) {
  const had = CROWS.length; btn.classList.add('loading'); btn.setAttribute('aria-busy', 'true'); btn.disabled = true;
  const r = await loadCand({ append: true, delay: 300 });
  if (r === 'stale') return;
  const w = $('#candWrap'), top = w ? w.scrollTop : 0;
  drawCand(); if ($('#candWrap')) $('#candWrap').scrollTop = top;
  if (r === 'fail') { const b = $('#pMore'); b && b.focus(); return; }
  const tr = $$('#candBody tbody tr')[had]; if (tr) tr.focus(); say(`Завантажено ще ${num(CROWS.length - had)}. Показано ${num(CROWS.length)}${CS.total != null ? ' з ' + num(CS.total) : ''}`);
}
function syncBulk(rows = []) {
  const n = CS.allMatched ? MATCH.length : CS.sel.size;
  $('#bulk').hidden = n === 0; $('#bulkN').textContent = `Вибрано ${num(n)}`;
  const sb = $('#selbar');
  const loadedAll = rows.length && rows.every(r => CS.sel.has(r.id));
  // «усі за фільтром» — лише якщо сервер рахує загальну кількість і вміє діяти за фільтром
  if (SRV.total && loadedAll && MATCH.length > rows.length && !CS.allMatched) { sb.hidden = false; sb.innerHTML = `Вибрано ${num(rows.length)} завантажених. <button type="button" id="selAll">Вибрати всіх ${num(MATCH.length)} за фільтром</button>`; $('#selAll').onclick = () => { CS.allMatched = true; MATCH.forEach(c => CS.sel.add(c.id)); drawCand(); say(`Вибрано всіх ${MATCH.length}`); }; }
  else if (CS.allMatched) { sb.hidden = false; sb.innerHTML = `Вибрано всіх ${num(MATCH.length)} кандидатів за фільтром. <button type="button" id="selNone">Зняти вибір</button>`; $('#selNone').onclick = () => { CS.sel.clear(); CS.allMatched = false; drawCand(); }; }
  else sb.hidden = true;
}
function resetAll() { CS.q = ''; CS.f = { c: [], st: [], s: [] }; CS.view = 'all'; const q = $('#q'); if (q) q.value = ''; applyFilters('скинуто фільтри'); }

/* ---------- Кадровий резерв ---------- */
// Q-RES: чи завершує резерв усі активні найми, чи рекрутер обирає (питання до замовника; у прототипі — вибір)
const activeHires = ids => H.filter(h => ids.includes(h.cid) && !h.closed);
function bulkReserve(ids, mode) {
  const n = ids.length, act = activeHires(ids), cn = new Set(act.map(h => h.cid)).size;
  const nC = `${num(n)} ${plural(n, 'кандидата', 'кандидатів', 'кандидатів')}`;
  const d = dialog({ title: `Перевести в резерв ${nC}?`, size: 'md', form: true,
    body: `<p style="margin:0">Кандидати отримають етап «Резерв». Повернути з резерву можна будь-коли.</p>
    ${act.length ? `<fieldset class="radios"><legend>Активні найми: ${num(act.length)} ${plural(act.length, 'найм', 'найми', 'наймів')} у ${num(cn)} ${plural(cn, 'кандидата', 'кандидатів', 'кандидатів')}</legend>
      <label class="radio"><input type="radio" name="rsMode" value="close" ${mode !== 'keep' ? 'checked' : ''}><span><b>Завершити всі активні найми</b><small>Найми закриються з причиною «Кадровий резерв» і зникнуть з дошок вакансій.</small></span></label>
      <label class="radio"><input type="radio" name="rsMode" value="keep" ${mode === 'keep' ? 'checked' : ''}><span><b>Залишити найми активними</b><small>Кандидат лишиться на дошках вакансій на поточних етапах.</small></span></label>
      <p class="def">Припущення прототипу: як резерв діє на активні найми, ще вирішує замовник (питання ${QRES}).</p></fieldset>`
    : '<p class="sub" style="margin:0">Активних наймів у вибраних кандидатів немає.</p>'}`,
    foot: `<span class="err" id="rs-err" role="alert"></span><span class="sp"></span><button class="btn" type="button" data-cancel>Скасувати</button><button class="btn primary" type="button" id="rs-ok">Перевести в резерв</button>` });
  const el = d.el;
  $('#rs-ok', el).onclick = async () => {
    const b = $('#rs-ok', el); if (b.disabled) return;
    const m = act.length ? $('input[name=rsMode]:checked', el).value : 'close';
    b.classList.add('loading'); b.setAttribute('aria-busy', 'true'); b.disabled = true;
    await wait(500);
    // часткова невдача: сервер повертає ID, які не вдалося змінити; повтор — лише для них
    const failed = FAIL.server ? ids.slice(0, Math.min(2, n)) : [];
    if (failed.length === n) { b.classList.remove('loading'); b.removeAttribute('aria-busy'); b.disabled = false; $('#rs-err', el).innerHTML = ic('alert') + 'Не вдалося перевести. Спробуйте ще раз.'; return; }
    ids.filter(id => !failed.includes(id)).forEach(id => { const c = C.find(x => x.id === id); c.st = 7;
      if (m === 'close') { c.v = ''; H.filter(h => h.cid === id && !h.closed).forEach(h => { h.closed = 'Кадровий резерв'; }); } });
    d.close(true);
    CS.sel = new Set(failed); CS.allMatched = false;
    if ($('#candBody')) { renderCViews(); renderCand(); }
    if (peekCtx && ids.includes(peekId)) openPeek(peekCtx, peekId);
    const okN = n - failed.length, closedN = m === 'close' ? act.filter(h => !failed.includes(h.cid)).length : 0;
    const msg = `${num(okN)} ${plural(okN, 'кандидата', 'кандидатів', 'кандидатів')} переведено в резерв${closedN ? `, закрито ${num(closedN)} ${plural(closedN, 'найм', 'найми', 'наймів')}` : ''}`;
    if (failed.length) toast(`${msg}. Не вдалося: ${failed.length} — запис змінив інший користувач. Вони лишились вибраними.`, 'alert', 'Повторити для них', () => bulkReserve(failed, m));
    else toast(msg);
  };
}

/* ---------- Бічна панель кандидата ---------- */
const hiresOf = cid => H.filter(h => h.cid === cid);
function candPeek(id) {
  const r = C.find(c => c.id === id); if (!r) return null;
  const hs = hiresOf(id), open = hs.filter(h => !h.closed), shut = hs.filter(h => h.closed);
  const fv = r.linkFail && VAC.find(v => v.id === r.linkFail);
  return `<div class="rec-head">${av(r.n, 'lg')}<div style="min-width:0"><h2 id="dTitle">${esc(r.n)}</h2><div class="meta">${bd(stg(r)[0], stg(r)[1])}<span class="sub mono">#${r.id}</span></div></div></div>
  ${fv ? `<div class="banner warn" role="status" id="pkLink" style="margin-bottom:16px">${ic('alert')}<span>Кандидата створено, але додати на вакансію «${fv.t}» не вдалося.</span><span class="sp"></span><button class="btn sm" type="button" id="pkLinkRetry">Повторити додавання</button></div>` : ''}
  ${props([['Email', r.e ? esc(r.e) : dash], [r.ph.length > 1 ? 'Телефони' : 'Телефон', r.ph.length ? r.ph.join('<br>') : dash, 1], ['Місто', r.c ? ic('pin', 'mute') + esc(r.c) : dash], ['Джерело', r.s], ['Згода на обробку даних', r.cons || dash, 1], ['Додано', r.added, 1], ['Відповідальний', av('Оксана Кадрова', 'xs') + 'Оксана Кадрова']])}
  <section class="sect"><h3>Активні найми ${bd(open.length, 'plain')}</h3>${open.length ? open.map(h => { const v = VAC.find(x => x.id === h.vid); return `<div class="card" style="margin-bottom:8px"><div style="display:flex;align-items:center;gap:8px;margin-bottom:6px"><b style="font-weight:600">${v.t}</b><span class="mono mute" style="font-size:12px">${h.id}</span><span style="flex:1"></span><a href="${href('application', h.id)}" style="font-size:13px">Картка найму</a></div>${stagesBar(h.stg)}</div>`; }).join('')
    : `<div class="card mute" style="font-size:13px">Кандидат зараз не бере участі в жодній вакансії. Додайте його кнопкою внизу.</div>`}</section>
  ${shut.length ? `<section class="sect"><h3>Завершені найми ${bd(shut.length, 'plain')}</h3>${shut.map(h => `<div class="card" style="margin-bottom:8px;font-size:13px"><b style="font-weight:600">${VAC.find(x => x.id === h.vid).t}</b> · <span class="mono">${h.id}</span> · ${bd('Закрито: ' + h.closed.toLowerCase(), '')}</div>`).join('')}</section>` : ''}
  <div class="banner ai" style="margin-top:20px">${ic('spark')}<span><b>Підсумок ШІ.</b> Досвід релевантний вакансії; у резюме немає дат останнього місця роботи — уточнити на скринінгу.</span></div>
  <section class="sect"><h3>Останні події</h3>${tl([['msg', 'Оцінка HR: <b>4 з 5</b>', 'Наталія Коваль · 08.12.2026'], ['plus', `Відгук з <b>${r.s}</b>`, `Система · ${r.added}`]])}</section>`;
}
const stagesBar = s => `<div class="stages" aria-label="Етап ${s + 1} з ${FSTAGES.length}: ${FSTAGES[s]}">${FSTAGES.map((_, i) => `<span class="${i < s ? 'done' : i === s ? 'cur' : ''}"></span>`).join('')}</div><div class="stagelbl"><span>${FSTAGES[0]}</span><span><b>${FSTAGES[s]}</b></span><span>${FSTAGES[FSTAGES.length - 1]}</span></div>`;
// повтор лише прив'язки до вакансії: кандидат уже існує, другий не створюється
async function retryLink(id) {
  const c = C.find(x => x.id === id), b = $('#pkLinkRetry'); if (!c || !c.linkFail || !b || b.disabled) return;
  b.classList.add('loading'); b.setAttribute('aria-busy', 'true'); b.disabled = true;
  try { await api(500, 'link'); }
  catch { b.classList.remove('loading'); b.removeAttribute('aria-busy'); b.disabled = false; toast('Не вдалося додати на вакансію. Кандидат збережений — спробуйте ще раз.', 'alert'); b.focus(); return; }
  const v = VAC.find(x => x.id === c.linkFail); addHire(c, v.id); c.linkFail = null;
  if ($('#candBody')) renderCand();
  openPeek(CAND_CTX, id); toast(`${c.n} — додано на вакансію «${v.t}»`);
}
const addHire = (c, vid) => { const n = Math.max(...H.map(h => +h.id.slice(2))) + 1; H.push({ id: 'Н-' + n, cid: c.id, vid, stg: 0, in: 0, since: fmt(TODAY) }); c.v = VAC.find(x => x.id === vid).t; };
const CAND_CTX = { ids: () => CROWS.map(c => c.id), body: candPeek, full: id => { const h = hiresOf(id).find(x => !x.closed); return h ? href('application', h.id) : null; },
  total: () => CS.total, more: () => CS.more, loadMore: async () => { const r = await loadCand({ append: true, delay: 300 }); if (r !== 'stale') drawCand(); },
  foot: id => `${C.find(c => c.id === id).st === 7 ? '<button class="btn" type="button" data-demo="Повернути з резерву">Повернути з резерву</button>' : `<button class="btn" type="button" onclick="bulkReserve([${id}])">У резерв</button>`}<span class="sp"></span><button class="btn" type="button" data-demo="Лист кандидату">${ic('mail')}Лист</button><button class="btn primary" type="button" data-demo="Додати до вакансії">Додати до вакансії</button>`,
  onOpen: id => { CS.lastId = id; const b = $('#pkLinkRetry'); if (b) b.onclick = () => retryLink(id); } };

/* ---------- «Новий кандидат» ---------- */
function newCandidate(prefill = {}) {
  const today = fmt(TODAY);
  let dirty = false, busy = false, phones = [prefill.p || ''];
  const vacOpts = VAC.map(v => `<option value="${v.id}">${v.t} · ${v.dep}</option>`).join('');
  const d = dialog({ form: true, size: 'md', title: 'Новий кандидат',
    body: `<p class="sub" style="margin:-8px 0 0">Обов'язкові поля позначено <span class="req" style="color:var(--ui-bad-ink)">*</span>. Потрібен хоча б один контакт.</p>
    <div class="field"><label for="nc-n">ПІБ<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="nc-n" autocomplete="off" aria-required="true" aria-describedby="nc-n-e" autofocus></div><span class="err" id="nc-n-e" hidden></span></div>
    <div class="frow2"><div class="field"><label for="nc-e">Email</label><div class="input"><input id="nc-e" type="email" autocomplete="off" aria-describedby="nc-c-e"></div></div>
    <div class="field"><span class="lbl" id="nc-p-l">Телефон</span><div class="phones" id="nc-phones"></div></div></div>
    <span class="err" id="nc-c-e" hidden style="font-size:12px;color:var(--ui-bad-ink);margin-top:-8px"></span>
    <div id="nc-match" aria-live="polite"></div>
    <div class="frow2"><div class="field cbx" id="nc-src-f"><label for="nc-s" id="nc-s-l">Джерело<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="nc-s" role="combobox" aria-autocomplete="list" aria-expanded="false" aria-controls="nc-s-list" aria-required="true" aria-describedby="nc-s-e" autocomplete="off" placeholder="Почніть вводити"></div><ul role="listbox" id="nc-s-list" aria-labelledby="nc-s-l" hidden></ul><span class="err" id="nc-s-e" hidden></span></div>
    <div class="field dp"><label for="nc-d">Дата згоди на обробку даних<span class="req" aria-hidden="true">*</span></label><div class="input"><input id="nc-d" placeholder="дд.мм.рррр" inputmode="numeric" aria-required="true" aria-describedby="nc-d-h nc-d-e" autocomplete="off"><button class="btn ghost icon sm" type="button" id="nc-d-b" aria-label="Вибрати дату" aria-haspopup="dialog" aria-expanded="false">${ic('cal')}</button></div><span class="hint" id="nc-d-h">Не пізніше за сьогодні</span><span class="err" id="nc-d-e" hidden></span><div class="cal-pop" id="nc-cal" role="dialog" aria-label="Вибір дати" hidden></div></div></div>
    <div class="frow2"><div class="field"><label for="nc-c">Місто</label><div class="input"><input id="nc-c" autocomplete="off"></div></div>
    <div class="field"><label for="nc-v">Вакансія</label><div class="input"><select id="nc-v" aria-describedby="nc-v-e"><option value="">Без вакансії</option>${vacOpts}</select></div><span class="err" id="nc-v-e" hidden></span></div></div>`,
    foot: `<span class="err" id="nc-err" role="alert"></span><span class="sp"></span><button class="btn" type="button" data-cancel>Скасувати</button><button class="btn primary" type="button" id="nc-save">Додати кандидата</button>`,
    guard: (doClose) => { if (!dirty) return true; confirmBox({ title: 'Скасувати додавання?', text: 'Введені дані буде втрачено.', ok: 'Скасувати додавання', danger: true, cancel: 'Повернутися до форми', onOk: () => { setTimeout(doClose, 0); } }); return false; },
  });
  const el = d.el;
  if (prefill.n) $('#nc-n', el).value = prefill.n;
  el.addEventListener('input', () => { dirty = true; });
  const setErr = (id, t) => { const e = $('#' + id, el); e.hidden = !t; e.innerHTML = t ? ic('alert') + t : ''; const inp = e.closest('.field') ? $('input,select', e.closest('.field')) : null; if (inp) { inp.closest('.input').classList.toggle('invalid', !!t); inp.setAttribute('aria-invalid', !!t); } };
  // телефони
  const drawPhones = () => {
    $('#nc-phones', el).innerHTML = phones.map((p, i) => `<div class="row"><div class="input"><input data-ph="${i}" value="${esc(p)}" inputmode="tel" placeholder="+380 __ ___ __ __" aria-labelledby="nc-p-l" aria-label="Телефон ${i + 1}" aria-describedby="nc-c-e" autocomplete="off"></div>${phones.length > 1 ? `<button class="btn ghost icon" type="button" data-rm="${i}" aria-label="Прибрати телефон ${i + 1}">${ic('x')}</button>` : ''}</div>`).join('') +
      (phones.length < 5 ? `<button class="lnk" type="button" id="nc-addp">${ic('plus')}Ще телефон</button>` : '<span class="hint">Не більше 5 телефонів</span>');
    $$('[data-ph]', el).forEach(i => { i.oninput = () => phones[+i.dataset.ph] = i.value; i.onblur = () => { validPhone(i); dupCheck(); }; });
    $$('[data-rm]', el).forEach(b => b.onclick = () => { phones.splice(+b.dataset.rm, 1); drawPhones(); $('[data-ph]', el).focus(); dupCheck(); });
    const a = $('#nc-addp', el); if (a) a.onclick = () => { phones.push(''); drawPhones(); $$('[data-ph]', el).pop().focus(); };
  };
  const validPhone = i => { const dg = digits(i.value); const bad = i.value && !(dg.length === 12 && dg.startsWith('380')); i.closest('.input').classList.toggle('invalid', bad); i.setAttribute('aria-invalid', bad); if (bad) setErr('nc-c-e', 'Телефон у форматі +380 XX XXX XX XX'); else if (!$$('.phones .invalid', el).length) setErr('nc-c-e', ''); return !bad; };
  drawPhones();
  // джерело — комбобокс
  const si = $('#nc-s', el), sl = $('#nc-s-list', el); let act = -1;
  const drawS = () => { const q = norm(si.value); const o = SOURCES.filter(s => norm(s).includes(q)); act = Math.min(act, o.length - 1);
    sl.innerHTML = o.length ? o.map((s, i) => `<li role="option" id="nc-s-o${i}" aria-selected="${i === act}">${esc(s)}</li>`).join('') : '<li class="none">Немає збігів</li>'; sl.hidden = false; si.setAttribute('aria-expanded', 'true'); si.setAttribute('aria-activedescendant', act >= 0 ? 'nc-s-o' + act : '');
    $$('li[role=option]', sl).forEach(li => li.onmousedown = e => { e.preventDefault(); si.value = li.textContent; hideS(); setErr('nc-s-e', ''); dirty = true; }); };
  const hideS = () => { sl.hidden = true; si.setAttribute('aria-expanded', 'false'); };
  let st; si.oninput = () => { act = -1; clearTimeout(st); st = setTimeout(drawS, 250); };
  si.onfocus = drawS; si.onblur = () => { hideS(); if (si.value && !SOURCES.includes(si.value)) setErr('nc-s-e', 'Виберіть джерело зі списку'); };
  si.onkeydown = e => { const os = $$('li[role=option]', sl);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); if (sl.hidden) drawS(); act = (act + (e.key === 'ArrowDown' ? 1 : -1) + os.length) % os.length; drawS(); }
    if (e.key === 'Enter' && act >= 0 && os[act]) { e.preventDefault(); si.value = os[act].textContent; hideS(); setErr('nc-s-e', ''); }
    if (e.key === 'Escape' && !sl.hidden) { e.stopPropagation(); e.preventDefault(); hideS(); } };
  // дата — календар
  datePicker($('#nc-d', el), $('#nc-d-b', el), $('#nc-cal', el), { max: TODAY, onPick: () => setErr('nc-d-e', '') });
  // валідація на blur
  $('#nc-n', el).onblur = e => setErr('nc-n-e', e.target.value.trim().length < 3 ? 'Вкажіть прізвище та ім\'я' : '');
  $('#nc-e', el).onblur = e => { const v = e.target.value.trim(); setErr('nc-c-e', v && !/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(v) ? 'Email у форматі name@example.com' : ''); dupCheck(); };
  $('#nc-d', el).addEventListener('blur', () => validDate());
  const validDate = () => { const v = $('#nc-d', el).value.trim(); if (!v) return setErr('nc-d-e', 'Вкажіть дату згоди'), false; if (!/^\d{2}\.\d{2}\.\d{4}$/.test(v)) return setErr('nc-d-e', 'Дата у форматі дд.мм.рррр'), false; if (parseD(v) > TODAY) return setErr('nc-d-e', 'Дата згоди не може бути в майбутньому'), false; setErr('nc-d-e', ''); return true; };
  // дублікати: шукаємо за email і телефонами; закритий збіг — нейтрально
  let match = null;
  const dupCheck = () => {
    const e = norm($('#nc-e', el).value), ph = phones.map(digits).filter(p => p.length >= 10);
    const box = $('#nc-match', el); match = null;
    if (ph.includes(RESTRICTED_PHONE)) { match = { restricted: true }; box.innerHTML = `<div class="match" role="status">${ic('info')}<span>Цей контакт уже є в системі, тому нову картку створити не можна. Продовжити можна за контактом: виберіть вакансію нижче, і запит піде відповідальному рекрутеру.</span><button class="btn sm" type="button" id="nc-bycontact">Продовжити за контактом</button></div>`;
      $('#nc-bycontact', el).onclick = byContact; return; }
    const c = C.find(x => (e && norm(x.e) === e) || (ph.length && ph.includes(digits(x.p))));
    if (c) { match = c; const by = e && norm(c.e) === e ? 'email' : 'телефоном'; box.innerHTML = `<div class="match" role="status">${av(c.n)}<span>Схоже, кандидат уже є: <b>${esc(c.n)}</b> <span class="mono mute">#${c.id}</span> · збіг за ${by}. Автоматично не об'єднуємо.</span><span class="sp"></span><button class="btn sm" type="button" id="nc-open">Відкрити наявну картку</button></div>`;
      $('#nc-open', el).onclick = () => { const go = () => { dirty = false; d.close(true); location.hash = href('candidates', '', { peek: c.id }); setTimeout(() => { if (!peekCtx) openPeek(CAND_CTX, c.id); }, 50); }; if (dirty) confirmBox({ title: 'Відкрити наявну картку?', text: 'Введені в форму дані буде втрачено.', ok: 'Відкрити картку', onOk: () => setTimeout(go, 0) }); else go(); }; }
    else box.innerHTML = '';
  };
  // продовжити за контактом: окрема операція (applications/by-contact), потрібна вакансія
  const byContact = async () => {
    const b = $('#nc-bycontact', el); if (!b || b.disabled) return;
    const v = $('#nc-v', el).value;
    if (!v) { setErr('nc-v-e', 'Виберіть вакансію, щоб продовжити за контактом'); $('#nc-v', el).focus(); return; }
    setErr('nc-v-e', ''); $('#nc-err', el).textContent = '';
    b.classList.add('loading'); b.setAttribute('aria-busy', 'true'); b.disabled = true;
    try { await api(600); }
    catch { b.classList.remove('loading'); b.removeAttribute('aria-busy'); b.disabled = false; $('#nc-err', el).innerHTML = ic('alert') + 'Не вдалося надіслати запит. Дані у формі збережено — спробуйте ще раз.'; b.focus(); return; }
    dirty = false; d.close(true);
    toast(`Запит на вакансію «${VAC.find(x => x.id === v).t}» надіслано відповідальному рекрутеру. Відповідь прийде у «Вхідні».`);
  };
  $('#nc-v', el).addEventListener('change', () => setErr('nc-v-e', ''));
  // збереження
  $('#nc-save', el).onclick = async () => {
    if (busy) return;
    const n = $('#nc-n', el).value.trim(), em = $('#nc-e', el).value.trim(), src = si.value.trim();
    let ok = true; const errs = [];
    if (n.length < 3) { setErr('nc-n-e', 'Вкажіть прізвище та ім\'я'); ok = false; errs.push('nc-n'); }
    const phOk = $$('[data-ph]', el).map(validPhone).every(Boolean);
    if (!em && !phones.some(p => digits(p).length)) { setErr('nc-c-e', 'Вкажіть email або телефон'); ok = false; errs.push('nc-e'); }
    else if (em && !/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(em)) { setErr('nc-c-e', 'Email у форматі name@example.com'); ok = false; errs.push('nc-e'); }
    else if (!phOk) { ok = false; errs.push('nc-phones'); }
    if (!SOURCES.includes(src)) { setErr('nc-s-e', src ? 'Виберіть джерело зі списку' : 'Вкажіть джерело'); ok = false; errs.push('nc-s'); }
    if (!validDate()) { ok = false; errs.push('nc-d'); }
    dupCheck();
    if (match && match.restricted) { $('#nc-err', el).innerHTML = ic('alert') + 'Нову картку не створено: контакт уже є в системі. Продовжте за контактом.'; $('#nc-bycontact', el).focus(); return; }
    if (!ok) { $('#nc-err', el).innerHTML = ic('alert') + `Перевірте поля: ${errs.length}`; const f = $('#' + errs[0], el); (f.matches('input') ? f : $('input', f)).focus(); return; }
    busy = true; const b = $('#nc-save', el); b.classList.add('loading'); b.setAttribute('aria-busy', 'true'); b.disabled = true; $('#nc-err', el).textContent = '';
    try { await api(700); }
    catch { busy = false; b.classList.remove('loading'); b.removeAttribute('aria-busy'); b.disabled = false; $('#nc-err', el).innerHTML = ic('alert') + 'Не вдалося зберегти. Дані у формі збережено — спробуйте ще раз.'; b.focus(); return; }
    const id = Math.max(...C.map(c => c.id)) + 1, v = $('#nc-v', el).value;
    const ph = phones.map(p => p.trim()).filter(p => digits(p).length);
    const c = { id, n, e: em, ph, p: ph[0] || '', c: $('#nc-c', el).value.trim(), s: src, st: 0, v: '', d: 0, own: 1, cons: $('#nc-d', el).value.trim(), added: fmt(TODAY), addedTs: TODAY.getTime() + 1 };
    C.push(c);
    // кандидата створено; прив'язка до вакансії — окремий запит, її збій не дублює кандидата
    let linked = true;
    if (v) { try { await api(400, 'link'); addHire(c, v); } catch { c.linkFail = v; linked = false; } }
    dirty = false; d.close(true);
    if (CUR.name !== 'candidates') location.hash = '#candidates';
    setTimeout(() => {
      renderCViews(); renderCand();
      const visible = MATCH.some(x => x.id === id);
      CS.newOutside = visible ? null : id; drawNewOutside();
      openPeek(CAND_CTX, id);
      if (linked) toast(`Кандидата додано: ${n}`); else toast(`Кандидата ${n} додано, але не на вакансію. Повторіть додавання в картці.`, 'alert');
    }, 30);
  };
}
function drawNewOutside() {
  const box = $('#newOutside'); if (!box) return; const id = CS.newOutside;
  box.innerHTML = id ? `<div class="banner info" role="status">${ic('info')}<span>Нового кандидата <b>#${id}</b> не видно в списку через поточні фільтри.</span><span class="sp"></span><button class="btn sm" type="button" id="noReset">Скинути фільтри</button></div>` : '';
  if (id) $('#noReset').onclick = () => { resetAll(); };
}
// календар для поля дати (дд.мм.рррр)
function datePicker(input, btn, pop, { max, onPick } = {}) {
  let view = new Date(TODAY.getFullYear(), TODAY.getMonth(), 1);
  const M = ['Січень', 'Лютий', 'Березень', 'Квітень', 'Травень', 'Червень', 'Липень', 'Серпень', 'Вересень', 'Жовтень', 'Листопад', 'Грудень'];
  const draw = () => {
    const sel = /^\d{2}\.\d{2}\.\d{4}$/.test(input.value) ? parseD(input.value).getTime() : null;
    const first = (view.getDay() + 6) % 7, start = new Date(view); start.setDate(1 - first);
    let cells = ''; for (let w = 0; w < 6; w++) { cells += '<tr>'; for (let d = 0; d < 7; d++) { const x = new Date(start); x.setDate(start.getDate() + w * 7 + d); const dis = max && x > max;
      cells += `<td><button type="button" data-t="${x.getTime()}" class="${x.getMonth() !== view.getMonth() ? 'out' : ''} ${x.getTime() === TODAY.getTime() ? 'today' : ''}" aria-selected="${x.getTime() === sel}" ${dis ? 'disabled aria-disabled="true"' : ''} aria-label="${fmt(x)}" tabindex="-1">${x.getDate()}</button></td>`; } cells += '</tr>'; }
    pop.innerHTML = `<div class="ch"><button class="btn ghost icon sm" type="button" data-m="-1" aria-label="Попередній місяць">${ic('left')}</button><span aria-live="polite">${M[view.getMonth()]} ${view.getFullYear()}</span><button class="btn ghost icon sm" type="button" data-m="1" aria-label="Наступний місяць">${ic('right')}</button></div>
      <table role="grid"><thead><tr>${['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд'].map(d => `<th scope="col">${d}</th>`).join('')}</tr></thead><tbody>${cells}</tbody></table>
      <div class="quick" style="margin-top:8px"><button class="btn sm" type="button" data-q="0">Сьогодні</button><button class="btn sm" type="button" data-q="1">Учора</button></div>`;
    $$('[data-m]', pop).forEach(b => b.onclick = () => { view.setMonth(view.getMonth() + +b.dataset.m); draw(); $(`[data-m="${b.dataset.m}"]`, pop).focus(); });
    $$('[data-t]', pop).forEach(b => { b.onclick = () => pick(new Date(+b.dataset.t)); b.onkeydown = e => { const step = { ArrowRight: 1, ArrowLeft: -1, ArrowDown: 7, ArrowUp: -7 }[e.key]; if (step) { e.preventDefault(); const t = new Date(+b.dataset.t); t.setDate(t.getDate() + step); if (t.getMonth() !== view.getMonth()) { view = new Date(t.getFullYear(), t.getMonth(), 1); draw(); } const n = $(`[data-t="${t.getTime()}"]`, pop); n && n.focus(); } }; });
    $$('[data-q]', pop).forEach(b => b.onclick = () => { const t = new Date(TODAY); t.setDate(t.getDate() - +b.dataset.q); pick(t); });
  };
  const pick = d => { input.value = fmt(d); close(); input.dispatchEvent(new Event('input', { bubbles: true })); onPick && onPick(d); input.focus(); };
  const close = () => { pop.hidden = true; btn.setAttribute('aria-expanded', 'false'); };
  btn.onclick = () => { if (!pop.hidden) return close(); if (/^\d{2}\.\d{2}\.\d{4}$/.test(input.value)) { const d = parseD(input.value); view = new Date(d.getFullYear(), d.getMonth(), 1); } draw(); pop.hidden = false; btn.setAttribute('aria-expanded', 'true'); const f = $('[aria-selected=true]', pop) || $('.today', pop) || $('[data-t]:not([disabled])', pop); f && f.focus(); };
  pop.addEventListener('keydown', e => { if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); btn.focus(); } });
}
window.newCandidate = newCandidate; window.bulkReserve = bulkReserve;

ROUTES.candidates = { roles: ['hr'], crumbs: 'Підбір|Кандидати', keepScroll: true, render: () => candidatesPage(),
  bind: (_, q) => {
    const back = !!CS.scroll; // повернення на список (не перший вхід)
    renderCViews(); renderChips(); renderCand(); drawNewOutside();
    // пошук: затримка з токена --ui-search-delay; коротший запит «відповідає» довше, тож застарілі відповіді відкидаємо
    const delay = parseInt(getComputedStyle(document.documentElement).getPropertyValue('--ui-search-delay')) || 250;
    let qt; $('#q').addEventListener('input', e => { clearTimeout(qt); qt = setTimeout(async () => {
      CS.q = e.target.value; resetSel('змінився пошук'); CS.newOutside = null; renderChips();
      const r = await loadCand({ delay: CS.q.length <= 2 ? 600 : 150 });
      if (r === 'ok') { renderCViews(); drawCand(); }
    }, delay); });
    $('#reset').onclick = resetAll;
    $$('#candPage .seg [data-d]').forEach(b => b.onclick = () => { CS.density = b.dataset.d; $$('#candPage .seg [data-d]').forEach(x => x.setAttribute('aria-pressed', x === b)); drawCand(); });
    $('#colsBtn').onclick = e => colsPop(e.currentTarget);
    $('#newCand').onclick = () => newCandidate();
    $('#bulkClear').onclick = () => { CS.sel.clear(); CS.allMatched = false; drawCand(); say('Вибір знято'); };
    $('#bRes').onclick = () => bulkReserve(CS.allMatched ? MATCH.map(c => c.id) : [...CS.sel]);
    $('#bMail').onclick = () => toast(`Демо: лист для ${num(CS.allMatched ? MATCH.length : CS.sel.size)} кандидатів`, 'info');
    $('#bAdd').onclick = () => toast('Демо: вибір вакансії для групи', 'info');
    // вихід зі списку: запам'ятати прокрутку сторінки й таблиці (обсяг завантаженого — у CS.n)
    leaving.push(() => { const w = $('#candWrap'); CS.scroll = { win: window.scrollY, wrap: w ? w.scrollTop : 0 }; });
    const restore = () => { if (!back) return; const w = $('#candWrap'); if (w) w.scrollTop = CS.scroll.wrap; window.scrollTo(0, CS.scroll.win); };
    if (q.peek) { const id = +q.peek; restore();
      openPeek(CAND_CTX, id, $(`#candBody tr[data-id="${id}"]`)); }
    else if (back && CS.lastId) { restore(); const tr = $(`#candBody tr[data-id="${CS.lastId}"]`); if (tr) tr.focus({ preventScroll: true }); }
    else window.scrollTo(0, 0);
    if (q.new) { setQuery({}); newCandidate(); }
  } };
R_COUNT.inbox = () => inboxItems().length;

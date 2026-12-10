// AgriChain HRM — прототип UI v3: ядро (помічники, ролі, маршрути, панель, діалоги). Усі дані вигадані.
const $ = (s, r = document) => r.querySelector(s), $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const ini = n => n.replace(/[«»"()]/g, '').split(' ').slice(0, 2).map(w => w[0] || '').join('').toUpperCase();
const PAL = ['#b45309', '#0f766e', '#4f46e5', '#be185d', '#475569', '#7c3aed', '#15803d', '#c2410c', '#0369a1'];
const hue = n => PAL[[...n].reduce((a, c) => a + c.charCodeAt(0), 0) % PAL.length];
const ic = (n, c = '') => `<svg class="i ${c}" aria-hidden="true"><use href="#i-${n}"/></svg>`;
const dash = '<span class="empty" aria-label="немає даних">—</span>';
const av = (n, c = '') => `<span class="av ${c}" style="background:${hue(n)}" aria-hidden="true">${esc(ini(n))}</span>`;
const who = (n, sub) => `<div class="who">${av(n)}<span style="min-width:0;max-width:280px"><b title="${esc(n)}">${esc(n)}</b>${sub ? `<small>${sub}</small>` : ''}</span></div>`;
const two = (a, b) => `<div class="cell2"><b style="font-weight:500">${a}</b>${b ? `<small>${b}</small>` : ''}</div>`;
const bd = (t, k = '') => `<span class="badge ${k}">${t}</span>`;
const mo = t => `<span class="mono">${t}</span>`;
const props = ps => `<dl class="props">${ps.map(([k, v, m]) => `<dt>${k}</dt><dd${m ? ' class="mono"' : ''}>${v}</dd>`).join('')}</dl>`;
const tl = evs => `<ol class="tl">${evs.map(([i, t, w]) => `<li><span class="dot">${ic(i)}</span><div>${t}<div class="when">${w}</div></div></li>`).join('')}</ol>`;
const stateBox = (icon, h, p, acts = '', cls = '') => `<div class="state ${cls}" ${cls === 'err' ? 'role="alert"' : ''}><span class="ic">${ic(icon, 'lg')}</span><h2>${h}</h2><p>${p}</p><div class="acts">${acts}</div></div>`;
const plural = (n, a, b, c) => { const m = n % 10, h = n % 100; return m === 1 && h !== 11 ? a : m >= 2 && m <= 4 && (h < 10 || h >= 20) ? b : c; };
const num = n => n.toLocaleString('uk-UA');
const norm = s => String(s || '').toLowerCase().replace(/[’ʼ`']/g, "'").replace(/ё/g, 'е').trim();
const digits = s => String(s || '').replace(/\D/g, '');
const parseD = s => { const [d, m, y] = s.split('.').map(Number); return new Date(y, m - 1, d); };
const dayDiff = d => Math.round((d - TODAY) / 864e5);
const FAIL = { server: false, audit: false, link: false, conflict: false };
const SRV = { total: true }; // чи вміє «сервер» рахувати загальну кількість (у поточному API — ні)
const say = t => { const l = $('#live'); l.textContent = ''; setTimeout(() => l.textContent = t, 30); };
const wait = ms => new Promise(r => setTimeout(r, ms));
// «сервер» прототипу: затримка + керований збій з демо-панелі
const api = (ms = 600, kind = 'server') => wait(ms).then(() => { if (FAIL[kind]) throw new Error(kind); });

/* ---------- Ролі й меню ---------- */
const ROLES = {
  hr: { name: 'Оксана Кадрова', home: 'candidates', nav: [['inbox', 'inbox', 'Вхідні'],
    { g: 'Підбір', items: [['requisitions', 'file', 'Заявки на підбір'], ['vacancies', 'brief', 'Вакансії'], ['candidates', 'users', 'Кандидати'], ['questionnaires', 'list', 'Анкети кандидатів']] },
    { g: 'Персонал', items: [['onboarding', 'login', 'Прийом і адаптація'], ['templates', 'tpl', 'Шаблони адаптації'], ['offboarding', 'logout', 'Звільнення'], ['hrcontrol', 'clock', 'Кадрові події'], ['hrrequests', 'msg', 'Заявки керівників']] },
    { g: 'Розвиток', items: [['development', 'target', 'Оцінювання і розвиток']] },
    ['reports', 'chart', 'Звіти']], foot: [['settings', 'gear', 'Налаштування']] },
  manager: { name: 'Олег Савчук', home: 'dashboard', nav: [['dashboard', 'home', 'Кабінет керівника'], ['inbox', 'inbox', 'Вхідні'],
    { g: 'Моя команда', items: [['team', 'org', 'Команда'], ['absences', 'cal', 'Відсутності'], ['deadlines', 'clock', 'Найближчі строки'], ['onboarding', 'login', 'Новачки'], ['development', 'target', 'Оцінювання і ІПР']] },
    { g: 'Підбір', items: [['requisitions', 'file', 'Заявки на підбір'], ['vacancies', 'brief', 'Вакансії']] },
    ['hrrequests', 'msg', 'Заявки до HR']] },
  employee: { name: 'Марта Гнатюк', home: 'myplan', nav: [['myplan', 'flag', 'Мій план адаптації'], ['inbox', 'inbox', 'Вхідні'], ['development', 'book', 'Моє навчання'], ['care', 'heart', 'Психологічна підтримка']] },
  psych: { name: 'Ірина Лозова', home: 'schedule', nav: [['schedule', 'cal', 'Розклад'], ['consultations', 'list', 'Консультації'], ['care', 'heart', 'Запис (як бачить працівник)']] },
  military: { name: 'Віктор Дорошенко', home: 'military', nav: [['military', 'shield', 'Військовий облік'], ['inbox', 'inbox', 'Вхідні']] },
  vet: { name: 'Галина Руденко', home: 'veterans', nav: [['veterans', 'star', 'Супровід ветеранів'], ['inbox', 'inbox', 'Вхідні']] },
};
let role = 'hr';
const navIds = () => [...ROLES[role].nav, ...(ROLES[role].foot || [])].flatMap(n => Array.isArray(n) ? [n[0]] : n.items.map(i => i[0]));
function renderNav() {
  const R = ROLES[role];
  const item = ([id, i, l]) => { const c = R_COUNT[id] && R_COUNT[id](); return `<a class="item" href="#${id}" data-nav="${id}">${ic(i)}<span class="lbl">${l}</span>${c ? `<span class="cnt" aria-label="${c} нових">${c}</span>` : ''}</a>`; };
  $('#nav').innerHTML = `<a class="brand" href="#${R.home}" aria-label="AgriChain HRM — на головну"><span class="brand-mark" aria-hidden="true">Hr<i>AC</i></span><span class="brand-wm">AgriChain <b>HRM</b></span></a>
  <button class="navsearch" type="button" id="openCmdk">${ic('search')}<span>Пошук і команди</span><kbd>Ctrl K</kbd></button>` +
    R.nav.map(n => Array.isArray(n) ? item(n) : `<button class="grp" type="button" aria-expanded="true">${ic('down')}${n.g}</button><div class="grpbody">${n.items.map(item).join('')}</div>`).join('') +
    (R.foot ? `<div class="foot">${R.foot.map(item).join('')}</div>` : '');
  $('#openCmdk').onclick = openK;
  $$('.grp').forEach(g => g.onclick = () => { const ex = g.getAttribute('aria-expanded') === 'true'; g.setAttribute('aria-expanded', !ex); g.nextElementSibling.hidden = ex; });
  $('#uName').textContent = R.name; $('#uAv').textContent = ini(R.name); $('#uAv').style.background = hue(R.name);
  markNav();
}
const R_COUNT = {}; // лічильники в меню рахуються з даних
function markNav() {
  const cur = navIds().includes(CUR.name) ? CUR.name : (ROUTES[CUR.name] && ROUTES[CUR.name].parent);
  $$('.nav a.item').forEach(a => a.dataset.nav === cur ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current'));
}

/* ---------- Маршрути з ID ---------- */
// ROUTES[name] = { roles:[], parent, crumbs(arg)->'A|B', render(arg, q)->html | null (запис недоступний), bind(arg, q) }
const ROUTES = {};
let CUR = { name: '', arg: '', q: {} };
const parseHash = () => {
  const [path, qs] = (location.hash.slice(1) || ROLES[role].home).split('?');
  const [name, ...rest] = path.split('/');
  const q = Object.fromEntries(new URLSearchParams(qs || ''));
  return { name: decodeURIComponent(name), arg: decodeURIComponent(rest.join('/')), q };
};
const href = (name, arg, q) => `#${name}${arg ? '/' + encodeURIComponent(arg) : ''}${q ? '?' + new URLSearchParams(q) : ''}`;
function setQuery(q) { // оновити ?peek= без перемальовування
  const h = href(CUR.name, CUR.arg, Object.keys(q).length ? q : null); CUR.q = q;
  history.replaceState(null, '', h);
}
function gone(kind = 'record') {
  const home = ROLES[role].home;
  return `<div class="gone">${stateBox('lock', kind === 'page' ? 'Розділ недоступний' : 'Запис недоступний', kind === 'page'
    ? 'Цього розділу немає у вашій ролі або посилання застаріло. Якщо він потрібен для роботи, зверніться до адміністратора HRM.'
    : 'Запис не існує або у вас немає до нього доступу. Перевірте посилання або поверніться до списку.', `<a class="btn primary" href="#${home}">На головну</a>`)}</div>`;
}
let leaving = []; // обробники «вийшли з екрана» (закрити розкриті дані тощо)
function route() {
  const h = parseHash();
  const prev = CUR; CUR = h;
  leaving.forEach(f => f()); leaving = [];
  closeAllLayers(true);
  if (peekCtx) closePeek(true);
  const R = ROUTES[h.name];
  const view = $('#view');
  let html, crumbs;
  document.body.classList.toggle('bare', !!(R && R.bare));
  if (!R) { html = gone('page'); crumbs = 'Не знайдено'; }
  else if (!R.roles.includes(role)) { html = gone('page'); crumbs = 'Немає доступу'; }
  else {
    html = R.render(h.arg, h.q);
    if (html == null) { html = gone(); crumbs = 'Запис недоступний'; }
    else crumbs = typeof R.crumbs === 'function' ? R.crumbs(h.arg) : R.crumbs;
  }
  view.innerHTML = html;
  const parts = crumbs.split('|');
  $('#crumbs').innerHTML = parts.map((p, i) => i === parts.length - 1 ? `<span aria-current="page">${p}</span>` : `<span>${p}</span>${ic('right')}`).join('');
  document.title = parts[parts.length - 1] + ' — AgriChain HRM';
  $('#demoStates').hidden = h.name !== 'candidates';
  markNav();
  if (R && R.roles.includes(role) && html !== gone() && R.bind) R.bind(h.arg, h.q);
  if (!(R && R.keepScroll)) window.scrollTo(0, 0);
  const h1 = $('#view h1'); if (h1 && !document.activeElement.closest('#view')) { h1.tabIndex = -1; }
}
window.addEventListener('hashchange', route);

/* ---------- Табличні помічники ---------- */
const views = (list, cur, label, id = 'views') => `<div class="views" role="tablist" aria-label="${label}" id="${id}">${list.map(([k, t, n]) =>
  `<button class="tab" role="tab" type="button" id="tab-${id}-${k}" data-v="${k}" aria-selected="${k === cur}" aria-controls="${id}-panel" tabindex="${k === cur ? 0 : -1}">${t}${n != null ? ` <span class="n">${n}</span>` : ''}</button>`).join('')}</div>`;
function bindTabs(root, onPick) { // стрілки між вкладками, Tab — у вміст
  const tabs = $$('[role=tab]', root);
  tabs.forEach((t, i) => {
    t.onclick = () => onPick(t.dataset.v);
    t.onkeydown = e => {
      let j = null; if (e.key === 'ArrowRight') j = (i + 1) % tabs.length; if (e.key === 'ArrowLeft') j = (i - 1 + tabs.length) % tabs.length;
      if (e.key === 'Home') j = 0; if (e.key === 'End') j = tabs.length - 1;
      if (j != null) { e.preventDefault(); tabs[j].focus(); onPick(tabs[j].dataset.v, true); }
    };
  });
}
const sortTh = (key, label, s, cls = '') => {
  const st = s.key === key ? s.dir : null;
  return `<th class="${cls}" aria-sort="${st === 'asc' ? 'ascending' : st === 'desc' ? 'descending' : 'none'}"><button class="sortbtn" type="button" data-sort="${key}">${label}${ic(st === 'asc' ? 'up' : st === 'desc' ? 'down' : 'swap')}<span class="sr">${st ? (st === 'asc' ? ', за зростанням' : ', за спаданням') : ', без сортування'}</span></button></th>`;
};
const cycleSort = (s, key) => { if (s.key !== key) { s.key = key; s.dir = 'asc'; } else if (s.dir === 'asc') s.dir = 'desc'; else { s.key = null; s.dir = null; } };

/* ---------- Бічна панель (peek) за ID ---------- */
// ctx: { ids()->[], body(id)->html|null, foot(id)->html, full(id)->hash|null, label, onOpen(id) }
let peekCtx = null, peekId = null, peekFrom = null;
function openPeek(ctx, id, from) {
  const ids = ctx.ids(); const i = ids.indexOf(id);
  const ae = document.activeElement;
  const stepFocus = ae && (ae.id === 'dPrev' || ae.id === 'dNext') ? ae.id : null;
  let body = ctx.body(id); const denied = body == null;
  // відсутній і чужий запис: той самий текст, що й на сторінці
  if (denied) body = `<h2 id="dTitle" class="sr">Запис недоступний</h2>${stateBox('lock', 'Запис недоступний', 'Запис не існує або у вас немає до нього доступу.')}`;
  peekCtx = ctx; peekId = id; if (from) peekFrom = from;
  $('#dBody').innerHTML = body; $('#dFoot').innerHTML = !denied && ctx.foot ? ctx.foot(id) : '';
  $('#dFoot').hidden = denied || !ctx.foot;
  const more = ctx.more && ctx.more();
  const tot = ctx.total ? ctx.total() : null; // загальна кількість — лише якщо сервер її повертає
  const pos = i >= 0 ? `${num(i + 1)} з ${num(tot != null ? tot : ids.length)}${tot == null && more ? '+' : ''}` : (denied ? '' : 'поза поточним списком');
  $('#dPos').textContent = pos;
  $('#dPrev').disabled = i <= 0; $('#dNext').disabled = i < 0 || (i >= ids.length - 1 && !more);
  const full = !denied && ctx.full && ctx.full(id); $('#dFull').hidden = !full; if (full) $('#dFull').setAttribute('href', full);
  $$('#view [data-id]').forEach(t => t.classList.toggle('peeked', t.dataset.id === String(id)));
  const row = $(`#view tr[data-id="${CSS.escape(String(id))}"]`); if (row) row.scrollIntoView({ block: 'nearest' });
  const d = $('#drawer'), s = $('#scrim');
  if (d.hidden) { d.hidden = false; s.hidden = false; requestAnimationFrame(() => { d.classList.add('open'); s.classList.add('open'); }); $('#shell').inert = true; }
  setQuery({ ...CUR.q, peek: id });
  if (!denied) ctx.onOpen && ctx.onOpen(id);
  // гортання: фокус лишається на керуванні гортанням, нова позиція оголошується
  if (stepFocus) {
    const btn = document.getElementById(stepFocus);
    const other = document.getElementById(stepFocus === 'dNext' ? 'dPrev' : 'dNext');
    (btn.disabled ? other : btn).focus();
    say(`${pos}: ${($('#dTitle') || {}).textContent || ''}`);
  } else setTimeout(() => $('#dClose').focus(), 10);
}
function closePeek(silent) {
  if ($('#drawer').hidden) return;
  const d = $('#drawer'), s = $('#scrim'); d.classList.remove('open'); s.classList.remove('open');
  d.hidden = true; s.hidden = true; $('#shell').inert = false;
  $$('#view .peeked').forEach(t => t.classList.remove('peeked'));
  const id = peekId, ctx = peekCtx; peekCtx = null; peekId = null;
  if (!silent) {
    const q = { ...CUR.q }; delete q.peek; setQuery(q);
    const f = $(`#view [data-id="${CSS.escape(String(id))}"]`) || (peekFrom && peekFrom.isConnected ? peekFrom : null);
    if (f) { const t = f.matches('tr,[tabindex],a,button') ? f : f.querySelector('a,button'); (t || f).focus(); }
    ctx && ctx.onClose && ctx.onClose(id);
  }
}
const peekStep = async d => {
  if (!peekCtx) return; const ctx = peekCtx; let ids = ctx.ids(); const i = ids.indexOf(peekId); const j = i + d;
  if (i >= 0 && j >= ids.length && ctx.more && ctx.more()) { await ctx.loadMore(); ids = ctx.ids(); }
  if (i >= 0 && j >= 0 && j < ids.length) openPeek(ctx, ids[j]);
};
const focusStep = id => { const a = document.activeElement; if (!a || (a.id !== 'dPrev' && a.id !== 'dNext')) { const b = document.getElementById(id); if (!b.disabled) b.focus(); } };
function wireShell() {
  $('#dClose').onclick = () => closePeek(); $('#scrim').onclick = () => closePeek();
  $('#dNext').onclick = () => peekStep(1); $('#dPrev').onclick = () => peekStep(-1);
  $('#dFull').onclick = () => { peekFrom = null; };
  $('#collapse').onclick = e => { const c = $('#shell').classList.toggle('collapsed'); e.currentTarget.setAttribute('aria-pressed', c); e.currentTarget.setAttribute('aria-label', c ? 'Розгорнути меню' : 'Згорнути меню'); };
  $('#toastX').onclick = () => $('#toast').classList.remove('show');
}

/* ---------- Шари: діалоги, поповери, меню ---------- */
// стек шарів; Esc і пастка фокуса працюють для верхнього
const LAYERS = [];
function pushLayer(el, opts) {
  const L = { el, from: document.activeElement, ...opts }; LAYERS.push(L);
  if (opts.modal) { $('#shell').inert = true; $('#drawer').inert = true; LAYERS.slice(0, -1).forEach(x => x.el.inert = true); }
  return L;
}
function popLayer(L, restore = true) {
  const i = LAYERS.indexOf(L); if (i < 0) return; LAYERS.splice(i, 1);
  L.el.remove(); L.scrim && L.scrim.remove();
  const top = LAYERS[LAYERS.length - 1];
  if (top) top.el.inert = false;
  if (!LAYERS.some(x => x.modal)) { $('#drawer').inert = false; $('#shell').inert = !$('#drawer').hidden; }
  if (restore && L.from && L.from.isConnected) L.from.focus();
  L.onClose && L.onClose();
}
function closeAllLayers(silent) { while (LAYERS.length) popLayer(LAYERS[LAYERS.length - 1], !silent); }
// діалог: {title, body, foot, size:'sm'|'md', alert, guard()->bool (true = можна закрити), onOpen(el, close)}
function dialog(o) {
  const scrim = document.createElement('div'); scrim.className = 'scrim modal-scrim open';
  const el = document.createElement('div'); const tid = 'dlg' + Math.random().toString(36).slice(2, 7);
  el.className = `modal open ${o.size || ''}`; el.setAttribute('role', o.alert ? 'alertdialog' : 'dialog'); el.setAttribute('aria-modal', 'true'); el.setAttribute('aria-labelledby', tid);
  el.innerHTML = o.form
    ? `<div class="mh"><h2 id="${tid}">${o.title}</h2><button class="btn ghost icon sm" type="button" data-x aria-label="Закрити">${ic('x')}</button></div><div class="mb form">${o.body}</div><div class="mf">${o.foot}</div>`
    : `<div class="mb"><h2 id="${tid}">${o.title}</h2>${o.body}</div><div class="mf">${o.foot}</div>`;
  $('#layers').append(scrim, el);
  const L = pushLayer(el, { modal: true, scrim, guard: o.guard, onClose: o.onClose });
  const close = (force) => { if (!force && o.guard && !o.guard(() => popLayer(L))) return; popLayer(L); };
  L.close = close;
  scrim.onclick = () => close(); const x = $('[data-x]', el); if (x) x.onclick = () => close();
  $$('[data-cancel]', el).forEach(b => b.onclick = () => close());
  o.onOpen && o.onOpen(el, close);
  setTimeout(() => { const f = $('[autofocus]', el) || $('input,textarea,select', el) || $('[data-cancel]', el) || $('button', el); f && f.focus(); }, 10);
  return { el, close };
}
function confirmBox({ title, text, ok, danger, extra = '', onOk, cancel = 'Скасувати' }) {
  return dialog({ title, alert: true, body: `<p>${text}</p>${extra}`, foot: `<button class="btn" type="button" data-cancel>${cancel}</button><button class="btn ${danger ? 'danger' : 'primary'}" type="button" data-ok>${ok}</button>`,
    onOpen: (el, close) => { $('[data-ok]', el).onclick = () => { const r = onOk && onOk(el); if (r !== false) close(true); }; } });
}
// поповер біля кнопки (фільтри, колонки)
function popover(anchor, html, onOpen) {
  const el = document.createElement('div'); el.className = 'pop'; el.setAttribute('role', 'dialog'); el.setAttribute('aria-label', anchor.dataset.label || anchor.textContent.trim());
  el.innerHTML = html; $('#layers').append(el);
  const r = anchor.getBoundingClientRect(); const w = el.offsetWidth;
  el.style.top = Math.min(r.bottom + 4, innerHeight - el.offsetHeight - 8) + 'px'; el.style.left = Math.max(8, Math.min(r.left, innerWidth - w - 8)) + 'px';
  anchor.setAttribute('aria-expanded', 'true');
  const L = pushLayer(el, { pop: true, onClose: () => anchor.setAttribute('aria-expanded', 'false') });
  const close = () => popLayer(L); L.close = close;
  setTimeout(() => { const f = $('input,button', el); f && f.focus(); document.addEventListener('mousedown', out, true); }, 0);
  function out(e) { if (!el.contains(e.target) && e.target !== anchor && !anchor.contains(e.target)) { document.removeEventListener('mousedown', out, true); if (LAYERS.includes(L)) popLayer(L, false); } }
  onOpen && onOpen(el, close);
  return { el, close };
}
// меню (role=menu) зі стрілками
function menu(anchor, items, onPick) { // items: [{v,t,checked,disabled}] або 'sep'
  const el = document.createElement('ul'); el.className = 'menu'; el.setAttribute('role', 'menu'); el.setAttribute('aria-label', anchor.dataset.label || anchor.textContent.trim());
  el.innerHTML = items.map(it => it === 'sep' ? '<li class="sep" role="separator"></li>' : `<li role="none"><button type="button" role="${it.checked != null ? 'menuitemradio' : 'menuitem'}" ${it.checked != null ? `aria-checked="${it.checked}"` : ''} data-v="${esc(it.v)}" tabindex="-1" ${it.disabled ? 'aria-disabled="true"' : ''}>${it.checked ? ic('check') : it.checked === false ? '<span style="width:16px"></span>' : ''}${it.t}</button></li>`).join('');
  $('#layers').append(el);
  const r = anchor.getBoundingClientRect();
  el.style.top = (r.bottom + 4 + el.offsetHeight > innerHeight ? r.top - el.offsetHeight - 4 : r.bottom + 4) + 'px';
  el.style.left = Math.max(8, Math.min(r.left, innerWidth - el.offsetWidth - 8)) + 'px';
  anchor.setAttribute('aria-expanded', 'true');
  const L = pushLayer(el, { pop: true, onClose: () => anchor.setAttribute('aria-expanded', 'false') });
  const bs = $$('[role^=menuitem]', el);
  const close = (restore = true) => popLayer(L, restore); L.close = close;
  bs.forEach((b, i) => {
    b.onclick = () => { if (b.getAttribute('aria-disabled')) return; close(); onPick(b.dataset.v); };
    b.onkeydown = e => {
      const k = e.key; let j = null;
      if (k === 'ArrowDown') j = (i + 1) % bs.length; if (k === 'ArrowUp') j = (i - 1 + bs.length) % bs.length; if (k === 'Home') j = 0; if (k === 'End') j = bs.length - 1;
      if (j != null) { e.preventDefault(); bs[j].focus(); }
      if (k === 'Tab') { e.preventDefault(); close(); }
    };
  });
  setTimeout(() => { (bs.find(b => b.getAttribute('aria-checked') === 'true') || bs[0]).focus(); document.addEventListener('mousedown', out, true); }, 0);
  function out(e) { if (!el.contains(e.target) && !anchor.contains(e.target)) { document.removeEventListener('mousedown', out, true); if (LAYERS.includes(L)) popLayer(L, false); } }
}

/* ---------- Тост ---------- */
let tt;
function toast(t, kind = 'check', act, onAct) {
  const T = $('#toast'); $('#toastText').textContent = t; $('use', T).setAttribute('href', '#i-' + kind);
  T.setAttribute('role', kind === 'alert' ? 'alert' : 'status');
  const a = $('#toastAct'); a.hidden = !act; if (act) { a.textContent = act; a.onclick = () => { T.classList.remove('show'); onAct(); }; }
  T.classList.add('show'); clearTimeout(tt); tt = setTimeout(() => T.classList.remove('show'), act ? 8000 : 5000);
}

/* ---------- Командна палітра ---------- */
let kItems = [], kFrom = null;
function kSource(q) {
  q = norm(q); const out = [];
  if (q.length >= 2) {
    if (ROUTES.candidates.roles.includes(role)) C.filter(c => norm(c.n).includes(q)).slice(0, 5).forEach(c => out.push({ t: c.n, s: `кандидат · #${c.id}`, i: 'users', go: href('candidates', '', { peek: c.id }) }));
    if (ROUTES.vacancy.roles.includes(role)) VAC.filter(v => norm(v.t).includes(q) && vacVisible(v)).forEach(v => out.push({ t: v.t, s: `вакансія · ${v.dep}`, i: 'brief', go: href('vacancy', v.id) }));
  }
  navIds().forEach(id => { const n = findNav(id); if (!q || norm(n[2]).includes(q)) out.push({ t: n[2], s: 'розділ', i: n[1], go: '#' + id }); });
  if (role === 'hr' && (!q || 'новий кандидат'.includes(q))) out.push({ t: 'Додати кандидата', s: 'дія', i: 'plus', go: '#candidates?new=1' });
  return out.slice(0, 12);
}
const findNav = id => ROLES[role].nav.concat(ROLES[role].foot || []).flatMap(n => Array.isArray(n) ? [n] : n.items).find(n => n[0] === id);
function renderK() {
  kItems = kSource($('#kq').value);
  $('#klist').innerHTML = kItems.length ? kItems.map((o, i) => `<li class="o" role="option" id="ko${i}" aria-selected="${i === 0}" data-i="${i}">${ic(o.i)}${esc(o.t)}<span class="sfx">${o.s}</span></li>`).join('') : '<li class="h">Нічого не знайдено</li>';
  $('#kq').setAttribute('aria-activedescendant', kItems.length ? 'ko0' : '');
  $$('#klist .o').forEach(o => o.onclick = () => { closeK(); location.hash = kItems[+o.dataset.i].go; });
}
function openK() { kFrom = document.activeElement; $('#cmdk').hidden = false; $('#kScrim').hidden = false; $('#kScrim').classList.add('open'); $('#shell').inert = true; $('#kq').value = ''; renderK(); $('#kq').focus(); }
function closeK() { $('#cmdk').hidden = true; $('#kScrim').hidden = true; $('#shell').inert = !$('#drawer').hidden; kFrom && kFrom.isConnected && kFrom.focus(); }
function wireK() {
  $('#kScrim').onclick = closeK;
  $('#kq').addEventListener('input', renderK);
  $('#kq').addEventListener('keydown', e => {
    const os = $$('#klist .o'); if (!os.length) return; let i = os.findIndex(o => o.getAttribute('aria-selected') === 'true');
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); os[i].setAttribute('aria-selected', 'false'); i = (i + (e.key === 'ArrowDown' ? 1 : -1) + os.length) % os.length; os[i].setAttribute('aria-selected', 'true'); os[i].scrollIntoView({ block: 'nearest' }); $('#kq').setAttribute('aria-activedescendant', os[i].id); }
    if (e.key === 'Enter') { e.preventDefault(); closeK(); location.hash = kItems[i].go; }
  });
}

/* ---------- Клавіатура ---------- */
function focusables(box) { return $$('a[href],button:not([disabled]),input:not([disabled]),select,textarea,[tabindex="0"]', box).filter(x => x.offsetParent !== null && !x.closest('[inert]')); }
document.addEventListener('keydown', e => {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); $('#cmdk').hidden ? openK() : closeK(); return; }
  if (e.key === 'Escape') {
    if (!$('#cmdk').hidden) return closeK();
    const top = LAYERS[LAYERS.length - 1];
    if (top) { e.preventDefault(); return top.close ? top.close() : popLayer(top); }
    if (!$('#drawer').hidden) return closePeek();
  }
  const typing = /INPUT|TEXTAREA|SELECT/.test(document.activeElement.tagName) || document.activeElement.isContentEditable;
  if (!typing && e.key === '/' && !LAYERS.length) { const q = $('#view .search input'); if (q) { e.preventDefault(); q.focus(); } }
  if (!typing && peekCtx && !LAYERS.length && $('#cmdk').hidden) {
    if (e.key === 'j' || e.key === 'ArrowDown') { e.preventDefault(); focusStep('dNext'); peekStep(1); }
    if (e.key === 'k' || e.key === 'ArrowUp') { e.preventDefault(); focusStep('dPrev'); peekStep(-1); }
  }
  if (e.key === 'Tab') {
    const top = LAYERS.filter(l => l.modal).pop();
    const box = !$('#cmdk').hidden ? $('#cmdk') : top ? top.el : !$('#drawer').hidden ? $('#drawer') : null; if (!box) return;
    const f = focusables(box); if (!f.length) return;
    if (e.shiftKey && document.activeElement === f[0]) { e.preventDefault(); f[f.length - 1].focus(); }
    else if (!e.shiftKey && document.activeElement === f[f.length - 1]) { e.preventDefault(); f[0].focus(); }
    else if (!box.contains(document.activeElement)) { e.preventDefault(); f[0].focus(); }
  }
});
// дрібниці: демо-кнопки
document.addEventListener('click', e => { const d = e.target.closest('[data-demo]'); if (d) toast(`Демо: «${d.dataset.demo}» у прототипі не реалізовано`, 'info'); });

/* ---------- Підказка для графіків ---------- */
function tipAt(target, html) { const t = $('#tip'); t.innerHTML = html; t.hidden = false; const r = target.getBoundingClientRect(); t.style.left = Math.min(innerWidth - t.offsetWidth - 8, r.left + r.width / 2 - t.offsetWidth / 2) + 'px'; t.style.top = (r.top - t.offsetHeight - 8) + 'px'; }
const tipOff = () => $('#tip').hidden = true;

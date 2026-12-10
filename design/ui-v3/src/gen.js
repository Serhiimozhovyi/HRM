/* ---------- Загальний список: подання, пошук, рядок у два рівні, панель за ID ---------- */
// cfg: { name, roles, crumbs, title, desc, primary:[label, hash|fn], views:[[k,label,fn]], rows()->[], id(r), search(r)->text,
//        cols:[[label, cell(r), cls]], peek:{body(r), foot(r), full(r)} | link(r)->hash, group(r)->label, groupOrder:[], empty:[h,p], banner()->html, after()->html }
const LS = {};
function genList(cfg) {
  const S = LS[cfg.name] = LS[cfg.name] || { view: cfg.views ? cfg.views[0][0] : null, q: '' };
  let ROWS = [];
  const vf = () => cfg.views ? cfg.views.find(v => v[0] === S.view)[2] : () => true;
  const filtered = () => cfg.rows().filter(r => vf()(r) && (!S.q || norm(cfg.search(r)).includes(norm(S.q))));
  const ctx = cfg.peek ? { ids: () => ROWS.map(cfg.id), body: id => { const r = cfg.rows().find(x => cfg.id(x) === id); return r ? cfg.peek.body(r) : null; },
    foot: cfg.peek.foot ? id => { const r = cfg.rows().find(x => cfg.id(x) === id); return r ? cfg.peek.foot(r) : ''; } : null,
    full: cfg.peek.full ? id => { const r = cfg.rows().find(x => cfg.id(x) === id); return r && cfg.peek.full(r); } : null,
    onOpen: id => { const r = cfg.rows().find(x => cfg.id(x) === id); cfg.peek.bind && cfg.peek.bind(r); } } : null;
  function body() {
    ROWS = filtered();
    if (cfg.group) { const o = cfg.groupOrder; ROWS.sort((a, b) => o.indexOf(cfg.group(a)) - o.indexOf(cfg.group(b))); }
    const all = cfg.rows();
    $('#lViews') && ($('#lViews').innerHTML = views(cfg.views.map(([k, t, f]) => [k, t, all.filter(r => f(r) && (!S.q || norm(cfg.search(r)).includes(norm(S.q)))).length]), S.view, 'Подання списку'));
    $('#lViews') && bindTabs($('#lViews'), (v, kb) => { S.view = v; body(); if (kb) $(`#tab-views-${v}`).focus(); });
    $('#lCount').textContent = `Знайдено ${num(ROWS.length)}${S.q ? ` за запитом «${S.q}»` : ''}`;
    const box = $('#lBody');
    if (!ROWS.length) { box.innerHTML = stateBox(S.q ? 'search' : 'check', S.q ? 'Нічого не знайдено' : (cfg.empty ? cfg.empty[0] : 'Тут порожньо'), S.q ? 'Спробуйте інший запит або інше подання.' : (cfg.empty ? cfg.empty[1] : 'Записів у цьому поданні немає.'), S.q ? `<button class="btn" type="button" id="lReset">Скинути пошук</button>` : ''); const r = $('#lReset'); if (r) r.onclick = () => { S.q = ''; $('#lq').value = ''; body(); }; return; }
    let lastG = null;
    box.innerHTML = `<div class="tablewrap"><table class="dt"><caption class="sr">${cfg.title}: ${ROWS.length} записів</caption><thead><tr>${cfg.cols.map(([h, , cls]) => `<th class="${cls || ''}" ${h.includes('|') ? '' : ''}>${h || '<span class="sr">Дії</span>'}</th>`).join('')}</tr></thead><tbody>
    ${ROWS.map(r => { let g = ''; if (cfg.group) { const gl = cfg.group(r); if (gl !== lastG) { lastG = gl; const n = ROWS.filter(x => cfg.group(x) === gl).length; g = `<tr class="groupth"><td colspan="${cfg.cols.length}" scope="rowgroup">${gl} · ${n}</td></tr>`; } }
      const id = cfg.id(r); return g + `<tr data-id="${esc(id)}" tabindex="0" class="${id === peekId ? 'peeked' : ''}">${cfg.cols.map(([, cell, cls]) => `<td class="${cls || ''}">${cell(r)}</td>`).join('')}</tr>`; }).join('')}</tbody></table></div>`;
    $$('#lBody tbody tr[data-id]').forEach(tr => {
      const r = ROWS.find(x => String(cfg.id(x)) === tr.dataset.id);
      const go = () => { if (cfg.link) location.hash = cfg.link(r); else if (ctx) openPeek(ctx, cfg.id(r), tr); };
      tr.onclick = e => { if (e.target.closest('input,button,a')) return; go(); };
      tr.onkeydown = e => { if (e.target !== tr) return; if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); go(); } if (e.key === 'ArrowDown') { e.preventDefault(); let n = tr.nextElementSibling; while (n && !n.dataset.id) n = n.nextElementSibling; n && n.focus(); } if (e.key === 'ArrowUp') { e.preventDefault(); let n = tr.previousElementSibling; while (n && !n.dataset.id) n = n.previousElementSibling; n && n.focus(); } };
    });
    cfg.bindRows && cfg.bindRows(box, ctx);
  }
  ROUTES[cfg.name] = { roles: cfg.roles, crumbs: cfg.crumbs, parent: cfg.parent,
    render: (_, q) => { if (q.view && cfg.views && cfg.views.some(v => v[0] === q.view)) S.view = q.view; return `<section class="page"><div class="ph"><div><h1>${cfg.title}</h1><p class="desc">${typeof cfg.desc === 'function' ? cfg.desc() : cfg.desc}</p></div><span class="sp"></span>${cfg.primary ? `<button class="btn primary" type="button" id="lPrimary">${ic('plus')}${cfg.primary[0]}</button>` : ''}</div>
      ${cfg.banner ? cfg.banner() : ''}
      ${cfg.views ? '<div id="lViews"></div>' : ''}<div id="views-panel" role="${cfg.views ? 'tabpanel' : 'region'}" aria-label="${cfg.title}">
      <div class="toolbar"><label class="input search">${ic('search', 'mute')}<span class="sr">Пошук</span><input id="lq" type="search" placeholder="${cfg.ph || 'Пошук'}" value="${esc(S.q)}" autocomplete="off"><kbd>/</kbd></label>${cfg.tools ? cfg.tools() : ''}<span class="sp"></span></div>
      <div class="resultline" id="lCount" aria-live="polite"></div><div id="lBody"></div></div>${cfg.after ? cfg.after() : ''}</section>`; },
    bind: (_, q) => {
      body();
      let t; $('#lq').oninput = e => { clearTimeout(t); t = setTimeout(() => { S.q = e.target.value.trim(); body(); }, 250); };
      if (cfg.primary) $('#lPrimary').onclick = () => typeof cfg.primary[1] === 'function' ? cfg.primary[1]() : (location.hash = cfg.primary[1]);
      cfg.bind && cfg.bind();
      if (q.peek && ctx) openPeek(ctx, cfg.idParse ? cfg.idParse(q.peek) : q.peek, $(`#lBody tr[data-id="${CSS.escape(q.peek)}"]`));
    } };
  return { refresh: body, ctx: () => ctx, rows: () => ROWS };
}
// коментар обов'язковий (повернути, відхилити)
function commentBox({ title, text, ok, onOk, danger }) {
  dialog({ title, alert: true, body: `<p style="margin-bottom:12px">${text}</p><div class="field"><label for="cmt">Коментар<span class="req" aria-hidden="true">*</span></label><div class="input ta"><textarea id="cmt" aria-required="true" aria-describedby="cmt-e"></textarea></div><span class="err" id="cmt-e" hidden></span></div>`,
    foot: `<button class="btn" type="button" data-cancel>Скасувати</button><button class="btn ${danger ? 'danger' : 'primary'}" type="button" data-ok>${ok}</button>`,
    onOpen: (el, close) => { $('[data-ok]', el).onclick = () => { const v = $('#cmt', el).value.trim(); const e = $('#cmt-e', el);
      if (v.length < 5) { e.hidden = false; e.innerHTML = ic('alert') + 'Напишіть, що виправити (від 5 символів)'; $('.input', el).classList.add('invalid'); $('#cmt', el).setAttribute('aria-invalid', 'true'); $('#cmt', el).focus(); return; }
      close(true); onOk(v); }; } });
}

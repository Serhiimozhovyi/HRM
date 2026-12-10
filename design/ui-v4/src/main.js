/* ---------- Запуск ---------- */
wireShell(); wireK();
$('#role').onchange = e => { role = e.target.value; closePeek(true); renderNav(); location.hash = '#' + ROLES[role].home; route(); };
$('#listState').onchange = e => { CS.listState = e.target.value; renderCand(); };
$('#failServer').onchange = e => { FAIL.server = e.target.checked; };
$('#failAudit').onchange = e => { FAIL.audit = e.target.checked; };
$('#failLink').onchange = e => { FAIL.link = e.target.checked; };
$('#failConflict').onchange = e => { FAIL.conflict = e.target.checked; };
$('#srvTotal').onchange = e => { SRV.total = e.target.checked; if ($('#candBody')) { CS.allMatched = false; renderCViews(); renderCand(); } };
// роль можна задати в адресі: ?role=manager#dashboard (для перевірок і посилань)
const rq = new URLSearchParams(location.search).get('role'); if (rq && ROLES[rq]) { role = rq; $('#role').value = rq; }
renderNav(); route();

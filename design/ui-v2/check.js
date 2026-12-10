// Перевірка прототипу v2: node design/ui-v2/check.js  (потрібен playwright; headless Chromium)
const { chromium } = require('playwright');
const path = require('path');
const SCREENS = { hr: ['candidates', 'inbox', 'requisitions', 'requisition', 'vacancies', 'funnel', 'application', 'questionnaires', 'portal', 'onboarding', 'case', 'templates', 'offboarding', 'hrcontrol', 'military', 'hrrequests', 'reports', 'settings'],
  manager: ['dashboard', 'team', 'absences', 'deadlines'], employee: ['myplan', 'care'], psych: ['schedule', 'consultations', 'consultation'] };
const PEEK = ['inbox', 'requisitions', 'questionnaires', 'templates', 'offboarding', 'hrcontrol', 'military', 'hrrequests'];
(async () => {
  const file = 'file://' + path.join(__dirname, 'index.html');
  const out = path.join(__dirname, 'shots');
  const b = await chromium.launch();
  const errs = []; let checks = 0; const fail = [];
  const ok = (c, m) => { checks++; if (!c) fail.push(m); };
  for (const w of [1280, 1440, 1920]) {
    const p = await b.newPage({ viewport: { width: w, height: 900 }, deviceScaleFactor: w === 1440 ? 2 : 1 });
    p.on('pageerror', e => errs.push(`${w}: ${e.message}`));
    p.on('console', m => { if (m.type() === 'error') errs.push(`${w}: ${m.text()}`); });
    await p.goto(file);
    for (const [role, list] of Object.entries(SCREENS)) {
      await p.selectOption('#role', role); await p.waitForTimeout(80);
      for (const s of list) {
        await p.evaluate(h => { location.hash = h; }, s); await p.waitForTimeout(120);
        const r = await p.evaluate(() => {
          const vis = e => e.offsetParent !== null;
          return {
            hs: document.documentElement.scrollWidth > innerWidth,
            h1: [...document.querySelectorAll('h1')].filter(vis).length,
            small: [...document.querySelectorAll('main button:not(.switch):not(.calbar):not(.ev),main a.btn,a.item')].filter(e => vis(e) && e.offsetHeight < 24).length,
            clipped: [...document.querySelectorAll('.card dd,.kpi .k,.ph h1,.hero h1,.kcol>header,.task .as,.tasks>header')].filter(e => vis(e) && e.scrollWidth > e.clientWidth + 1).length,
            tbl: [...document.querySelectorAll('.tablewrap')].filter(e => vis(e) && e.scrollWidth > e.clientWidth + 1).length,
            nav: document.querySelectorAll('.nav a.item[aria-current="page"]').length,
            bare: document.body.classList.contains('bare'),
          };
        });
        ok(!r.hs, `${w} ${s}: горизонтальний скрол сторінки`); ok(r.h1 === 1, `${w} ${s}: h1=${r.h1}`);
        ok(r.small === 0, `${w} ${s}: ${r.small} контролів нижчі за 24px`); ok(r.clipped === 0, `${w} ${s}: обрізаний текст ×${r.clipped}`);
        ok(r.tbl === 0, `${w} ${s}: таблиця ширша за контейнер`);
        ok(r.bare || r.nav === 1, `${w} ${s}: активний пункт меню ×${r.nav}`);
        if (w === 1440) await p.screenshot({ path: `${out}/${s}.png` });
      }
    }
    await p.selectOption('#role', 'hr');
    for (const s of PEEK) {
      await p.evaluate(h => { location.hash = h; }, s); await p.waitForTimeout(120);
      await p.click('#dyn tbody tr[data-i="1"] td:nth-child(2)'); await p.waitForTimeout(350);
      ok(await p.$eval('#drawer', d => !d.hidden) && (await p.evaluate(() => location.hash)).endsWith('?peek=2'), `${w} ${s}: панель і URL`);
      ok(await p.$eval('#dTitle', t => t.textContent.trim().length > 2), `${w} ${s}: заголовок панелі`);
      ok(await p.$eval('#dBody', d => [...d.querySelectorAll('dd')].every(x => x.scrollWidth <= x.clientWidth + 1)), `${w} ${s}: поля панелі не обрізані`);
      if (w === 1440) await p.screenshot({ path: `${out}/${s}-peek.png` });
      await p.keyboard.press('Escape'); await p.waitForTimeout(300);
      ok(await p.$eval('#drawer', d => d.hidden) && await p.evaluate(() => document.activeElement.dataset.i) === '1', `${w} ${s}: Esc і повернення фокуса`);
    }
    // еталон: кандидати
    await p.evaluate(() => { location.hash = 'candidates'; }); await p.waitForTimeout(120);
    await p.click('#candBody tbody tr[data-i="6"] td:nth-child(3)'); await p.waitForTimeout(400);
    ok(await p.evaluate(() => location.hash) === '#candidates?peek=7', `${w}: URL панелі кандидата`);
    if (w === 1440) await p.screenshot({ path: `${out}/candidates-peek.png` });
    await p.keyboard.press('j'); await p.waitForTimeout(100);
    ok((await p.textContent('#dPos')).startsWith('8'), `${w}: J гортає запис`);
    await p.click('#dFoot [data-confirm]'); await p.waitForTimeout(300);
    await p.keyboard.press('Escape'); await p.waitForTimeout(250);
    ok(await p.$eval('#modal', m => m.hidden) && await p.$eval('#drawer', m => !m.hidden), `${w}: Esc закриває лише модальне`);
    await p.keyboard.press('Escape'); await p.waitForTimeout(300);
    ok(await p.$eval('#drawer', m => m.hidden), `${w}: Esc закриває панель`);
    await p.goto(file + '#requisitions?peek=3'); await p.reload(); await p.waitForTimeout(400);
    ok(await p.$eval('#drawer', m => !m.hidden), `${w}: пряме посилання відкриває панель`);
    await p.keyboard.press('Escape'); await p.waitForTimeout(300);
    await p.evaluate(() => { location.hash = 'candidates'; }); await p.waitForTimeout(120);
    for (const st of ['loading', 'empty', 'nores', 'error', 'partial', 'denied']) {
      await p.click(`.demo [data-state="${st}"]`); await p.waitForTimeout(100);
      ok(!(await p.evaluate(() => document.documentElement.scrollWidth > innerWidth)), `${w} стан ${st}: скрол`);
      if (w === 1440) await p.screenshot({ path: `${out}/candidates-${st}.png` });
    }
    await p.click('.demo [data-state="data"]');
    await p.evaluate(() => { location.hash = 'funnel'; }); await p.waitForTimeout(120);
    await p.click('.kcard'); await p.waitForTimeout(350);
    ok(await p.$eval('#drawer', d => !d.hidden), `${w}: картка воронки відкриває панель`);
    await p.keyboard.press('Escape'); await p.waitForTimeout(300);
    await p.keyboard.press('Control+k'); await p.waitForTimeout(100);
    ok(await p.$eval('#cmdk', m => !m.hidden), `${w}: Ctrl+K відкриває палітру`);
    await p.keyboard.press('Escape');
    await p.click('#collapse'); await p.waitForTimeout(250);
    ok(await p.$eval('.nav', n => n.offsetWidth) === 56, `${w}: меню згортається до 56px`);
    await p.close();
  }
  const p = await b.newPage({ viewport: { width: 1440, height: 900 }, reducedMotion: 'reduce' });
  await p.goto(file);
  ok(await p.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--ui-dur-2').trim()) === '0ms', 'reduced motion вимикає анімації');
  await b.close();
  console.log(`перевірок: ${checks}, не пройшло: ${fail.length}, помилок JS: ${errs.length}`);
  fail.concat(errs).forEach(f => console.log(' ✗ ' + f));
  process.exit(fail.length + errs.length ? 1 : 0);
})();

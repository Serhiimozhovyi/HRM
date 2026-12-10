// Перевірка прототипу: node design/ui-v1/check.js  (потрібен playwright; headless Chromium)
const { chromium } = require('playwright');
const path = require('path');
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
    for (const s of ['candidates', 'dashboard', 'requisition', 'application']) {
      await p.goto(file + '#' + s); await p.waitForTimeout(150);
      const r = await p.evaluate(() => ({
        hs: document.documentElement.scrollWidth > innerWidth,
        h1: [...document.querySelectorAll('h1')].filter(h => h.offsetParent).length,
        small: [...document.querySelectorAll('button,a.btn,a.item')].filter(e => e.offsetParent && (e.offsetHeight < 26)).length,
        clipped: [...document.querySelectorAll('.card dd,.kpi .k,.ph h1')].filter(e => e.offsetParent && e.scrollWidth > e.clientWidth + 1).length,
      }));
      ok(!r.hs, `${w} ${s}: горизонтальний скрол`); ok(r.h1 === 1, `${w} ${s}: h1=${r.h1}`);
      ok(r.small === 0, `${w} ${s}: ${r.small} контролів нижчі за 26px`); ok(r.clipped === 0, `${w} ${s}: обрізаний текст ×${r.clipped}`);
      if (w === 1440) await p.screenshot({ path: `${out}/${s}-1440.png` });
    }
    await p.goto(file + '#candidates'); await p.waitForTimeout(100);
    await p.click('#candBody tbody tr[data-i="6"] td:nth-child(3)'); await p.waitForTimeout(400);
    ok(await p.evaluate(() => location.hash) === '#candidates?peek=7', `${w}: URL панелі`);
    ok(await p.evaluate(() => document.activeElement.id) === 'dClose', `${w}: фокус у панелі`);
    if (w === 1440) await p.screenshot({ path: `${out}/candidates-peek-1440.png` });
    await p.keyboard.press('j'); await p.waitForTimeout(100);
    ok((await p.textContent('#dPos')).startsWith('8'), `${w}: J гортає запис`);
    await p.click('#dArchive'); await p.waitForTimeout(300);
    if (w === 1440) await p.screenshot({ path: `${out}/confirm-1440.png` });
    await p.keyboard.press('Escape'); await p.waitForTimeout(250);
    ok(await p.$eval('#modal', m => m.hidden) && await p.$eval('#drawer', m => !m.hidden), `${w}: Esc закриває лише модальне`);
    await p.keyboard.press('Escape'); await p.waitForTimeout(300);
    ok(await p.$eval('#drawer', m => m.hidden), `${w}: Esc закриває панель`);
    ok(await p.evaluate(() => document.activeElement.dataset.i) === '6', `${w}: фокус повернувся на рядок`);
    await p.reload(); await p.goto(file + '#candidates?peek=3'); await p.reload(); await p.waitForTimeout(400);
    ok(await p.$eval('#drawer', m => !m.hidden), `${w}: пряме посилання відкриває панель`);
    await p.keyboard.press('Escape'); await p.waitForTimeout(300);
    for (const st of ['loading', 'empty', 'nores', 'error', 'partial', 'denied']) {
      await p.click(`.demo [data-state="${st}"]`); await p.waitForTimeout(100);
      ok(!(await p.evaluate(() => document.documentElement.scrollWidth > innerWidth)), `${w} стан ${st}: скрол`);
      if (w === 1440) await p.screenshot({ path: `${out}/state-${st}-1440.png` });
    }
    await p.click('.demo [data-state="data"]');
    await p.keyboard.press('Control+k'); await p.waitForTimeout(100);
    ok(await p.$eval('#cmdk', m => !m.hidden), `${w}: Ctrl+K відкриває палітру`);
    if (w === 1440) await p.screenshot({ path: `${out}/cmdk-1440.png` });
    await p.keyboard.press('Escape');
    await p.click('#collapse'); await p.waitForTimeout(250);
    ok(await p.$eval('.nav', n => n.offsetWidth) === 56, `${w}: меню згортається до 56px`);
    await p.close();
  }
  // reduced motion
  const p = await b.newPage({ viewport: { width: 1440, height: 900 }, reducedMotion: 'reduce' });
  await p.goto(file + '#candidates');
  ok(await p.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--ui-dur-2').trim()) === '0ms', 'reduced motion вимикає анімації');
  await b.close();
  console.log(`перевірок: ${checks}, не пройшло: ${fail.length}, помилок JS: ${errs.length}`);
  fail.concat(errs).forEach(f => console.log(' ✗ ' + f));
  process.exit(fail.length + errs.length ? 1 : 0);
})();

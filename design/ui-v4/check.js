// Перевірки прототипу v4: node check.js (Chromium з Playwright). Скриншоти — у shots/.
const { chromium } = require('playwright');
const path = require('path'), fs = require('fs');
const FILE = 'file://' + path.join(__dirname, 'index.html');
const SHOTS = path.join(__dirname, 'shots'); fs.mkdirSync(SHOTS, { recursive: true });
let pass = 0, fail = 0; const fails = [];
const t = (name, ok, extra = "") => { if (process.env.V) console.log(ok ? "ok " : "XX ", name, extra); if (ok) pass++; else { fail++; fails.push(name + (extra ? ' — ' + extra : '')); } };
const ROUTES = { hr: ['inbox', 'requisitions', 'requisition/new', 'vacancies', 'vacancy/V-21', 'application/Н-105', 'candidates', 'questionnaires', 'onboarding', 'case/А-14', 'templates', 'offboarding', 'hrcontrol', 'hrrequests', 'development', 'reports', 'reports/turnover', 'reports/adapt', 'settings', 'portal', 'portal/expired'],
  manager: ['dashboard', 'inbox', 'team', 'profile/P-201', 'absences', 'deadlines', 'onboarding', 'case/А-15', 'development', 'requisitions', 'vacancies', 'vacancy/V-21', 'hrrequests'],
  employee: ['myplan', 'inbox', 'development', 'care'], psych: ['schedule', 'consultations', 'consultation/КС-501', 'care'], military: ['military', 'inbox'], vet: ['veterans', 'inbox'] };
const WIDTHS = [[1920, 1080], [1440, 900], [1280, 800], [1152, 720], [960, 600]]; // 1152 і 960 — це 1440 при масштабі 125 % і 150 %

(async () => { try {
  const b = await chromium.launch();
  const ctx = await b.newContext({ viewport: { width: 1440, height: 900 } });
  const p = await ctx.newPage(); p.setDefaultTimeout(3000); const errs = [];
  p.on('pageerror', e => errs.push(e.message)); p.on('console', m => m.type() === 'error' && errs.push(m.text()));
  let curRole = null;
  const go = async (r, h, fresh) => { if (fresh || r !== curRole) await p.goto('about:blank'); curRole = r; await p.goto(`${FILE}?role=${r}#${h}`); await p.waitForTimeout(80); };
  const ev = (f, a) => p.evaluate(f, a);
  const dom = () => p.evaluate(() => { const c = document.body.cloneNode(true); c.querySelectorAll('script').forEach(s => s.remove()); return c.innerHTML; });
  const fail = (k, on) => p.evaluate(([k, on]) => { const i = document.getElementById(k); i.checked = on; i.dispatchEvent(new Event('change')); }, [k, on]);

  /* 1. Розкладка: усі маршрути × 5 ширин */
  for (const [w, hgt] of (process.env.FLOWS ? [] : WIDTHS)) {
    await p.setViewportSize({ width: w, height: hgt });
    for (const [r, rs] of Object.entries(ROUTES)) for (const h of rs) {
      await go(r, h); const tag = `${w} ${r} #${h}`;
      const m = await ev(() => {
        const vw = document.documentElement.clientWidth;
        const out = [...document.querySelectorAll('#view *')].filter(e => { if (e.closest('.tablewrap,.board,.cal,.week,svg,.sr,[hidden]')) return false; const r = e.getBoundingClientRect(); return r.width && r.right > vw + 1; }).map(e => e.className || e.tagName).slice(0, 3);
        const noname = [...document.querySelectorAll('button,a[href],input,select,textarea,[role=tab],[role=switch]')].filter(e => e.offsetParent && !e.closest('[hidden]')).filter(e => {
          const lbl = e.getAttribute('aria-label') || e.getAttribute('aria-labelledby') || (e.labels && e.labels.length) || e.textContent.trim() || e.title || e.getAttribute('placeholder'); return !lbl; }).map(e => e.outerHTML.slice(0, 60));
        return { h1: document.querySelectorAll('#view h1').length, hs: document.documentElement.scrollWidth > vw + 1, out, noname, gone: !!document.querySelector('.gone') };
      });
      t(`один h1: ${tag}`, m.h1 === 1, 'h1=' + m.h1);
      t(`без горизонтальної прокрутки: ${tag}`, !m.hs);
      t(`ніщо не виходить за екран: ${tag}`, !m.out.length, m.out.join(','));
      t(`усі контроли мають назву: ${tag}`, !m.noname.length, m.noname.join(' | '));
      t(`маршрут доступний ролі: ${tag}`, !m.gone);
      if (w === 1440 || (w === 1280 && ['candidates', 'vacancy/V-21', 'reports'].includes(h)) || (w === 960 && ['candidates', 'requisition/new', 'case/А-14'].includes(h)))
        await p.screenshot({ path: path.join(SHOTS, `${w}-${r}-${h.replace(/[\/]/g, '_')}.png`) });
    }
  }
  await p.setViewportSize({ width: 1440, height: 900 });

  /* 2. Доступи: заборонені дані не потрапляють у DOM */
  await go('hr', 'consultation/КС-501');
  let html = await dom();
  t('кадровик: консультація недоступна', html.includes('Розділ недоступний'));
  t('кадровик: коду клієнта немає в DOM', !html.includes('К-0142') && !html.includes('Ольга Сидоренко'));
  await go('hr', 'military'); html = await dom();
  t('кадровик: військовий облік недоступний', html.includes('Розділ недоступний') && !html.includes('Максим Лисенко'));
  t('кадровик: у меню немає військового обліку', !(await ev(() => document.querySelector('#nav').textContent.includes('Військовий'))));
  await go('manager', 'vacancy/V-22'); t('керівник: чужа вакансія → «Запис недоступний»', (await dom()).includes('Запис недоступний'));
  await go('hr', 'vacancy/V-99'); t('неіснуюча вакансія → той самий текст', (await dom()).includes('Запис недоступний'));
  await go('manager', 'profile/P-999'); t('неіснуючий профіль → «Запис недоступний»', (await dom()).includes('Запис недоступний'));

  /* 3. Психолог: розкриття через журнал */
  await go('psych', 'consultation/КС-501');
  t('імені немає в DOM до розкриття', !(await dom()).includes('Ольга Сидоренко'));
  await fail('failAudit', true); await p.click('#revealName'); await p.waitForTimeout(600);
  t('збій журналу: ім\'я не показано', !(await dom()).includes('Ольга Сидоренко') && await p.isVisible('.reveal-err'));
  await fail('failAudit', false); await p.click('#revealName'); await p.waitForTimeout(600);
  t('журнал працює: ім\'я показано', (await dom()).includes('Ольга Сидоренко'));
  t('нотатки лишились закритими (окрема кнопка)', await p.isVisible('#revealNotes'));
  await p.evaluate(() => location.hash = '#schedule'); await p.waitForTimeout(80); await p.evaluate(() => location.hash = '#consultation/КС-501'); await p.waitForTimeout(80);
  t('після виходу ім\'я знову приховано', !(await dom()).includes('Ольга Сидоренко'));
  await p.screenshot({ path: path.join(SHOTS, 'flow-psych-reveal.png') });

  /* 4. Кандидати: 1000 записів */
  await go('hr', 'candidates');
  const typeQ = async v => { await p.fill('#q', v); await p.waitForTimeout(v.length <= 2 ? 1000 : 600); };
  const rl = async () => (await p.textContent('#resultline')).replace(/\s/g, ' ').replace(/(\d) (\d{3})/g, '$1$2');
  t('1000 кандидатів', (await rl()).includes('з 1000'), await rl());
  t('перша порція 50 рядків', (await p.$$eval('#candBody tbody tr', r => r.length)) === 50);
  await typeQ('Мирошник');
  const nM = await p.$$eval('#candBody tbody tr', r => r.length);
  t('пошук за прізвищем', nM >= 1 && (await p.textContent('#candBody tbody tr')).includes('Мирошник'));
  await typeQ('050 123 45 07');
  t('пошук за цифрами телефону', (await p.$$eval('#candBody tbody tr', r => r.length)) === 1 && (await p.textContent('#candBody tbody')).includes('Тарас Мирошник'));
  await typeQ('1005');
  t('пошук за ID', (await p.textContent('#candBody tbody')).includes('Петро Сидоренко'));
  await typeQ('');
  // фільтр-попover
  await p.click('#fchips [data-f="c"]'); t('поповер фільтра відкрито', await p.isVisible('.pop'));
  const lubny = await ev(() => C.filter(c => c.c === 'Лубни').length);
  await p.check('.pop input[value="Лубни"]'); await p.click('.pop [data-apply]'); await p.waitForTimeout(100);
  t('фільтр «Лубни» застосовано', (await rl()).includes(`Знайдено ${lubny} `), await rl());
  t('чип фільтра підсвічено', await p.isVisible('#fchips .fchip.on'));
  await p.click('#fchips [data-f="c"]'); await p.keyboard.press('Escape'); t('Esc закриває поповер', !(await p.isVisible('.pop')));
  // подання
  const mine = await ev(() => C.filter(c => c.own && c.c === 'Лубни').length);
  t('лічильник подання «Мої» рахує з фільтром', (await p.textContent('#tab-views-mine')).includes(String(mine)));
  await p.click('#tab-views-mine'); await p.waitForTimeout(80);
  t('подання «Мої» фільтрує', (await rl()).includes(`Знайдено ${mine}`), await rl());
  await p.click('#reset'); await p.waitForTimeout(80);
  t('«Скинути все» повертає 1000', (await rl()).startsWith('Знайдено 1'));
  // сортування
  await p.click('[data-sort="n"]'); await p.waitForTimeout(80);
  t('сортування за ім\'ям: aria-sort', (await p.getAttribute('th:has([data-sort="n"])', 'aria-sort')) === 'ascending');
  const first = await p.textContent('#candBody tbody tr:first-child b'); const exp = await ev(() => [...C].sort((a, b) => a.n.localeCompare(b.n, 'uk') || a.id - b.id)[0].n);
  t('перший рядок за абеткою', first === exp, first + ' vs ' + exp);
  await p.click('[data-sort="n"]'); await p.click('[data-sort="n"]'); await p.waitForTimeout(80);
  t('третій клік прибирає сортування', (await p.getAttribute('th:has([data-sort="n"])', 'aria-sort')) === 'none');
  // вибір
  await p.check('#all'); await p.waitForTimeout(60);
  t('вибір завантажених: 50', (await p.textContent('#bulkN')).includes('50'));
  t('пропозиція «Вибрати всіх за фільтром»', await p.isVisible('#selAll'));
  await p.click('#selAll'); t('вибрано всіх 1000', (await p.textContent('#bulkN')).replace(/\s/g, '').includes('1000'));
  await typeQ('Коваль');
  t('зміна пошуку скидає вибір', await p.isHidden('#bulk'));
  t('скидання оголошено', (await p.textContent('#live')).includes('Вибір скинуто'));
  await typeQ('');
  // групова дія з частковим збоєм
  await p.check('#candBody tbody tr:nth-child(1) [data-sel]'); await p.check('#candBody tbody tr:nth-child(2) [data-sel]'); await p.check('#candBody tbody tr:nth-child(3) [data-sel]');
  await fail('failServer', true); await p.click('#bRes'); t('резерв: діалог показує активні найми', (await p.textContent('.modal')).includes('Активні найми'));
  await p.check('.modal input[value="keep"]'); await p.click('#rs-ok'); await p.waitForTimeout(700);
  t('частковий збій: тост з «Повторити»', (await p.textContent('#toast')).includes('Не вдалося') && await p.isVisible('#toastAct'));
  t('невдалі лишились вибраними', (await p.textContent('#bulkN')).includes('2'));
  t('тост не перекриває панель групових дій', await ev(() => { const a = document.querySelector('#toast').getBoundingClientRect(), b = document.querySelector('#bulk').getBoundingClientRect(); return a.bottom <= b.top || a.top >= b.bottom || a.right <= b.left || a.left >= b.right; }));
  await fail('failServer', false); await p.click('#bulkClear');
  // сторінки
  await ev(() => document.querySelector('#toast').classList.remove('show')); await p.click('#pMore'); await p.waitForTimeout(500);
  t('«Показати ще»: 100 рядків', (await p.$$eval('#candBody tbody tr', r => r.length)) === 100);
  t('«Показати ще»: фокус на першому новому рядку', await ev(() => document.activeElement.getAttribute('aria-rowindex') === '52'));
  await go('hr', 'candidates', true);
  // панель за ID
  const id1 = await p.getAttribute('#candBody tbody tr:nth-child(4)', 'data-id');
  await p.click('#candBody tbody tr:nth-child(4) td:nth-child(3)'); await p.waitForTimeout(100);
  t('панель відкрито за ID', (await p.evaluate(() => location.hash)).includes('peek=' + id1));
  await p.keyboard.press('j'); await p.waitForTimeout(60);
  const id2 = await p.getAttribute('#candBody tbody tr:nth-child(5)', 'data-id');
  t('J — наступний за ID', (await p.evaluate(() => location.hash)).includes('peek=' + id2));
  t('позиція «5 з 1 000»', (await p.textContent('#dPos')).replace(/\s/g, '').startsWith('5з1'));
  await p.keyboard.press('Escape'); await p.waitForTimeout(60);
  t('Esc закриває панель', await p.isHidden('#drawer'));
  t('фокус повернувся на рядок', await ev(id => document.activeElement && document.activeElement.dataset.id === id, id2));
  await go('hr', 'candidates?peek=1005', true); await p.waitForTimeout(100);
  t('перезавантаження з ?peek=1005 відкриває картку', (await p.textContent('#dTitle')) === 'Петро Сидоренко');
  await p.screenshot({ path: path.join(SHOTS, 'flow-peek.png') });
  await go('hr', 'candidates?peek=999999'); await p.waitForTimeout(100);
  t('неіснуючий ?peek: панель «Запис недоступний»', await p.isVisible('#drawer') && (await p.textContent('#dBody')).includes('Запис недоступний') && await p.isHidden('#dFoot'));
  await p.keyboard.press('Escape');
  // колонки, щільність
  await go('hr', 'candidates');
  await p.click('#colsBtn'); await p.uncheck('.pop [data-col="p"]'); await p.click('.pop [data-done]');
  t('колонку «Телефон» сховано', !(await p.textContent('#candBody thead')).includes('Телефон'));
  await p.click('#colsBtn'); await p.click('.pop [data-def]'); await p.click('.pop [data-done]');
  await p.click('.seg [data-d="compact"]'); t('щільні рядки', await p.isVisible('table.dt.compact'));
  await p.click('.seg [data-d=""]');
  // стани списку
  for (const s of ['loading', 'empty', 'error', 'partial']) { await p.selectOption('#listState', s); await p.waitForTimeout(40); await p.screenshot({ path: path.join(SHOTS, `state-candidates-${s}.png`) }); t(`стан списку: ${s}`, s === 'loading' ? await p.isVisible('.sk') : s === 'partial' ? await p.isVisible('.banner.warn') : await p.isVisible('.state')); }
  await p.selectOption('#listState', 'data');

  /* 5. «Новий кандидат» */
  await p.click('#newCand'); t('діалог відкрито', await p.isVisible('.modal.md'));
  t('ширина діалогу 560', Math.round((await p.$eval('.modal.md', e => e.getBoundingClientRect().width))) === 560);
  t('фокус у полі ПІБ', await ev(() => document.activeElement.id === 'nc-n'));
  await p.click('#nc-save'); await p.waitForTimeout(60);
  t('порожня форма: помилки', await p.isVisible('#nc-n-e') && await p.isVisible('#nc-c-e') && await p.isVisible('#nc-d-e'));
  t('фокус на першому полі з помилкою', await ev(() => document.activeElement.id === 'nc-n'));
  await p.screenshot({ path: path.join(SHOTS, 'flow-new-errors.png') });
  await p.fill('#nc-n', 'Тестовий Кандидат'); await p.fill('#nc-e', 't.myroshnyk@example.com'); await p.press('#nc-e', 'Tab'); await p.waitForTimeout(60);
  t('дублікат за email: «Відкрити наявну картку»', await p.isVisible('#nc-open'));
  await p.screenshot({ path: path.join(SHOTS, 'flow-new-duplicate.png') });
  await p.fill('#nc-e', 'new.person@example.com'); await p.fill('[data-ph="0"]', '+380 67 000 00 00'); await p.press('[data-ph="0"]', 'Tab'); await p.waitForTimeout(60);
  t('закритий збіг: нейтральне повідомлення без даних', await p.isVisible('#nc-bycontact') && !(await p.textContent('#nc-match')).match(/#\d{4}/));
  await p.fill('[data-ph="0"]', '+380 67 111 22 33'); await p.press('[data-ph="0"]', 'Tab'); await p.waitForTimeout(60);
  t('другий телефон додається', (await p.click('#nc-addp'), await p.$$eval('[data-ph]', e => e.length)) === 2);
  await p.click('[data-rm="1"]');
  await p.fill('#nc-s', 'rob'); await p.waitForTimeout(350); await p.keyboard.press('ArrowDown'); await p.keyboard.press('Enter');
  t('комбобокс джерела: клавіатура', (await p.inputValue('#nc-s')) === 'robota.ua');
  await p.click('#nc-d-b'); t('календар відкрито', await p.isVisible('#nc-cal'));
  t('майбутні дати вимкнено', await p.$eval('#nc-cal [data-t]:last-of-type', () => true) && (await p.$$eval('#nc-cal button[disabled]', e => e.length)) > 0);
  await p.click('#nc-cal [data-q="0"]'); t('дату вибрано', (await p.inputValue('#nc-d')) === '10.12.2026');
  await fail('failServer', true); await p.click('#nc-save'); await p.waitForTimeout(900);
  t('збій сервера: повідомлення, дані лишились', (await p.textContent('#nc-err')).includes('Не вдалося') && (await p.inputValue('#nc-n')) === 'Тестовий Кандидат');
  await fail('failServer', false);
  await p.keyboard.press('Escape'); await p.waitForTimeout(60);
  t('Esc з чернеткою питає підтвердження', (await p.$$('.modal')).length === 2);
  await p.click('.modal:last-child [data-cancel]'); t('«Повернутися до форми» лишає форму', (await p.$$('.modal')).length === 1);
  await ev(() => { const b = document.querySelector('#nc-save'); b.click(); b.click(); }); await p.waitForTimeout(1000);
  const newCount = await ev(() => C.filter(c => c.n === 'Тестовий Кандидат').length);
  t('подвійне натискання створює одного', newCount === 1, String(newCount));
  t('після створення відкрито панель нового', (await p.textContent('#dTitle')) === 'Тестовий Кандидат');
  await p.keyboard.press('Escape');

  /* 6. Воронка і найм */
  await go('hr', 'vacancy/V-21');
  t('6 колонок воронки', (await p.$$('.kcol')).length === 6);
  t('лише активні найми V-21', (await p.$$('.kcard')).length === await ev(() => H.filter(h => h.vid === 'V-21' && !h.closed).length));
  await p.screenshot({ path: path.join(SHOTS, 'flow-funnel.png') });
  await p.click('[data-stage-btn="Н-107"]'); t('меню етапів', await p.isVisible('.menu')); await p.waitForTimeout(50);
  await p.keyboard.press('ArrowDown'); await p.keyboard.press('Enter'); await p.waitForTimeout(60);
  t('підтвердження зміни етапу', (await p.textContent('.modal h2')).includes('Співбесіда з керівником'));
  await p.click('.modal [data-ok]'); await p.waitForTimeout(700);
  t('Н-107 у колонці 4', await p.$eval('.kcol[data-stage="3"]', e => !!e.querySelector('[data-id="Н-107"]')));
  t('Н-108 (той самий кандидат) не змінився', await ev(() => H.find(h => h.id === 'Н-108').stg === 5));
  await fail('failServer', true);
  const h103 = await ev(() => { const h = H.find(x => x.id === 'Н-103'); return { in: h.in, since: h.since, over: overSla(h) }; });
  await p.click('[data-stage-btn="Н-103"]'); await p.click('.menu [data-v="4"]'); await p.click('.modal [data-ok]'); await p.waitForTimeout(100);
  t('поки зберігається: кнопку етапу вимкнено', await p.isDisabled('[data-stage-btn="Н-103"]'));
  await ev(() => changeStage(H.find(h => h.id === 'Н-103'), 2, () => {})); await p.waitForTimeout(50);
  t('друга зміна під час збереження не стартує', (await p.textContent('#toast')).includes('ще зберігається') && (await p.$$('.modal')).length === 0);
  await p.waitForTimeout(800);
  t('збій: картку повернуто', await p.$eval('.kcol[data-stage="1"]', e => !!e.querySelector('[data-id="Н-103"]')) && (await p.textContent('#toast')).includes('повернуто'));
  const h103b = await ev(() => { const h = H.find(x => x.id === 'Н-103'); return { in: h.in, since: h.since, over: overSla(h) }; });
  t('збій: відновлено дні, дату входу і прострочення', JSON.stringify(h103) === JSON.stringify(h103b), JSON.stringify(h103b));
  t('збій: картка показує попередні дні', (await p.textContent('[data-id="Н-103"]')).includes(h103.in + ' дн'));
  await fail('failServer', false);
  // перетягування
  await p.dragAndDrop('[data-id="Н-101"]', '.kcol[data-stage="1"]'); await p.waitForTimeout(60);
  t('перетягування відкриває підтвердження', await p.isVisible('.modal'));
  await p.click('.modal [data-ok]'); await p.waitForTimeout(700);
  t('перетягнута картка в новій колонці', await p.$eval('.kcol[data-stage="1"]', e => !!e.querySelector('[data-id="Н-101"]')));
  await p.click('[data-open="Н-105"]'); await p.waitForTimeout(60);
  t('панель найму', (await p.textContent('#dTitle')) === 'Тарас Мирошник');
  await p.click('#dFull'); await p.waitForTimeout(100);
  t('сторінка найму за ID', (await p.evaluate(() => location.hash)).startsWith('#application/'));
  t('на сторінці одна головна дія «Змінити етап»', (await p.$$('.rechero .btn.primary')).length === 1);
  await go('hr', 'application/Н-107');
  t('інші найми кандидата показано', (await p.textContent('#appPage')).includes('Н-108'));

  /* 7. Вхідні → заявки */
  await go('hr', 'inbox');
  const nIn = (await p.$$('#lBody tbody tr[data-id]')).length;
  await p.click('[data-open-req="З-31"]'); await p.click('#iOk'); await p.waitForTimeout(700);
  t('рішення прибирає рядок', (await p.$$('#lBody tbody tr[data-id]')).length === nIn - 1);
  t('заявка З-31 погоджена', await ev(() => REQ.find(r => r.id === 'З-31').st === 'ok'));
  await go('hr', 'requisitions'); t('у заявках статус оновлено', (await p.textContent('tr[data-id="З-31"]')).includes('Погоджено'));
  await p.click('tr[data-id="З-26"] td:first-child'); t('заявка у фінконтролера — без кнопок HR', !(await p.isVisible('#rOk')));
  // нова заявка
  await go('manager', 'requisition/new'); await p.fill('#f3', '0'); await p.click('#rqSend');
  t('нова заявка: валідація', await p.isVisible('#f1e') && await p.isVisible('#f3e'));
  await p.fill('#f1', 'Агроном-тестовий'); await p.fill('#f3', '2'); await p.click('#rqSend'); await p.waitForTimeout(900);
  t('нова заявка відкривається в списку за ID', (await p.evaluate(() => location.hash)).includes('peek='));

  /* 8. Повернення з коментарем */
  await go('hr', 'hrrequests'); await p.click('tr[data-id="ЗК-14"] td:first-child'); await p.click('#hqBack'); await p.click('.modal [data-ok]');
  t('«Повернути автору» без коментаря — помилка', await p.isVisible('#cmt-e'));
  await p.fill('#cmt', 'Додайте дату повернення'); await p.click('.modal [data-ok]'); await p.waitForTimeout(60);
  t('повернуто з коментарем', (await p.textContent('#dBody')).includes('Додайте дату повернення'));

  /* 9. Адаптація, план, строки */
  await go('hr', 'case/А-14'); const c0 = await p.textContent('#caseCnt');
  await p.click('#casePage .task:not(.done) input'); await p.waitForTimeout(60);
  t('лічильник кейсу оновлюється', (await p.textContent('#caseCnt')) !== c0);
  await go('employee', 'myplan'); t('наступний крок першим', await p.isVisible('.next'));
  t('заблоковані кроки з причиною', (await p.textContent('#planPage')).includes('Відкриється після'));
  await go('manager', 'deadlines'); const groups = await p.$$eval('.groupth', e => e.map(x => x.textContent.split(' ·')[0]));
  t('строки згруповано по порядку', JSON.stringify(groups) === JSON.stringify(['Прострочені', 'Цього тижня', 'Пізніше']), groups.join(','));
  await go('manager', 'absences'); await p.click('#mNext'); t('перемикання місяця', (await p.textContent('#mLbl')).startsWith('Січень'));
  await p.click('[data-mode="list"]'); t('відсутності списком', await p.isVisible('#absBody table'));
  await go('manager', 'team'); await p.click('tr[data-id="P-201"] td:first-child'); await p.click('.df a.btn.primary'); await p.waitForTimeout(80);
  t('команда → профіль за ID', (await p.evaluate(() => location.hash)) === '#profile/P-201');
  await go('manager', 'dashboard'); t('кабінет: «Потребує рішення» першим', (await p.$eval('#view .page > :nth-child(2)', e => e.textContent)).includes('Потребує рішення'));

  /* 10. Запис до психолога */
  await go('employee', 'care'); await p.click('[data-s="14:00"]'); await p.click('#book'); await p.waitForTimeout(800);
  t('зайнятий час: години оновлено', (await p.textContent('#slotMsg')).includes('щойно зайняли') && await p.isDisabled('[data-s="14:00"]'));
  await p.click('[data-s="16:00"]'); await p.click('#book'); await p.waitForTimeout(800);
  t('запис: підсумок', (await p.textContent('#carePage')).includes('Ви записані') && (await p.textContent('.summary')).includes('16:00'));
  await go('psych', 'schedule'); await p.click('#wNext'); t('розклад: наступний тиждень', (await p.textContent('#schPage')).includes('14–18 грудня'));

  /* 11. Військовий облік, ветерани */
  await go('military', 'military'); await fail('failAudit', true); await p.click('tr[data-id="ВО-1"] td:first-child'); await p.waitForTimeout(500);
  t('збій журналу: дані картки не показано', !(await p.textContent('#dBody')).includes('31.03.2027'));
  await fail('failAudit', false); await p.keyboard.press('Escape'); await p.click('tr[data-id="ВО-1"] td:first-child'); await p.waitForTimeout(500);
  t('журнал працює: дані показано', (await p.textContent('#dBody')).includes('31.03.2027'));
  await p.keyboard.press('Escape');
  await go('vet', 'veterans'); await p.click('tr[data-id="В-017"] td:first-child'); await p.click('#vHand'); await p.selectOption('#vTo', { index: 1 }); await p.click('#vGo');
  t('передача: отримувач показаний до підтвердження', (await p.textContent('.summary')).includes('Андрій Гордієнко'));
  await p.click('#vGo'); await p.waitForTimeout(60); t('супровід передано', await ev(() => VETS[0].cur === 'Андрій Гордієнко'));

  /* 12. Звіти й налаштування */
  await go('hr', 'reports'); t('6 стовпців', (await p.$$('#chartBox .bar')).length === 6);
  await p.focus('#chartBox .bar'); t('підказка на фокус', await p.isVisible('#tip'));
  t('таблиця даних', (await p.$$('details.dtable tbody tr')).length === 6);
  await p.click('#tab-rtabs-turnover'); await p.waitForTimeout(100); t('плинність: лінія і 12 точок', (await p.$$('#chartBox .dot')).length === 12);
  await p.screenshot({ path: path.join(SHOTS, 'flow-report-turnover.png') });
  await go('hr', 'reports/adapt'); t('порожня когорта — «н/д», не нуль', (await p.textContent('#chartBox')).includes('н/д'));
  await go('hr', 'settings'); await p.click('[data-sw="tg"]'); t('панель незбережених змін', await p.isVisible('#setReview'));
  await p.click('#setReview'); t('перегляд змін', (await p.textContent('.diff')).includes('Telegram'));
  await fail('failServer', true); await p.click('#setSave'); await p.waitForTimeout(800);
  t('збій збереження: відкат', (await p.getAttribute('[data-sw="tg"]', 'aria-checked')) === 'false');
  await fail('failServer', false);

  /* 13. v4: конфлікт версії, заявка, резерв, межі доступу, клавіатура, курсор, шаблони, звіти */
  await go('hr', 'vacancy/V-21'); await fail('failConflict', true);
  await p.click('[data-stage-btn="Н-106"]'); await p.click('.menu [data-v="5"]'); await p.click('.modal [data-ok]'); await p.waitForTimeout(800);
  const st106 = await ev(() => H.find(h => h.id === 'Н-106').stg);
  t('конфлікт: показано фактичний етап з сервера', st106 !== 5 && (await p.textContent('#toast')).includes('щойно змінила') && await p.$eval(`.kcol[data-stage="${st106}"]`, e => !!e.querySelector('[data-id="Н-106"]')));
  await fail('failConflict', false);
  // заявка: при збої відновлюється і попередній коментар
  await ev(() => { const r = REQ.find(x => x.id === 'З-26'); r.who = 'HR'; r.cmt = 'Попередній коментар'; });
  await go('hr', 'requisitions'); await p.click('tr[data-id="З-26"] td:first-child'); await p.click('#rNo'); await p.fill('#cmt', 'Новий коментар про бюджет');
  await fail('failServer', true); await p.click('.modal [data-ok]'); await p.waitForTimeout(700);
  t('відмова не збереглась: статус і коментар відновлено', await ev(() => { const r = REQ.find(x => x.id === 'З-26'); return r.st === 'wait' && r.cmt === 'Попередній коментар'; }));
  await fail('failServer', false); await p.keyboard.press('Escape');
  // резерв із закриттям наймів: однаково у списку, панелі й на дошці
  await go('hr', 'candidates?peek=1009', true); await p.waitForTimeout(100);
  await p.click('#dFoot button:has-text("У резерв")'); t('резерв: вибір дії з наймами', await p.isVisible('.modal input[value="close"]'));
  await p.click('#rs-ok'); await p.waitForTimeout(700);
  t('резерв: найм закрито', await ev(() => !!H.find(h => h.id === 'Н-110').closed));
  t('резерв: панель показує завершений найм', (await p.textContent('#dBody')).includes('Завершені найми') && (await p.textContent('#dBody')).includes('Резерв'));
  t('резерв: у списку етап «Резерв»', (await p.textContent('#candBody tr[data-id="1009"]')).includes('Резерв'));
  await go('hr', 'vacancy/V-22'); t('резерв: найму немає на дошці', !(await p.$('[data-id="Н-110"]')));
  await go('hr', 'application/Н-110'); t('резерв: картка найму закрита, без зміни етапу', (await p.textContent('#appPage')).includes('Найм закрито') && !(await p.$('#appStage')));
  // новий кандидат: усі поля, збій прив'язки, закритий збіг з вакансією
  await go('hr', 'candidates'); await p.click('#newCand');
  await p.fill('#nc-n', 'Повна Форма'); await p.fill('[data-ph="0"]', '+380 50 111 22 33'); await p.click('#nc-addp'); await p.fill('[data-ph="1"]', '+380 67 444 55 66');
  await p.fill('#nc-s', 'work'); await p.waitForTimeout(350); await p.keyboard.press('ArrowDown');
  await p.keyboard.press('Escape'); await p.waitForTimeout(60);
  t('Esc у списку джерел закриває лише список', await p.isHidden('#nc-s-list') && (await p.$$('.modal')).length === 1);
  await p.keyboard.press('ArrowDown'); await p.keyboard.press('Enter');
  await p.fill('#nc-d', '01.12.2026'); await p.selectOption('#nc-v', 'V-25');
  const nH = await ev(() => H.length);
  await fail('failLink', true); await p.click('#nc-save'); await p.waitForTimeout(1500);
  t('збій прив\'язки: кандидат один', await ev(() => C.filter(c => c.n === 'Повна Форма').length === 1));
  t('збій прив\'язки: панель пропонує повтор', await p.isVisible('#pkLinkRetry'));
  const dB = (await p.textContent('#dBody')).replace(/\s+/g, ' ');
  t('збережено обидва телефони', dB.includes('+380 50 111 22 33') && dB.includes('+380 67 444 55 66'));
  t('збережено дату згоди', dB.includes('01.12.2026'));
  t('порожнє місто не стало «Полтава»', await ev(() => C.find(c => c.n === 'Повна Форма').c === ''));
  await fail('failLink', false); await p.click('#pkLinkRetry'); await p.waitForTimeout(800);
  t('повтор прив\'язки: один найм, кандидат той самий', await ev(n => H.length === n + 1 && C.filter(c => c.n === 'Повна Форма').length === 1, nH) && !(await p.$('#pkLinkRetry')));
  await p.keyboard.press('Escape');
  await p.click('#newCand'); await p.fill('#nc-n', 'Закритий Збіг'); await p.fill('[data-ph="0"]', '+380 67 000 00 00'); await p.press('[data-ph="0"]', 'Tab'); await p.waitForTimeout(60);
  t('закритий збіг: «Продовжити можна за контактом»', (await p.textContent('#nc-match')).includes('Продовжити можна за контактом'));
  await p.click('#nc-bycontact'); t('за контактом без вакансії — помилка під полем', await p.isVisible('#nc-v-e') && (await p.$$('.modal')).length === 1);
  await p.selectOption('#nc-v', 'V-21'); await fail('failServer', true); await p.click('#nc-bycontact'); await p.waitForTimeout(800);
  t('за контактом: збій — форма лишилась з помилкою', (await p.textContent('#nc-err')).includes('Не вдалося') && (await p.$$('.modal')).length === 1);
  await fail('failServer', false); await p.click('#nc-bycontact'); await p.waitForTimeout(800);
  t('за контактом: успіх лише після відповіді', (await p.$$('.modal')).length === 0 && (await p.textContent('#toast')).includes('Запит на вакансію'));
  // межі доступу психолога: список, розклад, пряме посилання
  await go('psych', 'consultations'); t('психолог: у списку лише свої консультації', !(await dom()).includes('К-0230'));
  await go('psych', 'consultation/КС-503'); t('психолог: чужа консультація за посиланням — «Запис недоступний»', (await dom()).includes('Запис недоступний') && !(await dom()).includes('К-0230'));
  t('сервер не віддає ім\'я чужого клієнта', await ev(() => SECURE.name('КС-503').then(() => false, () => true)));
  await go('psych', 'consultation/КС-501'); await p.click('#revealNotes'); await p.waitForTimeout(600);
  t('нотатки: нейтральна демо-заглушка', (await p.textContent('#prevBox')).includes('Демо-заглушка') && await p.isVisible('#revealName'));
  // клавіатура: «Наступний» лишає фокус і оголошує; межа порції; повернення з повної картки
  await go('hr', 'candidates', true);
  await p.click('#candBody tbody tr:nth-child(2) td:nth-child(3)'); await p.waitForTimeout(100);
  await p.focus('#dNext'); await p.keyboard.press('Enter'); await p.waitForTimeout(100);
  t('Enter на «Наступний»: фокус лишився', await ev(() => document.activeElement.id === 'dNext'));
  t('нова позиція оголошена', (await p.textContent('#live')).includes('3 з'));
  await p.keyboard.press('Escape');
  await p.click('#candBody tbody tr:nth-child(50) td:nth-child(3)'); await p.waitForTimeout(100);
  await p.click('#dNext'); await p.waitForTimeout(600);
  t('межа порції: «Наступний» довантажує і відкриває 51-й', (await p.$$eval('#candBody tbody tr', r => r.length)) === 100 && (await p.textContent('#dPos')).replace(/\s/g, '').startsWith('51з'));
  await p.keyboard.press('Escape');
  // повернення з повної картки: беремо кандидата з активним наймом (1001), прокручуємо таблицю до нього
  const top0 = await ev(() => { const w = document.querySelector('#candWrap'), tr = w.querySelector('tr[data-id="1001"]'); w.scrollTop = Math.max(0, tr.offsetTop - 200); return w.scrollTop; });
  await p.click('#candBody tr[data-id="1001"] td:nth-child(3)'); await p.waitForTimeout(150);
  await p.click('#dFull'); await p.waitForTimeout(200); t('повна картка найму відкрита', (await p.evaluate(() => location.hash)).startsWith('#application/'));
  await p.goBack(); await p.waitForTimeout(300); await p.keyboard.press('Escape'); await p.waitForTimeout(100);
  const back = await ev(() => ({ n: document.querySelectorAll('#candBody tbody tr').length, top: document.querySelector('#candWrap').scrollTop, f: document.activeElement.dataset.id }));
  t('повернення з картки: порція, рядок і прокрутка відновлені', back.n === 100 && Math.abs(back.top - top0) < 80 && back.f === '1001', JSON.stringify(back) + ' top0=' + top0);
  // курсор без загальної кількості
  await fail('srvTotal', false); await p.waitForTimeout(80);
  t('без total: «Завантажено, є ще»', (await p.textContent('#resultline')).includes('є ще'));
  t('без total: у поданнях немає лічильників', !(await p.$('#cViews .n')));
  await ev(() => { window.scrollTo(0, 0); document.querySelector('#candWrap').scrollTop = 0; });
  await p.check('#all'); t('без total: немає «Вибрати всіх за фільтром»', await p.isHidden('#selbar')); await p.click('#bulkClear');
  await fail('srvTotal', true);
  await typeQ('Ко'); await p.fill('#q', 'Коваленко'); await p.waitForTimeout(1200);
  t('застаріла відповідь відкинута: результат за останнім запитом', (await p.$$eval('#candBody tbody tr', r => r.every(x => x.textContent.includes('Коваленко')))) && (await p.textContent('#resultline')).includes('Коваленко'));
  await typeQ('Мирошник'); t('кінець списку: «Це всі результати»', await p.isVisible('#pEnd'));
  await typeQ('');
  // шаблони: суми за етапами, копія як окрема чернетка, збій зберігає форму
  await go('hr', 'templates');
  t('шаблони: «Задач» = сума етапів', await ev(() => TPL.every(t => tplSum(t[0]) === TPL_ST[t[0]].reduce((a, x) => a + x[2], 0))) && (await p.textContent('tr[data-id="ТП-3"]')).includes('15'));
  await p.click('tr[data-id="ТП-2"] td:first-child'); await p.click('#tplCopy'); await p.fill('#tp-n', 'Механізатор сезонний'); await p.fill('#tp-s0', '6');
  await fail('failServer', true); await p.click('#tp-save'); await p.waitForTimeout(700);
  t('шаблон: збій — форма з введеним', (await p.inputValue('#tp-n')) === 'Механізатор сезонний' && (await p.inputValue('#tp-s0')) === '6');
  await fail('failServer', false); await p.click('#tp-save'); await p.waitForTimeout(700);
  t('шаблон: копія — окрема чернетка, оригінал без змін', await ev(() => TPL.some(t => t[1] === 'Механізатор сезонний' && t[6] === 'draft') && TPL_ST['ТП-2'][0][2] === 4));
  await p.keyboard.press('Escape');
  await go('hr', 'offboarding'); await p.click('tr[data-id="В-29"] td:first-child');
  t('звільнення: задачі кейсу і виконавці', (await p.textContent('#dBody')).includes('Наталія Шевчук') && !(await p.textContent('#dFoot')).includes('Нагадати'));
  await p.keyboard.press('Escape');
  // звіти: адаптація
  await go('hr', 'reports/adapt'); const ch = await p.textContent('#chartBox');
  t('адаптація: 0 % і прихована мала група', ch.includes('прих.') && (await p.$$('#chartBox rect.bar')).length === 1);
  t('адаптація: чисельник і знаменник', (await p.textContent('details.dtable')).includes('10 з 11'));
  await p.click('[data-drill="2"]'); t('деталізація когорти', (await p.textContent('.modal')).includes('Когорта «Вер»')); await p.keyboard.press('Escape');
  await go('hr', 'reports/turnover'); t('плинність позначено попередньою', (await p.textContent('#view')).includes('попередньо'));
  await ev(() => document.documentElement.style.setProperty('--ui-chart-h', '300px')); await go('hr', 'reports/hiring');
  t('висота графіка з токена --ui-chart-h', (await p.$eval('#chartBox svg', e => e.getAttribute('height'))) === '300');
  await ev(() => document.documentElement.style.removeProperty('--ui-chart-h'));
  // розвиток, ветерани, профіль: шляхи і порожні стани
  await go('manager', 'development'); await p.click('tr[data-id="Р-1"] td:first-child');
  t('розвиток: сесія → ціль → курс', (await p.textContent('#dBody')).includes('1. Сесія') && (await p.textContent('#dBody')).includes('Інтегрований захист рослин'));
  await p.click('#dBody a[href*="learn"]'); await p.waitForTimeout(150); t('розвиток: перехід до курсу', (await p.textContent('#dTitle')) === 'Інтегрований захист рослин');
  await go('manager', 'development'); await p.click('tr[data-id="Р-2"] td:first-child'); t('розвиток: порожній ІПР пояснено', (await p.textContent('#dBody')).includes('ІПР ще немає'));
  await go('employee', 'development?peek=Р-1'); t('розвиток: чужий шлях недоступний працівнику', (await p.textContent('#dBody')).includes('Запис недоступний'));
  await go('vet', 'veterans'); await p.click('tr[data-id="В-021"] td:first-child'); t('ветерани: запит → наступна дія', (await p.textContent('#dBody')).includes('далі:'));
  await p.keyboard.press('Escape'); await p.click('#tab-views-done'); await p.click('tr[data-id="В-009"] td:first-child'); t('ветерани: порожній стан запитів', (await p.textContent('#dBody')).includes('Запитів немає'));
  await go('manager', 'profile/P-205'); await p.click('#tab-ptabs-ev'); await p.click('#ptabs-panel a'); await p.waitForTimeout(150);
  t('профіль → подія', (await p.evaluate(() => location.hash)).startsWith('#deadlines') && (await p.textContent('#dTitle')).length > 0);
  await go('manager', 'profile/P-206'); await p.click('#tab-ptabs-ev'); t('профіль: порожні події', (await p.textContent('#ptabs-panel')).includes('Подій немає'));
  // зменшений рух
  await p.emulateMedia({ reducedMotion: 'reduce' }); await go('hr', 'candidates', true);
  t('зменшений рух: тривалості 0', (await ev(() => getComputedStyle(document.documentElement).getPropertyValue('--ui-dur-2').trim())) === '0ms');
  await p.click('#candBody tbody tr:nth-child(1) td:nth-child(3)'); await p.waitForTimeout(50); t('зменшений рух: панель відкривається', await p.isVisible('#drawer'));
  await p.keyboard.press('Escape'); await p.emulateMedia({ reducedMotion: 'no-preference' });

  /* 14. Візуальний набір (P3): щільності, поповер, панель, діалог помилки на 1280/1440/1920 */
  for (const [w, hgt] of [[1280, 800], [1440, 900], [1920, 1080]]) {
    await p.setViewportSize({ width: w, height: hgt }); await go('hr', 'candidates', true);
    await p.screenshot({ path: path.join(SHOTS, `p3-${w}-list-normal.png`) });
    await p.click('.seg [data-d="compact"]'); await p.screenshot({ path: path.join(SHOTS, `p3-${w}-list-compact.png`) }); await p.click('.seg [data-d=""]');
    await p.click('#fchips [data-f="c"]'); await p.screenshot({ path: path.join(SHOTS, `p3-${w}-popover.png`) }); await p.keyboard.press('Escape');
    await p.click('#candBody tbody tr:nth-child(1) td:nth-child(3)'); await p.waitForTimeout(250); await p.screenshot({ path: path.join(SHOTS, `p3-${w}-panel.png`) }); await p.keyboard.press('Escape');
    await p.click('#newCand'); await fail('failServer', true); await p.fill('#nc-n', 'Тест Помилки'); await p.fill('#nc-e', 'err@example.com'); await p.fill('#nc-s', 'work.ua'); await p.fill('#nc-d', '01.12.2026');
    await p.click('#nc-save'); await p.waitForTimeout(900); await p.screenshot({ path: path.join(SHOTS, `p3-${w}-dialog-error.png`) }); await fail('failServer', false);
    t(`P3 ${w}: діалог помилки показано`, (await p.textContent('#nc-err')).includes('Не вдалося'));
    await p.keyboard.press('Escape'); await p.waitForTimeout(60); const cf = await p.$('.modal:last-child [data-ok]'); if (cf) await cf.click();
  }
  await p.setViewportSize({ width: 1440, height: 900 });

  /* 15. Клавіатура: Ctrl+K, вкладки */
  await go('hr', 'candidates'); await p.keyboard.press('Control+k'); t('палітра Ctrl+K', await p.isVisible('#cmdk'));
  await p.keyboard.type('Сидоренко'); await p.waitForTimeout(50); t('палітра шукає кандидатів', (await p.textContent('#klist')).includes('Петро Сидоренко'));
  await p.keyboard.press('Escape');
  await p.focus('#tab-views-all'); await p.keyboard.press('ArrowRight'); await p.waitForTimeout(60);
  t('стрілки між вкладками', await ev(() => document.activeElement.id === 'tab-views-mine'));

  t('немає помилок JS', !errs.length, errs.slice(0, 3).join(' | '));
  await b.close(); } catch (e) { console.log('ЗУПИНКА:', e.message.split('\n').slice(0, 6).join(' | ')); }
  console.log(`Перевірок: ${pass + fail}, пройшло: ${pass}, не пройшло: ${fail}`);
  if (fails.length) console.log(fails.slice(0, 60).join('\n'));
  process.exit(0);
})();

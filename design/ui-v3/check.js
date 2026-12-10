// Перевірки прототипу v3: node check.js (Chromium з Playwright). Скриншоти — у shots/.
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
  t('кадровик: коду клієнта немає в DOM', !html.includes('К-0142') && !html.includes('вигаданий)'));
  await go('hr', 'military'); html = await dom();
  t('кадровик: військовий облік недоступний', html.includes('Розділ недоступний') && !html.includes('Максим Лисенко'));
  t('кадровик: у меню немає військового обліку', !(await ev(() => document.querySelector('#nav').textContent.includes('Військовий'))));
  await go('manager', 'vacancy/V-22'); t('керівник: чужа вакансія → «Запис недоступний»', (await dom()).includes('Запис недоступний'));
  await go('hr', 'vacancy/V-99'); t('неіснуюча вакансія → той самий текст', (await dom()).includes('Запис недоступний'));
  await go('manager', 'profile/P-999'); t('неіснуючий профіль → «Запис недоступний»', (await dom()).includes('Запис недоступний'));

  /* 3. Психолог: розкриття через журнал */
  await go('psych', 'consultation/КС-501');
  t('імені немає в DOM до розкриття', !(await dom()).includes('Клієнт А. (вигаданий)'));
  await fail('failAudit', true); await p.click('#revealName'); await p.waitForTimeout(600);
  t('збій журналу: ім\'я не показано', !(await dom()).includes('Клієнт А. (вигаданий)') && await p.isVisible('.reveal-err'));
  await fail('failAudit', false); await p.click('#revealName'); await p.waitForTimeout(600);
  t('журнал працює: ім\'я показано', (await dom()).includes('Клієнт А. (вигаданий)'));
  t('нотатки лишились закритими (окрема кнопка)', await p.isVisible('#revealNotes'));
  await p.evaluate(() => location.hash = '#schedule'); await p.waitForTimeout(80); await p.evaluate(() => location.hash = '#consultation/КС-501'); await p.waitForTimeout(80);
  t('після виходу ім\'я знову приховано', !(await dom()).includes('Клієнт А. (вигаданий)'));
  await p.screenshot({ path: path.join(SHOTS, 'flow-psych-reveal.png') });

  /* 4. Кандидати: 1000 записів */
  await go('hr', 'candidates');
  const rl = async () => (await p.textContent('#resultline')).replace(/\s/g, ' ').replace(/(\d) (\d{3})/g, '$1$2');
  t('1000 кандидатів', (await rl()).includes('з 1000'), await rl());
  t('сторінка 50 рядків', (await p.$$eval('#candBody tbody tr', r => r.length)) === 50);
  await p.fill('#q', 'Мирошник'); await p.waitForTimeout(400);
  const nM = await p.$$eval('#candBody tbody tr', r => r.length);
  t('пошук за прізвищем', nM >= 1 && (await p.textContent('#candBody tbody tr')).includes('Мирошник'));
  await p.fill('#q', '050 123 45 07'); await p.waitForTimeout(400);
  t('пошук за цифрами телефону', (await p.$$eval('#candBody tbody tr', r => r.length)) === 1 && (await p.textContent('#candBody tbody')).includes('Тарас Мирошник'));
  await p.fill('#q', '1005'); await p.waitForTimeout(400);
  t('пошук за ID', (await p.textContent('#candBody tbody')).includes('Петро Сидоренко'));
  await p.fill('#q', ''); await p.waitForTimeout(400);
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
  t('вибір сторінки: 50', (await p.textContent('#bulkN')).includes('50'));
  t('пропозиція «Вибрати всіх за фільтром»', await p.isVisible('#selAll'));
  await p.click('#selAll'); t('вибрано всіх 1000', (await p.textContent('#bulkN')).replace(/\s/g, '').includes('1000'));
  await p.fill('#q', 'Коваль'); await p.waitForTimeout(400);
  t('зміна пошуку скидає вибір', await p.isHidden('#bulk'));
  t('скидання оголошено', (await p.textContent('#live')).includes('Вибір скинуто'));
  await p.fill('#q', ''); await p.waitForTimeout(400);
  // групова дія з частковим збоєм
  await p.check('#candBody tbody tr:nth-child(1) [data-sel]'); await p.check('#candBody tbody tr:nth-child(2) [data-sel]'); await p.check('#candBody tbody tr:nth-child(3) [data-sel]');
  await fail('failServer', true); await p.click('#bRes'); await p.click('.modal [data-ok]'); await p.waitForTimeout(700);
  t('частковий збій: тост з «Повторити»', (await p.textContent('#toast')).includes('Не вдалося') && await p.isVisible('#toastAct'));
  t('невдалі лишились вибраними', (await p.textContent('#bulkN')).includes('2'));
  await fail('failServer', false); await p.click('#bulkClear');
  // сторінки
  await p.click('#pNext'); t('друга сторінка 51–100', (await p.textContent('.tfoot')).includes('51–100'));
  await p.click('#pPrev');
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
  t('неіснуючий ?peek не відкриває панель', await p.isHidden('#drawer'));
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
  t('лише найми V-21', (await p.$$('.kcard')).length === await ev(() => H.filter(h => h.vid === 'V-21').length));
  await p.screenshot({ path: path.join(SHOTS, 'flow-funnel.png') });
  await p.click('[data-stage-btn="Н-107"]'); t('меню етапів', await p.isVisible('.menu')); await p.waitForTimeout(50);
  await p.keyboard.press('ArrowDown'); await p.keyboard.press('Enter'); await p.waitForTimeout(60);
  t('підтвердження зміни етапу', (await p.textContent('.modal h2')).includes('Співбесіда з керівником'));
  await p.click('.modal [data-ok]'); await p.waitForTimeout(700);
  t('Н-107 у колонці 4', await p.$eval('.kcol[data-stage="3"]', e => !!e.querySelector('[data-id="Н-107"]')));
  t('Н-108 (той самий кандидат) не змінився', await ev(() => H.find(h => h.id === 'Н-108').stg === 5));
  await fail('failServer', true);
  await p.click('[data-stage-btn="Н-103"]'); await p.click('.menu [data-v="4"]'); await p.click('.modal [data-ok]'); await p.waitForTimeout(800);
  t('збій: картку повернуто', await p.$eval('.kcol[data-stage="1"]', e => !!e.querySelector('[data-id="Н-103"]')) && (await p.textContent('#toast')).includes('повернуто'));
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

  /* 13. Клавіатура: Ctrl+K, вкладки */
  await go('hr', 'candidates'); await p.keyboard.press('Control+k'); t('палітра Ctrl+K', await p.isVisible('#cmdk'));
  await p.keyboard.type('Сидоренко'); await p.waitForTimeout(50); t('палітра шукає кандидатів', (await p.textContent('#klist')).includes('Петро Сидоренко'));
  await p.keyboard.press('Escape');
  await p.focus('#tab-views-all'); await p.keyboard.press('ArrowRight'); await p.waitForTimeout(60);
  t('стрілки між вкладками', await ev(() => document.activeElement.id === 'tab-views-mine'));

  t('немає помилок JS', !errs.length, errs.slice(0, 3).join(' | '));
  await b.close(); } catch (e) { console.log('ЗУПИНКА:', e.message.split('\n')[0]); }
  console.log(`Перевірок: ${pass + fail}, пройшло: ${pass}, не пройшло: ${fail}`);
  if (fails.length) console.log(fails.slice(0, 60).join('\n'));
})();

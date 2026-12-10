// Сценарій перевірки «Звільнення» у браузері (Playwright) проти локального стенду.
//
// Запуск (Hrm.Web на :5080 з зібраним `dist/talent-os`, Keycloak :8080, БД стенду; docker-контейнер postgres `talent-os-local-postgres-1`):
//   NODE_PATH=$(npm root -g) E2E_DB=hrm_exit node e2e/offboarding.e2e.mjs
// `playwright` береться з глобальних модулів (`playwright install` не потрібен). Знімки 1x пишуться в /tmp/offboarding-shots.
//
// Сценарій: кадровик заводить справу → відкриває картку, вказує причину → керівник підтверджує й заповнює свою анкету → працівник у «Мій вихід»
// заповнює exit interview → HRBP бачить відповіді → кадровик і HRBP бачать аналітику (спершу з прихованими малими групами, потім із даними).
// Підготовка даних — прямі SQL-запити до БД стенду: зв'язок облікового запису «Працівник Тестовий» з особою Org (Q-33: у HRM немає екрана для цього),
// область HRBP на підрозділ зразка, вигадані завершені справи для аналітики. Лише вигадані дані, лише Local.
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { mkdirSync } from 'node:fs';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');

const BASE = process.env.E2E_BASE ?? 'http://localhost:5080';
const DB = process.env.E2E_DB ?? 'hrm';
const SHOTS = process.env.E2E_SHOTS ?? '/tmp/offboarding-shots';
const PERSON = '01a25f79-817b-775a-9bec-6594b83f8de6'; // «Коваленко Олена» з samples/org-import.xlsx (вигадана)
const EMPLOYEE_USER = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'; // keycloak sub «Працівник Тестовий»
const HRBP_USER = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
mkdirSync(SHOTS, { recursive: true });

const sql = (q) => execFileSync('docker', ['exec', '-i', 'talent-os-local-postgres-1', 'psql', '-U', 'hrm', '-d', DB, '-v', 'ON_ERROR_STOP=1', '-At', '-c', q]).toString().trim();
const kyivDate = (plusDays = 0) => {
  const d = new Date(Date.now() + plusDays * 86400000);
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
};

const results = [];
let shotNo = 0;
async function check(name, fn) {
  try { await fn(); results.push({ name, ok: true }); console.log(`  ok   ${name}`); }
  catch (e) { results.push({ name, ok: false, error: e.message.split('\n')[0] }); console.log(`  FAIL ${name}: ${e.message.split('\n')[0]}`); }
}
const shot = async (page, name) => { shotNo += 1; await page.screenshot({ path: `${SHOTS}/${String(shotNo).padStart(2, '0')}-${name}.png`, fullPage: true }); };
const must = (cond, msg) => { if (!cond) throw new Error(msg); };

async function login(browser, user, password) {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1, locale: 'uk-UA', timezoneId: 'Europe/Kyiv' });
  const page = await ctx.newPage();
  page.on('pageerror', (e) => console.log(`  [pageerror ${user}] ${e.message}`));
  await page.goto(`${BASE}/bff/login`);
  await page.fill('#username', user);
  await page.fill('#password', password);
  await page.click('#kc-login');
  await page.waitForURL(`${BASE}/**`, { timeout: 30000 });
  await page.waitForSelector('app-shell, .ui-shell, nav', { timeout: 30000 });
  return { ctx, page };
}

function prepare() {
  // Чистий старт: прибрати справу цього сценарію з попередніх запусків (дочірні таблиці спершу: FK restrict).
  const old = "select id from onboard.exit_case where person_id = '" + PERSON + "'";
  for (const t of ['exit_task', 'exit_case_event', 'exit_interview']) sql(`delete from onboard.${t} where case_id in (${old})`);
  sql(`delete from onboard.exit_case where person_id = '${PERSON}'`);
  // Q-33: зв'язок облікового запису працівника з особою Org (інакше «Мій вихід» недоступний).
  sql(`update access.user set employee_id = '${PERSON}' where keycloak_id = '${EMPLOYEE_USER}'`);
  // HRBP зразка: сід видає HRBP лише область Полтавського кластера; додаємо піддерево «Комерційного департаменту».
  sql(`insert into access.role_assignment (id, user_id, role_id, scope, root_department_id, created_at)
       select gen_random_uuid(), u.id, r.id, 'subtree', d.id, now() from access.user u, access.role r, org.department d
       where u.keycloak_id = '${HRBP_USER}' and r.code = 'hrbp' and d.ext_ref = 'D-SALES'
         and not exists (select 1 from access.role_assignment a where a.user_id = u.id and a.role_id = r.id and a.root_department_id = d.id)`);
  // Аналітика: вигадані завершені справи (клони сідової «звільнено»), щоб показати і приховані, і видимі групи.
  sql(`delete from onboard.exit_interview where case_id in (select id from onboard.exit_case where leaver_name in ('Клон Аналітики Вигаданий', 'Відійшов Тест Вигаданий')) and form_code = 'exit-leaver' and author_user_id is null and comment is null`);
  sql(`delete from onboard.exit_interview where case_id in (select id from onboard.exit_case where leaver_name = 'Клон Аналітики Вигаданий')`);
  sql(`delete from onboard.exit_task where case_id in (select id from onboard.exit_case where leaver_name = 'Клон Аналітики Вигаданий')`);
  sql(`delete from onboard.exit_case_event where case_id in (select id from onboard.exit_case where leaver_name = 'Клон Аналітики Вигаданий')`);
  sql(`delete from onboard.exit_case where leaver_name = 'Клон Аналітики Вигаданий'`);
}

function seedAnalytics() {
  sql(`insert into onboard.exit_case
       select (jsonb_populate_record(null::onboard.exit_case, to_jsonb(c) || jsonb_build_object('id', gen_random_uuid(), 'leaver_name', 'Клон Аналітики Вигаданий',
         'reason_category', v.cat, 'reason_code', v.code, 'status', 'separated'))).*
       from onboard.exit_case c, (values ('voluntary','career'),('voluntary','career'),('voluntary','pay'),('voluntary','pay'),('voluntary','pay'),
         ('involuntary','discipline'),('mutual',null)) as v(cat, code)
       where c.leaver_name = 'Відійшов Тест Вигаданий'`);
  sql(`update onboard.exit_case set reason_code = 'pay' where leaver_name = 'Відійшов Тест Вигаданий'`);
  // Анкети працівників (оцінки) для шести добровільних справ: вистачає для порога 5.
  sql(`insert into onboard.exit_interview (id, case_id, form_code, form_version, respondent, author_user_id, entered_by_user_id, mode, declined, answers, comment, submitted_at, created_at)
       select gen_random_uuid(), c.id, 'exit-leaver', 1, 'leaver', null, null, 'self', false,
         jsonb_build_object('main_reason', c.reason_code, 'tasks', 4, 'manager', 3, 'conditions', 4, 'pay', 2, 'growth', 3, 'recommend', true), null, now(), now()
       from onboard.exit_case c where c.reason_category = 'voluntary' and c.status = 'separated' and c.leaver_name in ('Клон Аналітики Вигаданий', 'Відійшов Тест Вигаданий')`);
}

const browser = await chromium.launch();
try {
  prepare();
  const lastDay = kyivDate(10);
  let caseUrl = '';

  console.log('1. Кадровик: список, нова справа, картка');
  const hr = await login(browser, 'hradmin', 'hradmin-dev');
  await check('меню «Звільнення» й «Аналітика звільнень» є у кадровика', async () => {
    const nav = await hr.page.locator('nav').first().innerText();
    must(nav.includes('Звільнення'), 'немає пункту «Звільнення»');
    must(nav.includes('Аналітика звільнень'), 'немає пункту «Аналітика звільнень»');
  });
  await hr.page.goto(`${BASE}/offboarding`);
  await hr.page.waitForSelector('table tbody tr');
  await shot(hr.page, 'list');
  await check('список показує сідові справи', async () => {
    const t = await hr.page.locator('table').innerText();
    must(t.includes('Звільненко Тест Вигаданий') && t.includes('Відійшов Тест Вигаданий'), 'немає сідових справ');
  });

  await hr.page.click('[data-test="case-new"]');
  await hr.page.fill('[data-test="person-search"]', 'Коваленко');
  await hr.page.waitForSelector('[data-test="person-option"]');
  await shot(hr.page, 'create-search');
  await hr.page.click('[data-test="person-option"]');
  await hr.page.waitForSelector('[data-test="employment-option"]');
  await hr.page.fill('[data-test="create-last-day"]', lastDay);
  await hr.page.fill('[data-test="create-notice"]', kyivDate(-1));
  await hr.page.selectOption('[data-test="create-category"]', 'voluntary');
  await hr.page.fill('[data-test="person-input"]', 'Керівник');
  await hr.page.waitForSelector('[data-test="person-option"]');
  await hr.page.click('[data-test="person-option"]');
  await shot(hr.page, 'create-form');
  await hr.page.click('[data-test="create-submit"]');
  await hr.page.waitForURL(/\/offboarding\/[0-9a-f-]{36}$/);
  caseUrl = hr.page.url();
  await hr.page.waitForSelector('[data-test="case-title"]');
  await check('картка: шапка, 5 кроків, обхідний лист за фазами, обліковий запис працівника підставлено', async () => {
    must((await hr.page.locator('[data-test="case-title"]').innerText()).includes('Коваленко'), 'ПІБ у заголовку');
    must((await hr.page.locator('[data-test="steps"] .step-card').count()) === 5, '5 кроків');
    must((await hr.page.locator('[data-test="group-before_last_day"]').count()) === 1, 'фаза «до останнього дня»');
    must((await hr.page.locator('[data-test="group-last_day"]').count()) === 1, 'фаза «в останній день»');
    must((await hr.page.locator('[data-test="plan-chip"]').innerText()).includes('0/'), 'чип обхідного листа');
  });
  await shot(hr.page, 'card-new');

  // причина й підстава
  await hr.page.click('[data-test="reason-edit"]');
  await hr.page.selectOption('[data-test="reason-category"]', 'voluntary');
  await hr.page.selectOption('[data-test="reason-code"]', 'career');
  await hr.page.selectOption('[data-test="reason-basis"]', 'kzpp-38');
  await hr.page.fill('[data-test="reason-comment"]', 'Перехід на посаду з розвитком');
  await shot(hr.page, 'reason-dialog');
  await hr.page.click('[data-test="reason-save"]');
  await check('причина зберігається й видна кадровику', async () => {
    await hr.page.waitForFunction(() => document.querySelector('[data-test="reason-code-view"]')?.textContent?.includes('Кар'));
    must((await hr.page.locator('[data-test="reason"]').innerText()).includes('ст. 38 КЗпП'), 'підстава');
  });

  // додати пункт
  await hr.page.click('[data-test="task-add"]');
  await hr.page.fill('[data-test="exit-task-title"]', 'Здати агродрон і пульт');
  await hr.page.selectOption('[data-test="exit-task-phase"]', 'last_day');
  await hr.page.selectOption('[data-test="exit-task-kind"]', 'leaver');
  await hr.page.click('[data-test="exit-task-save"]');
  await check('доданий вручну пункт з’являється в обхідному листі', async () => {
    await hr.page.waitForFunction(() => document.body.innerText.includes('Здати агродрон і пульт'));
  });
  await shot(hr.page, 'card-with-reason');

  console.log('2. Керівник: вхідні, підтвердження, анкета');
  const mg = await login(browser, 'manager', 'manager-dev');
  await mg.page.goto(`${BASE}/manager/inbox`);
  await mg.page.waitForSelector('[data-test="inbox-table"], [data-test="inbox-item"]', { timeout: 15000 }).catch(() => undefined);
  await shot(mg.page, 'manager-inbox');
  await check('у вхідних керівника — підтвердження звільнення з посиланням на справу', async () => {
    const text = await mg.page.locator('main, body').first().innerText();
    must(text.includes('Підтвердження звільнення'), 'немає виду «Підтвердження звільнення»');
    const href = await mg.page.locator('[data-test="inbox-item"][data-kind="offboarding.manager-confirm"] [data-test="inbox-open"]').first().getAttribute('href');
    must(href && href.startsWith('/offboarding/'), `посилання: ${href}`);
  });
  await mg.page.goto(caseUrl);
  await mg.page.waitForSelector('[data-test="case-title"]');
  await check('керівник: категорію бачить, код причини й коментар — ні; кнопок кадровика немає', async () => {
    const reason = await mg.page.locator('[data-test="reason"]').innerText();
    must(reason.includes('За власним бажанням'), 'категорія');
    must(!/Кар.єрне/.test(reason) && !reason.includes('розвитком'), 'код причини чи коментар витекли');
    must((await mg.page.locator('[data-test="reason-hidden"]').count()) === 1, 'підказка про приховані поля');
    must((await mg.page.locator('[data-test="order-ack"], [data-test="case-edit"], [data-test="case-cancel"]').count()) === 0, 'зайві кнопки');
  });
  await mg.page.click('[data-test="confirm-open"]');
  await mg.page.locator('[data-test="rehire-no"]').check({ force: true });
  await mg.page.fill('[data-test="confirm-comment"]', 'Не відповідає вимогам до дисципліни');
  await shot(mg.page, 'manager-confirm-dialog');
  await mg.page.click('[data-test="confirm-submit"]');
  await check('підтвердження керівника з рекомендацією «ні» й коментарем', async () => {
    await mg.page.waitForFunction(() => document.querySelector('[data-test="rehire-view"]')?.textContent?.includes('ні'));
  });
  await mg.page.click('[data-test="fill-manager"]');
  await mg.page.waitForSelector('[data-test="exit-form-exit-manager"]');
  await shot(mg.page, 'manager-form');
  // заповнюємо всі запитання: шкали 5, так/ні — так, причина — перша, текст — «ок»
  const mgForm = mg.page.locator('[data-test="exit-form-exit-manager"] fieldset');
  const n = await mgForm.count();
  for (let i = 0; i < n; i += 1) {
    const f = mgForm.nth(i);
    if (await f.locator('select').count()) await f.locator('select').selectOption({ index: 1 });
    else if (await f.locator('input[type="radio"]').count()) await f.locator('label').nth(await f.locator('label').count() > 2 ? 3 : 0).click();
    else if (await f.locator('textarea').count()) await f.locator('textarea').fill('Коментар керівника');
  }
  await mg.page.click('[data-test="interview-submit"]');
  await check('анкета керівника подана', async () => {
    await mg.page.waitForFunction(() => document.querySelector('[data-test="interview-exit-manager"]')?.textContent?.includes('заповнено'));
  });
  await shot(mg.page, 'manager-card-done');
  await mg.ctx.close();

  console.log('3. Працівник: «Мій вихід» і exit interview');
  const em = await login(browser, 'employee', 'employee-dev');
  await check('у працівника є пункт меню «Мій вихід»', async () => {
    await em.page.waitForFunction(() => document.querySelector('nav')?.innerText.includes('Мій вихід'), null, { timeout: 15000 });
  });
  await em.page.goto(`${BASE}/my-exit`);
  await em.page.waitForSelector('[data-test="my-hero"]');
  await shot(em.page, 'my-exit');
  await check('«Мій вихід»: останній день, лише власні пункти, без причини й анкети керівника', async () => {
    const t = await em.page.locator('main, body').first().innerText();
    must(t.includes('Здати агродрон і пульт'), 'власний пункт');
    must(!t.includes('Рекомендація') && !t.includes('Анкета керівника') && !t.includes('повторний найм'), 'витік полів керівника/кадровика');
    must((await em.page.locator('[data-test="my-last-day"]').innerText()).length >= 10, 'останній день');
  });
  // валідація
  await em.page.waitForSelector('[data-test="exit-form-exit-leaver"] fieldset');
  await em.page.click('[data-test="my-submit"]');
  await em.page.waitForSelector('[role="alert"]', { timeout: 5000 }).catch(() => undefined);
  await shot(em.page, 'my-exit-validation');
  await check('порожня анкета не відправляється: підсвічено обов’язкові', async () => {
    must((await em.page.locator('[role="alert"]').count()) >= 3, 'повідомлення про обов’язкові поля');
  });
  const form = em.page.locator('[data-test="exit-form-exit-leaver"] fieldset');
  const count = await form.count();
  for (let i = 0; i < count; i += 1) {
    const f = form.nth(i);
    if (await f.locator('select').count()) await f.locator('select').selectOption('career');
    else if (await f.locator('label').count() === 2) await f.locator('label').nth(0).click();
    else if (await f.locator('label').count()) await f.locator('label').nth(3).click();
    else if (await f.locator('textarea').count()) await f.locator('textarea').fill('Більше можливостей для розвитку');
  }
  await em.page.fill('[data-test="my-comment"]', 'Дякую за роботу в команді');
  await shot(em.page, 'my-exit-filled');
  await em.page.click('[data-test="my-submit"]');
  await check('анкета працівника подана, форма зникає', async () => {
    await em.page.waitForSelector('[data-test="my-thanks"]');
    must((await em.page.locator('[data-test="exit-form-exit-leaver"]').count()) === 0, 'форма лишилась');
  });
  await shot(em.page, 'my-exit-submitted');
  // власний пункт
  await em.page.click('[data-test="my-task-complete"]');
  await em.page.click('[data-test="complete-confirm"]');
  await check('працівник закриває власний пункт', async () => {
    await em.page.waitForFunction(() => document.querySelectorAll('[data-test="my-task-complete"]').length === 0 || document.body.innerText.includes('Виконано'), null, { timeout: 10000 });
  });
  await check('працівник не відкриває кадрову картку справи (404/порожній стан)', async () => {
    await em.page.goto(caseUrl);
    await em.page.waitForFunction(() => document.body.innerText.includes('Справу не знайдено') || document.body.innerText.includes('Немає доступу') || location.pathname === '/forbidden', null, { timeout: 10000 });
  });
  await em.ctx.close();

  console.log('4. HRBP: відповіді анкети і аналітика');
  const hb = await login(browser, 'hrbp', 'hrbp-dev');
  await hb.page.goto(caseUrl);
  await hb.page.waitForSelector('[data-test="interview-card"]');
  await check('HRBP бачить факт анкети, розкриває відповіді (запис у журнал)', async () => {
    await hb.page.click('[data-test="interview-show"]');
    await hb.page.waitForSelector('[data-test="answers-exit-leaver"]');
    const t = await hb.page.locator('[data-test="answers-exit-leaver"]').innerText();
    must(t.includes('Більше можливостей') || t.includes('Дякую за роботу'), 'коментар працівника');
    must(/Кар.єрне зростання/.test(t), 'назва причини з довідника');
  });
  await shot(hb.page, 'hrbp-answers');
  const logged = sql(`select count(*) from audit.access_log where entity_type = 'exit_case' and action = 'interview_read'`);
  await check('перегляд відповідей записано в журнал доступу', async () => { must(Number(logged) >= 1, `записів: ${logged}`); });

  console.log('5. Аналітика: приховані малі групи → дані');
  await hb.page.goto(`${BASE}/offboarding/analytics`);
  await hb.page.waitForSelector('[data-test="analytics-range"]');
  await shot(hb.page, 'analytics-suppressed');
  await check('мало випадків: період приховано з поясненням (поріг 5)', async () => {
    must((await hb.page.locator('[data-test="analytics-suppressed"]').count()) === 1, 'пояснення про приховування');
    must((await hb.page.locator('[data-test="by-category"]').count()) === 0, 'таблиця не мала б показуватися');
  });
  seedAnalytics();
  await hb.page.reload();
  await hb.page.waitForSelector('[data-test="analytics-range"]');
  await shot(hb.page, 'analytics-data');
  await check('достатньо випадків: категорії, причини, оцінки; малі групи «< 5»', async () => {
    must((await hb.page.locator('[data-test="by-category"]').count()) === 1, 'таблиця категорій');
    const cats = await hb.page.locator('[data-test="by-category"]').innerText();
    must(cats.includes('< 5'), `немає прихованих клітинок: ${cats.replace(/\s+/g, ' ')}`);
    must((await hb.page.locator('[data-test="scores"]').count()) === 1, 'оцінки анкет');
  });
  await hb.ctx.close();

  console.log('6. Кадровик: після анкети — аналітика, наказ, закриття не передчасне');
  await hr.page.goto(caseUrl);
  await hr.page.waitForSelector('[data-test="case-title"]');
  await check('кадровик бачить рекомендацію керівника й статус анкет, але не відповіді', async () => {
    const t = await hr.page.locator('main, body').first().innerText();
    must(t.includes('Повторний найм: ні'), 'рекомендація');
    must((await hr.page.locator('[data-test="interview-show"]').count()) === 0, 'кадровик не має бачити відповіді');
    must((await hr.page.locator('[data-test="interview-hidden"]').count()) === 1, 'підказка про приховані відповіді');
  });
  await hr.page.click('[data-test="order-ack"]');
  await hr.page.click('[data-test="reason-confirm"]');
  await check('«Наказ оформлено» (категорія вказана)', async () => {
    await hr.page.waitForFunction(() => document.querySelector('[data-test="act-order"]')?.textContent?.includes('Позначено'));
  });
  await hr.page.click('[data-test="tab-history"]');
  await hr.page.waitForSelector('[data-test="history"] li');
  await shot(hr.page, 'card-history');
  await hr.page.goto(`${BASE}/onboarding/templates?process=offboarding`);
  await hr.page.waitForSelector('table');
  await shot(hr.page, 'templates-offboarding');
  await check('шаблони: перемикач «Прийом / Звільнення», показано шаблон обхідного листа', async () => {
    must((await hr.page.locator('[data-test="process-offboarding"]').getAttribute('aria-pressed')) === 'true', 'перемикач');
    must((await hr.page.locator('table').innerText()).includes('за замовчуванням'), 'шаблон за замовчуванням');
  });
  await hr.page.goto(`${BASE}/onboarding/tasks`);
  await hr.page.waitForSelector('table');
  await shot(hr.page, 'task-queue');
  await check('черга «Мої задачі»: колонка «Процес» з позначкою «Звільнення»', async () => {
    const t = await hr.page.locator('table').innerText();
    must(t.includes('Процес') && t.includes('Звільнення'), 'позначка процесу');
  });
  await hr.ctx.close();

  const hrTasks = await login(browser, 'it', 'it-dev');
  await hrTasks.page.goto(`${BASE}/onboarding/tasks`);
  await hrTasks.page.waitForSelector('table');
  await shot(hrTasks.page, 'task-queue-it');
  await check('ІТ бачить у черзі задачі звільнення (ПІБ, посада, останній день) без причин', async () => {
    const t = await hrTasks.page.locator('table').innerText();
    must(t.includes('Звільнення') && t.includes('Закрити доступи до систем'), 'задача ІТ');
    must(!t.includes('повторний найм') && !t.includes('За власним бажанням'), 'витік причини');
  });
  await hrTasks.ctx.close();
} finally {
  await browser.close();
}

const failed = results.filter((r) => !r.ok);
console.log(`\nПеревірок: ${results.length}, успішних: ${results.length - failed.length}, невдалих: ${failed.length}`);
console.log(`Знімки: ${SHOTS}`);
process.exit(failed.length ? 1 : 0);

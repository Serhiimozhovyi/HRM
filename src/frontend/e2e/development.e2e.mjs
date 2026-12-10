// Сценарій перевірки «Розвиток персоналу, зріз 1» у браузері (Playwright) проти локального стенду.
//
// Запуск (Hrm.Web на :5080 з зібраним `dist/talent-os/browser` через ASPNETCORE_WEBROOT, Hrm.Worker, Keycloak :8080, БД стенду; контейнер `talent-os-local-postgres-1`;
// Hrm.Migrator уже виконано в середовищі Local; Files__Storage=Disk; користувачі: deploy/local/keycloak/sync-users.py, зокрема `learning`):
//   NODE_PATH=$(npm root -g) node e2e/development.e2e.mjs
// `playwright` береться з глобальних модулів (`playwright install` не потрібен). Знімки 1x пишуться в /tmp/development-shots.
//
// Сценарій: адміністратор навчання (`learning`) створює курс HRM, масово призначає обов'язковий курс підрозділу (перегляд кількостей → підтвердження), призначає
// курс LMS одному працівнику, змінює дедлайн, імпортує файл проходжень LMS (пробний запуск → застосування, повтор нічого не дублює; знімок із масовим архівуванням
// вимагає підтвердження) і вивантажує список призначень. Працівник бачить призначення й дедлайн, починає рекомендований курс. Керівник бачить плитку в кабінеті
// й статус команди, рекомендує курс; чужий підрозділ — 404. Погоджений запит HR на навчання з'являється у вхідних і черзі адміністратора навчання, той призначає
// курс, і запит HR сам стає «Виконано». Повторний запуск безпечний: на початку прибираються призначення, проходження й запити, створені цим сценарієм (лише Local).
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');

const BASE = process.env.E2E_BASE ?? 'http://localhost:5080';
const DB = process.env.E2E_DB ?? 'hrm';
const SHOTS = process.env.E2E_SHOTS ?? '/tmp/development-shots';
const TMP = process.env.E2E_TMP ?? '/tmp/development-e2e';
const EMPLOYEE_USER = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
mkdirSync(SHOTS, { recursive: true });
mkdirSync(TMP, { recursive: true });

const sql = (q) => execFileSync('docker', ['exec', '-i', 'talent-os-local-postgres-1', 'psql', '-U', 'hrm', '-d', DB, '-v', 'ON_ERROR_STOP=1', '-At', '-c', q]).toString().trim();
const kyivDate = (plusDays = 0) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' })
  .format(new Date(Date.now() + plusDays * 86400000));
const ddmmyyyy = (iso) => iso.split('-').reverse().join('.');

const results = [];
let shotNo = 0;
async function check(name, fn) {
  try { await fn(); results.push({ name, ok: true }); console.log(`  ok   ${name}`); }
  catch (e) { results.push({ name, ok: false, error: e.message.split('\n')[0] }); console.log(`  FAIL ${name}: ${e.message.split('\n')[0]}`); }
}
const shot = async (page, name) => { shotNo += 1; await page.screenshot({ path: `${SHOTS}/${String(shotNo).padStart(2, '0')}-${name}.png`, fullPage: true }); };
const must = (cond, msg) => { if (!cond) throw new Error(msg); };
const text = async (page, sel) => (await page.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();

async function login(browser, user, password) {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1, locale: 'uk-UA', timezoneId: 'Europe/Kyiv', acceptDownloads: true });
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

/** HTTP-запит від імені користувача сторінки (cookie-сесія BFF + XSRF); повертає статус і початок тіла. */
async function api(page, method, url) {
  return page.evaluate(async ([m, u]) => {
    const xsrf = document.cookie.split('; ').find((c) => c.startsWith('XSRF-TOKEN='))?.split('=')[1] ?? '';
    const res = await fetch(u, { method: m, headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) } });
    return { status: res.status, body: (await res.text()).slice(0, 300) };
  }, [method, url]);
}

async function pickSubject(page, search) {
  await page.fill('[data-test="subject-search"]', search);
  await page.waitForSelector('[data-test="subject-option"]');
  await page.locator('[data-test="subject-option"]', { hasText: search }).first().click();
  await page.waitForSelector('[data-test="subject-chosen"]');
}

/** Вибір курсу в `app-course-picker` за фрагментом назви. */
async function pickCourse(page, fragment) {
  await page.fill('[data-test="course-search"]', fragment);
  await page.waitForFunction((f) => Array.from(document.querySelectorAll('[data-test="course-select"] option')).some((o) => o.textContent.includes(f)), fragment, { timeout: 8000 });
  const label = await page.locator('[data-test="course-select"] option', { hasText: fragment }).first().innerText();
  await page.selectOption('[data-test="course-select"]', { label });
  return label;
}

const person = (extRef) => sql(`select id from org.person where ext_ref = '${extRef}'`);
const IRYNA = 'E-006'; // Кравченко: працівник, якого прив'язуємо до користувача `employee`
const ANDRII = 'E-002'; // Шевченко: проходження, запит HR на навчання
const E2E_COURSE = 'E2E Охорона праці: вступ (вигадане)';

/** Чистий старт: усе, що створює цей сценарій (лише вигадані дані Local); сідові призначення й сідовий запит HR лишаються. */
function prepare() {
  const iryna = person(IRYNA);
  const andrii = person(ANDRII);
  const seeded = `select id from develop.course where title = 'Охорона праці (вигадане)'`;
  const mine = `select id from hradmin.hr_request where type_code = 'training' and subject_person_id = '${andrii}'`;
  sql(`delete from develop.learning_request where hr_request_id in (${mine})`);
  sql(`delete from develop.reminder_step where assignment_id in (select id from develop.assignment where course_id not in (${seeded}))`);
  sql(`delete from develop.assignment where course_id not in (${seeded})`);
  sql(`delete from develop.assignment_batch where course_id not in (${seeded})`);
  sql(`delete from develop.completion where source in ('import', 'manual')`);
  sql(`delete from develop.course where source = 'hrm' and title <> 'Охорона праці (вигадане)'`);
  sql(`delete from proc.run_event where run_id in (select id from proc.process_run where correlation_id in (${mine}))`);
  sql(`delete from proc.process_run where correlation_id in (${mine})`);
  for (const t of ['hr_request_event', 'hr_request_comment', 'hr_request_file']) sql(`delete from hradmin.${t} where request_id in (${mine})`);
  sql(`delete from hradmin.hr_request where id in (${mine})`);
  // Користувач `employee` у Local не прив'язаний до особи (Q-33): прив'язуємо до Кравченко на час сценарію (знімаємо наприкінці).
  sql(`update access.user set employee_id = '${iryna}' where keycloak_id = '${EMPLOYEE_USER}'`);
}

function unlinkEmployee() {
  sql(`update access.user set employee_id = null where keycloak_id = '${EMPLOYEE_USER}'`);
}

const lmsRef = (title) => sql(`select ext_ref from develop.course where title like '${title}%' and source like 'lms:%' limit 1`);
const hrmRef = () => sql(`select id from develop.course where title = '${E2E_COURSE}'`);

const browser = await chromium.launch();
try {
  prepare();
  const due14 = kyivDate(14);
  const requestTitle = 'E2E Курс бухгалтера (вигаданий)';
  const managerCourse = 'Кібергігієна';
  const lmsTitle = 'Основи аналітики даних';
  const importCourse = lmsRef('Ефективна комунікація');

  console.log('1. Адміністратор навчання: меню, каталог, створення курсу HRM');
  const adm = await login(browser, 'learning', 'learning-dev');
  await check('меню: каталог, призначення, запити, LMS; «Моє навчання» немає (роль без self)', async () => {
    const nav = await text(adm.page, 'nav');
    for (const w of ['Навчання команди', 'Каталог курсів', 'Призначення курсів', 'Запити на навчання', 'LMS']) must(nav.includes(w), `немає «${w}»`);
    must(!nav.includes('Моє навчання'), 'є «Моє навчання»');
  });
  await adm.page.goto(`${BASE}/development/catalog`);
  await adm.page.waitForSelector('[data-test="course-name"]');
  await shot(adm.page, 'catalog');
  await check('курси LMS позначені «з LMS» і без архівування; курс HRM можна архівувати', async () => {
    const lmsRow = adm.page.locator('tbody tr', { hasText: 'Кібергігієна' }).first();
    must((await lmsRow.locator('[data-test="from-lms"]').count()) === 1, 'немає позначки «з LMS»');
    must((await lmsRow.locator('[data-test="course-archive"]').count()) === 0, 'курс LMS можна архівувати');
    const hrmRow = adm.page.locator('tbody tr', { hasText: 'Охорона праці (вигадане)' }).first();
    must((await hrmRow.locator('[data-test="course-archive"]').count()) === 1, 'курс HRM не можна архівувати');
  });
  await adm.page.click('[data-test="course-create"]');
  await adm.page.click('[data-test="course-save"]');
  await adm.page.waitForSelector('ui-dialog [role="alert"]');
  await check('порожня форма курсу не зберігається', async () => {
    must((await text(adm.page, 'ui-dialog')).includes("Обов'язкове поле"), 'немає помилки поля');
  });
  await adm.page.fill('[data-test="course-title"]', E2E_COURSE);
  await adm.page.fill('[data-test="course-provider"]', 'Вигаданий навчальний центр');
  await adm.page.selectOption('[data-test="course-direction"]', 'safety');
  await adm.page.selectOption('[data-test="course-format"]', 'online');
  await adm.page.fill('[data-test="course-hours"]', '2');
  await adm.page.fill('[data-test="course-due-days"]', '21');
  await adm.page.fill('[data-test="course-url"]', 'https://lms.example.test/course/e2e');
  await shot(adm.page, 'catalog-form');
  await adm.page.click('[data-test="course-save"]');
  await adm.page.waitForSelector('ui-dialog', { state: 'detached' });
  await check('курс створено й видно в каталозі', async () => {
    await adm.page.fill('[data-test="filter-q"]', 'E2E Охорона');
    await adm.page.press('[data-test="filter-q"]', 'Enter');
    await adm.page.waitForFunction((t) => document.querySelector('tbody')?.textContent?.includes(t), E2E_COURSE);
  });

  console.log('2. Масове призначення обов\'язкового курсу: перегляд → підтвердження');
  await adm.page.goto(`${BASE}/development/assignments`);
  await adm.page.waitForSelector('[data-test="bulk-open"]');
  await adm.page.click('[data-test="bulk-open"]');
  await pickCourse(adm.page, 'E2E Охорона');
  await adm.page.click('[data-test="bulk-next"]');
  await adm.page.selectOption('[data-test="bulk-department"]', { label: 'Відділ продажів Схід' });
  await adm.page.waitForSelector('[data-test="bulk-departments"] .chip');
  await adm.page.click('[data-test="bulk-next"]');
  await adm.page.fill('[data-test="bulk-due-days"]', '14');
  await adm.page.click('[data-test="bulk-next"]');
  await adm.page.waitForSelector('[data-test="bulk-preview"]');
  await shot(adm.page, 'bulk-preview');
  const willReceive = Number(await text(adm.page, '[data-test="bulk-will"]'));
  await check('перегляд: «отримають» > 0, «уже мають» 0; нічого ще не створено', async () => {
    must(willReceive >= 2, `отримають ${willReceive}`);
    must((await text(adm.page, '[data-test="bulk-already"]')) === '0', 'уже мають ≠ 0');
    must(Number(sql(`select count(*) from develop.assignment a join develop.course c on c.id = a.course_id where c.title = '${E2E_COURSE}'`)) === 0, 'призначення створено до підтвердження');
  });
  await adm.page.click('[data-test="bulk-confirm"]');
  await adm.page.waitForSelector('app-bulk-wizard', { state: 'detached' });
  await check('після підтвердження: призначення створено (одна партія), у списку з дедлайном +14', async () => {
    must(Number(sql(`select count(*) from develop.assignment a join develop.course c on c.id = a.course_id where c.title = '${E2E_COURSE}'`)) === willReceive, 'кількість призначень');
    must(Number(sql(`select count(*) from develop.assignment_batch b join develop.course c on c.id = b.course_id where c.title = '${E2E_COURSE}'`)) === 1, 'партія');
    await adm.page.selectOption('[data-test="filter-course"]', { label: E2E_COURSE });
    await adm.page.waitForFunction((n) => document.querySelectorAll('tbody tr').length === n, willReceive);
    must((await text(adm.page, 'tbody tr')).includes(ddmmyyyy(due14)), 'дедлайн у рядку');
  });
  await shot(adm.page, 'assignments');

  console.log('3. Одиничне призначення, дедлайн, ручне проходження, експорт');
  await adm.page.selectOption('[data-test="filter-course"]', '');
  await adm.page.click('[data-test="assign-open"]');
  await adm.page.fill('[data-test="learner-input"]', 'Шевченко');
  await adm.page.waitForSelector('[data-test="learner-option"]');
  await adm.page.locator('[data-test="learner-option"]', { hasText: 'Шевченко' }).first().click();
  await pickCourse(adm.page, lmsTitle);
  await adm.page.fill('[data-test="assign-due-days"]', '10');
  await adm.page.click('[data-test="assign-confirm"]');
  await adm.page.waitForSelector('app-assign-dialog', { state: 'detached' });
  await check('курс LMS призначено Шевченку; запис у LMS очікує або виконано заглушкою', async () => {
    await adm.page.selectOption('[data-test="filter-course"]', { label: `${lmsTitle} (вигаданий)` });
    await adm.page.waitForFunction(() => document.querySelectorAll('tbody tr').length === 1);
    must((await text(adm.page, 'tbody tr')).includes('Шевченко'), 'не Шевченко');
    must(await adm.page.locator('[data-test="enrol"]').count() === 1, 'немає стану запису в LMS');
  });
  await adm.page.click('[data-test="assign-open"]');
  await adm.page.fill('[data-test="learner-input"]', 'Шевченко');
  await adm.page.waitForSelector('[data-test="learner-option"]');
  await adm.page.locator('[data-test="learner-option"]').first().click();
  await pickCourse(adm.page, lmsTitle);
  await adm.page.click('[data-test="assign-confirm"]');
  await check('повторне призначення: «уже призначено» (409), діалог лишається', async () => {
    await adm.page.waitForSelector('[data-test="assign-conflict"]');
    must((await text(adm.page, '[data-test="assign-conflict"]')).includes('уже призначено'), 'текст конфлікту');
  });
  await adm.page.click('[data-test="assign-cancel"]');
  await adm.page.click('[data-test="row-due"]');
  const newDue = kyivDate(30);
  await adm.page.fill('[data-test="action-due-on"]', newDue);
  await adm.page.click('[data-test="action-confirm"]');
  await check('дедлайн змінено', async () => {
    await adm.page.waitForFunction((d) => document.querySelector('tbody tr [data-test="due"]')?.textContent?.trim() === d, ddmmyyyy(newDue));
  });
  await adm.page.selectOption('[data-test="filter-course"]', '');
  const download = adm.page.waitForEvent('download');
  await adm.page.click('[data-test="export"]');
  await check('вивантаження .xlsx за фільтром (файл справжній zip)', async () => {
    const d = await download;
    const path = `${TMP}/assignments.xlsx`;
    await d.saveAs(path);
    const head = readFileSync(path).subarray(0, 2).toString();
    must(head === 'PK', 'файл не .xlsx');
    must(d.suggestedFilename().endsWith('.xlsx'), 'ім\'я файлу');
  });

  console.log('4. LMS: стан, імпорт проходжень (пробний запуск → застосування → повтор), підтвердження архівування');
  await adm.page.goto(`${BASE}/development/lms`);
  await adm.page.waitForSelector('[data-test="lms-status"]');
  await shot(adm.page, 'lms-status');
  await check('стан: адаптер stub, лічильники, журнал обмінів', async () => {
    must((await text(adm.page, '[data-test="lms-adapter"]')) === 'stub', 'адаптер');
    must((await adm.page.locator('[data-test="exchange-row"]').count()) >= 1, 'журнал порожній');
  });
  const csv = `course_ext_ref,learner,completed_on,score,hours\n${importCourse},${ANDRII},${kyivDate(0)},91,1\n${importCourse},NOT-A-LEARNER,${kyivDate(0)},50,1\n`;
  writeFileSync(`${TMP}/completions.csv`, csv);
  // Шевченко проходить курс «Ефективна комунікація»: призначимо його, щоб проходження закрило призначення.
  await adm.page.goto(`${BASE}/development/assignments`);
  await adm.page.click('[data-test="assign-open"]');
  await adm.page.fill('[data-test="learner-input"]', 'Шевченко');
  await adm.page.waitForSelector('[data-test="learner-option"]');
  await adm.page.locator('[data-test="learner-option"]').first().click();
  await pickCourse(adm.page, 'Ефективна комунікація');
  await adm.page.click('[data-test="assign-confirm"]');
  await adm.page.waitForSelector('app-assign-dialog', { state: 'detached' });
  await adm.page.goto(`${BASE}/development/lms`);
  await adm.page.waitForSelector('[data-test="lms-import"]');
  await adm.page.setInputFiles('[data-test="lms-file"]', `${TMP}/completions.csv`);
  await adm.page.selectOption('[data-test="lms-dataset"]', 'completions');
  await adm.page.click('[data-test="lms-check"]');
  await adm.page.waitForSelector('[data-test="lms-check-report"]');
  await shot(adm.page, 'lms-import-dry');
  await check('пробний запуск: 1 створено, 1 відхилено (код без значення), нічого не збережено', async () => {
    must((await text(adm.page, '[data-test="lms-check-report"] [data-test="cnt-created"]')) === '1', 'створено');
    must((await text(adm.page, '[data-test="lms-check-report"] [data-test="cnt-rejected"]')) === '1', 'відхилено');
    must((await text(adm.page, '[data-test="lms-errors"]')).includes('учня не зіставлено'), 'код помилки');
    must(!(await text(adm.page, '[data-test="lms-errors"]')).includes('NOT-A-LEARNER'), 'значення у звіті');
    must(Number(sql(`select count(*) from develop.completion where source = 'import'`)) === 0, 'проходження збережено в пробному запуску');
  });
  await adm.page.click('[data-test="lms-apply"]');
  await adm.page.waitForSelector('[data-test="lms-report"]');
  await check('імпорт застосовано: проходження закрило призначення (completion_source = import: імпорт файлу)', async () => {
    must(Number(sql(`select count(*) from develop.completion where source = 'import'`)) === 1, 'проходження не збережено');
    must(sql(`select a.status || ':' || coalesce(a.completion_source, '') from develop.assignment a join develop.course c on c.id = a.course_id where c.title like 'Ефективна комунікація%' and a.person_id = '${person(ANDRII)}'`) === 'completed:import', 'призначення не закрито');
  });
  await adm.page.setInputFiles('[data-test="lms-file"]', `${TMP}/completions.csv`);
  await adm.page.selectOption('[data-test="lms-dataset"]', 'completions');
  await adm.page.click('[data-test="lms-check"]');
  await adm.page.waitForSelector('[data-test="lms-check-report"]');
  await adm.page.click('[data-test="lms-apply"]');
  await adm.page.waitForSelector('[data-test="lms-report"]');
  await check('повторний імпорт того самого файлу нічого не дублює', async () => {
    must(Number(sql(`select count(*) from develop.completion where source = 'import'`)) === 1, 'проходжень побільшало');
    must((await text(adm.page, '[data-test="lms-report"] [data-test="cnt-created"]')) === '0', 'created ≠ 0');
  });
  writeFileSync(`${TMP}/courses.csv`, `ext_ref,title,direction,format,hours,url,active\nSNAP-1,Єдиний курс знімка (вигаданий),other,online,1,https://lms.example.test/snap,так\n`);
  await adm.page.setInputFiles('[data-test="lms-file"]', `${TMP}/courses.csv`);
  await adm.page.selectOption('[data-test="lms-dataset"]', 'courses');
  await adm.page.click('[data-test="lms-check"]');
  await adm.page.waitForSelector('[data-test="lms-confirm"]');
  await shot(adm.page, 'lms-confirm-archive');
  await check('знімок без більшості курсів: потрібне підтвердження, «Застосувати» заблоковано, нічого не архівовано', async () => {
    must(await adm.page.locator('[data-test="lms-apply"]').isDisabled(), 'застосування не заблоковано');
    must(Number(sql(`select count(*) from develop.course where archived_from_source_at is not null`)) === 0, 'курси архівовано без підтвердження');
  });
  await adm.page.click('[data-test="lms-enrol-section"]').catch(() => undefined);
  await check('вивантаження «очікує запису» (.xlsx)', async () => {
    const dl = adm.page.waitForEvent('download');
    await adm.page.click('[data-test="enrol-export"]');
    const d = await dl;
    await d.saveAs(`${TMP}/pending.xlsx`);
    must(readFileSync(`${TMP}/pending.xlsx`).subarray(0, 2).toString() === 'PK', 'не .xlsx');
  });

  console.log('5. Працівник: «Моє навчання», дедлайн, «Почати» рекомендованого');
  const mgr = await login(browser, 'manager', 'manager-dev');
  await mgr.page.goto(`${BASE}/manager`);
  await mgr.page.waitForSelector('[data-test="tile-learning"]');
  await shot(mgr.page, 'manager-cabinet-tile');
  await check('кабінет керівника: плитка «Навчання команди» з відсотком і посиланням', async () => {
    const t = await text(mgr.page, '[data-test="tile-learning"]');
    must(t.includes('Навчання команди') && t.includes('%'), 'зміст плитки');
    must((await mgr.page.locator('[data-test="learning-link"]').getAttribute('href')) === '/development/team', 'посилання');
  });
  await mgr.page.goto(`${BASE}/development/team`);
  await mgr.page.waitForSelector('[data-test="person-link"]');
  await shot(mgr.page, 'team');
  await check('керівник: таблиця команди зі статусами, Кравченко має призначене обов\'язкове', async () => {
    const row = mgr.page.locator('tbody tr', { hasText: 'Кравченко' }).first();
    must((await row.locator('[data-test="cnt-assigned"]').innerText()).trim() !== '0', 'Кравченко без призначень');
    must((await text(mgr.page, '[data-test="tile-mandatory"]')).includes('%'), 'плитка завершення');
  });
  await mgr.page.locator('tbody tr', { hasText: 'Кравченко' }).first().locator('[data-test="row-select"]').click();
  await mgr.page.waitForFunction(() => !document.querySelector('[data-test="recommend-open"]').disabled);
  await mgr.page.click('[data-test="recommend-open"]');
  await pickCourse(mgr.page, managerCourse);
  await mgr.page.click('[data-test="recommend-confirm"]');
  await mgr.page.waitForSelector('app-recommend-dialog', { state: 'detached' });
  await check('керівник рекомендував курс (рекомендоване, джерело «команда»)', async () => {
    must(sql(`select a.kind || ':' || a.source from develop.assignment a join develop.course c on c.id = a.course_id where c.title like '${managerCourse}%' and a.person_id = '${person(IRYNA)}'`) === 'recommended:team', 'призначення не створено');
  });
  await mgr.page.locator('[data-test="person-link"]', { hasText: 'Кравченко' }).first().click();
  await mgr.page.waitForSelector('[data-test="person-assignments"]');
  await shot(mgr.page, 'person-card');
  await check('картка навчання працівника: обов\'язкове й рекомендація керівника', async () => {
    const body = await text(mgr.page, '[data-test="person-assignments"]');
    must(body.includes(E2E_COURSE) && body.includes(managerCourse), 'немає курсів');
    must(body.includes('Рекомендація керівника'), 'немає джерела');
  });

  const emp = await login(browser, 'employee', 'employee-dev');
  await check('працівник: у меню «Моє навчання», «Навчання команди» немає', async () => {
    const nav = await text(emp.page, 'nav');
    must(nav.includes('Моє навчання'), 'немає «Моє навчання»');
    must(!nav.includes('Навчання команди') && !nav.includes('Призначення курсів'), 'зайві пункти');
  });
  await emp.page.goto(`${BASE}/me/learning`);
  await emp.page.waitForSelector('[data-test="group-mandatory"]');
  await emp.page.waitForSelector('[data-test="group-recommended"] [data-test="assignment-card"]');
  await shot(emp.page, 'my-learning');
  await check('«Моє навчання»: обов\'язковий курс з дедлайном і статусом, рекомендований з «Почати»', async () => {
    const card = emp.page.locator('[data-test="group-mandatory"] [data-test="assignment-card"]', { hasText: E2E_COURSE });
    must((await card.count()) === 1, 'немає обов\'язкового курсу');
    must((await card.locator('[data-test="due"]').innerText()).includes(ddmmyyyy(due14)), 'дедлайн');
    must((await card.locator('[data-test="status"]').innerText()).trim() === 'Призначено', 'статус');
    must((await card.locator('[data-test="start"]').count()) === 0, 'кнопка «Почати» в обов\'язкового');
    const rec = emp.page.locator('[data-test="group-recommended"] [data-test="assignment-card"]', { hasText: managerCourse });
    must((await rec.locator('[data-test="start"]').count()) === 1, 'немає «Почати»');
    must((await rec.locator('[data-test="open-lms"]').count()) <= 1, 'посилання на LMS');
  });
  await emp.page.locator('[data-test="group-recommended"] [data-test="assignment-card"]', { hasText: managerCourse }).locator('[data-test="start"]').click();
  await check('«Почати»: курс розпочато (у процесі), кнопки більше немає', async () => {
    await emp.page.waitForFunction((t) => {
      const c = Array.from(document.querySelectorAll('[data-test="group-recommended"] [data-test="assignment-card"]')).find((x) => x.textContent.includes(t));
      return c && c.querySelector('[data-test="status"]')?.textContent?.trim() === 'У процесі' && !c.querySelector('[data-test="start"]');
    }, managerCourse);
  });
  await shot(emp.page, 'my-learning-started');
  await emp.page.goto(`${BASE}/development/team`);
  await check('працівник не має доступу до «Навчання команди» (сторінка «Немає доступу»)', async () => {
    await emp.page.waitForURL('**/forbidden');
  });

  console.log('6. Чужий підрозділ: 404');
  const foreign = sql(`select p.id from org.person p join org.employment e on e.person_id = p.id join org.staffing_unit su on su.id = e.staffing_unit_id join org.department d on d.id = su.department_id where d.ext_ref = 'D-HR' limit 1`);
  await check('керівник: картка працівника поза областю → 404 (API й екран)', async () => {
    must((await api(mgr.page, 'GET', `/api/v1/development/people/${foreign}`)).status === 404, 'API не 404');
    await mgr.page.goto(`${BASE}/development/people/${foreign}`);
    await mgr.page.waitForSelector('[data-test="person-not-found"]');
  });
  await check('працівник: чужа картка → 404, список призначень → 403', async () => {
    must((await api(emp.page, 'GET', `/api/v1/development/people/${foreign}`)).status === 404, 'чужа картка не 404');
    must((await api(emp.page, 'GET', '/api/v1/development/assignments')).status === 403, 'список призначень не 403');
  });

  console.log('7. Запит HR на навчання: керівник → погодження HR → черга адміністратора → призначення → запит HR «Виконано»');
  await mgr.page.goto(`${BASE}/hr-requests/new?type=training`);
  await mgr.page.waitForSelector('[data-test="subject-search"]');
  await pickSubject(mgr.page, 'Шевченко');
  await mgr.page.fill('[data-test="field-program"]', requestTitle);
  await mgr.page.fill('[data-test="field-provider"]', 'Вигаданий провайдер');
  await mgr.page.selectOption('[data-test="field-format"]', 'online');
  await mgr.page.fill('[data-test="field-dateFrom"]', kyivDate(20));
  if (await mgr.page.locator('[data-test="field-dateTo"]').count()) await mgr.page.fill('[data-test="field-dateTo"]', kyivDate(40));
  await mgr.page.fill('[data-test="field-estimatedCost"]', '9000');
  await mgr.page.fill('[data-test="field-goal"]', 'Підготовка до ролі керівника групи.');
  await mgr.page.click('[data-test="form-submit"]');
  await mgr.page.waitForSelector('[data-test="request-status"]');
  const requestUrl = mgr.page.url();
  const hr = await login(browser, 'hradmin', 'hradmin-dev');
  await hr.page.goto(requestUrl);
  await hr.page.waitForSelector('[data-test="act-claim"]');
  await hr.page.click('[data-test="act-claim"]');
  await hr.page.waitForSelector('[data-test="act-approve"]');
  await hr.page.click('[data-test="act-approve"]');
  await hr.page.fill('[data-test="dialog-text"]', 'Погоджено: навчання за бюджетом відділу.');
  await hr.page.click('[data-test="dialog-confirm"]');
  await check('запит HR погоджено', async () => {
    await hr.page.waitForFunction(() => document.querySelector('[data-test="request-status"]')?.textContent?.includes('Погоджено'), null, { timeout: 15000 });
  });
  console.log('   чекаємо на outbox-dispatch (Worker, раз на хвилину)…');
  await adm.page.goto(`${BASE}/development/requests`);
  let found = false;
  for (let i = 0; i < 40 && !found; i++) {
    await adm.page.reload();
    await adm.page.waitForSelector('[data-test="tab-new"]');
    await adm.page.waitForTimeout(1500);
    found = (await adm.page.locator('tbody tr', { hasText: requestTitle }).count()) > 0;
    if (!found) await adm.page.waitForTimeout(4000);
  }
  await shot(adm.page, 'requests-queue');
  await check('запит з\'явився в черзі «Запити на навчання» (з назвою й провайдером із запиту)', async () => {
    must(found, 'запит не дійшов до адміністратора навчання');
    must((await text(adm.page, 'tbody')).includes('Вигаданий провайдер'), 'провайдер');
  });
  await adm.page.goto(`${BASE}/manager/inbox`);
  await check('вхідні адміністратора: «Запит на навчання» (development.request) з посиланням', async () => {
    await adm.page.waitForSelector('[data-kind="development.request"]');
    const href = await adm.page.locator('[data-kind="development.request"] a[data-test="inbox-open"]').first().getAttribute('href');
    must(href.startsWith('/development/requests/'), `посилання: ${href}`);
    must((await text(adm.page, '[data-kind="development.request"]')).includes('Розвиток персоналу'), 'назва модуля');
  });
  await shot(adm.page, 'inbox-admin');
  await adm.page.goto(`${BASE}/development/requests`);
  await adm.page.locator('tbody tr', { hasText: requestTitle }).locator('[data-test="request-link"]').click();
  await adm.page.waitForSelector('[data-test="request-card"]');
  await shot(adm.page, 'request-card');
  await check('картка запиту: посилання на запит HR, назва програми', async () => {
    must((await adm.page.locator('[data-test="hr-request-link"]').getAttribute('href')).startsWith('/hr-requests/'), 'посилання на запит HR');
    must((await text(adm.page, '[data-test="request-program"]')) === requestTitle, 'програма');
  });
  await adm.page.click('[data-test="request-assign"]');
  await adm.page.click('[data-test="mode-new"]');
  await shot(adm.page, 'request-assign-dialog');
  await adm.page.click('[data-test="assign-confirm"]');
  await check('призначено новий курс HRM з запиту; запит у статусі «Призначено»', async () => {
    await adm.page.waitForFunction(() => document.querySelector('[data-test="request-status"]')?.textContent?.includes('Призначено'), null, { timeout: 15000 });
    must(sql(`select c.created_from_request_id is not null from develop.course c where c.title = '${requestTitle}'`) === 't', 'курс не створено з запиту');
    must(sql(`select a.source || ':' || a.kind from develop.assignment a join develop.course c on c.id = a.course_id where c.title = '${requestTitle}'`) === 'hr_request:mandatory', 'призначення');
  });
  await hr.page.goto(requestUrl);
  await check('запит HR став «Виконано» (передано в розвиток)', async () => {
    let ok = false;
    for (let i = 0; i < 30 && !ok; i++) {
      await hr.page.reload();
      await hr.page.waitForSelector('[data-test="request-status"]');
      ok = (await text(hr.page, '[data-test="request-status"]')).includes('Виконано');
      if (!ok) await hr.page.waitForTimeout(3000);
    }
    must(ok, 'запит HR не став «Виконано»');
  });
  await shot(hr.page, 'hr-request-done');
  await mgr.page.goto(requestUrl);
  await check('ініціатор бачить «Виконано»', async () => {
    await mgr.page.waitForSelector('[data-test="request-status"]');
    must((await text(mgr.page, '[data-test="request-status"]')).includes('Виконано'), 'статус');
  });
} finally {
  unlinkEmployee();
  await browser.close();
}

const failed = results.filter((r) => !r.ok);
console.log(`\nПеревірок: ${results.length}, успішних: ${results.length - failed.length}, невдалих: ${failed.length}. Знімки: ${SHOTS}`);
if (failed.length) { for (const f of failed) console.log(` - ${f.name}: ${f.error}`); process.exit(1); }

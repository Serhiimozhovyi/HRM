// Сценарій перевірки обов'язкового навчання (ТЗ 8) у браузері (Playwright) проти локального стенду.
//
// Запуск — як у hr-requests.e2e.mjs (Hrm.Web на :5080 з зібраним `dist/talent-os`, Hrm.Worker, Keycloak :8080, контейнер `talent-os-local-postgres-1`):
//   NODE_PATH=$(npm root -g) node e2e/mandatory-training.e2e.mjs
//
// Сценарій: адміністратор навчання має обов'язковий вид, розраховану потребу й проведений захід → дашборд і місячний звіт; працівник бачить «Моє навчання»;
// керівник — вкладку «Навчання»; кадровик — довідник кластерів. Дані вигадані; повторний запуск безпечний (курси й заходи з позначкою E2E прибираються, лише Local).
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { mkdirSync } from 'node:fs';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');

const BASE = process.env.E2E_BASE ?? 'http://localhost:5080';
const DB = process.env.E2E_DB ?? 'hrm';
const SHOTS = process.env.E2E_SHOTS ?? '/tmp/mandatory-training-shots';
const EMPLOYEE_USER = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const TITLE = 'E2E Охорона праці';
mkdirSync(SHOTS, { recursive: true });

const sql = (q) => execFileSync('docker', ['exec', '-i', 'talent-os-local-postgres-1', 'psql', '-U', 'hrm', '-d', DB, '-v', 'ON_ERROR_STOP=1', '-At', '-c', q]).toString().trim();
const kyivDay = (plusDays = 0) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(Date.now() + plusDays * 86400000));

const results = [];
let shotNo = 0;
async function check(name, fn) {
  try { await fn(); results.push(true); console.log(`  ok   ${name}`); }
  catch (e) { results.push(false); console.log(`  FAIL ${name}: ${e.message.split('\n')[0]}`); }
}
const shot = async (page, name) => { shotNo += 1; await page.screenshot({ path: `${SHOTS}/${String(shotNo).padStart(2, '0')}-${name}.png`, fullPage: true }); };
const must = (cond, msg) => { if (!cond) throw new Error(msg); };
const text = async (page, id) => (await page.locator(`[data-test="${id}"]`).first().innerText({ timeout: 10000 })).replace(/\s+/g, ' ').trim();

async function login(browser, user) {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1, locale: 'uk-UA', timezoneId: 'Europe/Kyiv' });
  const page = await ctx.newPage();
  page.on('pageerror', (e) => { results.push(false); console.log(`  FAIL [pageerror ${user}] ${e.message}`); });
  await page.goto(`${BASE}/bff/login`);
  await page.fill('#username', user);
  await page.fill('#password', `${user}-dev`);
  await page.click('#kc-login');
  await page.waitForURL(`${BASE}/**`, { timeout: 30000 });
  await page.waitForSelector('nav', { timeout: 30000 });
  return page;
}

/** Запит від імені сторінки: з cookie сесії й токеном antiforgery, як робить застосунок. */
const api = (page, method, path, body) => page.evaluate(async ([m, p, b]) => {
  const token = decodeURIComponent(document.cookie.match(/XSRF-TOKEN=([^;]+)/)?.[1] ?? '');
  const r = await fetch(`/api/v1/${p}`, { method: m, headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': token }, body: b ? JSON.stringify(b) : undefined });
  const t = await r.text();
  if (!r.ok) throw new Error(`${m} ${p}: ${r.status} ${t.slice(0, 200)}`);
  return t ? JSON.parse(t) : null;
}, [method, path, body]);

function cleanup() {
  const courses = `select id from develop.course where title like 'E2E %'`;
  const events = `select id from develop.training_event where course_id in (${courses})`;
  sql(`delete from develop.training_participant where event_id in (${events})`);
  sql(`delete from develop.training_event where course_id in (${courses})`);
  sql(`delete from develop.completion where course_id in (${courses})`);
  sql(`delete from develop.need_person where course_id in (${courses})`);
  sql(`delete from develop.need_row where course_id in (${courses})`);
  sql(`delete from develop.course where title like 'E2E %'`);
}

cleanup();
// Працівник зразка: обліковий запис `employee` зв'язуємо з особою «Комерційного департаменту», щоб його бачив `manager`.
const person = sql(`select p.id from org.employment e join org.person p on p.id = e.person_id join org.staffing_unit s on s.id = e.staffing_unit_id
  join org.department d on d.id = s.department_id where d.name = 'Відділ продажів Схід' and p.last_name = 'Кравченко' limit 1`);
sql(`update access."user" set employee_id = '${person}' where keycloak_id = '${EMPLOYEE_USER}'`);

const browser = await chromium.launch();
try {
  const admin = await login(browser, 'learning');
  let past, future;
  await check('дані: вид, потреба, проведений і майбутній заходи', async () => {
    const course = await api(admin, 'POST', 'development/courses', { title: TITLE, provider: 'Вигаданий', direction: 'safety', format: 'classroom', hours: 4 });
    await api(admin, 'PUT', `development/courses/${course.id}/mandatory`, { isMandatory: true, periodicityMonths: 12 });
    await api(admin, 'POST', 'development/completions', { courseId: course.id, personId: person, completedOn: kyivDay(-400) });
    const people = sql(`select p.id from org.person p join org.employment e on e.person_id = p.id where p.id <> '${person}' and e.end_date is null order by p.id limit 5`).split('\n');
    const event = (day, h) => ({ courseId: course.id, startsAt: new Date(`${day}T0${h}:00:00Z`).toISOString(), endsAt: new Date(`${day}T0${h + 3}:00:00Z`).toISOString(), location: 'Навчальний клас', onlineLinkText: 'https://meet.example.com/e2e', responsiblePersonId: people[0], capacity: 10 });
    past = await api(admin, 'POST', 'development/events', event(kyivDay(-1), 6));
    await api(admin, 'POST', `development/events/${past.id}/participants`, { personIds: people });
    future = await api(admin, 'POST', 'development/events', event(kyivDay(6), 6));
    await api(admin, 'POST', `development/events/${future.id}/participants`, { personIds: [person, people[1]] });
    await api(admin, 'POST', 'development/needs', { year: Number(kyivDay().slice(0, 4)) });
    for (let i = 0; i < 80 && sql(`select count(*) from develop.need_calc where status = 'running'`) !== '0'; i++) await new Promise((r) => setTimeout(r, 1000));
    must(sql(`select count(*) from develop.need_calc where status = 'running'`) === '0', 'потреба не порахувалася');
  });
  await check('факт заходу: сторінка й збереження', async () => {
    await admin.goto(`${BASE}/development/events/${past.id}/fact`);
    await admin.waitForSelector('ui-page-header');
    await admin.waitForTimeout(800);
    await shot(admin, 'fact');
    const f = await api(admin, 'GET', `development/events/${past.id}/fact`);
    await api(admin, 'PUT', `development/events/${past.id}/fact`, { actualDate: kyivDay(-1), actualDurationHours: 3, attended: f.participants.slice(0, 4).map((p) => p.personId), version: f.event.version });
  });
  await check('дашборд: відсоток потреби й присутні', async () => {
    await admin.goto(`${BASE}/development/dashboard`);
    must(/\d+ %/.test(await text(admin, 'db-need')), 'немає відсотка потреби');
    must((await text(admin, 'db-attended')).includes('4'), 'немає присутніх');
    await shot(admin, 'dashboard');
  });
  await check('місячний звіт: формування й перелік', async () => {
    const m = new Date(`${kyivDay().slice(0, 7)}-01T12:00:00Z`); m.setUTCMonth(m.getUTCMonth() - 1);
    await api(admin, 'POST', `development/reports/monthly/${m.toISOString().slice(0, 7)}`);
    await admin.goto(`${BASE}/development/reports`);
    await admin.waitForSelector('table');
    await shot(admin, 'reports');
  });
  for (const [path, name] of [['events', 'events'], ['needs', 'needs'], ['training-types', 'types']])
    await check(`екран ${path}`, async () => { await admin.goto(`${BASE}/development/${path}`); await admin.waitForSelector('ui-page-header'); await admin.waitForTimeout(800); await shot(admin, name); });

  const employee = await login(browser, 'employee');
  await check('працівник: «Моє навчання» з меню', async () => {
    await employee.click('a[href="/me/learning"]');
    must((await text(employee, 'mine-next')).includes('Навчальний клас'), 'немає найближчого заходу');
    must((await text(employee, 'mine-types')).includes('Строк сплив'), 'немає строку дії');
    await shot(employee, 'my-learning');
  });

  const manager = await login(browser, 'manager');
  await check('керівник: вкладка «Навчання»', async () => {
    await manager.goto(`${BASE}/manager`);
    await manager.click('[data-test="tab-growth"]');
    await manager.click('[data-test="sub-training"]');
    must((await text(manager, 'tr-rows')).includes(TITLE), 'немає виду');
    must((await text(manager, 'tr-events')).includes('Навчальний клас'), 'немає заходу');
    await shot(manager, 'manager-training');
  });
  await check('керівник: інструктажі', async () => { await manager.goto(`${BASE}/development/briefings`); await manager.waitForSelector('ui-page-header'); await manager.waitForTimeout(800); await shot(manager, 'briefings'); });

  const hr = await login(browser, 'hradmin');
  await check('кадровик: довідник кластерів і категорій', async () => {
    await hr.goto(`${BASE}/org/import/dimensions`);
    await hr.waitForSelector('table');
    await shot(hr, 'org-dimensions');
  });
} finally {
  await browser.close();
  cleanup();
  sql(`update access."user" set employee_id = null where keycloak_id = '${EMPLOYEE_USER}'`);
}
console.log(`${results.filter(Boolean).length}/${results.length} ok; знімки: ${SHOTS}`);
process.exit(results.every(Boolean) ? 0 : 1);

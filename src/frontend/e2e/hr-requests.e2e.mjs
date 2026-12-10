// Сценарій перевірки «Запити керівника до HR» у браузері (Playwright) проти локального стенду.
//
// Запуск (Hrm.Web на :5080 з зібраним `dist/talent-os`, Hrm.Worker, Keycloak :8080, БД стенду; контейнер `talent-os-local-postgres-1`;
// Files__Storage=Disk, користувачі: deploy/local/keycloak/sync-users.py):
//   NODE_PATH=$(npm root -g) node e2e/hr-requests.e2e.mjs
// `playwright` береться з глобальних модулів (`playwright install` не потрібен). Знімки 1x пишуться в /tmp/hr-requests-shots.
//
// Сценарій: керівник створює «Зміну окладу» (з файлом) і «Навчання» → кадровик бачить вхідні й чергу, бере в роботу, ставить питання й нотатку,
// погоджує оклад і ставить «Виконано», відхиляє навчання (без коментаря не можна) → керівник бачить результат, відповідає на питання, копіює відхилене.
// HRBP не бачить запит `restricted`; власний запит HRBP вирішити не може (чотири очі). «Звільнення» → погодження → справа звільнення з картки запиту.
// Сторінка «Процеси» видна лише кадровику. Повторний запуск безпечний: на початку прибираються запити й запуски керівника та HRBP (лише Local).
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { mkdirSync } from 'node:fs';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');

const BASE = process.env.E2E_BASE ?? 'http://localhost:5080';
const DB = process.env.E2E_DB ?? 'hrm';
const SHOTS = process.env.E2E_SHOTS ?? '/tmp/hr-requests-shots';
const MANAGER_USER = '22222222-2222-4222-8222-222222222222';
const HRBP_USER = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
mkdirSync(SHOTS, { recursive: true });

const sql = (q) => execFileSync('docker', ['exec', '-i', 'talent-os-local-postgres-1', 'psql', '-U', 'hrm', '-d', DB, '-v', 'ON_ERROR_STOP=1', '-At', '-c', q]).toString().trim();
const kyivDate = (plusDays = 0) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' })
  .format(new Date(Date.now() + plusDays * 86400000));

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

/** Чистий старт: прибрати запити, запуски й справи звільнення з запитів, створені цим сценарієм (лише вигадані дані Local). */
function prepare() {
  sql(`delete from proc.run_event where run_id in (select id from proc.process_run where link = '/hr-requests?e2e-stub')`);
  sql(`delete from proc.process_run where link = '/hr-requests?e2e-stub'`);
  const mine = `select id from hradmin.hr_request where initiator_user_id in (select id from access.user where keycloak_id in ('${MANAGER_USER}', '${HRBP_USER}'))`;
  const exits = `select id from onboard.exit_case where request_id in (${mine})`;
  for (const t of ['exit_task', 'exit_case_event', 'exit_interview']) sql(`delete from onboard.${t} where case_id in (${exits})`);
  sql(`delete from onboard.exit_case where request_id in (${mine})`);
  sql(`delete from proc.run_event where run_id in (select id from proc.process_run where correlation_id in (${mine}))`);
  sql(`delete from proc.process_run where correlation_id in (${mine})`);
  for (const t of ['hr_request_event', 'hr_request_comment', 'hr_request_file']) sql(`delete from hradmin.${t} where request_id in (${mine})`);
  sql(`delete from hradmin.hr_request where id in (${mine})`);
  // Імітація запуску AI BPMS, який не стартував (клієнта BPMS немає, тогл `processes.bpms` вимкнено): для сторінки «Процеси» й запасного шляху.
  sql(`insert into proc.process_run (id, process_key, source_module, correlation_id, engine, status, department_id, decide_permission, initiator_user_id, title, subject, link, data, attempts, last_error, created_at)
       select gen_random_uuid(), 'hr-requests.hr_question', 'HrAdmin', gen_random_uuid(), 'bpms', 'starting', d.id, 'hradmin.request.decide', u.id,
         'Запит HR-E2E: інше питання до HR', 'Імітація запуску BPMS (e2e)', '/hr-requests?e2e-stub', '{}'::jsonb, 5, 'bpms_unavailable', now()
       from org.department d, access.user u where d.ext_ref = 'D-HR' and u.keycloak_id = '${MANAGER_USER}'`);
  // HRBP зразка: сід видає HRBP лише область Полтавського кластера; додаємо піддерево «Комерційного департаменту», де працюють вигадані працівники.
  sql(`insert into access.role_assignment (id, user_id, role_id, scope, root_department_id, created_at)
       select gen_random_uuid(), u.id, r.id, 'subtree', d.id, now() from access.user u, access.role r, org.department d
       where u.keycloak_id = '${HRBP_USER}' and r.code = 'hrbp' and d.ext_ref = 'D-SALES'
         and not exists (select 1 from access.role_assignment a where a.user_id = u.id and a.role_id = r.id and a.root_department_id = d.id)`);
}

/** Заповнює форму запиту: працівник за пошуком, поля, ввід за data-test. */
async function pickSubject(page, search) {
  await page.fill('[data-test="subject-search"]', search);
  await page.waitForSelector('[data-test="subject-option"]');
  await page.locator('[data-test="subject-option"]', { hasText: search }).first().click();
  await page.waitForSelector('[data-test="subject-chosen"]');
}

const browser = await chromium.launch();
try {
  prepare();
  const lastDay = kyivDate(14);
  let salaryUrl = '', trainingUrl = '', dismissalUrl = '', hrbpUrl = '';

  console.log('1. Керівник: меню, точки входу, «Зміна окладу» з файлом, «Навчання» з кабінету');
  const mgr = await login(browser, 'manager', 'manager-dev');
  await check('меню «Запити до HR» є; «Процеси» немає', async () => {
    const nav = await text(mgr.page, 'nav');
    must(nav.includes('Запити до HR'), 'немає пункту «Запити до HR»');
    must(!nav.includes('Процеси'), 'керівник бачить «Процеси»');
  });
  await mgr.page.goto(`${BASE}/manager`);
  await check('кабінет: кнопка «Новий запит до HR»', async () => {
    await mgr.page.waitForSelector('[data-test="new-hr-request"]');
  });
  await mgr.page.goto(`${BASE}/hr-requests/new`);
  await mgr.page.waitForSelector('[data-test="type-tiles"]');
  await shot(mgr.page, 'new-step1-tiles');
  await check('плитки: вісім видів і два посилання', async () => {
    must((await mgr.page.locator('button[data-test^="type-"]').count()) === 8, 'очікувалось 8 видів');
    must((await mgr.page.locator('a[data-test^="link-"]').count()) >= 1, 'немає плитки-посилання');
  });

  await mgr.page.click('[data-test="type-salary_change"]');
  await mgr.page.waitForSelector('[data-test="request-form"]');
  await check('зміна окладу: порожня форма не надсилається, підсвічені обов\'язкові поля', async () => {
    await mgr.page.click('[data-test="form-submit"]');
    await mgr.page.waitForSelector('[role="alert"]');
    must((await mgr.page.locator('[role="alert"]').count()) >= 3, 'очікувались помилки полів');
    await shot(mgr.page, 'new-salary-validation');
  });
  await pickSubject(mgr.page, 'Кравченко');
  await mgr.page.fill('[data-test="field-newSalary"]', '48500.50');
  await mgr.page.fill('[data-test="field-effectiveDate"]', kyivDate(5));
  await mgr.page.fill('[data-test="field-justification"]', 'Вигадане обґрунтування: розширення зони відповідальності.');
  await mgr.page.click('[data-test="form-save"]');
  await mgr.page.waitForSelector('[data-test="file-input"]');
  await check('чернетка збережена, з\'явилась адреса редагування й вибір файлу', async () => {
    must(/\/hr-requests\/[0-9a-f-]{36}\/edit$/.test(mgr.page.url()), `адреса: ${mgr.page.url()}`);
    must((await mgr.page.inputValue('[data-test="field-newSalary"]')) === '48500.5', 'сума не повернулась у форму');
  });
  await mgr.page.setInputFiles('[data-test="file-input"]', { name: 'dopovidna.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n% вигаданий файл\n') });
  await mgr.page.waitForSelector('[data-test="draft-file"]');
  await shot(mgr.page, 'new-salary-draft');
  await mgr.page.click('[data-test="form-submit"]');
  await mgr.page.waitForSelector('[data-test="request-status"]');
  salaryUrl = mgr.page.url();
  await check('надіслано: «На погодженні», конфіденційний, сума «48 500,50 грн», файл у картці', async () => {
    must((await text(mgr.page, '[data-test="request-status"]')).includes('На погодженні'), 'статус не «На погодженні»');
    await mgr.page.waitForSelector('[data-test="restricted-chip"]');
    must((await text(mgr.page, '[data-test="value-newSalary"]')).replace(/\s/g, ' ') === '48 500,50 грн', 'формат суми');
    must((await mgr.page.locator('[data-test="file-row"]').count()) === 1, 'файл у картці');
    must((await mgr.page.locator('[data-test="act-cancel"]').count()) === 1, 'ініціатор має «Скасувати»');
  });
  await shot(mgr.page, 'card-manager-submitted');

  // «Навчання» з рядка «Команди»
  await mgr.page.goto(`${BASE}/manager/team`);
  await mgr.page.waitForSelector('[data-test="hr-request-for"]');
  await mgr.page.fill('[data-test="team-search"]', 'Шевченко');
  await mgr.page.waitForSelector('[data-test="person-name"]');
  await mgr.page.waitForTimeout(700);
  await shot(mgr.page, 'team-with-hr-request-link');
  await mgr.page.locator('[data-test="hr-request-for"]').first().click();
  await mgr.page.waitForSelector('[data-test="type-training"]');
  await mgr.page.click('[data-test="type-training"]');
  await check('працівник з «Команди» підставлено у форму', async () => {
    await mgr.page.waitForSelector('[data-test="subject-chosen"]', { timeout: 8000 });
    must((await text(mgr.page, '[data-test="subject-chosen"]')).includes('Шевченко'), 'інший працівник');
  });
  await mgr.page.fill('[data-test="field-program"]', 'Вигаданий курс: управління командою');
  await mgr.page.fill('[data-test="field-provider"]', 'Вигаданий провайдер');
  await mgr.page.selectOption('[data-test="field-format"]', 'online');
  await mgr.page.fill('[data-test="field-dateFrom"]', kyivDate(20));
  await mgr.page.fill('[data-test="field-estimatedCost"]', '9000');
  await mgr.page.fill('[data-test="field-goal"]', 'Підготовка до ролі керівника групи.');
  await shot(mgr.page, 'new-training-form');
  await mgr.page.click('[data-test="form-submit"]');
  await mgr.page.waitForSelector('[data-test="request-status"]');
  trainingUrl = mgr.page.url();
  await check('навчання надіслано (не конфіденційний вид)', async () => {
    must((await text(mgr.page, '[data-test="request-status"]')).includes('На погодженні'), 'статус');
    must((await mgr.page.locator('[data-test="restricted-chip"]').count()) === 0, 'навчання не має бути конфіденційним');
  });

  console.log('2. Кадровик: вхідні, черга, питання й нотатка, рішення, «Виконано»');
  const hr = await login(browser, 'hradmin', 'hradmin-dev');
  await check('меню: «Запити до HR» і «Процеси»', async () => {
    const nav = await text(hr.page, 'nav');
    must(nav.includes('Запити до HR') && nav.includes('Процеси'), 'немає пунктів меню');
  });
  await hr.page.goto(`${BASE}/manager/inbox`);
  await hr.page.waitForSelector('[data-kind="processes.approval"]');
  await check('вхідні: два «Погодження запиту до HR» з посиланням на запит', async () => {
    must((await hr.page.locator('[data-kind="processes.approval"]').count()) >= 2, 'менше двох дій');
    const t = await text(hr.page, '[data-kind="processes.approval"]');
    must(t.includes('Погодження запиту до HR') && t.includes('Процеси'), 'назва дії і модуль');
    must((await hr.page.locator('[data-kind="processes.approval"] a[data-test="inbox-open"]').first().getAttribute('href')).startsWith('/hr-requests/'), 'посилання');
  });
  await shot(hr.page, 'inbox-hr');
  await hr.page.goto(`${BASE}/hr-requests`);
  await hr.page.waitForSelector('tbody tr');
  await check('черга за замовчуванням, три вкладки, обидва запити в списку', async () => {
    must((await hr.page.locator('[role="tab"]').count()) === 3, 'вкладки');
    must((await hr.page.locator('[role="tab"][aria-selected="true"]').innerText()).includes('Черга'), 'не черга');
    must((await hr.page.locator('tbody tr').count()) >= 2, 'мало рядків');
  });
  await shot(hr.page, 'queue-hr');

  await hr.page.goto(salaryUrl);
  await hr.page.waitForSelector('[data-test="act-claim"]');
  await check('оклад: кадровик бачить суму, конфіденційність і «Взяти в роботу»', async () => {
    must((await text(hr.page, '[data-test="value-newSalary"]')).replace(/\s/g, ' ') === '48 500,50 грн', 'сума');
    must((await hr.page.locator('[data-test="restricted-chip"]').count()) === 1, 'позначка');
  });
  await hr.page.click('[data-test="act-claim"]');
  await hr.page.waitForSelector('[data-test="act-approve"]');
  // внутрішня нотатка, яку ініціатор не побачить
  await hr.page.selectOption('[data-test="comment-kind"]', 'note');
  await hr.page.fill('[data-test="comment-text"]', 'ВНУТРІШНЯ: звірити з фінансовим планом.');
  await hr.page.click('[data-test="comment-send"]');
  await hr.page.waitForSelector('[data-test="comment"].internal');
  await check('внутрішня нотатка видна кадровику з позначкою «лише HR»', async () => {
    must((await text(hr.page, '[data-test="comment"].internal')).includes('лише HR'), 'позначка');
  });
  await shot(hr.page, 'card-hr-claimed-note');
  await hr.page.click('[data-test="act-approve"]');
  await hr.page.fill('[data-test="dialog-text"]', 'Погоджено в межах бюджету.');
  await hr.page.click('[data-test="dialog-confirm"]');
  await hr.page.waitForSelector('[data-test="act-done"]');
  await check('оклад погоджено: статус «Погоджено», є «Виконано»', async () => {
    must((await text(hr.page, '[data-test="request-status"]')).includes('Погоджено'), 'статус');
    must((await text(hr.page, '[data-test="decision"]')).includes('Погоджено'), 'рішення');
  });
  await hr.page.setInputFiles('[data-test="file-input"]', { name: 'nakaz-123.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n% вигаданий наказ\n') });
  await hr.page.waitForFunction(() => document.querySelectorAll('[data-test="file-row"]').length === 2);
  await hr.page.click('[data-test="act-done"]');
  await hr.page.fill('[data-test="dialog-text"]', 'Наказ №123 від сьогодні, проведено в 1С.');
  await hr.page.click('[data-test="dialog-confirm"]');
  await hr.page.waitForSelector('[data-test="done-note"]');
  await check('оклад виконано з приміткою й файлом наказу', async () => {
    must((await text(hr.page, '[data-test="request-status"]')).includes('Виконано'), 'статус');
    must((await hr.page.locator('[data-test="file-row"]', { hasText: 'Виконання' }).count()) === 1, 'файл виконання');
  });
  await shot(hr.page, 'card-hr-done');

  // навчання: питання, відповідь керівника, відхилення
  await hr.page.goto(trainingUrl);
  await hr.page.waitForSelector('[data-test="act-claim"]');
  await hr.page.click('[data-test="act-claim"]');
  await hr.page.waitForSelector('[data-test="act-reject"]');
  await hr.page.fill('[data-test="comment-text"]', 'Уточніть, будь ласка, чи є погодження бюджету відділу?');
  await hr.page.click('[data-test="comment-send"]');
  await hr.page.waitForSelector('[data-test="comment"]');
  await check('питання HR поставлено: позначка «очікує відповіді ініціатора»', async () => {
    await hr.page.waitForSelector('[data-test="request-awaiting"]');
    must((await text(hr.page, '[data-test="request-awaiting"]')).includes('ініціатора'), 'позначка очікування');
  });

  console.log('3. Керівник: бачить питання, відповідає; нотатка HR прихована; HRBP не бачить restricted');
  await mgr.page.goto(`${BASE}/manager/inbox`);
  await mgr.page.waitForSelector('[data-kind="hr-requests.clarification"]');
  await check('вхідні керівника: «Уточнення від HR»', async () => {
    must((await text(mgr.page, '[data-kind="hr-requests.clarification"]')).includes('Уточнення від HR'), 'назва');
  });
  await shot(mgr.page, 'inbox-manager-clarification');
  await mgr.page.goto(trainingUrl);
  await mgr.page.waitForSelector('[data-test="comment-text"]');
  await check('ініціатор відповідає (лише «Відповідь»), без вибору виду нотатки', async () => {
    must((await mgr.page.locator('[data-test="comment-kind"]').count()) === 0, 'ініціатор не має вибирати вид');
  });
  await mgr.page.fill('[data-test="comment-text"]', 'Так, бюджет відділу погоджено.');
  await mgr.page.click('[data-test="comment-send"]');
  await mgr.page.waitForFunction(() => document.querySelectorAll('[data-test="comment"]').length === 2);
  await check('після відповіді очікування знімається з ініціатора', async () => {
    const aw = await mgr.page.locator('[data-test="request-awaiting"]').allInnerTexts();
    must(!aw.some((t) => t.includes('ініціатора')), 'досі чекаємо ініціатора');
  });
  await mgr.page.goto(salaryUrl);
  await mgr.page.waitForSelector('[data-test="request-status"]');
  await check('керівник бачить «Виконано» і примітку, але не внутрішню нотатку HR', async () => {
    must((await text(mgr.page, '[data-test="request-status"]')).includes('Виконано'), 'статус');
    must((await text(mgr.page, '[data-test="done-note"]')).includes('Наказ №123'), 'примітка');
    const body = await mgr.page.locator('main, body').first().innerText();
    must(!body.includes('ВНУТРІШНЯ'), 'нотатку HR видно керівнику');
    must(!body.includes('лише HR'), 'позначку нотатки видно керівнику');
  });
  await shot(mgr.page, 'card-manager-result');

  // кадровик відхиляє навчання
  await hr.page.goto(trainingUrl);
  await hr.page.waitForSelector('[data-test="comment"]');
  await hr.page.waitForFunction(() => document.querySelectorAll('[data-test="comment"]').length === 2);
  await hr.page.click('[data-test="act-reject"]');
  await hr.page.click('[data-test="dialog-confirm"]');
  await check('відхилення без причини не надсилається', async () => {
    await hr.page.waitForSelector('[data-test="dialog-text"]');
    await hr.page.waitForSelector('app-request-dialog [role="alert"]');
  });
  await hr.page.fill('[data-test="dialog-text"]', 'Курс не входить до річного плану навчання.');
  await hr.page.click('[data-test="dialog-confirm"]');
  await hr.page.waitForFunction(() => document.querySelector('[data-test="request-status"]')?.textContent?.includes('Відхилено'));
  await mgr.page.goto(trainingUrl);
  await mgr.page.waitForSelector('[data-test="decision-comment"]');
  await check('керівник бачить відхилення з причиною й копіює запит у чернетку', async () => {
    must((await text(mgr.page, '[data-test="request-status"]')).includes('Відхилено'), 'статус');
    must((await text(mgr.page, '[data-test="decision-comment"]')).includes('річного плану'), 'причина');
  });
  await shot(mgr.page, 'card-manager-rejected');
  await mgr.page.click('[data-test="act-copy"]');
  await mgr.page.waitForSelector('[data-test="request-form"]');
  await check('копія: нова чернетка з тими самими полями', async () => {
    must(/\/edit$/.test(mgr.page.url()), 'не сторінка редагування');
    must((await mgr.page.inputValue('[data-test="field-program"]')).includes('управління командою'), 'форма не скопійована');
  });
  await shot(mgr.page, 'copy-draft');

  console.log('4. HRBP: restricted не видно, чотири очі');
  const hrbp = await login(browser, 'hrbp', 'hrbp-dev');
  await hrbp.page.goto(salaryUrl);
  await hrbp.page.waitForSelector('[data-test="request-not-found"]');
  await check('запит restricted (оклад) для HRBP — «Запит не знайдено»', async () => {
    const status = await hrbp.page.evaluate(async (u) => (await fetch(`/api/v1/hr-requests/${u.split('/').pop()}`)).status, salaryUrl);
    must(status === 404, `API відповів ${status}`);
  });
  await shot(hrbp.page, 'card-hrbp-not-found');
  await hrbp.page.goto(`${BASE}/hr-requests`);
  await hrbp.page.click('[data-test="tab-all"]');
  await hrbp.page.waitForSelector('tbody tr');
  await check('список «Усі в області» в HRBP: навчання є, оклад немає', async () => {
    const body = await text(hrbp.page, 'tbody');
    must(body.includes('Шевченко'), 'навчання (scope) не видно');
    must(!body.includes('Кравченко'), 'оклад (restricted) видно HRBP');
  });
  await shot(hrbp.page, 'list-hrbp-all');

  await hrbp.page.goto(`${BASE}/hr-requests/new?type=training`);
  await hrbp.page.waitForSelector('[data-test="request-form"]');
  await pickSubject(hrbp.page, 'Мельник');
  await hrbp.page.fill('[data-test="field-program"]', 'Вигаданий курс HRBP');
  await hrbp.page.selectOption('[data-test="field-format"]', 'internal');
  await hrbp.page.fill('[data-test="field-dateFrom"]', kyivDate(30));
  await hrbp.page.fill('[data-test="field-goal"]', 'Мета для перевірки чотирьох очей.');
  await hrbp.page.click('[data-test="form-submit"]');
  await hrbp.page.waitForSelector('[data-test="request-status"]');
  hrbpUrl = hrbp.page.url();
  const id = hrbpUrl.split('/').pop();
  await check('власний запит HRBP: рішення заблоковано (чотири очі)', async () => {
    const canApprove = await hrbp.page.locator('[data-test="act-approve"]').count();
    must(canApprove === 0, 'кнопка «Погодити» показана ініціатору');
    const r = await hrbp.page.evaluate(async (rid) => {
      const xsrf = document.cookie.split('; ').find((c) => c.startsWith('XSRF-TOKEN='))?.split('=')[1] ?? '';
      const claim = await fetch(`/api/v1/hr-requests/${rid}/claim`, { method: 'POST', headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) } });
      const res = await fetch(`/api/v1/hr-requests/${rid}/decision`, {
        method: 'POST', headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': decodeURIComponent(xsrf) }, body: JSON.stringify({ approve: true, comment: null }),
      });
      return { claim: claim.status, status: res.status, body: await res.text() };
    }, id);
    must(r.status === 409 || r.status === 403, `очікувалось 409/403, прийшло ${r.status} (claim ${r.claim}) ${r.body.slice(0, 120)}`);
  });
  await shot(hrbp.page, 'card-hrbp-own-request');
  await hr.page.goto(hrbpUrl);
  await hr.page.waitForSelector('[data-test="act-claim"], [data-test="act-approve"]');
  await check('запит HRBP вирішує кадровик: є «Погодити»', async () => {
    if (await hr.page.locator('[data-test="act-claim"]').count()) await hr.page.click('[data-test="act-claim"]');
    await hr.page.waitForSelector('[data-test="act-approve"]');
  });

  console.log('5. Звільнення: попередження, погодження, справа звільнення');
  await mgr.page.goto(`${BASE}/hr-requests/new?type=dismissal`);
  await mgr.page.waitForSelector('[data-test="dismissal-warning"]');
  await pickSubject(mgr.page, 'Коваль');
  await mgr.page.fill('[data-test="field-lastDay"]', lastDay);
  await mgr.page.selectOption('[data-test="field-initiative"]', 'employee');
  await mgr.page.fill('[data-test="field-comment"]', 'Вигаданий коментар.');
  await shot(mgr.page, 'new-dismissal-form');
  await mgr.page.click('[data-test="form-submit"]');
  await mgr.page.waitForSelector('[data-test="dialog-confirm"]');
  await shot(mgr.page, 'dismissal-confirm');
  await mgr.page.click('[data-test="dialog-confirm"]');
  await mgr.page.waitForSelector('[data-test="request-status"]');
  dismissalUrl = mgr.page.url();
  await hr.page.goto(dismissalUrl);
  await hr.page.waitForSelector('[data-test="act-claim"]');
  await hr.page.click('[data-test="act-claim"]');
  await hr.page.waitForSelector('[data-test="act-approve"]');
  await hr.page.click('[data-test="act-approve"]');
  await hr.page.click('[data-test="dialog-confirm"]');
  await hr.page.waitForFunction(() => /Погоджено|Виконано/.test(document.querySelector('[data-test="request-status"]')?.textContent ?? ''));
  await check('звільнення погоджено', async () => { must(true, ''); });
  await check('справа звільнення з\'являється й відкривається з картки запиту (до ~2 хв: outbox)', async () => {
    let found = false;
    for (let i = 0; i < 14 && !found; i += 1) {
      await mgr.page.goto(dismissalUrl);
      await mgr.page.waitForSelector('[data-test="request-status"]');
      found = (await mgr.page.locator('[data-test="to-exit-case"]').count()) > 0;
      if (!found) await mgr.page.waitForTimeout(10000);
    }
    must(found, 'посилання на справу звільнення не з\'явилось');
    await shot(mgr.page, 'card-dismissal-with-exit-link');
    await mgr.page.click('[data-test="to-exit-case"]');
    await mgr.page.waitForSelector('[data-test="case-title"]');
    await shot(mgr.page, 'exit-case-from-request');
    must((await text(mgr.page, '[data-test="case-title"]')).includes('Коваль'), 'не та справа');
  });

  console.log('6. «Процеси» і список керівника');
  await hr.page.goto(`${BASE}/admin/processes`);
  await hr.page.waitForSelector('[data-test="processes-empty"], [data-test="runs"]');
  await check('«Процеси»: запуск BPMS без відповіді показано з позначкою уваги й кодом помилки', async () => {
    await hr.page.waitForSelector('[data-test="run-row"]');
    must((await hr.page.locator('[data-test="run-attention"]').count()) === 1, 'позначка уваги');
    must((await text(hr.page, '[data-test="run-error"]')).includes('bpms_unavailable'), 'код помилки');
  });
  await shot(hr.page, 'processes-admin');
  await check('«Процеси»: «Перевести на ручне погодження» → запуск зникає, у вхідних кадровика з\'являється погодження', async () => {
    await hr.page.click('[data-test="run-fallback"]');
    await hr.page.waitForSelector('[data-test="dialog-confirm"]');
    await shot(hr.page, 'processes-fallback-dialog');
    await hr.page.click('[data-test="dialog-confirm"]');
    await hr.page.waitForSelector('[data-test="processes-empty"]');
    await hr.page.goto(`${BASE}/manager/inbox`);
    await hr.page.waitForSelector('[data-kind="processes.approval"]');
    const body = await text(hr.page, 'main');
    must(body.includes('Погодження запиту до HR'), 'немає погодження у вхідних');
  });
  await mgr.page.goto(`${BASE}/admin/processes`);
  await check('керівник на «Процеси» отримує «Немає доступу»', async () => {
    await mgr.page.waitForURL('**/forbidden');
  });
  await mgr.page.goto(`${BASE}/hr-requests`);
  await mgr.page.click('[data-test="tab-mine"]').catch(() => undefined);
  await mgr.page.waitForSelector('tbody tr');
  await check('«Мої» у керівника: окладу, навчання, звільнення і копії', async () => {
    const body = await text(mgr.page, 'tbody');
    for (const w of ['Зміна окладу', 'Навчання', 'Звільнення']) must(body.includes(w), `немає «${w}»`);
    must((await mgr.page.locator('[role="tab"]').count()) === 1, 'у керівника має бути лише вкладка «Мої»');
  });
  await shot(mgr.page, 'list-manager-mine');
} finally {
  await browser.close();
}

const failed = results.filter((r) => !r.ok);
console.log(`\nПеревірок: ${results.length}, успішних: ${results.length - failed.length}, невдалих: ${failed.length}. Знімки: ${SHOTS}`);
if (failed.length) { for (const f of failed) console.log(` - ${f.name}: ${f.error}`); process.exit(1); }

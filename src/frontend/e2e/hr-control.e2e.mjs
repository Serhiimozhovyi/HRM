// Сценарій перевірки «Кадрові строки, військовий облік і нічна перевірка даних» у браузері (Playwright) проти локального стенду.
//
// Запуск (Hrm.Web на :5080 з зібраним `dist/talent-os/browser` через ASPNETCORE_WEBROOT, Keycloak :8080, БД стенду; контейнер `talent-os-local-postgres-1`;
// Hrm.Migrator уже виконано в середовищі Local: він запускає синхронізацію військового обліку, перевірку даних і строки; Files__Storage=Disk;
// користувачі: deploy/local/keycloak/sync-users.py):
//   NODE_PATH=$(npm root -g) node e2e/hr-control.e2e.mjs
// `playwright` береться з глобальних модулів (`playwright install` не потрібен). Знімки 1x пишуться в /tmp/hr-control-shots.
//
// Сценарій: військово-обліковий стіл (`military`) бачить розділ, відкриває запис (кожен перегляд іде в журнал доступу), бере задачу бронювання й ставить етап
// «Документи зібрано», імпортує зразок: пробний запуск → підтвердження масового зняття (якщо потрібне) → застосування, дивиться зміни й журнал імпортів.
// Кадровик (`hradmin`) бачить строки (кроки 30·14·7) і помилки даних, «Перевірити зараз» (другий запуск — 429), опрацьовує задачу строку з вхідних;
// військових даних не бачить (меню, маршрут, API). Керівник (`manager`) отримує картки повідомлень лише з ПІБ, посадою й датою.
// Повторний запуск безпечний: на початку скидаються ручні запуски перевірки, стан задач і кроки повідомлень (лише Local, вигадані дані).
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { mkdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');

const HERE = dirname(fileURLToPath(import.meta.url));
const SAMPLE = resolve(HERE, '../../../deploy/local/samples/military.xlsx');
const BASE = process.env.E2E_BASE ?? 'http://localhost:5080';
const DB = process.env.E2E_DB ?? 'hrm';
const SHOTS = process.env.E2E_SHOTS ?? '/tmp/hr-control-shots';
const MANAGER_USER = '22222222-2222-4222-8222-222222222222';
const HRADMIN_USER = '33333333-3333-4333-8333-333333333333';
const MILITARY_USER = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';
mkdirSync(SHOTS, { recursive: true });

const sql = (q) => execFileSync('docker', ['exec', '-i', 'talent-os-local-postgres-1', 'psql', '-U', 'hrm', '-d', DB, '-v', 'ON_ERROR_STOP=1', '-At', '-c', q]).toString().trim();

const results = [];
let shotNo = 0;
async function check(name, fn) {
  try { await fn(); results.push({ name, ok: true }); console.log(`  ok   ${name}`); }
  catch (e) { results.push({ name, ok: false, error: e.message.split('\n')[0] }); console.log(`  FAIL ${name}: ${e.message.split('\n')[0]}`); }
}
const shot = async (page, name) => { shotNo += 1; await page.screenshot({ path: `${SHOTS}/${String(shotNo).padStart(2, '0')}-${name}.png`, fullPage: true }); };
const must = (cond, msg) => { if (!cond) throw new Error(msg); };
const text = async (page, sel) => (await page.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();
const accessCount = (type) => Number(sql(`select count(*) from audit.access_log where entity_type = '${type}'`));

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

/** Чистий старт: ручні запуски перевірки, стан задач і кроки повідомлень керівнику (лише вигадані дані Local). */
function prepare() {
  sql(`delete from hradmin.check_run where manual`);
  sql(`update hradmin.control_task set status = 'open', resolution = null, closed_at = null, closed_by = null, assignee_user_id = null where area in ('deadline', 'military') and status in ('done', 'auto_closed')`);
  sql(`update hradmin.control_task set assignee_user_id = null, stage = 'task' where kind = 'military.reservation' and status = 'open'`);
  // Керівник у Local не прив'язаний до особи (Q-33), тож ланцюжок сам не додає його адресатом: ставимо крок 14 для бронювання, як після прив'язки.
  sql(`update hradmin.deadline_step set status = 'sent', audiences = '{manager}',
         recipient_user_ids = array[(select id from access.user where keycloak_id = '${MANAGER_USER}')],
         recipients = jsonb_build_object('manager', jsonb_build_array((select id from access.user where keycloak_id = '${MANAGER_USER}')))
       where threshold_days = 14 and deadline_id in (select id from hradmin.deadline where area = 'military' and status in ('active', 'expired'))`);
}

const browser = await chromium.launch();
try {
  prepare();

  console.log('1. Військово-обліковий стіл: розділ, запис, задача з етапом');
  const mil = await login(browser, 'military', 'military-dev');
  let recordId = '';
  await check('меню «Військовий облік» і «Вхідні» з військовими задачами', async () => {
    const nav = await text(mil.page, 'nav');
    must(nav.includes('Військовий облік'), 'немає пункту меню');
    must(!nav.includes('Строки і контроль даних'), 'стіл бачить екран кадровика');
  });
  const viewsBefore = accessCount('military_record');
  await mil.page.goto(`${BASE}/military`);
  await mil.page.waitForSelector('[data-test="military-tiles"]');
  await mil.page.waitForSelector('tbody tr');
  await shot(mil.page, 'military-home');
  await check('плитки, позначка доступу, реєстр із ланцюжком; кнопки «Звіт для ТЦК» немає', async () => {
    must((await text(mil.page, '[data-test="military-access"]')).includes('військово-обліковий стіл'), 'немає позначки доступу');
    must((await mil.page.locator('[data-test="military-tiles"] .tile').count()) === 6, 'очікувалось 6 плиток');
    must((await mil.page.locator('tbody tr').count()) >= 1, 'реєстр порожній');
    must((await mil.page.locator('[data-test="record-steps"]').count()) >= 1, 'немає ланцюжка повідомлень');
    must(!(await text(mil.page, 'main')).includes('Звіт для ТЦК'), 'є кнопка «Звіт для ТЦК»');
  });
  await check('картка запису: ТЦК розшифровано, перегляд пишеться в журнал доступу', async () => {
    await mil.page.locator('tbody tr').first().click();
    await mil.page.waitForSelector('[data-test="record-details"]');
    recordId = mil.page.url().split('/').pop();
    must((await text(mil.page, '[data-test="record-tcc"]')).length > 1, 'немає ТЦК');
    must(accessCount('military_record') > viewsBefore, 'перегляд запису не потрапив у журнал доступу');
    await shot(mil.page, 'military-record');
  });
  await mil.page.goto(`${BASE}/military`);
  await mil.page.click('[data-test="tab-tasks"]');
  await mil.page.waitForSelector('[data-test="task-kind"]');
  await shot(mil.page, 'military-tasks');
  await check('задача бронювання: «Взяти в роботу» → етап «Документи зібрано»', async () => {
    await mil.page.locator('tbody tr', { hasText: 'Строк бронювання' }).first().click();
    await mil.page.waitForSelector('[data-test="task-title"]');
    if (await mil.page.locator('[data-test="act-claim"]').count()) {
      await mil.page.click('[data-test="act-claim"]');
      await mil.page.waitForSelector('[data-test="act-claim"]', { state: 'detached' });
    }
    await mil.page.click('[data-test="act-stage-documents"]');
    await mil.page.waitForFunction(() => document.querySelector('[data-test="task-stage"]')?.textContent?.includes('Документи зібрано'));
    await shot(mil.page, 'military-task-staged');
  });

  console.log('2. Імпорт військового обліку: пробний запуск → підтвердження → застосування');
  await mil.page.goto(`${BASE}/military/import`);
  await mil.page.waitForSelector('[data-test="military-file"]');
  await mil.page.setInputFiles('[data-test="military-file"]', SAMPLE);
  await mil.page.click('[data-test="military-check"]');
  await mil.page.waitForSelector('[data-test="military-check-report"]');
  await shot(mil.page, 'import-dry-run');
  let needsConfirm = false;
  await check('пробний запуск: звіт без змін, «Застосувати» доступне (або вимагає підтвердження)', async () => {
    must((await mil.page.locator('[data-test="military-dry-note"]').count()) === 1, 'немає позначки пробного запуску');
    needsConfirm = (await mil.page.locator('[data-test="military-confirm"]').count()) > 0;
    if (needsConfirm) must(await mil.page.locator('[data-test="military-apply"]').isDisabled(), '«Застосувати» не заблоковано до підтвердження');
    else must(await mil.page.locator('[data-test="military-apply"]').isEnabled(), '«Застосувати» недоступне');
  });
  if (needsConfirm) {
    await shot(mil.page, 'import-confirm');
    await mil.page.check('[data-test="military-confirm-check"]');
  }
  await mil.page.click('[data-test="military-apply"]');
  await mil.page.waitForSelector('[data-test="military-report"]');
  await shot(mil.page, 'import-applied');
  await check('застосування: звіт, журнал імпортів поповнено', async () => {
    must((await mil.page.locator('[data-test="history-row"]').count()) >= 1, 'журнал імпортів порожній');
    must(!(await text(mil.page, '[data-test="military-report"]')).includes('Помилки в рядках'), 'у звіті є помилки рядків');
  });
  await check('повторний імпорт того самого файлу нічого не змінює', async () => {
    await mil.page.setInputFiles('[data-test="military-file"]', SAMPLE);
    await mil.page.click('[data-test="military-check"]');
    await mil.page.waitForSelector('[data-test="military-check-report"]');
    const created = Number(await text(mil.page, '[data-test="military-check-report"] [data-test="cnt-created"]'));
    const updated = Number(await text(mil.page, '[data-test="military-check-report"] [data-test="cnt-updated"]'));
    must(created === 0 && updated === 0, `повторний імпорт змінив дані: створено ${created}, оновлено ${updated}`);
  });
  await mil.page.goto(`${BASE}/military`);
  await mil.page.click('[data-test="tab-changes"]');
  await mil.page.waitForSelector('[data-test="change-row"]');
  await shot(mil.page, 'military-changes');
  await check('журнал «Зміни за тиждень» показує записи імпорту зі значеннями', async () => {
    must((await mil.page.locator('[data-test="change-row"]').count()) >= 1, 'немає змін');
    must((await text(mil.page, '[data-test="changes-table"]')).includes('→'), 'немає значень «було → стало»');
  });
  await mil.page.goto(`${BASE}/manager/inbox`);
  await mil.page.waitForSelector('[data-test="inbox-table"], [data-test="inbox-empty"], main');
  await check('вхідні стола: задачі військового обліку без ПІБ у заголовку', async () => {
    const rows = mil.page.locator('[data-kind="hr-military.task"]');
    if ((await rows.count()) > 0) {
      const title = await rows.first().innerText();
      must(title.includes('Військовий облік'), 'заголовок без «Військовий облік»');
    }
    await shot(mil.page, 'military-inbox');
  });

  console.log('3. Кадровик: строки, помилки даних, «Перевірити зараз», задача з вхідних; військових даних немає');
  const hr = await login(browser, 'hradmin', 'hradmin-dev');
  await check('меню: «Строки і контроль даних» є, «Військовий облік» немає', async () => {
    const nav = await text(hr.page, 'nav');
    must(nav.includes('Строки і контроль даних'), 'немає пункту меню');
    must(!nav.includes('Військовий облік'), 'кадровик бачить «Військовий облік»');
  });
  await hr.page.goto(`${BASE}/hr-control`);
  await hr.page.waitForSelector('[data-test="tiles"]');
  await hr.page.waitForSelector('tbody tr');
  await shot(hr.page, 'hr-control-deadlines');
  await check('шапка, плитки й таблиця строків із кроками 30·14·7 та задачею', async () => {
    must((await text(hr.page, '[data-test="last-check"]')).includes('нічна перевірка'), 'немає часу перевірки');
    must((await hr.page.locator('[data-test="tiles"] .tile').count()) >= 3, 'немає плиток');
    must((await hr.page.locator('[data-test="deadline-steps"] .chip').count()) >= 3, 'немає кроків');
    must((await hr.page.locator('[data-test="deadline-task"]').count()) >= 1, 'немає посилання на задачу');
    must(!(await text(hr.page, 'main')).includes('бронювання'), 'кадровик бачить строки бронювання');
  });
  await hr.page.click('[data-test="tab-data"]');
  await hr.page.waitForSelector('[data-test="data-groups"]');
  await hr.page.locator('[data-test="group-toggle"]').first().click();
  await hr.page.waitForSelector('[data-test="data-groups"] tbody tr');
  await shot(hr.page, 'hr-control-data');
  await check('«Помилки даних»: групи за правилами розгортаються до задач', async () => {
    must((await hr.page.locator('[data-test="data-groups"] section').count()) >= 1, 'немає груп');
    must((await hr.page.locator('[data-test="data-groups"] tbody tr').count()) >= 1, 'немає задач у групі');
  });
  await check('«Перевірити зараз»: перший запуск виконано, другий — 429 з повідомленням', async () => {
    await hr.page.click('[data-test="run-check"]');
    await hr.page.locator('[role="status"]', { hasText: 'Перевірку виконано' }).first().waitFor({ timeout: 30000 });
    await hr.page.waitForFunction(() => !document.querySelector('[data-test="run-check"]')?.hasAttribute('disabled'));
    await hr.page.click('[data-test="run-check"]');
    await hr.page.locator('[role="alert"]').first().waitFor({ timeout: 15000 });
    await shot(hr.page, 'hr-control-run-429');
    must((await text(hr.page, '[role="alert"]')).length > 5, 'порожній toast помилки');
  });
  await hr.page.goto(`${BASE}/manager/inbox`);
  await hr.page.waitForSelector('[data-kind="hr-deadlines.task"], [data-kind="hr-data.issue"]');
  await shot(hr.page, 'hr-inbox');
  await check('вхідні кадровика: строки й помилки даних; військових задач немає', async () => {
    must((await hr.page.locator('[data-kind="hr-deadlines.task"]').count()) + (await hr.page.locator('[data-kind="hr-data.issue"]').count()) >= 1, 'немає задач контролю');
    must((await hr.page.locator('[data-kind="hr-military.task"]').count()) === 0, 'кадровик бачить військові задачі');
  });
  await check('задача строку з вхідних: «Взяти» → «Опрацьовано: продовжено»', async () => {
    const deadlineRow = hr.page.locator('[data-kind="hr-deadlines.task"]').first();
    const useDeadline = (await deadlineRow.count()) > 0;
    await (useDeadline ? deadlineRow : hr.page.locator('[data-kind="hr-data.issue"]').first()).locator('[data-test="inbox-open"]').click();
    await hr.page.waitForSelector('[data-test="task-title"]');
    if (await hr.page.locator('[data-test="act-claim"]').count()) {
      await hr.page.click('[data-test="act-claim"]');
      await hr.page.waitForSelector('[data-test="act-claim"]', { state: 'detached' });
    }
    await hr.page.click('[data-test="act-resolve"]');
    await hr.page.selectOption('[data-test="dialog-code"]', useDeadline ? 'extended' : 'fixed_in_1c');
    await hr.page.fill('[data-test="dialog-note"]', 'Перевірено в e2e');
    await shot(hr.page, 'hr-task-resolve-dialog');
    await hr.page.click('[data-test="dialog-confirm"]');
    await hr.page.waitForFunction(() => document.querySelector('[data-test="task-status"]')?.textContent?.includes('Опрацьована'));
    must((await text(hr.page, '[data-test="task-resolution"]')).length > 2, 'немає резолюції');
    await shot(hr.page, 'hr-task-done');
  });
  await check('військові дані недоступні: маршрут → «Немає доступу», API → 403/404', async () => {
    await hr.page.goto(`${BASE}/military`);
    await hr.page.waitForURL('**/forbidden');
    for (const url of ['/api/v1/military/summary', '/api/v1/military/records', `/api/v1/military/records/${recordId || '00000000-0000-4000-8000-000000000001'}`]) {
      const status = (await hr.page.request.get(`${BASE}${url}`)).status();
      must(status === 403 || status === 404, `${url} → ${status}`);
    }
  });

  console.log('4. Керівник: картка повідомлення лише з ПІБ, посадою й датою');
  const mgr = await login(browser, 'manager', 'manager-dev');
  const noticeId = sql(`select d.id from hradmin.deadline d join hradmin.deadline_step s on s.deadline_id = d.id where d.area = 'military' and s.threshold_days = 14 and d.status in ('active', 'expired') limit 1`);
  await check('картка «Строк працівника» (бронювання): ПІБ, посада, дата, підказка; без військових подробиць; перегляд у журналі', async () => {
    must(noticeId.length > 10, 'у стенді немає військового строку для повідомлення');
    const before = accessCount('military_notice');
    await mgr.page.goto(`${BASE}/hr-control/notices/${noticeId}`);
    await mgr.page.waitForSelector('[data-test="notice"]');
    const card = await text(mgr.page, '[data-test="notice"]');
    must((await text(mgr.page, '[data-test="notice-person"]')).length > 3, 'немає ПІБ');
    must((await text(mgr.page, '[data-test="notice-position"]')).length > 1, 'немає посади');
    must(/\d{2}\.\d{2}\.\d{4}/.test(await text(mgr.page, '[data-test="notice-date"]')), 'немає дати');
    must((await text(mgr.page, '[data-test="notice-hint"]')).includes('військово-облікового столу'), 'немає підказки');
    must(!/ТЦК|мобіліз|статус|реквізит/i.test(card), `у картці є військові подробиці: ${card}`);
    must(accessCount('military_notice') > before, 'перегляд повідомлення не потрапив у журнал доступу');
    await shot(mgr.page, 'manager-notice-military');
  });
  await check('меню керівника без військових і кадрових екранів; військовий API → 403/404', async () => {
    const nav = await text(mgr.page, 'nav');
    must(!nav.includes('Військовий облік') && !nav.includes('Строки і контроль даних'), 'керівник бачить службові розділи');
    for (const url of ['/api/v1/military/summary', '/api/v1/hr-control/deadlines']) {
      const status = (await mgr.page.request.get(`${BASE}${url}`)).status();
      must(status === 403 || status === 404, `${url} → ${status}`);
    }
  });
  await check('чуже повідомлення (випадковий id) → 404-стан без даних', async () => {
    await mgr.page.goto(`${BASE}/hr-control/notices/00000000-0000-4000-8000-000000000001`);
    await mgr.page.waitForSelector('[data-test="notice-not-found"]');
  });
  void [HRADMIN_USER, MILITARY_USER];
} finally {
  await browser.close();
}

const failed = results.filter((r) => !r.ok);
console.log(`\nПеревірок: ${results.length}, успішних: ${results.length - failed.length}, невдалих: ${failed.length}. Знімки: ${SHOTS}`);
if (failed.length) { for (const f of failed) console.log(` - ${f.name}: ${f.error}`); process.exit(1); }

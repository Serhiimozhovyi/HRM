// Перевірка прототипів флоу без браузера: node design/flows/proto/check.js
// Для кожного модуля: самодостатність (без мережі), каркас (ролі, стани, 7 екранів, смуга флоу),
// синтаксис вбудованого скрипта; для психслужби — заборонені поля й тексти.
'use strict';
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const dir = __dirname;
const modules = ['hr-requests', 'hr-events', 'psych-assessments'];
const problems = [];

// Заглушка: будь-яка властивість — знову заглушка, виклик — заглушка, рядкове значення — ''.
function stub() {
  const f = function () { return stub(); };
  return new Proxy(f, {
    get(t, k) {
      if (k === Symbol.toPrimitive) return () => '';
      if (k === Symbol.iterator) return function* () {};
      if (k === 'length') return 0;
      if (k === 'then') return undefined;
      return stub();
    },
    set() { return true; },
    apply() { return stub(); },
    construct() { return stub(); },
  });
}
function smokeContext() {
  const ctx = { document: stub(), location: stub(), history: stub(), localStorage: stub(), sessionStorage: stub(),
    navigator: stub(), getComputedStyle: stub(), requestAnimationFrame: () => 0, setTimeout: () => 0, clearTimeout: () => {},
    setInterval: () => 0, clearInterval: () => {}, addEventListener: () => {}, removeEventListener: () => {},
    alert: () => {}, confirm: () => true, console, URLSearchParams, URL, Intl, CSS: stub(), Event: stub(), KeyboardEvent: stub(),
    HTMLElement: function () {}, Node: function () {}, matchMedia: () => ({ matches: false, addEventListener() {} }) };
  ctx.window = ctx; ctx.self = ctx; ctx.globalThis = ctx;
  return vm.createContext(ctx);
}
const fail = (m, msg) => problems.push(`${m}: ${msg}`);

for (const m of modules) {
  const file = path.join(dir, `${m}.html`);
  if (!fs.existsSync(file)) { fail(m, 'файлу немає'); continue; }
  const html = fs.readFileSync(file, 'utf8');
  if (!/<html lang="uk">/.test(html)) fail(m, 'немає <html lang="uk">');
  if (!html.includes(`<meta name="proto-module" content="${m}">`)) fail(m, 'немає meta proto-module');
  if (/https?:\/\//i.test(html)) fail(m, 'є http(s)-посилання — прототип має працювати без мережі');
  if (/<script[^>]+src=/i.test(html)) fail(m, 'зовнішній скрипт');
  if (/<link[^>]+rel=["']?stylesheet/i.test(html)) fail(m, 'зовнішній стиль');
  if (/@import|@font-face/i.test(html)) fail(m, 'імпорт стилю чи шрифту');
  if (!html.includes('Прототип · вигадані дані')) fail(m, 'немає позначки «Прототип · вигадані дані»');
  if (!/id="role"/.test(html)) fail(m, 'немає перемикача ролей');
  if (!/id="state"/.test(html)) fail(m, 'немає перемикача стану');
  for (const s of ['normal', 'loading', 'empty', 'error', 'forbidden', 'disabled']) {
    if (!html.includes(`value="${s}"`)) fail(m, `перемикач стану без «${s}»`);
  }
  if (!/<nav class="flow"/.test(html)) fail(m, 'немає смуги флоу');
  const screens = [...html.matchAll(/<section class="screen[^"]*" data-screen="([^"]+)"/g)].map(x => x[1]);
  if (screens.length < 7) fail(m, `екранів ${screens.length}, потрібно 7`);
  if (new Set(screens).size !== screens.length) fail(m, 'повтор data-screen');
  if (!/class="drawer/.test(html)) fail(m, 'немає бічної панелі');
  const scripts = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(x => x[1]);
  if (scripts.length !== 1) fail(m, `вбудованих скриптів ${scripts.length}, потрібен 1`);
  for (const code of scripts) {
    let script;
    try { script = new vm.Script(code, { filename: `${m}.html` }); } catch (e) { fail(m, `синтаксис JS: ${e.message}`); continue; }
    // Димовий прогін першого показу на поблажливій заглушці DOM: ловить невідомі імена й помилки ініціалізації.
    try { script.runInContext(smokeContext()); } catch (e) {
      if (e && (e.name === 'ReferenceError' || e.name === 'SyntaxError')) fail(m, `помилка під час завантаження: ${e.message}`);
    }
  }
  if (m === 'psych-assessments') {
    for (const bad of ['ПІБ', "Ім'я:", 'fullName', 'FullName', 'CandidateFullName', 'консультаці']) {
      if (html.includes(bad)) fail(m, `заборонене в психслужбі: «${bad}»`);
    }
  }
  // Запобіжники виправлень кола 8 (P-801…P-810, prompts/ui-ux/08-prototypes.md).
  const must = {
    'hr-requests': ["hr-events.html?role=hradmin#event/'+r.event", "event:'HE-000131'", 'j6', 'У вас ще немає запитів до HR',
      'За цим фільтром запитів немає', 'Показати ще', 'Керування процесами недоступне', 'BPMS вимкнено', 'canClaimExec', 'role="region"'],
    'hr-events': ['hr-requests.html?role=manager&j6=done#init-panel/HR-00048', 'HE-000131', 'Пакет підготовлено (імітація)',
      "setAttribute('inert'", 'role="region"'],
    'psych-assessments': ['Коментар внесено', '<fieldset', '<legend', 'Висновок змінено — перегляньте нову редакцію', 'role="region"'],
  };
  const mustNot = {
    'hr-requests': [/HE-000123/, /після подання/],
    'hr-events': [/role="tab"/, /(hrbp|cb):\{[^}]*ok:\[[^\]]*'exchange'/],
    'psych-assessments': [/<textarea[^>]*comment/i],
  };
  for (const s of must[m]) if (!html.includes(s)) fail(m, `немає «${s}» (виправлення кола 8)`);
  for (const r of mustNot[m]) if (r.test(html)) fail(m, `є заборонене ${r} (виправлення кола 8)`);
  console.log(`${problems.some(p => p.startsWith(m + ':')) ? 'НЕ ОК' : 'ОК'}  ${m}.html — екранів ${screens.length}: ${screens.join(', ')}`);
}

const index = path.join(dir, 'index.html');
if (!fs.existsSync(index)) fail('index', 'немає змісту index.html');
else {
  const html = fs.readFileSync(index, 'utf8');
  for (const m of modules) if (!html.includes(`href="${m}.html`)) fail('index', `немає посилання на ${m}.html`);
  if (/https?:\/\//i.test(html)) fail('index', 'є http(s)-посилання');
}

if (problems.length) { console.log(problems.join('\n')); process.exit(1); }
console.log('Підсумок: ОК');

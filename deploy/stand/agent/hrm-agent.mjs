#!/usr/bin/env node
// Агент AI-задач HRM для тестового стенду: забирає задачі з черги HRM і виконує кожну окремою сесією `claude -p`
// під обліковим записом власника (правило проєкту: AI лише через хуки/агента, не через API-ключі).
// Контракт: specs/projects/hrm/initiatives/2026-12-recruiting-ats/tdd/recruiting-ai.md, розділ «Контракт для агента».
//
//   HRM_BASE_URL=http://localhost:15080 HRM_AGENT_TOKEN=hrmak_... node deploy/stand/agent/hrm-agent.mjs
//
// Без залежностей (Node 20+). Логує лише id задачі, тип, стан і тривалість — жодних даних задачі.
import { spawn } from 'node:child_process';
import { mkdtempSync, writeFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const BASE = (process.env.HRM_BASE_URL || 'http://localhost:15080').replace(/\/$/, '');
const TOKEN = process.env.HRM_AGENT_TOKEN;
const TYPES = (process.env.HRM_AGENT_TYPES || 'recruiting.shortlist,recruiting.interview-questions,recruiting.resume-parse,recruiting.interview-review').split(',');
const POLL_MS = +(process.env.HRM_AGENT_POLL_MS || 10000);
const PARALLEL = +(process.env.HRM_AGENT_PARALLEL || 2);
const CLAUDE = process.env.CLAUDE_BIN || 'claude';
if (!TOKEN) { console.error('HRM_AGENT_TOKEN не задано'); process.exit(1); }

const PROMPT = 'Ти виконуєш одну AI-задачу HRM. Виклич інструмент get_task, виконай його instructions, прочитай вхід ' +
  'get_task_input і потрібні ресурси get_resource, і поверни рівно один submit_result за resultSchema ' +
  '(model — твій фактичний id моделі). Відповідай українською. Якщо виконати не можеш — report_failure. Нічого іншого не роби.';

const log = (...a) => console.log(new Date().toISOString(), ...a);
const api = async (path, token, body) => {
  const r = await fetch(BASE + path, {
    method: body === undefined ? 'GET' : 'POST',
    headers: { authorization: `Bearer ${token}`, ...(body === undefined ? {} : { 'content-type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await r.text();
  return { status: r.status, json: text ? (() => { try { return JSON.parse(text); } catch { return null; } })() : null };
};

let running = 0;
async function runTask(t) {
  const started = Date.now();
  const dir = mkdtempSync(join(tmpdir(), 'hrm-task-'));
  const cfg = join(dir, 'mcp.json');
  writeFileSync(cfg, JSON.stringify({ mcpServers: { hrm: { type: 'http', url: t.mcpUrl, headers: { Authorization: `Bearer ${t.taskToken}` } } } }), { mode: 0o600 });
  log('task', t.taskId, t.type, 'claimed');
  let lost = false;
  const child = spawn(CLAUDE, ['-p', PROMPT, '--mcp-config', cfg, '--strict-mcp-config', '--allowedTools', 'mcp__hrm__*', '--output-format', 'json'],
    { cwd: dir, stdio: ['ignore', 'ignore', 'ignore'] });
  const lease = setInterval(async () => {
    const r = await api('/agent/v1/task/lease', t.taskToken, {}).catch(() => ({ status: 0 }));
    if (r.status === 401 || r.status === 409) { lost = true; child.kill('SIGTERM'); }
  }, 5 * 60 * 1000);
  const deadline = setTimeout(() => child.kill('SIGTERM'), Math.max(60_000, new Date(t.deadlineAt) - Date.now()));
  const code = await new Promise(res => { child.on('exit', res); child.on('error', () => res(-1)); });
  clearInterval(lease); clearTimeout(deadline);
  let state = 'unknown';
  if (!lost) {
    const s = await api('/agent/v1/task', t.taskToken).catch(() => ({ status: 0 }));
    state = s.json?.status ?? `http ${s.status}`;
    if (s.status === 200 && state !== 'completed')
      await api('/agent/v1/task/failure', t.taskToken, { code: code === 0 ? 'no_result' : 'cli_failed', message: `claude exit ${code}`, retryable: true }).catch(() => {});
  }
  rmSync(dir, { recursive: true, force: true });
  log('task', t.taskId, t.type, lost ? 'lease_lost' : state, `${Math.round((Date.now() - started) / 1000)}s`);
}

async function tick() {
  while (running < PARALLEL) {
    const r = await api('/agent/v1/tasks/claim', TOKEN, { types: TYPES }).catch(e => ({ status: 0, err: e.message }));
    if (r.status === 204) return;
    if (r.status !== 200) { log('claim failed', r.status, r.err || ''); return; }
    running++;
    runTask(r.json).catch(e => log('task error', r.json?.taskId, e.message)).finally(() => { running--; });
  }
}

log(`HRM agent: ${BASE}, types ${TYPES.join(', ')}, poll ${POLL_MS / 1000}s, parallel ${PARALLEL}`);
// Перевірка входу в Claude до першої задачі: інакше кожна задача марно витрачає спробу (напр. «OAuth session expired»).
const ready = await new Promise(res => {
  const p = spawn(CLAUDE, ['-p', 'Відповідай одним словом: ok', '--output-format', 'json'], { stdio: ['ignore', 'pipe', 'pipe'] });
  let out = ''; p.stdout.on('data', d => { out += d; });
  p.on('error', () => res(false));
  p.on('close', code => { try { res(code === 0 && !JSON.parse(out).is_error); } catch { res(false); } });
});
if (!ready) { log('claude не готовий (немає входу?): виконайте `claude` → /login і перезапустіть агента'); process.exit(2); }
await tick();
setInterval(() => tick().catch(e => log('tick error', e.message)), POLL_MS);

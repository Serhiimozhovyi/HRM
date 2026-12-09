// Генерує клієнти з OpenAPI бекенду: projects/api (з hrm.json, API працівників) і projects/portal-api (з public.json,
// кандидатський API Hrm.Public). Без файлу бекенду — з плейсхолдера (лише для api).
import { existsSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
mkdirSync(resolve(root, 'tmp'), { recursive: true });

const targets = [
  { name: 'api', real: '../backend/openapi/hrm.json', placeholder: 'projects/api/openapi.placeholder.json', output: 'projects/api/src/lib/generated' },
  { name: 'portal-api', real: '../backend/openapi/public.json', placeholder: null, output: 'projects/portal-api/src/lib/generated' },
];

let failed = false;
for (const t of targets) {
  const real = resolve(root, t.real);
  const placeholder = t.placeholder ? resolve(root, t.placeholder) : null;
  const input = existsSync(real) ? real : placeholder;
  if (!input) {
    console.error(`[generate:api] ${t.name}: немає ${real}`);
    failed = true;
    continue;
  }
  console.log(`[generate:api] ${t.name} input: ${input}${input === placeholder ? ' (PLACEHOLDER)' : ''}`);
  const config = {
    $schema: 'node_modules/ng-openapi-gen/ng-openapi-gen-schema.json',
    input,
    output: resolve(root, t.output),
    indexFile: true,
    ignoreUnusedModels: false,
    enumStyle: 'upper',
    services: true,
    promises: false,
  };
  const cfgPath = resolve(root, `tmp/ng-openapi-gen.${t.name}.json`);
  writeFileSync(cfgPath, JSON.stringify(config, null, 2));
  const r = spawnSync('npx', ['ng-openapi-gen', '-c', cfgPath], { cwd: root, stdio: 'inherit', shell: process.platform === 'win32' });
  if (r.status !== 0) failed = true;
}
process.exit(failed ? 1 : 0);

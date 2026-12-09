// Генерує клієнт projects/api з OpenAPI бекенду; без нього — з плейсхолдера.
import { existsSync, mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const real = resolve(root, '../backend/openapi/hrm.json');
const placeholder = resolve(root, 'projects/api/openapi.placeholder.json');
const input = existsSync(real) ? real : placeholder;
console.log(`[generate:api] input: ${input}${input === placeholder ? ' (PLACEHOLDER)' : ''}`);

const config = {
  $schema: 'node_modules/ng-openapi-gen/ng-openapi-gen-schema.json',
  input,
  output: resolve(root, 'projects/api/src/lib/generated'),
  indexFile: true,
  ignoreUnusedModels: false,
  enumStyle: 'upper',
  services: true,
  promises: false,
};
mkdirSync(resolve(root, 'tmp'), { recursive: true });
const cfgPath = resolve(root, 'tmp/ng-openapi-gen.json');
writeFileSync(cfgPath, JSON.stringify(config, null, 2));
const r = spawnSync('npx', ['ng-openapi-gen', '-c', cfgPath], { cwd: root, stdio: 'inherit', shell: process.platform === 'win32' });
process.exit(r.status ?? 1);

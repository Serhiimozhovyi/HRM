import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { TranslocoService } from '@jsverse/transloco';
import { SettingDto, SettingsService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { SettingsValues } from './settings-values';

const s = (key: string, title: string, over: Partial<SettingDto> = {}): SettingDto => ({
  key, title, module: 'Reports', type: 'int', value: '5', default: '5', isDefault: true, min: 1, max: 10, version: 1, editable: true, ...over,
});
const base = [
  s('a.days', 'Алерти: строк реакції'), s('b.time', 'Звільнення: час', { type: 'time', value: '18:00', default: '18:00', min: null, max: null }),
  s('c.flag', 'Звільнення: коментар', { type: 'bool', value: 'true', default: 'true', min: null, max: null }), s('d.lock', 'Найм: максимум', { editable: false }),
];
const problem = (status: number, body: object) => throwError(() => new HttpErrorResponse({ status, error: body }));

describe('Налаштування', () => {
  const api = { listSettings: vi.fn(), applySettingsBatch: vi.fn() };
  beforeEach(() => { api.listSettings.mockReset().mockReturnValue(of({ settings: base, toggles: [] })); api.applySettingsBatch.mockReset(); });

  async function mount(perms = ['settings.toggle.read', 'settings.setting.write']) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: SettingsService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const f = TestBed.createComponent(SettingsValues);
    await f.whenStable();
    const el = f.nativeElement as HTMLElement;
    const $ = (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`);
    const field = (key: string) => $(`setting-${key}`)!.querySelector<HTMLInputElement>('input, select')!;
    return {
      el, $, field, click: async (t: string) => { $(t)!.click(); await f.whenStable(); },
      type: async (i: HTMLInputElement, v: string) => { i.value = v; i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input')); i.dispatchEvent(new Event('blur')); await f.whenStable(); },
    };
  }

  it('групи за темами, пошук; недоступне — лише перегляд з поясненням', async () => {
    const { el, $, type } = await mount();
    expect(Array.from(el.querySelectorAll('h2')).map((h) => h.textContent)).toEqual(['Алерти', 'Звільнення', 'Найм']);
    expect($('setting-d.lock')!.querySelector('input')).toBeNull();
    expect($('setting-d.lock')!.textContent).toContain('системний адміністратор');
    await type($('settings-search') as HTMLInputElement, 'коментар');
    expect(el.querySelectorAll('.item').length).toBe(1);
    await type($('settings-search') as HTMLInputElement, 'немає такого');
    expect($('settings-empty')).not.toBeNull();
  });

  it('одне збереження: лише змінене, з версіями; повернене до збереженого — не зміна; повтор з тим самим ключем', async () => {
    api.applySettingsBatch.mockReturnValueOnce(problem(500, {})).mockReturnValue(of({ changed: 2, settings: [], toggles: [] }));
    const { $, field, type, click } = await mount();
    expect($('settings-save')).toBeNull();
    await type(field('a.days'), '7');
    await type(field('a.days'), '5');
    expect($('settings-save')).toBeNull();
    await type(field('a.days'), '7');
    await type(field('c.flag'), 'false');
    await type(field('b.time'), '19:30');
    await click('settings-save');
    await click('settings-save');
    const [a, b] = api.applySettingsBatch.mock.calls.map((c) => c[0]);
    expect(a.body).toEqual({ toggles: null, settings: [{ key: 'a.days', value: '7', version: 1 }, { key: 'b.time', value: '19:30', version: 1 }, { key: 'c.flag', value: 'false', version: 1 }] });
    expect(a['Idempotency-Key']).toBeTruthy();
    expect(b['Idempotency-Key']).toBe(a['Idempotency-Key']);
    expect($('settings-save')).toBeNull();
    expect(api.listSettings).toHaveBeenCalledTimes(2);
  });

  it('помилки сервера — біля полів, введене лишається; коди дозволів не показуємо', async () => {
    api.applySettingsBatch.mockReturnValue(problem(422, { code: 'settings_batch_invalid', errors: [{ kind: 'setting', key: 'a.days', code: 'setting_above_max', message: 'Не більше 10.' }, { kind: 'setting', key: 'c.flag', code: 'setting_not_editable', message: 'дозвіл settings.toggle.write' }] }));
    const { el, field, type, click } = await mount();
    await type(field('a.days'), '99');
    await type(field('c.flag'), 'false');
    await click('settings-save');
    expect(field('a.days').value).toBe('99');
    expect(el.textContent).toContain('Не більше 10.');
    expect(el.textContent).not.toContain('settings.toggle.write');
  });

  it('конфлікт версій: перечитує, лишає введене, показує чуже значення; наступне збереження — з новою версією', async () => {
    api.applySettingsBatch.mockReturnValueOnce(problem(409, { code: 'settings_version_conflict' })).mockReturnValue(of({ changed: 1, settings: [], toggles: [] }));
    const { $, field, type, click } = await mount();
    await type(field('a.days'), '7');
    api.listSettings.mockReturnValue(of({ settings: [{ ...base[0], value: '9', version: 2 }, ...base.slice(1)], toggles: [] }));
    await click('settings-save');
    expect(field('a.days').value).toBe('7');
    expect($('setting-conflict')!.textContent).toContain('9');
    expect(api.applySettingsBatch).toHaveBeenCalledTimes(1);
    await click('settings-save');
    expect(api.applySettingsBatch.mock.calls[1][0].body.settings).toEqual([{ key: 'a.days', value: '7', version: 2 }]);
  });

  it('збереження вимкнено — кажемо прямо', async () => {
    api.applySettingsBatch.mockReturnValue(problem(404, { code: 'feature_disabled' }));
    const { $, field, type, click } = await mount();
    await type(field('a.days'), '7');
    await click('settings-save');
    expect($('settings-save-error')!.textContent).toContain('вимкнено');
  });
});

import { HttpErrorResponse } from '@angular/common/http';
import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { TranslocoService } from '@jsverse/transloco';
import { CompensationService, ReportsService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { SalaryRangesPage } from './salary-ranges-page';

// Лише вигадані дані.
const READ = 'comp.salary.read', IMPORT = 'comp.import', STATS = 'comp.salary.stats';
const problem = (status: number, code: string, more: object = {}) => throwError(() => new HttpErrorResponse({ status, error: { code, title: `Сервер: ${code}`, ...more } }));
const range = { id: 'r1', source: '1c', positionId: 'p1', positionName: 'Агроном', grade: null, enterpriseId: 'e1', enterpriseName: 'Тестове', validFrom: '2026-01-01', min: 20000, mid: null, max: 30000 };
const report = (over: object = {}) => ({ importId: 'i1', source: '1c', adapter: 'file', dryRun: true, applied: 'dryRun' in over, inserted: 5, replaced: 4, rejected: 0, lost: 0, errors: [], ...over });

describe('Вилки окладів', () => {
  const api = { listSalaryRanges: vi.fn(), importSalaryRanges: vi.fn(), listSalaryRangeImports: vi.fn(), getSalaryRangeImportTemplate: vi.fn(), getSalaryStats: vi.fn() };
  const reports = { listHrMetricDimensionValues: vi.fn() };
  beforeEach(() => {
    for (const f of [...Object.values(api), ...Object.values(reports)]) f.mockReset();
    api.listSalaryRanges.mockReturnValue(of({ items: [range], nextCursor: null }));
    api.listSalaryRangeImports.mockReturnValue(of({ items: [], nextCursor: null }));
    reports.listHrMetricDimensionValues.mockReturnValue(of([]));
  });

  async function mount(perms: string[], query = '') {
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: 'r', component: SalaryRangesPage as Type<unknown> }]), provideTestI18n(), provideFakeAuth(perms),
      { provide: CompensationService, useValue: api }, { provide: ReportsService, useValue: reports },
    ] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl(`/r${query}`);
    const stable = async () => { for (let i = 0; i < 2; i++) { await new Promise((r) => setTimeout(r)); await h.fixture.whenStable(); } };
    await stable();
    const el = h.fixture.nativeElement as HTMLElement;
    const $ = (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`);
    return {
      el, $, click: async (t: string) => { $(t)!.click(); await stable(); },
      select: async (t: string, v: string) => { const s = $(t) as HTMLSelectElement; s.value = v; s.dispatchEvent(new Event('change')); await stable(); },
      file: async () => {
        const i = $('ranges-file') as HTMLInputElement;
        const f = new File(['{}'], 'test.json');
        Object.defineProperty(i, 'files', { value: { item: () => f }, configurable: true });
        i.dispatchEvent(new Event('change'));
        await stable();
        return f;
      },
    };
  }
  const disabled = (e: HTMLElement | null) => (e as HTMLButtonElement).disabled;

  it('кожна вкладка — лише за своїм дозволом, чужих запитів немає', async () => {
    const { el, $ } = await mount([IMPORT], '?tab=list');
    expect($('ranges-file')).not.toBeNull();
    expect(el.querySelectorAll('[role="tab"]').length).toBe(0);
    expect(api.listSalaryRanges).not.toHaveBeenCalled();
    expect(api.getSalaryStats).not.toHaveBeenCalled();
  });

  it('перелік: суми, фільтр за посадою; вимкнений розділ пояснено', async () => {
    const { el, select } = await mount([READ]);
    expect(el.textContent).toMatch(/20\s000 ₴/);
    await select('picker-position', 'p1');
    expect(api.listSalaryRanges.mock.lastCall![0]).toEqual({ positionId: 'p1' });
    TestBed.resetTestingModule();
    api.listSalaryRanges.mockReturnValue(problem(404, 'feature_disabled'));
    expect((await mount([READ])).$('ranges-off')).not.toBeNull();
  });

  it('завантаження: файл з помилкою рядка застосувати не можна; без помилок — запис того самого файлу після перевірки', async () => {
    api.importSalaryRanges.mockReturnValueOnce(of(report({ rejected: 1, errors: [{ row: 3, extRef: 'T-1', code: 'range_order' }] }))).mockReturnValueOnce(of(report())).mockReturnValue(of(report({ dryRun: false })));
    const { $, click, file } = await mount([IMPORT]);
    await click('ranges-check');
    expect(api.importSalaryRanges).not.toHaveBeenCalled();
    const f = await file();
    expect(disabled($('ranges-apply'))).toBe(true);
    await click('ranges-check');
    expect(api.importSalaryRanges.mock.calls[0][0]).toEqual({ body: { file: f }, dryRun: true });
    expect($('ranges-row-error')!.textContent).toContain('зростати');
    expect($('ranges-fix-note')).not.toBeNull();
    expect(disabled($('ranges-apply'))).toBe(true);
    await click('ranges-check');
    await click('ranges-apply');
    expect(api.importSalaryRanges.mock.calls[2][0]).toEqual({ body: { file: f } });
    expect(disabled($('ranges-apply'))).toBe(true);
    expect(api.listSalaryRangeImports).toHaveBeenCalledTimes(4);
  });

  it('файл без жодного придатного рядка застосувати не можна', async () => {
    api.importSalaryRanges.mockReturnValue(of(report({ inserted: 0, rejected: 2, lost: 4 })));
    const { $, click, file } = await mount([IMPORT]);
    await file();
    await click('ranges-check');
    expect(disabled($('ranges-apply'))).toBe(true);
  });

  it('велика заміна — лише після позначки підтвердження', async () => {
    api.importSalaryRanges.mockReturnValueOnce(of(report())).mockReturnValueOnce(problem(409, 'confirmation_required', { lost: 3, existing: 4 })).mockReturnValue(of(report({ dryRun: false })));
    const { $, click, file } = await mount([IMPORT]);
    await file();
    await click('ranges-check');
    await click('ranges-apply');
    expect($('ranges-confirm')!.textContent).toContain('3 з 4');
    expect(disabled($('ranges-apply'))).toBe(true);
    await click('ranges-confirm-check');
    await click('ranges-apply');
    expect(api.importSalaryRanges.mock.lastCall![0]).toEqual(expect.objectContaining({ confirmDeletes: true }));
  });

  it('історія: перевірка без вигаданих нулів, помилки рядків — на кнопку', async () => {
    api.listSalaryRangeImports.mockReturnValue(of({ nextCursor: null, items: [{ id: 'h1', adapter: 'file', source: '1c', startedAt: '2026-12-20T08:00:00Z', finishedAt: '2026-12-20T08:00:01Z', byUserId: null,
      dryRun: true, applied: false, inserted: 0, replaced: 0, rejected: 1, errors: [{ row: 7, extRef: 'T-2', code: 'duplicate' }] }] }));
    const { $, click } = await mount([IMPORT]);
    expect($('ranges-history-row')!.children[2].textContent).toBe('—');
    await click('ranges-history-errors');
    expect($('ranges-history-list')!.textContent).toMatch(/Рядок 7.*вже є/);
  });

  it('статистика: лише на «Показати»; мала група — «приховано», а не нуль; новий вибір прибирає старі числа', async () => {
    reports.listHrMetricDimensionValues.mockReturnValue(of([{ key: 'e1', kind: 'enterprise', label: 'Тестове', depth: null, parentKey: null }]));
    api.getSalaryStats.mockReturnValue(of({ month: '2026-12', cut: 'position', enterpriseId: 'e1', positionId: null, minGroup: 5, cells: [
      { key: 'p1', label: 'Агроном', suppressed: false, n: 8, mean: 25000, median: 24000, min: 20000, max: 30000, belowRange: 0 },
      { key: 'p2', label: 'Технік', suppressed: true, n: null, mean: null, median: null, min: null, max: null, belowRange: null }] }));
    const { el, $, click, select } = await mount([STATS, 'reports.metrics.read'], '?tab=stats&enterpriseId=e1');
    expect(api.getSalaryStats).not.toHaveBeenCalled();
    expect(api.listSalaryRanges).not.toHaveBeenCalled();
    await click('stats-show');
    expect(api.getSalaryStats.mock.calls[0][0]).toEqual(expect.objectContaining({ cut: 'position', enterpriseId: 'e1' }));
    expect(api.getSalaryStats.mock.calls[0][0]).not.toHaveProperty('positionId');
    const [shown, hidden] = Array.from(el.querySelectorAll('tbody tr')).map((r) => r.textContent!);
    expect(shown).not.toContain('приховано');
    expect(hidden.match(/приховано/g)?.length).toBe(6);
    expect(hidden).not.toContain('0');
    await select('stats-cut', 'enterprise');
    expect(el.querySelector('tbody')).toBeNull();
    expect(disabled($('stats-show'))).toBe(true);
    expect(TestBed.inject(Router).url).toContain('cut=enterprise');
  });

  it('журнал доступу не працює — пояснюємо, чисел немає', async () => {
    api.getSalaryStats.mockReturnValue(problem(503, 'access_log_unavailable'));
    const { $, click } = await mount([STATS], '?enterpriseId=e1');
    await click('stats-show');
    expect($('stats-error')!.textContent).toContain('журнал доступу');
  });
});

import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { MilitaryImportReport, MilitaryService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MilitaryImport } from './military-import';

const report = (over: Partial<MilitaryImportReport> = {}): MilitaryImportReport => ({
  adapter: 'file', confirmationRequired: false, created: 5, detailsChanged: 0, dryRun: true, errors: [], importId: 'i1', rejected: 0, removed: 0, restored: 0, source: 'file:org',
  tasksOpened: 2, unchanged: 0, updated: 1, ...over,
});

describe('MilitaryImport', () => {
  function setup(imp: ReturnType<typeof vi.fn>) {
    const api = {
      importMilitary: imp,
      listMilitaryImports: vi.fn(() => of({ items: [{
        id: 'h1', adapter: 'file', source: 'file:org', startedAt: '2026-12-10T08:00:00Z', finishedAt: null, byUserId: 'u1', byName: 'Військовий Тест', dryRun: false,
        created: 5, updated: 1, removed: 0, rejected: 0, errors: [],
      }] })),
    };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.military.import']), { provide: MilitaryService, useValue: api }],
    });
    const fixture = TestBed.createComponent(MilitaryImport);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }

  function pickFile(el: HTMLElement, name = 'military.xlsx'): File {
    const input = el.querySelector('[data-test="military-file"]') as HTMLInputElement;
    const file = new File(['x'], name);
    Object.defineProperty(input, 'files', { value: { item: () => file }, configurable: true });
    input.dispatchEvent(new Event('change'));
    return file;
  }

  it('без файлу показує помилку поля й не викликає сервер', async () => {
    const imp = vi.fn();
    const { fixture, el } = setup(imp);
    await fixture.whenStable();
    (el.querySelector('[data-test="military-check"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(imp).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Оберіть файл .xlsx або .json');
    expect(el.querySelector('[data-test="military-history"]')?.textContent).toContain('Військовий Тест');
    expect((el.querySelector('[data-test="military-sample"]') as HTMLAnchorElement).getAttribute('href')).toBe('samples/military.xlsx');
  });

  it('пробний запуск (dryRun) → звіт без змін → «Застосувати» зберігає й оновлює журнал', async () => {
    const imp = vi.fn((p: { dryRun?: boolean }) => of(p.dryRun ? report() : report({ dryRun: false })));
    const { fixture, api, el } = setup(imp);
    const toast = TestBed.inject(UiToastService);
    const success = vi.spyOn(toast, 'success');
    await fixture.whenStable();
    const file = pickFile(el);
    const apply = el.querySelector('[data-test="military-apply"]') as HTMLButtonElement;
    expect(apply.disabled).toBe(true);
    (el.querySelector('[data-test="military-check"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(imp).toHaveBeenLastCalledWith({ body: { file }, dryRun: true }, expect.anything());
    expect(el.querySelector('[data-test="military-dry-note"]')).not.toBeNull();
    expect(el.querySelector('[data-test="military-check-report"] [data-test="cnt-created"]')?.textContent).toBe('5');
    expect(el.querySelector('[data-test="military-check-report"] [data-test="cnt-tasks"]')?.textContent).toBe('2');
    expect(apply.disabled).toBe(false);
    apply.click();
    await fixture.whenStable();
    expect(imp).toHaveBeenLastCalledWith({ body: { file } }, expect.anything());
    expect(el.querySelector('[data-test="military-report"]')).not.toBeNull();
    expect(el.querySelector('[data-test="military-check-report"]')).toBeNull();
    expect(success).toHaveBeenCalled();
    expect(api.listMilitaryImports).toHaveBeenCalledTimes(2);
  });

  it('масове зняття: перевірка вимагає підтвердження, без нього «Застосувати» заблоковано, з ним іде confirmDeletes', async () => {
    const imp = vi.fn((p: { dryRun?: boolean }) => of(p.dryRun ? report({ confirmationRequired: true, removed: 60 }) : report({ dryRun: false, removed: 60 })));
    const { fixture, el } = setup(imp);
    await fixture.whenStable();
    const file = pickFile(el);
    (el.querySelector('[data-test="military-check"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="military-confirm-text"]')?.textContent).toContain('60');
    const apply = el.querySelector('[data-test="military-apply"]') as HTMLButtonElement;
    expect(apply.disabled).toBe(true);
    const check = el.querySelector('[data-test="military-confirm-check"]') as HTMLInputElement;
    check.checked = true;
    check.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(apply.disabled).toBe(false);
    apply.click();
    await fixture.whenStable();
    expect(imp).toHaveBeenLastCalledWith({ body: { file }, confirmDeletes: true }, expect.anything());
    expect(el.querySelector('[data-test="military-confirm"]')).toBeNull();
  });

  it('409 зі звітом при застосуванні: показує крок підтвердження, а не загальну помилку', async () => {
    const conflict = new HttpErrorResponse({ status: 409, error: report({ confirmationRequired: true, removed: 70, dryRun: false }) });
    const imp = vi.fn((p: { dryRun?: boolean }) => (p.dryRun ? of(report()) : throwError(() => conflict)));
    const { fixture, el } = setup(imp);
    const toast = TestBed.inject(UiToastService);
    const error = vi.spyOn(toast, 'error');
    await fixture.whenStable();
    pickFile(el);
    (el.querySelector('[data-test="military-check"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (el.querySelector('[data-test="military-apply"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(el.querySelector('[data-test="military-confirm"]')).not.toBeNull();
    expect(el.querySelector('[data-test="military-confirm-text"]')?.textContent).toContain('70');
    expect(error).not.toHaveBeenCalled();
  });

  it('відхилені рядки показуються за кодом причини без значень полів', async () => {
    const imp = vi.fn(() => of(report({ rejected: 1, errors: [{ row: 4, extRef: 'M-004', code: 'reserved_until_required' }] })));
    const { fixture, el } = setup(imp);
    await fixture.whenStable();
    pickFile(el);
    (el.querySelector('[data-test="military-check"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const row = el.querySelector('[data-test="military-error"]') as HTMLElement;
    expect(row.textContent).toContain('M-004');
    expect(row.textContent).toContain('Для броні потрібна дата закінчення');
  });
});

import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { OvertimeImport } from './overtime-import';

describe('OvertimeImport', () => {
  const report = { importId: 'i', dryRun: true, applied: false, periods: ['2026-11'], rows: 1, people: 1, existing: 0, lost: 0, rejected: 1, errors: [{ row: 3, extRef: 'E9', code: 'person_not_found' }] };

  async function setup(api: Record<string, unknown> = {}) {
    const mocks = { importOvertime: vi.fn(() => of(report)), listOvertimeImports: vi.fn(() => of([])), getOvertimeTemplate: vi.fn(), ...api };
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['org.import']), { provide: OrgService, useValue: mocks }] });
    const fixture = TestBed.createComponent(OvertimeImport);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    return { fixture, mocks, q: <T extends HTMLElement>(t: string) => el.querySelector<T>(`[data-test="${t}"]`) };
  }

  it('файл з помилкою показує рядок і код словами, застосувати не можна', async () => {
    const { fixture, mocks, q } = await setup();
    const file = new File(['x'], 't.xlsx');
    const input = q<HTMLInputElement>('import-file')!;
    Object.defineProperty(input, 'files', { value: { item: () => file } });
    input.dispatchEvent(new Event('change'));
    q('import-check')!.click();
    await fixture.whenStable();
    expect(mocks.importOvertime).toHaveBeenCalledWith({ body: { file }, dryRun: true }, expect.anything());
    expect(q('import-row-error')!.textContent).toContain('Працівника з таким кодом немає у вашій області');
    expect(q('import-report')!.textContent).toContain('11.2026');
    expect(q<HTMLButtonElement>('import-apply')!.disabled).toBe(true);
  });

  it('вимкнена функція сказана прямо', async () => {
    const { q } = await setup({ listOvertimeImports: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } }))) });
    expect(q('import-off')).not.toBeNull();
    expect(q('import-file')).toBeNull();
  });
});

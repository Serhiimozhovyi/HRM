import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { TranslocoService } from '@jsverse/transloco';
import { ReportsService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideTestI18n } from '../../../testing/test-providers';
import { MilitaryQuotas } from './military-quotas';

describe('MilitaryQuotas', () => {
  const api = { listMilitaryQuotas: vi.fn(), setMilitaryQuota: vi.fn() };
  async function mount(list = of({ commonPercent: 50, items: [{ enterpriseId: 'e1', enterpriseName: 'Вигадане агро', percent: null }, { enterpriseId: 'e2', enterpriseName: 'Вигаданий тік', percent: 75 }] }) as unknown) {
    api.listMilitaryQuotas.mockReset().mockReturnValue(list);
    api.setMilitaryQuota.mockReset().mockImplementation((p: { enterpriseId: string; body: { percent: number | null } }) => of({ enterpriseId: p.enterpriseId, enterpriseName: 'Вигадане агро', percent: p.body.percent }));
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: ReportsService, useValue: api }] });
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    const f = TestBed.createComponent(MilitaryQuotas);
    await f.whenStable();
    const el = f.nativeElement as HTMLElement;
    const row = (i: number) => el.querySelectorAll('[data-test="quota-row"]')[i];
    return { el, row, save: async (i: number, v: string) => {
      const input = row(i).querySelector('input')!;
      input.value = v; input.dispatchEvent(new Event('input')); await f.whenStable();
      (row(i).querySelector('[data-test="quota-save"]') as HTMLButtonElement).click(); await f.whenStable();
    } };
  }

  it('порожнє — діє спільна; своя зберігається, очищення повертає спільну', async () => {
    const { row, save } = await mount();
    expect(row(0).textContent).toContain('діє спільна');
    await save(0, '60');
    expect(api.setMilitaryQuota.mock.calls[0][0]).toEqual({ enterpriseId: 'e1', body: { percent: 60 } });
    expect(row(0).textContent).toContain('своя квота');
    await save(1, '');
    expect(api.setMilitaryQuota.mock.calls[1][0]).toEqual({ enterpriseId: 'e2', body: { percent: null } });
  });

  it('поза межами 1…100 не надсилаємо; вимкнений тогл — пояснення', async () => {
    const { el, save } = await mount();
    await save(0, '101');
    expect(api.setMilitaryQuota).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="quota-error"]')).not.toBeNull();
    TestBed.resetTestingModule();
    const off = await mount(throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } })));
    expect(off.el.querySelector('[data-test="quotas-failure"]')?.textContent).toContain('вимкнено');
  });
});

import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { OffboardingService, OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { exitReference } from '../../../../testing/offboarding-fixtures';
import { ExitAnalytics } from './exit-analytics';

const dto = (over: Record<string, unknown> = {}) => ({
  period: 'quarter', from: '2026-10-01', to: '2027-01-01', minGroup: 5, suppressed: false, total: 12,
  byCategory: { voluntary: { value: 9, suppressed: false }, involuntary: { value: null, suppressed: true } },
  byReason: { salary: { value: 6, suppressed: false }, career_growth: { value: null, suppressed: true } },
  interviews: { value: 8, suppressed: false },
  scores: [{ key: 'pay', text: 'Оплата праці', average: 3.4, suppressed: false }, { key: 'growth', text: 'Розвиток і кар’єра', average: null, suppressed: true }], ...over,
});

describe('ExitAnalytics', () => {
  async function setup(get: ReturnType<typeof vi.fn>, perms = ['offboarding.analytics.read', 'offboarding.case.read', 'org.department.read'], query: Record<string, string> = {}) {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        ...(Object.keys(query).length ? [{ provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(query) } } }] : []),
        { provide: OffboardingService, useValue: { getExitAnalytics: get, getExitReference: () => of(exitReference()) } },
        { provide: OrgService, useValue: { listDepartments: () => of([{ id: 'd1', name: 'Комерційний департамент' }]) } }],
    });
    const fixture = TestBed.createComponent(ExitAnalytics);
    await fixture.whenStable();
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('агрегати з прихованими клітинками «< 5»; назви причин з довідника; період без виключної межі', async () => {
    const get = vi.fn(() => of(dto()));
    const { el } = await setup(get);
    expect(get).toHaveBeenCalledWith(expect.objectContaining({ period: 'quarter', departmentId: undefined }));
    expect(el.querySelector('[data-test="tile-total"]')?.textContent).toContain('12');
    expect(el.querySelector('[data-test="analytics-range"]')?.textContent).toContain('01.10.2026 – 31.12.2026');
    expect(el.querySelector('[data-test="cat-voluntary"]')?.textContent).toContain('9');
    expect(el.querySelector('[data-test="cat-involuntary"]')?.textContent).toContain('< 5');
    expect(el.querySelector('[data-test="reason-salary"]')?.textContent).toContain('Оплата праці');
    expect(el.querySelector('[data-test="reason-career_growth"]')?.textContent).toContain('< 5');
    expect(el.querySelector('[data-test="score-pay"]')?.textContent).toContain('3.4');
    expect(el.querySelector('[data-test="score-growth"]')?.textContent).toContain('< 5');
    expect(el.textContent).not.toContain('null');
  });

  it('без права на причини (byReason = null) таблиці причин немає', async () => {
    const { el } = await setup(vi.fn(() => of(dto({ byReason: null }))));
    expect(el.querySelector('[data-test="by-reason"]')).toBeNull();
    expect(el.querySelector('[data-test="by-category"]')).not.toBeNull();
  });

  it('період цілком приховано (малі групи): пояснення замість таблиць; порожній період — порожній стан', async () => {
    const hidden = await setup(vi.fn(() => of(dto({ suppressed: true, total: null, byCategory: null, byReason: null, interviews: null, scores: null }))));
    expect(hidden.el.querySelector('[data-test="analytics-suppressed"]')?.textContent).toContain('менше 5');
    expect(hidden.el.querySelector('[data-test="by-category"]')).toBeNull();
    TestBed.resetTestingModule();
    const empty = await setup(vi.fn(() => of(dto({ total: null, byCategory: null, byReason: null, interviews: null, scores: null }))));
    expect(empty.el.querySelector('[data-test="analytics-empty"]')).not.toBeNull();
  });

  it('фільтри період / дата / підрозділ перезапитують; вимкнений тогл (404) — повідомлення', async () => {
    const get = vi.fn(() => of(dto()));
    const { fixture, el } = await setup(get);
    const p = el.querySelector('[data-test="analytics-period"]') as HTMLSelectElement;
    p.value = 'year'; p.dispatchEvent(new Event('change'));
    const d = el.querySelector('[data-test="analytics-department"]') as HTMLSelectElement;
    d.value = 'd1'; d.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(get).toHaveBeenLastCalledWith(expect.objectContaining({ period: 'year', departmentId: 'd1' }));
    TestBed.resetTestingModule();
    const off = await setup(vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))));
    expect(off.el.querySelector('[data-test="analytics-off"]')).not.toBeNull();
  });
  it('F-102/2: підрозділ і період з адреси відновлюються й передаються в API', async () => {
    const get = vi.fn(() => of(dto()));
    const { el } = await setup(get, undefined, { departmentId: 'd1', period: 'year', from: '2026-03-15' });
    expect(get).toHaveBeenCalledWith({ period: 'year', from: '2026-03-15', departmentId: 'd1' });
    expect(el.querySelector<HTMLSelectElement>('[data-test="analytics-period"]')!.value).toBe('year');
    expect(el.querySelector<HTMLSelectElement>('[data-test="analytics-department"]')!.value).toBe('d1');
  });

  it('F-102/3: чужий підрозділ (404) — жодних чисел, окремий стан замість «розділ вимкнено»', async () => {
    const get = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    const { el } = await setup(get, undefined, { departmentId: 'foreign' });
    expect(el.querySelector('[data-test="analytics-denied"]')).not.toBeNull();
    expect(el.querySelector('[data-test="analytics-off"]')).toBeNull();
    expect(el.querySelector('[data-test="tile-total"]')).toBeNull();
  });
});

import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { OffboardingService, OrgService } from 'api';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { exitListItem, exitReference } from '../../../../testing/offboarding-fixtures';
import { ExitList } from './exit-list';

describe('ExitList', () => {
  function setup(list: ReturnType<typeof vi.fn>, perms = ['offboarding.case.read', 'offboarding.case.manage', 'offboarding.analytics.read', 'onboarding.template.read'], query: Record<string, string> = {}) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        ...(Object.keys(query).length ? [{ provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(query) } } }] : []),
        { provide: OffboardingService, useValue: { listExitCases: list, getExitReference: () => of(exitReference()) } },
        { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      ],
    });
    return TestBed.createComponent(ExitList);
  }

  it('показує справи: останній день, категорію, статус, прогрес, позначки; кнопки за дозволами', async () => {
    const list = vi.fn(() => of({ items: [exitListItem({ overdue: true, orgDateDiffers: true }), exitListItem({ id: 'e2', status: 'separated', managerMissing: true, reasonCategory: null })], nextCursor: 'k' }));
    const fixture = setup(list);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.textContent).toContain('30.12.2026');
    expect(el.textContent).toContain('За власним бажанням');
    expect(el.textContent).toContain('До останнього дня');
    expect(el.textContent).toContain('Звільнено');
    expect(el.textContent).toContain('1 / 4');
    expect(el.textContent).toContain('прострочено');
    expect(el.querySelector('[data-test="row-org-differs"]')).not.toBeNull();
    expect(el.querySelectorAll('[data-test="row-manager-missing"]').length).toBe(1);
    expect(el.querySelector('[data-test="case-new"]')).not.toBeNull();
    expect(el.querySelector('[data-test="to-analytics"]')).not.toBeNull();
    expect(el.querySelector('[data-test="to-templates"]')).not.toBeNull();
    expect(el.querySelector('.more-btn')).not.toBeNull();
  });

  it('керівник без права керування: ні «Нова справа», ні аналітики, ні шаблонів; фільтри перезавантажують з першої сторінки', async () => {
    const list = vi.fn(() => of({ items: [exitListItem()], nextCursor: null }));
    const fixture = setup(list, ['offboarding.case.read']);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('[data-test="case-new"]')).toBeNull();
    expect(el.querySelector('[data-test="to-analytics"]')).toBeNull();
    expect(el.querySelector('[data-test="to-templates"]')).toBeNull();

    const select = el.querySelector('[data-test="filter-status"]') as HTMLSelectElement;
    select.value = 'separated';
    select.dispatchEvent(new Event('change'));
    const from = el.querySelector('[data-test="filter-from"] input') as HTMLInputElement;
    from.value = '2026-12-01';
    from.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ status: 'separated', from: '2026-12-01', cursor: undefined }));
  });

  it('процес вимкнено (404 на довіднику): повідомлення «Розділ вимкнено»', async () => {
    const list = vi.fn(() => of({ items: [], nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(['offboarding.case.read']),
        { provide: OffboardingService, useValue: { listExitCases: list, getExitReference: () => throwError(() => new HttpErrorResponse({ status: 404 })) } },
        { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      ],
    });
    const fixture = TestBed.createComponent(ExitList);
    await fixture.whenStable();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Розділ вимкнено');
    expect(el.querySelector('ui-data-table')).toBeNull();
  });
  it('F-203/2: перехід із віджета — період з адреси (from/to) потрапляє у фільтр і запит', async () => {
    const list = vi.fn(() => of({ items: [], nextCursor: null }));
    const fixture = setup(list, undefined, { from: '2026-12-07', to: '2026-12-13' });
    await fixture.whenStable();
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ from: '2026-12-07', to: '2026-12-13' }));
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector<HTMLInputElement>('[data-test="filter-from"] input')!.value).toBe('07.12.2026');
    expect(el.querySelector<HTMLInputElement>('[data-test="filter-to"] input')!.value).toBe('13.12.2026');
  });
});

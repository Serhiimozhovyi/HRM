import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { OnboardingService, OrgService } from 'api';
import { Subject, of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { reference } from '../../../../testing/onboarding-fixtures';
import { CaseList } from './case-list';

const item = (n: number, status = 'preboarding') => ({
  id: `c${n}`, newcomerName: `Новачок ${n}`, positionName: 'Агроном', departmentId: 'd', departmentName: 'Відділ', startDate: '2026-12-22', status,
  tasksDone: 2, tasksTotal: 9, overdue: n === 1, positionCheck: false, source: 'recruiting', managerUserId: null, managerMissing: n === 2,
});

describe('CaseList', () => {
  function setup(list: ReturnType<typeof vi.fn>, perms = ['onboarding.case.read', 'onboarding.case.write', 'onboarding.case.manage']) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
        { provide: OnboardingService, useValue: { listOnboardingCases: list, getOnboardingReference: () => of(reference()) } },
        { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      ],
    });
    const fixture = TestBed.createComponent(CaseList);
    return fixture;
  }

  it('показує справи зі статусом, прогресом і прострочено; кнопка «Нова справа» за дозволом', async () => {
    const list = vi.fn(() => of({ items: [item(1), item(2, 'probation')], nextCursor: 'k' }));
    const fixture = setup(list);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelectorAll('tbody tr').length).toBe(2);
    expect(el.textContent).toContain('До виходу');
    expect(el.textContent).toContain('Випробувальний термін');
    expect(el.textContent).toContain('2 / 9');
    expect(el.textContent).toContain('прострочено');
    expect(el.textContent).toContain('22.12.2026');
    expect(el.querySelector('[data-test="case-new"]')).not.toBeNull();
    expect(el.querySelector('.more-btn')).not.toBeNull();
    expect(el.querySelectorAll('[data-test="row-manager-missing"]').length).toBe(1);
  });

  it('без дозволу на створення кнопки немає; фільтр статусу перезавантажує список з першої сторінки', async () => {
    const list = vi.fn(() => of({ items: [item(1)], nextCursor: null }));
    // Рекрутер (case.write без case.manage) справ не заводить.
    const fixture = setup(list, ['onboarding.case.read', 'onboarding.case.write']);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('[data-test="case-new"]')).toBeNull();

    const select = el.querySelector('[data-test="filter-status"]') as HTMLSelectElement;
    select.value = 'probation';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ status: 'probation', cursor: undefined }));
  });

  it('пошук за ПІБ: запит із q; відповідь на старий пошук не перетирає новий; «Скинути» прибирає його', async () => {
    const slow = new Subject<unknown>();
    const list = vi.fn((p: { q?: string }) => (p.q === 'Стар' ? slow : of({ items: p.q ? [] : [item(1)], nextCursor: null })));
    const fixture = setup(list);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    const type = (v: string) => {
      const i = el.querySelector('[data-test="search"]') as HTMLInputElement;
      i.value = v;
      i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    };
    type('Стар');
    type('Нове');
    slow.next({ items: [item(1), item(2)], nextCursor: null });
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ q: 'Нове', cursor: undefined }));
    expect(el.querySelectorAll('tbody [data-row]').length).toBe(0);
    expect(el.textContent).toContain('Нічого не знайдено');
    (el.querySelector('[data-test="filter-reset"]') as HTMLElement).click();
    await fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({ q: undefined }));
    expect((el.querySelector('[data-test="search"]') as HTMLInputElement).value).toBe('');
  });
});

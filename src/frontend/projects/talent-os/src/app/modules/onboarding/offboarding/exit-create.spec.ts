import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { OffboardingService, OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { exitReference } from '../../../../testing/offboarding-fixtures';
import { ExitCreate } from './exit-create';

describe('ExitCreate', () => {
  const create = vi.fn(() => of({ id: 'e-new' }));
  const search = vi.fn(() => of([{ personId: 'p1', fullName: 'Тестова Звільнена', positionName: 'Агроном', departmentName: 'Відділ' }]));
  const employments = vi.fn(() => of([
    { employmentId: 'emp-1', personId: 'p1', positionName: 'Агроном', departmentName: 'Відділ', startDate: '2020-03-01', endDate: null, hasActiveCase: false },
    { employmentId: 'emp-2', personId: 'p1', positionName: 'Стажист', departmentName: 'Відділ', startDate: '2019-03-01', endDate: '2019-12-31', hasActiveCase: true },
  ]));

  it('шукає працівника, показує трудові відносини (з активною справою недоступні), створює справу й переходить до картки', async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['offboarding.case.manage', 'offboarding.case.read']),
        { provide: OffboardingService, useValue: { createExitCase: create, searchExitPeople: search, listExitEmployments: employments, getExitReference: () => of(exitReference()) } },
        { provide: OnboardingService, useValue: { searchOnboardingPeople: () => of([]) } }],
    });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(ExitCreate);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    expect(el.querySelector('[data-test="create-form"]')).toBeNull();

    const input = el.querySelector('[data-test="person-search"]') as HTMLInputElement;
    input.value = 'Тестова';
    input.dispatchEvent(new Event('input'));
    await new Promise((r) => setTimeout(r, 320));
    await fixture.whenStable();
    expect(search).toHaveBeenCalledWith({ q: 'Тестова' });
    (el.querySelector('[data-test="person-option"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(employments).toHaveBeenCalledWith({ personId: 'p1' });
    const options = el.querySelectorAll('[data-test="employment-option"]');
    expect(options.length).toBe(2);
    expect(options[1].textContent).toContain('справа вже є');
    expect((options[1].querySelector('input') as HTMLInputElement).disabled).toBe(true);
    // єдині вільні трудові відносини вибрано автоматично, форма дат з'явилась
    expect(el.querySelector('[data-test="create-form"]')).not.toBeNull();

    const submit = () => (el.querySelector('[data-test="create-submit"]') as HTMLButtonElement).click();
    submit();
    await fixture.whenStable();
    expect(create).not.toHaveBeenCalled(); // останній день обов'язковий

    const set = (sel: string, v: string, ev = 'input') => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event(ev)); };
    set('[data-test="create-last-day"] input', '2026-12-30');
    set('[data-test="create-category"]', 'voluntary', 'change');
    submit();
    await fixture.whenStable();
    expect(create).toHaveBeenCalledWith({ body: { employmentId: 'emp-1', lastDay: '2026-12-30', noticeDate: null, reasonCategory: 'voluntary', managerUserId: null, leaverUserId: null } });
    expect(nav).toHaveBeenCalledWith(['/offboarding', 'e-new']);
  });
});

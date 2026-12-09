import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { OnboardingService, OrgService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { CaseCreate } from './case-create';

describe('CaseCreate', () => {
  const create = vi.fn(() => of({ id: 'c-new' }));

  it('вимагає підрозділ, посаду й ПІБ; створює справу й переходить до картки', async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(),
        { provide: OnboardingService, useValue: { createOnboardingCase: create, searchOnboardingPeople: () => of([]) } },
        { provide: OrgService, useValue: { listDepartments: () => of([{ id: 'd1', name: 'Комерційний департамент' }]), listStaffingUnits: () => of([{ id: 's1', positionName: 'Агроном' }]) } }],
    });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(CaseCreate);
    await fixture.whenStable();
    const el: HTMLElement = fixture.nativeElement;
    const submit = () => (el.querySelector('[data-test="create-submit"]') as HTMLButtonElement).click();

    submit();
    await fixture.whenStable();
    expect(create).not.toHaveBeenCalled();

    const set = (sel: string, v: string, ev = 'input') => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event(ev)); };
    set('[data-test="create-department"]', 'd1', 'change');
    await fixture.whenStable();
    set('[data-test="create-unit"]', 's1', 'change');
    set('[data-test="create-name"]', 'Тестова Новачка');
    set('[data-test="create-email"]', 'nc@example.test');
    submit();
    await fixture.whenStable();
    expect(create).toHaveBeenCalledWith({ body: { staffingUnitId: 's1', fullName: 'Тестова Новачка', personalEmail: 'nc@example.test', managerUserId: null, startDate: null } });
    expect(nav).toHaveBeenCalledWith(['/onboarding', 'c-new']);
  });
});

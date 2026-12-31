import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService, HrRequestsService, ManagerCabinetService, PersonCardDto } from 'api';
import { NEVER, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PersonPage } from './person-page';

const card = (over: Partial<PersonCardDto> = {}): PersonCardDto => ({
  personId: 'p1', fullName: 'Тест Працівник', departmentId: 'd1', departmentPath: ['Кластер', 'Ферма-1'], positionName: 'Агроном', headName: 'Тест Керівник',
  startDate: '2025-03-01', companyStartDate: '2024-03-01', tenureYears: 2.8, positionYears: 1.8, absence: null,
  placements: [{ departmentName: 'Ферма-1', positionName: 'Агроном', startDate: '2025-03-01', endDate: null }, { departmentName: 'Ферма-2', positionName: 'Технік', startDate: '2024-03-01', endDate: '2025-02-28' }],
  deadlines: [{ kind: 'contract_end', personId: 'p1', fullName: 'Тест Працівник', departmentName: 'Ферма-1', positionName: 'Агроном', date: '2027-02-01' }],
  absences: { from: '2026-04-01', to: '2027-03-31', annualDaysLeft: 14, balanceAsOf: '2026-12-01', balanceWarn: false, intervals: [{ kind: 'annual_leave', start: '2026-07-01', end: '2026-07-14', planned: false }] },
  onboardingCaseId: null, exitCaseId: null, dataFreshness: { structure: { importedAt: '2026-12-09T08:30:00Z' }, absences: null }, ...over,
});

describe('PersonPage', () => {
  async function open(getManagerPerson: () => unknown, perms: string[] = []) {
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideRouter([]), provideFakeAuth(['manager.team.read', ...perms]),
      { provide: ManagerCabinetService, useValue: { getManagerPerson } }, { provide: HrRequestsService, useValue: {} }, { provide: DevelopmentService, useValue: { getLearningPerson: () => NEVER } }] });
    const fixture = TestBed.createComponent(PersonPage);
    fixture.componentRef.setInput('id', 'p1');
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    return { el, fixture, $: (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`) };
  }

  it('робота, призначення, строки й відсутності; дії — за правами', async () => {
    const h = await open(() => of(card()));
    expect(h.el.querySelector('h1')!.textContent).toBe('Тест Працівник');
    expect(h.$('person-work')!.textContent).toContain('Кластер / Ферма-1');
    expect(h.$('person-head')!.textContent).toBe('Тест Керівник');
    expect(h.el.querySelectorAll('[data-test=placement]').length).toBe(2);
    expect(h.$('person-deadlines')!.textContent).toContain('01.02.2027');
    expect(h.$('person-balance')!.textContent).toContain('14 дн.');
    expect(h.el.querySelectorAll('[data-test=person-absence]').length).toBe(1);
    expect(h.$('person-hr-request')).toBeNull();
    expect(h.$('person-learning')).toBeNull();
    expect(h.$('person-onboarding')).toBeNull();
  });

  it('з правами: запит до HR, навчання, перехід у справи', async () => {
    const h = await open(() => of(card({ onboardingCaseId: 'c1', exitCaseId: 'x1' })), ['hradmin.request.create', 'development.team.read']);
    expect(h.$('person-hr-request')!.getAttribute('href')).toContain('personId=p1');
    expect(h.$('person-onboarding')!.getAttribute('href')).toBe('/onboarding/c1');
    expect(h.$('person-exit')!.getAttribute('href')).toBe('/offboarding/x1');
    h.$('person-learning')!.click();
    await h.fixture.whenStable();
    expect(h.el.querySelector('app-person-panel')).not.toBeNull();
  });

  it('без права на відсутності блоку немає, а не «відсутностей немає»', async () => {
    const h = await open(() => of(card({ absences: null })));
    expect(h.$('person-absences')).toBeNull();
  });

  it('чужа людина — «не знайдено» з поверненням до довідника; збій — повтор', async () => {
    const h = await open(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(h.$('person-problem')!.textContent).toContain('Працівника не знайдено');
    expect(h.$('person-problem')!.querySelector('a')!.getAttribute('href')).toBe('/people');
    TestBed.resetTestingModule();
    const f = await open(() => throwError(() => new HttpErrorResponse({ status: 500 })));
    expect(f.$('person-problem')!.querySelector('button')!.textContent).toContain('Повторити');
  });
});

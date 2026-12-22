import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { HrRequestsService, OrgService } from 'api';
import { of } from 'rxjs';
import { hrCard, hrTypes } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { RequestForm } from './request-form';

const person = { personId: 'p1', employmentId: 'e1', fullName: 'Працівник Вигаданий', positionName: 'Агроном', departmentId: 'd1', departmentName: 'Комерційний департамент' };

describe('RequestForm', () => {
  const create = vi.fn(() => of(hrCard({ status: 'draft' })));
  const submit = vi.fn(() => of(hrCard()));
  const people = vi.fn(() => of({ items: [person], nextCursor: null }));

  function setup(inputs: Record<string, string> = {}) {
    create.mockClear(); submit.mockClear(); people.mockClear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.request.create', 'hradmin.request.read', 'org.department.read']),
        { provide: HrRequestsService, useValue: { listHrRequestTypes: () => of(hrTypes()), listHrRequestPeople: people, createHrRequest: create, submitHrRequest: submit } },
        { provide: OrgService, useValue: { listDepartments: () => of([{ id: 'd1', name: 'Комерційний департамент' }]) } },
      ],
    });
    const nav = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(RequestForm);
    for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
    return { fixture, nav, el: fixture.nativeElement as HTMLElement };
  }
  const set = (el: HTMLElement, sel: string, v: string, ev = 'input') => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event(ev)); };

  it('крок 1: плитки видів і плитка-посилання на заявку на підбір', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    expect(el.querySelectorAll('button[data-test^="type-"]').length).toBe(4);
    expect(el.querySelector('[data-test="type-salary_change"]')).not.toBeNull();
    expect(el.querySelector('[data-test="link-new-requisition"]')?.getAttribute('href')).toBe('/recruiting/requisitions');
    expect(el.querySelector('[data-test="request-form"]')).toBeNull();
  });

  it('чернетка без працівника не надсилається на сервер: помилка біля поля, фокус на ньому', async () => {
    const { fixture, el } = setup({ type: 'salary_change' });
    document.body.appendChild(el);
    await fixture.whenStable();
    (el.querySelector('[data-test="form-save"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(create).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Оберіть працівника зі списку');
    expect(document.activeElement).toBe(el.querySelector('[data-test="subject-search"]'));
    expect(el.querySelector('[data-test="field-newSalary"]')?.getAttribute('aria-invalid')).toBeNull();
  });

  it('зміна окладу: сума позначена конфіденційною, без обов\'язкових полів запит не надсилається, потім створення й надсилання', async () => {
    const { fixture, nav, el } = setup({ type: 'salary_change' });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="request-form"]')).not.toBeNull();
    expect(el.querySelectorAll('[data-test="sensitive-hint"]').length).toBeGreaterThan(0);

    (el.querySelector('[data-test="form-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(create).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Оберіть працівника зі списку');

    set(el, '[data-test="subject-search"]', 'Працівник');
    await new Promise((r) => setTimeout(r, 320));
    await fixture.whenStable();
    (el.querySelector('[data-test="subject-option"]') as HTMLButtonElement).click();
    set(el, '[data-test="field-newSalary"]', '12345.5');
    set(el, '[data-test="field-effectiveDate"] input', '2026-12-15');
    set(el, '[data-test="field-justification"]', 'Вигадане обґрунтування');
    (el.querySelector('[data-test="form-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(create).toHaveBeenCalledWith({
      body: { type: 'salary_change', subjectEmploymentId: 'e1', departmentId: null, form: { newSalary: 12345.5, effectiveDate: '2026-12-15', justification: 'Вигадане обґрунтування' } },
    }, expect.anything());
    expect(submit).toHaveBeenCalledWith({ id: 'r1' }, expect.anything());
    expect(nav).toHaveBeenCalledWith(['/hr-requests', 'r1']);
  });

  it('звільнення: попередження про конфіденційність і підтвердження перед надсиланням', async () => {
    const { fixture, el } = setup({ type: 'dismissal', personId: 'p1', search: 'Працівник' });
    await fixture.whenStable();
    expect(el.querySelector('[data-test="dismissal-warning"]')).not.toBeNull();
    expect(el.querySelector('[data-test="subject-chosen"]')?.textContent).toContain('Працівник Вигаданий'); // працівник з кабінету підставлено
    set(el, '[data-test="field-lastDay"] input', '2026-12-30');
    set(el, '[data-test="field-initiative"]', 'employee', 'change');
    (el.querySelector('[data-test="form-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(create).not.toHaveBeenCalled();
    expect(el.querySelector('app-request-dialog')).not.toBeNull();
    (el.querySelector('[data-test="dialog-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(create).toHaveBeenCalled();
    expect(submit).toHaveBeenCalled();
  });
});

describe('RequestForm: працівник з кабінету', () => {
  it('personId і пошук з «Команди» переживають вибір плитки й підставляють працівника', async () => {
    TestBed.resetTestingModule();
    const people = vi.fn(() => of({ items: [person], nextCursor: null }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.request.create']),
        { provide: HrRequestsService, useValue: { listHrRequestTypes: () => of(hrTypes()), listHrRequestPeople: people } },
        { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      ],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const fixture = TestBed.createComponent(RequestForm);
    fixture.componentRef.setInput('personId', 'p1');
    fixture.componentRef.setInput('search', 'Працівник');
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    (el.querySelector('[data-test="type-training"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(people).toHaveBeenCalledWith({ search: 'Працівник' });
    expect(el.querySelector('[data-test="subject-chosen"]')?.textContent).toContain('Працівник Вигаданий');
  });
});

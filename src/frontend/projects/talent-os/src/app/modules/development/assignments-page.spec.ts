import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService, OrgService } from 'api';
import { of } from 'rxjs';
import { adminRowFx, courseFx } from '../../../testing/development-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AssignmentsPage } from './assignments-page';

describe('AssignmentsPage', () => {
  const dep = (id: string, name: string) => ({ id, name, parentId: null, headName: null, path: name });
  function setup(over: Record<string, unknown> = {}) {
    const api = {
      listLearningCourses: vi.fn(() => of({ items: [courseFx()], nextCursor: null })),
      listLearningAssignments: vi.fn(() => of({ items: [adminRowFx(), adminRowFx({ id: 'a2', personName: 'Без Акаунта', hasAccount: false, status: 'completed', displayStatus: 'completed', lmsEnrolStatus: 'not_needed' })], nextCursor: null, withoutAccount: 1 })),
      exportLearningAssignments: vi.fn(() => of(new Blob(['x']))),
      previewLearningBulk: vi.fn(() => of({ willReceive: 35, alreadyHave: 5, inactive: 2, names: ['Особа Перша', 'Особа Друга'] })),
      createLearningBulk: vi.fn(() => of({ batchId: 'b1', created: 35, skippedExisting: 5, skippedInactive: 2 })),
      cancelLearningAssignment: vi.fn(() => of({})),
      completeLearningAssignment: vi.fn(() => of({})),
      setLearningAssignmentDue: vi.fn(() => of({})),
      ...over,
    };
    const org = { listDepartments: vi.fn(() => of([dep('d1', 'Полтавський кластер'), dep('d2', 'Ферма-1')])) };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.assignment.manage', 'development.catalog.read']), { provide: DevelopmentService, useValue: api }, { provide: OrgService, useValue: org }],
    });
    URL.createObjectURL = vi.fn(() => 'blob:test');
    URL.revokeObjectURL = vi.fn();
    const fixture = TestBed.createComponent(AssignmentsPage);
    return { fixture, api, el: fixture.nativeElement as HTMLElement };
  }
  const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
  const change = (el: HTMLElement, sel: string, v: string) => { const s = el.querySelector(sel) as HTMLSelectElement; s.value = v; s.dispatchEvent(new Event('change')); };
  const click = (el: HTMLElement, sel: string) => (el.querySelector(sel) as HTMLElement).click();

  it('список: статус, дедлайн, запис у LMS, позначка «немає облікового запису»; дії лише для активних', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    const rows = el.querySelectorAll('tbody tr');
    expect(rows.length).toBe(2);
    expect(text(rows[0].querySelector('[data-test="due"]'))).toBe('20.12.2026');
    expect(text(rows[0].querySelector('[data-test="status"]'))).toBe('Призначено');
    expect(text(rows[0].querySelector('[data-test="enrol"]'))).toBe('очікує запису в LMS');
    expect(rows[0].querySelector('[data-test="row-cancel"]')).not.toBeNull();
    expect(rows[1].querySelector('[data-test="no-account"]')).not.toBeNull();
    expect(rows[1].querySelector('[data-test="row-cancel"]')).toBeNull();
    expect(text(el.querySelector('[data-test="without-account"]'))).toContain('1');
  });

  it('фільтри йдуть у запит і в експорт; експорт зберігає файл', async () => {
    const { fixture, api, el } = setup();
    await fixture.whenStable();
    change(el, '[data-test="filter-status"]', 'in_progress');
    change(el, '[data-test="filter-kind"]', 'mandatory');
    (el.querySelector('[data-test="filter-overdue"]') as HTMLInputElement).click();
    await fixture.whenStable();
    const expected = { status: 'in_progress', kind: 'mandatory', overdue: true };
    expect(api.listLearningAssignments).toHaveBeenLastCalledWith(expect.objectContaining(expected), expect.anything());
    click(el, '[data-test="export"]');
    await fixture.whenStable();
    expect(api.exportLearningAssignments).toHaveBeenCalledWith(expected);
    expect(URL.createObjectURL).toHaveBeenCalled();
  });

  it('скасування, ручне проходження (дата не в майбутньому) і зміна дедлайну передають версію рядка', async () => {
    const { fixture, api, el } = setup();
    await fixture.whenStable();
    click(el, '[data-test="row-cancel"]');
    await fixture.whenStable();
    click(el, '[data-test="action-confirm"]');
    await fixture.whenStable();
    expect(api.cancelLearningAssignment).toHaveBeenCalledWith({ id: 'a1', body: { note: null, version: 7 } });

    click(el, '[data-test="row-complete"]');
    await fixture.whenStable();
    const date = el.querySelector('[data-test="action-completed-on"]') as HTMLInputElement;
    date.value = '2099-01-01';
    date.dispatchEvent(new Event('input'));
    click(el, '[data-test="action-confirm"]');
    await fixture.whenStable();
    expect(api.completeLearningAssignment).not.toHaveBeenCalled();
    expect(text(el.querySelector('ui-dialog'))).toContain('Дата не може бути в майбутньому');
    date.value = '2026-12-09';
    date.dispatchEvent(new Event('input'));
    const hours = el.querySelector('[data-test="action-hours"]') as HTMLInputElement;
    hours.value = '3';
    hours.dispatchEvent(new Event('input'));
    click(el, '[data-test="action-confirm"]');
    await fixture.whenStable();
    expect(api.completeLearningAssignment).toHaveBeenCalledWith({ id: 'a1', body: { completedOn: '2026-12-09', hours: 3, score: null, note: null, version: 7 } });

    click(el, '[data-test="row-due"]');
    await fixture.whenStable();
    const due = el.querySelector('[data-test="action-due-on"]') as HTMLInputElement;
    due.value = '2027-01-15';
    due.dispatchEvent(new Event('input'));
    click(el, '[data-test="action-confirm"]');
    await fixture.whenStable();
    expect(api.setLearningAssignmentDue).toHaveBeenCalledWith({ id: 'a1', body: { dueOn: '2027-01-15', version: 7 } });
  });

  it('майстер масового призначення: курс → підрозділи → дедлайн → перегляд кількостей → підтвердження', async () => {
    const { fixture, api, el } = setup();
    await fixture.whenStable();
    click(el, '[data-test="bulk-open"]');
    await fixture.whenStable();
    await new Promise((r) => setTimeout(r, 300));
    await fixture.whenStable();
    click(el, '[data-test="bulk-next"]');
    await fixture.whenStable();
    expect(text(el.querySelector('ui-dialog'))).toContain('Обов\'язкове поле');
    change(el, '[data-test="course-select"]', 'c1');
    click(el, '[data-test="bulk-next"]');
    await fixture.whenStable();
    click(el, '[data-test="bulk-next"]');
    await fixture.whenStable();
    expect(text(el.querySelector('ui-dialog'))).toContain('Оберіть хоча б один підрозділ');
    change(el, '[data-test="bulk-department"]', 'd2');
    await fixture.whenStable();
    expect(text(el.querySelector('[data-test="bulk-departments"]'))).toContain('Ферма-1');
    click(el, '[data-test="bulk-next"]');
    await fixture.whenStable();
    const days = el.querySelector('[data-test="bulk-due-days"]') as HTMLInputElement;
    days.value = '14';
    days.dispatchEvent(new Event('input'));
    click(el, '[data-test="bulk-next"]');
    await fixture.whenStable();
    expect(api.previewLearningBulk).toHaveBeenCalledWith({ body: { courseId: 'c1', kind: 'mandatory', departmentIds: ['d2'], positionIds: null, dueOn: null, dueDays: 14 } });
    expect(api.createLearningBulk).not.toHaveBeenCalled();
    expect(text(el.querySelector('[data-test="bulk-will"]'))).toBe('35');
    expect(text(el.querySelector('[data-test="bulk-already"]'))).toBe('5');
    expect(text(el.querySelector('[data-test="bulk-inactive"]'))).toBe('2');
    expect(el.querySelectorAll('[data-test="bulk-names"] li').length).toBe(2);
    click(el, '[data-test="bulk-confirm"]');
    await fixture.whenStable();
    expect(api.createLearningBulk).toHaveBeenCalledTimes(1);
    expect(el.querySelector('app-bulk-wizard')).toBeNull();
    expect(api.listLearningAssignments).toHaveBeenCalledTimes(2);
  });
});

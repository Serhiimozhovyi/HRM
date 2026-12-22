import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrEventsService, OrgService } from 'api';
import { of, throwError } from 'rxjs';
import { hrEventCard } from '../../../testing/hr-event-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { EventCreate } from './event-create';

const problem = (status: number, code: string) => throwError(() => new HttpErrorResponse({ status, error: { code } }));
const person = { personId: 'p1', employmentId: 'em1', fullName: 'Працівник Коваль О.', positionName: 'Комірник', departmentName: 'Склад 2' };

describe('EventCreate (ручна подія)', () => {
  const events = { createHrEvent: vi.fn(), searchHrEventPeople: vi.fn(), listHrEventDepartments: vi.fn() };
  const org = { listDepartments: vi.fn(), listStaffingUnits: vi.fn() };

  function setup() {
    TestBed.resetTestingModule();
    events.createHrEvent.mockReset();
    events.searchHrEventPeople.mockReset().mockReturnValue(of([person]));
    events.listHrEventDepartments.mockReset().mockReturnValue(of([]));
    org.listDepartments.mockReset().mockReturnValue(of([{ id: 'd2', name: 'Відділ А', parentId: null, headName: null, path: 'Відділ А' }]));
    org.listStaffingUnits.mockReset().mockReturnValue(of([]));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]), provideTestI18n(), provideFakeAuth(['hradmin.hr-event.handle']),
        { provide: HrEventsService, useValue: events }, { provide: OrgService, useValue: org },
      ],
    });
    const fixture = TestBed.createComponent(EventCreate);
    const created = vi.fn();
    fixture.componentInstance.created.subscribe(created);
    return { fixture, el: fixture.nativeElement as HTMLElement, created };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;
  const set = (el: HTMLElement, sel: string, v: string, ev = 'input') => { const f = q(el, sel) as HTMLInputElement; f.value = v; f.dispatchEvent(new Event(ev)); };

  /** Знаходить працівника й заповнює поля (переведення). */
  async function fill(fixture: ReturnType<typeof setup>['fixture'], el: HTMLElement) {
    set(el, '[data-test="create-kind"]', 'transfer', 'change');
    set(el, '[data-test="person-search"]', 'Коваль');
    await new Promise((r) => setTimeout(r, 300));
    await fixture.whenStable();
    (q(el, '[data-test="person-option"]') as HTMLButtonElement).click();
    set(el, '[data-test="create-date"] input', '2026-12-23');
    set(el, '[data-test="create-target"]', 'd2', 'change');
    await fixture.whenStable();
  }

  it('порожня форма не йде: помилка біля поля, aria-invalid + aria-describedby, фокус на ньому', async () => {
    const { fixture, el } = setup();
    await fixture.whenStable();
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(events.createHrEvent).not.toHaveBeenCalled();
    const bad = q(el, '[aria-invalid="true"]') as HTMLElement;
    expect(bad.getAttribute('data-test')).toBe('person-search');
    expect(q(el, `#${bad.getAttribute('aria-describedby')}`)?.textContent).toContain('Оберіть працівника');
    expect(document.activeElement).toBe(bad);
  });

  it('створення: тіло з видом, особою, трудовими відносинами, датою й ціллю; Idempotency-Key обов\'язковий; без force', async () => {
    const { fixture, el, created } = setup();
    events.createHrEvent.mockReturnValue(of(hrEventCard()));
    await fixture.whenStable();
    await fill(fixture, el);
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const arg = events.createHrEvent.mock.calls[0][0];
    expect(arg['Idempotency-Key']).toMatch(/.{8,}/);
    expect(arg.body).toMatchObject({ kind: 'transfer', personId: 'p1', employmentId: 'em1', effectiveDate: '2026-12-23', targetDepartmentId: 'd2', force: null });
    expect(created).toHaveBeenCalledWith(expect.objectContaining({ version: 3 }));
  });

  it('схожа подія (409 hr_event_duplicate): «Знайдено схожу подію» + «Все одно створити» → force: true з новим ключем', async () => {
    const { fixture, el, created } = setup();
    events.createHrEvent.mockReturnValueOnce(problem(409, 'hr_event_duplicate')).mockReturnValueOnce(of(hrEventCard()));
    await fixture.whenStable();
    await fill(fixture, el);
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(q(el, '[data-test="duplicate"]')?.textContent).toContain('Знайдено схожу подію');
    expect(q(el, '[data-test="duplicate"] a')).toBeNull(); // API не повертає id схожої події — посилання немає
    expect(created).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(q(el, '[data-test="duplicate"]'));
    (q(el, '[data-test="force"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const [first, second] = events.createHrEvent.mock.calls.map((c) => c[0]);
    expect(second.body.force).toBe(true);
    expect(second['Idempotency-Key']).not.toBe(first['Idempotency-Key']);
    expect(created).toHaveBeenCalledTimes(1);
  });

  it('«Все одно створити»: ключ один на появу стану «схожа подія» — повтор після збою йде з тим самим ключем', async () => {
    const { fixture, el } = setup();
    events.createHrEvent.mockReturnValueOnce(problem(409, 'hr_event_duplicate')).mockReturnValueOnce(problem(500, 'x')).mockReturnValueOnce(of(hrEventCard()));
    await fixture.whenStable();
    await fill(fixture, el);
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (q(el, '[data-test="force"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (q(el, '[data-test="force"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const keys = events.createHrEvent.mock.calls.map((c) => c[0]['Idempotency-Key']);
    expect(keys[1]).toBe(keys[2]);
    expect(keys[1]).not.toBe(keys[0]);
  });

  it('особа поза областю (404): помилка біля поля пошуку; зміна даних ховає «схожу подію»', async () => {
    const { fixture, el } = setup();
    events.createHrEvent.mockReturnValueOnce(problem(409, 'hr_event_duplicate')).mockReturnValueOnce(problem(404, 'hr_event_person_not_found'));
    await fixture.whenStable();
    await fill(fixture, el);
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    set(el, '[data-test="create-date"] input', '2026-12-24');
    await fixture.whenStable();
    expect(q(el, '[data-test="duplicate"]')).toBeNull();
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(q(el, '[data-test="person-chosen"]')).not.toBeNull();
    expect(q(el, '[data-test="person-error"]')?.textContent).toContain('Працівника не знайдено');
    expect(q(el, '[data-test="person-chosen"]')?.getAttribute('aria-describedby')).toBe('person-error');
    expect(q(el, '[data-test="person-change"]')?.hasAttribute('aria-describedby')).toBe(false);
    expect(q(el, '[data-test="person-change"]')?.hasAttribute('aria-invalid')).toBe(false);
  });

  it('прийом: цільовий підрозділ обов\'язковий, трудові відносини не потрібні; нікого не знайдено — можна вказати ідентифікатор', async () => {
    const { fixture, el } = setup();
    events.searchHrEventPeople.mockReturnValue(of([]));
    await fixture.whenStable();
    set(el, '[data-test="person-search"]', 'Коваль');
    await new Promise((r) => setTimeout(r, 300));
    await fixture.whenStable();
    (q(el, '[data-test="manual-on"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    set(el, '[data-test="person-id"]', 'p9');
    set(el, '[data-test="create-date"] input', '2026-12-23');
    events.createHrEvent.mockReturnValue(of(hrEventCard()));
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(events.createHrEvent).not.toHaveBeenCalled(); // немає цільового підрозділу
    expect(q(el, '[data-test="create-target"]')?.getAttribute('aria-invalid')).toBe('true');
    set(el, '[data-test="create-target"]', 'd2', 'change');
    (q(el, '[data-test="create-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(events.createHrEvent.mock.calls[0][0].body).toMatchObject({ kind: 'hire', personId: 'p9', employmentId: null, targetDepartmentId: 'd2' });
  });

  it('без права на загальний довідник цільовий підрозділ обирають зі своєї області (шлях); збій пошуку — пояснення', async () => {
    setup().fixture.destroy();
    org.listDepartments.mockReturnValue(problem(403, 'forbidden'));
    events.listHrEventDepartments.mockReturnValue(of([{ id: 'd7', name: 'Склад', path: 'Агро / Склад' }]));
    events.searchHrEventPeople.mockReturnValue(problem(500, 'x'));
    const f = TestBed.createComponent(EventCreate);
    await f.whenStable();
    const root = f.nativeElement as HTMLElement;
    expect(q(root, '[data-test="create-target"]')?.textContent).toContain('Агро / Склад');
    set(root, '[data-test="person-search"]', 'Коваль');
    await new Promise((r) => setTimeout(r, 300));
    await f.whenStable();
    expect(q(root, '[data-test="search-failed"]')).not.toBeNull();
  });
});

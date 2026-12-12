import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Routes, provideRouter } from '@angular/router';
import { HrRequestHrEventDto, HrRequestsService, OffboardingService, OrgService } from 'api';
import { of } from 'rxjs';
import { hrCard, noActions } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrEventsFeatures } from '../hr-events/hr-events-features';
import { ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { RequestCard } from './request-card';
import { HrRequestsFeatures } from './hr-requests-features';
import { RequestSync } from './request-sync';

const lazy = () => Promise.resolve([] as Routes);
const ev = (over: Partial<HrRequestHrEventDto> = {}): HrRequestHrEventDto => ({ id: 'e1', number: 'HE-000131', status: 'in_progress', currentStep: 'onec', ...over });

/** Наскрізний J-6 з боку запиту: рядок події на картці, посилання за правом читання подій, показ для ініціатора, оновлення після закриття події. */
describe('RequestCard · J-6 (запит → кадрова подія)', () => {
  const api = { getHrRequest: vi.fn() };

  function setup(card = hrCard({ status: 'approved', hrEvent: ev() }), perms = ['hradmin.request.read'], routes: Routes = [{ path: 'hr-events', loadChildren: lazy }]) {
    TestBed.resetTestingModule();
    api.getHrRequest.mockReset();
    api.getHrRequest.mockReturnValue(of(card));
    TestBed.configureTestingModule({ providers: [
      provideRouter(routes), provideTestI18n(), provideFakeAuth(perms),
      { provide: HrRequestsService, useValue: api }, { provide: OrgService, useValue: { listDepartments: () => of([]) } },
      { provide: OffboardingService, useValue: { listExitCases: () => of({ items: [], nextCursor: null }) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrEventsFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
    ] });
    const fixture = TestBed.createComponent(RequestCard);
    fixture.componentRef.setInput('id', 'r1');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;
  const text = (el: HTMLElement, sel: string) => (q(el, sel)?.textContent ?? '').replace(/\s+/g, ' ').trim();

  it('кадровик з правом читання подій: рядок «Передано в кадрову подію HE-…», стан, крок і посилання на /hr-events/{id}', async () => {
    const { fixture, el } = setup(undefined, ['hradmin.request.read', 'hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(text(el, '[data-test="request-event-text"]')).toBe('Передано в кадрову подію HE-000131');
    expect(text(el, '[data-test="request-event-status"]')).toBe('стан: В роботі');
    expect(text(el, '[data-test="request-event-step"]')).toBe('крок: Наказ у 1С');
    expect(q(el, '[data-test="request-event-link"]')?.getAttribute('href')).toBe('/hr-events/e1');
  });

  it('без права читання подій (керівник, HRBP без .read подій): той самий рядок текстом, без посилання', async () => {
    const { fixture, el } = setup(undefined, ['hradmin.request.read']);
    await fixture.whenStable();
    expect(text(el, '[data-test="request-event"]')).toContain('HE-000131');
    expect(q(el, '[data-test="request-event-link"]')).toBeNull();
    expect(q(el, '[data-test="request-event"] a')).toBeNull();
  });

  it('право є, але розділу /hr-events ще не відкрито (маршруту нема): посилання не показуємо', async () => {
    const { fixture, el } = setup(undefined, ['hradmin.request.read', 'hradmin.hr-event.read'], []);
    await fixture.whenStable();
    expect(q(el, '[data-test="request-event"]')).not.toBeNull();
    expect(q(el, '[data-test="request-event-link"]')).toBeNull();
  });

  it('ініціатор (canEdit/canCopy, без прав подій): статус і крок події, без строку, номера й дати наказу, без посилання; оклад видно лише йому', async () => {
    const card = hrCard({ status: 'approved', hrEvent: ev({ currentStep: 'docnet' }), actions: { ...noActions, canCopy: true, canEdit: true } });
    const { fixture, el } = setup(card, ['hradmin.request.create', 'hradmin.request.read']);
    await fixture.whenStable();
    const line = text(el, '[data-test="request-event"]');
    expect(line).toContain('стан: В роботі');
    expect(line).toContain('крок: Підписання в DocNet');
    expect(line).not.toMatch(/строк|наказ|\d{2}\.\d{2}\.\d{4}|№/i);
    expect(q(el, '[data-test="request-event-link"]')).toBeNull();
    expect(q(el, '[data-test="value-newSalary"]')).not.toBeNull();
  });

  it('не ініціатор (погоджувач, кадровик): рядок події є, окладу в картці немає (Q-210)', async () => {
    const { fixture, el } = setup(undefined, ['hradmin.request.read', 'hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="request-event"]')).not.toBeNull();
    expect(q(el, '[data-test="value-newSalary"]')).toBeNull();
    expect(el.textContent).not.toMatch(/12\s?345/);
  });

  it('запит не переданий у подію (hrEvent = null): рядка немає', async () => {
    const { fixture, el } = setup(hrCard({ status: 'approved' }), ['hradmin.request.read', 'hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="request-event"]')).toBeNull();
  });

  it('подію закрито: рядок показує «Виконана» без кроку', async () => {
    const { fixture, el } = setup(hrCard({ status: 'done', hrEvent: ev({ status: 'done', currentStep: null }) }));
    await fixture.whenStable();
    expect(text(el, '[data-test="request-event-status"]')).toBe('стан: Виконана');
    expect(q(el, '[data-test="request-event-step"]')).toBeNull();
  });

  it('закриття події в іншому місці (RequestSync): картка перечитується і показує «Виконано» та закриту подію; чужий запит не чіпає', async () => {
    const { fixture, el } = setup(undefined, ['hradmin.request.read', 'hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(text(el, '[data-test="request-status"]')).toBe('Погоджено');
    const calls = api.getHrRequest.mock.calls.length;
    TestBed.inject(RequestSync).notify('other');
    await fixture.whenStable();
    expect(api.getHrRequest.mock.calls.length).toBe(calls);

    api.getHrRequest.mockReturnValue(of(hrCard({ status: 'done', doneAt: '2026-12-12T09:00:00Z', hrEvent: ev({ status: 'done', currentStep: null }) })));
    TestBed.inject(RequestSync).notify('r1');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(api.getHrRequest.mock.calls.length).toBe(calls + 1);
    expect(text(el, '[data-test="request-status"]')).toBe('Виконано');
    expect(text(el, '[data-test="request-event-status"]')).toBe('стан: Виконана');
  });
});

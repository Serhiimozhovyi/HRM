import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Routes, provideRouter } from '@angular/router';
import { HrRequestHrEventDto, HrRequestsService, OffboardingService, OrgService } from 'api';
import { HttpErrorResponse } from '@angular/common/http';
import { Subject, of, throwError } from 'rxjs';
import { hrCard, noActions } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrEventsFeatures } from '../hr-events/hr-events-features';
import { ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { RequestCard } from './request-card';
import { HrRequestsFeatures } from './hr-requests-features';
import { RealtimeService } from '../../core/realtime/realtime.service';

const lazy = () => Promise.resolve([] as Routes);
const ev = (over: Partial<HrRequestHrEventDto> = {}): HrRequestHrEventDto => ({ id: 'e1', number: 'HE-000131', status: 'in_progress', currentStep: 'onec', currentStepName: null, ...over });

/** Наскрізний J-6 з боку запиту: рядок події на картці, посилання за правом читання подій, показ для ініціатора, оновлення після закриття події. */
describe('RequestCard · J-6 (запит → кадрова подія)', () => {
  const api = { getHrRequest: vi.fn(), claimHrRequest: vi.fn() };

  function setup(card = hrCard({ status: 'approved', hrEvent: ev() }), perms = ['hradmin.request.read'], routes: Routes = [{ path: 'hr-events', loadChildren: lazy }]) {
    TestBed.resetTestingModule();
    for (const f of Object.values(api)) f.mockReset();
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

  it('назва кроку — з сервера (currentStepName); довідник лише запасний для невідомої назви', async () => {
    const { fixture, el } = setup(hrCard({ status: 'approved', hrEvent: ev({ currentStep: 'prepare', currentStepName: 'Дані й документи (з сервера)' }) }));
    await fixture.whenStable();
    expect(text(el, '[data-test="request-event-step"]')).toBe('крок: Дані й документи (з сервера)');
    const fallback = setup(hrCard({ status: 'approved', hrEvent: ev({ currentStep: 'docnet', currentStepName: null }) }));
    await fallback.fixture.whenStable();
    expect(text(fallback.el, '[data-test="request-event-step"]')).toBe('крок: Підписання в DocNet');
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

  it('ініціатор БЕЗ hr-event.read, крок «Наказ у 1С» (onec): у всій картці немає посилання, номера/дати наказу чи строку кроку', async () => {
    const card = hrCard({ status: 'approved', hrEvent: ev({ currentStep: 'onec' }), actions: { ...noActions, canCopy: true, canEdit: true } });
    const { fixture, el } = setup(card, ['hradmin.request.create', 'hradmin.request.read']);
    await fixture.whenStable();
    const all = (el.textContent ?? '').replace(/\s+/g, ' ').replace('Наказ у 1С', '');
    expect(all).not.toMatch(/наказ|№/i);
    expect(text(el, '[data-test="request-event"]')).not.toMatch(/строк|\d{2}\.\d{2}\.\d{4}/i);
    expect(el.querySelector('a[href^="/hr-events"]')).toBeNull();
  });

  it('ініціатор (HRBP) З hr-event.read: посилання на подію є; картку події він бачить за правом журналу (Q-204)', async () => {
    const card = hrCard({ status: 'approved', hrEvent: ev(), actions: { ...noActions, canCopy: true, canEdit: true } });
    const { fixture, el } = setup(card, ['hradmin.request.create', 'hradmin.request.read', 'hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="request-event-link"]')?.getAttribute('href')).toBe('/hr-events/e1');
  });

  it('право на запит є, але сервер відповідає 404: «Запит недоступний», без дій і рядка події', async () => {
    const { fixture, el } = setup(undefined, ['hradmin.request.read', 'hradmin.hr-event.read']);
    api.getHrRequest.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture.componentRef.setInput('id', 'r2');
    await fixture.whenStable();
    expect(q(el, '[data-test="request-not-found"]')).not.toBeNull();
    expect(q(el, '[data-test="request-event"]')).toBeNull();
  });

  it('повільне перечитування (inboxChanged), що почалось до дії, не затирає свіжу картку після дії', async () => {
    const first = hrCard({ status: 'approved', hrEvent: ev(), actions: { ...noActions, canClaim: true } });
    const { fixture, el } = setup(first, ['hradmin.request.read', 'hradmin.request.handle']);
    await fixture.whenStable();
    const slow = new Subject<ReturnType<typeof hrCard>>();
    api.getHrRequest.mockReturnValue(slow);
    TestBed.inject(RealtimeService).inboxChanged$.next(); // читання №2 повисло
    api.claimHrRequest.mockReturnValue(of(hrCard({ status: 'approved', handlerName: 'Кадровик Свіжий', hrEvent: ev(), actions: noActions })));
    q(el, '[data-test="act-claim"]')!.click();
    await fixture.whenStable();
    expect(text(el, '[data-test="details"]')).toContain('Кадровик Свіжий');
    slow.next(first); // застаріла відповідь
    await fixture.whenStable();
    fixture.detectChanges();
    expect(text(el, '[data-test="details"]')).toContain('Кадровик Свіжий');
    expect(q(el, '[data-test="act-claim"]')).toBeNull();
  });
});

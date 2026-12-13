import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Routes, provideRouter } from '@angular/router';
import { HrEventCardDto, HrEventsService } from 'api';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { hrEventCard, hrEventStep, noEventActions } from '../../../testing/hr-event-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ControlFeatures } from '../hr-control/control-features';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { HrEventsFeatures } from './hr-events-features';
import { EventPanel } from './event-panel';

/**
 * Наскрізний J-6 з боку події: запит-джерело (номер, статус) сервер віддає лише тому, хто може його відкрити (Q-260); посилання — за ним і тоглом,
 * закриття події показує «Запит HR-… закрито» і перечитує «Вхідні».
 */
const lazy = () => Promise.resolve([] as Routes);

describe('EventPanel · J-6 (подія → запит-джерело)', () => {
  const api = { getHrEvent: vi.fn(), completeHrEventStep: vi.fn(), claimHrEvent: vi.fn(), listHrEventExchanges: vi.fn() };
  const refresh = vi.fn();
  const REQ = '11111111-1111-4111-8111-111111111111';
  const source = { id: REQ, number: 'HR-000041', status: 'approved', closed: false };
  const fromRequest = (over: Partial<HrEventCardDto> = {}) =>
    hrEventCard({ requestId: REQ, sourceRef: `hradmin.hr_request:${REQ}`, request: source, ...over }, { origin: 'request' });
  /** Відповідь для того, хто запит відкрити не може: сервер прибрав і номер, і id, і службовий ключ. */
  const hiddenRequest = () => hrEventCard({}, { origin: 'request' });

  function setup(card: HrEventCardDto, perms: string[], requestsOn = true) {
    TestBed.resetTestingModule();
    for (const f of Object.values(api)) f.mockReset();
    refresh.mockReset();
    api.getHrEvent.mockReturnValue(of(card));
    api.listHrEventExchanges.mockReturnValue(of([]));
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: 'hr-requests', loadChildren: lazy }]), provideTestI18n(), provideFakeAuth(perms),
      { provide: HrEventsService, useValue: api }, { provide: ManagerInbox, useValue: { refresh } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(requestsOn) } }, { provide: HrEventsFeatures, useValue: { moduleOn: signal(true) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } }, { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
    ] });
    const fixture = TestBed.createComponent(EventPanel);
    fixture.componentRef.setInput('id', 'e1');
    fixture.componentRef.setInput('tabOverride', 'steps');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;

  it('сервер дав запит-джерело: «Запит HR-000041» і «Відкрити запит-джерело» на /hr-requests/{id}; службового ключа немає', async () => {
    const { fixture, el } = setup(fromRequest(), ['hradmin.hr-event.read', 'hradmin.request.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')?.getAttribute('href')).toBe(`/hr-requests/${REQ}`);
    expect(q(el, '[data-test="fact-source"]')!.textContent).not.toContain('hradmin.hr_request');
    expect(q(el, '[data-test="fact-source"]')!.textContent).toContain('Запит HR-000041');
    expect(q(el, '[data-test="source-request-closed"]')).toBeNull();
  });

  it('запит-джерело закрито: поруч із номером — «запит закрито»', async () => {
    const { fixture, el } = setup(fromRequest({ request: { ...source, status: 'done', closed: true } }), ['hradmin.hr-event.read', 'hradmin.request.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-closed"]')!.textContent).toContain('запит закрито');
  });

  it('сервер запиту не дав (кадровик чи C&B без .request.read в області): джерело — «Запит HR» без номера й посилання', async () => {
    const { fixture, el } = setup(hiddenRequest(), ['hradmin.hr-event.read', 'hradmin.request.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')).toBeNull();
    expect(q(el, '[data-test="source-request-closed"]')).toBeNull();
    expect(q(el, '[data-test="fact-source"]')!.textContent).toContain('Запит HR');
    expect(q(el, '[data-test="fact-source"]')!.textContent).not.toContain('HR-0');
  });

  it('модуль запитів вимкнено (тогл): посилання немає, навіть із правом', async () => {
    const { fixture, el } = setup(fromRequest(), ['hradmin.hr-event.read', 'hradmin.request.read'], false);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')).toBeNull();
  });

  it('подія не з запиту (ручна, онбординг) — посилання на запит немає, навіть якщо право є', async () => {
    const { fixture, el } = setup(hrEventCard({ sourceRef: 'HE-manual' }, { origin: 'manual' }), ['hradmin.hr-event.read', 'hradmin.request.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')).toBeNull();
  });

  it('закриття події (останній крок) закрило запит: у результаті «Запит HR-000041 закрито», «Вхідні» перечитуються', async () => {
    const perms = ['hradmin.hr-event.read', 'hradmin.hr-event.handle', 'hradmin.request.read'];
    const open = fromRequest({ actions: { ...noEventActions, canComplete: true } });
    const doneCard = fromRequest({
      version: 9, actions: noEventActions, doneAt: '2026-12-12T09:00:00Z', request: { ...source, status: 'done', closed: true },
      steps: [hrEventStep(), hrEventStep({ code: 'onec', seq: 2 })],
    });
    doneCard.event.status = 'done';
    doneCard.event.currentStep = null;
    const { fixture, el } = setup(open, perms);
    api.completeHrEventStep.mockReturnValue(of(doneCard));
    await fixture.whenStable();
    q(el, '[data-test="act-complete"]')!.click();
    await fixture.whenStable();
    q(el, '[data-test="complete-save"]')!.click();
    await fixture.whenStable();
    expect(refresh).toHaveBeenCalled();
    expect(q(el, '[data-test="panel-result"]')!.textContent).toContain('Запит HR-000041 закрито');
    expect(q(el, '[data-test="panel-result"]')!.textContent).not.toMatch(/повідомл/i);
  });

  it('дія над подією без запиту-джерела про стан запиту не пише', async () => {
    const perms = ['hradmin.hr-event.read', 'hradmin.hr-event.handle'];
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }), perms);
    api.claimHrEvent.mockReturnValue(of(hrEventCard({ version: 4 })));
    await fixture.whenStable();
    q(el, '[data-test="act-claim"]')!.click();
    await fixture.whenStable();
    expect(q(el, '[data-test="panel-result"]')!.textContent).not.toContain('закрито');
  });

  it('право на запити є, але сервер відповідає 404 (запит поза областю): посилання є, а цільова картка запиту — «недоступний» (див. request-event-link.spec)', async () => {
    const { fixture, el } = setup(fromRequest(), ['hradmin.hr-event.read', 'hradmin.request.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')).not.toBeNull();
  });

  it('право на події є, але getHrEvent → 404: панель «Подію не знайдено», без дій і без посилань', async () => {
    const { fixture, el } = setup(fromRequest(), ['hradmin.hr-event.read', 'hradmin.request.read']);
    api.getHrEvent.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    fixture.componentRef.setInput('id', 'e2');
    await fixture.whenStable();
    expect(q(el, '[data-test="panel-notfound"]')).not.toBeNull();
    expect(q(el, '[data-test="source-request-link"]')).toBeNull();
    expect(q(el, '[data-test="actions"]')).toBeNull();
  });
});

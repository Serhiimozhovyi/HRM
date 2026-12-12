import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HrEventCardDto, HrEventsService } from 'api';
import { of } from 'rxjs';
import { hrEventCard, hrEventStep, noEventActions } from '../../../testing/hr-event-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { RequestSync } from '../hr-requests/request-sync';
import { ManagerInbox } from '../manager/manager-common';
import { EventPanel } from './event-panel';

/** Наскрізний J-6 з боку події: посилання на запит-джерело за правом читання запитів, закриття події повідомляє запит і «Вхідні». */
describe('EventPanel · J-6 (подія → запит-джерело)', () => {
  const api = { getHrEvent: vi.fn(), completeHrEventStep: vi.fn(), claimHrEvent: vi.fn(), listHrEventExchanges: vi.fn() };
  const refresh = vi.fn();
  const REQ = '11111111-1111-4111-8111-111111111111';
  const fromRequest = (over: Partial<HrEventCardDto> = {}) => hrEventCard({ requestId: REQ, sourceRef: `hradmin.hr_request:${REQ}`, ...over }, { origin: 'request' });

  function setup(card: HrEventCardDto, perms: string[], requestsOn = true) {
    TestBed.resetTestingModule();
    for (const f of Object.values(api)) f.mockReset();
    refresh.mockReset();
    api.getHrEvent.mockReturnValue(of(card));
    api.listHrEventExchanges.mockReturnValue(of([]));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
      { provide: HrEventsService, useValue: api }, { provide: ManagerInbox, useValue: { refresh } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(requestsOn) } },
    ] });
    const fixture = TestBed.createComponent(EventPanel);
    fixture.componentRef.setInput('id', 'e1');
    fixture.componentRef.setInput('tabOverride', 'steps');
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const q = (el: HTMLElement, sel: string) => el.querySelector(sel) as HTMLElement | null;

  it('є право читання запитів: «Відкрити запит-джерело» веде на /hr-requests/{id}; службовий ключ джерела людині не показується', async () => {
    const { fixture, el } = setup(fromRequest(), ['hradmin.hr-event.read', 'hradmin.request.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')?.getAttribute('href')).toBe(`/hr-requests/${REQ}`);
    expect(q(el, '[data-test="fact-source"]')!.textContent).not.toContain('hradmin.hr_request');
    expect(q(el, '[data-test="fact-source"]')!.textContent).toContain('Запит HR');
  });

  it('немає права читання запитів (кадровик без .request.read, C&B): джерело — текст без посилання', async () => {
    const { fixture, el } = setup(fromRequest(), ['hradmin.hr-event.read']);
    await fixture.whenStable();
    expect(q(el, '[data-test="source-request-link"]')).toBeNull();
    expect(q(el, '[data-test="fact-source"]')!.textContent).toContain('Запит HR');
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

  it('закриття події (останній крок): запит-джерело повідомляється, «Вхідні» перечитуються, у результаті — що запит закривається разом з подією', async () => {
    const perms = ['hradmin.hr-event.read', 'hradmin.hr-event.handle', 'hradmin.request.read'];
    const open = fromRequest({ actions: { ...noEventActions, canComplete: true } });
    const doneCard = fromRequest({
      version: 9, actions: noEventActions, doneAt: '2026-12-12T09:00:00Z',
      steps: [hrEventStep(), hrEventStep({ code: 'onec', seq: 2 })],
    });
    doneCard.event.status = 'done';
    doneCard.event.currentStep = null;
    const { fixture, el } = setup(open, perms);
    api.completeHrEventStep.mockReturnValue(of(doneCard));
    const seen: string[] = [];
    TestBed.inject(RequestSync).changed$.subscribe((id) => seen.push(id));
    await fixture.whenStable();
    q(el, '[data-test="act-complete"]')!.click();
    await fixture.whenStable();
    q(el, '[data-test="complete-save"]')!.click();
    await fixture.whenStable();
    expect(seen).toEqual([REQ]);
    expect(refresh).toHaveBeenCalled();
    expect(q(el, '[data-test="panel-result"]')!.textContent).toContain('Запит-джерело закривається разом із подією');
  });

  it('дія над подією без запиту-джерела запит не повідомляє і про закриття запиту не пише', async () => {
    const perms = ['hradmin.hr-event.read', 'hradmin.hr-event.handle'];
    const { fixture, el } = setup(hrEventCard({ actions: { ...noEventActions, canClaim: true } }), perms);
    api.claimHrEvent.mockReturnValue(of(hrEventCard({ version: 4 })));
    const seen: string[] = [];
    TestBed.inject(RequestSync).changed$.subscribe((id) => seen.push(id));
    await fixture.whenStable();
    q(el, '[data-test="act-claim"]')!.click();
    await fixture.whenStable();
    expect(seen).toEqual([]);
    expect(q(el, '[data-test="panel-result"]')!.textContent).not.toContain('Запит-джерело');
  });
});

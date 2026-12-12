import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningRequestDto, LearningTriggerRunDto } from 'api';
import { Observable, Subject, firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { HomeQueue, HomeQueueConfig } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { DEVELOPMENT_ROUTES } from './development.routes';

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }
const ROUTES: Routes = [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'development', children: DEVELOPMENT_ROUTES },
] }];

const request = (id: string, over: Partial<LearningRequestDto> = {}): LearningRequestDto => ({
  id, assignmentId: null, createdOn: '2026-12-01', dateFrom: '2027-01-10', dateTo: '2027-01-20', departmentId: 'd1', departmentName: 'Тестовий підрозділ',
  dueOn: '2026-12-15', format: 'offline', hrRequestId: `hr-${id}`, hrRequestNumber: `HR-${id}`, overdue: false, personName: `Тест Працівник ${id}`,
  programTitle: `Курс ${id}`, provider: null, status: 'new', ...over,
});
const run = (id: string, over: Partial<LearningTriggerRunDto> = {}): LearningTriggerRunDto => ({
  id, activeRules: 3, awaitingDecision: true, decidedAt: null, finishedAt: '2026-12-11T06:00:00Z', hires: 2, managers: 0, reason: 'schedule',
  startedAt: '2026-12-11T05:00:00Z', status: 'held', transfers: 1, version: 4, ...over,
});
const plan = (id: string) => ({
  id, changedSinceAcknowledged: false, departmentId: 'd1', departmentName: 'Тестовий підрозділ', isOwner: false, nextReviewOn: '2026-12-10', ownerName: null,
  periodFrom: '2026-06-01', periodTo: '2027-05-31', person: { personId: 'p1', fullName: `Тест Особа ${id}`, positionName: 'Агроном', departmentName: 'Тестовий підрозділ' },
  progress: { done: 2, total: 5 }, reviewDue: true, status: 'active', title: 'План розвитку', version: 7,
});

describe('F-108: розвиток і навчання', () => {
  const api = {
    listLearningRequests: vi.fn(), assignLearningRequest: vi.fn(), listLearningCourses: vi.fn(),
    listLearningTriggerRuns: vi.fn(), listLearningTriggerRunEvents: vi.fn(), confirmLearningTriggerRun: vi.fn(),
    listDevelopmentPlans: vi.fn(), reviewDevelopmentPlan: vi.fn(), getDevelopmentPlan: vi.fn(), getLearningRequest: vi.fn(),
  };
  beforeEach(() => {
    for (const f of Object.values(api)) f.mockReset();
    api.listLearningCourses.mockReturnValue(of({ items: [{ id: 'course1', title: 'Охорона праці', provider: 'Тест', status: 'active' }], nextCursor: null }));
    api.listLearningTriggerRunEvents.mockReturnValue(of({ items: [
      { id: 'e1', trigger: 'hire', person: { id: 'p1', name: 'Тест Новачок' }, position: { id: 'x', name: 'Агроном' }, department: { id: 'd1', name: 'Підрозділ' },
        detectedAt: '', occurredOn: '', previousPosition: null, processedAt: null }], nextCursor: null }));
  });

  function configure(perms: string[]) {
    TestBed.configureTestingModule({ providers: [
      provideRouter(ROUTES), provideTestI18n(), provideFakeAuth(perms),
      { provide: DevelopmentService, useValue: api },
      { provide: ManagerInbox, useValue: { refresh: vi.fn() } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: OffboardingFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ] });
  }
  async function mount(perms: string[], cfg: (s: HomeSources) => HomeQueueConfig, url = '/') {
    configure(perms);
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    current = cfg(TestBed.inject(HomeSources));
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    return { el, harness, stable: () => harness.fixture.whenStable() };
  }
  const $ = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);
  const rows = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="hq-row"]')].map((r) => r.dataset['key']);
  const select = (el: HTMLElement, sel: string, v: string) => { const s = el.querySelector<HTMLSelectElement>(sel)!; s.value = v; s.dispatchEvent(new Event('change')); };
  const input = (el: HTMLElement, sel: string, v: string, ev = 'change') => { const s = el.querySelector<HTMLInputElement>(sel)!; s.value = v; s.dispatchEvent(new Event(ev)); };

  it('F-108/1: курс і строк → «Призначити» для вибраного запиту; повторний клік під час запиту заблокований; після успіху запит зникає з відкритих', async () => {
    api.listLearningRequests.mockReturnValueOnce(of({ items: [request('r1'), request('r2')] })).mockReturnValue(of({ items: [request('r2')] }));
    const pending = new Subject<unknown>();
    api.assignLearningRequest.mockReturnValue(pending as Observable<unknown>);
    const { el, stable } = await mount(['development.request.handle', 'development.catalog.read'], (s) => s.learningRequests());
    expect(api.listLearningRequests).toHaveBeenCalledWith({ status: 'new' }, expect.anything());
    $(el, '[data-test="hq-row"][data-key="r1"]')!.click();
    await stable();
    select(el, '[data-test="learn-course"]', 'course1');
    input(el, '[data-test="learn-due"]', '2027-01-31');
    await stable();
    $(el, '[data-test="learn-assign"]')!.click();
    await stable();
    $(el, '[data-test="learn-assign-confirm"]')!.click();
    await stable();
    $(el, '[data-test="learn-assign-confirm"]')!.click();
    expect(api.assignLearningRequest).toHaveBeenCalledTimes(1);
    expect(api.assignLearningRequest.mock.calls[0][0]).toEqual({ id: 'r1', body: { courseId: 'course1', dueOn: '2027-01-31', newCourse: null } });
    pending.next({}); pending.complete();
    await stable();
    expect(rows(el)).toEqual(['r2']);
  });

  it('F-108/1: за відмови введені курс і строк лишаються', async () => {
    api.listLearningRequests.mockReturnValue(of({ items: [request('r1')] }));
    api.assignLearningRequest.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409 })));
    const { el, stable } = await mount(['development.request.handle'], (s) => s.learningRequests());
    $(el, '[data-test="hq-row"]')!.click();
    await stable();
    select(el, '[data-test="learn-course"]', 'course1');
    input(el, '[data-test="learn-due"]', '2027-01-31');
    await stable();
    $(el, '[data-test="learn-assign"]')!.click();
    await stable();
    $(el, '[data-test="learn-assign-confirm"]')!.click();
    await stable();
    expect(el.querySelector<HTMLSelectElement>('[data-test="learn-course"]')!.value).toBe('course1');
    expect(el.querySelector<HTMLInputElement>('[data-test="learn-due"]')!.value).toBe('2027-01-31');
    expect(rows(el)).toEqual(['r1']);
  });

  it('F-108/2: склад показаного пакета і підтвердження з його ID; після успіху пакет виходить із відкритих', async () => {
    api.listLearningTriggerRuns.mockReturnValueOnce(of({ items: [run('run1'), run('old', { awaitingDecision: false })], nextCursor: null }))
      .mockReturnValue(of({ items: [], nextCursor: null }));
    api.confirmLearningTriggerRun.mockReturnValue(of({}));
    const { el, stable } = await mount(['development.rule.manage'], (s) => s.learningRuns());
    expect(rows(el)).toEqual(['run1']);
    $(el, '[data-test="hq-row"]')!.click();
    await stable();
    expect(api.listLearningTriggerRunEvents).toHaveBeenCalledWith({ id: 'run1' }, expect.anything());
    expect($(el, '[data-test="learn-run-events"]')!.textContent).toContain('Тест Новачок');
    $(el, '[data-test="learn-run-start"]')!.click();
    await stable();
    $(el, '[data-test="learn-run-confirm"]')!.click();
    await stable();
    expect(api.confirmLearningTriggerRun).toHaveBeenCalledWith({ id: 'run1', body: { version: 4 } }, expect.anything());
    expect(rows(el)).toEqual([]);
  });

  it('F-108/2: тайм-аут — повтор спершу звіряє стан; пакет уже вирішено — другого підтвердження немає', async () => {
    api.listLearningTriggerRuns.mockReturnValueOnce(of({ items: [run('run1')], nextCursor: null }))
      .mockReturnValue(of({ items: [run('run1', { awaitingDecision: false, status: 'confirmed' })], nextCursor: null }));
    api.confirmLearningTriggerRun.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 504 })));
    const { el, stable } = await mount(['development.rule.manage'], (s) => s.learningRuns());
    $(el, '[data-test="hq-row"]')!.click();
    await stable();
    $(el, '[data-test="learn-run-start"]')!.click();
    await stable();
    $(el, '[data-test="learn-run-confirm"]')!.click();
    await stable();
    expect($(el, '[data-test="learn-run-error"]')).not.toBeNull();
    $(el, '[data-test="learn-run-confirm"]')!.click();
    await stable();
    expect(api.confirmLearningTriggerRun).toHaveBeenCalledTimes(1);
    expect(api.listLearningTriggerRuns.mock.calls.length).toBeGreaterThanOrEqual(2);
    expect(rows(el)).toEqual([]);
  });

  it('F-108/3: оцінка прогресу ІПР через reviewDevelopmentPlan з версією; черга показує серверний результат', async () => {
    api.listDevelopmentPlans.mockReturnValueOnce(of({ items: [plan('i1'), plan('i2')], nextCursor: null })).mockReturnValue(of({ items: [plan('i2')], nextCursor: null }));
    api.reviewDevelopmentPlan.mockReturnValue(of({}));
    const { el, stable } = await mount(['development.idp.manage'], (s) => s.learningPlans());
    expect(api.listDevelopmentPlans).toHaveBeenCalledWith({ status: 'active', reviewDue: true }, expect.anything());
    $(el, '[data-test="hq-row"][data-key="i1"]')!.click();
    await stable();
    input(el, '[data-test="learn-review-comment"]', 'Дві дії виконано вчасно', 'input');
    input(el, '[data-test="learn-review-next"]', '2027-03-01');
    await stable();
    $(el, '[data-test="learn-review-save"]')!.click();
    await stable();
    $(el, '[data-test="learn-review-confirm"]')!.click();
    await stable();
    expect(api.reviewDevelopmentPlan).toHaveBeenCalledWith({ id: 'i1', body: { comment: 'Дві дії виконано вчасно', nextReviewOn: '2027-03-01', version: 7 } });
    expect(rows(el)).toEqual(['i2']);
  });

  it('F-108/3: без права запису — лише перегляд', async () => {
    api.listDevelopmentPlans.mockReturnValue(of({ items: [plan('i1')], nextCursor: null }));
    const { el, stable } = await mount([], (s) => s.learningPlans());
    $(el, '[data-test="hq-row"]')!.click();
    await stable();
    expect($(el, '[data-test="learn-review"]')).toBeNull();
    expect($(el, '[data-test="hq-detail"]')).not.toBeNull();
  });

  it('F-201: пряма адреса з «Вхідних» відкриває чергу розділу з панеллю цього пункту', async () => {
    api.listLearningRequests.mockReturnValue(of({ items: [request('r1'), request('r2')] }));
    const { el } = await mount(['development.request.handle'], (s) => s.learningRequests(), '/development/requests/r2');
    expect(decodeURIComponent(TestBed.inject(Router).url)).toBe('/development?peek=learningRequests:r2');
    expect($(el, 'ui-drawer h2')!.textContent).toContain('Курс r2');
  });

  it('F-108/3: вимкнений модуль — пряма адреса показує стан F-201 без запиту деталей', async () => {
    api.listDevelopmentPlans.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    const { el } = await mount(['development.idp.manage'], (s) => s.learningPlans(), '/development/idps/i9');
    // Адреса веде в чергу розділу; список відповів 404 — стан «вимкнено», панель не відкривається, деталі не читаються.
    expect(TestBed.inject(Router).url.startsWith('/development')).toBe(true);
    expect(api.listDevelopmentPlans).toHaveBeenCalled();
    expect($(el, '[data-test="hq-off"]')).not.toBeNull();
    expect($(el, '[data-test="hq-detail"]')).toBeNull();
    expect(api.getDevelopmentPlan).not.toHaveBeenCalled();
    expect(api.getLearningRequest).not.toHaveBeenCalled();
  });
});

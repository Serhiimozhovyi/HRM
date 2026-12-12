import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { ExitAnalyticsDto, ManagerCabinetService, OffboardingService, OnboardingService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { TranslocoService } from '@jsverse/transloco';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { exitListItem } from '../../../testing/offboarding-fixtures';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { OnboardingCaseLink } from '../onboarding/onboarding-case-link';
import { HomeQueue, HomeQueueConfig } from './home-queue';
import { EXITS_LIMIT, HomeSources, kyivWeek } from './home-sources';
import { HrbpHome } from './hrbp-home';

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }
const lazy = () => Promise.resolve([] as Routes);
const ROUTES: Routes = [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'offboarding', loadChildren: lazy },
  { path: 'onboarding', loadChildren: lazy },
] }];

const caseItem = { id: 'case1', status: 'in_progress', tasksDone: 2, tasksTotal: 5 };

// ---------- F-014 ----------

describe('F-014: справа адаптації в картці найму', () => {
  const list = vi.fn();
  const create = vi.fn();
  function setup(perms = ['onboarding.case.read']) {
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
      { provide: OnboardingService, useValue: { listOnboardingCases: list, createOnboardingCase: create } },
    ] });
    const f = TestBed.createComponent(OnboardingCaseLink);
    f.componentRef.setInput('applicationId', 'app1');
    return { f, el: f.nativeElement as HTMLElement };
  }
  beforeEach(() => { list.mockReset(); create.mockReset(); });

  it('F-014/1: пошук за applicationId; знайдена справа відкриває свій план', async () => {
    list.mockReturnValue(of({ items: [caseItem], nextCursor: null }));
    const { f, el } = setup();
    await f.whenStable();
    expect(list).toHaveBeenCalledWith({ applicationId: 'app1', limit: 1 }, expect.anything());
    expect(el.querySelector('[data-test="onboarding-link-a"]')!.getAttribute('href')).toBe('/onboarding/case1');
    expect(el.textContent).toContain('план: 2 з 5');
  });

  it('F-014/1: успішний нуль — «Пов’язаної справи адаптації немає»; збій — «Повторити» перечитує', async () => {
    list.mockReturnValue(of({ items: [], nextCursor: null }));
    const a = setup();
    await a.f.whenStable();
    expect(a.el.querySelector('[data-test="onboarding-link-none"]')!.textContent).toContain('Пов\'язаної справи адаптації немає');

    TestBed.resetTestingModule();
    list.mockReset().mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 }))).mockReturnValueOnce(of({ items: [caseItem], nextCursor: null }));
    const b = setup();
    await b.f.whenStable();
    expect(b.el.querySelector('[data-test="onboarding-link-error"]')).not.toBeNull();
    b.el.querySelector<HTMLButtonElement>('[data-test="onboarding-link-retry"]')!.click();
    await b.f.whenStable();
    expect(list).toHaveBeenCalledTimes(2);
    expect(b.el.querySelector('[data-test="onboarding-link-a"]')).not.toBeNull();
  });

  it('F-014/1: відмова в доступі не розкриває наявність справи', async () => {
    list.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const { f, el } = setup();
    await f.whenStable();
    expect(el.querySelector('[data-test="onboarding-link"]')).toBeNull();
  });

  it('F-014/2: без справи інтерфейс не обіцяє прив’язаного створення — лише ручна справа в розділі адаптації без applicationId', async () => {
    list.mockReturnValue(of({ items: [], nextCursor: null }));
    const { f, el } = setup(['onboarding.case.read', 'onboarding.case.manage']);
    await f.whenStable();
    const manual = el.querySelector<HTMLAnchorElement>('[data-test="onboarding-link-manual"]')!;
    expect(manual.getAttribute('href')).toBe('/onboarding/new');
    expect(el.textContent).toContain('без прив\'язки до цього найму');
    expect(create).not.toHaveBeenCalled();
  });
});

// ---------- F-203 ----------

describe('F-203: звільнення цього тижня', () => {
  const listExitCases = vi.fn();
  beforeEach(() => {
    listExitCases.mockReset();
    TestBed.configureTestingModule({ providers: [
      provideRouter(ROUTES), provideTestI18n(), provideFakeAuth(['offboarding.case.manage']),
      { provide: OffboardingService, useValue: { listExitCases } },
      { provide: OffboardingFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ManagerInbox, useValue: { refresh: vi.fn() } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ] });
  });
  async function mount(now: Date) {
    // Підпис прогресу перекладається в джерелі — словник має бути завантажений до першого читання.
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    current = TestBed.inject(HomeSources).exitsThisWeek(now);
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/', Host);
    await harness.fixture.whenStable();
    return harness.fixture.nativeElement as HTMLElement;
  }
  const keys = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="hq-row"]')].map((r) => r.dataset['key']);

  it('F-203/1: тиждень у Києві біля межі — понеділок і неділя включно', () => {
    // неділя 23:30 за Києвом (21:30 UTC) — ще поточний тиждень
    expect(kyivWeek(new Date('2026-12-13T21:30:00Z'))).toEqual({ from: '2026-12-07', to: '2026-12-13' });
    // понеділок 00:30 за Києвом (неділя 22:30 UTC) — уже наступний
    expect(kyivWeek(new Date('2026-12-13T22:30:00Z'))).toEqual({ from: '2026-12-14', to: '2026-12-20' });
  });

  it('F-203/1: запит з from/to тижня, рядків поза періодом немає, прогрес — серверні done/total', async () => {
    listExitCases.mockReturnValue(of({ items: [
      exitListItem({ id: 'in', lastDay: '2026-12-12', tasksDone: 3, tasksTotal: 7 }),
      exitListItem({ id: 'out', lastDay: '2026-12-21' }),
    ], nextCursor: null }));
    const el = await mount(new Date('2026-12-12T08:00:00Z'));
    expect(listExitCases).toHaveBeenCalledWith({ from: '2026-12-07', to: '2026-12-13', limit: EXITS_LIMIT }, expect.anything());
    expect(keys(el)).toEqual(['in']);
    expect(el.querySelector('[data-test="hq-row"]')!.textContent).toContain('Обхідний: 3 з 7');
  });

  it('F-203/2: порядок за ID — у межах вибірки сортуємо за останнім днем; за курсора — позначка й перехід до списку з тим самим періодом', async () => {
    listExitCases.mockReturnValue(of({ items: [
      exitListItem({ id: 'c', lastDay: '2026-12-11' }), exitListItem({ id: 'a', lastDay: '2026-12-08' }), exitListItem({ id: 'b', lastDay: '2026-12-11' }),
    ], nextCursor: 'k' }));
    const el = await mount(new Date('2026-12-09T08:00:00Z'));
    expect(keys(el)).toEqual(['a', 'b', 'c']);
    expect(el.querySelector('[data-test="hq-note"]')!.textContent).toContain('Показано частину справ');
    const all = el.querySelector<HTMLAnchorElement>('[data-test="hq-all"]')!;
    expect(all.getAttribute('href')).toBe('/offboarding?from=2026-12-07&to=2026-12-13');
  });
});

// ---------- F-102 ----------

describe('F-102: віджети HRBP', () => {
  const vacancies = vi.fn(); const newcomers = vi.fn(); const analytics = vi.fn();
  const okAnalytics = (over: Partial<ExitAnalyticsDto> = {}) =>
    ({ period: 'quarter', from: '2026-10-01', to: '2027-01-01', minGroup: 5, suppressed: false, total: 4, byCategory: null, byReason: null, interviews: null, scores: null, ...over } as unknown as ExitAnalyticsDto);

  function setup(roots: { id: string; name: string }[]) {
    for (const f of [vacancies, newcomers, analytics]) f.mockReset();
    vacancies.mockReturnValue(of({ ageThresholds: [], items: [
      { vacancyId: 'v1', title: 'Агроном', departmentName: 'Відділення 1', slaOverdue: 2, ageDays: 30 },
      { vacancyId: 'v2', title: 'Механізатор', departmentName: 'Відділення 1', slaOverdue: 0, ageDays: 5 },
    ] }));
    newcomers.mockReturnValue(of({ items: [{ caseId: 'n1', newcomerName: 'Тест Новачок', positionName: 'Агроном', departmentName: 'Відділення 1', tasksOverdue: 1 }] }));
    analytics.mockReturnValue(of(okAnalytics()));
    const scope = { scope: signal({ roots, sections: {} }), departmentId: signal<string | null>(null), loaded: signal(true), off: signal(false), failed: signal(false),
      load: () => Promise.resolve(), clear: vi.fn(), select: vi.fn() };
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['manager.cabinet.read', 'offboarding.analytics.read']),
      { provide: ManagerCabinetService, useValue: { getManagerVacancies: vacancies, getManagerNewcomers: newcomers } },
      { provide: OffboardingService, useValue: { getExitAnalytics: analytics } },
      { provide: ManagerScope, useValue: scope },
    ] });
    const f = TestBed.createComponent(HrbpHome);
    return { f, el: f.nativeElement as HTMLElement, scope };
  }
  const ROOT = [{ id: 'd1', name: 'Відділення 1' }];

  it('F-102/1: збій одного джерела не ховає інших; повтор — лише для нього', async () => {
    const { f, el } = setup(ROOT);
    newcomers.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 500 })));
    await f.whenStable();
    expect(el.querySelector('[data-test="hrbp-vacancies-sum"]')!.textContent).toContain('Відкрито 2 · прострочено 1');
    expect(el.querySelector('[data-test="hrbp-turnover-total"]')!.textContent).toContain('4');
    expect(el.querySelector('[data-test="hrbp-newcomers-retry"]')).not.toBeNull();
    el.querySelector<HTMLButtonElement>('[data-test="hrbp-newcomers-retry"]')!.click();
    await f.whenStable();
    expect(newcomers).toHaveBeenCalledTimes(2);
    expect(vacancies).toHaveBeenCalledTimes(1);
    expect(analytics).toHaveBeenCalledTimes(1);
    expect(el.querySelector('[data-test="hrbp-newcomers-sum"]')!.textContent).toContain('з простроченими задачами 1');
    // три окремі джерела, не рейтинг
    expect(el.textContent).toContain('це не загальний рейтинг ризиків');
  });

  it('F-102/2: плинність відкривається з підрозділом і періодом', async () => {
    const { f, el } = setup(ROOT);
    await f.whenStable();
    expect(analytics).toHaveBeenCalledWith(expect.objectContaining({ period: 'quarter', departmentId: 'd1' }), expect.anything());
    const href = el.querySelector<HTMLAnchorElement>('[data-test="hrbp-turnover-open"]')!.getAttribute('href')!;
    expect(href).toContain('/offboarding/analytics?');
    expect(href).toContain('departmentId=d1');
    expect(href).toContain('period=quarter');
  });

  it('F-102/3: без області — пояснення і жодного запиту', async () => {
    const { f, el } = setup([]);
    await f.whenStable();
    expect(el.querySelector('[data-test="hrbp-no-scope"]')).not.toBeNull();
    expect(vacancies).not.toHaveBeenCalled();
    expect(newcomers).not.toHaveBeenCalled();
    expect(analytics).not.toHaveBeenCalled();
  });

  it('F-102/3: прихований агрегат відрізняється від нуля; відмова для іншого підрозділу прибирає попередні числа', async () => {
    const { f, el, scope } = setup([...ROOT, { id: 'd2', name: 'Відділення 2' }]);
    analytics.mockReturnValueOnce(of(okAnalytics({ suppressed: true, total: null })));
    await f.whenStable();
    expect(el.querySelector('[data-test="hrbp-turnover-hidden"]')!.textContent).toContain('менша за 5');
    expect(el.querySelector('[data-test="hrbp-turnover-zero"]')).toBeNull();

    analytics.mockReturnValueOnce(of(okAnalytics({ suppressed: false, total: null })));
    scope.departmentId.set('d2');
    await f.whenStable();
    expect(el.querySelector('[data-test="hrbp-turnover-zero"]')).not.toBeNull();
    expect(el.querySelector('[data-test="hrbp-turnover-hidden"]')).toBeNull();

    analytics.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 404 })));
    vacancies.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 403 })));
    scope.departmentId.set('d1');
    await f.whenStable();
    expect(el.querySelector('[data-test="hrbp-turnover-forbidden"]')).not.toBeNull();
    expect(el.querySelector('[data-test="hrbp-vacancies-forbidden"]')).not.toBeNull();
    expect(el.querySelector('[data-test="hrbp-vacancies-sum"]')).toBeNull();
    expect(el.textContent).not.toContain('Механізатор');
  });
});

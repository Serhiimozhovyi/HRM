import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { DevelopmentService, ManagerCabinetService, MilitaryService, OffboardingService, OnboardingService, PsychologyService, RecruitingService, ReportsService } from 'api';
import { of } from 'rxjs';
import { inboxFx, inboxItem, scopeFx, vacanciesFx, vacancyRow } from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { routes } from '../../app.routes';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { ManagerInboxPage } from '../manager/manager-inbox';
import { Dashboard, ROLE_ORDER } from './dashboard';

const FIVE = [
  inboxItem({ key: 'a', overdue: true }), inboxItem({ key: 'b', overdue: true, dueOn: '2026-12-01' }),
  inboxItem({ key: 'c', dueOn: '2027-01-20' }), inboxItem({ key: 'd', dueOn: '2027-01-21' }), inboxItem({ key: 'e', dueOn: null }),
];
const emptyPage = { items: [], total: 0, facets: [], nextCursor: null };

const PERMS = {
  manager: ['manager.cabinet.read', 'manager.team.read', 'recruiting.vacancy.read', 'recruiting.candidate.read'],
  recruiter: ['recruiting.candidate.read', 'recruiting.candidate.write', 'recruiting.vacancy.read'],
  hrAdmin: ['manager.cabinet.read', 'offboarding.analytics.read', 'offboarding.case.manage', 'hradmin.hr-event.handle', 'recruiting.candidate.read', 'recruiting.candidate.write', 'recruiting.vacancy.read'],
  hrbp: ['manager.cabinet.read', 'offboarding.analytics.read', 'hradmin.hr-event.read'],
  employee: ['onboarding.my-plan', 'onboarding.task.execute'],
  psych: ['psych.workspace', 'onboarding.my-plan', 'onboarding.task.execute'],
  military: ['hradmin.military.read', 'onboarding.my-plan', 'onboarding.task.execute'],
  learning: ['development.request.handle', 'onboarding.my-plan', 'onboarding.task.execute'],
  cnb: ['reports.alert.read', 'onboarding.my-plan', 'onboarding.task.execute'],
};
const page = { items: [], slots: [], nextCursor: null };

async function mount(role: keyof typeof PERMS) {
  const cabinet = {
    getManagerScope: () => of(scopeFx()),
    getManagerInbox: vi.fn(() => of(inboxFx(FIVE))),
    getManagerVacancies: vi.fn(() => of(vacanciesFx([vacancyRow(), vacancyRow({ vacancyId: 'v2', title: 'Тракторист', slaOverdue: 0, applications: 3 })]))),
    getManagerNewcomers: () => of({ items: [] }), getManagerSummary: () => of({}),
  };
  TestBed.configureTestingModule({ providers: [
    provideTestI18n(), provideRouter(routes), provideFakeAuth(PERMS[role]),
    { provide: ManagerCabinetService, useValue: cabinet },
    { provide: RecruitingService, useValue: { searchCandidates: () => of(emptyPage), listStages: () => of([]) } },
    { provide: OffboardingService, useValue: { listExitCases: () => of({ items: [], nextCursor: null }), getExitAnalytics: () => of({}) } },
    { provide: PsychologyService, useValue: { getPsychSchedule: () => of(page) } },
    { provide: MilitaryService, useValue: { listMilitaryRecords: () => of(page) } },
    { provide: DevelopmentService, useValue: { listLearningRequests: () => of(page) } },
    { provide: ReportsService, useValue: { listHrMetricAlerts: () => of(page) } },
    { provide: OnboardingService, useValue: { listOnboardingTasks: () => of({ items: [], nextCursor: null }), listMyMentees: () => of([]), getMyOnboardingPlan: () => of({ hasPlan: true, status: 'probation', dayNumber: 3, tasks: [], forms: [], paperMode: false }) } },
  ] });
  await TestBed.inject(ManagerScope).load();
  const fixture = TestBed.createComponent(Dashboard);
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  return { fixture, el: fixture.nativeElement as HTMLElement, cabinet };
}
/** Порядок перших зустрінутих ключів у DOM. */
const order = (el: HTMLElement, keys: string[]) =>
  keys.map((k) => [k, el.querySelector(`[data-test="${k}"]`)] as const).filter(([, n]) => n).map(([k, n]) => [k, n!] as const)
    .sort(([, a], [, b]) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1)).map(([k]) => k);
const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

describe('Головна за роллю (S2)', () => {
  it('кожен список порядку містить усі блоки (видимість — за правами)', () => {
    const sets = Object.values(ROLE_ORDER).map((o) => [...o].sort().join());
    expect(new Set(sets).size).toBe(1);
  });

  it('керівник: перший рядок — рішення, прострочено, кабінет; без блоку «Робочий день рекрутера»; компактний підбір нижче', async () => {
    const { el } = await mount('manager');
    expect(q(el, '[data-test="home-recruiter"]')).toBeNull();
    expect(order(el, ['home-manager', 'home-queue-manager', 'home-recruiting-compact', 'home-recruiter'])).toEqual(['home-manager', 'home-queue-manager', 'home-recruiting-compact']);
    expect(text(q(el, '[data-test="home-manager-decisions"]'))).toBe('5Мої рішення');
    expect(text(q(el, '[data-test="home-manager-overdue"]'))).toBe('2Прострочено');
    expect(q(el, '[data-test="home-manager-link"]')!.getAttribute('href')).toBe('/manager');
  });

  it('керівник: «Прострочено» відкриває «Вхідні» одним кліком; числа збігаються з вибіркою «Вхідних»', async () => {
    const { el } = await mount('manager');
    const link = q(el, '[data-test="home-manager-overdue"]')!;
    expect(link.getAttribute('href')).toBe('/manager/inbox?overdue=1');
    // «Вхідні» з тим самим фільтром: стільки рядків у групі прострочених, скільки на плитці
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [
      provideTestI18n(), provideRouter([{ path: 'inbox', component: ManagerInboxPage }]), provideFakeAuth(PERMS.manager),
      { provide: ManagerCabinetService, useValue: { getManagerInbox: () => of(inboxFx(FIVE)) } },
    ] });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/inbox?overdue=1', ManagerInboxPage);
    await harness.fixture.whenStable();
    const pe = harness.fixture.nativeElement as HTMLElement;
    expect(pe.querySelectorAll('[data-test="inbox-item"]').length).toBe(2);
    expect(pe.querySelector('[data-test="group-week"]')).toBeNull();
    expect(TestBed.inject(ManagerInbox).total()).toBe(5);
    expect(TestBed.inject(ManagerInbox).overdue()).toBe(2);
  });

  it('керівник без прострочених: плитка без посилання; підбір — лише власні вакансії, числа ведуть у відфільтрований список', async () => {
    const m = await mount('manager');
    expect(m.cabinet.getManagerVacancies).toHaveBeenCalledWith(expect.objectContaining({ mine: true }), expect.anything());
    expect(text(q(m.el, '[data-test="rc-vacancies"]'))).toBe('2 Мої вакансії');
    expect(text(q(m.el, '[data-test="rc-applications"]'))).toBe('27 Кандидатів у роботі');
    expect(q(m.el, '[data-test="rc-overdue"]')!.getAttribute('href')).toBe('/manager/vacancies?mine=1&sla=overdue');
    TestBed.resetTestingModule();
    const calm = await mountCalm();
    expect(q(calm, '[data-test="home-manager-overdue"]')).toBeNull();
    expect(q(calm, '[data-test="home-manager-overdue-none"]')).not.toBeNull();
    expect(q(calm, '[data-test="hq-compact"]')).not.toBeNull();
  });

  it('рекрутер: робочий день першим; плитки керівника немає', async () => {
    const { el } = await mount('recruiter');
    expect(q(el, '[data-test="home-manager"]')).toBeNull();
    expect(q(el, '[data-test="home-recruiter"]')).not.toBeNull();
    expect(q(el, '[data-test="home-recruiting-compact"]')).toBeNull();
  });

  it('кадровик: Вхідні (кадрові події, строки, дії) раніше за підбір; HRBP: ризики призначених підрозділів першими', async () => {
    const hr = await mount('hrAdmin');
    expect(order(hr.el, ['home-queue-manager', 'home-queue-exits', 'home-hrbp', 'home-recruiter'])).toEqual(['home-queue-manager', 'home-queue-exits', 'home-hrbp', 'home-recruiter']);
    expect(q(hr.el, '[data-test="home-manager-decisions"]')).toBeNull();
    TestBed.resetTestingModule();
    const bp = await mount('hrbp');
    expect(order(bp.el, ['home-hrbp', 'home-queue-manager', 'home-manager'])).toEqual(['home-hrbp', 'home-queue-manager', 'home-manager']);
  });

  it('працівник: свій план і задачі, без блоків керівника й рекрутера', async () => {
    const { el } = await mount('employee');
    expect(order(el, ['home-my-plan', 'home-queue-tasks'])).toEqual(['home-my-plan', 'home-queue-tasks']);
    expect(q(el, '[data-test="home-recruiter"]')).toBeNull();
    expect(q(el, '[data-test="home-manager"]')).toBeNull();
  });
});

describe('«Вхідні»: підпис переходу за видом пункту (S8)', () => {
  it('конкретна мета замість «Відкрити»; невідомий вид — «Відкрити»', async () => {
    const items = [
      inboxItem({ key: 'a', kind: 'recruiting.manager-decision', link: '/recruiting/applications/a1' }),
      inboxItem({ key: 'b', kind: 'hr-events.step', module: 'HrAdmin', link: '/recruiting/applications/a2' }),
      inboxItem({ key: 'c', kind: 'processes.approval', module: 'Processes', link: '/recruiting/applications/a3' }),
      inboxItem({ key: 'd', kind: 'something.new', link: '/recruiting/applications/a4' }),
    ];
    TestBed.configureTestingModule({ providers: [
      provideTestI18n(), provideRouter(routes), provideFakeAuth(PERMS.manager),
      { provide: ManagerCabinetService, useValue: { getManagerInbox: () => of(inboxFx(items)) } },
    ] });
    const f = TestBed.createComponent(ManagerInboxPage);
    await f.whenStable(); f.detectChanges(); await f.whenStable();
    const labels = Array.from((f.nativeElement as HTMLElement).querySelectorAll('[data-test="inbox-open"]')).map((a) => a.textContent!.trim());
    expect(labels).toEqual(['Прийняти рішення', 'До кроків', 'Погодити', 'Відкрити']);
  });
});

const q = (el: HTMLElement, sel: string) => el.querySelector(sel);

describe('Головна: спеціалізовані черги першими (S2)', () => {
  const cases: [keyof typeof PERMS, string][] = [['psych', 'home-queue-psych'], ['military', 'home-queue-military'], ['learning', 'home-queue-learningRequests'], ['cnb', 'home-queue-cnb']];
  for (const [role, key] of cases) {
    it(`${role}: «${key}» перед планом і задачами`, async () => {
      const { el } = await mount(role);
      expect(order(el, [key, 'home-my-plan', 'home-queue-tasks'])).toEqual([key, 'home-my-plan', 'home-queue-tasks']);
    });
  }
});

describe('Головна керівника: один запит до вхідних', () => {
  it('черга й плитки ділять один getManagerInbox', async () => {
    const { cabinet, el } = await mount('manager');
    expect(cabinet.getManagerInbox).toHaveBeenCalledTimes(1);
    expect(text(q(el, '[data-test="home-manager-decisions"]'))).toBe('5Мої рішення');
  });
});

describe('«Вхідні» ?overdue=1: рівно M рядків', () => {
  it('рядки — лише it.overdue; за обрізаного списку «Показано N з M»', async () => {
    const items = [
      inboxItem({ key: 'a', overdue: true }), inboxItem({ key: 'b', overdue: true }),
      inboxItem({ key: 'x', overdue: false, dueOn: '2026-01-01' }), inboxItem({ key: 'y', overdue: false }),
    ];
    const inbox = { ...inboxFx(items), total: 40, overdueTotal: 9, truncated: true };
    TestBed.configureTestingModule({ providers: [
      provideTestI18n(), provideRouter([{ path: 'inbox', component: ManagerInboxPage }]), provideFakeAuth(PERMS.manager),
      { provide: ManagerCabinetService, useValue: { getManagerInbox: () => of(inbox) } },
    ] });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/inbox?overdue=1', ManagerInboxPage);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    expect(el.querySelectorAll('[data-test="inbox-item"]').length).toBe(2);
    expect(text(el.querySelector('[data-test="inbox-overdue-truncated"]'))).toContain('Показано 2 з 9 прострочених');
    expect(el.querySelector('[data-test="inbox-truncated"]')).toBeNull();
  });
});

async function mountCalm(): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [
    provideTestI18n(), provideRouter(routes), provideFakeAuth(PERMS.manager),
    { provide: ManagerCabinetService, useValue: { getManagerScope: () => of(scopeFx()), getManagerInbox: () => of(inboxFx([])), getManagerVacancies: () => of(vacanciesFx([])) } },
  ] });
  await TestBed.inject(ManagerScope).load();
  const f = TestBed.createComponent(Dashboard);
  await f.whenStable(); f.detectChanges(); await f.whenStable();
  return f.nativeElement as HTMLElement;
}

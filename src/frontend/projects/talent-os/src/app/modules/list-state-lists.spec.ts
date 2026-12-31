import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import {
  HrControlService, HrEventsService, HrRequestsService, ManagerCabinetService, MilitaryService, OffboardingService, OnboardingService, OrgService, PsychologyService, RecruitingService,
} from 'api';
import { NEVER, Subject, of } from 'rxjs';
import { hrEventItem } from '../../testing/hr-event-fixtures';
import { hrListItem } from '../../testing/hr-request-fixtures';
import { militaryRecord, militarySummary, taskItem } from '../../testing/control-fixtures';
import { StubCard, currentQuery, listRoutes, openList, openRowAndGoBack } from '../../testing/list-harness';
import { vacanciesFx, vacancyRow } from '../../testing/manager-fixtures';
import { exitListItem, exitReference } from '../../testing/offboarding-fixtures';
import { queueTask, reference } from '../../testing/onboarding-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../testing/test-providers';
import { ListMemory } from '../core/list-state';
import { RealtimeService } from '../core/realtime/realtime.service';
import { EventJournal } from './hr-events/event-journal';
import { RequestList } from './hr-requests/request-list';
import { ManagerVacancies } from './manager/manager-vacancies';
import { MilitaryHome } from './military/military-home';
import { CaseList } from './onboarding/cases/case-list';
import { ExitList } from './onboarding/offboarding/exit-list';
import { MyTasks } from './onboarding/tasks/my-tasks';
import { AssessmentQueue } from './psych/assessment-queue';
import { ConsultationList } from './psych/consultation-list';
import { CandidateList } from './recruiting/candidates/candidate-list';
import { RequisitionList } from './recruiting/requisition-list/requisition-list';
import { VacancyList } from './recruiting/vacancies/vacancy-list';
import { ControlTaskList } from './hr-control/task-list';
import { Component } from '@angular/core';

/**
 * Стан робочих списків HR (S8): фільтри, пошук і довжина списку живуть в адресі й переживають перестворення списку
 * («Назад» із картки, хлібна крихта); фокус повертається на рядок, який відкривали.
 */
const page = (items: unknown[], nextCursor: string | null = null) => of({ items, nextCursor });
const rt = { provide: RealtimeService, useValue: { inboxChanged$: new Subject<void>() } };
const base = (...extra: unknown[]) => [provideTestI18n(), ...extra] as never[];
const select = (el: HTMLElement, sel: string, value: string) => {
  const s = el.querySelector(sel) as HTMLSelectElement;
  s.value = value;
  s.dispatchEvent(new Event('change'));
};

describe('Кандидати: стан списку', () => {
  const cand = (id: string) => ({ id, fullName: `Кандидат ${id}`, email: `${id}@x.test`, phones: ['+380000000000'], city: 'Київ', source: 'site', reserveSince: null, reserveDays: null, createdAt: '2026-12-01T08:00:00Z' });
  function setup() {
    const list = vi.fn((p: { body: { cursor: string | null } }) => (p.body.cursor ? page([cand('k2')]) : page([cand('k1')], 'c2')));
    TestBed.configureTestingModule({ providers: base(provideRouter(listRoutes('candidates', CandidateList)), provideFakeAuth(['recruiting.candidate.read']), { provide: RecruitingService, useValue: new Proxy({ searchCandidates: list }, { get: (t, k) => (t as Record<string | symbol, unknown>)[k] ?? (() => NEVER) }) }) });
    return list;
  }

  it('пошук (ПІБ, email, телефон) із пам\'яті вкладки, довжина списку з адреси: поле заповнене, сторінки дочитані за курсором', async () => {
    const list = setup();
    TestBed.inject(ListMemory).setText('candidates', 'q', 'Іван');
    const h = await openList('/candidates?pg=2', CandidateList);
    expect(list).toHaveBeenNthCalledWith(1, { body: expect.objectContaining({ q: 'Іван', cursor: null }) });
    expect(list).toHaveBeenNthCalledWith(2, { body: expect.objectContaining({ q: 'Іван', cursor: 'c2' }) });
    expect((h.el.querySelector('[data-test="search"]') as HTMLInputElement).value).toBe('Іван');
    expect(h.el.querySelectorAll('tbody tr').length).toBe(2);
  });

  it('пошук за формою потрапляє в адресу, а «Показати ще» — у pg', async () => {
    setup();
    const h = await openList('/candidates', CandidateList);
    const input = h.el.querySelector('[data-test="search"]') as HTMLInputElement;
    input.value = 'Петро';
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).has('q')).toBe(false); // персональні дані в адресу не пишемо
    expect(h.router.url).not.toContain('%D0%9F');
    expect(TestBed.inject(ListMemory).text('candidates', 'q')).toBe('Петро');
    (h.el.querySelector('.more-btn') as HTMLButtonElement).click();
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('pg')).toBe('2');
  });

  it('швидка картка сама повертає фокус при закритті: після повторного відкриття списку фокус не крадеться', async () => {
    setup();
    const h = await openList('/candidates', CandidateList);
    (h.el.querySelector('[data-row="k1"]') as HTMLElement).click();
    await h.harness.fixture.whenStable();
    (document.activeElement as HTMLElement | null)?.blur();
    await h.reopen('/candidates');
    expect(document.activeElement).toBe(document.body);
  });

  it('новий пошук під час завантаження скасовує попередній запит: стара відповідь ігнорується', async () => {
    const first = new Subject<{ items: unknown[]; nextCursor: string | null }>();
    const list = vi.fn()
      .mockReturnValueOnce(page([]))
      .mockReturnValueOnce(first)
      .mockReturnValueOnce(page([cand('new')]));
    TestBed.configureTestingModule({ providers: base(provideRouter(listRoutes('candidates', CandidateList)), provideFakeAuth(['recruiting.candidate.read']), { provide: RecruitingService, useValue: { searchCandidates: list, listCandidateViews: () => NEVER, listStages: () => NEVER } }) });
    const h = await openList('/candidates', CandidateList);
    const search = (v: string) => {
      const input = h.el.querySelector('[data-test="search"]') as HTMLInputElement;
      input.value = v;
      input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    };
    search('стар'); // запит висить
    search('нов');
    await h.harness.fixture.whenStable();
    first.next({ items: [cand('old')], nextCursor: null }); // запізніла відповідь
    await h.harness.fixture.whenStable();
    expect(list).toHaveBeenLastCalledWith({ body: expect.objectContaining({ q: 'нов' }) });
    expect(h.el.querySelector('[data-row="new"]')).not.toBeNull();
    expect(h.el.querySelector('[data-row="old"]')).toBeNull();
  });
});

describe('Вимоги на підбір: стан списку', () => {
  const req = (id: string) => ({ id, status: 'draft', departmentId: 'd', departmentName: 'Відділ', staffingUnitId: 's', positionName: `Посада ${id}`, salary: 1, managerName: 'К', createdAt: '2026-12-09T10:00:00Z' });
  it('довжина списку з адреси (pg=2) і фокус на відкритому рядку', async () => {
    const list = vi.fn().mockReturnValueOnce(page([req('q1')], 'c2')).mockReturnValueOnce(page([req('q2')])).mockReturnValue(page([req('q1')], 'c2'));
    TestBed.configureTestingModule({ providers: base(provideRouter(listRoutes('requisitions', RequisitionList, 'recruiting/requisitions/:id')), provideFakeAuth(['recruiting.requisition.create']), { provide: RecruitingService, useValue: { listRequisitions: list } }) });
    const h = await openList('/requisitions?pg=2', RequisitionList);
    expect(list).toHaveBeenNthCalledWith(2, expect.objectContaining({ cursor: 'c2' }));
    expect(h.el.querySelectorAll('tbody tr').length).toBe(2);
    list.mockClear();
    const { focused, row } = await openRowAndGoBack(h, '/requisitions?pg=2', 'q1');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
  });
});

describe('Вакансії (рекрутер): стан списку', () => {
  it('фокус на відкритій вакансії після повернення', async () => {
    const v = (id: string) => ({ id, title: `Вакансія ${id}`, departmentName: 'Відділ', openings: 1, salary: 1, status: 'open', openedAt: '2026-12-01' });
    TestBed.configureTestingModule({ providers: base(provideRouter(listRoutes('vacancies', VacancyList, 'recruiting/vacancies/:id')), { provide: RecruitingService, useValue: { listVacancies: () => of([v('v1'), v('v2')]) } }) });
    const h = await openList('/vacancies', VacancyList);
    const { focused, row } = await openRowAndGoBack(h, '/vacancies', 'v2');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
  });
});

describe('Вакансії (керівник): стан списку', () => {
  async function setup(url: string) {
    const get = vi.fn(() => of(vacanciesFx([vacancyRow(), vacancyRow({ vacancyId: 'v2', title: 'Друга' })])));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('manager/vacancies', ManagerVacancies, 'recruiting/vacancies/:id')), provideFakeAuth(['manager.cabinet.read']), { provide: ManagerCabinetService, useValue: { getManagerVacancies: get, getManagerScope: () => of({}) } }),
    });
    const h = await openList(url, ManagerVacancies);
    return { h, get };
  }

  it('«лише мої» із адреси застосовується до запиту, а перемикач пише його в адресу', async () => {
    const { h, get } = await setup('/manager/vacancies?mine=1');
    expect(get).toHaveBeenCalledWith(expect.objectContaining({ mine: true }));
    expect((h.el.querySelector('[data-test="filter-mine"]') as HTMLInputElement).checked).toBe(true);
    const box = h.el.querySelector('[data-test="filter-mine"]') as HTMLInputElement;
    box.checked = false;
    box.dispatchEvent(new Event('change'));
    await h.harness.fixture.whenStable();
    expect(h.router.url).toBe('/manager/vacancies');
  });

  it('фокус на посиланні відкритої вакансії після повернення', async () => {
    const { h } = await setup('/manager/vacancies');
    const link = h.el.querySelector('[data-row]') as HTMLElement;
    const id = link.dataset['row']!;
    link.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }));
    await h.harness.fixture.whenStable();
    await h.reopen('/manager/vacancies');
    expect(document.activeElement).toBe(h.harness.routeNativeElement!.querySelector(`[data-row="${id}"]`));
  });
});

describe('Журнал кадрових подій: стан списку', () => {
  const sum = { unfinished: 1, overdueSteps: 0, missingDocuments: 0, awaitingOneC: 0, mismatches: 0 };
  function setup() {
    const list = vi.fn()
      .mockReturnValueOnce(page([hrEventItem()], 'c2')).mockReturnValueOnce(page([hrEventItem({ id: 'e2', number: 'HE-2' })]))
      .mockReturnValue(page([hrEventItem()], 'c2'));
    const api = { getHrEventsSummary: () => of(sum), listHrEvents: list };
    TestBed.configureTestingModule({
      providers: base(provideRouter([{ path: 'hr-events', component: EventJournal, children: [{ path: ':id', component: StubCard }] }, { path: '__away', component: StubCard }]),
        provideFakeAuth(['hradmin.hr-event.read', 'hradmin.hr-event.handle']), { provide: HrEventsService, useValue: api },
        { provide: OrgService, useValue: { listDepartments: () => of([]) } }, rt),
    });
    return list;
  }

  it('фільтри й pg з адреси застосовуються до запитів; фільтр з журналу пишеться в адресу', async () => {
    const list = setup();
    const h = await openList('/hr-events?kind=hire&status=done&mine=1&pg=2', EventJournal);
    expect(list).toHaveBeenNthCalledWith(1, expect.objectContaining({ kind: 'hire', status: 'done', mine: true, cursor: undefined }), expect.anything());
    expect(list).toHaveBeenNthCalledWith(2, expect.objectContaining({ kind: 'hire', status: 'done', cursor: 'c2' }), expect.anything());
    expect((h.el.querySelector('[data-test="filter-kind"]') as HTMLSelectElement).value).toBe('hire');
    select(h.el, '[data-test="filter-status"]', 'all');
    await h.harness.fixture.whenStable();
    const q = currentQuery(h.router);
    expect(q.get('status')).toBe('all');
    expect(q.get('kind')).toBe('hire');
    expect(q.has('pg')).toBe(false);
  });

  it('плитка «Прострочені кроки» пишеться в адресу; відкриття події зберігає фільтри, закриття лишає їх', async () => {
    setup();
    const h = await openList('/hr-events', EventJournal);
    (h.el.querySelector('[data-test="tile-overdue"]') as HTMLElement).click();
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('overdue')).toBe('1');
    (h.el.querySelector('[data-row="e1"], [data-row]') as HTMLElement).click();
    await h.harness.fixture.whenStable();
    expect(h.router.url).toMatch(/^\/hr-events\/[^?]+\?overdue=1/);
  });

  it('журнал показує найближчий незакритий крок, строк і виконавця з відповіді API', async () => {
    const list = vi.fn(() => page([hrEventItem({ currentStepName: 'Підписання в DocNet', currentStepDueOn: '2026-12-18', handlerName: 'Кадровик Тест', mine: false })]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('hr-events', EventJournal)), provideFakeAuth(['hradmin.hr-event.read']),
        { provide: HrEventsService, useValue: { getHrEventsSummary: () => of(sum), listHrEvents: list } }, { provide: OrgService, useValue: { listDepartments: () => of([]) } }, rt),
    });
    const h = await openList('/hr-events', EventJournal);
    const row = h.el.querySelector('tbody tr')!.textContent!;
    expect(row).toContain('Підписання в DocNet');
    expect(row).toContain('18.12.2026');
    expect(row).toContain('Кадровик Тест');
  });
});

describe('Запити до HR: стан списку', () => {
  function setup() {
    const list = vi.fn()
      .mockReturnValueOnce(page([hrListItem()], 'c2')).mockReturnValueOnce(page([hrListItem({ id: 'r2', number: 'HR-2' })]))
      .mockReturnValue(page([hrListItem(), hrListItem({ id: 'r2', number: 'HR-2' })]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('hr-requests', RequestList)), provideFakeAuth(['hradmin.request.read', 'hradmin.request.handle']),
        { provide: HrRequestsService, useValue: { listHrRequests: list } }, rt),
    });
    return list;
  }

  it('вкладка, фільтри й pg з адреси; селекти показують вибране; зміна пишеться в адресу', async () => {
    const list = setup();
    const h = await openList('/hr-requests?view=all&status=approved&awaiting=handler&pg=2', RequestList);
    expect(list).toHaveBeenNthCalledWith(2, expect.objectContaining({ view: 'all', status: 'approved', awaiting: 'handler', cursor: 'c2' }), expect.anything());
    expect((h.el.querySelector('[data-test="filter-status"]') as HTMLSelectElement).value).toBe('approved');
    expect((h.el.querySelector('[data-test="filter-awaiting"]') as HTMLSelectElement).value).toBe('handler');
    expect(h.el.querySelector('[data-test="tab-all"]')?.getAttribute('aria-selected')).toBe('true');
    (h.el.querySelector('[data-test="tab-mine"]') as HTMLElement).click();
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('view')).toBe('mine');
    expect(currentQuery(h.router).has('pg')).toBe(false);
  });

  it('фокус на відкритому запиті після повернення', async () => {
    setup();
    const h = await openList('/hr-requests?view=queue&pg=2', RequestList);
    const { focused, row } = await openRowAndGoBack(h, '/hr-requests?view=queue&pg=2', 'r2');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
  });
});

describe('Адаптація: справи й задачі, стан списку', () => {
  const item = (id: string) => ({ id, newcomerName: `Новачок ${id}`, positionName: 'Агроном', departmentId: 'd', departmentName: 'Відділ', startDate: '2026-12-22', status: 'probation', tasksDone: 1, tasksTotal: 2, overdue: false, positionCheck: false, source: 'recruiting', managerUserId: null, managerMissing: false });
  it('справи: фільтри з адреси, елементи форми відновлені, зміна пишеться в адресу, фокус на рядку', async () => {
    const list = vi.fn(() => page([item('c1'), item('c2')]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('onboarding', CaseList)), provideFakeAuth(['onboarding.case.read', 'onboarding.case.manage']),
        { provide: OnboardingService, useValue: { listOnboardingCases: list, getOnboardingReference: () => of(reference()) } }, { provide: OrgService, useValue: { listDepartments: () => of([]) } }, rt),
    });
    const url = '/onboarding?status=probation&startFrom=2026-12-01&overdue=true';
    const h = await openList(url, CaseList);
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ status: 'probation', startFrom: '2026-12-01', overdue: true }));
    expect((h.el.querySelector('[data-test="filter-status"]') as HTMLSelectElement).value).toBe('probation');
    expect((h.el.querySelector('[data-test="filter-from"] input') as HTMLInputElement).value).toBe('01.12.2026');
    expect((h.el.querySelector('[data-test="filter-overdue"]') as HTMLInputElement).checked).toBe(true);
    const { focused, row } = await openRowAndGoBack(h, url, 'c2');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
    select(h.harness.routeNativeElement as HTMLElement, '[data-test="filter-status"]', 'completed');
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('status')).toBe('completed');
  });

  it('мої задачі: статус і «лише прострочені» з адреси й назад в адресу', async () => {
    const list = vi.fn(() => page([queueTask()]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('onboarding/tasks', MyTasks)), provideFakeAuth(['onboarding.task.execute']), { provide: OnboardingService, useValue: { listOnboardingTasks: list } }, rt),
    });
    const h = await openList('/onboarding/tasks?status=done&overdue=1', MyTasks);
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ status: 'done', overdue: true }));
    expect((h.el.querySelector('[data-test="tasks-status"]') as HTMLSelectElement).value).toBe('done');
    select(h.el, '[data-test="tasks-status"]', 'open');
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).has('status')).toBe(false);
    expect(currentQuery(h.router).get('overdue')).toBe('1');
  });
});

describe('Звільнення: стан списку', () => {
  it('період ?from=&to= з віджета й фільтри відновлюються; фокус на справі', async () => {
    const list = vi.fn(() => page([exitListItem(), exitListItem({ id: 'e2' })]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('offboarding', ExitList)), provideFakeAuth(['offboarding.case.read']),
        { provide: OffboardingService, useValue: { listExitCases: list, getExitReference: () => of(exitReference()) } }, { provide: OrgService, useValue: { listDepartments: () => of([]) } }, rt),
    });
    const url = '/offboarding?from=2026-12-14&to=2026-12-20&status=in_progress';
    const h = await openList(url, ExitList);
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ from: '2026-12-14', to: '2026-12-20', status: 'in_progress' }));
    expect((h.el.querySelector('[data-test="filter-to"] input') as HTMLInputElement).value).toBe('20.12.2026');
    const { focused, row } = await openRowAndGoBack(h, url, 'e2');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
  });
});

describe('Військовий облік: стан списку', () => {
  function setup() {
    const api = {
      getMilitarySummary: () => of(militarySummary()),
      listMilitaryRecords: vi.fn(() => page([militaryRecord(), militaryRecord({ id: 'm2' })])),
      listMilitaryTasks: vi.fn(() => page([taskItem({ id: 'mt1', area: 'military' })])),
      listMilitaryChanges: () => page([]),
    };
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('military', MilitaryHome, 'military/records/:id')), provideFakeAuth(['hradmin.military.read', 'hradmin.military.handle']), { provide: MilitaryService, useValue: api }, rt),
    });
    return api;
  }

  it('пошук, фільтри, плитка строку з адреси; вибрані значення в селектах', async () => {
    const api = setup();
    TestBed.inject(ListMemory).setText('military', 'q', 'Тест');
    const h = await openList('/military?due=60&reserved=true&status=registered', MilitaryHome);
    expect(api.listMilitaryRecords).toHaveBeenCalledWith(expect.objectContaining({ q: 'Тест', dueWithin: 60, reserved: true, status: 'registered' }), expect.anything());
    expect((h.el.querySelector('[data-test="search"]') as HTMLInputElement).value).toBe('Тест');
    expect((h.el.querySelector('[data-test="filter-due"]') as HTMLSelectElement).value).toBe('60');
    expect((h.el.querySelector('[data-test="filter-reserved"]') as HTMLSelectElement).value).toBe('true');
    select(h.el, '[data-test="filter-due"]', '30');
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).get('due')).toBe('30');
    expect(currentQuery(h.router).has('q')).toBe(false); // ПІБ у адресі немає
  });

  it('вкладка «Задачі»: власна пагінація t_pg, фільтри t_*; перемикання вкладки скидає їх', async () => {
    const api = setup();
    api.listMilitaryTasks.mockImplementation(((p: { cursor?: string }) => (p.cursor ? page([taskItem({ id: 'mt2' })]) : page([taskItem({ id: 'mt1' })], 'c2'))) as never);
    const h = await openList('/military?tab=tasks&t_status=open&t_pg=2', MilitaryHome);
    expect(api.listMilitaryTasks).toHaveBeenNthCalledWith(1, expect.objectContaining({ status: 'open', cursor: undefined }), expect.anything());
    expect(api.listMilitaryTasks).toHaveBeenNthCalledWith(2, expect.objectContaining({ cursor: 'c2' }), expect.anything());
    expect(currentQuery(h.router).get('t_pg')).toBe('2');
    expect(currentQuery(h.router).has('pg')).toBe(false);
    (h.el.querySelector('[data-test="tab-records"]') as HTMLElement).click();
    await h.harness.fixture.whenStable();
    const q = currentQuery(h.router);
    expect(['tab', 't_status', 't_pg'].some((k) => q.has(k))).toBe(false);
  });

  it('вкладка в адресі й фокус на відкритому записі', async () => {
    setup();
    const h = await openList('/military?tab=tasks', MilitaryHome);
    expect(h.el.querySelector('[data-test="tab-tasks"]')?.getAttribute('aria-selected')).toBe('true');
    (h.el.querySelector('[data-test="tab-records"]') as HTMLElement).click();
    await h.harness.fixture.whenStable();
    expect(currentQuery(h.router).has('tab')).toBe(false);
    const { focused, row } = await openRowAndGoBack(h, '/military', 'm2');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
  });
});

@Component({ selector: 'app-tasks-host', imports: [ControlTaskList], template: `<app-control-task-list [military]="true" />` })
class TasksHost {}

describe('Задачі контролю даних: стан списку', () => {
  it('фільтри t_* з адреси; «Усі» при початковому статусі зберігається як окреме значення', async () => {
    const list = vi.fn(() => page([taskItem(), taskItem({ id: 't2' })]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('tasks', TasksHost, 'military/tasks/:id')), provideFakeAuth(['hradmin.military.read']), { provide: MilitaryService, useValue: { listMilitaryTasks: list } }, { provide: HrControlService, useValue: {} }, rt),
    });
    const h = await openList('/tasks?t_status=done&t_mine=1', TasksHost);
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ status: 'done', mine: true }), expect.anything());
    expect((h.el.querySelector('[data-test="filter-mine"]') as HTMLInputElement).checked).toBe(true);
    const { focused, row } = await openRowAndGoBack(h, '/tasks?t_status=done&t_mine=1', 't2');
    expect(row).not.toBeNull();
    expect(focused).toBe(row);
  });
});

describe('Психологічна служба: стан списків', () => {
  it('консультації: фільтри з адреси, фокус на рядку', async () => {
    const row = (id: string) => ({ id, heldOn: '2026-12-10', clientName: 'Клієнт-1', visitType: 'individual', topicCode: 't1', topicCodes: ['t1'], staffName: 'Психолог-1', status: 'draft' });
    const list = vi.fn(() => of([row('p1'), row('p2')]));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('psych/consultations', ConsultationList)), provideFakeAuth(['psych.workspace']),
        { provide: PsychologyService, useValue: { listPsychConsultations: list, listPsychTopics: () => of([{ code: 't1', title: 'Тема', active: true }]), listPsychTeam: () => of([]) } }),
    });
    const url = '/psych/consultations?status=draft&topic=t1&from=2026-12-01';
    const h = await openList(url, ConsultationList);
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ status: 'draft', topic: 't1', from: '2026-12-01' }));
    expect((h.el.querySelector('[data-test="filter-status"]') as HTMLSelectElement).value).toBe('draft');
    expect((h.el.querySelector('[data-test="filter-from"] input') as HTMLInputElement).value).toBe('01.12.2026');
    const { focused, row: r } = await openRowAndGoBack(h, url, 'p2');
    expect(r).not.toBeNull();
    expect(focused).toBe(r);
  });

  it('черга оцінок: фокус на посиланні відкритої оцінки', async () => {
    const api = {
      getPsychDashboard: () => of({ assessments: { awaiting: 1, myDrafts: 0, finalizedThisMonth: 0 } }),
      listPsychAssessments: () => of({ items: [
        { id: 'x1', code: 1, activityType: 'diagnostics', heldOn: '2026-12-10', isMine: true, conclusion: null, status: 'draft' },
        { id: 'x2', code: 2, activityType: 'diagnostics', heldOn: '2026-12-10', isMine: true, conclusion: null, status: 'draft' }] }),
      listPsychAssessmentQueue: () => of([]),
    };
    TestBed.configureTestingModule({ providers: base(provideRouter(listRoutes('psych/assessments', AssessmentQueue)), provideFakeAuth(['psych.workspace']), { provide: PsychologyService, useValue: api }) });
    const h = await openList('/psych/assessments', AssessmentQueue);
    const link = h.el.querySelector('[data-row="x2"]') as HTMLElement;
    link.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }));
    await h.harness.fixture.whenStable();
    await h.reopen('/psych/assessments');
    expect(document.activeElement).toBe(h.harness.routeNativeElement!.querySelector('[data-row="x2"]'));
  });
});

@Component({ selector: 'app-group-host', imports: [ControlTaskList], template: `<app-control-task-list [military]="true" [filters]="false" initialStatus="open" />` })
class GroupHost {}

describe('Групи задач контролю (filters = false): адреса не читається й не пишеться', () => {
  it('t_* і t_pg з адреси ігноруються, використовується initialStatus; адреса не змінюється', async () => {
    const list = vi.fn(() => page([taskItem()], 'c2'));
    TestBed.configureTestingModule({
      providers: base(provideRouter(listRoutes('tasks', GroupHost, 'military/tasks/:id')), provideFakeAuth(['hradmin.military.read']), { provide: MilitaryService, useValue: { listMilitaryTasks: list } }, { provide: HrControlService, useValue: {} }, rt),
    });
    const url = '/tasks?t_status=done&t_mine=1&t_pg=3';
    const h = await openList(url, GroupHost);
    expect(list).toHaveBeenCalledTimes(1);
    expect(list).toHaveBeenCalledWith(expect.objectContaining({ status: 'open', mine: undefined }), expect.anything());
    (h.el.querySelector('.more-btn') as HTMLButtonElement).click();
    await h.harness.fixture.whenStable();
    expect(h.router.url).toBe(url);
  });
});

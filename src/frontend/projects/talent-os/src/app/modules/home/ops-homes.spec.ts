import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { OnboardingService, PortalService, QueueTaskDto, QuestionnaireStatusDto } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { routes as appRoutes } from '../../app.routes';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { HomeQueue, HomeQueueConfig } from './home-queue';
import { HomeSources, SECURITY_LIMIT, securityPage } from './home-sources';

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }

const lazy = () => Promise.resolve([] as Routes);
const ROUTES: Routes = [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'security/questionnaires', loadChildren: lazy },
  { path: 'onboarding', loadChildren: lazy },
  { path: 'my', loadChildren: lazy },
] }];

const q = (id: string, submittedAt: string): QuestionnaireStatusDto => ({
  id, applicationId: `a-${id}`, candidateId: `c-${id}`, vacancyTitle: `Вакансія ${id}`, departmentName: 'Тестовий підрозділ',
  status: 'submitted', sentAt: '2026-12-01T08:00:00Z', openedAt: null, submittedAt, verifiedAt: null, transferredAt: null,
});
const task = (over: Partial<QueueTaskDto> = {}): QueueTaskDto => ({
  taskId: 't1', caseId: 'case1', title: 'Створити обліковий запис', category: 'account', assigneeRole: 'it', comment: null, description: null,
  departmentName: 'Тестовий підрозділ', dueDate: '2026-12-10', fileId: null, newcomerName: 'Тест Новачок', overdue: true, phase: 'preboarding',
  positionName: 'Агроном', requiresApproval: false, startDate: '2026-12-15', status: 'open', workEmail: null, ...over,
});

describe('Операційні головні: СБ, ІТ/АГВ, наставник', () => {
  const listSecurityQuestionnaires = vi.fn();
  const listOnboardingTasks = vi.fn();
  const completeOnboardingTask = vi.fn();
  const listMyMentees = vi.fn();
  const markOnboardingMeeting = vi.fn();

  beforeEach(() => {
    for (const f of [listSecurityQuestionnaires, listOnboardingTasks, completeOnboardingTask, listMyMentees, markOnboardingMeeting]) f.mockReset();
    TestBed.configureTestingModule({ providers: [
      provideRouter(ROUTES), provideTestI18n(), provideFakeAuth(['onboarding.task.execute']),
      { provide: PortalService, useValue: { listSecurityQuestionnaires } },
      { provide: OnboardingService, useValue: { listOnboardingTasks, completeOnboardingTask, listMyMentees, markOnboardingMeeting } },
      { provide: ManagerInbox, useValue: { refresh: vi.fn() } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ] });
  });

  async function mount(cfg: () => HomeQueueConfig) {
    current = cfg();
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/', Host);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    return { el, stable: () => harness.fixture.whenStable() };
  }
  const $ = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);
  const rows = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="hq-row"]')];

  // ---------- F-103 ----------

  it('F-103/2: у порції до ліміту давніша подана анкета — першою; рівно 100 — підпис «Показано останні отримані анкети»', async () => {
    const page = securityPage([q('new', '2026-12-11T10:00:00Z'), q('old', '2026-12-09T10:00:00Z')]);
    expect(page.rows.map((r) => r.key)).toEqual(['old', 'new']);
    expect(page.note).toBeNull();

    const full = Array.from({ length: SECURITY_LIMIT }, (_, i) => q(`q${i}`, `2026-12-${String(1 + (i % 28)).padStart(2, '0')}T08:00:00Z`));
    listSecurityQuestionnaires.mockReturnValue(of(full));
    const { el } = await mount(() => TestBed.inject(HomeSources).securityQueue());
    expect(listSecurityQuestionnaires).toHaveBeenCalledWith({ status: 'submitted', limit: SECURITY_LIMIT }, expect.anything());
    expect($(el, '[data-test="hq-note"]')!.textContent).toContain('Показано останні отримані анкети');
    expect(rows(el)[0].textContent).toContain('Вакансія q0');
  });

  it('F-103/2: 99 анкет — без підпису межі', () => {
    const page = securityPage(Array.from({ length: SECURITY_LIMIT - 1 }, (_, i) => q(`q${i}`, '2026-12-01T08:00:00Z')));
    expect(page.note).toBeNull();
  });

  // ---------- F-104 ----------

  it('F-104/1: «Прострочені» — запит з overdue; рядок: дата виходу, строк і вид; без слова «найближчий»', async () => {
    listOnboardingTasks.mockReturnValue(of({ items: [task()], nextCursor: null }));
    const { el, stable } = await mount(() => TestBed.inject(HomeSources).myTasks());
    expect(listOnboardingTasks).toHaveBeenLastCalledWith(expect.objectContaining({ scope: 'mine', status: 'open' }), expect.anything());
    $(el, '[data-test="hq-tile-overdue"]')!.click();
    await stable();
    expect(listOnboardingTasks).toHaveBeenLastCalledWith(expect.objectContaining({ scope: 'mine', status: 'open', overdue: true }), expect.anything());
    const row = rows(el)[0];
    expect(row.textContent).toContain('Вихід 15.12.2026');
    expect(row.textContent).toContain('10.12.2026');
    expect(row.textContent).toContain('Обліковий запис');
    expect(el.textContent!.toLowerCase()).not.toContain('найближч');
  });

  it('F-104/2: «Виконано» відкриває чинний діалог з обов\'язковими полями; черга оновлюється лише після успіху', async () => {
    listOnboardingTasks.mockReturnValue(of({ items: [task()], nextCursor: null }));
    completeOnboardingTask.mockReturnValue(of({ id: 't1' }));
    const { el, stable } = await mount(() => TestBed.inject(HomeSources).myTasks());
    rows(el)[0].click();
    await stable();
    $(el, '[data-test="hq-complete"]')!.click();
    await stable();
    const calls = listOnboardingTasks.mock.calls.length;
    $(document.body, '[data-test="complete-confirm"]')!.click();
    await stable();
    expect(completeOnboardingTask).not.toHaveBeenCalled();
    expect(listOnboardingTasks.mock.calls.length).toBe(calls);
    const email = $(document.body, '[data-test="work-email"]') as HTMLInputElement;
    email.value = 'new.user@example.com';
    email.dispatchEvent(new Event('input'));
    listOnboardingTasks.mockReturnValue(of({ items: [], nextCursor: null }));
    $(document.body, '[data-test="complete-confirm"]')!.click();
    await stable();
    expect(completeOnboardingTask).toHaveBeenCalledWith({ id: 't1', body: { comment: null, fileId: null, workEmail: 'new.user@example.com' } });
    expect(listOnboardingTasks.mock.calls.length).toBe(calls + 1);
    expect(rows(el).length).toBe(0);
  });

  it('F-104/3: наставник — «Зустріч відбулась» для вибраної точки, статус оновлюється без переходу', async () => {
    const mentee = (held: string | null) => ([{ caseId: 'case1', newcomerName: 'Тест Підопічний', positionName: 'Агроном', departmentName: 'Тестовий підрозділ',
      dayNumber: 30, startDate: '2026-11-12', status: 'active', tasksDone: 1, tasksTotal: 4, workEmail: null, forms: [], myTasks: [],
      checkpoints: [
        { id: 'cp30', day: 30, dueDate: '2026-12-12', forms: [], meetingHeldAt: held, meetingWith: 'mentor', status: 'due', submittedForms: [], title: 'Зустріч 30 днів' },
        { id: 'cp60', day: 60, dueDate: '2027-01-11', forms: [], meetingHeldAt: null, meetingWith: 'mentor', status: 'scheduled', submittedForms: [], title: 'Зустріч 60 днів' },
      ] }]);
    listMyMentees.mockReturnValue(of(mentee(null)));
    markOnboardingMeeting.mockReturnValue(of({}));
    const { el, stable } = await mount(() => TestBed.inject(HomeSources).mentorCheckpoints());
    expect(rows(el).map((r) => r.dataset['key'])).toEqual(['cp30', 'cp60']);
    rows(el)[0].click();
    await stable();
    listMyMentees.mockReturnValue(of(mentee('2026-12-12T09:00:00Z')));
    $(el, '[data-test="hq-meeting"]')!.click();
    await stable();
    expect(markOnboardingMeeting).toHaveBeenCalledWith({ id: 'cp30', body: expect.objectContaining({ comment: null }) });
    expect(rows(el).map((r) => r.dataset['key'])).toEqual(['cp60']);
    expect(TestBed.inject(Router).url.startsWith('/')).toBe(true);
    // точка, що ще не настала, не має дії «Зустріч відбулась»
    rows(el)[0].click();
    await stable();
    expect($(el, '[data-test="hq-meeting"]')).toBeNull();
  });
});

describe('F-103/3: користувач без права СБ', () => {
  it('за прямою адресою анкети СБ даних розділу IV і вкладень не отримує', async () => {
    const getQuestionnaireSecuritySection = vi.fn(() => of({}));
    const sec = appRoutes.flatMap((r) => r.children ?? []).find((r) => r.path === 'security/questionnaires')!;
    TestBed.configureTestingModule({ providers: [
      provideRouter([{ path: '', children: [sec, { path: 'forbidden', children: [] }, { path: '', pathMatch: 'full', children: [] }] }]),
      provideTestI18n(), provideFakeAuth(['recruiting.candidate.read']),
      { provide: PortalService, useValue: { getQuestionnaireSecuritySection, listSecurityQuestionnaires: vi.fn(() => of([])) } },
    ] });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/security/questionnaires/q1');
    expect(TestBed.inject(Router).url).not.toContain('/security/questionnaires/q1');
    expect(getQuestionnaireSecuritySection).not.toHaveBeenCalled();
  });
});

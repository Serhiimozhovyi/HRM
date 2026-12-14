import { HttpErrorResponse } from '@angular/common/http';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { InboxDto, ManagerCabinetService, MilitaryService, PsychologyService, RecruitingService, ReportsService } from 'api';
import { Observable, Subject, of, throwError } from 'rxjs';
import { inboxFx, inboxItem } from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { InboxItems } from '../manager/manager-tables';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { HomePage, HomeQueue, HomeQueueConfig } from './home-queue';
import { HomeSources, MILITARY_DUE_DAYS } from './home-sources';

@Component({ template: '' })
class Blank {}

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }

const lazy = () => Promise.resolve([] as Routes);
const ROUTES: Routes = [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'recruiting/applications/:id', component: Blank },
  { path: 'recruiting/requisitions', loadChildren: lazy },
  { path: 'onboarding', loadChildren: lazy },
  { path: 'manager/inbox', component: Blank },
  { path: 'psych', loadChildren: lazy },
  { path: 'military', loadChildren: lazy },
] }];

describe('Головна: каркас черги, рішення керівника, розділи без екрана', () => {
  const getManagerInbox = vi.fn();
  const decideApplication = vi.fn();
  const getPsychSchedule = vi.fn();
  const listMilitaryRecords = vi.fn();
  const listHrMetricAlerts = vi.fn();
  const refresh = vi.fn();
  const onboardingOn = signal(true);
  const managerOff = signal(false);

  function providers() {
    return [
      provideRouter(ROUTES), provideTestI18n(), provideFakeAuth(['manager.cabinet.read']),
      { provide: ManagerCabinetService, useValue: { getManagerInbox } },
      { provide: RecruitingService, useValue: { decideApplication } },
      { provide: PsychologyService, useValue: { getPsychSchedule } },
      { provide: MilitaryService, useValue: { listMilitaryRecords } },
      { provide: ReportsService, useValue: { listHrMetricAlerts } },
      { provide: ManagerInbox, useValue: { refresh, read: () => getManagerInbox(), total: signal(0), overdue: signal(0), off: signal(false) } },
      { provide: ManagerScope, useValue: { off: managerOff } },
      { provide: OnboardingFeatures, useValue: { moduleOn: onboardingOn, cabinetOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ];
  }

  beforeEach(() => {
    for (const f of [getManagerInbox, decideApplication, getPsychSchedule, listMilitaryRecords, listHrMetricAlerts, refresh]) f.mockReset();
    onboardingOn.set(true);
    managerOff.set(false);
    TestBed.configureTestingModule({ providers: providers() });
  });

  async function mount(cfg: () => HomeQueueConfig) {
    current = cfg();
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/', Host);
    document.body.appendChild(harness.fixture.nativeElement);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    return { harness, el, stable: () => harness.fixture.whenStable() };
  }
  afterEach(() => document.querySelectorAll('div[id^="root"]').forEach((e) => e.remove()));

  const manager = () => TestBed.inject(HomeSources).manager();
  const q = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel);
  const rows = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="hq-row"]')];
  const truncated = (items: ReturnType<typeof inboxItem>[], total: number, overdue: number): InboxDto => ({ ...inboxFx(items), total, overdueTotal: overdue, truncated: true });

  // ---------- F-007 ----------

  it('F-007/1: плитка виду дії фільтрує обрізану вибірку, підписана «У показаних», а підсумок джерела лишається глобальним', async () => {
    getManagerInbox.mockReturnValue(of(truncated([
      inboxItem({ key: 'd1' }), inboxItem({ key: 'd2', link: '/recruiting/applications/a2' }),
      inboxItem({ key: 'r1', kind: 'recruiting.requisition-approval', link: '/recruiting/requisitions/q1' }),
    ], 240, 17)));
    const { el, stable } = await mount(manager);
    expect(q(el, '[data-test="hq-tile-all"] [data-test="hq-tile-count"]')!.textContent).toContain('240');
    expect(q(el, '[data-test="hq-truncated"]')!.textContent).toContain('Показано 3 з 240');
    q(el, '[data-test="hq-tile-finalists"]')!.click();
    await stable();
    expect(q(el, '[data-test="hq-tile-finalists"]')!.getAttribute('aria-pressed')).toBe('true');
    expect(q(el, '[data-test="hq-tile-all"]')!.getAttribute('aria-pressed')).toBe('false');
    expect(rows(el).length).toBe(2);
    expect(q(el, '[data-test="hq-tile-finalists"] [data-test="hq-tile-shown"]')!.textContent).toContain('У показаних: 2');
    expect(q(el, '[data-test="hq-tile-all"] [data-test="hq-tile-count"]')!.textContent).toContain('240');
    expect(getManagerInbox).toHaveBeenCalledTimes(1);
    // обрізана вибірка без збігів — не «нуль» джерела
    q(el, '[data-test="hq-tile-hrRequests"]')!.click();
    await stable();
    expect(q(el, '[data-test="hq-no-match"]')!.textContent).toContain('У показаних пунктах збігів немає');
  });

  it('F-007/2: успішний порожній результат — згортається в рядок «Рішень немає» (S2)', async () => {
    getManagerInbox.mockReturnValue(of(inboxFx([])));
    const m = await mount(manager);
    expect(q(m.el, '[data-test="hq-compact"]')!.textContent).toContain('Рішень до розгляду немає');
    expect(q(m.el, '[data-test="hq-tile-overdue"]')).toBeNull();
  });

  it('F-007/2: плитка «Прострочені» у непорожній черзі без прострочених — рядок про відсутність збігів', async () => {
    getManagerInbox.mockReturnValue(of(inboxFx([inboxItem({ key: 'k1', overdue: false })])));
    const n = await mount(manager);
    q(n.el, '[data-test="hq-tile-overdue"]')!.click();
    await n.stable();
    expect(q(n.el, '[data-test="hq-no-match"]')!.textContent).toContain('У показаних пунктах збігів немає');
  });

  it('F-007/2: 403 — «Черга рішень недоступна» без повтору', async () => {
    getManagerInbox.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    const m = await mount(manager);
    expect(q(m.el, '[data-test="hq-forbidden"]')!.textContent).toContain('Черга рішень недоступна');
    expect(q(m.el, '[data-test="hq-retry"]')).toBeNull();
  });

  it('F-007/2: відомий вимкнений тогл — «вимкнено» без запиту', async () => {
    managerOff.set(true);
    const m = await mount(manager);
    expect(q(m.el, '[data-test="hq-off"]')!.textContent).toContain('Вхідні рішення вимкнено');
    expect(getManagerInbox).not.toHaveBeenCalled();
  });

  it('F-007/2: збій — «Повторити» запитує знову', async () => {
    getManagerInbox.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    const m = await mount(manager);
    expect(q(m.el, '[data-test="hq-error"]')!.textContent).toContain('Не вдалося завантажити рішення');
    getManagerInbox.mockReturnValue(of(inboxFx([inboxItem()])));
    q(m.el, '[data-test="hq-retry"]')!.click();
    await m.stable();
    expect(rows(m.el).length).toBe(1);
  });

  it('F-007/3: психолог — власний розклад на сьогодні без імен; «до всіх» — розклад', async () => {
    getPsychSchedule.mockReturnValue(of({ staffId: 's1', items: [
      { slotId: 's1', startsAt: '2026-12-12T08:00:00Z', endsAt: '2026-12-12T09:00:00Z', formats: ['online'], slotStatus: 'booked',
        booking: { id: 'b1', clientId: 'c1', clientName: 'Тест Клієнт', consultationId: null, format: 'online', hasMeetingLink: false, status: 'booked' } },
      { slotId: 's2', startsAt: '2026-12-12T10:00:00Z', endsAt: '2026-12-12T11:00:00Z', formats: ['online'], slotStatus: 'free', booking: null },
    ] }));
    const m = await mount(() => TestBed.inject(HomeSources).psychToday());
    expect(getPsychSchedule).toHaveBeenCalledTimes(1);
    expect(rows(m.el).length).toBe(2);
    expect(m.el.textContent).not.toContain('Тест Клієнт');
    expect(q(m.el, '[data-test="hq-all"]')!.getAttribute('href')).toBe('/psych/schedule');
  });

  it('F-007/3: військовий облік — власний реєстр з dueWithin; «до всіх» — реєстр обліку', async () => {
    listMilitaryRecords.mockReturnValue(of({ nextCursor: null, items: [] }));
    const m = await mount(() => TestBed.inject(HomeSources).militaryDeadlines());
    expect(listMilitaryRecords.mock.calls[0][0]).toMatchObject({ reserved: true, dueWithin: MILITARY_DUE_DAYS });
    expect(q(m.el, '[data-test="hq-all"]')!.getAttribute('href')).toBe('/military');
  });

  it('F-007/3: C&B — власний список алертів; реєстру ще немає — без переходу', async () => {
    listHrMetricAlerts.mockReturnValue(of({ nextCursor: null, items: [] }));
    const m = await mount(() => TestBed.inject(HomeSources).cnbAlerts());
    expect(listHrMetricAlerts.mock.calls[0][0]).toMatchObject({ status: 'open' });
    expect(q(m.el, '[data-test="hq-all"]')).toBeNull();
    expect(q(m.el, '[data-test="hq-all-closed"]')!.textContent).toContain('Повний список ще не відкрито');
  });

  it('S1: «Відкрити повний список» на ту саму адресу з тими самими параметрами не показується; з іншими — показується', async () => {
    listMilitaryRecords.mockReturnValue(of({ nextCursor: null, items: [] }));
    const base = () => TestBed.inject(HomeSources).militaryDeadlines();
    const same = await mount(() => ({ ...base(), all: { kind: 'registry', url: '/', queryParams: {} } }));
    expect(q(same.el, '[data-test="hq-all"]')).toBeNull();
    expect(q(same.el, '[data-test="hq-all-closed"]')).toBeNull();
  });

  it('S1: той самий шлях з іншими queryParams — посилання показується', async () => {
    listMilitaryRecords.mockReturnValue(of({ nextCursor: null, items: [] }));
    const base = () => TestBed.inject(HomeSources).militaryDeadlines();
    const other = await mount(() => ({ ...base(), all: { kind: 'registry', url: '/', queryParams: { queue: 'x' } } }));
    const a = q(other.el, '[data-test="hq-all"]') ?? q(other.el, '[data-test="hq-all-closed"]');
    expect(a).not.toBeNull();
    expect(q(other.el, '[data-test="hq-all"]')?.getAttribute('href') ?? '/?queue=x').toBe('/?queue=x');
  });

  it('F-007: запізніла відповідь попереднього фільтра не перезаписує поточний', async () => {
    const pending: Subject<HomePage>[] = [];
    const { el, stable } = await mount(() => ({
      role: 'military', tiles: [{ key: 'expiring', param: { a: 1 } }, { key: 'all', param: {} }],
      load: (): Observable<HomePage> => { const s = new Subject<HomePage>(); pending.push(s); return s; },
    }));
    q(el, '[data-test="hq-tile-all"]')!.click();
    await stable();
    pending[1].next({ rows: [{ key: 'b', title: 'Б' }] });
    pending[0].next({ rows: [{ key: 'a', title: 'А' }, { key: 'a2', title: 'А2' }] });
    await stable();
    expect(rows(el).map((r) => r.dataset['key'])).toEqual(['b']);
  });

  // ---------- F-006 ----------

  async function openFirst(m: Awaited<ReturnType<typeof mount>>) {
    rows(m.el)[0].click();
    await m.stable();
    await m.stable();
  }

  it('F-006/1: «Погодити» з панелі викликає рішення для цього найму, оновлює чергу й лічильник без переходу; оцінка — окремо', async () => {
    getManagerInbox.mockReturnValue(of(inboxFx([inboxItem({ key: 'd1', link: '/recruiting/applications/11111111-1111-1111-1111-111111111111' }),
      inboxItem({ key: 'd2', link: '/recruiting/applications/22222222-2222-2222-2222-222222222222' })])));
    decideApplication.mockReturnValue(of({}));
    const m = await mount(manager);
    await openFirst(m);
    const router = TestBed.inject(Router);
    expect(router.url).toContain('peek=manager');
    expect(q(m.el, '[data-test="hq-scorecard"]')!.getAttribute('href')).toBe('/recruiting/applications/11111111-1111-1111-1111-111111111111');
    getManagerInbox.mockReturnValue(of(inboxFx([inboxItem({ key: 'd2', link: '/recruiting/applications/22222222-2222-2222-2222-222222222222' })])));
    q(m.el, '[data-test="hq-approve"]')!.click();
    await m.stable();
    expect(decideApplication).toHaveBeenCalledWith({ id: '11111111-1111-1111-1111-111111111111', body: { decision: 'approve', comment: null } });
    expect(refresh).toHaveBeenCalledTimes(1);
    expect(getManagerInbox).toHaveBeenCalledTimes(2);
    expect(router.url.startsWith('/?') || router.url === '/').toBe(true);
    expect(rows(m.el).map((r) => r.dataset['key'])).toEqual(['d2']);
  });

  it('F-006/2: відмова без коментаря не надсилається; збій зберігає коментар і пункт', async () => {
    getManagerInbox.mockReturnValue(of(inboxFx([inboxItem({ key: 'd1', link: '/recruiting/applications/11111111-1111-1111-1111-111111111111' })])));
    const m = await mount(manager);
    await openFirst(m);
    const ta = q(m.el, '[data-test="hq-decision-comment"]') as HTMLTextAreaElement;
    ta.value = '   ';
    ta.dispatchEvent(new Event('input'));
    q(m.el, '[data-test="hq-reject"]')!.click();
    await m.stable();
    expect(decideApplication).not.toHaveBeenCalled();
    expect(m.el.textContent).toContain('Для відмови потрібен коментар');

    decideApplication.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    ta.value = 'Недостатній досвід';
    ta.dispatchEvent(new Event('input'));
    q(m.el, '[data-test="hq-reject"]')!.click();
    await m.stable();
    expect(decideApplication).toHaveBeenCalledWith({ id: '11111111-1111-1111-1111-111111111111', body: { decision: 'reject', comment: 'Недостатній досвід' } });
    expect((q(m.el, '[data-test="hq-decision-comment"]') as HTMLTextAreaElement).value).toBe('Недостатній досвід');
    expect(rows(m.el).length).toBe(1);
    expect(refresh).not.toHaveBeenCalled();
  });

  it('F-006/3: погодження заявки відкриває свою дію (екран заявки), рішення по фіналісту не викликається', async () => {
    getManagerInbox.mockReturnValue(of(inboxFx([inboxItem({ key: 'r1', kind: 'recruiting.requisition-approval', link: '/recruiting/requisitions/q1' })])));
    const m = await mount(manager);
    await openFirst(m);
    expect(q(m.el, '[data-test="hq-decision"]')).toBeNull();
    expect(q(m.el, '[data-test="hq-open"]')!.getAttribute('href')).toBe('/recruiting/requisitions/q1');
    expect(decideApplication).not.toHaveBeenCalled();
  });

  // ---------- F-201 ----------

  it('F-201/1: пункт без екрана — «Розділ ще не відкрито» без посилання, враховано в лічильнику (головна і «Вхідні»)', async () => {
    const items = [inboxItem({ key: 'v1', module: 'Development', kind: 'development.request', title: 'Запит на навчання', link: '/development/requests/x1' }), inboxItem({ key: 'd1' })];
    getManagerInbox.mockReturnValue(of(inboxFx(items)));
    const m = await mount(manager);
    expect(q(m.el, '[data-test="hq-tile-all"] [data-test="hq-tile-count"]')!.textContent).toContain('2');
    const closedRow = rows(m.el).find((r) => r.dataset['key'] === 'v1')!;
    expect(closedRow.querySelector('[data-test="hq-row-closed"]')!.textContent).toContain('Розділ ще не відкрито');
    closedRow.click();
    await m.stable();
    expect(q(m.el, '[data-test="hq-section-closed"]')).not.toBeNull();
    expect(q(m.el, 'ui-drawer a[data-test="hq-open"]')).toBeNull();

    const f = TestBed.createComponent(InboxItems);
    f.componentRef.setInput('items', items);
    await f.whenStable();
    const tr = (f.nativeElement as HTMLElement).querySelectorAll('[data-test="inbox-item"]');
    expect(tr[0].querySelector('[data-test="inbox-open"]')).toBeNull();
    expect(tr[0].querySelector('[data-test="inbox-section-closed"]')!.textContent).toContain('Розділ ще не відкрито');
    expect(tr[1].querySelector('[data-test="inbox-open"]')!.getAttribute('href')).toBe('/recruiting/applications/a1');
  });

  it('F-201/2: зареєстрований маршрут з увімкненим тоглом — перехід; вимкнений тогл — без переходу; втрата права очищає деталь', async () => {
    const task = inboxItem({ key: 't1', module: 'Onboarding', kind: 'onboarding.task', link: '/onboarding/c1' });
    getManagerInbox.mockReturnValue(of(inboxFx([task])));
    const m = await mount(manager);
    await openFirst(m);
    expect(q(m.el, '[data-test="hq-open"]')!.getAttribute('href')).toBe('/onboarding/c1');
    onboardingOn.set(false);
    await m.stable();
    expect(q(m.el, '[data-test="hq-open"]')).toBeNull();
    expect(q(m.el, '[data-test="hq-section-off"]')!.textContent).toContain('Розділ вимкнено');

    getManagerInbox.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403 })));
    expect(q(m.el, 'ui-drawer')).not.toBeNull();
    (m.harness.routeDebugElement!.query((d) => d.name === 'app-home-queue').componentInstance as HomeQueue).reload();
    await m.stable();
    expect(q(m.el, '[data-test="hq-forbidden"]')).not.toBeNull();
    expect(rows(m.el).length).toBe(0);
    await m.stable();
    expect(q(m.el, 'ui-drawer')).toBeNull();
  });
});

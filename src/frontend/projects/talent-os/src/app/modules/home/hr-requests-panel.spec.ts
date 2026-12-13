import { HttpErrorResponse } from '@angular/common/http';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { HrRequestsService, InboxItemDto, ManagerCabinetService } from 'api';
import { TranslocoService } from '@jsverse/transloco';
import { Subject, firstValueFrom, of, throwError } from 'rxjs';
import { hrCard, hrListItem, noActions } from '../../../testing/hr-request-fixtures';
import { inboxFx } from '../../../testing/manager-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInboxPage } from '../manager/manager-inbox';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { HomeQueue, HomeQueueConfig } from './home-queue';
import { HomeSources, hrRequestId, myRequestState } from './home-sources';

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }
const lazy = () => Promise.resolve([] as Routes);
const routes = (extra: Routes = []): Routes => [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'hr-requests', loadChildren: lazy },
  { path: 'manager/inbox', component: ManagerInboxPage },
  ...extra,
] }];

const item = (over: Partial<InboxItemDto> = {}): InboxItemDto => ({
  key: 'k1', module: 'HrAdmin', kind: 'processes.approval', title: 'Погодити запит', subject: 'HR-000001: Комерційний департамент',
  departmentName: 'Комерційний департамент', dueOn: '2026-12-20', overdue: false, link: '/hr-requests/r1', ...over,
});
const conflict = () => throwError(() => new HttpErrorResponse({ status: 409 }));
const tick = () => new Promise<void>((r) => setTimeout(r));

describe('Запити до HR: панель рішення, «Мої запити», 409', () => {
  const getManagerInbox = vi.fn();
  const getHrRequest = vi.fn();
  const claimHrRequest = vi.fn();
  const decideHrRequest = vi.fn();
  const commentHrRequest = vi.fn();
  const completeHrRequest = vi.fn();
  const listHrRequests = vi.fn();
  const refresh = vi.fn();

  function setup(perms = ['hradmin.request.read', 'hradmin.request.decide'], extra: Routes = []) {
    for (const f of [getManagerInbox, getHrRequest, claimHrRequest, decideHrRequest, commentHrRequest, completeHrRequest, listHrRequests, refresh]) f.mockReset();
    getManagerInbox.mockReturnValue(of(inboxFx([item(), item({ key: 'k2', kind: 'recruiting.manager-decision', link: '/recruiting/applications/00000000-0000-0000-0000-000000000001' })])));
    TestBed.configureTestingModule({ providers: [
      provideRouter(routes(extra)), provideTestI18n(), provideFakeAuth(perms),
      { provide: ManagerCabinetService, useValue: { getManagerInbox } },
      { provide: HrRequestsService, useValue: { getHrRequest, claimHrRequest, decideHrRequest, commentHrRequest, completeHrRequest, listHrRequests } },
      { provide: ManagerInbox, useValue: { refresh, read: () => getManagerInbox(), total: signal<number | null>(null), overdue: signal(0) } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: OffboardingFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ] });
  }
  async function mount(cfg: () => HomeQueueConfig, url = '/') {
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    current = cfg();
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, Host);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    return { el, stable: async () => { await tick(); await harness.fixture.whenStable(); } };
  }
  const $ = (el: ParentNode, sel: string) => el.querySelector<HTMLElement>(sel);
  const rows = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="hq-row"]')];
  const decisions = () => TestBed.inject(HomeSources).hrDecisions();
  const withDecide = (over = {}) => hrCard({ actions: { ...noActions, canDecide: true }, ...over });

  it('F-601/1: «Вхідні» → у черзі лише запити; панель показує кнопки за серверними actions і не показує оклад', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    const { el, stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    expect(rows(el).length).toBe(1);
    await stable();
    expect($(document.body, '[data-test="hra-approve"]')).not.toBeNull();
    expect($(document.body, '[data-test="hra-reject"]')).not.toBeNull();
    expect($(document.body, '[data-test="hra-claim"]')).toBeNull();
    expect($(document.body, '[data-test="hra-done"]')).toBeNull();
    expect(document.body.textContent).not.toMatch(/12\s?345/);
    expect(document.body.textContent).not.toContain('Вигадане обґрунтування');
  });

  it('F-601/1: без прав у actions — жодної кнопки рішення, лише перехід до картки', async () => {
    setup();
    getHrRequest.mockReturnValue(of(hrCard()));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    for (const a of ['hra-approve', 'hra-reject', 'hra-claim', 'hra-done']) expect($(document.body, `[data-test="${a}"]`)).toBeNull();
    expect($(document.body, '[data-test="hra-full"]')).not.toBeNull();
  });

  it('F-601/2: «Відхилити» без причини не йде; помилка пов\'язана з полем через aria-describedby', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    $(document.body, '[data-test="hra-reject"]')!.click();
    await stable();
    expect(decideHrRequest).not.toHaveBeenCalled();
    const area = $(document.body, '[data-test="hra-text"]')!;
    const err = document.getElementById(area.getAttribute('aria-describedby')!);
    expect(err?.textContent).toContain('Для відхилення потрібна причина');
    expect(area.getAttribute('aria-invalid')).toBe('true');
  });

  it('F-601/3: «Погодити» — рішення без обов\'язкового коментаря; фокус на результаті; «Вхідні» й лічильники перечитуються', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    decideHrRequest.mockReturnValue(of(hrCard({ status: 'approved', actions: noActions })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    const before = getManagerInbox.mock.calls.length;
    $(document.body, '[data-test="hra-approve"]')!.click();
    await stable();
    $(document.body, '[data-test="dialog-confirm"]')!.click();
    await stable();
    expect(decideHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { approve: true, comment: null } }, expect.anything());
    const result = $(document.body, '[data-test="hra-result"]')!;
    expect(result.textContent).toContain('Запит погоджено');
    expect(result.getAttribute('role')).toBe('status');
    expect(document.activeElement).toBe(result);
    expect(getManagerInbox.mock.calls.length).toBeGreaterThan(before);
    expect(refresh).toHaveBeenCalled();
    expect($(document.body, '[data-test="hra-approve"]')).toBeNull();
  });

  it('«Погодити» у панелі спершу просить підтвердження: скасування діалогу рішення не надсилає', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    decideHrRequest.mockReturnValue(of(hrCard({ status: 'approved', actions: noActions })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    $(document.body, '[data-test="hra-approve"]')!.click();
    await stable();
    expect($(document.body, '[data-test="dialog-message"]')).not.toBeNull();
    $(document.body, '[data-test="dialog-cancel"]')!.click();
    await stable();
    expect(decideHrRequest).not.toHaveBeenCalled();
    $(document.body, '[data-test="hra-approve"]')!.click();
    await stable();
    $(document.body, '[data-test="dialog-confirm"]')!.click();
    await stable();
    expect(decideHrRequest).toHaveBeenCalledTimes(1);
  });

  it('«Уточнення від HR»: текст питання, поле відповіді й «Надіслати відповідь» (кнопок рішення немає)', async () => {
    setup();
    const question = { id: 'c1', authorUserId: 'u9', authorName: 'Кадровик', kind: 'question', internal: false, body: 'Вкажіть дату початку', createdAt: '2026-12-10T10:00:00Z' };
    getHrRequest.mockReturnValue(of(hrCard({ awaiting: 'initiator', comments: [question], actions: { ...noActions, canComment: true } })));
    commentHrRequest.mockReturnValue(of(hrCard({ awaiting: 'handler', actions: noActions })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    expect($(document.body, '[data-test="hra-question"]')?.textContent).toContain('Вкажіть дату початку');
    expect($(document.body, '[data-test="hra-approve"]')).toBeNull();
    $(document.body, '[data-test="hra-answer"]')!.click();
    await stable();
    expect(commentHrRequest).not.toHaveBeenCalled();
    const area = $(document.body, '[data-test="hra-answer-text"]') as HTMLTextAreaElement;
    area.value = '1 січня';
    area.dispatchEvent(new Event('input'));
    $(document.body, '[data-test="hra-answer"]')!.click();
    await stable();
    expect(commentHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { kind: 'answer', body: '1 січня', internal: false } }, expect.anything());
    expect($(document.body, '[data-test="hra-result"]')?.textContent).toContain('Відповідь надіслано');
  });

  it('F-601/4: «Відхилити» з причиною передає її серверу', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    decideHrRequest.mockReturnValue(of(hrCard({ status: 'rejected', actions: noActions })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    const area = $(document.body, '[data-test="hra-text"]') as HTMLTextAreaElement;
    area.value = 'Немає бюджету';
    area.dispatchEvent(new Event('input'));
    $(document.body, '[data-test="hra-reject"]')!.click();
    await stable();
    expect(decideHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { approve: false, comment: 'Немає бюджету' } }, expect.anything());
  });

  it('F-601/5: «Узяти в роботу» окремо; після нього панель показує рішення з нових actions', async () => {
    setup(['hradmin.request.read', 'hradmin.request.handle']);
    getHrRequest.mockReturnValue(of(hrCard({ actions: { ...noActions, canClaim: true } })));
    claimHrRequest.mockReturnValue(of(hrCard({ handlerName: 'Кадровик Тест', actions: { ...noActions, canDecide: true } })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    expect($(document.body, '[data-test="hra-approve"]')).toBeNull();
    $(document.body, '[data-test="hra-claim"]')!.click();
    await stable();
    expect(claimHrRequest).toHaveBeenCalledWith({ id: 'r1' }, expect.anything());
    expect($(document.body, '[data-test="hra-approve"]')).not.toBeNull();
    expect($(document.body, '[data-test="hra-assignment"]')!.textContent).toContain('Кадровик Тест');
  });

  it('F-601/6: canDone — «Позначити виконаним» з приміткою', async () => {
    setup(['hradmin.request.read', 'hradmin.request.handle']);
    getHrRequest.mockReturnValue(of(hrCard({ status: 'approved', actions: { ...noActions, canDone: true } })));
    completeHrRequest.mockReturnValue(of(hrCard({ status: 'done', actions: noActions })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    $(document.body, '[data-test="hra-done"]')!.click();
    await stable();
    expect(completeHrRequest).toHaveBeenCalledWith({ id: 'r1', body: { note: null, fileIds: null } }, expect.anything());
    expect($(document.body, '[data-test="hra-result"]')!.textContent).toContain('виконаним');
  });

  it('F-601/7: 409 — «Запит змінився. Перегляньте актуальний стан», запит і черга перечитуються, фокус на повідомленні, помилка зв\'язана з кнопками', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    decideHrRequest.mockReturnValue(conflict());
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    const cardReads = getHrRequest.mock.calls.length;
    const inboxReads = getManagerInbox.mock.calls.length;
    getHrRequest.mockReturnValue(of(hrCard({ handlerName: 'Інший кадровик', actions: noActions })));
    $(document.body, '[data-test="hra-approve"]')!.click();
    await stable();
    $(document.body, '[data-test="dialog-confirm"]')!.click();
    await stable();
    const msg = $(document.body, '[data-test="hra-conflict"]')!;
    expect(msg.textContent).toContain('Запит змінився. Перегляньте актуальний стан');
    expect(msg.getAttribute('role')).toBe('alert');
    expect(document.activeElement).toBe(msg);
    expect(getHrRequest.mock.calls.length).toBeGreaterThan(cardReads);
    expect(getManagerInbox.mock.calls.length).toBeGreaterThan(inboxReads);
    // Після перечитування кнопок рішення вже немає, актуальний виконавець видно.
    expect($(document.body, '[data-test="hra-approve"]')).toBeNull();
    expect($(document.body, '[data-test="hra-assignment"]')!.textContent).toContain('Інший кадровик');
  });

  it('F-603/1: запит, переданий у кадрову подію, — рядок «Передано в кадрову подію HE-…» з кроком; посилання лише коли розділ відкрито; строку немає', async () => {
    const ev = { id: 'e1', number: 'HE-000001', status: 'open', currentStep: 'onec', currentStepName: 'Наказ у 1С' };
    setup();
    getHrRequest.mockReturnValue(of(hrCard({ status: 'approved', hrEvent: ev })));
    const a = await mount(decisions, '/?peek=hrDecisions:k1');
    await a.stable();
    const line = $(document.body, '[data-test="request-event"]')!;
    expect(line.textContent).toContain('Передано в кадрову подію HE-000001');
    expect(line.textContent).toContain('крок: Наказ у 1С');
    expect($(line, '[data-test="request-event-link"]')).toBeNull(); // розділу /hr-events ще не відкрито

    TestBed.resetTestingModule();
    setup(['hradmin.request.read', 'hradmin.request.decide', 'hradmin.hr-event.read'], [{ path: 'hr-events', loadChildren: lazy }]);
    getHrRequest.mockReturnValue(of(hrCard({ status: 'approved', hrEvent: ev })));
    const b = await mount(decisions, '/?peek=hrDecisions:k1');
    await b.stable();
    expect($(document.body, '[data-test="request-event-link"]')?.getAttribute('href')).toBe('/hr-events/e1');
  });

  it('J-6: повільне читання запиту, що почалось до дії, не затирає свіжу картку панелі', async () => {
    setup(['hradmin.request.read', 'hradmin.request.handle']);
    const first = hrCard({ actions: { ...noActions, canClaim: true } });
    getHrRequest.mockReturnValue(of(first));
    claimHrRequest.mockReturnValue(of(hrCard({ handlerName: 'Кадровик Свіжий', actions: noActions })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    const slow = new Subject<ReturnType<typeof hrCard>>();
    getHrRequest.mockReturnValue(slow);
    const cmp = (globalThis as unknown as { ng: { getComponent: (e: Element) => { load: () => void } } }).ng.getComponent(document.querySelector('app-hr-request-action')!);
    cmp.load(); // читання №2 повисло
    $(document.body, '[data-test="hra-claim"]')!.click(); // дія: свіжа картка
    await stable();
    expect($(document.body, '[data-test="hra-assignment"]')!.textContent).toContain('Кадровик Свіжий');
    slow.next(first);
    await stable();
    expect($(document.body, '[data-test="hra-assignment"]')!.textContent).toContain('Кадровик Свіжий');
    expect($(document.body, '[data-test="hra-claim"]')).toBeNull();
  });

  it('F-601/8: панель керівника на головній також відкриває рішення по запиту (рядок hr-requests у «Чекає мого рішення»)', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    const { stable } = await mount(() => TestBed.inject(HomeSources).manager(), '/?peek=manager:k1');
    await stable();
    expect($(document.body, '[data-test="hra-approve"]')).not.toBeNull();
    expect($(document.body, '[data-test="hq-approve"]')).toBeNull();
  });

  it('F-601/10: у черзі рішень лише approval/fulfil/unrouted; питання й відповіді ініціатора (reply, clarification) не потрапляють', async () => {
    setup();
    getManagerInbox.mockReturnValue(of(inboxFx([
      item({ key: 'a', kind: 'processes.approval', link: '/hr-requests/a' }), item({ key: 'b', kind: 'hr-requests.fulfil', link: '/hr-requests/b' }),
      item({ key: 'c', kind: 'hr-requests.unrouted', link: '/hr-requests/c' }), item({ key: 'd', kind: 'hr-requests.reply', link: '/hr-requests/d' }),
      item({ key: 'e', kind: 'hr-requests.clarification', link: '/hr-requests/e' }),
    ])));
    const { el } = await mount(decisions);
    expect(rows(el).length).toBe(3);
  });

  it('Q-229: 404 «Вхідних» (вимкнено кабінет керівника) — правдивий текст, а не «Запити до HR вимкнено»', async () => {
    setup();
    getManagerInbox.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    const { el } = await mount(decisions);
    const text = $(el, '[data-test="hq-off"]')!.textContent!;
    expect(text).toContain('вимкнено «Вхідні» кабінету керівника');
    expect(text).not.toContain('Запити до HR вимкнено');
  });

  it('F-601/11: лише «Узяти в роботу» — поля примітки немає (claim не приймає тіла)', async () => {
    setup(['hradmin.request.read', 'hradmin.request.handle']);
    getHrRequest.mockReturnValue(of(hrCard({ actions: { ...noActions, canClaim: true } })));
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    expect($(document.body, '[data-test="hra-claim"]')).not.toBeNull();
    expect($(document.body, '[data-test="hra-text"]')).toBeNull();
  });

  it('F-601/12: поки дія триває, «Наступний» заблоковано; відповідь запиту, який панель уже залишила, не потрапляє в нову картку', async () => {
    setup();
    getManagerInbox.mockReturnValue(of(inboxFx([item(), item({ key: 'k2', kind: 'hr-requests.fulfil', link: '/hr-requests/r2' })])));
    getHrRequest.mockImplementation(({ id }: { id: string }) => of(hrCard({ id, number: id === 'r1' ? 'HR-000001' : 'HR-000002', actions: { ...noActions, canDecide: true } })));
    const late = new Subject<ReturnType<typeof hrCard>>();
    decideHrRequest.mockReturnValue(late);
    const { stable } = await mount(decisions, '/?peek=hrDecisions:k1');
    await stable();
    $(document.body, '[data-test="hra-approve"]')!.click();
    await stable();
    $(document.body, '[data-test="dialog-confirm"]')!.click();
    await stable();
    const next = $(document.body, '[data-test="drawer-next"]') as HTMLButtonElement;
    expect(next.disabled).toBe(true);
    // Відповідь приходить, коли панель уже на іншому запиті (перехід у обхід кнопки, напр. зміною адреси).
    await TestBed.inject(Router).navigate([], { queryParams: { peek: 'hrDecisions:k2' } });
    await stable();
    expect($(document.body, '[data-test="hra-title"]')!.textContent).toContain('HR-000002');
    late.next(hrCard({ id: 'r1', number: 'HR-000001', status: 'approved', actions: noActions }));
    late.complete();
    await stable();
    expect($(document.body, '[data-test="hra-title"]')!.textContent).toContain('HR-000002');
    expect($(document.body, '[data-test="hra-result"]')).toBeNull();
    expect(($(document.body, '[data-test="drawer-next"]') as HTMLButtonElement).disabled).toBe(true); // k2 — останній, busy знято
    expect(($(document.body, '[data-test="drawer-prev"]') as HTMLButtonElement).disabled).toBe(false);
  });

  it('hrRequestId: лише запити; `/hr-requests/new` і чужі посилання не рахуються', () => {
    const r = (kind: string, link: string) => ({ key: 'k', title: 't', kind, link });
    expect(hrRequestId(r('processes.approval', '/hr-requests/abc'))).toBe('abc');
    expect(hrRequestId(r('hr-requests.fulfil', '/hr-requests/abc?x=1'))).toBe('abc');
    expect(hrRequestId(r('hr-requests.fulfil', '/hr-requests/new'))).toBeNull();
    expect(hrRequestId(r('processes.attention', '/admin/processes'))).toBeNull();
    expect(hrRequestId(r('recruiting.manager-decision', '/hr-requests/abc'))).toBeNull();
  });

  it('F-602/1: «Мої запити» — статус словом з awaiting, строк запиту; чернетки й відкриті; закриті не показуються; окладу в рядках немає', async () => {
    setup(['hradmin.request.read', 'hradmin.request.create']);
    listHrRequests.mockReturnValue(of({ items: [
      hrListItem({ id: 'a', number: 'HR-000010', awaiting: 'initiator', status: 'in_approval' }),
      hrListItem({ id: 'b', number: 'HR-000011', awaiting: 'none', status: 'in_approval', dueOn: '2026-12-22' }),
      hrListItem({ id: 'c', number: 'HR-000012', awaiting: 'handler', status: 'approved' }),
      hrListItem({ id: 'd', number: 'HR-000013', awaiting: 'none', status: 'draft', dueOn: null }),
      hrListItem({ id: 'e', number: 'HR-000014', awaiting: 'none', status: 'done' }),
    ], nextCursor: null }));
    const { el } = await mount(() => TestBed.inject(HomeSources).myHrRequests());
    expect(listHrRequests).toHaveBeenCalledWith(expect.objectContaining({ view: 'mine' }), expect.anything());
    const text = rows(el).map((r) => r.textContent!);
    expect(text.length).toBe(4);
    expect(text[0]).toContain('Чекає на вашу відповідь');
    expect(text[1]).toContain('На погодженні');
    expect(text[1]).toContain('22.12.2026');
    expect(text[2]).toContain('У роботі HR');
    expect(text[3]).toContain('Чернетка');
    expect(el.textContent).not.toMatch(/грн|оклад/i);
    $(el, '[data-test="hq-tile-you"]')!.click();
    await tick();
    expect(rows(el).length).toBe(1);
  });

  it('F-602/2: myRequestState — слова з awaiting', () => {
    const t = (k: string) => k.split('.').pop()!;
    expect(myRequestState('in_approval', 'initiator', t)).toBe('initiator');
    expect(myRequestState('in_approval', 'none', t)).toBe('inApproval');
    expect(myRequestState('submitted', 'handler', t)).toBe('handler');
    expect(myRequestState('draft', 'none', t)).toBe('draft');
  });

  it('F-602/3: рядок «Мої запити» відкриває панель зі станом без кнопок рішення', async () => {
    setup(['hradmin.request.read', 'hradmin.request.create']);
    listHrRequests.mockReturnValue(of({ items: [hrListItem({ id: 'r1', awaiting: 'initiator' })], nextCursor: null }));
    getHrRequest.mockReturnValue(of(hrCard({ awaiting: 'initiator' })));
    const { stable } = await mount(() => TestBed.inject(HomeSources).myHrRequests(), '/?peek=hrMine:r1');
    await stable();
    expect($(document.body, '[data-test="hra-awaiting"]')!.textContent).toContain('очікує відповіді ініціатора');
    expect($(document.body, '[data-test="hra-approve"]')).toBeNull();
    expect(document.body.textContent).not.toMatch(/12\s?345/);
  });

  it('F-601/9: на сторінці «Вхідні» запит відкривається панеллю; після рішення перелік і лічильники оновлюються', async () => {
    setup();
    getHrRequest.mockReturnValue(of(withDecide()));
    decideHrRequest.mockReturnValue(of(hrCard({ status: 'approved', actions: noActions })));
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/manager/inbox', ManagerInboxPage);
    await harness.fixture.whenStable();
    const el = harness.fixture.nativeElement as HTMLElement;
    const buttons = el.querySelectorAll<HTMLButtonElement>('[data-test="inbox-review"]');
    expect(buttons.length).toBe(1); // лише для пункту-запиту
    buttons[0].click();
    await tick(); await harness.fixture.whenStable();
    const before = getManagerInbox.mock.calls.length;
    $(document.body, '[data-test="hra-approve"]')!.click();
    await tick(); await harness.fixture.whenStable();
    $(document.body, '[data-test="dialog-confirm"]')!.click();
    await tick(); await harness.fixture.whenStable();
    expect(decideHrRequest).toHaveBeenCalled();
    expect(getManagerInbox.mock.calls.length).toBeGreaterThan(before);
    expect($(document.body, '[data-test="hra-result"]')).not.toBeNull(); // панель лишилась на результаті
  });
});

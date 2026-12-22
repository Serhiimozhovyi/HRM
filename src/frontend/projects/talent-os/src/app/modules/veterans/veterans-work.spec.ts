import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { ManagerCabinetService, VeteranCaseDto, VeteranCaseRowDto, VeteranPostDto, VeteranPostRowDto, VeteranRequestDto, VeteranSuggestionDto, VeteransService } from 'api';
import { firstValueFrom, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ControlFeatures } from '../hr-control/control-features';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { OffboardingFeatures } from '../onboarding/offboarding/offboarding-features';
import { HomeQueue, HomeQueueConfig } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { VETERANS_ROUTES } from './veterans.routes';

let current: HomeQueueConfig;
@Component({ imports: [HomeQueue], template: '<app-home-queue [config]="cfg" />' })
class Host { cfg = current; }
const ROUTES: Routes = [{ path: '', children: [
  { path: '', pathMatch: 'full', component: Host },
  { path: 'veterans', children: VETERANS_ROUTES },
] }];

// Лише вигадані дані: без ПІБ, контактів і змісту звернень реальних людей.
const C1 = '11111111-1111-1111-1111-111111111111';
const C2 = '22222222-2222-2222-2222-222222222222';
const suggestion = (id: string, over: Partial<VeteranSuggestionDto> = {}): VeteranSuggestionDto => ({
  id, kind: 'offer_support', change: 'demobilized', changedOn: '2026-12-05', createdAt: '2026-12-06T08:00:00Z', caseCode: null, caseId: null,
  departmentName: 'Тестовий підрозділ', dismissReason: null, handledAt: null, status: 'open', ...over,
});
const caseRow = (id: string, code: number, due: string | null, over: Partial<VeteranCaseRowDto> = {}): VeteranCaseRowDto => ({
  id, code, category: 'demobilized', stage: 'active', coordinator: { userId: 'u1', name: 'Тест Координатор' }, departmentName: 'Тестовий підрозділ',
  employmentEnded: false, nextAction: due ? { dueOn: due, isOverdue: false, text: 'Дія', assignee: null, assigneeLabel: 'Координатор' } : null,
  nextMeetingOn: null, openRequests: 1, openedOn: '2026-11-01', overdueActions: 0, version: 5, ...over,
});
const req = (id: string, over: Partial<VeteranRequestDto> = {}): VeteranRequestDto => ({
  id, number: 1, title: 'Тестове звернення', topic: 'documents', status: 'in_progress', closedOn: null, isOverdue: false, nextAction: null,
  nextActionMissing: true, openedOn: '2026-11-02', outcome: null, version: 3, ...over,
});
const card = (id: string, code: number, over: Partial<VeteranCaseDto> = {}): VeteranCaseDto => ({
  id, code, category: 'demobilized', stage: 'active', closeReason: null, closedOn: null, consentGivenOn: '2026-12-10',
  coordinator: { userId: 'u1', name: 'Тест Координатор' }, departmentName: 'Тестовий підрозділ', employmentEnded: false, hasDeliveryEmail: false,
  nextAction: null, nextMeetingOn: null, openRequests: 1, openedOn: '2026-12-10', overdueActions: 0, preferredContact: 'in_person',
  requests: [req('q1'), req('q-done', { status: 'done' })], source: 'manual', subscribePosts: false, version: 5, ...over,
});
const postRow = (id: string): VeteranPostRowDto => ({
  id, title: `Тестовий матеріал ${id}`, audience: 'veterans', category: 'benefits', createdAt: '2026-12-11T09:00:00Z', origin: 'ai',
  sourceUrl: 'https://example.org/news/1', status: 'draft', suggestedChannels: ['telegram'], value: null, version: 2,
});
const post = (id: string, over: Partial<VeteranPostDto> = {}): VeteranPostDto => ({
  ...postRow(id), ai: null, deadlines: null, forWhom: 'Тест', foundItem: { id: 'f1', foundAt: '', publishedOn: null, sourceName: 'Тестове джерело', title: 't', url: 'https://example.org/news/1', value: '' },
  history: [], publications: [], publishedAt: null, rejectReason: null, reviewedAt: null, reviewedBy: null, whatHappened: 'Що сталося', whatToDo: 'Що зробити', whatYouGet: '',
  ...over,
});

describe('F-109: супровід ветеранів і матеріали', () => {
  const api = {
    listVeteranSuggestions: vi.fn(), acceptVeteranSuggestion: vi.fn(), listVeteranCases: vi.fn(), getVeteranCase: vi.fn(),
    setVeteranRequestNextAction: vi.fn(), listVeteranCoordinators: vi.fn(), handOverVeteranCase: vi.fn(),
    listVeteranPosts: vi.fn(), getVeteranPost: vi.fn(), approveVeteranPost: vi.fn(), createVeteranCase: vi.fn(),
  };
  const cabinet = { getManagerInbox: vi.fn() };
  beforeEach(() => {
    for (const f of [...Object.values(api), ...Object.values(cabinet)]) f.mockReset();
  });

  function configure(perms: string[]) {
    TestBed.configureTestingModule({ providers: [
      provideRouter(ROUTES), provideTestI18n(), provideFakeAuth(perms),
      { provide: VeteransService, useValue: api },
      { provide: ManagerCabinetService, useValue: cabinet },
      { provide: ManagerInbox, useValue: { refresh: vi.fn() } },
      { provide: ManagerScope, useValue: { off: signal(false) } },
      { provide: OnboardingFeatures, useValue: { moduleOn: signal(true), cabinetOn: signal(true) } },
      { provide: OffboardingFeatures, useValue: { moduleOn: signal(true) } },
      { provide: ControlFeatures, useValue: { moduleOn: signal(true) } },
      { provide: HrRequestsFeatures, useValue: { moduleOn: signal(true) } },
    ] });
  }
  async function mount(perms: string[], cfg: ((s: HomeSources) => HomeQueueConfig) | null, url = '/') {
    configure(perms);
    await firstValueFrom(TestBed.inject(TranslocoService).load('uk'));
    if (cfg) current = cfg(TestBed.inject(HomeSources));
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
  async function click(el: HTMLElement, sel: string, stable: () => Promise<unknown>) { $(el, sel)!.click(); await stable(); }

  it('F-109/1: координатор вказує підставу (дату згоди) і приймає пропозицію — відкривається повернута справа, пропозиція зникає', async () => {
    api.listVeteranSuggestions.mockReturnValueOnce(of({ items: [suggestion('s1'), suggestion('s2')], nextCursor: null, total: 2 }))
      .mockReturnValue(of({ items: [suggestion('s2')], nextCursor: null, total: 1 }));
    api.acceptVeteranSuggestion.mockReturnValue(of({ case: card(C1, 7), suggestion: suggestion('s1', { status: 'accepted', caseId: C1 }) }));
    const { el, stable } = await mount(['veterans.suggestion.handle', 'veterans.case.write'], (s) => s.veteranSuggestions());
    expect(api.listVeteranSuggestions).toHaveBeenCalledWith({ status: 'open' }, expect.anything());
    await click(el, '[data-test="hq-row"][data-key="s1"]', stable);
    // Без підстави прийняти не можна.
    expect(($(el, '[data-test="vet-accept-start"]') as HTMLButtonElement).disabled).toBe(true);
    input(el, '[data-test="vet-consent"] input', '2026-12-10', 'input');
    await stable();
    await click(el, '[data-test="vet-accept-start"]', stable);
    await click(el, '[data-test="vet-accept-confirm"]', stable);
    expect(api.acceptVeteranSuggestion).toHaveBeenCalledTimes(1);
    expect(api.acceptVeteranSuggestion.mock.calls[0][0]).toEqual({ id: 's1', body: expect.objectContaining({ consentGivenOn: '2026-12-10', category: 'demobilized', preferredContact: 'in_person', version: null }) });
    expect(rows(el)).toEqual(['s2']);
    expect($(el, '[data-test="vet-case-opened"]')).not.toBeNull();
    expect($(el, '[data-test="vet-case-code"]')!.textContent).toContain('В-007');
  });

  it('F-109/1: пропозиція оновити категорію наявної справи йде з версією цієї справи', async () => {
    api.listVeteranSuggestions.mockReturnValue(of({ items: [suggestion('s1', { kind: 'update_category', change: 'mobilized', caseId: C1, caseCode: 7 })], nextCursor: null, total: 1 }));
    api.getVeteranCase.mockReturnValue(of(card(C1, 7, { version: 9 })));
    api.acceptVeteranSuggestion.mockReturnValue(of({ case: card(C1, 7, { category: 'serving' }), suggestion: suggestion('s1') }));
    const { el, stable } = await mount(['veterans.suggestion.handle', 'veterans.case.write'], (s) => s.veteranSuggestions());
    await click(el, '[data-test="hq-row"]', stable);
    expect($(el, '[data-test="vet-consent"]')).toBeNull();
    expect(el.querySelector<HTMLSelectElement>('[data-test="vet-category"]')!.value).toBe('serving');
    await click(el, '[data-test="vet-accept-start"]', stable);
    await click(el, '[data-test="vet-accept-confirm"]', stable);
    expect(api.acceptVeteranSuggestion.mock.calls[0][0]).toEqual({ id: 's1', body: expect.objectContaining({ category: 'serving', version: 9, consentGivenOn: null }) });
  });

  it('F-109/1: наступна дія і строк зберігаються для цього звернення з його версією; справа стає на нову позицію', async () => {
    api.listVeteranCases.mockReturnValueOnce(of({ items: [caseRow(C1, 1, '2026-12-14'), caseRow(C2, 2, '2026-12-20')], nextCursor: null, total: 2 }))
      .mockReturnValue(of({ items: [caseRow(C1, 1, '2026-12-28'), caseRow(C2, 2, '2026-12-20')], nextCursor: null, total: 2 }));
    api.getVeteranCase.mockReturnValue(of(card(C1, 1)));
    api.setVeteranRequestNextAction.mockReturnValue(of(req('q1', { version: 4, nextActionMissing: false })));
    const { el, stable } = await mount(['veterans.case.read', 'veterans.case.write'], (s) => s.veteranActions());
    expect(api.listVeteranCases).toHaveBeenCalledWith({ view: 'mine', limit: 50 }, expect.anything());
    expect(rows(el)).toEqual([C1, C2]);
    await click(el, `[data-test="hq-row"][data-key="${C1}"]`, stable);
    // Закрите звернення не пропонується.
    expect([...el.querySelectorAll<HTMLOptionElement>('[data-test="vet-request"] option')].map((o) => o.value)).toEqual(['q1']);
    input(el, '[data-test="vet-next-text"]', 'Зателефонувати щодо документів', 'input');
    input(el, '[data-test="vet-next-due"] input', '2026-12-28', 'input');
    input(el, '[data-test="vet-next-assignee"]', 'Координатор', 'input');
    await stable();
    await click(el, '[data-test="vet-next-save"]', stable);
    await click(el, '[data-test="vet-next-confirm"]', stable);
    expect(api.setVeteranRequestNextAction).toHaveBeenCalledWith({ id: 'q1', body: {
      text: 'Зателефонувати щодо документів', dueOn: '2026-12-28', assigneeUserId: null, assigneeLabel: 'Координатор', version: 3,
    } }, expect.anything());
    expect(rows(el)).toEqual([C2, C1]);
    expect($(el, '[data-test="vet-next"]')).not.toBeNull();
  });

  it('F-109/2: керівник передає справу дозволеному координатору — handOverVeteranCase з версією, черга звіряється із сервером', async () => {
    cabinet.getManagerInbox.mockReturnValueOnce(of({ items: [
      { key: `veterans.coordinator-out-of-scope:${C1}`, kind: 'veterans.coordinator-out-of-scope', module: 'Veterans', title: 'Координатор поза областю картки: В-001',
        subject: null, departmentName: null, dueOn: null, overdue: false, link: `/veterans/cases/${C1}` },
      { key: 'veterans.post-review', kind: 'veterans.post-review', module: 'Veterans', title: 'Чернетки', subject: null, departmentName: null, dueOn: null, overdue: false, link: '/veterans/posts' },
    ], total: 2, overdueTotal: 0, truncated: false })).mockReturnValue(of({ items: [], total: 0, overdueTotal: 0, truncated: false }));
    api.getVeteranCase.mockReturnValue(of(card(C1, 1)));
    api.listVeteranCoordinators.mockReturnValue(of([{ userId: 'u1', name: 'Тест Координатор', activeCases: 3 }, { userId: 'u2', name: 'Тест Інший', activeCases: 1 }]));
    api.handOverVeteranCase.mockReturnValue(of(card(C1, 1, { coordinator: { userId: 'u2', name: 'Тест Інший' } })));
    const { el, stable } = await mount(['veterans.case.read', 'veterans.case.assign'], (s) => s.veteranHandover());
    expect(cabinet.getManagerInbox).toHaveBeenCalledWith({ module: 'Veterans' }, expect.anything());
    expect(rows(el)).toEqual([C1]);
    await click(el, '[data-test="hq-row"]', stable);
    expect(api.listVeteranCoordinators).toHaveBeenCalledWith({ caseId: C1 }, expect.anything());
    // Поточний координатор не пропонується.
    expect([...el.querySelectorAll<HTMLOptionElement>('[data-test="vet-handover-to"] option')].map((o) => o.value).filter(Boolean)).toEqual(['u2']);
    select(el, '[data-test="vet-handover-to"]', 'u2');
    await stable();
    await click(el, '[data-test="vet-handover-start"]', stable);
    await click(el, '[data-test="vet-handover-confirm"]', stable);
    expect(api.handOverVeteranCase).toHaveBeenCalledWith({ id: C1, body: { toUserId: 'u2', note: null, version: 5 } }, expect.anything());
    expect(cabinet.getManagerInbox).toHaveBeenCalledTimes(2);
    expect(rows(el)).toEqual([]);
  });

  it('F-109/2: відмова лишає попереднє призначення і показує нейтральну помилку без тексту сервера', async () => {
    cabinet.getManagerInbox.mockReturnValue(of({ items: [], total: 0, overdueTotal: 0, truncated: false }));
    api.listVeteranCases.mockReturnValue(of({ items: [caseRow(C1, 1, null)], nextCursor: null, total: 1 }));
    api.getVeteranCase.mockReturnValue(of(card(C1, 1)));
    api.listVeteranCoordinators.mockReturnValue(of([{ userId: 'u2', name: 'Тест Інший', activeCases: 1 }]));
    api.handOverVeteranCase.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 403, error: { title: 'Підрозділ Секретний недоступний' } })));
    const { el, stable } = await mount(['veterans.case.read', 'veterans.case.assign'], (s) => s.veteranHandover());
    await click(el, '[data-test="hq-tile-all"]', stable);
    expect(api.listVeteranCases).toHaveBeenCalledWith({ view: 'all', limit: 50 }, expect.anything());
    await click(el, '[data-test="hq-row"]', stable);
    select(el, '[data-test="vet-handover-to"]', 'u2');
    await stable();
    await click(el, '[data-test="vet-handover-start"]', stable);
    await click(el, '[data-test="vet-handover-confirm"]', stable);
    const err = $(el, '[data-test="vet-handover-error"]')!.textContent!;
    expect(err).toContain('Призначення не змінено');
    expect(el.textContent).not.toContain('Секретний');
    expect($(el, '[data-test="vet-handover-current"]')!.textContent).toContain('Тест Координатор');
    expect(rows(el)).toEqual([C1]);
  });

  it('F-109/2: тайм-аут — повтор спершу перечитує справу; вже передано — другого запиту немає', async () => {
    cabinet.getManagerInbox.mockReturnValue(of({ items: [], total: 0, overdueTotal: 0, truncated: false }));
    api.listVeteranCases.mockReturnValue(of({ items: [caseRow(C1, 1, null)], nextCursor: null, total: 1 }));
    api.getVeteranCase.mockReturnValueOnce(of(card(C1, 1))).mockReturnValue(of(card(C1, 1, { coordinator: { userId: 'u2', name: 'Тест Інший' }, version: 6 })));
    api.listVeteranCoordinators.mockReturnValue(of([{ userId: 'u2', name: 'Тест Інший', activeCases: 1 }]));
    api.handOverVeteranCase.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 504 })));
    const { el, stable } = await mount(['veterans.case.read', 'veterans.case.assign'], (s) => s.veteranHandover());
    await click(el, '[data-test="hq-tile-all"]', stable);
    await click(el, '[data-test="hq-row"]', stable);
    select(el, '[data-test="vet-handover-to"]', 'u2');
    await stable();
    await click(el, '[data-test="vet-handover-start"]', stable);
    await click(el, '[data-test="vet-handover-confirm"]', stable);
    expect($(el, '[data-test="vet-handover-error"]')).not.toBeNull();
    await click(el, '[data-test="vet-handover-confirm"]', stable);
    expect(api.handOverVeteranCase).toHaveBeenCalledTimes(1);
    expect(api.getVeteranCase).toHaveBeenCalledTimes(2);
  });

  it('F-109/3: джерело, аудиторія й канал перевірено → «Погодити матеріал»; чернетка виходить із черги, справ читачів не створено', async () => {
    api.listVeteranPosts.mockReturnValueOnce(of({ items: [postRow('p1'), postRow('p2')], nextCursor: null, total: 2 }))
      .mockReturnValue(of({ items: [postRow('p2')], nextCursor: null, total: 1 }));
    api.getVeteranPost.mockReturnValue(of(post('p1')));
    api.approveVeteranPost.mockReturnValue(of(post('p1', { status: 'approved' })));
    const { el, stable } = await mount(['veterans.post.review'], (s) => s.veteranPosts());
    expect(api.listVeteranPosts).toHaveBeenCalledWith({ status: 'draft' }, expect.anything());
    await click(el, '[data-test="hq-row"][data-key="p1"]', stable);
    expect($(el, '[data-test="vet-post-source"]')!.textContent).toContain('Тестове джерело');
    expect($(el, '[data-test="vet-post-audience"]')!.textContent).toContain('Ветерани');
    expect(el.querySelector<HTMLInputElement>('[data-test="vet-channel-telegram"]')!.checked).toBe(true);
    await click(el, '[data-test="vet-approve-start"]', stable);
    expect($(el, '.q')!.textContent).toContain('Перевірте джерело, аудиторію й канал');
    await click(el, '[data-test="vet-approve-confirm"]', stable);
    expect(api.approveVeteranPost).toHaveBeenCalledWith({ id: 'p1', body: { channels: ['telegram'], version: 2 } }, expect.anything());
    expect(rows(el)).toEqual(['p2']);
    expect(api.createVeteranCase).not.toHaveBeenCalled();
    expect(api.acceptVeteranSuggestion).not.toHaveBeenCalled();
  });

  it('F-109/3: без права погодження черги матеріалів немає, вміст чернеток не читається', async () => {
    api.listVeteranCases.mockReturnValue(of({ items: [], nextCursor: null, total: 0 }));
    const { el } = await mount(['veterans.case.read', 'veterans.case.write'], null, '/veterans/posts');
    expect(TestBed.inject(Router).url).toBe('/veterans');
    expect($(el, '[data-test="home-queue-veteranActions"]')).not.toBeNull();
    expect($(el, '[data-test="home-queue-veteranPosts"]')).toBeNull();
    expect(api.listVeteranPosts).not.toHaveBeenCalled();
    expect(api.getVeteranPost).not.toHaveBeenCalled();
  });

  it('F-109/3: огляд вимкнено — пряме посилання показує «вимкнено» без читання чернетки', async () => {
    api.listVeteranPosts.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'feature_disabled' } })));
    const { el } = await mount(['veterans.post.review'], null, '/veterans/posts');
    expect(TestBed.inject(Router).url).toBe('/veterans/posts');
    expect($(el, '[data-test="posts-off"]')).not.toBeNull();
    expect(api.getVeteranPost).not.toHaveBeenCalled();
  });

  it('F-201: пряма адреса справи відкриває чергу координатора з панеллю цієї справи', async () => {
    api.listVeteranCases.mockReturnValue(of({ items: [caseRow(C1, 1, '2026-12-14'), caseRow(C2, 2, null)], nextCursor: null, total: 2 }));
    api.getVeteranCase.mockReturnValue(of(card(C2, 2)));
    const { el } = await mount(['veterans.case.read', 'veterans.case.write'], null, `/veterans/cases/${C2}`);
    expect(decodeURIComponent(TestBed.inject(Router).url)).toBe(`/veterans?peek=veteranActions:${C2}`);
    expect($(el, 'ui-drawer h2')!.textContent).toContain('В-002');
  });

  // ---------- S1, S6: повний список черги, згортання порожніх ----------

  const ALL = ['veterans.suggestion.handle', 'veterans.case.write', 'veterans.case.assign', 'veterans.post.review'];

  it('S1: у джерелах головної кожна черга веде до власного списку (?queue=), а не до самої сторінки', () => {
    configure(ALL);
    const s = TestBed.inject(HomeSources);
    const q = (c: HomeQueueConfig) => c.all?.queryParams?.['queue'];
    expect([s.veteranSuggestions(), s.veteranActions(), s.veteranHandover(), s.veteranPosts()].map(q)).toEqual(['suggestions', 'actions', 'handover', 'posts']);
    expect(s.veteranActions().all?.url).toBe('/veterans');
  });

  it('S1/S6: сторінка розділу — порожні черги (крім передачі) згортаються в рядки, заповнена веде до свого списку', async () => {
    api.listVeteranSuggestions.mockReturnValue(of({ items: [], nextCursor: null, total: 0 }));
    api.listVeteranCases.mockReturnValue(of({ items: [caseRow(C1, 1, '2026-12-20')], nextCursor: null, total: 1 }));
    api.listVeteranPosts.mockReturnValue(of({ items: [], nextCursor: null, total: 0 }));
    cabinet.getManagerInbox.mockReturnValue(of({ items: [], modules: [], total: 0, overdueTotal: 0, truncated: false }));
    const { el } = await mount(ALL, null, '/veterans');
    expect(el.querySelectorAll('[data-test="hq-compact"]').length).toBe(2);
    expect($(el, '[data-test="home-queue-veteranActions"] [data-test="hq-all"]')!.getAttribute('href')).toBe('/veterans?queue=actions');
    // «Справи до передачі» має дві плитки — не згортається
    expect($(el, '[data-test="home-queue-veteranHandover"] [data-test="hq-compact"]')).toBeNull();
  });

  it('S1: ?queue=actions — окремий список з заголовком без посилання на себе; плитка в адресі', async () => {
    api.listVeteranCases.mockReturnValue(of({ items: [caseRow(C1, 1, '2026-12-20', { overdueActions: 2 }), caseRow(C2, 2, '2026-12-30')], nextCursor: null, total: 2 }));
    const { el, stable } = await mount(ALL, null, '/veterans?queue=actions');
    expect($(el, 'ui-page-header')!.textContent).toContain('Наступні дії');
    expect(el.querySelectorAll('[data-test^="home-queue-"]').length).toBe(1);
    expect($(el, '[data-test="hq-all"]')).toBeNull();
    expect($(el, '[data-test="vet-all-queues"]')!.getAttribute('href')).toBe('/veterans');
    $(el, '[data-test="hq-tile-overdue"]')!.click();
    await stable();
    expect(TestBed.inject(Router).url).toContain('tile=overdue');
    expect(rows(el)).toEqual([C1]);
  });

  it('S1: пряме відкриття /veterans?queue=actions&tile=overdue одразу відновлює плитку', async () => {
    api.listVeteranCases.mockReturnValue(of({ items: [caseRow(C1, 1, '2026-12-20', { overdueActions: 2 }), caseRow(C2, 2, '2026-12-30')], nextCursor: null, total: 2 }));
    const { el } = await mount(ALL, null, '/veterans?queue=actions&tile=overdue');
    expect($(el, '[data-test="hq-tile-overdue"]')!.getAttribute('aria-pressed')).toBe('true');
    expect(rows(el)).toEqual([C1]);
  });
});

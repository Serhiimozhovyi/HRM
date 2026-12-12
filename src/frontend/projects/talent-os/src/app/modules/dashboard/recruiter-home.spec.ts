import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { CandidateRowDto, CandidateSearchRequest, CandidateSearchResult, RecruitingService } from 'api';
import { Subject, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { RecruiterHome, RecruiterHomeMemory, queueFilter } from './recruiter-home';

const summary: CandidateSearchResult = {
  items: [], nextCursor: null, prevCursor: null, total: 14,
  facets: [
    { field: 'stage', options: [{ value: 'screening', label: 'Скринінг', count: 5, selected: false }, { value: 'received', label: 'Отримано', count: 9, selected: false }] },
    { field: 'vacancy', options: [{ value: 'v1', label: 'Агроном', count: 7, selected: false }] },
    { field: 'overdue', options: [{ value: 'true', label: 'Прострочені', count: 3, selected: false }, { value: 'false', label: 'Ні', count: 11, selected: false }] },
  ],
};
const queue: CandidateSearchResult = {
  facets: null, nextCursor: 'next', prevCursor: null, total: null,
  items: [{ id: 'c1', number: 1, fullName: 'Тест Перший', email: null, phones: [], city: null, source: 'site', createdAt: '2026-12-01T00:00:00Z',
    activeApplications: 1, nextDueAt: '2026-12-08T00:00:00Z',
    primaryApplication: { id: 'a1', number: 1, isOverdue: true, slaDueAt: '2026-12-08T00:00:00Z', stage: 'received', stageName: 'Отримано',
      stageEnteredAt: '2026-12-05T00:00:00Z', vacancyId: 'v1', vacancyTitle: 'Агроном', version: 1, aiScore: 82 } }],
};

describe('RecruiterHome', () => {
  const search = vi.fn();

  function setup() {
    localStorage.removeItem('hrm.recruiterHome.scope');
    search.mockReset().mockImplementation(({ body }: { body: CandidateSearchRequest }) =>
      of(body.include?.includes('facets') ? summary : body.include?.includes('total') ? { ...summary, total: 4, facets: null } : queue));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['recruiting.candidate.read', 'recruiting.vacancy.read']),
      { provide: RecruitingService, useValue: { searchCandidates: search, listStages: () => of([]), getApplication: () => of(), getShortlist: () => of() } },
    ] });
    const f = TestBed.createComponent(RecruiterHome);
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('плитки: прострочено, нові, short list, усі активні — з фасетів пошуку', async () => {
    const { f, el } = setup();
    await f.whenStable();
    const n = (q: string) => el.querySelector(`[data-test="tile-${q}"] .n`)!.textContent!.trim();
    expect(n('overdue')).toBe('3');
    expect(n('received')).toBe('9');
    expect(n('shortlist')).toBe('4');
    expect(n('active')).toBe('14');
    expect(el.querySelector('[data-test="funnel"]')!.textContent).toContain('Скринінг');
    expect(el.querySelector('[data-test="vacancies"] a')!.getAttribute('href')).toBe('/recruiting/vacancies/v1');
  });

  it('F-008/3: «Розібрати» — лише в «Нових відгуках»; вихід із розбору перечитує той самий відбір і повертає фокус на «Розібрати»', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect(el.querySelector('[data-test="review-start"]')).toBeNull();
    el.querySelector<HTMLButtonElement>('[data-test="tile-received"]')!.click();
    await f.whenStable();
    el.querySelector<HTMLButtonElement>('[data-test="review-start"]')!.click();
    await f.whenStable();
    const session = el.querySelector('app-review-session');
    expect(session).not.toBeNull();
    const before = search.mock.calls.length;
    session!.querySelector<HTMLButtonElement>('[data-test="drawer-close"]')!.click();
    await f.whenStable();
    await new Promise((r) => setTimeout(r));
    expect(el.querySelector('app-review-session')).toBeNull();
    const after = search.mock.calls.slice(before).map((c) => c[0].body as CandidateSearchRequest);
    expect(after.some((b) => b.limit === 12 && JSON.stringify(b.filter) === JSON.stringify(queueFilter('received', true)))).toBe(true);
    expect(document.activeElement?.getAttribute('data-test')).toBe('review-start');
  });

  it('черга за замовчуванням — прострочені «мої», рядок відкриває швидку картку', async () => {
    const { f, el } = setup();
    await f.whenStable();
    const queueCall = search.mock.calls.map((c) => c[0].body as CandidateSearchRequest).find((b) => b.limit === 12)!;
    expect(queueCall.filter).toEqual(queueFilter('overdue', true));
    expect(queueCall.sort).toEqual({ field: 'nextDueAt', dir: 'asc' });
    const row = el.querySelector<HTMLButtonElement>('[data-test="queue-row"]')!;
    expect(row.textContent).toContain('Тест Перший');
    expect(el.querySelector('[data-test="queue-score"]')!.textContent).toContain('82');
    row.click();
    await f.whenStable();
    expect(el.querySelector('app-application-peek')).not.toBeNull();
  });

  it('перемикач «Усі» знімає фільтр рекрутера', async () => {
    const { f, el } = setup();
    await f.whenStable();
    search.mockClear();
    el.querySelector<HTMLButtonElement>('[data-test="scope-all"]')!.click();
    await f.whenStable();
    expect(search.mock.calls.every((c) => (c[0].body as CandidateSearchRequest).filter!.recruiterIds === null)).toBe(true);
  });

  const row = (n: number, aiScore: number | null = 50): CandidateRowDto => ({
    id: `c${n}`, number: n, fullName: `Кандидат ${n}`, email: null, phones: [], city: null, source: 'site', createdAt: '2026-12-01T00:00:00Z',
    activeApplications: 1, nextDueAt: null,
    primaryApplication: { id: `a${n}`, number: n, isOverdue: false, slaDueAt: null, stage: 'received', stageName: 'Отримано',
      stageEnteredAt: '2026-12-05T00:00:00Z', vacancyId: 'v1', vacancyTitle: 'Агроном', version: 1, aiScore },
  });
  const page = (from: number, to: number, nextCursor: string | null): CandidateSearchResult =>
    ({ facets: null, prevCursor: null, total: null, nextCursor, items: Array.from({ length: to - from + 1 }, (_, k) => row(from + k)) });
  const isQueue = (b: CandidateSearchRequest) => !b.include;
  const tick = () => new Promise((r) => setTimeout(r));

  /** Черга відповідає функцією від запиту; підсумки — як у базовому setup. */
  function setupQueue(answer: (b: CandidateSearchRequest) => unknown) {
    const { f, el } = setup();
    search.mockImplementation(({ body }: { body: CandidateSearchRequest }) =>
      isQueue(body) ? answer(body) : of(body.include?.includes('facets') ? summary : { ...summary, total: 4, facets: null }));
    return { f, el };
  }
  const queueCalls = () => search.mock.calls.map((c) => c[0].body as CandidateSearchRequest).filter(isQueue);
  const rowsOf = (el: HTMLElement) => [...el.querySelectorAll<HTMLElement>('[data-test="queue-row"]')];

  it('F-101: «Показати ще» — той самий фільтр і курсор, 13-й запис додається один раз, фокус на новому рядку', async () => {
    const { f, el } = setupQueue((b) => of(b.cursor ? { ...page(12, 13, null) } : page(1, 12, 'cur-1')));
    document.body.appendChild(el);
    await f.whenStable();
    expect(rowsOf(el).length).toBe(12);
    el.querySelector<HTMLButtonElement>('[data-test="queue-more"]')!.click();
    await f.whenStable();
    await tick();
    const [first, second] = queueCalls();
    expect(second.cursor).toBe('cur-1');
    expect(second.filter).toEqual(first.filter);
    expect(rowsOf(el).length).toBe(13);
    expect(rowsOf(el).filter((r) => r.textContent!.includes('Кандидат 12')).length).toBe(1);
    expect(document.activeElement).toBe(rowsOf(el)[12]);
    expect(el.querySelector('[data-test="queue-more"]')).toBeNull();
    el.remove();
  });

  it('F-101: «Наступний» на межі панелі дочитує порцію й відкриває 13-й запис', async () => {
    const { f, el } = setupQueue((b) => of(b.cursor ? page(13, 13, null) : page(1, 12, 'cur-1')));
    await f.whenStable();
    rowsOf(el)[11].click();
    await f.whenStable();
    el.querySelector<HTMLButtonElement>('ui-drawer [data-test="drawer-next"]')!.click();
    await f.whenStable();
    await tick();
    expect(queueCalls()[1].cursor).toBe('cur-1');
    expect(rowsOf(el).length).toBe(13);
    expect(el.querySelector('[data-test="queue-row"].active')!.getAttribute('data-app')).toBe('a13');
  });

  it('F-101: швидке перемикання області A → B — пізні відповіді A ігноруються; збій B — «Повторити» запитує B', async () => {
    const pending: Subject<CandidateSearchResult>[] = [];
    const { f, el } = setupQueue(() => { const s = new Subject<CandidateSearchResult>(); pending.push(s); return s; });
    await f.whenStable();
    el.querySelector<HTMLButtonElement>('[data-test="scope-all"]')!.click();
    await f.whenStable();
    const [a, b] = pending;
    b.error(new HttpErrorResponse({ status: 500 }));
    a.next(page(1, 3, null));
    await f.whenStable();
    expect(rowsOf(el).length).toBe(0);
    expect(el.querySelector('[data-test="queue-failure"]')).not.toBeNull();
    search.mockClear();
    el.querySelector<HTMLButtonElement>('[data-test="queue-retry"]')!.click();
    await f.whenStable();
    expect(queueCalls()[0].filter!.recruiterIds).toBeNull();
    pending[2].next(page(1, 2, null));
    await f.whenStable();
    expect(rowsOf(el).length).toBe(2);
  });

  it('F-101: 403 черги — «Черга кандидатів недоступна» без повтору', async () => {
    const { f, el } = setupQueue(() => throwError(() => new HttpErrorResponse({ status: 403 })));
    await f.whenStable();
    expect(el.querySelector('[data-test="queue-failure"]')!.textContent).toContain('Черга кандидатів недоступна');
    expect(el.querySelector('[data-test="queue-retry"]')).toBeNull();
  });

  it('F-101: бал 0 — «AI 0», без оцінки — «ще не оцінено»', async () => {
    const { f, el } = setupQueue(() => of({ ...page(1, 2, null), items: [row(1, 0), row(2, null)] }));
    await f.whenStable();
    const scores = [...el.querySelectorAll('[data-test="queue-score"]')].map((x) => x.textContent!.trim());
    expect(scores[0]).toBe('AI 0');
    expect(scores[1]).toBe('ще не оцінено');
  });

  it('F-101: перший день — порожня черга за замовчуванням веде до вакансій; інша черга — «У цій черзі немає кандидатів»', async () => {
    const { f, el } = setupQueue(() => of(page(1, 0, null)));
    await f.whenStable();
    expect(el.querySelector('[data-test="queue-first-day"]')).not.toBeNull();
    el.querySelector<HTMLButtonElement>('[data-test="tile-received"]')!.click();
    await f.whenStable();
    expect(el.querySelector('[data-test="queue-empty"]')!.textContent).toContain('У цій черзі немає кандидатів');
  });

  it('F-101: повернення з повної картки відновлює обсяг завантаженого й фокус; вибулий запис — найближчий рядок', async () => {
    let first = true;
    const { f, el } = setupQueue((b) => of(b.cursor ? page(13, 14, null) : first ? page(1, 12, 'cur-1') : page(1, Math.min(b.limit as number, 14), null)));
    await f.whenStable();
    el.querySelector<HTMLButtonElement>('[data-test="queue-more"]')!.click();
    await f.whenStable();
    rowsOf(el)[13].click();
    await f.whenStable();
    f.destroy();
    first = false;
    const mem = TestBed.inject(RecruiterHomeMemory);
    const saved = mem.take('mine|overdue')!;
    expect(saved).toMatchObject({ loaded: 14, focusId: 'a14', focusIndex: 13 });
    mem.put('mine|overdue', saved);

    const g = TestBed.createComponent(RecruiterHome);
    await g.whenStable();
    await tick();
    const el2 = g.nativeElement as HTMLElement;
    document.body.appendChild(el2);
    expect(queueCalls().at(-1)!.limit).toBe(14);
    expect(rowsOf(el2).length).toBe(14);

    // запис вибув: та сама пам'ять, але в черзі лише 13 рядків — фокус на найближчому
    g.destroy();
    mem.put('mine|overdue', { ...saved, focusId: 'a99' });
    search.mockImplementation(({ body }: { body: CandidateSearchRequest }) =>
      isQueue(body) ? of(page(1, 13, null)) : of(summary));
    const h = TestBed.createComponent(RecruiterHome);
    document.body.appendChild(h.nativeElement);
    await h.whenStable();
    await tick();
    const rows3 = rowsOf(h.nativeElement);
    expect(document.activeElement).toBe(rows3[12]);
    h.nativeElement.remove();
    el2.remove();
  });
});

describe('queueFilter', () => {
  it('кожна черга — свій фільтр поверх активних наймів', () => {
    expect(queueFilter('received', false)).toEqual({ hasActiveApplication: true, applicationStatuses: ['active'], recruiterIds: null, stages: ['received'] });
    expect(queueFilter('shortlist', true).shortlisted).toBe(true);
    expect(queueFilter('active', true).recruiterIds).toEqual(['me']);
  });
});

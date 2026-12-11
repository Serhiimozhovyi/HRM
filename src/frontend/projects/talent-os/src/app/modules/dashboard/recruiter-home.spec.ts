import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { CandidateSearchRequest, CandidateSearchResult, RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { RecruiterHome, queueFilter } from './recruiter-home';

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
    localStorage.removeItem('hrm.recruiterHome.mine');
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
});

describe('queueFilter', () => {
  it('кожна черга — свій фільтр поверх активних наймів', () => {
    expect(queueFilter('received', false)).toEqual({ hasActiveApplication: true, applicationStatuses: ['active'], recruiterIds: null, stages: ['received'] });
    expect(queueFilter('shortlist', true).shortlisted).toBe(true);
    expect(queueFilter('active', true).recruiterIds).toEqual(['me']);
  });
});

import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { ApplicationDto, CandidateRowDto, CandidateSearchResult, HiringCardDto, RecruitingService, StageDto } from 'api';
import { Observable, Subject, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { ReviewSession, ReviewSummary } from './review-session';
import { queueFilter } from './recruiter-home';

const stage = (code: string, sortOrder: number, isTerminal = false): StageDto =>
  ({ code, name: `Етап ${code}`, sortOrder, slaDays: 2, hasLetter: false, isTerminal, notifyManager: false });
const STAGES = [stage('received', 1), stage('screening', 2), stage('hired', 3, true), stage('rejected', 4, true)];

const row = (app: string): CandidateRowDto => ({
  id: `c-${app}`, fullName: `Кандидат ${app}`,
  primaryApplication: { id: app, vacancyTitle: 'Агроном', stageName: 'Етап received', aiScore: null, slaDueAt: null, isOverdue: false },
} as unknown as CandidateRowDto);
const page = (apps: string[], next: string | null): CandidateSearchResult =>
  ({ items: apps.map(row), nextCursor: next, prevCursor: null, total: null, facets: null } as unknown as CandidateSearchResult);

function card(id: string): HiringCardDto {
  return {
    application: { id, candidateId: `c-${id}`, vacancyId: 'v1', stage: 'received', stageName: 'Етап received', status: 'active', isOverdue: false,
      slaDueAt: null, stageEnteredAt: '2026-12-08T10:00:00Z', recruiterId: null, rejectReason: null, shortlisted: false, daysOnStage: 1, version: 1 },
    candidate: { id: `c-${id}`, fullName: `Кандидат ${id}`, email: null, phones: [], city: null },
    comments: [], decision: null, decisions: [], questionnaire: null, recruiterName: null, requirements: {} as never, scorecards: [], securityConclusion: null,
    stages: [], vacancy: { id: 'v1', title: 'Агроном', departmentName: 'Полтава', closedAt: null, hired: 0, openings: 1, openedAt: '2026-12-01', status: 'open' },
  } as unknown as HiringCardDto;
}

describe('ReviewSession (F-008)', () => {
  const search = vi.fn(); const getApplication = vi.fn(); const move = vi.fn();

  function setup(pages: Record<string, CandidateSearchResult>) {
    search.mockReset().mockImplementation(({ body }) => of(pages[body.cursor ?? 'first']));
    getApplication.mockReset().mockImplementation(({ id }) => of(card(id)));
    move.mockReset();
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['recruiting.application.move']),
      { provide: RecruitingService, useValue: {
        searchCandidates: search, getApplication, moveApplication: move,
        getShortlist: () => throwError(() => new HttpErrorResponse({ status: 404 })),
        previewLetter: () => of({ hasTemplate: false, candidateHasEmail: false }),
      } },
    ] });
    const f = TestBed.createComponent(ReviewSession);
    f.componentRef.setInput('filter', queueFilter('received', true));
    f.componentRef.setInput('stages', STAGES);
    const el = f.nativeElement as HTMLElement;
    return { f, el };
  }
  const click = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel)!.click();
  const currentName = (el: HTMLElement) => el.querySelector('h2')!.textContent!.trim();
  const moved = (id: string, stageCode: string) => of({ id, stage: stageCode, letter: null } as unknown as ApplicationDto);

  async function advance(f: { whenStable(): Promise<unknown> }, el: HTMLElement, id: string) {
    move.mockReturnValueOnce(moved(id, 'screening'));
    click(el, '[data-test="review-next"]');
    await f.whenStable();
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
  }
  async function reject(f: { whenStable(): Promise<unknown> }, el: HTMLElement, id: string) {
    move.mockReturnValueOnce(moved(id, 'rejected'));
    click(el, '[data-test="review-reject"]');
    await f.whenStable();
    const t = el.querySelector<HTMLTextAreaElement>('[data-test="reject-reason"]')!;
    t.value = 'Не підійшов досвід';
    t.dispatchEvent(new Event('input'));
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
  }

  it('F-008/1: після рішення відкривається наступний найм того самого відбору, з наступної сторінки за курсором; оброблений більше не з’являється', async () => {
    // a1 повертається і на другій сторінці (наприклад, пропущений лишився у відборі) — у сесії його вже немає
    const { f, el } = setup({ first: page(['a1', 'a2'], 'p2'), p2: page(['a1', 'a3'], null) });
    await f.whenStable();
    expect(search.mock.calls[0][0].body.filter).toEqual(queueFilter('received', true));
    expect(currentName(el)).toContain('Кандидат a1');
    await advance(f, el, 'a1');
    expect(currentName(el)).toContain('Кандидат a2');
    click(el, '[data-test="review-skip"]');
    await f.whenStable();
    expect(search).toHaveBeenCalledTimes(2);
    expect(search.mock.calls[1][0].body.cursor).toBe('p2');
    expect(search.mock.calls[1][0].body.filter).toEqual(queueFilter('received', true));
    expect(currentName(el)).toContain('Кандидат a3');
    expect(getApplication.mock.calls.map((c) => c[0].id)).toEqual(['a1', 'a2', 'a3']);
  });

  it('F-008/2: запит у дорозі — повторний клік не шле дубль; збій лишає запис і введене, лічильник не змінюється; пропуск без мутації', async () => {
    const { f, el } = setup({ first: page(['a1', 'a2'], null) });
    await f.whenStable();
    const pending = new Subject<ApplicationDto>();
    move.mockReturnValueOnce(pending as Observable<ApplicationDto>);
    click(el, '[data-test="review-reject"]');
    await f.whenStable();
    const t = el.querySelector<HTMLTextAreaElement>('[data-test="reject-reason"]')!;
    t.value = 'Не підійшов досвід';
    t.dispatchEvent(new Event('input'));
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
    expect(move).toHaveBeenCalledTimes(1);
    pending.error(new HttpErrorResponse({ status: 500 }));
    await f.whenStable();
    expect(currentName(el)).toContain('Кандидат a1');
    expect(el.querySelector<HTMLTextAreaElement>('[data-test="reject-reason"]')!.value).toBe('Не підійшов досвід');
    expect(el.querySelector('app-move-dialog')).not.toBeNull();
    expect(currentName(el)).not.toContain('Кандидат a2');
    // закрили діалог і пропустили — мутацій більше немає
    el.querySelector<HTMLElement>('app-move-dialog')!.querySelector<HTMLElement>('button[variant="ghost"]')!.click();
    await f.whenStable();
    click(el, '[data-test="review-skip"]');
    await f.whenStable();
    expect(move).toHaveBeenCalledTimes(1);
    expect(currentName(el)).toContain('Кандидат a2');
  });

  it('F-008/3: просування, відмова й пропуск — підсумок 1/1/1; вихід віддає підсумок', async () => {
    const { f, el } = setup({ first: page(['a1', 'a2'], 'p2'), p2: page(['a3'], null) });
    let summary: ReviewSummary | null = null;
    f.componentInstance.exited.subscribe((s) => (summary = s));
    await f.whenStable();
    await advance(f, el, 'a1');
    await reject(f, el, 'a2');
    click(el, '[data-test="review-skip"]');
    await f.whenStable();
    expect(el.querySelector('[data-test="review-summary"]')).not.toBeNull();
    expect(el.querySelector('[data-test="sum-advanced"]')!.textContent).toBe('1');
    expect(el.querySelector('[data-test="sum-rejected"]')!.textContent).toBe('1');
    expect(el.querySelector('[data-test="sum-skipped"]')!.textContent).toBe('1');
    click(el, '[data-test="review-exit"]');
    expect(summary).toEqual({ advanced: 1, rejected: 1, skipped: 1 });
  });
});

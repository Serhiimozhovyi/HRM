import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HiringCardDto, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { HiringCard } from './hiring-card';

function card(psychConclusion: unknown): HiringCardDto {
  return {
    application: { id: 'a1', candidateId: 'c1', vacancyId: 'v1', stage: 'psych_check', stageName: 'Перевірка психолога', status: 'active', isOverdue: false,
      slaDueAt: null, stageEnteredAt: '2026-12-08T10:00:00Z', recruiterId: null, rejectReason: null, shortlisted: false, daysOnStage: 1, version: 1 },
    candidate: { id: 'c1', fullName: 'Кандидат PD-0042', email: null, phones: [], city: null },
    comments: [], decision: null, decisions: [], questionnaire: null, recruiterName: null, requirements: {}, scorecards: [], securityConclusion: null,
    stages: [], vacancy: { id: 'v1', title: 'Вакансія', departmentName: 'Підрозділ', closedAt: null, hired: 0, openings: 1, openedAt: '2026-12-01', status: 'open' },
    psychConclusion,
  } as unknown as HiringCardDto;
}

function render(pc: unknown, perms: string[], move = vi.fn()) {
  const getApplication = vi.fn(() => of(card(pc)));
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
    { provide: RecruitingService, useValue: {
      getApplication, moveApplication: move, listStages: () => of([{ code: 'offer', name: 'Пропозиція', sortOrder: 5, slaDays: 2, hasLetter: false, isTerminal: false }]),
      getInterviewQuestions: () => of({ set: null }), previewLetter: () => of(null),
    } }] });
  const f = TestBed.createComponent(HiringCard);
  f.componentRef.setInput('id', 'a1');
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, getApplication };
}

describe('HiringCard — висновок психолога (J-7)', () => {
  it('HRBP/СБ/кадровик: сервер не віддав psychConclusion — немає ні назви блоку, ні станів', () => {
    const { el } = render(null, ['recruiting.application.read']);
    expect(el.querySelector('[data-test="psych-block"]')).toBeNull();
    expect(el.textContent).not.toContain('Висновок психолога');
  });

  it('з доступом блок показано', () => {
    const { el } = render({ state: 'none', items: [] }, ['recruiting.psych-conclusion.read']);
    expect(el.querySelector('[data-test="psych-block"]')?.textContent).toContain('Висновок психолога');
  });

  it('вкладки: без прав на перевірки й офер їх немає; перемикання не губить введений коментар', () => {
    const { f, el } = render(null, ['recruiting.scorecard.write']);
    expect([...el.querySelectorAll('[role=tab]')].map((t) => t.getAttribute('data-test'))).toEqual(['tab-overview', 'tab-scores']);
    const text = el.querySelector<HTMLTextAreaElement>('[data-test="comment-text"]')!;
    text.value = 'чернетка';
    text.dispatchEvent(new Event('input'));
    for (const t of ['tab-scores', 'tab-overview']) { el.querySelector<HTMLElement>(`[data-test=${t}]`)!.click(); f.detectChanges(); }
    expect(el.querySelector<HTMLTextAreaElement>('[data-test="comment-text"]')!.value).toBe('чернетка');
  });

  it('перехід: 422 psych_responsibility_required — діалог лишається з поясненням, карта перечитується', () => {
    const err = new HttpErrorResponse({ status: 422, error: { code: 'psych_responsibility_required' } });
    const { f, el, getApplication } = render({ state: 'final', items: [] }, ['recruiting.application.move', 'recruiting.psych-conclusion.read'],
      vi.fn(() => throwError(() => err)));
    (el.querySelector('[data-test="move"]') as HTMLElement).click(); f.detectChanges();
    (el.querySelector('[data-test="move-confirm"]') as HTMLElement).click(); f.detectChanges();
    expect(el.querySelector('[data-test="move-psych-error"]')?.textContent).toContain('Потрібно прийняти відповідальність');
    expect(el.querySelector('[data-test="move-confirm"]')?.getAttribute('aria-describedby')).toBe('move-psych-error');
    expect(getApplication).toHaveBeenCalledTimes(2);
    // Редакція не змінювалась: хибного «Є нова редакція» немає.
    expect(el.querySelector('[data-test="psych-changed"]')).toBeNull();
  });

  it('перехід: 403 і 503 — нейтральні пояснення', () => {
    for (const [status, text] of [[403, 'Перехід недоступний'], [503, 'Не вдалося перевірити умови переходу']] as const) {
      TestBed.resetTestingModule();
      const { f, el } = render({ state: 'final', items: [] }, ['recruiting.application.move'], vi.fn(() => throwError(() => new HttpErrorResponse({ status }))));
      (el.querySelector('[data-test="move"]') as HTMLElement).click(); f.detectChanges();
      (el.querySelector('[data-test="move-confirm"]') as HTMLElement).click(); f.detectChanges();
      expect(el.querySelector('[data-test="move-psych-error"]')?.textContent).toContain(text);
    }
  });
});

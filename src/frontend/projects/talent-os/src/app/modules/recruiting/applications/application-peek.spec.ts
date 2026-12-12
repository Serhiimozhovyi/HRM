import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { ApplicationDto, HiringCardDto, RecruitingService, ShortlistDto, StageDto } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ApplicationPeek } from './application-peek';
import { scoreTone, scoreView } from '../ai-score';

const stage = (code: string, sortOrder: number, isTerminal = false): StageDto =>
  ({ code, name: `Етап ${code}`, sortOrder, slaDays: 2, hasLetter: false, isTerminal, notifyManager: false });
const STAGES = [stage('received', 1), stage('screening', 2), stage('hired', 3, true), { ...stage('rejected', 4, true), hasLetter: true }];

function cardFx(over: Partial<HiringCardDto['application']> = {}): HiringCardDto {
  return {
    application: { id: 'a1', candidateId: 'c1', vacancyId: 'v1', stage: 'received', stageName: 'Етап received', status: 'active', isOverdue: false,
      slaDueAt: null, stageEnteredAt: '2026-12-08T10:00:00Z', recruiterId: null, rejectReason: null, shortlisted: false, daysOnStage: 2, ...over },
    candidate: { id: 'c1', fullName: 'Тест Кандидат', email: 'test@example.com', phones: ['+380000000001'], city: 'Полтава' },
    comments: [{ id: 'm1', authorId: null, authorName: 'Рекрутер Тест', createdAt: '2026-12-09T10:00:00Z', text: 'Висновок AI: варто запросити' }],
    decision: null, decisions: [], questionnaire: null, recruiterName: 'Рекрутер Тест', requirements: {} as never, scorecards: [], securityConclusion: null,
    stages: [{ id: 't1', at: '2026-12-08T10:00:00Z', byId: null, byName: 'Система', comment: null, fromStage: null, letterSent: false, toStage: 'received', toStageName: 'Етап received' }],
    vacancy: { id: 'v1', title: 'Агроном', departmentName: 'Полтава', closedAt: null, hired: 0, openings: 1, openedAt: '2026-12-01', status: 'open' },
  };
}

const shortlist: ShortlistDto = {
  task: { taskId: 't1', status: 'completed', errorCode: null, finishedAt: '2026-12-09T10:00:00Z', model: 'test' },
  criteria: [],
  ranking: [{ applicationId: 'a1', candidateId: 'c1', candidateName: 'Тест Кандидат', stage: 'received', score: 78, fit: 'strong',
    strengths: ['Досвід у польових роботах'], gaps: ['Немає водійських прав'], explanation: 'Підходить за досвідом', decision: null, shortlisted: false }],
};

describe('ApplicationPeek', () => {
  const getApplication = vi.fn(); const getShortlist = vi.fn(); const setShortlist = vi.fn();
  const moveApplication = vi.fn(); const previewLetter = vi.fn();
  const getInterviewQuestions = vi.fn(() => of({ set: null, task: { taskId: null, status: null, errorCode: null, finishedAt: null, model: null }, suggestion: null }));

  function setup(opts: { perms?: string[]; rank?: 'own' | null; fail?: boolean; status?: string } = {}) {
    getApplication.mockReset().mockReturnValue(opts.fail ? throwError(() => new Error('x')) : of(cardFx({ status: opts.status ?? 'active' })));
    getShortlist.mockReset().mockReturnValue(of(shortlist));
    setShortlist.mockReset().mockReturnValue(of({}));
    moveApplication.mockReset();
    previewLetter.mockReset().mockReturnValue(of({ stage: 'rejected', stageName: 'Відмова', hasTemplate: true, candidateHasEmail: true, subject: 'Тема', body: 'Текст відмови' }));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(opts.perms ?? ['recruiting.application.move', 'recruiting.shortlist.write']),
      { provide: RecruitingService, useValue: { getApplication, getShortlist, setApplicationShortlist: setShortlist, moveApplication, previewLetter, getInterviewQuestions } },
    ] });
    const f = TestBed.createComponent(ApplicationPeek);
    f.componentRef.setInput('applicationId', 'a1');
    f.componentRef.setInput('stages', STAGES);
    if (opts.rank === null) f.componentRef.setInput('rank', null);
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('показує етап, висновок AI з балом, контакти й посилання на повну картку', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect(el.querySelector('h2')!.textContent).toContain('Тест Кандидат');
    expect(el.querySelector('[data-test="peek-stage"]')!.textContent).toContain('Етап received');
    expect(el.querySelector('[data-test="peek-score"]')!.textContent).toContain('78');
    expect(el.querySelector('[data-test="peek-explanation"]')!.textContent).toContain('Підходить за досвідом');
    expect(el.querySelector('[data-test="peek-ai"]')!.textContent).toContain('Немає водійських прав');
    expect(el.querySelector('[data-test="peek-comments"]')!.textContent).toContain('Висновок AI');
    expect(el.querySelector<HTMLAnchorElement>('[data-test="peek-full"]')!.getAttribute('href')).toBe('/recruiting/applications/a1');
    expect(getShortlist).toHaveBeenCalledWith({ id: 'v1' }, expect.anything());
  });

  it('без рейтингу підказує запустити AI short list; рейтинг від сторінки не перечитується', async () => {
    const { f, el } = setup({ rank: null });
    await f.whenStable();
    expect(getShortlist).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="peek-no-ai"]')).not.toBeNull();
    expect(el.querySelector('[data-test="peek-run-ai"]')!.getAttribute('href')).toBe('/recruiting/vacancies/v1?tab=shortlist');
  });

  it('дії: «Далі» на наступний етап і short list; без прав — без кнопок', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect(el.querySelector('[data-test="peek-next"]')!.textContent).toContain('Етап screening');
    let changed = 0;
    f.componentInstance.changed.subscribe(() => changed++);
    el.querySelector<HTMLButtonElement>('[data-test="peek-shortlist"]')!.click();
    expect(setShortlist).toHaveBeenCalledWith({ id: 'a1', body: { shortlisted: true } });
    expect(changed).toBe(1);
    TestBed.resetTestingModule();
    const r = setup({ perms: [] });
    await r.f.whenStable();
    expect(r.el.querySelector('[data-test="peek-next"]')).toBeNull();
    expect(r.el.querySelector('[data-test="peek-shortlist"]')).toBeNull();
  });

  it('закритий найм — без дій; помилка завантаження — повтор', async () => {
    const { f, el } = setup({ status: 'hired' });
    await f.whenStable();
    expect(el.querySelector('[data-test="peek-next"]')).toBeNull();
    TestBed.resetTestingModule();
    const r = setup({ fail: true });
    await r.f.whenStable();
    expect(r.el.querySelector('[data-test="peek-error"]')).not.toBeNull();
  });

  const click = (el: HTMLElement, sel: string) => el.querySelector<HTMLElement>(sel)!.click();
  async function openReject(f: ReturnType<typeof setup>['f'], el: HTMLElement, reason: string | null) {
    click(el, '[data-test="peek-reject"]');
    await f.whenStable();
    if (reason !== null) {
      const t = el.querySelector<HTMLTextAreaElement>('[data-test="reject-reason"]')!;
      t.value = reason;
      t.dispatchEvent(new Event('input'));
    }
  }

  it('F-012: «Питання до інтерв’ю» розгортаються в панелі й читають набір саме цього найму', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect(el.querySelector('app-interview-questions')).toBeNull();
    const toggle = el.querySelector<HTMLButtonElement>('[data-test="peek-questions-toggle"]')!;
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    toggle.click();
    await f.whenStable();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('app-interview-questions')).not.toBeNull();
    expect(getInterviewQuestions).toHaveBeenCalledWith({ id: 'v1', applicationId: 'a1' }, expect.anything());
  });

  it('F-009: «Відмова» відкриває діалог відмови з причиною, листом і переглядом; без причини запитів нуль', async () => {
    const { f, el } = setup();
    await f.whenStable();
    await openReject(f, el, null);
    expect(el.querySelector<HTMLSelectElement>('select')!.value).toBe('rejected');
    expect(el.querySelector('[data-test="reject-reason"]')).not.toBeNull();
    expect(el.querySelector('[data-test="send-letter"]')).not.toBeNull();
    expect(el.querySelector('[data-test="letter-preview"]')!.textContent).toContain('Текст відмови');
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
    expect(moveApplication).not.toHaveBeenCalled();
  });

  it('F-009: після успіху черга оновлюється, а лист названо «Лист поставлено в чергу»', async () => {
    const { f, el } = setup();
    await f.whenStable();
    const toasts = TestBed.inject(UiToastService);
    let changed = 0;
    f.componentInstance.changed.subscribe(() => changed++);
    moveApplication.mockReturnValue(of({ id: 'a1', letter: { requested: true, status: 'queued' } } as unknown as ApplicationDto));
    await openReject(f, el, 'Не підійшов досвід');
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
    expect(moveApplication).toHaveBeenCalledTimes(1);
    expect(moveApplication.mock.calls[0][0].body).toMatchObject({ stage: 'rejected', rejectReason: 'Не підійшов досвід', sendLetter: true });
    expect(changed).toBe(1);
    expect(toasts.toasts().map((t) => t.title)).toContain('Лист поставлено в чергу');
    expect(el.querySelector('[data-test="reject-reason"]')).toBeNull();
  });

  it('F-009: конфлікт версії — введене збережено, етап не змінено, стан перечитано', async () => {
    const { f, el } = setup();
    await f.whenStable();
    let changed = 0;
    f.componentInstance.changed.subscribe(() => changed++);
    moveApplication.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'application_version_conflict' } })));
    await openReject(f, el, 'Не підійшов досвід');
    click(el, '[data-test="move-confirm"]');
    await f.whenStable();
    expect(getApplication).toHaveBeenCalledTimes(2);
    expect(changed).toBe(0);
    expect(el.querySelector<HTMLTextAreaElement>('[data-test="reject-reason"]')!.value).toBe('Не підійшов досвід');
    expect(el.querySelector('[data-test="peek-stage"]')!.textContent).toContain('Етап received');
  });

  it('F-101: збій джерела оцінки — «оцінка недоступна»; рейтингу немає (404) — «ще не оцінено»', async () => {
    const { f, el } = setup();
    getShortlist.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 500 })));
    f.componentInstance.load();
    await f.whenStable();
    expect(el.querySelector('[data-test="peek-ai-error"]')!.textContent).toContain('оцінка недоступна');
    getShortlist.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    f.componentInstance.load();
    await f.whenStable();
    expect(el.querySelector('[data-test="peek-ai-error"]')).toBeNull();
    expect(el.querySelector('[data-test="peek-no-ai"]')).not.toBeNull();
  });

  it('403/404 картки — «Запис недоступний» без повтору', async () => {
    const { f, el } = setup();
    getApplication.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 404 })));
    f.componentInstance.load();
    await f.whenStable();
    expect(el.querySelector('[data-test="peek-unavailable"]')!.textContent).toContain('Запис недоступний');
    expect(el.querySelector('[data-test="peek-retry"]')).toBeNull();
  });
});

describe('scoreTone', () => {
  it('пороги 70 і 50', () => {
    expect(scoreTone(85)).toBe('ok');
    expect(scoreTone(70)).toBe('ok');
    expect(scoreTone(55)).toBe('warn');
    expect(scoreTone(10)).toBe('bad');
    expect(scoreTone(null)).toBe('neutral');
  });

  it('scoreView: 0 — бал, порожньо — «ще не оцінено», збій джерела — «оцінка недоступна»', () => {
    expect(scoreView(0)).toEqual({ kind: 'score', score: 0 });
    expect(scoreView('0')).toEqual({ kind: 'score', score: 0 });
    expect(scoreView(null)).toEqual({ kind: 'none' });
    expect(scoreView(undefined, true)).toEqual({ kind: 'error' });
    expect(scoreView(42, true)).toEqual({ kind: 'score', score: 42 });
  });
});

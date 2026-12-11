import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HiringCardDto, RecruitingService, ShortlistDto, StageDto } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ApplicationPeek } from './application-peek';
import { scoreTone } from '../ai-score';

const stage = (code: string, sortOrder: number, isTerminal = false): StageDto =>
  ({ code, name: `Етап ${code}`, sortOrder, slaDays: 2, hasLetter: false, isTerminal, notifyManager: false });
const STAGES = [stage('received', 1), stage('screening', 2), stage('hired', 3, true), stage('rejected', 4, true)];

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

  function setup(opts: { perms?: string[]; rank?: 'own' | null; fail?: boolean; status?: string } = {}) {
    getApplication.mockReset().mockReturnValue(opts.fail ? throwError(() => new Error('x')) : of(cardFx({ status: opts.status ?? 'active' })));
    getShortlist.mockReset().mockReturnValue(of(shortlist));
    setShortlist.mockReset().mockReturnValue(of({}));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(opts.perms ?? ['recruiting.application.move', 'recruiting.shortlist.write']),
      { provide: RecruitingService, useValue: { getApplication, getShortlist, setApplicationShortlist: setShortlist, previewMove: vi.fn() } },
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
});

describe('scoreTone', () => {
  it('пороги 70 і 50', () => {
    expect(scoreTone(85)).toBe('ok');
    expect(scoreTone(70)).toBe('ok');
    expect(scoreTone(55)).toBe('warn');
    expect(scoreTone(10)).toBe('bad');
    expect(scoreTone(null)).toBe('neutral');
  });
});

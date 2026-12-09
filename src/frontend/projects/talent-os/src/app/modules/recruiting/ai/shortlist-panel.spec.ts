import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AiTasksService, RecruitingService, ShortlistDto, StageDto } from 'api';
import { Subject, of } from 'rxjs';
import { AiAvailability } from '../../../core/ai/ai-availability.service';
import { AiTaskEvent, RealtimeService } from '../../../core/realtime/realtime.service';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ShortlistPanel } from './shortlist-panel';

const stage = (code: string, isTerminal = false): StageDto => ({ code, name: `Етап ${code}`, sortOrder: 1, slaDays: 2, hasLetter: false, isTerminal, notifyManager: false });
const done: ShortlistDto = {
  task: { taskId: 't1', status: 'completed', errorCode: null, finishedAt: '2026-12-09T10:00:00Z', model: 'claude-test' },
  criteria: ['Досвід у галузі'],
  ranking: [
    { applicationId: 'a1', candidateId: 'c1', candidateName: 'Тест Перший', stage: 'screening', score: 91, fit: 'strong', strengths: ['Досвід'], gaps: [], explanation: 'Добре підходить', decision: null, shortlisted: false },
    { applicationId: 'a2', candidateId: 'c2', candidateName: 'Тест Другий', stage: 'screening', score: 40, fit: 'weak', strengths: [], gaps: ['Мало досвіду'], explanation: 'Слабко', decision: null, shortlisted: false },
  ],
};

describe('ShortlistPanel', () => {
  const get = vi.fn(); const start = vi.fn(); const decide = vi.fn(); const refresh = vi.fn();
  const events$ = new Subject<AiTaskEvent>();

  function setup(opts: { perms?: string[]; available?: boolean; data?: ShortlistDto } = {}) {
    const perms = opts.perms ?? ['recruiting.ai.request', 'recruiting.shortlist.write', 'ai.task.view'];
    get.mockReset().mockReturnValue(of(opts.data ?? done));
    start.mockReset().mockReturnValue(of({ taskId: 't2', status: 'queued', created: true }));
    decide.mockReset().mockImplementation(() => of({ ...done, ranking: [{ ...done.ranking[0], shortlisted: true, decision: 'accepted' }, done.ranking[1]] }));
    refresh.mockReset();
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
      { provide: RecruitingService, useValue: { getShortlist: get, startShortlist: start, decideShortlist: decide } },
      { provide: AiTasksService, useValue: { cancelAiTask: vi.fn() } },
      { provide: AiAvailability, useValue: { isAvailable: () => opts.available ?? true, status: () => (opts.available === false ? 'disabled' : 'available'), refresh } },
      { provide: RealtimeService, useValue: { aiTaskUpdated$: events$, reconnected$: new Subject(), connected: () => true } },
    ] });
    const f = TestBed.createComponent(ShortlistPanel);
    f.componentRef.setInput('vacancyId', 'v1');
    f.componentRef.setInput('stages', [stage('screening'), stage('offer'), stage('hired', true)]);
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('рейтинг: бал, відповідність, сильні сторони, прогалини й пояснення звичайним текстом', async () => {
    const { f, el } = setup();
    await f.whenStable();
    const items = el.querySelectorAll('[data-test="rank"]');
    expect(items.length).toBe(2);
    expect(items[0].querySelector('[data-test="score"]')!.textContent).toBe('91');
    expect(items[0].textContent).toContain('Сильна відповідність');
    expect(items[1].textContent).toContain('Мало досвіду');
    expect(items[0].querySelector('[data-test="explanation"]')!.textContent).toBe('Добре підходить');
  });

  it('жодної кнопки відхилення кандидата чи переміщення; лише «До short list» і «Не погоджуюсь»', async () => {
    const { f, el } = setup();
    await f.whenStable();
    const labels = [...el.querySelectorAll('button')].map((b) => b.textContent!.trim());
    expect(labels.some((l) => /відхилити кандидата|на етап|далі/i.test(l))).toBe(false);
    expect(el.querySelector('[data-test="to-shortlist"]')).not.toBeNull();
    expect(el.querySelector('[data-test="disagree"]')).not.toBeNull();
  });

  it('«До short list» шле рішення accepted по заявці й повідомляє дошку', async () => {
    const { f, el } = setup();
    const changed = vi.fn();
    f.componentInstance.changed.subscribe(changed);
    await f.whenStable();
    (el.querySelector('[data-test="rank"] [data-test="to-shortlist"]') as HTMLButtonElement).click();
    expect(decide).toHaveBeenCalledWith({ id: 'v1', taskId: 't1', body: { items: [{ applicationId: 'a1', decision: 'accepted' }] } });
    expect(changed).toHaveBeenCalled();
    await f.whenStable();
    expect(el.querySelector('[data-test="rank"]')!.textContent).toContain('У short list');
  });

  it('«Не погоджуюсь» лише фіксує рішення rejected', async () => {
    const { f, el } = setup();
    await f.whenStable();
    (el.querySelectorAll('[data-test="disagree"]')[1] as HTMLButtonElement).click();
    expect(decide.mock.calls[0][0].body.items).toEqual([{ applicationId: 'a2', decision: 'rejected' }]);
  });

  it('запуск: усі активні етапи, без завершальних; кнопка є лише за дозволом і доступністю', async () => {
    const { f, el } = setup({ data: { task: { taskId: null, status: null, errorCode: null, finishedAt: null, model: null }, criteria: [], ranking: [] } });
    await f.whenStable();
    expect(el.querySelector('[data-test="stage-hired"]')).toBeNull();
    (el.querySelector('[data-test="start-shortlist"]') as HTMLButtonElement).click();
    expect(start).toHaveBeenCalledWith({ id: 'v1', body: { stages: ['screening', 'offer'] } });
  });

  it('тип вимкнено або немає дозволу — кнопки запуску немає; ручні дії дошки не залежать від панелі', async () => {
    const a = setup({ available: false });
    await a.f.whenStable();
    expect(a.el.querySelector('[data-test="start-shortlist"]')).toBeNull();
    TestBed.resetTestingModule();
    const b = setup({ perms: ['recruiting.candidate.read'] });
    await b.f.whenStable();
    expect(b.el.querySelector('[data-test="start-shortlist"]')).toBeNull();
    expect(b.el.querySelector('[data-test="to-shortlist"]')).toBeNull();
  });

  it('помилка запуску (404/409) оновлює доступність', async () => {
    const { f, el } = setup({ data: { task: { taskId: null, status: null, errorCode: null, finishedAt: null, model: null }, criteria: [], ranking: [] } });
    start.mockReturnValue(new Subject().asObservable());
    start.mockImplementation(() => ({ subscribe: (o: { error: () => void }) => o.error() }));
    await f.whenStable();
    (el.querySelector('[data-test="start-shortlist"]') as HTMLButtonElement).click();
    expect(refresh).toHaveBeenCalled();
  });

  it('SignalR: подія задачі цієї вакансії перечитує стан', async () => {
    const { f } = setup();
    await f.whenStable();
    get.mockClear();
    events$.next({ taskId: 't1', type: 'recruiting.shortlist', status: 'completed', subjectType: 'vacancy', subjectId: 'v1' });
    expect(get).toHaveBeenCalledTimes(1);
  });
});

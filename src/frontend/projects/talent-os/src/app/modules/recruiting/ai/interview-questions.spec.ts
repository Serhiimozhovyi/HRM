import { TestBed } from '@angular/core/testing';
import { InterviewQuestionsDto, RecruitingService } from 'api';
import { Subject, of } from 'rxjs';
import { AiAvailability } from '../../../core/ai/ai-availability.service';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { InterviewQuestions } from './interview-questions';

const none = { taskId: null, status: null, errorCode: null, finishedAt: null, model: null };
const sugg = { questions: [
  { competency: 'Облік', question: 'Розкажіть про закриття періоду', type: 'behavioral', listenFor: 'Етапи' },
  { competency: 'Excel', question: 'Як працює VLOOKUP?', type: 'technical', listenFor: '' },
], criteria: [{ key: 'accounting', name: 'Облік', description: 'Знання обліку' }] };
const withSuggestion: InterviewQuestionsDto = { set: null, task: { ...none, taskId: 't1', status: 'completed', model: 'claude-test', finishedAt: '2026-12-09T10:00:00Z' }, suggestion: sugg };

describe('InterviewQuestions', () => {
  const get = vi.fn(); const put = vi.fn(); const start = vi.fn();
  function setup(data: InterviewQuestionsDto, opts: { perms?: string[]; available?: boolean; application?: string } = {}) {
    get.mockReset().mockReturnValue(of(data));
    put.mockReset().mockImplementation(({ body }) => of({ vacancyId: 'v1', applicationId: null, questions: body.questions, criteria: body.criteria, source: 'ai_edited', aiTaskId: null, model: null, updatedAt: '2026-12-09T10:00:00Z' }));
    start.mockReset().mockReturnValue(of({ taskId: 't2', status: 'queued', created: true }));
    TestBed.configureTestingModule({ providers: [
      provideTestI18n(), provideFakeAuth(opts.perms ?? ['recruiting.interview-questions.write', 'recruiting.ai.request']),
      { provide: RecruitingService, useValue: { getInterviewQuestions: get, putInterviewQuestions: put, startInterviewQuestions: start } },
      { provide: AiAvailability, useValue: { isAvailable: () => opts.available ?? true, status: () => (opts.available === false ? 'disabled' : 'available'), refresh: vi.fn() } },
      { provide: RealtimeService, useValue: { aiTaskUpdated$: new Subject(), reconnected$: new Subject(), connected: () => true } },
    ] });
    const f = TestBed.createComponent(InterviewQuestions);
    f.componentRef.setInput('vacancyId', 'v1');
    if (opts.application) f.componentRef.setInput('applicationId', opts.application);
    return { f, el: f.nativeElement as HTMLElement };
  }
  const click = (e: Element | null | undefined) => (e as HTMLButtonElement).click();

  it('ручний набір без AI: додати питання й критерій та зберегти', async () => {
    const { f, el } = setup({ set: null, task: none, suggestion: null }, { available: false });
    await f.whenStable();
    expect(el.querySelector('[data-test="generate-questions"]')).toBeNull();
    expect(el.querySelector('[data-test="q-empty"]')).not.toBeNull();
    click(el.querySelector('[data-test="q-add"]'));
    click(el.querySelector('[data-test="c-add"]'));
    await f.whenStable();
    const set = (sel: string, v: string) => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event('input')); };
    set('[data-test="q-competency"]', 'Комунікація');
    set('[data-test="q-text"]', 'Опишіть складну розмову');
    set('[data-test="c-key"]', 'communication');
    set('[data-test="c-name"]', 'Комунікація');
    await f.whenStable();
    click(el.querySelector('[data-test="q-save"]'));
    const body = put.mock.calls[0][0].body;
    expect(put.mock.calls[0][0].id).toBe('v1');
    expect(body.questions).toEqual([{ competency: 'Комунікація', question: 'Опишіть складну розмову', type: 'behavioral', listenFor: '' }]);
    expect(body.criteria).toEqual([{ key: 'communication', name: 'Комунікація', description: '' }]);
    expect(body.aiTaskId).toBeNull();
    expect(body.decisions).toBeNull();
  });

  it('пропозиція AI: прийняти / виправити / відхилити по питаннях; рішення йдуть у збереження з aiTaskId', async () => {
    const { f, el } = setup(withSuggestion);
    const saved = vi.fn();
    f.componentInstance.saved.subscribe(saved);
    await f.whenStable();
    const items = el.querySelectorAll('[data-test="s-question"]');
    click(items[0].querySelector('[data-test="s-accept"]'));
    click(items[1].querySelector('[data-test="s-reject"]'));
    click(el.querySelector('[data-test="s-criterion"] [data-test="s-edit"]'));
    await f.whenStable();
    // питання 1 прийнято, потім змінено вручну → «edited»
    const text = el.querySelector('[data-test="question"] [data-test="q-text"]') as HTMLTextAreaElement;
    text.value = 'Розкажіть про закриття місяця';
    text.dispatchEvent(new Event('input'));
    click(el.querySelector('[data-test="q-save"]'));
    const body = put.mock.calls[0][0].body;
    expect(body.aiTaskId).toBe('t1');
    expect(body.questions.length).toBe(1);
    expect(body.criteria.length).toBe(1);
    expect(body.decisions).toEqual(expect.arrayContaining([
      { kind: 'question', key: 'q1', decision: 'edited' },
      { kind: 'question', key: 'q2', decision: 'rejected' },
      { kind: 'criterion', key: 'accounting', decision: 'edited' },
    ]));
    expect(saved).toHaveBeenCalled();
  });

  it('прийняте без змін лишається accepted', async () => {
    const { f, el } = setup(withSuggestion);
    await f.whenStable();
    click(el.querySelectorAll('[data-test="s-question"]')[0].querySelector('[data-test="s-accept"]'));
    click(el.querySelector('[data-test="q-save"]'));
    expect(put.mock.calls[0][0].body.decisions).toEqual([{ kind: 'question', key: 'q1', decision: 'accepted' }]);
  });

  it('запуск для заявки передає applicationId; кнопки немає без дозволу', async () => {
    const a = setup({ set: null, task: none, suggestion: null }, { application: 'app1' });
    await a.f.whenStable();
    click(a.el.querySelector('[data-test="generate-questions"]'));
    expect(start).toHaveBeenCalledWith({ id: 'v1', body: { applicationId: 'app1' } });
    expect(get).toHaveBeenCalledWith({ id: 'v1', applicationId: 'app1' });
    TestBed.resetTestingModule();
    const b = setup({ set: null, task: none, suggestion: null }, { perms: ['recruiting.candidate.read'] });
    await b.f.whenStable();
    expect(b.el.querySelector('[data-test="generate-questions"]')).toBeNull();
    expect(b.el.querySelector('[data-test="q-add"]')).toBeNull();
  });

  it('збережений набір з пропозиції не показує пропозицію знову', async () => {
    const saved: InterviewQuestionsDto = { ...withSuggestion, set: { vacancyId: 'v1', applicationId: null, questions: sugg.questions, criteria: sugg.criteria, source: 'ai', aiTaskId: 't1', model: 'claude-test', updatedAt: '2026-12-09T10:00:00Z' } };
    const { f, el } = setup(saved);
    await f.whenStable();
    expect(el.querySelector('[data-test="suggestion"]')).toBeNull();
    expect(el.querySelectorAll('[data-test="question"]').length).toBe(2);
    expect(el.querySelector('ui-ai-badge')).not.toBeNull();
  });

  it('порожнє питання чи некоректний ключ критерію блокують збереження з підказкою', async () => {
    const { f, el } = setup({ set: null, task: none, suggestion: null });
    await f.whenStable();
    click(el.querySelector('[data-test="q-add"]'));
    await f.whenStable();
    expect((el.querySelector('[data-test="q-save"]') as HTMLButtonElement).disabled).toBe(true);
    expect(el.querySelector('[data-test="q-invalid"]')).not.toBeNull();
    const set = (sel: string, v: string) => { const i = el.querySelector(sel) as HTMLInputElement; i.value = v; i.dispatchEvent(new Event('input')); };
    set('[data-test="q-competency"]', 'К');
    set('[data-test="q-text"]', 'Питання?');
    await f.whenStable();
    expect((el.querySelector('[data-test="q-save"]') as HTMLButtonElement).disabled).toBe(false);
    click(el.querySelector('[data-test="c-add"]'));
    await f.whenStable();
    set('[data-test="c-key"]', 'не латиниця');
    set('[data-test="c-name"]', 'Назва');
    await f.whenStable();
    expect((el.querySelector('[data-test="q-save"]') as HTMLButtonElement).disabled).toBe(true);
  });
});

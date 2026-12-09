import { TestBed } from '@angular/core/testing';
import { AiTasksService, RecruitingService, ResumeParseDto } from 'api';
import { Subject, of } from 'rxjs';
import { AiTaskEvent, RealtimeService } from '../../../core/realtime/realtime.service';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ResumeParsePanel } from './resume-parse-panel';

const dto = (over: Partial<ResumeParseDto> = {}): ResumeParseDto => ({
  task: { taskId: 't1', status: 'completed', errorCode: null, finishedAt: '2026-12-09T10:00:00Z', model: 'claude-test' },
  current: { fullName: 'Тест Кандидат', email: null, phones: [], city: 'Львів', profile: {
    candidateId: 'c1', exists: false, summary: null, totalExperienceYears: null, skills: [], languages: [], experience: [], education: [],
    source: null, aiTaskId: null, model: null, updatedAt: null } },
  suggestion: { fullName: 'Тест Кандидат', emails: ['test@example.com'], phones: ['+380000000000'], city: 'Київ', skills: ['Excel'],
    summary: 'Коротко', confidence: { city: 0.4 }, warnings: ['Місто неоднозначне'] },
  decisions: [], ...over,
});

describe('ResumeParsePanel', () => {
  const get = vi.fn(); const apply = vi.fn(); const cancel = vi.fn();
  const events$ = new Subject<AiTaskEvent>();

  function setup(perms = ['recruiting.candidate.write', 'ai.task.view', 'recruiting.ai.request'], data = dto()) {
    get.mockReset().mockReturnValue(of(data));
    apply.mockReset().mockReturnValue(of({ id: 'c1' }));
    cancel.mockReset().mockReturnValue(of({}));
    TestBed.configureTestingModule({ providers: [
      provideTestI18n(), provideFakeAuth(perms),
      { provide: RecruitingService, useValue: { getResumeParse: get, applyResumeParse: apply } },
      { provide: AiTasksService, useValue: { cancelAiTask: cancel } },
      { provide: RealtimeService, useValue: { aiTaskUpdated$: events$, reconnected$: new Subject(), connected: () => true } },
    ] });
    const f = TestBed.createComponent(ResumeParsePanel);
    f.componentRef.setInput('candidateId', 'c1');
    f.componentRef.setInput('taskId', 't1');
    return { f, el: f.nativeElement as HTMLElement };
  }
  const row = (el: HTMLElement, key: string) => el.querySelector(`tr[data-key="${key}"]`) as HTMLElement;
  const click = (e: Element | null) => (e as HTMLButtonElement).click();

  it('показує поточне й запропоноване поруч, конфлікт позначено, попередження AI — звичайним текстом', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect(get).toHaveBeenCalledWith({ id: 'c1', taskId: 't1' });
    expect(row(el, 'city').querySelector('[data-test="current"]')!.textContent).toContain('Львів');
    expect(row(el, 'city').querySelector('[data-test="suggested"]')!.textContent).toContain('Київ');
    expect(row(el, 'city').classList).toContain('conflict');
    expect(row(el, 'email').classList).not.toContain('conflict');
    expect(el.querySelector('[data-test="resume-warning"]')!.textContent).toContain('Місто неоднозначне');
  });

  it('«Прийняти все без конфліктів» не чіпає поля з конфліктом; застосування шле рішення, невибране = відхилено', async () => {
    const { f, el } = setup();
    const applied = vi.fn();
    f.componentInstance.applied.subscribe(applied);
    await f.whenStable();
    click(el.querySelector('[data-test="accept-all"]'));
    await f.whenStable();
    expect(row(el, 'email').querySelector('[data-test="accept"]')!.getAttribute('aria-pressed')).toBe('true');
    expect(row(el, 'city').querySelector('[data-test="accept"]')!.getAttribute('aria-pressed')).toBe('false');
    // місто (конфлікт) виправляємо
    click(row(el, 'city').querySelector('[data-test="edit"]'));
    await f.whenStable();
    const input = row(el, 'city').querySelector('[data-test="edit-input"]') as HTMLTextAreaElement;
    input.value = 'Одеса';
    input.dispatchEvent(new Event('input'));
    click(row(el, 'phones').querySelector('[data-test="reject"]'));
    await f.whenStable();
    click(el.querySelector('[data-test="apply"]'));
    expect(apply).toHaveBeenCalledTimes(1);
    const body = apply.mock.calls[0][0].body;
    expect(body.fields).toEqual([
      { key: 'fullName', decision: 'accepted' },
      { key: 'email', decision: 'accepted' },
      { key: 'phones', decision: 'rejected' },
      { key: 'city', decision: 'edited', value: 'Одеса' },
    ]);
    expect(body.profile).toEqual([
      { key: 'summary', decision: 'accepted' },
      { key: 'skills', decision: 'accepted' },
    ]);
    expect(applied).toHaveBeenCalled();
  });

  it('без жодного рішення «Застосувати» заблоковано', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect((el.querySelector('[data-test="apply"]') as HTMLButtonElement).disabled).toBe(true);
  });

  it('без права запису кнопок рішень немає', async () => {
    const { f, el } = setup(['recruiting.candidate.read']);
    await f.whenStable();
    expect(el.querySelector('[data-test="accept"]')).toBeNull();
    expect(el.querySelector('[data-test="apply"]')).toBeNull();
  });

  it('в обробці: статус і скасування; подія SignalR для цього кандидата перечитує стан', async () => {
    const { f, el } = setup(undefined, dto({ suggestion: null, task: { taskId: 't1', status: 'claimed', errorCode: null, finishedAt: null, model: null } }));
    await f.whenStable();
    expect(el.querySelector('[data-test="ai-status"]')!.getAttribute('data-status')).toBe('claimed');
    click(el.querySelector('[data-test="ai-cancel"]'));
    expect(cancel).toHaveBeenCalledWith({ id: 't1' });
    get.mockClear();
    events$.next({ taskId: 't1', type: 'recruiting.resume-parse', status: 'completed', subjectType: 'candidate', subjectId: 'c1' });
    expect(get).toHaveBeenCalledTimes(1);
    events$.next({ taskId: 'x', type: 'recruiting.resume-parse', status: 'completed', subjectType: 'candidate', subjectId: 'other' });
    expect(get).toHaveBeenCalledTimes(1);
  });

  it('рішення вже записано: лише журнал, без кнопок', async () => {
    const { f, el } = setup(undefined, dto({ decisions: [{ kind: 'field', key: 'city', decision: 'edited', byId: null, at: '2026-12-09T10:00:00Z' }] }));
    await f.whenStable();
    expect(el.querySelector('[data-test="resume-decided"]')).not.toBeNull();
    expect(el.querySelector('[data-test="apply"]')).toBeNull();
    expect(el.textContent).toContain('виправлено');
  });
});

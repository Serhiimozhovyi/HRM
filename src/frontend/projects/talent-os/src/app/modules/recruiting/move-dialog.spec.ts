import { TestBed } from '@angular/core/testing';
import { ApplicationDto, RecruitingService, StageDto } from 'api';
import { HttpErrorResponse } from '@angular/common/http';
import { Subject, of, throwError } from 'rxjs';
import { provideTestI18n } from '../../../testing/test-providers';
import { MoveDialog } from './move-dialog';

const stage = (code: string, sortOrder: number, hasLetter: boolean): StageDto =>
  ({ code, name: `Етап ${code}`, sortOrder, slaDays: 2, hasLetter, isTerminal: code === 'rejected', notifyManager: false });
const STAGES = [stage('received', 1, true), stage('screening', 2, false), stage('hr_interview', 3, true), stage('rejected', 9, true)];

describe('MoveDialog', () => {
  const move = vi.fn();
  const preview = vi.fn();

  function render(initial: string, hasEmail = true) {
    move.mockReset().mockReturnValue(of({ id: 'a1' } as ApplicationDto));
    preview.mockReset().mockImplementation(({ stage: s }: { stage: string }) =>
      of({ stage: s, stageName: s, hasTemplate: true, candidateHasEmail: hasEmail, subject: 'Тема листа', body: 'Текст листа' }));
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), { provide: RecruitingService, useValue: { moveApplication: move, previewLetter: preview } }],
    });
    const f = TestBed.createComponent(MoveDialog);
    f.componentRef.setInput('applicationId', 'a1');
    f.componentRef.setInput('candidateName', 'Тест Кандидат');
    f.componentRef.setInput('currentStage', 'received');
    f.componentRef.setInput('stages', STAGES);
    f.componentRef.setInput('initialStage', initial);
    return f;
  }
  const q = (f: { nativeElement: HTMLElement }, sel: string) => f.nativeElement.querySelector(sel) as HTMLElement;

  it('без заданого етапу пропонує наступний за поточним, а не перший у списку', async () => {
    const f = render('');
    f.componentRef.setInput('initialStage', null);
    f.componentRef.setInput('currentStage', 'screening');
    await f.whenStable();
    expect((q(f, 'select') as HTMLSelectElement).value).toBe('hr_interview');
  });

  it('виключає поточний етап зі списку цілей', async () => {
    const f = render('screening');
    await f.whenStable();
    const values = Array.from(f.nativeElement.querySelectorAll('select option')).map((o) => (o as HTMLOptionElement).value);
    expect(values).toEqual(['screening', 'hr_interview', 'rejected']);
  });

  it('J-7 крок 1: етап «Перевірка психолога» від сервера є серед цілей і йде звичайним переходом', async () => {
    const f = render('psych_check');
    f.componentRef.setInput('stages', [...STAGES.slice(0, 3), { ...stage('psych_check', 6, false), name: 'Перевірка психолога' }, STAGES[3]]);
    await f.whenStable();
    const options = Array.from(f.nativeElement.querySelectorAll('select option')) as HTMLOptionElement[];
    expect(options.map((o) => o.value)).toContain('psych_check');
    expect(options.find((o) => o.value === 'psych_check')?.textContent).toContain('Перевірка психолога');
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move).toHaveBeenCalledWith({
      id: 'a1', body: { stage: 'psych_check', comment: null, rejectReason: null, sendLetter: false, version: null },
    }, expect.anything());
  });

  it('сід психдіагностики: заявка вже на psych_check — етап не пропонується (поточний); з hr_interview — пропонується', async () => {
    const withPsych = [...STAGES.slice(0, 3), { ...stage('psych_check', 6, false), name: 'Перевірка психолога' }, STAGES[3]];
    const f = render('rejected');
    f.componentRef.setInput('currentStage', 'psych_check');
    f.componentRef.setInput('stages', withPsych);
    await f.whenStable();
    const at = Array.from(f.nativeElement.querySelectorAll('select option')).map((o) => (o as HTMLOptionElement).value);
    expect(at).not.toContain('psych_check');
    TestBed.resetTestingModule();
    const g = render('rejected');
    g.componentRef.setInput('currentStage', 'hr_interview');
    g.componentRef.setInput('stages', withPsych);
    await g.whenStable();
    const before = Array.from(g.nativeElement.querySelectorAll('select option')).map((o) => (o as HTMLOptionElement).value);
    expect(before).toContain('psych_check');
  });

  it('для відмови причина обов\'язкова: без неї запит не йде', async () => {
    const f = render('rejected');
    await f.whenStable();
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move).not.toHaveBeenCalled();
    expect(f.nativeElement.textContent).toContain('Вкажіть причину відмови');

    const reason = q(f, '[data-test="reject-reason"]') as HTMLTextAreaElement;
    reason.value = 'Не підійшов';
    reason.dispatchEvent(new Event('input'));
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move).toHaveBeenCalledWith({
      id: 'a1', body: { stage: 'rejected', comment: null, rejectReason: 'Не підійшов', sendLetter: true, version: null },
    }, expect.anything());
  });

  it('показує прев\'ю листа й передає sendLetter=true за замовчуванням', async () => {
    const f = render('hr_interview');
    await f.whenStable();
    expect(preview).toHaveBeenCalledWith({ id: 'a1', stage: 'hr_interview' });
    expect(q(f, '[data-test="letter-preview"]').textContent).toContain('Текст листа');
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move).toHaveBeenCalledWith({ id: 'a1', body: { stage: 'hr_interview', comment: null, rejectReason: null, sendLetter: true, version: null } }, expect.anything());
  });

  it('вимкнений прапорець дає sendLetter=false', async () => {
    const f = render('hr_interview');
    await f.whenStable();
    const cb = q(f, '[data-test="send-letter"]') as HTMLInputElement;
    cb.click();
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move.mock.calls[0][0].body.sendLetter).toBe(false);
  });

  it('етап без листа: прапорця немає, sendLetter=false', async () => {
    const f = render('screening');
    await f.whenStable();
    expect(q(f, '[data-test="send-letter"]')).toBeNull();
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move.mock.calls[0][0].body.sendLetter).toBe(false);
  });

  it('кандидат без email: лист не надсилається', async () => {
    const f = render('hr_interview', false);
    await f.whenStable();
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move.mock.calls[0][0].body.sendLetter).toBe(false);
  });

  async function fillReject(f: ReturnType<typeof render>) {
    await f.whenStable();
    const reason = q(f, '[data-test="reject-reason"]') as HTMLTextAreaElement;
    reason.value = 'Не підійшов досвід';
    reason.dispatchEvent(new Event('input'));
    return reason;
  }

  it('F-009: подвійне підтвердження до відповіді — один запит; передається версія етапу', async () => {
    const f = render('rejected');
    f.componentRef.setInput('version', 7);
    const pending = new Subject<ApplicationDto>();
    await fillReject(f);
    move.mockReset().mockReturnValue(pending);
    q(f, '[data-test="move-confirm"]').click();
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(move).toHaveBeenCalledTimes(1);
    expect(move.mock.calls[0][0].body.version).toBe(7);
  });

  it('F-009: збій — форма зберігає введене й повідомляє про помилку', async () => {
    const f = render('rejected');
    const failed = vi.fn();
    const moved = vi.fn();
    f.componentInstance.failed.subscribe(failed);
    f.componentInstance.moved.subscribe(moved);
    const reason = await fillReject(f);
    move.mockReset().mockReturnValue(throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'application_version_conflict' } })));
    q(f, '[data-test="move-confirm"]').click();
    await f.whenStable();
    expect(failed).toHaveBeenCalledTimes(1);
    expect(failed.mock.calls[0][0].status).toBe(409);
    expect(moved).not.toHaveBeenCalled();
    expect(reason.value).toBe('Не підійшов досвід');
    expect((q(f, '[data-test="move-confirm"]') as HTMLButtonElement).disabled).toBe(false);
  });
});

describe('moveErrorKey (F-702)', () => {
  it('пояснює 422 psych_responsibility_required, 403 і 503; інші — null', async () => {
    const { moveErrorKey } = await import('./move-dialog');
    const { HttpErrorResponse: E } = await import('@angular/common/http');
    expect(moveErrorKey(new E({ status: 422, error: { code: 'psych_responsibility_required' } }))).toBe('psych_responsibility_required');
    expect(moveErrorKey(new E({ status: 422, error: { code: 'validation' } }))).toBeNull();
    expect(moveErrorKey(new E({ status: 403 }))).toBe('forbidden');
    expect(moveErrorKey(new E({ status: 503 }))).toBe('unavailable');
  });
});

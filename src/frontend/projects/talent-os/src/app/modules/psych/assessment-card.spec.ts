import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychAssessmentDto, PsychologyService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AssessmentCard } from './assessment-card';

const card = (o: Partial<PsychAssessmentDto> = {}): PsychAssessmentDto => ({
  id: 'x1', code: 42, fromRecruiting: true, candidate: null, enterpriseId: null, activityType: 'diagnostics', heldOn: '2026-12-10',
  staffId: 's', staffName: 'ПСИХОЛОГ-НЕ-ПОКАЗУВАТИ', isMine: true, consent: { version: 1, at: '2026-12-10T08:00:00Z', source: 'psychologist_written' },
  conclusion: null, status: 'draft', finalizedAt: null, revision: 0, amendedAt: null, hasComment: false, hasAdaptationNotes: false,
  responsibilityAt: null, responsibilityRevision: null, responsibilityCurrent: false, version: 7, adaptationNotesShared: false, ...o,
} as PsychAssessmentDto);

function render(a: PsychAssessmentDto, perms = ['psych.workspace'], api: Record<string, unknown> = {}) {
  const svc = {
    getPsychAssessment: vi.fn(() => of(a)),
    updatePsychAssessment: vi.fn(() => of({ ...a, version: 8 })),
    updatePsychAssessmentComment: vi.fn(() => of({ ...a, version: 9 })),
    finalizePsychAssessment: vi.fn(() => of({ ...a, status: 'final', conclusion: 'conditional', revision: 1, hasComment: true })),
    readPsychAssessmentComment: vi.fn(() => of({ comment: 'Тестовий коментар', adaptationNotes: null })),
    amendPsychAssessment: vi.fn(() => of({ ...a, revision: 2 })),
    ...api,
  };
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(perms), provideRouter([]), { provide: PsychologyService, useValue: svc }],
  });
  const f = TestBed.createComponent(AssessmentCard);
  f.componentRef.setInput('id', a.id);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  const click = (s: string) => { (el.querySelector(`[data-test="${s}"]`) as HTMLElement).click(); f.detectChanges(); };
  return { f, svc, el, click };
}

describe('AssessmentCard (F-607, F-609)', () => {
  it('заголовок — код PD-0042, без ПІБ психолога', () => {
    const { el } = render(card());
    expect(el.querySelector('[data-test="card-title"]')?.textContent).toContain('PD-0042');
    expect(el.textContent).not.toContain('НЕ-ПОКАЗУВАТИ');
  });

  it('збій читання власного коментаря в чернетці: форма заблокована, «Зберегти» не затирає коментар', () => {
    const { el, svc, click } = render(card({ hasComment: true }), ['psych.workspace'],
      { readPsychAssessmentComment: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 503 }))) });
    expect(el.querySelector('[data-test="audit-failed"]')).not.toBeNull();
    expect((el.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement).disabled).toBe(true);
    expect((el.querySelector('[data-test="save-draft"]') as HTMLButtonElement).disabled).toBe(true);
    click('save-draft');
    expect(svc.updatePsychAssessmentComment).not.toHaveBeenCalled();
  });

  it('висновок у fieldset/legend; без висновку передача не відкривається, помилка через aria-describedby', () => {
    const { el, click } = render(card());
    expect(el.querySelector('[data-test="draft-form"] fieldset legend')).not.toBeNull();
    click('finalize');
    expect(el.querySelector('ui-dialog')).toBeNull();
    expect(el.querySelector('fieldset')?.getAttribute('aria-describedby')).toBe('conclusion-error');
  });

  it('«умовно» без коментаря — помилка коментаря', () => {
    const { el, click } = render(card());
    click('conclusion-conditional');
    click('finalize');
    expect(el.querySelector('[data-test="comment-error"]')).not.toBeNull();
    expect(el.querySelector('[data-test="draft-comment"]')?.getAttribute('aria-describedby')).toBe('comment-error');
  });

  it('«Передати висновок?» → підтвердити: зберігає, передає зі свіжою версією, картка стає переданою', async () => {
    const { f, el, svc, click } = render(card());
    click('conclusion-conditional');
    const ta = el.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement;
    ta.value = 'Тестовий коментар'; ta.dispatchEvent(new Event('input')); f.detectChanges();
    click('finalize');
    expect(el.querySelector('ui-dialog')?.textContent).toContain('Висновок побачать учасники найму');
    click('finalize-confirm');
    await f.whenStable(); f.detectChanges();
    expect(svc.finalizePsychAssessment).toHaveBeenCalledWith({ id: 'x1', body: { version: 9 } });
    expect(el.querySelector('[data-test="card-status"]')?.textContent).toContain('Передано');
    expect(el.querySelector('[data-test="comment-flag"]')?.textContent).toContain('Коментар внесено');
  });

  it('головний психолог: коментар колеги лише з причиною ≥ 10 символів', () => {
    const { f, el, svc, click } = render(card({ status: 'final', isMine: false, hasComment: true, conclusion: 'conditional', revision: 1 }),
      ['psych.workspace', 'psych.staff.manage']);
    expect(el.querySelector('[data-test="comment-text"]')).toBeNull();
    click('show-comment');
    const r = el.querySelector('[data-test="reason"]') as HTMLTextAreaElement;
    r.value = 'коротко'; r.dispatchEvent(new Event('input')); f.detectChanges();
    click('reason-confirm');
    expect(svc.readPsychAssessmentComment).not.toHaveBeenCalled();
    r.value = 'Перевірка скарги кандидата'; r.dispatchEvent(new Event('input')); f.detectChanges();
    click('reason-confirm');
    expect(svc.readPsychAssessmentComment).toHaveBeenCalledWith({ id: 'x1', body: { reason: 'Перевірка скарги кандидата' } }, expect.anything());
    expect(el.querySelector('[data-test="comment-text"]')?.textContent).toContain('Тестовий коментар');
  });

  it('збій аудиту (503) — текст коментаря не показано', () => {
    const { f, el, click } = render(card({ status: 'final', isMine: true, hasComment: true, conclusion: 'conditional', revision: 1 }), ['psych.workspace'],
      { readPsychAssessmentComment: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 503 }))) });
    click('show-comment');
    f.detectChanges();
    expect(el.querySelector('[data-test="audit-failed"]')).not.toBeNull();
    expect(el.querySelector('[data-test="comment-text"]')).toBeNull();
  });

  it('звичайний психолог (не автор) не бачить «Показати коментар» і «Нова редакція»', () => {
    const { el } = render(card({ status: 'final', isMine: false, hasComment: true, conclusion: 'recommended', revision: 1 }));
    expect(el.querySelector('[data-test="show-comment"]')).toBeNull();
    expect(el.querySelector('[data-test="amend"]')).toBeNull();
  });

  it('нова редакція: попередження про відповідальність, причина ≥ 10, 422 nothing_changed — пояснення', () => {
    const err = new HttpErrorResponse({ status: 422, error: { code: 'nothing_changed' } });
    const { f, el, svc, click } = render(card({ status: 'final', conclusion: 'conditional', revision: 1 }), ['psych.workspace'],
      { amendPsychAssessment: vi.fn(() => throwError(() => err)) });
    click('amend');
    expect(el.querySelector('ui-dialog')?.textContent).toContain('Попереднє прийняття відповідальності втратить силу');
    click('amend-confirm');
    expect(svc.amendPsychAssessment).not.toHaveBeenCalled();
    const r = el.querySelector('[data-test="amend-reason"]') as HTMLTextAreaElement;
    r.value = 'Уточнення після співбесіди'; r.dispatchEvent(new Event('input')); f.detectChanges();
    click('amend-confirm');
    expect(svc.amendPsychAssessment).toHaveBeenCalled();
    expect(el.querySelector('ui-dialog')?.textContent).toContain('редакцію не створено');
  });
});

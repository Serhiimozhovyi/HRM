import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychAssessmentDto, PsychologyService } from 'api';
import { Subject, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AssessmentCard } from './assessment-card';

type Procedure = PsychAssessmentDto['procedures'][number];
const procedure = (o: Partial<Procedure> = {}): Procedure => ({
  activityType: 'diagnostics', heldOn: '2026-12-10', staffId: 's', staffName: 'ПСИХОЛОГ-НЕ-ПОКАЗУВАТИ', isMine: true,
  consent: { version: 1, at: '2026-12-10T08:00:00Z', source: 'psychologist_written' }, conclusion: null, status: 'draft', finalizedAt: null,
  revision: 0, amendedAt: null, hasComment: false, hasAdaptationNotes: false, version: 1, ...o,
});
/** Картка з однією процедурою: поля процедури дублюють поля картки, як у відповіді сервера. */
const card = (o: Partial<PsychAssessmentDto> = {}): PsychAssessmentDto => {
  const base = {
    id: 'x1', code: 42, fromRecruiting: true, candidate: null, enterpriseId: null, ...procedure(), responsibilityAt: null, responsibilityRevision: null,
    responsibilityCurrent: false, version: 7, adaptationNotesShared: false, ...o,
  } as PsychAssessmentDto;
  const { activityType, isMine, conclusion, status, revision, hasComment } = base;
  return { ...base, procedures: o.procedures ?? [procedure({ activityType, isMine, conclusion, status, revision, hasComment })] };
};

function render(a: PsychAssessmentDto, perms = ['psych.workspace'], api: Record<string, unknown> = {}) {
  const svc = {
    getPsychAssessment: vi.fn(() => of(a)),
    updatePsychAssessment: vi.fn(() => of({ ...a, version: 8 })),
    updatePsychAssessmentComment: vi.fn(() => of({ ...a, version: 9 })),
    finalizePsychAssessment: vi.fn(() => of(card({ status: 'final', conclusion: 'conditional', revision: 1, hasComment: true }))),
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
    expect(el.querySelector('fieldset')?.getAttribute('aria-describedby')).toBe('diagnostics-conclusion-error');
  });

  it('«умовно» без коментаря — помилка коментаря', () => {
    const { el, click } = render(card());
    click('conclusion-conditional');
    click('finalize');
    expect(el.querySelector('[data-test="comment-error"]')).not.toBeNull();
    expect(el.querySelector('[data-test="draft-comment"]')?.getAttribute('aria-describedby')).toBe('diagnostics-comment-error');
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
    expect(svc.finalizePsychAssessment).toHaveBeenCalledWith({ id: 'x1', body: { version: 9, procedure: 'diagnostics' } }, expect.anything());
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
    expect(svc.readPsychAssessmentComment).toHaveBeenCalledWith({ id: 'x1', body: { reason: 'Перевірка скарги кандидата', procedure: 'diagnostics' } }, expect.anything());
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

  it('дві процедури: дії лише у власній, введене в сусідній чернетці не губиться, висновок картки — загальний', () => {
    const two = card({ status: 'final', conclusion: 'conditional', revision: 1, procedures: [
      procedure({ status: 'final', conclusion: 'conditional', revision: 1, hasComment: true, isMine: false }), procedure({ activityType: 'interview' })] });
    const { f, el, svc } = render(two, ['psych.workspace'], { updatePsychAssessmentComment: vi.fn(() => of({ ...two, version: 9 })) });
    const own = el.querySelector('[data-test="procedure-interview"]')?.closest('app-assessment-procedure') as HTMLElement;
    const other = el.querySelector('[data-test="procedure-diagnostics"]')?.closest('app-assessment-procedure') as HTMLElement;
    expect(other.querySelector('[data-test="show-comment"], [data-test="amend"], [data-test="draft-form"]')).toBeNull();
    expect(el.querySelector('[data-test="card-conclusion"]')?.textContent).toContain('Умовно рекомендовано');
    expect(el.querySelector('[data-test="strictest-note"]')).not.toBeNull();
    expect(el.querySelector('[data-test="add-procedure"]')).toBeNull();
    const ta = own.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement;
    ta.value = 'Вигаданий текст'; ta.dispatchEvent(new Event('input')); f.detectChanges();
    (own.querySelector('[data-test="save-draft"]') as HTMLElement).click(); f.detectChanges();
    expect(svc.updatePsychAssessmentComment).toHaveBeenCalledWith({ id: 'x1', body: { comment: 'Вигаданий текст', adaptationNotes: null, version: 8, procedure: 'interview' } }, expect.anything());
    expect((own.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement).value).toBe('Вигаданий текст');
  });

  it('автор додає другу процедуру; сторонній психолог кнопки не бачить', () => {
    const { el, svc, click } = render(card(), ['psych.workspace'],
      { addPsychAssessmentProcedure: vi.fn(() => of(card({ version: 8, procedures: [procedure(), procedure({ activityType: 'interview' })] }))) });
    click('add-procedure');
    click('add-submit');
    expect((svc as unknown as Record<string, unknown>)['addPsychAssessmentProcedure']).toHaveBeenCalledWith(
      { id: 'x1', body: expect.objectContaining({ activityType: 'interview', version: 7, consent: { source: 'psychologist_written' } }) }, expect.anything());
    expect(el.querySelectorAll('app-assessment-procedure').length).toBe(2);
    TestBed.resetTestingModule();
    expect(render(card({ isMine: false })).el.querySelector('[data-test="add-procedure"]')).toBeNull();
  });

  it('конфлікт версій: картка перечитується, введений текст лишається, повтор іде зі свіжою версією', () => {
    const err = new HttpErrorResponse({ status: 409, error: { code: 'concurrency' } });
    const get = vi.fn().mockReturnValueOnce(of(card())).mockReturnValue(of(card({ version: 12 })));
    const { f, el, svc, click } = render(card(), ['psych.workspace'], { getPsychAssessment: get, updatePsychAssessment: vi.fn(() => throwError(() => err)) });
    const ta = () => el.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement;
    ta().value = 'Вигаданий текст'; ta().dispatchEvent(new Event('input')); f.detectChanges();
    click('save-draft');
    expect(get).toHaveBeenCalledTimes(2);
    expect(ta().value).toBe('Вигаданий текст');
    click('save-draft');
    expect(svc.updatePsychAssessment).toHaveBeenLastCalledWith({ id: 'x1', body: expect.objectContaining({ version: 12 }) }, expect.anything());
  });

  it('змінено саме цю процедуру: повтор заблоковано, збережене показано поруч, вибір за автором', () => {
    const err = new HttpErrorResponse({ status: 409, error: { code: 'concurrency' } });
    const get = vi.fn().mockReturnValueOnce(of(card())).mockReturnValue(of(card({ version: 12, procedures: [procedure({ version: 5, hasComment: true, conclusion: 'recommended' })] })));
    const { f, el, svc, click } = render(card(), ['psych.workspace'], { getPsychAssessment: get, updatePsychAssessment: vi.fn(() => throwError(() => err)) });
    const ta = () => el.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement;
    ta().value = 'Мій текст'; ta().dispatchEvent(new Event('input')); f.detectChanges();
    click('save-draft'); f.detectChanges();
    expect(el.querySelector('[data-test="conflict-comment"]')?.textContent).toContain('Тестовий коментар');
    expect(ta().value).toBe('Мій текст');
    expect((el.querySelector('[data-test="save-draft"]') as HTMLButtonElement).disabled).toBe(true);
    click('save-draft');
    expect(svc.updatePsychAssessment).toHaveBeenCalledTimes(1);
    click('conflict-take');
    expect(ta().value).toBe('Тестовий коментар');
    expect(el.querySelector('[data-test="conflict"]')).toBeNull();
  });

  const final = (version: number, p: Partial<Procedure> = {}) =>
    card({ status: 'final', conclusion: 'conditional', revision: 1, version, procedures: [procedure({ status: 'final', conclusion: 'conditional', revision: 1, ...p })] });
  const conflict409 = () => vi.fn(() => throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'concurrency' } })));

  it('нова редакція: 409 лишає форму відкритою й повторює зі свіжою версією', () => {
    const err = new HttpErrorResponse({ status: 409, error: { code: 'concurrency' } });
    const { f, el, svc, click } = render(final(7), ['psych.workspace'],
      { getPsychAssessment: vi.fn().mockReturnValueOnce(of(final(7))).mockReturnValue(of(final(12))), amendPsychAssessment: vi.fn(() => throwError(() => err)) });
    click('amend');
    const r = el.querySelector('[data-test="amend-reason"]') as HTMLTextAreaElement;
    r.value = 'Уточнення після співбесіди'; r.dispatchEvent(new Event('input')); f.detectChanges();
    click('amend-confirm');
    click('amend-confirm');
    expect(svc.amendPsychAssessment).toHaveBeenLastCalledWith({ id: 'x1', body: expect.objectContaining({ version: 12, reason: 'Уточнення після співбесіди' }) }, expect.anything());
  });

  it('нова редакція: висновок тим часом змінив головний — повтор лише після вибору', () => {
    const { el, svc, click } = render(final(7), ['psych.workspace'], {
      getPsychAssessment: vi.fn().mockReturnValueOnce(of(final(7))).mockReturnValue(of(final(12, { version: 5, conclusion: 'not_recommended' }))),
      amendPsychAssessment: conflict409() });
    click('amend');
    const r = el.querySelector('[data-test="amend-reason"]') as HTMLTextAreaElement;
    r.value = 'Уточнення після співбесіди'; r.dispatchEvent(new Event('input'));
    click('amend-confirm');
    expect(el.querySelector('[data-test="amend-conflict"]')).not.toBeNull();
    expect((el.querySelector('[data-test="amend-confirm"]') as HTMLButtonElement).disabled).toBe(true);
    click('amend-take');
    click('amend-confirm');
    expect(svc.amendPsychAssessment).toHaveBeenLastCalledWith({ id: 'x1', body: expect.objectContaining({ version: 12, conclusion: 'not_recommended' }) }, expect.anything());
  });

  it('чернетку передали в іншому вікні: набраний текст лишається на екрані', () => {
    const { f, el, click } = render(card(), ['psych.workspace'], {
      getPsychAssessment: vi.fn().mockReturnValueOnce(of(card())).mockReturnValue(of(final(12, { version: 5 }))), updatePsychAssessment: conflict409() });
    const ta = el.querySelector('[data-test="draft-comment"]') as HTMLTextAreaElement;
    ta.value = 'Мій текст'; ta.dispatchEvent(new Event('input')); f.detectChanges();
    click('save-draft'); f.detectChanges();
    expect(el.querySelector('[data-test="unsent-comment"]')?.textContent).toContain('Мій текст');
    click('unsent-drop');
    expect(el.querySelector('[data-test="unsent"]')).toBeNull();
  });

  it('власне збереження, поки триває: без хибного конфлікту й зайвого читання коментаря', () => {
    const second = new Subject<PsychAssessmentDto>();
    const { f, el, svc, click } = render(card(), ['psych.workspace'], {
      updatePsychAssessment: vi.fn(() => of(card({ version: 8, procedures: [procedure({ version: 2 })] }))), updatePsychAssessmentComment: vi.fn(() => second) });
    const reads = svc.readPsychAssessmentComment.mock.calls.length;
    click('save-draft'); f.detectChanges();
    expect(el.querySelector('[data-test="conflict"]')).toBeNull();
    second.next(card({ version: 9, procedures: [procedure({ version: 3, hasComment: true })] })); second.complete(); f.detectChanges();
    expect(el.querySelector('[data-test="conflict"]')).toBeNull();
    expect(svc.readPsychAssessmentComment.mock.calls.length).toBe(reads);
  });

  it('збережене не прочиталося (журнал): форма не блокується назавжди, читання можна повторити', () => {
    const read = vi.fn().mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 503 }))).mockReturnValue(of({ comment: 'Збережене', adaptationNotes: null }));
    const { f, el, click } = render(card(), ['psych.workspace'], { readPsychAssessmentComment: read, updatePsychAssessment: conflict409(),
      getPsychAssessment: vi.fn().mockReturnValueOnce(of(card())).mockReturnValue(of(card({ version: 12, procedures: [procedure({ version: 5, hasComment: true })] }))) });
    click('save-draft'); f.detectChanges();
    click('conflict-reload');
    click('conflict-keep');
    expect((el.querySelector('[data-test="save-draft"]') as HTMLButtonElement).disabled).toBe(false);
  });

  it('ПІБ кандидата — лише за кліком автора чи головного; збій журналу лишає його прихованим', () => {
    const read = vi.fn(() => of({ fullName: 'Вигаданий Кандидат', vacancy: 'Агроном', department: null, enterprise: 'Вигадане', recruiter: null, source: 'recruiting' }));
    const a = render(card(), undefined, { readPsychAssessmentCandidate: read });
    expect(read).not.toHaveBeenCalled();
    a.click('candidate-reveal');
    expect(read).toHaveBeenCalledTimes(1);
    expect(a.el.querySelector('[data-test="candidate"]')!.textContent).toContain('Вигаданий Кандидат');
    TestBed.resetTestingModule();
    const b = render(card(), undefined, { readPsychAssessmentCandidate: () => throwError(() => new HttpErrorResponse({ status: 503 })) });
    b.click('candidate-reveal');
    expect(b.el.querySelector('[data-test="candidate-name"]')).toBeNull();
    expect(b.el.querySelector('[data-test="candidate"]')!.textContent).toContain('недоступне');
    TestBed.resetTestingModule();
    expect(render(card({ isMine: false })).el.querySelector('[data-test="candidate"]')).toBeNull();
  });
});

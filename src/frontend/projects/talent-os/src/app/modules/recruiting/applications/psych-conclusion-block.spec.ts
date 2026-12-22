import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { PsychConclusionDto, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { PsychConclusionBlock } from './psych-conclusion-block';

const item = (id: string, conclusion: string, o: Record<string, unknown> = {}) => ({
  assessmentId: id, conclusion, activityType: 'diagnostics', heldOn: '2026-12-10', finalizedAt: '2026-12-10T10:00:00Z', revision: 1,
  amendedAt: null, responsibilityBy: null, responsibilityByName: null, responsibilityAt: null, responsibilityRevision: null,
  responsibilityCurrent: false, responsibilityRequired: conclusion === 'conditional', adaptationNotes: null, ...o,
});

function render(pc: PsychConclusionDto, perms = ['recruiting.psych-conclusion.read', 'recruiting.decision.write'], accept = vi.fn(() => of(pc))) {
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(perms), { provide: RecruitingService, useValue: { acceptPsychConclusionResponsibility: accept } }],
  });
  const f = TestBed.createComponent(PsychConclusionBlock);
  f.componentRef.setInput('applicationId', 'app1');
  f.componentRef.setInput('conclusion', pc);
  f.detectChanges();
  const el = f.nativeElement as HTMLElement;
  return { f, el, accept };
}

describe('PsychConclusionBlock (F-608, F-702)', () => {
  it('по кожній переданій картці — окремий запис; дія лише для умовної без поточної відповідальності', () => {
    const { el } = render({ state: 'final', items: [
      item('d1', 'conditional'), item('d2', 'conditional', { revision: 2, amendedAt: '2026-12-11T10:00:00Z' }),
      item('d3', 'conditional', { responsibilityCurrent: true, responsibilityByName: 'Тест Керівник', responsibilityAt: '2026-12-11T10:00:00Z' }),
      item('d4', 'not_recommended'),
    ] } as PsychConclusionDto);
    expect(el.querySelectorAll('[data-test="psych-item"]').length).toBe(4);
    expect(el.querySelectorAll('[data-test="psych-accept"]').length).toBe(2);
    expect(el.querySelector('[data-test="psych-amended"]')).not.toBeNull();
    expect(el.querySelector('[data-test="psych-responsibility"]')?.textContent).toContain('Тест Керівник');
  });

  it('відповідальність за попередню редакцію — «потрібно прийняти знову»', () => {
    const { el } = render({ state: 'final', items: [item('d1', 'conditional', { revision: 2, responsibilityAt: '2026-12-10T10:00:00Z' })] } as PsychConclusionDto);
    expect(el.querySelector('[data-test="psych-needs"]')?.textContent).toContain('попередню редакцію');
  });

  it('без права рішення кнопки немає', () => {
    const { el } = render({ state: 'final', items: [item('d1', 'conditional')] } as PsychConclusionDto, ['recruiting.psych-conclusion.read']);
    expect(el.querySelector('[data-test="psych-accept"]')).toBeNull();
  });

  it('«Прийняти відповідальність за цю редакцію?» → підтвердити = запит з id і редакцією, новий стан угору', () => {
    const next = { state: 'final', items: [item('d1', 'conditional', { responsibilityCurrent: true })] } as PsychConclusionDto;
    const { f, el, accept } = render({ state: 'final', items: [item('d1', 'conditional', { revision: 3 })] } as PsychConclusionDto, undefined, vi.fn(() => of(next)));
    const spy = vi.fn();
    f.componentInstance.updated.subscribe(spy);
    (el.querySelector('[data-test="psych-accept"]') as HTMLElement).click(); f.detectChanges();
    expect(el.querySelector('ui-dialog')?.textContent).toContain('Прийняти відповідальність за цю редакцію?');
    (el.querySelector('[data-test="psych-accept-confirm"]') as HTMLElement).click(); f.detectChanges();
    expect(accept).toHaveBeenCalledWith({ id: 'app1', body: { assessmentId: 'd1', revision: 3 } }, expect.anything());
    expect(spy).toHaveBeenCalledWith(next);
  });

  it('409 psych_conclusion_changed — «Є нова редакція» і перечитування', () => {
    const err = new HttpErrorResponse({ status: 409, error: { code: 'psych_conclusion_changed' } });
    const { f, el } = render({ state: 'final', items: [item('d1', 'conditional')] } as PsychConclusionDto, undefined, vi.fn(() => throwError(() => err)));
    const stale = vi.fn();
    f.componentInstance.stale.subscribe(stale);
    (el.querySelector('[data-test="psych-accept"]') as HTMLElement).click(); f.detectChanges();
    (el.querySelector('[data-test="psych-accept-confirm"]') as HTMLElement).click(); f.detectChanges();
    expect(stale).toHaveBeenCalled();
    expect(el.querySelector('[data-test="psych-changed"]')?.textContent).toContain('Є нова редакція');
  });

  for (const [status, code, text] of [
    [503, null, 'Не вдалося перевірити висновок'], [404, 'not_found', 'Цього висновку вже немає'],
    [422, 'psych_conclusion_not_conditional', 'більше не «умовно»'],
  ] as const) {
    it(`помилка прийняття ${status} ${code ?? ''} — пояснення в блоці з role="alert"`, () => {
      const err = new HttpErrorResponse({ status, error: code ? { code } : null });
      const { f, el } = render({ state: 'final', items: [item('d1', 'conditional')] } as PsychConclusionDto, undefined, vi.fn(() => throwError(() => err)));
      (el.querySelector('[data-test="psych-accept"]') as HTMLElement).click(); f.detectChanges();
      (el.querySelector('[data-test="psych-accept-confirm"]') as HTMLElement).click(); f.detectChanges();
      const msg = el.querySelector('[data-test="psych-accept-error"]');
      expect(msg?.getAttribute('role')).toBe('alert');
      expect(msg?.textContent).toContain(text);
    });
  }

  it('запит прийняття — без загального toast (quiet)', () => {
    const accept = vi.fn(() => of({ state: 'final', items: [] }));
    const { f, el } = render({ state: 'final', items: [item('d1', 'conditional')] } as PsychConclusionDto, undefined, accept);
    (el.querySelector('[data-test="psych-accept"]') as HTMLElement).click(); f.detectChanges();
    (el.querySelector('[data-test="psych-accept-confirm"]') as HTMLElement).click(); f.detectChanges();
    expect(accept.mock.calls[0]).toHaveLength(2);
  });

  it('стани none і unavailable', () => {
    expect(render({ state: 'none', items: [] }).el.querySelector('[data-test="psych-none"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect(render({ state: 'unavailable', items: [] }).el.querySelector('[data-test="psych-unavailable"]')).not.toBeNull();
  });
});

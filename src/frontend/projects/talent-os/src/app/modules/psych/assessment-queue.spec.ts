import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AssessmentQueue } from './assessment-queue';

// Лише вигадані коди. Контракт F-701 без ПІБ і підрозділу; зайві поля в заглушці — щоб перевірити, що екран не виводить нічого понад DTO.
const QUEUE = [{ applicationId: 'aaaabbbb-0000-0000-0000-000000000001', queueCode: '1f2e3d4c', vacancyTitle: 'Вакансія-1', enterpriseName: 'Підприємство-1',
  candidateFullName: 'ПІБ-НЕ-ПОКАЗУВАТИ', departmentName: 'ПІДРОЗДІЛ-НЕ-ПОКАЗУВАТИ', stageEnteredAt: '2026-12-01T08:00:00Z', daysOnStage: 6, slaDueAt: null, isOverdue: true, assessments: [] }];
const LIST = { items: [{ id: 'x1', code: 42, activityType: 'diagnostics', heldOn: '2026-12-10', staffId: 's', staffName: 'ПСИХОЛОГ-НЕ-ПОКАЗУВАТИ',
  isMine: true, conclusion: null, status: 'draft', procedures: [{ activityType: 'diagnostics', status: 'draft' }], revision: 0, candidateFullName: 'ПІБ-НЕ-ПОКАЗУВАТИ', vacancyTitle: null, departmentName: null }] };

function render(api: Partial<Record<string, unknown>> = {}) {
  const svc = {
    getPsychDashboard: vi.fn(() => of({ assessments: { awaiting: 3, myDrafts: 1, finalizedThisMonth: 2 } })),
    listPsychAssessments: vi.fn(() => of(LIST)),
    listPsychAssessmentQueue: vi.fn(() => of(QUEUE)),
    createPsychAssessment: vi.fn(() => of({ id: 'new' })),
    ...api,
  };
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), provideRouter([]),
      { provide: PsychologyService, useValue: svc }],
  });
  const f = TestBed.createComponent(AssessmentQueue);
  f.detectChanges();
  return { f, svc, el: f.nativeElement as HTMLElement };
}

describe('AssessmentQueue (F-607)', () => {
  it('плитки лічильників і картки за кодом PD-0042 без імен', async () => {
    const { f, el } = render();
    await f.whenStable(); f.detectChanges();
    expect(el.querySelector('[data-test="kpi-awaiting"]')?.textContent?.trim()).toBe('3');
    expect(el.querySelector('[data-test="list-row"]')?.textContent).toContain('PD-0042');
    expect(el.textContent).not.toContain('НЕ-ПОКАЗУВАТИ');
  });

  it('жива черга (F-701): queueCode, вакансія, підприємство — без ПІБ і підрозділу; обидва запити йдуть одразу', async () => {
    const { f, svc, el } = render();
    await f.whenStable(); f.detectChanges();
    expect(svc.listPsychAssessmentQueue).toHaveBeenCalledTimes(1);
    expect(svc.listPsychAssessments).toHaveBeenCalledTimes(1);
    const row = el.querySelector('[data-test="queue-row"]');
    expect(row?.querySelector('[data-test="queue-code"]')?.textContent?.trim()).toBe('1f2e3d4c');
    expect(row?.textContent).toContain('Вакансія-1');
    expect(row?.textContent).toContain('Підприємство-1');
    expect(el.querySelector('ui-dialog')).toBeNull();
    expect(row?.querySelector('[data-test="queue-overdue"]')).not.toBeNull();
    expect(el.textContent).not.toContain('НЕ-ПОКАЗУВАТИ');
  });

  it('створення картки: fieldset/legend, згода й 409 assessment_exists перечитує чергу', async () => {
    const err = new HttpErrorResponse({ status: 409, error: { code: 'assessment_exists' } });
    const { f, svc, el } = render({ createPsychAssessment: vi.fn(() => throwError(() => err)) });
    await f.whenStable(); f.detectChanges();
    (el.querySelector('[data-test="queue-create"]') as HTMLElement).click();
    f.detectChanges();
    expect(el.querySelector('ui-dialog')?.textContent).toContain('1f2e3d4c');
    expect(el.querySelectorAll('ui-dialog fieldset legend').length).toBe(2);
    (el.querySelector('[data-test="create-submit"]') as HTMLElement).click();
    f.detectChanges();
    expect(svc.createPsychAssessment).toHaveBeenCalledWith(expect.objectContaining({ body: expect.objectContaining({
      applicationId: QUEUE[0].applicationId, consent: { source: 'psychologist_written' }, manualCandidate: null }) }), expect.anything());
    expect(svc.listPsychAssessmentQueue).toHaveBeenCalledTimes(2);
    expect(el.querySelector('ui-dialog')).toBeNull();
  });

  it('тогл psych.assessments вимкнено (404) — нейтральний стан', async () => {
    const { f, el } = render({ listPsychAssessments: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await f.whenStable(); f.detectChanges();
    expect(el.querySelector('[data-test="assessments-off"]')).not.toBeNull();
  });

  it('заявка з діагностикою: пропонує лише співбесіду; з обома процедурами кнопки немає', async () => {
    const withCard = (types: string[]) => ({ ...QUEUE[0], applicationId: types.join(), assessments: [{ id: 'x1', code: 42, activityType: types[0], status: 'draft',
      procedures: types.map((activityType) => ({ activityType, status: 'draft' })) }] });
    const { f, el } = render({ listPsychAssessmentQueue: vi.fn(() => of([withCard(['diagnostics']), withCard(['diagnostics', 'interview'])])) });
    await f.whenStable(); f.detectChanges();
    const buttons = el.querySelectorAll('[data-test="queue-create"]');
    expect(buttons.length).toBe(1);
    expect(buttons[0].textContent).toContain('Додати процедуру');
    (buttons[0] as HTMLElement).click(); f.detectChanges();
    expect(el.querySelector('[data-test="activity-diagnostics"]')).toBeNull();
    expect((el.querySelector('[data-test="activity-interview"]') as HTMLInputElement).checked).toBe(true);
  });
});

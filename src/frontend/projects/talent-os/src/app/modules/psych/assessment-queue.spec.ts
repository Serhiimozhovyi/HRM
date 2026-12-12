import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PsychologyService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PSYCH_LIVE_QUEUE } from './assessment-common';
import { AssessmentQueue } from './assessment-queue';

// Лише вигадані коди; API-заглушка навмисно містить «ПІБ», щоб перевірити, що екран їх не показує.
const QUEUE = [{ applicationId: 'aaaabbbb-0000-0000-0000-000000000001', candidateFullName: 'ПІБ-НЕ-ПОКАЗУВАТИ', vacancyTitle: 'В', departmentName: 'Д',
  recruiterName: 'РЕКРУТЕР-НЕ-ПОКАЗУВАТИ', stageEnteredAt: '2026-12-01T08:00:00Z', daysOnStage: 6, slaDueAt: null, isOverdue: true, assessments: [] }];
const LIST = { items: [{ id: 'x1', code: 42, activityType: 'diagnostics', heldOn: '2026-12-10', staffId: 's', staffName: 'ПСИХОЛОГ-НЕ-ПОКАЗУВАТИ',
  isMine: true, conclusion: null, status: 'draft', revision: 0, candidateFullName: 'ПІБ-НЕ-ПОКАЗУВАТИ', vacancyTitle: null, departmentName: null }] };

function render(live: boolean, api: Partial<Record<string, unknown>> = {}) {
  const svc = {
    getPsychDashboard: vi.fn(() => of({ assessments: { awaiting: 3, myDrafts: 1, finalizedThisMonth: 2 } })),
    listPsychAssessments: vi.fn(() => of(LIST)),
    listPsychAssessmentQueue: vi.fn(() => of(QUEUE)),
    createPsychAssessment: vi.fn(() => of({ id: 'new' })),
    ...api,
  };
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), provideRouter([]),
      { provide: PsychologyService, useValue: svc }, { provide: PSYCH_LIVE_QUEUE, useValue: live }],
  });
  const f = TestBed.createComponent(AssessmentQueue);
  f.detectChanges();
  return { f, svc, el: f.nativeElement as HTMLElement };
}

describe('AssessmentQueue (F-607)', () => {
  it('до F-701 прапор вимкнено: заглушки, жоден запит із ПІБ (черга, перелік карток) не йде', async () => {
    const { f, svc, el } = render(false);
    await f.whenStable(); f.detectChanges();
    expect(el.querySelector('[data-test="queue-stub"]')).not.toBeNull();
    expect(el.querySelector('[data-test="list-stub"]')).not.toBeNull();
    expect(svc.listPsychAssessmentQueue).not.toHaveBeenCalled();
    expect(svc.listPsychAssessments).not.toHaveBeenCalled();
    expect(el.querySelector('[data-test="kpi-awaiting"]')?.textContent?.trim()).toBe('3');
  });

  it('плитки лічильників і картки за кодом PD-0042 без імен', async () => {
    const { f, el } = render(true);
    await f.whenStable(); f.detectChanges();
    expect(el.querySelector('[data-test="kpi-awaiting"]')?.textContent?.trim()).toBe('3');
    expect(el.querySelector('[data-test="list-row"]')?.textContent).toContain('PD-0042');
    expect(el.textContent).not.toContain('НЕ-ПОКАЗУВАТИ');
  });

  it('жива черга (за прапором) показує умовний номер заявки, без ПІБ кандидата й рекрутера', async () => {
    const { f, el } = render(true);
    await f.whenStable(); f.detectChanges();
    const row = el.querySelector('[data-test="queue-row"]');
    expect(row?.textContent).toContain('З-AAAABBBB');
    expect(row?.querySelector('[data-test="queue-overdue"]')).not.toBeNull();
    expect(el.textContent).not.toContain('НЕ-ПОКАЗУВАТИ');
  });

  it('створення картки: fieldset/legend, згода й 409 assessment_exists перечитує чергу', async () => {
    const err = new HttpErrorResponse({ status: 409, error: { code: 'assessment_exists' } });
    const { f, svc, el } = render(true, { createPsychAssessment: vi.fn(() => throwError(() => err)) });
    await f.whenStable(); f.detectChanges();
    (el.querySelector('[data-test="queue-create"]') as HTMLElement).click();
    f.detectChanges();
    expect(el.querySelectorAll('ui-dialog fieldset legend').length).toBe(2);
    (el.querySelector('[data-test="create-submit"]') as HTMLElement).click();
    f.detectChanges();
    expect(svc.createPsychAssessment).toHaveBeenCalledWith(expect.objectContaining({ body: expect.objectContaining({
      applicationId: QUEUE[0].applicationId, consent: { source: 'psychologist_written' }, manualCandidate: null }) }), expect.anything());
    expect(svc.listPsychAssessmentQueue).toHaveBeenCalledTimes(2);
    expect(el.querySelector('ui-dialog')).toBeNull();
  });

  it('тогл psych.assessments вимкнено (404) — нейтральний стан', async () => {
    const { f, el } = render(true, { listPsychAssessments: vi.fn(() => throwError(() => new HttpErrorResponse({ status: 404 }))) });
    await f.whenStable(); f.detectChanges();
    expect(el.querySelector('[data-test="assessments-off"]')).not.toBeNull();
  });
});

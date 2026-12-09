import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PortalService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { QuestionnaireDetail } from './questionnaire-detail';
import { QuestionnaireTemplates } from './questionnaire-common';

const TEMPLATE = { version: 1, sections: [{ id: 'personal', title: 'I. Персональні дані', fields: [{ key: 'birth_place', label: 'Місце народження', type: 'text', required: true }] }] };
const content = (status: string) => ({
  status: { id: 'q1', applicationId: 'a1', candidateId: 'c1', vacancyTitle: 'Менеджер', departmentName: 'Схід', status, sentAt: '2026-12-09T10:00:00Z', openedAt: null, submittedAt: null, verifiedAt: null, transferredAt: null },
  templateVersion: 1, data: { personal: { birth_place: 'Київ' } }, corrections: [{ path: 'personal.birth_place', by: null, at: '2026-12-09T10:00:00Z' }], documents: [], futurePersonId: null,
});

describe('QuestionnaireDetail', () => {
  const api = { getQuestionnaire: vi.fn(), verifyQuestionnaire: vi.fn(), exportQuestionnaire: vi.fn(), markQuestionnaireTransferred: vi.fn(), correctQuestionnaireSection: vi.fn() };
  const ALL = ['portal.questionnaire.read', 'portal.questionnaire.verify', 'portal.questionnaire.export'];

  async function setup(status: string, perms = ALL) {
    Object.values(api).forEach((m) => m.mockReset());
    api.getQuestionnaire.mockReturnValue(of(content(status)));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
      { provide: PortalService, useValue: api }, { provide: QuestionnaireTemplates, useValue: { get: () => of(TEMPLATE) } },
    ] });
    const f = TestBed.createComponent(QuestionnaireDetail);
    f.componentRef.setInput('id', 'q1');
    await f.whenStable();
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('заповнена: показує розділи з позначкою виправлення, «Перевірено» викликає verify; експорту ще немає', async () => {
    const { f, el } = await setup('submitted');
    expect(el.querySelector('[data-test="section-personal"]')!.textContent).toContain('виправлено кадровиком');
    expect(el.querySelector('[data-test="export-xlsx"]')).toBeNull();
    api.verifyQuestionnaire.mockReturnValue(of({}));
    (el.querySelector('[data-test="verify"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.verifyQuestionnaire).toHaveBeenCalledWith({ id: 'q1' });
  });

  it('перевірена: експорт xlsx/json і «Внесено в 1С»', async () => {
    const { f, el } = await setup('verified');
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    api.exportQuestionnaire.mockReturnValue(of(new Blob(['x'])));
    api.markQuestionnaireTransferred.mockReturnValue(of({}));
    (el.querySelector('[data-test="export-json"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.exportQuestionnaire).toHaveBeenCalledWith({ id: 'q1', format: 'json' });
    (el.querySelector('[data-test="transferred"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.markQuestionnaireTransferred).toHaveBeenCalledWith({ id: 'q1' });
  });

  it('без portal.questionnaire.verify кнопок перевірки й виправлення немає', async () => {
    const { el } = await setup('submitted', ['portal.questionnaire.read']);
    expect(el.querySelector('[data-test="verify"]')).toBeNull();
    expect(el.querySelector('[data-test="edit-personal"]')).toBeNull();
  });

  it('виправлення розділу надсилає значення форми', async () => {
    const { f, el } = await setup('submitted');
    (el.querySelector('[data-test="edit-personal"]') as HTMLButtonElement).click();
    await f.whenStable();
    const input = el.querySelector('[data-test="personal.birth_place"]') as HTMLInputElement;
    input.value = 'Львів';
    input.dispatchEvent(new Event('input'));
    api.correctQuestionnaireSection.mockReturnValue(of(content('submitted')));
    (el.querySelector('[data-test="save-correction"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.correctQuestionnaireSection).toHaveBeenCalledWith({ id: 'q1', sectionId: 'personal', body: { data: { birth_place: 'Львів' } } });
  });
});

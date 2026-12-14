import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PortalService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { QuestionnaireDetail } from './questionnaire-detail';
import { QuestionnaireTemplates } from './questionnaire-common';

const TEMPLATE = { version: 1, sections: [{ id: 'personal', title: 'I. Персональні дані', fields: [{ key: 'birth_place', label: 'Місце народження', type: 'text', required: true },
  { key: 'criminal_record', label: 'Чи були судимості', type: 'text' }, { key: 'criminal_details', label: 'Відомості про судимість', type: 'textArea', securityOnly: true }] },
  { id: 'family', title: 'IV. Родина', securityOnly: true, fields: [{ key: 'notes', label: 'Примітки', type: 'text', required: false }] }] };
const content = (status: string, extra: Record<string, unknown> = {}) => ({
  status: { id: 'q1', applicationId: 'a1', candidateId: 'c1', vacancyTitle: 'Менеджер', departmentName: 'Схід', status, sentAt: '2026-12-09T10:00:00Z', openedAt: null, submittedAt: null, verifiedAt: null, transferredAt: null },
  templateVersion: 1, data: { personal: { birth_place: 'Київ' } }, corrections: [{ path: 'personal.birth_place', by: null, at: '2026-12-09T10:00:00Z' }], documents: [], futurePersonId: null,
  futurePersonConflict: false, securitySectionIncluded: false, ...extra,
});

describe('QuestionnaireDetail', () => {
  const api = { getQuestionnaire: vi.fn(), verifyQuestionnaire: vi.fn(), exportQuestionnaire: vi.fn(), markQuestionnaireTransferred: vi.fn(), correctQuestionnaireSection: vi.fn() };
  const templates = { get: vi.fn(() => of(TEMPLATE)) };
  const ALL = ['portal.questionnaire.read', 'portal.questionnaire.verify', 'portal.questionnaire.export'];

  async function setup(status: string, perms = ALL, extra: Record<string, unknown> = {}) {
    Object.values(api).forEach((m) => m.mockReset());
    api.getQuestionnaire.mockReturnValue(of(content(status, extra)));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
      { provide: PortalService, useValue: api }, { provide: QuestionnaireTemplates, useValue: templates },
    ] });
    const f = TestBed.createComponent(QuestionnaireDetail);
    f.componentRef.setInput('id', 'q1');
    await f.whenStable();
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('шаблон — версії анкети', async () => {
    templates.get.mockClear();
    await setup('submitted', ALL, { templateVersion: 2 });
    expect(templates.get).toHaveBeenCalledWith('staff', 2);
  });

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

  it('розділ IV не показується, якщо бекенд його не віддав (немає права СБ)', async () => {
    const { el } = await setup('submitted');
    expect(el.querySelector('[data-test="section-personal"]')).not.toBeNull();
    expect(el.querySelector('[data-test="section-family"]')).toBeNull();
    expect(el.querySelector('[data-test="future-person-conflict"]')).toBeNull();
  });

  it('розділ IV показується з позначкою, коли бекенд його включив', async () => {
    const { el } = await setup('submitted', ALL, { securitySectionIncluded: true, data: { personal: {}, family: { notes: 'x' } } });
    expect(el.querySelector('[data-test="section-family"]')!.textContent).toContain('розділ СБ');
  });

  it('конфлікт ІПН: показує попередження', async () => {
    const { el } = await setup('submitted', ALL, { futurePersonConflict: true });
    expect(el.querySelector('[data-test="future-person-conflict"]')!.textContent).toContain('Можливий дублікат особи');
  });
  it('Q-285: без дозволу СБ поля «Відомості про судимість» немає ні в перегляді, ні у формі виправлення; з дозволом — є', async () => {
    const { f, el } = await setup('submitted', ALL, { data: { personal: { birth_place: 'Київ', criminal_record: 'yes' } } });
    expect(el.querySelector('[data-test="section-personal"]')!.textContent).toContain('Чи були судимості');
    expect(el.textContent).not.toContain('Відомості про судимість');
    (el.querySelector('[data-test="edit-personal"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(el.textContent).not.toContain('Відомості про судимість');
    TestBed.resetTestingModule();
    const sec = await setup('submitted', ALL, { securitySectionIncluded: true, data: { personal: { criminal_record: 'yes', criminal_details: 'Тестовий зміст' } } });
    expect(sec.el.querySelector('[data-test="section-personal"]')!.textContent).toContain('Тестовий зміст');
  });
});

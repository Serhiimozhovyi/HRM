import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PortalService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PersonalSheet, personalSheetSections } from './personal-sheet';
import { QuestionnaireTemplates } from './questionnaire-common';

const TEMPLATE = { version: 3, sections: [
  { id: 'personal', title: 'I. Персональні дані', fields: [
    { key: 'marital_status', label: 'Сімейний стан', type: 'text', personalSheet: true },
    { key: 'criminal_details', label: 'Відомості про судимість', type: 'textArea', securityOnly: true },
    { key: 'criminal_record', label: 'Чи були судимості', type: 'text' }] },
  { id: 'family', title: 'IV. Родина', securityOnly: true, fields: [{ key: 'family', label: 'Члени родини', type: 'text', personalSheet: true }] },
  { id: 'consent', title: 'V. Згода', fields: [{ key: 'benefits', label: 'Пільги', type: 'textArea', personalSheet: true }] }] };

describe('PersonalSheet', () => {
  it('лишає тільки поля листка, без розділу IV і securityOnly', () => {
    const s = personalSheetSections(TEMPLATE.sections as never);
    expect(s.map((x) => x.id)).toEqual(['personal', 'consent']);
    expect(s[0].fields.map((f) => f.key)).toEqual(['marital_status']);
  });

  it('показує проєкцію й версії текстів підпису', async () => {
    const api = { getQuestionnairePersonalSheet: vi.fn(() => of({
      id: 'q1', status: 'submitted', templateVersion: 3,
      data: { personal: { marital_status: 'Одружений' }, consent: { benefits: 'Вигадана пільга' } },
      consent: { templateVersion: 3, signedAt: '2026-12-14T10:00:00Z', noticeVersion: '2026-12-14', ackPersonalDataVersion: '2026-12-14', ackInternalRulesVersion: '2026-12-14' },
    })) };
    const templates = { get: vi.fn(() => of(TEMPLATE)) };
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(['portal.questionnaire.read']),
      { provide: PortalService, useValue: api }, { provide: QuestionnaireTemplates, useValue: templates },
    ] });
    const f = TestBed.createComponent(PersonalSheet);
    f.componentRef.setInput('id', 'q1');
    await f.whenStable();
    const el = f.nativeElement as HTMLElement;
    expect(templates.get).toHaveBeenCalledWith('staff', 3);
    expect(el.querySelector('[data-test="sheet-personal"]')!.textContent).toContain('Одружений');
    expect(el.querySelector('[data-test="sheet-family"]')).toBeNull();
    expect(el.querySelector('[data-test="sheet-signature"]')!.textContent).toContain('2026-12-14');
  });
});

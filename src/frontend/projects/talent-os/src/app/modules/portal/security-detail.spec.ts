import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { PortalService, RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { QuestionnaireTemplates } from './questionnaire-common';
import { SecurityDetail } from './security-detail';

const TEMPLATE = { version: 1, sections: [
  { id: 'personal', title: 'I. Персональні дані', fields: [{ key: 'last_name', label: 'Прізвище', type: 'text' }, { key: 'criminal_record', label: 'Чи були судимості', type: 'text' },
    { key: 'criminal_details', label: 'Відомості про судимість', type: 'textArea', securityOnly: true }] },
  { id: 'family', title: 'IV. Родина й перевірка', securityOnly: true, fields: [{ key: 'verification_consent', label: 'Згода', type: 'checkbox' }] }] };

describe('SecurityDetail', () => {
  const portal = { getQuestionnaireSecuritySection: vi.fn() };
  const recruiting = { listSecurityChecks: vi.fn(), recordSecurityCheck: vi.fn() };

  async function setup(perms = ['portal.questionnaire.security', 'recruiting.security-check.write']) {
    portal.getQuestionnaireSecuritySection.mockReset().mockReturnValue(of({
      id: 'q1', applicationId: 'a1', candidateName: 'Вигаданий Кандидат', vacancyTitle: 'Менеджер', departmentName: 'Схід', status: 'submitted', sectionId: 'family',
      data: { verification_consent: true }, corrections: [], documents: [],
      securityFields: { personal: { criminal_record: 'yes', criminal_details: 'Тестовий зміст судимості' } },
    }));
    recruiting.listSecurityChecks.mockReset().mockReturnValue(of([]));
    recruiting.recordSecurityCheck.mockReset().mockReturnValue(of({}));
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideTestI18n(), provideFakeAuth(perms),
      { provide: PortalService, useValue: portal }, { provide: RecruitingService, useValue: recruiting },
      { provide: QuestionnaireTemplates, useValue: { get: () => of(TEMPLATE) } },
    ] });
    const f = TestBed.createComponent(SecurityDetail);
    f.componentRef.setInput('id', 'q1');
    await f.whenStable();
    return { f, el: f.nativeElement as HTMLElement };
  }
  const set = (el: HTMLElement, sel: string, v: string) => {
    const i = el.querySelector(sel) as HTMLInputElement;
    i.value = v;
    i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input'));
  };

  it('показує лише розділ IV і історію; «умовно» без коментаря не надсилається, з коментарем — надсилається за id заявки', async () => {
    const { f, el } = await setup();
    expect(el.querySelector('[data-test="security-section"]')!.textContent).toContain('IV. Родина й перевірка');
    expect(el.querySelector('h1')!.textContent).toContain('Вигаданий Кандидат');
    expect(portal.getQuestionnaireSecuritySection).toHaveBeenCalledWith({ id: 'q1' });
    expect(recruiting.listSecurityChecks).toHaveBeenCalledWith({ id: 'a1' });
    set(el, '[data-test="conclusion"]', 'conditional');
    (el.querySelector('[data-test="record"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(recruiting.recordSecurityCheck).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Вкажіть коментар');
    set(el, '[data-test="comment"]', 'Уточнити');
    (el.querySelector('[data-test="record"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(recruiting.recordSecurityCheck).toHaveBeenCalledWith({ id: 'a1', body: { conclusion: 'conditional', comment: 'Уточнити' } });
  });

  it('без recruiting.security-check.write форми висновку немає', async () => {
    const { el } = await setup(['portal.questionnaire.security']);
    expect(el.querySelector('[data-test="record"]')).toBeNull();
  });

  it('F-103/1: стартове рішення порожнє — без вибору висновку запиту немає; коментар із пробілів для «не рекомендовано» блокує запис', async () => {
    const { f, el } = await setup();
    expect((el.querySelector('[data-test="conclusion"]') as HTMLSelectElement).value).toBe('');
    (el.querySelector('[data-test="record"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(recruiting.recordSecurityCheck).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Оберіть висновок');
    set(el, '[data-test="conclusion"]', 'not_recommended');
    set(el, '[data-test="comment"]', '   ');
    (el.querySelector('[data-test="record"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(recruiting.recordSecurityCheck).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Вкажіть коментар');
  });
  it('Q-285: показує відомості про судимість з розділу I, але не інші поля розділу I', async () => {
    const { el } = await setup();
    const box = el.querySelector('[data-test="security-fields-personal"]')!;
    expect(box.textContent).toContain('Тестовий зміст судимості');
    expect(box.textContent).not.toContain('Прізвище');
  });
});

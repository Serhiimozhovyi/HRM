import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { PublicQuestionnaireService } from 'portal-api';
import { of, throwError } from 'rxjs';
import { provideTestI18n } from '../../testing/test-providers';
import { FormPage } from './form-page';

const TEMPLATE = {
  version: 1,
  sections: [
    { id: 'personal', title: 'I. Персональні дані', fields: [
      { key: 'last_name', label: 'Прізвище', type: 'text', required: true },
      { key: 'passport_type', label: 'Документ', type: 'select', required: true, options: [{ value: 'id_card', label: 'ID' }, { value: 'paper', label: 'Книжечка' }] },
    ] },
    { id: 'documents', title: 'Документи', fields: [], documents: [
      { code: 'id_card', label: 'ID-картка', requiredWhen: { field: 'passport_type', value: 'id_card', section: 'personal' } },
      { code: 'tax_id', label: 'РНОКПП', required: true },
    ] },
  ],
};

describe('FormPage', () => {
  const api = {
    getQuestionnaireTemplate: vi.fn(), getPublicQuestionnaire: vi.fn(), saveQuestionnaireSection: vi.fn(),
    submitQuestionnaire: vi.fn(), closeQuestionnaireSession: vi.fn(),
  };

  async function setup(q: Record<string, unknown> = {}) {
    Object.values(api).forEach((m) => m.mockReset());
    api.getQuestionnaireTemplate.mockReturnValue(of(TEMPLATE));
    api.getPublicQuestionnaire.mockReturnValue(of({ status: 'opened', editable: true, templateVersion: 1, data: { personal: { last_name: 'Шевченко' } }, documents: [], sessionExpiresAt: '', ...q }));
    api.saveQuestionnaireSection.mockReturnValue(of({ sectionId: 'personal', savedAt: '' }));
    api.closeQuestionnaireSession.mockReturnValue(of(undefined));
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), { provide: PublicQuestionnaireService, useValue: api }] });
    const f = TestBed.createComponent(FormPage);
    await f.whenStable();
    return { f, el: f.nativeElement as HTMLElement };
  }
  const set = (el: HTMLElement, sel: string, v: string) => {
    const i = el.querySelector(sel) as HTMLInputElement;
    i.value = v;
    i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input'));
  };

  it('бере шаблон тієї версії, за якою видано анкету (v1 лишається v1)', async () => {
    await setup({ templateVersion: 1 });
    expect(api.getQuestionnaireTemplate).toHaveBeenCalledWith({ version: 1 });
    TestBed.resetTestingModule();
    await setup({ templateVersion: 2 });
    expect(api.getQuestionnaireTemplate).toHaveBeenCalledWith({ version: 2 });
  });

  it('будує форму зі шаблону й підставляє збережені дані', async () => {
    const { el } = await setup();
    expect((el.querySelector('[data-test="personal.last_name"]') as HTMLInputElement).value).toBe('Шевченко');
    expect(el.textContent).toContain('Крок 1 з 2');
  });

  it('«Зберегти й далі» зберігає лише видимі непорожні поля розділу і переходить далі', async () => {
    const { f, el } = await setup();
    set(el, '[data-test="personal.passport_type"]', 'id_card');
    (el.querySelector('[data-test="next"]') as HTMLButtonElement).click();
    await f.whenStable();
    await f.whenStable();
    expect(api.saveQuestionnaireSection).toHaveBeenCalledWith({ sectionId: 'personal', body: { data: { last_name: 'Шевченко', passport_type: 'id_card' } } });
    expect(el.querySelector('[data-test="section-documents"]')).not.toBeNull();
    // ID-картка обов'язкова через тип документа в розділі I
    expect(el.querySelector('[data-test="kind-id_card"]')!.textContent).toContain('обов\'язково');
  });

  it('помилки бекенду при надсиланні показуються у зведенні, перехід до розділу з помилкою', async () => {
    const { f, el } = await setup();
    api.submitQuestionnaire.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400, error: { code: 'validation', errors: { 'personal.passport_type': ['Заповніть поле «Документ»'] } } })));
    (el.querySelector('[data-test="step-documents"]') as HTMLButtonElement).click();
    await f.whenStable();
    (el.querySelector('[data-test="submit"]') as HTMLButtonElement).click();
    await f.whenStable();
    (el.querySelector('[data-test="confirm-submit"]') as HTMLButtonElement).click();
    await f.whenStable();
    await f.whenStable();
    expect(el.querySelector('[data-test="problems"]')!.textContent).toContain('Заповніть поле «Документ»');
    expect(el.querySelector('[data-test="section-personal"]')).not.toBeNull();
  });

  it('після надсилання (editable=false) показує подяку без форми; вихід закриває сесію', async () => {
    const { f, el } = await setup({ editable: false, status: 'submitted' });
    expect(el.querySelector('[data-test="done"]')).not.toBeNull();
    expect(el.querySelector('form, [data-test="next"]')).toBeNull();
    const nav = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    (el.querySelector('[data-test="logout"]') as HTMLButtonElement).click();
    await f.whenStable();
    expect(api.closeQuestionnaireSession).toHaveBeenCalled();
    expect(nav).toHaveBeenCalledWith('/bye');
  });

  it('прострочена сесія (401 при завантаженні) — повідомлення відкрити посилання знову', async () => {
    Object.values(api).forEach((m) => m.mockReset());
    api.getQuestionnaireTemplate.mockReturnValue(of(TEMPLATE));
    api.getPublicQuestionnaire.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 401 })));
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), { provide: PublicQuestionnaireService, useValue: api }] });
    const f = TestBed.createComponent(FormPage);
    await f.whenStable();
    expect(f.nativeElement.querySelector('[data-test="expired"]')).not.toBeNull();
  });
});

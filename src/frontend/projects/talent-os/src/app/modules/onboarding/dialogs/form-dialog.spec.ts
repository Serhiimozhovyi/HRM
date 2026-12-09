import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { FormDialog } from './form-dialog';

const form = {
  code: 'employee-7', version: 1, title: 'Анкета працівника: перший тиждень', respondent: 'employee',
  questions: [
    { key: 'duties_clear', text: 'Мої обов’язки зрозумілі', type: 'scale5', required: true },
    { key: 'blockers', text: 'Що заважає працювати', type: 'text', required: true },
    { key: 'comment', text: 'Коментар', type: 'text', required: false },
  ],
};

describe('FormDialog', () => {
  const submit = vi.fn(() => of({}));
  function open(onPaper: boolean) {
    submit.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), { provide: OnboardingService, useValue: { getOnboardingForm: () => of(form), submitOnboardingResponse: submit } }],
    });
    const fixture = TestBed.createComponent(FormDialog);
    fixture.componentRef.setInput('checkpointId', 'cp7');
    fixture.componentRef.setInput('formCode', 'employee-7');
    fixture.componentRef.setInput('onPaper', onPaper);
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const send = (el: HTMLElement) => (el.querySelector('[data-test="form-submit"]') as HTMLButtonElement).click();

  it('вимагає обов’язкові відповіді й надсилає шкалу числом, текст рядком', async () => {
    const { fixture, el } = open(false);
    await fixture.whenStable();
    expect(el.textContent).toContain('Анкета працівника: перший тиждень');
    send(el);
    await fixture.whenStable();
    expect(submit).not.toHaveBeenCalled();
    expect(el.querySelectorAll('.err').length).toBe(2);

    (el.querySelectorAll('[data-test="q-duties_clear"] input')[3] as HTMLInputElement).dispatchEvent(new Event('change'));
    const text = el.querySelector('[data-test="q-blockers"] textarea') as HTMLTextAreaElement;
    text.value = 'Немає'; text.dispatchEvent(new Event('input'));
    send(el);
    await fixture.whenStable();
    expect(submit).toHaveBeenCalledWith({ id: 'cp7', body: { formCode: 'employee-7', answers: { duties_clear: 4, blockers: 'Немає' }, comment: null, onPaper: false } });
  });

  it('паперовий режим: показує позначку й надсилає onPaper = true', async () => {
    const { fixture, el } = open(true);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="paper-note"]')).not.toBeNull();
    (el.querySelectorAll('[data-test="q-duties_clear"] input')[0] as HTMLInputElement).dispatchEvent(new Event('change'));
    const text = el.querySelector('[data-test="q-blockers"] textarea') as HTMLTextAreaElement;
    text.value = 'Все добре'; text.dispatchEvent(new Event('input'));
    send(el);
    await fixture.whenStable();
    expect(submit).toHaveBeenCalledWith({ id: 'cp7', body: expect.objectContaining({ onPaper: true }) });
  });
});

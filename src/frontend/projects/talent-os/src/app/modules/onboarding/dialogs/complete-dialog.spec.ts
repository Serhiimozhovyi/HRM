import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { task } from '../../../../testing/onboarding-fixtures';
import { CompleteDialog } from './complete-dialog';

describe('CompleteDialog', () => {
  const complete = vi.fn(() => of(task({ status: 'done' })));
  const upload = vi.fn(() => of(task({ fileId: 'f1' })));

  function open(category: string) {
    complete.mockClear(); upload.mockClear();
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), { provide: OnboardingService, useValue: { completeOnboardingTask: complete, uploadOnboardingTaskFile: upload } }],
    });
    const fixture = TestBed.createComponent(CompleteDialog);
    fixture.componentRef.setInput('taskId', 't1');
    fixture.componentRef.setInput('title', 'Обліковий запис');
    fixture.componentRef.setInput('category', category);
    const done = vi.fn();
    fixture.componentInstance.done.subscribe(done);
    return { fixture, el: fixture.nativeElement as HTMLElement, done };
  }
  const click = (el: HTMLElement) => (el.querySelector('[data-test="complete-confirm"]') as HTMLButtonElement).click();
  const type = (el: HTMLElement, sel: string, v: string) => {
    const i = el.querySelector(sel) as HTMLInputElement;
    i.value = v; i.dispatchEvent(new Event('input'));
  };

  it('задача «обліковий запис» не закривається без коректного робочого email', async () => {
    const { fixture, el, done } = open('account');
    await fixture.whenStable();
    click(el);
    await fixture.whenStable();
    expect(complete).not.toHaveBeenCalled();
    expect(el.textContent).toContain("Обов'язкове поле");

    type(el, '[data-test="work-email"]', 'not-an-email');
    click(el);
    await fixture.whenStable();
    expect(complete).not.toHaveBeenCalled();
    expect(el.textContent).toContain('коректний email');

    type(el, '[data-test="work-email"]', 'nc@agro.example.test');
    type(el, '[data-test="complete-comment"]', 'Створено');
    click(el);
    await fixture.whenStable();
    expect(complete).toHaveBeenCalledWith({ id: 't1', body: { comment: 'Створено', fileId: null, workEmail: 'nc@agro.example.test' } });
    expect(done).toHaveBeenCalled();
  });

  it('звичайна задача: без поля email; файл спершу прикріплюється, потім задача закривається з його id', async () => {
    const { fixture, el } = open('equipment');
    await fixture.whenStable();
    expect(el.querySelector('[data-test="work-email"]')).toBeNull();
    const file = new File(['x'], 'akt.pdf', { type: 'application/pdf' });
    const input = el.querySelector('[data-test="complete-file"]') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [file] });
    input.dispatchEvent(new Event('change'));
    click(el);
    await fixture.whenStable();
    expect(upload).toHaveBeenCalledWith({ id: 't1', body: { file } });
    expect(complete).toHaveBeenCalledWith({ id: 't1', body: { comment: null, fileId: 'f1', workEmail: null } });
  });

  it('пункт-документ: паперовий оригінал можна позначити, але не у власній справі', async () => {
    const { fixture, el } = open('hr_document');
    await fixture.whenStable();
    expect(el.querySelector('[data-test="complete-paper"]')).toBeNull();
    fixture.componentRef.setInput('documentRequired', true);
    await fixture.whenStable();
    (el.querySelector('[data-test="complete-paper"]') as HTMLInputElement).click();
    click(el);
    expect(complete).toHaveBeenCalledWith({ id: 't1', body: { comment: null, fileId: null, workEmail: null, paperOriginal: true } });
    fixture.componentRef.setInput('ownCase', true);
    await fixture.whenStable();
    expect(el.querySelector('[data-test="complete-paper"]')).toBeNull();
  });
});

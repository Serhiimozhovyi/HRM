import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OffboardingService, OnboardingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { exitForm, interviews, myExit } from '../../../../testing/offboarding-fixtures';
import { MyExit } from './my-exit';

describe('MyExit', () => {
  const submit = vi.fn();
  const api = (get: () => unknown) => ({
    getMyExit: get, getExitForm: () => of(exitForm), submitMyExitInterview: submit,
  });

  beforeEach(() => submit.mockReset());

  async function setup(get: () => unknown) {
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['offboarding.my-exit', 'offboarding.interview.respond', 'onboarding.task.complete']),
        { provide: OffboardingService, useValue: api(get) },
        { provide: OnboardingService, useValue: { completeOnboardingTask: vi.fn(() => of({})), uploadOnboardingTaskFile: vi.fn() } }],
    });
    const fixture = TestBed.createComponent(MyExit);
    await fixture.whenStable();
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }

  it('показує останній день, власні пункти й анкету; причини й анкети керівника немає', async () => {
    const { el } = await setup(() => of(myExit()));
    expect(el.querySelector('[data-test="my-last-day"]')?.textContent).toContain('30.12.2026');
    expect(el.querySelector('[data-test="my-tasks"]')?.textContent).toContain('Передати свої задачі й файли керівнику');
    expect(el.querySelector('[data-test="my-task-complete"]')).not.toBeNull();
    expect(el.querySelector('[data-test="exit-form-exit-leaver"]')).not.toBeNull();
    expect(el.querySelector('[data-test="my-decline"]')).not.toBeNull();
    expect(el.textContent).not.toContain('Рекомендація керівника');
    expect(el.textContent).not.toContain('Анкета керівника');
    expect(el.querySelector('[data-test="my-contact"]')).not.toBeNull();
  });

  it('анкета: обов’язкові питання перевіряються, відповідь іде одним викликом; після подачі — подяка без форми', async () => {
    submit.mockReturnValue(of(myExit({ interviewOpen: false, interviews: interviews([{ submitted: true, mode: 'self', submittedAt: '2026-12-20T08:00:00Z' }]).slice(0, 1) })));
    const { fixture, el } = await setup(() => of(myExit()));
    (el.querySelector('[data-test="my-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(submit).not.toHaveBeenCalled();
    expect(el.querySelectorAll('[role="alert"]').length).toBe(3);

    const reason = el.querySelector('[data-test="reason-main_reason"]') as HTMLSelectElement;
    reason.value = 'salary'; reason.dispatchEvent(new Event('change'));
    (el.querySelectorAll('[data-test="q-pay"] input')[3] as HTMLInputElement).dispatchEvent(new Event('change'));
    (el.querySelectorAll('[data-test="q-recommend"] input')[1] as HTMLInputElement).dispatchEvent(new Event('change'));
    // «Коментар» уже є серед питань анкети — другого поля з такою назвою немає.
    expect(el.querySelector('[data-test="my-comment"]')).toBeNull();
    await fixture.whenStable();
    (el.querySelector('[data-test="my-submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(submit).toHaveBeenCalledWith({ body: { answers: { main_reason: 'salary', pay: 4, recommend: false }, comment: null, declined: false } });
    expect(el.querySelector('[data-test="my-thanks"]')).not.toBeNull();
    expect(el.querySelector('[data-test="exit-form-exit-leaver"]')).toBeNull();
    expect(el.querySelector('[data-test="my-interview-state"]')?.textContent).toContain('заповнено');
  });

  it('відмова від анкети фіксується підтвердженням', async () => {
    submit.mockReturnValue(of(myExit({ interviewOpen: false, interviews: [{ ...interviews()[0], submitted: true, declined: true }] })));
    const { fixture, el } = await setup(() => of(myExit()));
    (el.querySelector('[data-test="my-decline"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (document.querySelector('[data-test="reason-confirm"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(submit).toHaveBeenCalledWith({ body: { answers: {}, comment: null, declined: true } });
    expect(el.querySelector('[data-test="my-thanks"]')?.textContent).toContain('Відмову зафіксовано');
  });

  it('після останнього дня анкета закрита; без справи (404) — порожній стан', async () => {
    const closed = await setup(() => of(myExit({ status: 'separated', interviewOpen: false })));
    expect(closed.el.querySelector('[data-test="my-closed"]')).not.toBeNull();
    expect(closed.el.querySelector('[data-test="my-task-complete"]')).toBeNull();
    TestBed.resetTestingModule();
    const none = await setup(() => throwError(() => new HttpErrorResponse({ status: 404 })));
    expect(none.el.querySelector('[data-test="my-none"]')).not.toBeNull();
  });
});

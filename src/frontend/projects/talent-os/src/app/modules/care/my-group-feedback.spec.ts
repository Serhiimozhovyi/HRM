import { TestBed } from '@angular/core/testing';
import { PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { MyGroupFeedback } from './my-group-feedback';

const item = (id: string, commentsEnabled: boolean) => ({
  eventId: id, kind: 'training', title: 'Тестовий тренінг', startsAt: '2026-12-10T08:00:00Z', format: 'online', closesAt: '2026-12-17T08:00:00Z', commentsEnabled,
});

describe('MyGroupFeedback', () => {
  async function setup(list: () => unknown, submit = vi.fn(() => of(undefined))) {
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']),
        { provide: UiToastService, useValue: { success: vi.fn() } },
        { provide: PsychologyService, useValue: { listMyPsychGroupFeedback: list, submitPsychGroupFeedback: submit } }],
    });
    const fixture = TestBed.createComponent(MyGroupFeedback);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement, submit };
  }

  it('надсилає оцінку й коментар лише після вибору оцінки, потім прибирає форму', async () => {
    const { fixture, el, submit } = await setup(() => of([item('e1', true)]));
    const send = el.querySelector<HTMLButtonElement>('[data-test="feedback-submit"]')!;
    expect(send.disabled).toBe(true);
    el.querySelector<HTMLButtonElement>('[data-test="score-4"]')!.click();
    const text = el.querySelector<HTMLTextAreaElement>('[data-test="feedback-text"]')!;
    text.value = ' Корисно ';
    text.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    expect(send.disabled).toBe(false);
    send.click();
    await fixture.whenStable();
    expect(submit).toHaveBeenCalledWith({ body: { eventId: 'e1', score: 4, comment: 'Корисно' } });
    expect(el.querySelector('[data-test="feedback-form"]')).toBeNull();
  });

  it('без дозволу на коментарі поля немає й коментар не надсилається', async () => {
    const { fixture, el, submit } = await setup(() => of([item('e2', false)]));
    expect(el.querySelector('[data-test="feedback-text"]')).toBeNull();
    el.querySelector<HTMLButtonElement>('[data-test="score-2"]')!.click();
    await fixture.whenStable();
    el.querySelector<HTMLButtonElement>('[data-test="feedback-submit"]')!.click();
    expect(submit).toHaveBeenCalledWith({ body: { eventId: 'e2', score: 2, comment: null } });
  });

  it('тогл вимкнено (404) — блок не показується', async () => {
    const { el } = await setup(() => throwError(() => ({ status: 404 })));
    expect(el.querySelector('[data-test="feedback-form"]')).toBeNull();
  });
});

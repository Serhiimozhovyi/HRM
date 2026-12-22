import { TestBed } from '@angular/core/testing';
import { HrRequestPayReviewDto, HrRequestsService } from 'api';
import { of } from 'rxjs';
import { UiToastService } from 'ui';
import { hrCard } from '../../../testing/hr-request-fixtures';
import { provideTestI18n } from '../../../testing/test-providers';
import { PayReview } from './pay-review';

const review = (over: Partial<HrRequestPayReviewDto> = {}): HrRequestPayReviewDto => ({ state: 'pending', byName: null, at: null, comment: null, canReview: true, ...over });

async function mount(payReview: HrRequestPayReviewDto | null) {
  const next = hrCard({ payReview: review({ state: 'confirmed' }) });
  const api = { reviewHrRequestPay: vi.fn(() => of(next)) };
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), { provide: HrRequestsService, useValue: api }, { provide: UiToastService, useValue: { success: vi.fn(), error: vi.fn() } }],
  });
  const f = TestBed.createComponent(PayReview);
  f.componentRef.setInput('card', hrCard({ typeCode: 'transfer', payReview }));
  const reviewed = vi.fn();
  f.componentInstance.reviewed.subscribe(reviewed);
  await f.whenStable();
  return { f, el: f.nativeElement as HTMLElement, api, reviewed, next };
}

describe('PayReview (БВ-2)', () => {
  it('нічого не показує, коли перевірка не потрібна', async () => {
    const { el } = await mount(null);
    expect(el.querySelector('[data-test="pay-review"]')).toBeNull();
  });

  it('керівник бачить стан без кнопок', async () => {
    const { el } = await mount(review({ canReview: false }));
    expect(el.textContent).toContain('Чекає на C&B');
    expect(el.querySelector('button')).toBeNull();
  });

  it('C&B підтверджує оклад, картка оновлюється', async () => {
    const { el, api, reviewed, next } = await mount(review());
    el.querySelector<HTMLButtonElement>('[data-test="pay-review-confirm"]')!.click();
    expect(api.reviewHrRequestPay).toHaveBeenCalledWith({ id: 'r1', body: { confirm: true, comment: null } }, expect.anything());
    expect(reviewed).toHaveBeenCalledWith(next);
  });

  it('незгода без пояснення не надсилається', async () => {
    const { f, el, api } = await mount(review());
    el.querySelector<HTMLButtonElement>('[data-test="pay-review-decline"]')!.click();
    await f.whenStable();
    expect(api.reviewHrRequestPay).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Поясніть, чому не погоджуєте оклад');
  });
});

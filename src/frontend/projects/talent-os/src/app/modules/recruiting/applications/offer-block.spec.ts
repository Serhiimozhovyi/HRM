import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OfferDto, OfferViewDto, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { OfferBlock } from './offer-block';

const offer = (o: Partial<OfferDto> = {}): OfferDto => ({
  id: 'o1', applicationId: 'app1', version: 1, status: 'draft', positionName: 'Менеджер з продажу', departmentId: 'd1',
  startDate: '2027-01-11', salaryAmount: null, salaryCurrency: 'UAH', salaryVisible: false, salaryFilled: true, probationMonths: 3,
  conditions: 'Графік 5/2', respondBy: null, createdBy: null, createdAt: '2026-12-14T10:00:00Z', updatedAt: null, cancelledAt: null,
  rowVersion: 7, ...o,
});

const view = (o: Partial<OfferViewDto> = {}): OfferViewDto => ({
  current: offer(), versions: [offer()], canEdit: true, salaryVisible: false, defaultPositionName: 'Менеджер з продажу', departmentName: 'Схід', ...o,
});

function render(v: OfferViewDto | 'missing', save = vi.fn(() => of(offer()))) {
  const getOffer = vi.fn(() => (v === 'missing' ? throwError(() => new HttpErrorResponse({ status: 404 })) : of(v)));
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(['recruiting.offer.read', 'recruiting.offer.write']),
      { provide: RecruitingService, useValue: { getOffer, saveOffer: save, cancelOffer: vi.fn(() => of(offer({ status: 'cancelled' }))) } }],
  });
  const f = TestBed.createComponent(OfferBlock);
  f.componentRef.setInput('applicationId', 'app1');
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, save, getOffer };
}

describe('OfferBlock (офер, PR 1)', () => {
  it('рекрутер без права на оклад бачить «прихований» і не надсилає суму (Q-302)', () => {
    const { el, save } = render(view());
    expect(el.querySelector('[data-test="offer-salary"]')).toBeNull();
    expect((el.querySelector('[data-test="offer-salary-hidden"]') as HTMLInputElement).value).toContain('прихований');
    (el.querySelector('[data-test="offer-save"]') as HTMLElement).click();
    expect(save).toHaveBeenCalledWith(expect.objectContaining({
      id: 'app1', body: expect.objectContaining({ salaryAmount: null, clearSalary: false, probationMonths: 3, rowVersion: 7 }),
    }));
  });

  it('з правом на оклад — поле суми', () => {
    const { el } = render(view({ salaryVisible: true, current: offer({ salaryVisible: true, salaryAmount: 45000 }) }));
    expect((el.querySelector('[data-test="offer-salary"]') as HTMLInputElement).value).toBe('45000');
  });

  it('без права редагування — лише перегляд', () => {
    const { el } = render(view({ canEdit: false }));
    expect(el.querySelector('form')).toBeNull();
    expect(el.querySelector('[data-test="offer-salary-text"]')?.textContent).toContain('прихований');
  });

  it('тогл вимкнено (404) — блоку немає', () => {
    const { el } = render('missing');
    expect(el.querySelector('[data-test="offer-block"]')).toBeNull();
  });

  it('попередні версії показано окремо', () => {
    const { el } = render(view({
      current: offer({ version: 2 }), versions: [offer({ version: 2 }), offer({ id: 'o0', version: 1, status: 'cancelled' })],
    }));
    expect(el.querySelectorAll('[data-test="offer-old-version"]').length).toBe(1);
    expect(el.querySelector('[data-test="offer-version"]')?.textContent).toContain('Версія 2');
  });
});

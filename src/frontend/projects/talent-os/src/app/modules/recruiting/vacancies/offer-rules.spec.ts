import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OfferRulesDto, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { OfferRules } from './offer-rules';

const rules = (o: Partial<OfferRulesDto> = {}): OfferRulesDto => ({ departmentId: 'd1', departmentName: 'Схід', hrbpApproval: false, inherited: false, offerRequired: true, canEdit: true, ...o });

function render(r: OfferRulesDto | null, setOfferRules = vi.fn((): unknown => of(rules({ hrbpApproval: true })))) {
  const getOfferRules = vi.fn(() => (r ? of(r) : throwError(() => new HttpErrorResponse({ status: 404 }))));
  TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: RecruitingService, useValue: { getOfferRules, setOfferRules } }] });
  const f = TestBed.createComponent(OfferRules);
  f.componentRef.setInput('vacancyId', 'v1');
  f.detectChanges();
  return { el: f.nativeElement as HTMLElement, setOfferRules };
}

describe('OfferRules (Q-300)', () => {
  it('HR-адміністратор вмикає погодження HRBP', () => {
    const { el, setOfferRules } = render(rules());
    const box = el.querySelector('[data-test="offer-rules-hrbp"]') as HTMLInputElement;
    box.click();
    expect(setOfferRules).toHaveBeenCalledWith({ id: 'v1', body: { hrbpApproval: true, offerRequired: true } });
  });

  it('вимкнення блоку «Прийнятий» не чіпає правила HRBP', () => {
    const { el, setOfferRules } = render(rules({ hrbpApproval: true }));
    (el.querySelector('[data-test="offer-rules-required"]') as HTMLInputElement).click();
    expect(setOfferRules).toHaveBeenCalledWith({ id: 'v1', body: { hrbpApproval: true, offerRequired: false } });
  });

  it('без права редагування — лише текст', () => {
    const { el } = render(rules({ canEdit: false, hrbpApproval: true }));
    expect(el.querySelector('input')).toBeNull();
    expect(el.querySelector('[data-test="offer-rules-hrbp-on"]')).not.toBeNull();
  });

  it('помилка збереження повертає прапорець; тогл вимкнено — рядка немає', () => {
    const { el } = render(rules(), vi.fn((): unknown => throwError(() => new HttpErrorResponse({ status: 409 }))) as never);
    const box = el.querySelector('[data-test="offer-rules-hrbp"]') as HTMLInputElement;
    box.click();
    expect(box.checked).toBe(false);
    TestBed.resetTestingModule();
    expect(render(null).el.querySelector('[data-test="offer-rules"]')).toBeNull();
  });
});

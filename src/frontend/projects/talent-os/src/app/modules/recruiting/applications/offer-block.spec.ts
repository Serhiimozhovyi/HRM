import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { OfferDto, OfferStepDto, OfferViewDto, RecruitingService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { OfferBlock } from './offer-block';

const offer = (o: Partial<OfferDto> = {}): OfferDto => ({
  id: 'o1', applicationId: 'app1', version: 1, status: 'draft', positionName: 'Менеджер з продажу', departmentId: 'd1',
  startDate: '2027-01-11', salaryAmount: null, salaryCurrency: 'UAH', salaryVisible: false, salaryFilled: true, probationMonths: 3,
  conditions: 'Графік 5/2', respondBy: '2027-01-05', createdBy: null, createdAt: '2026-12-14T10:00:00Z', updatedAt: null, cancelledAt: null, submittedAt: null, decidedAt: null, sentAt: null, letterNumber: 0,
  respondedAt: null, declineReason: null,
  rowVersion: 7, ...o,
});

const step = (o: Partial<OfferStepDto> = {}): OfferStepDto => ({
  id: 's1', offerId: 'o1', kind: 'salary', status: 'pending', decidedByName: null, decidedAt: null, comment: null, canDecide: false, bySalaryAuthor: false, ...o,
});

const view = (o: Partial<OfferViewDto> = {}): OfferViewDto => ({
  current: offer(), versions: [offer()], steps: [], canEdit: true, canSubmit: true, canSend: false, canRespond: false, canCancel: true, salaryVisible: false, defaultPositionName: 'Менеджер з продажу', departmentName: 'Схід', letterStatus: null, canSetSalary: false, awaitsSalary: false, salaryAuthor: null, ...o,
});

function render(v: OfferViewDto | 'missing', save = vi.fn(() => of(offer())), hasEmail = true) {
  const getOffer = vi.fn(() => (v === 'missing' ? throwError(() => new HttpErrorResponse({ status: 404 })) : of(v)));
  const submitOffer = vi.fn(() => of(offer({ status: 'on_approval' })));
  const decideOffer = vi.fn(() => of(offer()));
  const previewOfferLetter = vi.fn(() => of({ subject: 'Пропозиція роботи', body: 'Оклад: прихований', candidateHasEmail: hasEmail, lettersEnabled: true, salaryVisible: false, canSendLetter: hasEmail }));
  const sendOffer = vi.fn(() => of(offer({ status: 'sent' })));
  const respondOffer = vi.fn(() => of(offer({ status: 'accepted' })));
  const cancelOffer = vi.fn(() => of(offer({ status: 'cancelled' })));
  const setOfferSalary = vi.fn(() => of(offer()));
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideFakeAuth(['recruiting.offer.read', 'recruiting.offer.write']),
      { provide: RecruitingService, useValue: { getOffer, saveOffer: save, submitOffer, decideOffer, cancelOffer, previewOfferLetter, sendOffer, respondOffer, setOfferSalary } }],
  });
  const f = TestBed.createComponent(OfferBlock);
  f.componentRef.setInput('applicationId', 'app1');
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, save, getOffer, submitOffer, decideOffer, cancelOffer, sendOffer, respondOffer, setOfferSalary };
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

  it('неповну чернетку не подати: названо, чого бракує, і хто вносить оклад', () => {
    const { el } = render(view({ current: offer({ salaryFilled: false, respondBy: null }), awaitsSalary: true }));
    expect((el.querySelector('[data-test="offer-submit"]') as HTMLButtonElement).disabled).toBe(true);
    expect(el.querySelector('[data-test="offer-missing-fields"]')!.textContent).toContain('оклад, строк відповіді кандидата');
    expect(el.textContent).toContain('Оклад вносить C&B');
    expect(el.querySelector('[data-test="offer-awaits-salary"]')!.textContent).toContain('Чекає окладу від C&B');
  });

  it('після зміни етапу найму офер перечитується', () => {
    const { f, getOffer } = render(view());
    f.componentRef.setInput('stage', 'hired');
    f.detectChanges();
    expect(getOffer).toHaveBeenCalledTimes(2);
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

  const $ = (el: HTMLElement, id: string) => el.querySelector<HTMLElement>(`[data-test="${id}"]`);

  it('подання: лише збережена чернетка й етап «Офер»', () => {
    const a = render(view());
    const box = $(a.el, 'offer-conditions') as HTMLTextAreaElement;
    box.value = 'Нові умови'; box.dispatchEvent(new Event('input')); a.f.detectChanges();
    expect(($(a.el, 'offer-submit') as HTMLButtonElement).disabled).toBe(true);
    expect($(a.el, 'offer-submit-dirty')).not.toBeNull();
    $(a.el, 'offer-save')!.click(); a.f.detectChanges();
    $(a.el, 'offer-submit')!.click();
    expect(a.submitOffer).toHaveBeenCalledWith({ id: 'app1', body: { rowVersion: 7 } });
    TestBed.resetTestingModule();
    const b = render(view({ canSubmit: false }));
    expect(($(b.el, 'offer-submit') as HTMLButtonElement).disabled).toBe(true);
    expect($(b.el, 'offer-submit-stage')).not.toBeNull();
  });

  it('погоджувач: повернення лише з коментарем, погодження — без', () => {
    const { f, el, decideOffer } = render(view({
      canEdit: false, canSubmit: false, canCancel: false, current: offer({ status: 'on_approval' }),
      steps: [step({ canDecide: true }), step({ id: 's2', kind: 'manager', status: 'approved', decidedByName: 'Керівник', decidedAt: '2026-12-22T10:00:00Z' })],
    }));
    expect($(el, 'offer-step-manager')?.textContent).toContain('Керівник');
    expect(el.querySelectorAll('[data-test="offer-decision"]').length).toBe(1);
    const back = $(el, 'offer-return') as HTMLButtonElement;
    expect(back.disabled).toBe(true);
    const box = $(el, 'offer-decision-comment') as HTMLTextAreaElement;
    box.value = ' Уточніть строк '; box.dispatchEvent(new Event('input')); f.detectChanges();
    expect(back.disabled).toBe(false);
    back.click();
    expect(decideOffer).toHaveBeenCalledWith({ id: 'app1', body: { stepId: 's1', approve: false, comment: 'Уточніть строк' } });
  });

  it('чужий крок — без кнопок; скасування — з підтвердженням', () => {
    const { f, el, cancelOffer } = render(view({ canEdit: false, current: offer({ status: 'on_approval' }), steps: [step()] }));
    expect($(el, 'offer-decision')).toBeNull();
    $(el, 'offer-cancel')!.click(); f.detectChanges();
    expect(cancelOffer).not.toHaveBeenCalled();
    $(el, 'offer-cancel-yes')!.click();
    expect(cancelOffer).toHaveBeenCalledWith({ id: 'app1' });
  });

  it('коментар повернення видно біля чинної й у попередній версії', () => {
    const steps = [step({ status: 'rejected', comment: 'Дата зарано', decidedAt: '2026-12-22T10:00:00Z' })];
    const a = render(view({ current: offer({ status: 'returned' }), steps }));
    expect($(a.el, 'offer-step-comment')?.textContent).toContain('Дата зарано');
    TestBed.resetTestingModule();
    const b = render(view({ current: offer({ id: 'o2', version: 2 }), versions: [offer({ id: 'o2', version: 2 }), offer({ status: 'returned' })], steps }));
    expect($(b.el, 'offer-steps')).toBeNull();
    expect($(b.el, 'offer-old-version')?.textContent).toContain('Дата зарано');
  });

  it('надсилання: спершу перегляд листа з «прихований»; без email — лише «передано особисто»', () => {
    const v = view({ canEdit: false, canSend: true, current: offer({ status: 'approved' }) });
    const a = render(v);
    expect($(a.el, 'offer-send-letter')).toBeNull();
    $(a.el, 'offer-letter-open')!.click(); a.f.detectChanges();
    expect($(a.el, 'offer-letter')?.textContent).toContain('прихований');
    $(a.el, 'offer-send-letter')!.click();
    expect(a.sendOffer).toHaveBeenCalledWith({ id: 'app1', body: { sendLetter: true, rowVersion: 7 } });
    TestBed.resetTestingModule();
    const b = render(v, undefined, false);
    $(b.el, 'offer-letter-open')!.click(); b.f.detectChanges();
    expect(($(b.el, 'offer-send-letter') as HTMLButtonElement).disabled).toBe(true);
    expect($(b.el, 'offer-letter-blocked')).not.toBeNull();
    $(b.el, 'offer-send-person')!.click();
    expect(b.sendOffer).toHaveBeenCalledWith({ id: 'app1', body: { sendLetter: false, rowVersion: 7 } });
  });

  it('відповідь кандидата: відмова — лише з причиною', () => {
    const { f, el, respondOffer } = render(view({ canEdit: false, canRespond: true, letterStatus: 'failed', current: offer({ status: 'sent', sentAt: '2026-12-22T10:00:00Z', letterNumber: 1 }) }));
    expect($(el, 'offer-sent')).not.toBeNull();
    expect($(el, 'offer-letter-status')?.textContent).toContain('Не доставлено');
    const no = $(el, 'offer-declined') as HTMLButtonElement;
    expect(no.disabled).toBe(true);
    const box = $(el, 'offer-answer-reason') as HTMLTextAreaElement;
    box.value = 'Інша пропозиція'; box.dispatchEvent(new Event('input')); f.detectChanges();
    const kind = $(el, 'offer-answer-kind') as HTMLSelectElement;
    kind.value = 'other_offer'; kind.dispatchEvent(new Event('change')); f.detectChanges();
    no.click();
    expect(respondOffer).toHaveBeenCalledWith({ id: 'app1', body: { accepted: false, reason: 'Інша пропозиція', reasonKind: 'other_offer', rowVersion: 7 } });
  });

  it('C&B вносить лише оклад: інших полів немає, сума йде окремим запитом (Q-340)', () => {
    const { f, el, save, setOfferSalary } = render(view({ canEdit: false, canSubmit: false, canCancel: false, canSetSalary: true, awaitsSalary: true, salaryVisible: true,
      current: offer({ salaryVisible: true, salaryFilled: false }) }));
    expect(el.querySelectorAll('input, textarea, select').length).toBe(1);
    const button = $(el, 'offer-salary-save') as HTMLButtonElement;
    expect(button.disabled).toBe(true);
    const box = $(el, 'offer-only-salary') as HTMLInputElement;
    box.value = '45000'; box.dispatchEvent(new Event('input')); f.detectChanges();
    button.click();
    expect(setOfferSalary).toHaveBeenCalledWith({ id: 'app1', body: { salaryAmount: 45000, rowVersion: 7 } });
    expect(save).not.toHaveBeenCalled();
  });

  it('історія показує, хто вніс оклад і що погодив його той самий C&B; суми рекрутер не бачить', () => {
    const { el } = render(view({ canEdit: false, current: offer({ status: 'approved' }), salaryAuthor: { name: 'Марія C&B', at: '2026-12-22T10:00:00Z' },
      steps: [step({ status: 'approved', bySalaryAuthor: true, decidedByName: 'Марія C&B', decidedAt: '2026-12-22T11:00:00Z' })] }));
    expect($(el, 'offer-salary-author')!.textContent).toContain('Марія C&B');
    expect($(el, 'offer-step-self')).not.toBeNull();
    expect($(el, 'offer-salary-text')!.textContent).toContain('прихований');
  });
});

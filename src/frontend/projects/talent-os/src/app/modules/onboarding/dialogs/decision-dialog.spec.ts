import { TestBed } from '@angular/core/testing';
import { OnboardingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { DecisionDialog, addDays } from './decision-dialog';

describe('DecisionDialog', () => {
  const decide = vi.fn(() => of({}));

  function open(decision: 'passed' | 'extended' | 'terminated_early') {
    decide.mockClear();
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: OnboardingService, useValue: { decideOnboardingProbation: decide } }] });
    const fixture = TestBed.createComponent(DecisionDialog);
    fixture.componentRef.setInput('caseId', 'c1');
    fixture.componentRef.setInput('decision', decision);
    fixture.componentRef.setInput('currentEnd', '2027-03-21');
    fixture.componentRef.setInput('startDate', '2026-12-22');
    fixture.componentRef.setInput('maxDays', 180);
    return { fixture, el: fixture.nativeElement as HTMLElement };
  }
  const confirm = (el: HTMLElement) => (el.querySelector('[data-test="decision-confirm"]') as HTMLButtonElement).click();
  const ready = (el: HTMLElement, v: string) => {
    const select = el.querySelector('[data-test="decision-readiness"]') as HTMLSelectElement;
    select.value = v; select.dispatchEvent(new Event('change'));
  };

  it('addDays рахує календарні дні без зсуву поясів', () => {
    expect(addDays('2026-12-22', 89)).toBe('2027-03-21');
    expect(addDays('2027-03-20', 1)).toBe('2027-03-21');
  });

  it('«пройшов» потребує готовності 1–5; за замовчуванням її не обрано', async () => {
    const { fixture, el } = open('passed');
    await fixture.whenStable();
    confirm(el);
    await fixture.whenStable();
    expect(decide).not.toHaveBeenCalled();

    expect((el.querySelector('[data-test="decision-readiness"]') as HTMLSelectElement).value).toBe('');
    ready(el, '4');
    confirm(el);
    await fixture.whenStable();
    expect(decide).toHaveBeenCalledWith({ id: 'c1', body: { decision: 'passed', newEndDate: null, readiness: 4, comment: null } });
  });

  it('«продовжити»: нова дата має бути після поточної й у межах ліміту від виходу', async () => {
    const { fixture, el } = open('extended');
    await fixture.whenStable();
    const input = el.querySelector('[data-test="decision-new-end"]') as HTMLInputElement;
    expect(input.min).toBe('2027-03-22');
    expect(input.max).toBe('2027-06-19'); // 22.12.2026 + 180 днів − 1

    input.value = '2027-09-01'; input.dispatchEvent(new Event('input'));
    confirm(el);
    await fixture.whenStable();
    expect(decide).not.toHaveBeenCalled();
    expect(el.textContent).toContain('Дата має бути від 2027-03-22 до 2027-06-19');

    input.value = '2027-04-20'; input.dispatchEvent(new Event('input'));
    ready(el, '3');
    (el.querySelector('[data-test="decision-comment"]') as HTMLTextAreaElement).value = 'Відпустка';
    (el.querySelector('[data-test="decision-comment"]') as HTMLTextAreaElement).dispatchEvent(new Event('input'));
    confirm(el);
    await fixture.whenStable();
    expect(decide).toHaveBeenCalledWith({ id: 'c1', body: { decision: 'extended', newEndDate: '2027-04-20', readiness: 3, comment: 'Відпустка' } });
  });

  it('«завершити достроково» теж потребує явно обраної готовності, без нової дати', async () => {
    const { fixture, el } = open('terminated_early');
    await fixture.whenStable();
    confirm(el);
    await fixture.whenStable();
    expect(decide).not.toHaveBeenCalled();
    ready(el, '1');
    confirm(el);
    await fixture.whenStable();
    expect(decide).toHaveBeenCalledWith({ id: 'c1', body: { decision: 'terminated_early', newEndDate: null, readiness: 1, comment: null } });
  });
});

import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { HrRequestCardDto, HrRequestSalaryCheckDto, HrRequestsService } from 'api';
import { Observable, of, throwError } from 'rxjs';
import { hrCard } from '../../../testing/hr-request-fixtures';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { SalaryCheck } from './salary-check';

const over: HrRequestSalaryCheckDto = { range: 'above', budget: 'over', budgetMonth: '2026-11-01', budgetTestData: true };

async function mount(answer: Observable<HrRequestSalaryCheckDto>, card: Partial<HrRequestCardDto> = {}, permissions = ['hradmin.hr-event.pay']) {
  const api = { getHrRequestSalaryCheck: vi.fn(() => answer) };
  TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(permissions), { provide: HrRequestsService, useValue: api }] });
  const f = TestBed.createComponent(SalaryCheck);
  f.componentRef.setInput('card', hrCard({ typeCode: 'salary_change', status: 'in_approval', ...card }));
  await f.whenStable();
  return { f, el: f.nativeElement as HTMLElement, api };
}

const failure = (status: number) => throwError(() => new HttpErrorResponse({ status }));

describe('SalaryCheck (БВ-3)', () => {
  it('показує попередження словами, місяць і позначку тестових даних', async () => {
    const { el } = await mount(of(over));
    expect(el.textContent).toContain('Вище вилки посади');
    expect(el.textContent).toContain('Перевищить бюджет підрозділу');
    expect(el.textContent).toContain('11.2026');
    expect(el.querySelector('[data-test="salary-check-test-data"]')).not.toBeNull();
    expect(el.textContent).toContain('рішення за вами');
  });

  it('без права на оклад, для іншого виду чи після рішення запиту до сервера немає', async () => {
    for (const [card, permissions] of [[{}, []], [{ typeCode: 'transfer' }, undefined], [{ status: 'approved' }, undefined]] as const) {
      const { el, api } = await mount(of(over), card as Partial<HrRequestCardDto>, permissions as string[] | undefined);
      expect(api.getHrRequestSalaryCheck).not.toHaveBeenCalled();
      expect(el.querySelector('section')).toBeNull();
      TestBed.resetTestingModule();
    }
  });

  it('403 і 404 ховають блок, інша помилка дає повторити', async () => {
    for (const status of [403, 404]) {
      const { el } = await mount(failure(status));
      expect(el.querySelector('section')).toBeNull();
      TestBed.resetTestingModule();
    }
    const { f, el, api } = await mount(failure(500));
    api.getHrRequestSalaryCheck.mockReturnValue(of(over));
    el.querySelector<HTMLButtonElement>('[data-test="salary-check-error"] button')!.click();
    await f.whenStable();
    expect(el.querySelector('[data-test="salary-check"]')).not.toBeNull();
  });
});

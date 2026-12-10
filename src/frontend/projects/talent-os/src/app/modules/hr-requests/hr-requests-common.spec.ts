import { cleanForm, formatMoney, missingFields, REQUEST_FIELDS } from './hr-requests-common';

describe('hr-requests-common', () => {
  it('formatMoney: «12 345,00 грн»', () => {
    expect(formatMoney(12345).replace(/\s/g, ' ')).toBe('12 345,00 грн');
    expect(formatMoney(null)).toBe('');
  });

  it('cleanForm прибирає порожні значення й обрізає пробіли', () => {
    expect(cleanForm(REQUEST_FIELDS['salary_change'], { newSalary: 1, effectiveDate: '', justification: '  причина ', extra: 'x' })).toEqual({ newSalary: 1, justification: 'причина' });
  });

  it('missingFields: обов\'язкові поля й правило «сума або відсоток» для доплати', () => {
    expect(missingFields('salary_change', {})).toEqual(['newSalary', 'effectiveDate', 'justification']);
    const base = { kind: 'acting', periodFrom: '2026-12-15', justification: 'так' };
    expect(missingFields('allowance', base)).toEqual(['amount']);
    expect(missingFields('allowance', { ...base, amount: 100 })).toEqual([]);
    expect(missingFields('allowance', { ...base, amount: 100, percent: 10 })).toEqual(['amount']);
  });
});
